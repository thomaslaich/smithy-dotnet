using System.Net;
using System.Text;
using NSmithy.Core;
using NSmithy.Http;
using NSmithy.Protocols.AwsJson;
using NSmithy.Protocols.RestJson;

namespace NSmithy.Tests.Http;

public sealed class OperationProtocolErrorsTests
{
    private static readonly HttpOperationError[] Errors =
    [
        new(ShapeId.Parse("example#NotFound"), 404, _ => new NotFoundError()),
        new(ShapeId.Parse("example#Invalid"), 400, _ => new InvalidError()),
    ];

    [Fact]
    public void ACodeNamingAModeledErrorSelectsIt()
    {
        var error = Resolve(
            Response(HttpStatusCode.BadRequest, "{\"__type\":\"example#NotFound\"}")
        );

        Assert.IsType<NotFoundError>(error);
    }

    [Fact]
    public void ACodeNamingNoModeledErrorIsUnmodeledWhateverTheStatus()
    {
        var error = Resolve(
            Response(HttpStatusCode.BadRequest, "{\"__type\":\"ValidationException\"}")
        );

        Assert.Null(error);
    }

    [Fact]
    public void AResponseWithoutACodeFallsBackToTheStatus()
    {
        var error = Resolve(Response(HttpStatusCode.BadRequest, "{\"message\":\"bad\"}"));

        Assert.IsType<InvalidError>(error);
    }

    [Theory]
    [InlineData("{\"__type\":\"com.example#ValidationException\"}", "ValidationException")]
    [InlineData(
        "{\"__type\":\"ValidationException:http://internal.amazon.com/\"}",
        "ValidationException"
    )]
    [InlineData("{\"code\":\"InvalidInstanceID.NotFound\"}", "InvalidInstanceID.NotFound")]
    [InlineData("{\"message\":\"no code\"}", null)]
    [InlineData("<html>Service Unavailable</html>", null)]
    public void ReadErrorNameStripsNamespacesAndSuffixes(string body, string? expected)
    {
        var name = OperationProtocolErrors.ReadErrorName(
            Response(HttpStatusCode.BadRequest, body),
            AwsJsonProtocol.DeserializeErrorType
        );

        Assert.Equal(expected, name);
    }

    [Fact]
    public void ReadErrorNameIsNullWhenTheDiscriminatorCannotReadTheBody()
    {
        var name = OperationProtocolErrors.ReadErrorName(
            Response(HttpStatusCode.ServiceUnavailable, "<html>"),
            _ => throw new System.Xml.XmlException("not XML")
        );

        Assert.Null(name);
    }

    [Theory]
    [InlineData("com.example#ValidationException", "ValidationException")]
    [InlineData("ValidationException:http://internal.amazon.com/", "ValidationException")]
    [InlineData("aws.protocoltests#Foo:bar", "Foo")]
    [InlineData("Plain", "Plain")]
    [InlineData(" ", "")]
    [InlineData(null, "")]
    public void NormalizeErrorTypeStripsNamespacesAndSuffixes(string? value, string expected) =>
        Assert.Equal(expected, OperationProtocolErrors.NormalizeErrorType(value));

    [Fact]
    public void TryGetFirstHeaderValueMatchesNamesCaseInsensitively()
    {
        var headers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["x-amzn-errortype"] = ["First", "Second"],
            ["X-Empty"] = [],
        };

        Assert.Equal(
            "First",
            OperationProtocolErrors.TryGetFirstHeaderValue(headers, "X-Amzn-Errortype")
        );
        Assert.Null(OperationProtocolErrors.TryGetFirstHeaderValue(headers, "X-Empty"));
        Assert.Null(OperationProtocolErrors.TryGetFirstHeaderValue(headers, "X-Missing"));
    }

    [Fact]
    public void RestJsonProtocolsReadTheirErrorTypeFromHeaderAndBody()
    {
        var code = Response(HttpStatusCode.BadRequest, "{\"code\":\"ns#Coded\"}");
        var dunder = Response(HttpStatusCode.BadRequest, "{\"__type\":\"ns#Typed:x\"}");

        Assert.Equal("Coded", RestJson1Protocol.DeserializeErrorType(code));
        Assert.Null(SimpleRestJsonProtocol.DeserializeErrorType(code));
        Assert.Equal("Typed", RestJson1Protocol.DeserializeErrorType(dunder));
        Assert.Equal("Typed", SimpleRestJsonProtocol.DeserializeErrorType(dunder));
    }

    [Fact]
    public void RestJsonProtocolsPreferTheirOwnHeaderOverTheBody()
    {
        var response = new SmithyHttpClientResponse(
            HttpStatusCode.BadRequest,
            null,
            Encoding.UTF8.GetBytes("{\"__type\":\"ns#FromBody\"}"),
            new Dictionary<string, IReadOnlyList<string>> { ["X-Error-Type"] = ["ns#Simple"] },
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["x-amzn-errortype"] = ["ns#Amzn:suffix"],
            }
        );

        Assert.Equal("Amzn", RestJson1Protocol.DeserializeErrorType(response));
        Assert.Equal("Simple", SimpleRestJsonProtocol.DeserializeErrorType(response));
    }

    private static Exception? Resolve(SmithyHttpClientResponse response) =>
        OperationProtocolErrors.DeserializeModeledError(
            Errors,
            response,
            AwsJsonProtocol.DeserializeErrorType,
            requiresErrorDiscriminator: false,
            supportsHttpStatusErrorFallback: true
        );

    private static SmithyHttpClientResponse Response(HttpStatusCode status, string body) =>
        new(
            status,
            null,
            Encoding.UTF8.GetBytes(body),
            new Dictionary<string, IReadOnlyList<string>>(),
            new Dictionary<string, IReadOnlyList<string>>()
        );

    private sealed class NotFoundError : Exception;

    private sealed class InvalidError : Exception;
}
