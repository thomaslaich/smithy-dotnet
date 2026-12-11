using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>Builds the request one attempt sends from the request serialization produced.</summary>
internal static class AttemptRequest
{
    /// <summary>
    /// Resolves a relative URI against the endpoint and applies the endpoint's headers and a
    /// default User-Agent. A request that a later attempt starts from again is cloned first.
    /// </summary>
    public static SmithyHttpRequest Prepare(
        SmithyHttpRequest request,
        SmithyEndpoint? endpoint,
        string userAgent,
        bool clone
    )
    {
        var prepared = clone ? Clone(request) : request;
        if (endpoint is not null && !IsHttpAbsoluteUri(prepared.RequestUri))
        {
            prepared.RequestUri = ResolveUri(endpoint.Uri, prepared.RequestUri);
        }

        if (endpoint?.Headers is not null)
        {
            foreach (var header in endpoint.Headers)
            {
                prepared.Headers[header.Key] = header.Value;
            }
        }

        if (!prepared.Headers.ContainsKey("User-Agent"))
        {
            prepared.Headers["User-Agent"] = [userAgent];
        }

        return prepared;
    }

    private static SmithyHttpRequest Clone(SmithyHttpRequest request)
    {
        var clone = new SmithyHttpRequest(request.Method, request.RequestUri)
        {
            Body = request.Body,
            ExpectStreamingResponse = request.ExpectStreamingResponse,
            ContentType = request.ContentType,
        };

        foreach (var header in request.Headers)
        {
            clone.Headers[header.Key] = header.Value;
        }

        foreach (var header in request.ContentHeaders)
        {
            clone.ContentHeaders[header.Key] = header.Value;
        }

        return clone;
    }

    private static string ResolveUri(Uri endpoint, string requestUri)
    {
        var endpointText = endpoint.ToString().TrimEnd('/');
        var requestText = requestUri.TrimStart('/');
        return $"{endpointText}/{requestText}";
    }

    private static bool IsHttpAbsoluteUri(string requestUri) =>
        Uri.TryCreate(requestUri, UriKind.Absolute, out var uri)
        && uri.IsAbsoluteUri
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
