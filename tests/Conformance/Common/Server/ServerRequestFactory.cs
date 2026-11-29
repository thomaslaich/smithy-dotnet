namespace Conformance.Shared;

/// <summary>The HTTP request an httpRequestTests case describes, addressed to a test server.</summary>
internal static class ServerRequestFactory
{
    public static HttpRequestMessage FromTestCase(HttpRequestTestCase testCase, Uri baseAddress)
    {
        var uri = BuildUri(baseAddress, testCase.Uri, testCase.QueryParams);
        var request = new HttpRequestMessage(new HttpMethod(testCase.Method), uri);

        ByteArrayContent? content = null;
        if (testCase.Body is not null || testCase.BodyMediaType is not null)
        {
            content = new ByteArrayContent(testCase.BodyBytes);
            request.Content = content;
        }

        foreach (var (name, value) in testCase.Headers)
        {
            if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase))
                continue;

            if (
                string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase)
            )
            {
                content ??= new ByteArrayContent([]);
                request.Content ??= content;
                request.Content.Headers.TryAddWithoutValidation(name, value);
                continue;
            }

            request.Headers.TryAddWithoutValidation(name, value);
        }

        // `bodyMediaType` only says how to compare the body. It stands in for a Content-Type when
        // the case declares none, but must not be added beside one it does declare: two
        // Content-Type values on one request is itself a malformed request.
        if (
            testCase.BodyMediaType is not null
            && content is not null
            && !testCase.Headers.Keys.Any(name =>
                string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            content.Headers.TryAddWithoutValidation("Content-Type", testCase.BodyMediaType);
        }

        return request;
    }

    private static Uri BuildUri(
        Uri baseAddress,
        string pathAndMaybeQuery,
        IReadOnlyList<string> queryParams
    )
    {
        var path = pathAndMaybeQuery;
        var query = "";
        var queryIndex = pathAndMaybeQuery.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex >= 0)
        {
            path = pathAndMaybeQuery[..queryIndex];
            query = pathAndMaybeQuery[(queryIndex + 1)..];
        }

        if (queryParams.Count > 0)
        {
            var combined = string.Join("&", queryParams);
            query = string.IsNullOrEmpty(query) ? combined : $"{query}&{combined}";
        }

        var builder = new UriBuilder(new Uri(baseAddress, path));
        builder.Query = query;
        return builder.Uri;
    }
}
