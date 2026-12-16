using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// The client side of a REST operation: writes the request by the operation's plan and reads the
/// response, or the modeled error, by it. Its codecs read leniently.
/// </summary>
internal sealed class RestClientOperationProtocol<TInput, TOutput, TInputBuilder, TOutputBuilder>(
    RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder> plan,
    ModeledErrorDeserializer errors,
    Action<SmithyHttpRequest>? requestTransform
) : IClientOperationProtocol<TInput, TOutput>
{
    public SmithyHttpRequest SerializeRequest(
        TInput input,
        CancellationToken cancellationToken = default
    )
    {
        var bound = plan.Input;

        var uri = new HttpUriBuilder(plan.UriTemplate);
        var parts = new HttpMessageParts(uri);
        bound.Write(input, parts);

        if (parts.Query is { } queries)
        {
            foreach (var query in queries)
            {
                uri.AppendQuery(query.Key, query.Value);
            }
        }

        // Explicitly bound @httpQuery members take precedence over entries in an @httpQueryParams
        // map.
        if (parts.QueryParams is { } queryParameters)
        {
            foreach (var query in queryParameters)
            {
                if (!bound.BoundQueryNames.Contains(query.Key))
                {
                    uri.AppendQuery(query.Key, query.Value);
                }
            }
        }

        var request = new SmithyHttpRequest(plan.HttpMethod, uri.ToString());
        request.Headers["Accept"] = [plan.AcceptType];
        request.ExpectStreamingResponse = plan.OutputHasStreamingPayload;

        if (parts.Headers is { } boundHeaders)
        {
            foreach (var (header, value) in boundHeaders)
            {
                switch (header.Slot)
                {
                    case HeaderSlot.ContentType:
                        request.ContentType = value;
                        break;
                    case HeaderSlot.ContentHeaders:
                        request.ContentHeaders[header.Name] = [value];
                        break;
                    default:
                        request.Headers[header.Name] = [value];
                        break;
                }
            }
        }

        if (parts.PrefixHeaders is { } boundPrefixHeaders)
        {
            foreach (var (name, value) in boundPrefixHeaders)
            {
                request.Headers.TryAdd(name, [value]);
            }
        }

        if (bound.Payload is not null)
        {
            var body = parts.Payload;
            if (body.HasContent)
            {
                request.Body = body.ToHttpBody();
                if (body.ContentType is not null)
                {
                    SetContentTypeIfMissing(request, body.ContentType);
                }
            }
        }
        else if (bound.BodyCodec is { } codec)
        {
            request.Body = HttpMessages.FromBytes(codec.Serialize(input));
            SetContentTypeIfMissing(request, plan.BodyContentType);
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
        return ValueTask.FromResult(
            RestResponseReader.Read(plan.Output, response, prepareBody: null)
        );
    }

    // REST errors may carry a discriminator header, but a response without one can still resolve
    // via the HTTP status code.
    public ValueTask<ResponseError?> ReadErrorAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) => ValueTask.FromResult(errors.ReadHttpError(response));

    private static void SetContentTypeIfMissing(SmithyHttpRequest request, string contentType)
    {
        if (request.ContentType is null)
        {
            request.ContentType = contentType;
        }
    }
}
