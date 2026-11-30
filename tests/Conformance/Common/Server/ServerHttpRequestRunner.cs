using System.Reflection;

namespace Conformance.Shared;

/// <summary>
/// Runs one httpRequestTests case against the generated server: sends the case's request and
/// compares the input the handler receives with the case's <c>params</c>.
/// </summary>
internal static class ServerHttpRequestRunner
{
    public static async Task RunAsync(HttpRequestTestCase testCase)
    {
        object? capturedInput = null;
        MethodInfo? capturedMethod = null;

        await using var host = await ServerHost
            .StartAsync(
                testCase.ShapeId,
                testCase.Protocol,
                (method, args) =>
                {
                    capturedMethod = method;
                    capturedInput = args?.FirstOrDefault(arg => arg is not CancellationToken);
                    // Compared inside the handler, while a streaming member can still be read.
                    return CreateSuccessfulResult(
                        method,
                        async () =>
                        {
                            if (testCase.Params is null)
                                return;

                            // A handler for an operation without input members takes no input, so
                            // all there is to check is that the case expects none.
                            if (
                                !method
                                    .GetParameters()
                                    .Any(p => p.ParameterType != typeof(CancellationToken))
                            )
                            {
                                Assert.Empty(testCase.Params.AsObject());
                                return;
                            }

                            Assert.NotNull(capturedInput);
                            await ResponseAssertions
                                .AssertEquivalentAsync(
                                    testCase.Params,
                                    capturedInput!,
                                    testCase.OperationName
                                )
                                .ConfigureAwait(false);
                        }
                    );
                }
            )
            .ConfigureAwait(false);

        using var request = ServerRequestFactory.FromTestCase(testCase, host.Client.BaseAddress!);
        using var response = await host.Client.SendAsync(request).ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.True(
            (int)response.StatusCode < 500,
            $"Server returned {(int)response.StatusCode} for {testCase.Id}.\n{responseBody}"
        );

        // A request the server rejected before dispatch never reaches the handler, so report what
        // it was rejected with rather than a bare null.
        Assert.True(
            capturedMethod is not null,
            $"Handler was not reached for {testCase.Id}; server answered "
                + $"{(int)response.StatusCode}.\n{responseBody}"
        );
        Assert.Equal(testCase.OperationName + "Async", capturedMethod!.Name);
    }

    private static object CreateSuccessfulResult(MethodInfo method, Func<Task> assertInput)
    {
        if (method.ReturnType == typeof(Task))
            return assertInput();

        var resultType = method.ReturnType.GetGenericArguments()[0];
        var result = MinimalValue.Output(resultType);
        return typeof(ServerHttpRequestRunner)
            .GetMethod(nameof(AssertThenReturnAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(resultType)
            .Invoke(null, [assertInput, result])!;
    }

    private static async Task<T> AssertThenReturnAsync<T>(Func<Task> assertInput, T result)
    {
        await assertInput().ConfigureAwait(false);
        return result;
    }
}
