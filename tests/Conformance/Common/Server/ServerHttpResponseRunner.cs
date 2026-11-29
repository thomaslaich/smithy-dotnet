using System.Reflection;
using System.Text.Json.Nodes;

namespace Conformance.Shared;

/// <summary>
/// Runs one httpResponseTests case against the generated server: the handler returns the output
/// (or throws the error) bound from the case's <c>params</c>, and the response the server writes
/// is compared with the case. The request that reaches the handler is the generated client's for
/// a minimal input, so it is one the server routes.
/// </summary>
internal static class ServerHttpResponseRunner
{
    public static async Task RunAsync(HttpResponseTestCase testCase, JsonObject modelShapes)
    {
        var owningOperation = HttpResponseRunner.ResolveOwningOperation(
            testCase.ShapeId,
            modelShapes,
            out var isError
        );
        var localOpName = owningOperation.Split('#')[^1];
        var (clientType, clientMethod) = ConformanceClients.ResolveOperation(owningOperation);
        var inputType = clientMethod.GetParameters()[0].ParameterType;

        Exception? errorToThrow = null;
        object? output = null;
        if (isError)
        {
            var errorType = ResolveErrorType(testCase.ShapeId);
            errorToThrow = (Exception)
                ParamBinder.Bind(errorType, testCase.Params ?? new JsonObject())!;
        }
        else if (clientMethod.ReturnType.IsGenericType)
        {
            var outputType = clientMethod.ReturnType.GetGenericArguments()[0];
            output = ParamBinder.Bind(outputType, testCase.Params ?? new JsonObject())!;
        }

        var generatedRequest = await CaptureGeneratedRequestAsync(
                clientType,
                clientMethod,
                MinimalValue.Input(inputType)
            )
            .ConfigureAwait(false);

        await using var host = await ServerHost
            .StartAsync(
                owningOperation,
                testCase.Protocol,
                (method, args) =>
                {
                    Assert.Equal(localOpName + "Async", method.Name);
                    if (errorToThrow is not null)
                        throw errorToThrow;
                    return CreateResult(method, output!);
                }
            )
            .ConfigureAwait(false);

        using var request = CreateReplayRequest(generatedRequest);
        using var response = await host.Client.SendAsync(request).ConfigureAwait(false);
        await AssertResponseAsync(testCase, response).ConfigureAwait(false);
    }

    private static async Task AssertResponseAsync(
        HttpResponseTestCase expected,
        HttpResponseMessage actual
    )
    {
        var actualBody = await actual.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        Assert.True(
            expected.Code == (int)actual.StatusCode,
            $"Expected status {expected.Code} but got {(int)actual.StatusCode}.\n"
                + System.Text.Encoding.UTF8.GetString(actualBody)
        );

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in actual.Headers)
            headers[header.Key] = string.Join(",", header.Value);
        foreach (var header in actual.Content.Headers)
            headers[header.Key] = string.Join(",", header.Value);

        // `bodyMediaType` says how to compare the body; it does not require a Content-Type. That
        // is asserted only when the case lists it here.
        foreach (var (name, value) in expected.Headers)
        {
            Assert.True(
                headers.TryGetValue(name, out var actualValue),
                $"Missing header '{name}'."
            );
            Assert.Equal(value, actualValue);
        }

        // A case without a body makes no claim about it.
        if (expected.Body is not null)
            ProtocolBody.Assert(expected.Id, expected.BodyMediaType, expected.Body, actualBody);
    }

    private static Type ResolveErrorType(string shapeId)
    {
        var localName = shapeId.Split('#')[^1];
        var candidates = typeof(ServerHttpResponseRunner)
            .Assembly.GetTypes()
            .Where(t => t.Name == localName && typeof(Exception).IsAssignableFrom(t))
            .ToList();
        return candidates.Count == 0
            ? throw new InvalidOperationException(
                $"Could not resolve generated error type for {shapeId}."
            )
            : GeneratedTypes.Pick(candidates, t => t, shapeId, "error type");
    }

    private static async Task<RecordedRequest> CaptureGeneratedRequestAsync(
        Type clientType,
        MethodInfo clientMethod,
        object input
    )
    {
        var handler = new RecordingHttpMessageHandler(_ => RecordingHttpMessageHandler.EmptyOk());
        using var httpClient = new HttpClient(handler);
        var client = ConformanceClients.Build(clientType, httpClient, new Uri("http://localhost"));

        try
        {
            var task = (Task)clientMethod.Invoke(client, [input, CancellationToken.None])!;
            await task.ConfigureAwait(false);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            if (handler.Captured is null)
                throw tie.InnerException;
        }
        catch
        {
            if (handler.Captured is null)
                throw;
        }

        return handler.Captured
            ?? throw new InvalidOperationException(
                "Client did not emit a request for the server replay."
            );
    }

    private static HttpRequestMessage CreateReplayRequest(RecordedRequest recorded)
    {
        var request = new HttpRequestMessage(
            new HttpMethod(recorded.Method),
            recorded.RequestUri.PathAndQuery
        );

        ByteArrayContent? content = null;
        if (recorded.Body.Length > 0 || recorded.ContentType is not null)
        {
            content = new ByteArrayContent(recorded.Body);
            request.Content = content;
        }

        foreach (var (name, values) in recorded.Headers)
        {
            if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase))
                continue;
            request.Headers.TryAddWithoutValidation(name, values);
        }

        if (content is not null && recorded.ContentType is not null)
            content.Headers.TryAddWithoutValidation("Content-Type", recorded.ContentType);

        return request;
    }

    private static object CreateResult(MethodInfo method, object output)
    {
        if (method.ReturnType == typeof(Task))
            return Task.CompletedTask;

        return typeof(Task)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == nameof(Task.FromResult))
            .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0])
            .Invoke(null, [output])!;
    }
}
