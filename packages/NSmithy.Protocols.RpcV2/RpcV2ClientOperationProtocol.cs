using System.Net;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.RpcV2;

/// <summary>
/// The client side of an RPC v2 operation: writes the request by the operation's plan and reads the
/// response, or the modeled error, by it.
/// </summary>
internal sealed class RpcV2ClientOperationProtocol<TInput, TOutput>(
    RpcV2OperationPlan<TInput, TOutput> plan
) : IClientOperationProtocol<TInput, TOutput>
{
    private readonly RpcV2Format format = plan.Format;

    private readonly Func<
        TInput,
        CancellationToken,
        IAsyncEnumerable<ReadOnlyMemory<byte>>
    >? writeEvents = plan.InputStream?.CompileWriter();

    // @requestCompression and @httpChecksumRequired both rewrite a buffered body, so they have
    // nothing to act on when the request is a live event stream.
    private readonly Action<SmithyHttpRequest>? requestTransform = plan.InputStream is null
        ? SmithyRequestModifiers.Compile(plan.Operation)
        : null;

    // Accept advertises what comes back, so it follows the response direction, not the request's.
    private readonly string accept = plan.OutputStream is null
        ? plan.Format.ContentType
        : RpcV2Wire.EventStreamContentType;

    // Only a literal SmithyUnit can be handed back without deserializing. A synthetic unit
    // structure, for which the plan has no codec, is its own CLR type and is read like any other.
    private readonly ICodec<TOutput>? outputCodec =
        plan.OutputStream is not null || typeof(TOutput) == typeof(SmithyUnit)
            ? null
            : plan.OutputCodec
                ?? RpcV2OperationPlan<TInput, TOutput>.CompileOutputCodec(
                    plan.Operation.Output,
                    plan.Format
                );

    // An @awsQueryCompatible service names an error by its awsQuery code in a header, which a
    // caller of a service that moved off awsQuery may still rely on.
    private readonly ModeledErrorDeserializer errors = ModeledErrorDeserializer.Compile(
        plan.Errors,
        new CodecErrorReader(plan.Format.Codecs, response => RequiredBody(response.Content)),
        response =>
            IsProtocolResponse(plan.Format, response)
                ? plan.Format.ReadErrorType(response.Content)
                : null,
        ModeledErrorPolicy.DiscriminatorRequired.WithQueryErrorCode(plan.QueryCompatible)
    );

    public SmithyHttpRequest SerializeRequest(
        TInput input,
        CancellationToken cancellationToken = default
    )
    {
        var request = new SmithyHttpRequest(HttpMethod.Post, plan.RequestUri);
        request.Headers[RpcV2Wire.ProtocolHeaderName] = [format.ProtocolHeader];
        request.Headers["Accept"] = [accept];
        request.ExpectStreamingResponse = plan.OutputStream is not null;

        if (writeEvents is not null)
        {
            ArgumentNullException.ThrowIfNull(input);
            request.Body = new SmithyHttpBody.EventStreaming(writeEvents(input, cancellationToken));
            request.ContentType = RpcV2Wire.EventStreamContentType;
        }
        else if (plan.InputCodec is { } codec)
        {
            request.Body = new SmithyHttpBody.Bytes(codec.Serialize(input));
            request.ContentType = format.ContentType;
        }

        if (plan.QueryCompatible)
        {
            // Tells the service that this client understands its awsQuery error codes.
            request.Headers["x-amzn-query-mode"] = ["true"];
        }

        requestTransform?.Invoke(request);
        return request;
    }

    public ValueTask<TOutput> DeserializeResponseAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(response);
        EnsureProtocolResponse(response);
        if (plan.OutputStream is { } stream)
        {
            EnsureEventStreamResponse(response);
            return stream.ReadAsync(response.Body.OpenRead(), disposeBody: true, cancellationToken);
        }

        if (outputCodec is null)
        {
            response.Body.DisposeStream();
            return ValueTask.FromResult((TOutput)(object)SmithyUnit.Value);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var content = response.Body.BufferedContent;
        return ValueTask.FromResult(
            content.Length == 0 ? EmptyOutput() : outputCodec.Deserialize(content)
        );
    }

    public ValueTask<ResponseError?> ReadErrorAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) => ValueTask.FromResult(errors.ReadHttpError(response));

    // An empty body is a structure with no members, whose required ones a client fills.
    private TOutput EmptyOutput() =>
        plan.Operation.Output.Resolved is IStructSchema<TOutput> structure
            ? structure.BuildZeroValue()
            : default!;

    private static ReadOnlyMemory<byte> RequiredBody(ReadOnlyMemory<byte> content) =>
        content.Length == 0
            ? throw new InvalidOperationException("Response body is required but was empty.")
            : content;

    /// <summary>Whether the response carries this protocol's <c>Smithy-Protocol</c> header.</summary>
    private static bool IsProtocolResponse(RpcV2Format format, SmithyHttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!response.Headers.TryGetValue(RpcV2Wire.ProtocolHeaderName, out var values))
        {
            return false;
        }

        // Runs per response: an indexed loop allocates neither a closure nor an enumerator.
        for (var i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i], format.ProtocolHeader, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void EnsureProtocolResponse(SmithyHttpClientResponse response)
    {
        if (!IsProtocolResponse(format, response))
        {
            throw new InvalidOperationException(
                $"{format.ProtocolName} response is missing the required Smithy-Protocol header."
            );
        }
    }

    private void EnsureEventStreamResponse(SmithyHttpClientResponse response)
    {
        if (response.StatusCode == HttpStatusCode.OK && IsEventStreamContentType(response))
        {
            return;
        }

        response.Body.DisposeStream();
        throw new InvalidOperationException(
            $"Expected a {format.ProtocolName} event stream response but received HTTP {(int)response.StatusCode}."
        );
    }

    private static bool IsEventStreamContentType(SmithyHttpClientResponse response) =>
        response.ContentHeaders.TryGetValue("Content-Type", out var contentType)
        && contentType.Any(value =>
            value.StartsWith(RpcV2Wire.EventStreamContentType, StringComparison.OrdinalIgnoreCase)
        );
}
