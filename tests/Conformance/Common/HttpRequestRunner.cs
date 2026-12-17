using System.Reflection;
using System.Text.Json.Nodes;
using NSmithy.Client;

namespace Conformance.Shared;

/// <summary>
/// Runs one httpRequestTests case: binds its <c>params</c> into the operation's input, calls the
/// generated client through a <see cref="RecordingHttpMessageHandler"/>, and compares the request
/// it sent. The body comparison is the protocol's, in the suite's own <c>ProtocolBody</c>.
/// </summary>
internal static class HttpRequestRunner
{
    /// <summary>The token the protocol tests expect for an <c>@idempotencyToken</c> member.</summary>
    private const string DefaultIdempotencyToken = "00000000-0000-4000-8000-000000000000";

    public static async Task RunAsync(
        HttpRequestTestCase testCase,
        IClientInterceptor? interceptor = null
    )
    {
        var (clientType, method) = ConformanceClients.ResolveOperation(testCase.ShapeId);
        var inputType = method.GetParameters()[0].ParameterType;
        var input = ParamBinder.Bind(inputType, testCase.Params ?? new JsonObject())!;

        var awsConfig = AwsScopedConfig.From(testCase.VendorParamsShape, testCase.VendorParams);

        var handler = new RecordingHttpMessageHandler(_ => RecordingHttpMessageHandler.EmptyOk());
        using var httpClient = new HttpClient(handler);
        var client = ConformanceClients.Build(
            clientType,
            httpClient,
            ResolveEndpoint(testCase, awsConfig),
            static () => DefaultIdempotencyToken,
            interceptor,
            awsConfig
        );

        try
        {
            var task = (Task)method.Invoke(client, [input, CancellationToken.None])!;
            await task.ConfigureAwait(false);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            // Reading the empty response often fails, but the request was captured first. Only a
            // failure before sending is the test's concern.
            if (handler.Captured is null)
                throw tie.InnerException;
        }
        catch (Exception)
        {
            if (handler.Captured is null)
                throw;
        }

        var captured =
            handler.Captured
            ?? throw new InvalidOperationException("Client did not send any HTTP request.");
        RequestAssertions.Assert(testCase, captured);
    }

    /// <summary>
    /// The fixture's <c>host</c>, so a host prefix (<c>@endpoint</c>) lands where
    /// <c>resolvedHost</c> expects it. A case that configures a region gets no endpoint: its
    /// <c>host</c> is the region's, which the client's endpoint rules have to resolve themselves.
    /// </summary>
    private static Uri? ResolveEndpoint(HttpRequestTestCase testCase, AwsScopedConfig? awsConfig)
    {
        if (awsConfig?.Region is not null)
            return null;

        if (string.IsNullOrWhiteSpace(testCase.Host))
            return new Uri("http://localhost");

        return
            testCase.Host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || testCase.Host.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? new Uri(testCase.Host)
            : new Uri("http://" + testCase.Host);
    }
}

internal static class RequestAssertions
{
    public static void Assert(HttpRequestTestCase expected, RecordedRequest actual)
    {
        Xunit.Assert.Equal(expected.Method, actual.Method);

        var expectedPath = NormalizePath(PathOf(expected.Uri));
        var actualPath = NormalizePath(actual.RequestUri.AbsolutePath);
        Xunit.Assert.Equal(expectedPath, actualPath);

        if (expected.ResolvedHost is not null)
            Xunit.Assert.Equal(expected.ResolvedHost, actual.RequestUri.Host);

        // The expected query is the uri's own plus queryParams, compared as a multiset: the
        // smithy.test spec leaves the order open.
        var expectedQuery = NormalizeQueryParams(expected.QueryParams)
            .Concat(NormalizeQueryParams(QuerySplit(QueryOf(expected.Uri))))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        var actualQuery = NormalizeQueryParams(QuerySplit(actual.RequestUri.Query))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        Xunit.Assert.Equal(expectedQuery, actualQuery);

        foreach (var name in expected.RequireQueryParams)
        {
            Xunit.Assert.Contains(
                actualQuery,
                q => q.StartsWith(name + "=", StringComparison.Ordinal) || q == name
            );
        }
        foreach (var name in expected.ForbidQueryParams)
        {
            Xunit.Assert.DoesNotContain(
                actualQuery,
                q => q.StartsWith(name + "=", StringComparison.Ordinal) || q == name
            );
        }

        foreach (var (name, value) in expected.Headers)
        {
            if (!actual.Headers.TryGetValue(name, out var values))
            {
                Xunit.Assert.Fail(
                    $"Expected header '{name}' was not sent. "
                        + $"Sent headers: {string.Join(", ", actual.Headers.Keys)}"
                );
            }
            var actualValue = string.Join(",", values);
            // A coding list may be spaced either way: `gzip, br` and `gzip,br` are one value.
            if (
                string.Equals(name, "Content-Encoding", StringComparison.OrdinalIgnoreCase)
                && EqualHeaderTokenList(value, actualValue)
            )
            {
                continue;
            }
            Xunit.Assert.Equal(value, actualValue);
        }
        foreach (var name in expected.RequireHeaders)
            Xunit.Assert.True(
                actual.Headers.ContainsKey(name),
                $"Header '{name}' was required but missing."
            );
        foreach (var name in expected.ForbidHeaders)
            Xunit.Assert.False(
                actual.Headers.ContainsKey(name),
                $"Header '{name}' was forbidden but present."
            );

        // A case without a body makes no claim about it.
        if (expected.Body is not null)
            ProtocolBody.Assert(expected.Id, expected.BodyMediaType, expected.Body, actual.Body);
    }

    private static string PathOf(string uri)
    {
        var qIdx = uri.IndexOf('?');
        return qIdx < 0 ? uri : uri[..qIdx];
    }

    private static string QueryOf(string uri)
    {
        var qIdx = uri.IndexOf('?');
        return qIdx < 0 ? "" : uri[(qIdx + 1)..];
    }

    private static string[] QuerySplit(string query) =>
        string.IsNullOrEmpty(query)
            ? []
            : query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);

    private static bool EqualHeaderTokenList(string expected, string actual)
    {
        static string[] Split(string value) =>
            value.Split(
                ',',
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
            );

        return Split(expected).SequenceEqual(Split(actual), StringComparer.Ordinal);
    }

    private static IEnumerable<string> NormalizeQueryParams(IEnumerable<string> entries) =>
        entries.Select(NormalizeQueryParam);

    /// <summary>A fixture may write a query entry unencoded, so both sides are decoded.</summary>
    private static string NormalizeQueryParam(string entry)
    {
        var eq = entry.IndexOf('=');
        if (eq < 0)
            return Uri.UnescapeDataString(entry);
        return Uri.UnescapeDataString(entry[..eq])
            + "="
            + Uri.UnescapeDataString(entry[(eq + 1)..]);
    }

    private static string NormalizePath(string path) => path.Length > 1 ? path.TrimEnd('/') : path;
}
