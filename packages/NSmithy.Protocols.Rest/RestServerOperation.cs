using NSmithy.Core.Serde;
using NSmithy.Core.Validation;
using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// The server side of a REST operation: reads the request by the operation's plan, rejecting a
/// media type the operation cannot read or answer in, and writes the response or a modeled error.
/// Its codecs read strictly.
/// </summary>
internal sealed class RestServerOperation<TInput, TOutput, TInputBuilder, TOutputBuilder>(
    RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder> plan,
    RestBodyFormat format,
    ModeledErrorSerializer errors,
    RestErrorSerializer<MalformedRequestException>? malformedRequestSerializer,
    ISmithyValidator<TInput>? inputValidator
) : IServerOperationProtocol<TInput, TOutput>
{
    // Read from the dialect once, here, rather than per request.
    private readonly bool requiresRequestContentType = format.Dialect.RequiresRequestContentType;

    // The size of the last response body, so the next one usually fits its first buffer. Racy
    // across concurrent requests, which only costs a buffer that has to grow.
    private int responseSizeHint = 256;

    public ISmithyValidator<TInput>? InputValidator { get; } = inputValidator;

    public bool StreamsRequestBody { get; } =
        plan.Input.Payload?.PayloadKind is PayloadKind.StreamingBlob or PayloadKind.EventStream;

    public ValueTask<TInput> DeserializeRequestAsync(
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    ) => ValueTask.FromResult(DeserializeRequest(request));

    private TInput DeserializeRequest(SmithyHttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        CheckContentType(request);
        CheckAccept(request);

        var bound = plan.Input;
        var builder = bound.Schema.CreateTypedBuilder();
        var labels = ExtractLabels(plan.UriTemplate, request.RequestUri);
        var query = ParseQuery(request.RequestUri);

        foreach (var label in bound.Labels)
        {
            if (labels.TryGetValue(label.MemberName, out var value))
            {
                bound.ReadText(builder, label, value);
            }
        }

        foreach (var header in bound.Headers)
        {
            if (HttpMessages.TryGetFirstHeader(request.Headers, header.Name, out var value))
            {
                bound.ReadHeader(builder, header, value);
            }
        }

        bound.ReadPrefixHeaders(builder, request.Headers);

        foreach (var parameter in bound.Queries)
        {
            if (query.TryGetValue(parameter.Name, out var values) && values.Count > 0)
            {
                bound.ReadQuery(builder, parameter, values);
            }
        }

        // On clients, explicitly bound @httpQuery members take precedence over entries in an
        // @httpQueryParams map. On servers the map represents the request as received and must
        // include every query parameter, including names that are also explicitly bound.
        bound.ReadQueryParams(builder, query);

        if (bound.Payload is not null)
        {
            bound.ReadPayload(
                builder,
                HttpMessages.BytesOrNull(request.Body),
                HttpMessages.StreamOrNull(request.Body)
            );
        }
        else if (
            bound.BodyCodec is { } codec
            && HttpMessages.BytesOrNull(request.Body) is { Length: > 0 } content
        )
        {
            codec.ReadInto(content, builder);
        }

        // The builder saw every binding, so this is where a required member the caller left out
        // anywhere (URI, headers, query, payload, or body) is rejected.
        bound.Schema.CompleteMembers(builder, WireReadMode.Strict);
        return bound.Schema.Build(builder);
    }

    public SmithyHttpServerResponse SerializeResponse(
        TOutput output,
        CancellationToken cancellationToken = default
    )
    {
        var bound = plan.Output;

        var headers = new Dictionary<string, IReadOnlyList<string>>(
            StringComparer.OrdinalIgnoreCase
        );
        var parts = RestResponseWriter.WriteHeaders(bound, output, headers);
        var statusCode = parts.StatusCode ?? plan.SuccessStatusCode;

        var contentHeaders = new Dictionary<string, IReadOnlyList<string>>(
            StringComparer.OrdinalIgnoreCase
        );
        SmithyHttpBody responseBody = SmithyHttpBody.Empty;
        if (bound.Payload is not null)
        {
            var body = parts.Payload;
            responseBody = body.ToHttpBody();
            if (body.ContentType is not null)
            {
                contentHeaders["Content-Type"] = [body.ContentType];
            }
        }
        else if (bound.BodyCodec is { } codec)
        {
            // Serialized into pooled memory the response hands to the host, rather than into an
            // array of its own: a body is written once, so it need not outlive the response.
            var buffer = new SmithyPooledBuffer(responseSizeHint);
            codec.Serialize(output, buffer);
            responseSizeHint = buffer.WrittenCount;
            contentHeaders["Content-Type"] = [plan.BodyContentType];
            return RestResponseWriter.ToServerResponse(
                statusCode,
                SmithyHttpServerResponse.SingleChunk(buffer),
                buffer.WrittenCount,
                headers,
                contentHeaders
            );
        }

        return RestResponseWriter.ToServerResponse(
            statusCode,
            responseBody,
            headers,
            contentHeaders
        );
    }

    public bool TrySerializeError(Exception exception, out SmithyHttpServerResponse response)
    {
        // A framework fault is not one of the operation's modeled errors — no model declares it —
        // so it is answered here rather than through the compiled matcher.
        if (
            exception is MalformedRequestException malformed
            && malformedRequestSerializer is not null
        )
        {
            var (errorType, statusCode) = MalformedRequestSchema.Wire(malformed.Kind);
            response = malformedRequestSerializer(malformed, errorType, statusCode);
            return true;
        }

        return errors.TrySerialize(exception, out response);
    }

    private static Dictionary<string, string> ExtractLabels(string pattern, string requestUri)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = requestUri.Split('?', 2)[0];
        // The URI template may carry a constant query string (e.g. `/Foo/{id}?bar=baz`); only the
        // path portion contains label placeholders.
        var patternPath = pattern.Split('?', 2)[0];
        var patternSegments = patternPath
            .Trim('/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        var pathSegments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i < patternSegments.Length && i < pathSegments.Length; i++)
        {
            var patternSegment = patternSegments[i];
            if (
                patternSegment.Length > 3
                && patternSegment[0] == '{'
                && patternSegment[^2] == '+'
                && patternSegment[^1] == '}'
            )
            {
                labels[patternSegment[1..^2]] = Uri.UnescapeDataString(
                    string.Join("/", pathSegments.Skip(i))
                );
                break;
            }

            if (patternSegment.Length > 2 && patternSegment[0] == '{' && patternSegment[^1] == '}')
            {
                labels[patternSegment[1..^1]] = Uri.UnescapeDataString(pathSegments[i]);
            }
        }

        return labels;
    }

    private static Dictionary<string, IReadOnlyList<string>> ParseQuery(string requestUri)
    {
        var queryStart = requestUri.IndexOf('?', StringComparison.Ordinal);
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (queryStart < 0 || queryStart == requestUri.Length - 1)
        {
            return values.ToDictionary(
                entry => entry.Key,
                entry => (IReadOnlyList<string>)entry.Value,
                StringComparer.Ordinal
            );
        }

        foreach (var pair in requestUri[(queryStart + 1)..].Split('&'))
        {
            if (pair.Length == 0)
            {
                continue;
            }

            var parts = pair.Split('=', 2);
            var name = Uri.UnescapeDataString(parts[0]);
            var value = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
            if (!values.TryGetValue(name, out var existing))
            {
                existing = [];
                values[name] = existing;
            }

            existing.Add(value);
        }

        return values.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<string>)entry.Value,
            StringComparer.Ordinal
        );
    }

    /// <summary>
    /// Rejects a request body the operation cannot read. The model fixes exactly one media type per
    /// operation — the body codec's for a structured body, the <c>@mediaType</c> or implied type for
    /// an <c>@httpPayload</c> — so anything else is a 415 rather than something to guess at, and so
    /// is a body sent to an operation that reads none.
    /// </summary>
    private void CheckContentType(SmithyHttpRequest request)
    {
        var declared = HttpMessages.TryGetFirstHeader(
            request.Headers,
            "Content-Type",
            out var header
        )
            ? header
            : request.ContentType;

        if (plan.RequestContentType is not { } expected)
        {
            // No media type is the right one for an operation that reads no body, so a caller that
            // announces one is describing a body the server has nowhere to put. Both halves matter:
            // a Content-Type with no body is a stray header, and a body with no Content-Type
            // announces nothing — neither is a media type the server would have to reject.
            if (declared is not null && HasRequestContent(request))
            {
                throw MalformedRequestException.UnsupportedMediaType(
                    $"Operation reads no request body, but one arrived as '{declared}'."
                );
            }

            return;
        }

        if (plan.RequestMediaTypeIsOpaque)
        {
            return;
        }

        // An absent Content-Type is only an omission once there is something to describe: a request
        // that sends no body at all leaves an optional payload unset, which the model allows.
        if (declared is null)
        {
            if (requiresRequestContentType && HasRequestContent(request))
            {
                throw MalformedRequestException.UnsupportedMediaType(
                    $"Request body requires Content-Type '{expected}' but none was set."
                );
            }

            return;
        }

        if (!MediaTypeEquals(MediaTypeOf(declared), expected))
        {
            throw MalformedRequestException.UnsupportedMediaType(
                $"Expected Content-Type '{expected}' but found '{declared}'."
            );
        }
    }

    /// <summary>
    /// Rejects a request whose <c>Accept</c> excludes the only media type the operation's response
    /// can use. An operation with no modeled output has no response media type to negotiate over.
    /// </summary>
    private void CheckAccept(SmithyHttpRequest request)
    {
        if (
            plan.OutputIsUnit
            || plan.ResponseMediaTypeIsOpaque
            || !HttpMessages.TryGetFirstHeader(request.Headers, "Accept", out var accept)
            || accept.Length == 0
        )
        {
            return;
        }

        foreach (var range in accept.Split(','))
        {
            if (MediaRangeAccepts(MediaTypeOf(range), plan.AcceptType))
            {
                return;
            }
        }

        throw MalformedRequestException.NotAcceptable(
            $"Response is '{plan.AcceptType}', which Accept '{accept}' excludes."
        );
    }

    private static bool HasRequestContent(SmithyHttpRequest request) =>
        request.Body switch
        {
            SmithyHttpBody.Bytes bytes => bytes.Content.Length > 0,
            // A streaming body is not read here, so its length is all there is to go on. An unknown
            // length (a chunked request) counts as content: the caller is sending something.
            SmithyHttpBody.Streaming streaming => streaming.ContentLength is null or > 0,
            SmithyHttpBody.EventStreaming => true,
            _ => false,
        };

    /// <summary>The media type without its parameters — <c>application/json; charset=utf-8</c> is JSON.</summary>
    private static ReadOnlySpan<char> MediaTypeOf(string headerValue)
    {
        var span = headerValue.AsSpan();
        var separator = span.IndexOf(';');
        return (separator < 0 ? span : span[..separator]).Trim();
    }

    private static bool MediaTypeEquals(ReadOnlySpan<char> declared, string expected) =>
        declared.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static bool MediaRangeAccepts(ReadOnlySpan<char> range, string mediaType)
    {
        if (range.Equals("*/*", StringComparison.Ordinal) || range.IsEmpty)
        {
            return true;
        }

        if (range.EndsWith("/*", StringComparison.Ordinal))
        {
            var type = range[..^2];
            var slash = mediaType.IndexOf('/', StringComparison.Ordinal);
            return slash > 0
                && type.Equals(mediaType.AsSpan(0, slash), StringComparison.OrdinalIgnoreCase);
        }

        return MediaTypeEquals(range, mediaType);
    }
}
