using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using NSmithy.Core;
using NSmithy.Http;

namespace Conformance.Shared;

/// <summary>
/// Drives one client-side httpResponseTests case: it finds the operation the case belongs to
/// (the operation itself, or one that can return the error it is on), answers that operation's
/// request with the fixture's response, and asserts the output or error the client read against
/// the fixture's <c>params</c>.
/// </summary>
internal static class HttpResponseRunner
{
    private static readonly Uri Endpoint = new("http://localhost");

    public static async Task RunAsync(HttpResponseTestCase testCase, JsonObject modelShapes)
    {
        var operation = ResolveOwningOperation(testCase.ShapeId, modelShapes, out var isError);
        var (clientType, method) = ConformanceClients.ResolveOperation(operation);
        var input = MinimalValue.Input(method.GetParameters()[0].ParameterType);

        var handler = new RecordingHttpMessageHandler(_ => BuildResponse(testCase));
        using var httpClient = new HttpClient(handler);
        var client = ConformanceClients.Build(clientType, httpClient, Endpoint);

        Exception? thrown = null;
        object? output = null;
        try
        {
            var task = (Task)method.Invoke(client, [input, CancellationToken.None])!;
            await task.ConfigureAwait(false);
            // An operation without output returns a plain Task.
            output = method.ReturnType.IsGenericType
                ? task.GetType().GetProperty("Result")!.GetValue(task)
                : SmithyUnit.Value;
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            thrown = tie.InnerException;
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        if (isError)
        {
            Assert.NotNull(thrown);
            var expectedTypeName = testCase.ShapeId.Split('#')[^1];
            Assert.Equal(expectedTypeName, thrown!.GetType().Name);
            ResponseAssertions.AssertEquivalent(testCase.Params, thrown, expectedTypeName);
            AssertErrorCode(testCase, thrown);
            return;
        }

        Assert.Null(thrown);
        Assert.NotNull(output);
        ResponseAssertions.AssertEquivalent(
            testCase.Params,
            output!,
            testCase.OperationOrErrorName
        );
    }

    private static HttpResponseMessage BuildResponse(HttpResponseTestCase testCase)
    {
        var response = new HttpResponseMessage((HttpStatusCode)testCase.Code)
        {
            Content = new ByteArrayContent(testCase.BodyBytes),
        };
        if (!string.IsNullOrEmpty(testCase.BodyMediaType))
        {
            response.Content.Headers.TryAddWithoutValidation(
                "Content-Type",
                testCase.BodyMediaType
            );
        }
        foreach (var (name, value) in testCase.Headers)
        {
            // Content-Type and Content-Length belong to the content, every other header to the
            // response.
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }
        return response;
    }

    /// <summary>
    /// The operation a response case belongs to: the case's own shape when it is an operation,
    /// otherwise the first operation that lists the case's error structure.
    /// </summary>
    public static string ResolveOwningOperation(string shapeId, JsonObject shapes, out bool isError)
    {
        var node =
            shapes[shapeId] as JsonObject
            ?? throw new InvalidOperationException($"Shape {shapeId} not found in model.");
        if ((string?)node["type"] == "operation")
        {
            isError = false;
            return shapeId;
        }

        isError = true;
        foreach (var (id, shape) in shapes)
        {
            if (shape is not JsonObject obj || (string?)obj["type"] != "operation")
                continue;
            if (obj["errors"] is not JsonArray errors)
                continue;
            if (errors.Any(e => (string?)(e as JsonObject)?["target"] == shapeId))
                return id;
        }
        throw new InvalidOperationException(
            $"No operation references error structure {shapeId}; cannot drive the response test."
        );
    }

    /// <summary>
    /// The error code, and the fault when given, that a case's <c>ErrorCodeParams</c> vendor
    /// params say the client read from the response.
    /// </summary>
    private static void AssertErrorCode(HttpResponseTestCase testCase, Exception thrown)
    {
        if (
            testCase.VendorParamsShape != "aws.protocoltests.config#ErrorCodeParams"
            || testCase.VendorParams is not { } vendor
        )
        {
            return;
        }

        var modeled = Assert.IsAssignableFrom<SmithyModeledException>(thrown);
        Assert.Equal((string?)vendor["code"], modeled.ErrorCode);
        if (vendor["type"] is { } type)
        {
            Assert.Equal(OperationProtocolErrors.QueryFault((string?)type), modeled.ErrorFault);
            Assert.NotNull(modeled.ErrorFault);
        }
    }
}
