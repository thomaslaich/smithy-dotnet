using System.Net;
using System.Text;
using NSmithy.Codecs.Json;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.AwsJson;
using NSmithy.Protocols.RestJson;
using Nsmithy.Tests.Server;
using Nsmithy.Tests.Server.Schemas;

namespace NSmithy.Tests.Http;

public sealed class ModeledErrorDeserializerTests
{
    private static readonly IOperationErrorSchema[] Errors =
    [
        Schemas.OperationError(ShapeId.Parse("example#Exists"), UserExistsSchema.Schema, 409),
        Schemas.OperationError(
            ShapeId.Parse("example#Unavailable"),
            UserStoreUnavailableSchema.Schema,
            400
        ),
    ];

    private static readonly CodecErrorReader Reader = new(JsonCodecFactory.Default, r => r.Content);

    [Fact]
    public void ACodeNamingAModeledErrorSelectsIt()
    {
        var error = Resolve(Response(HttpStatusCode.BadRequest, "{\"__type\":\"example#Exists\"}"));

        Assert.IsType<UserExists>(error);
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

        Assert.IsType<UserStoreUnavailable>(error);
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
    public void TheErrorCodeHasNoNamespaceOrSuffix(string body, string? expected)
    {
        var deserializer = Compile([], AwsJsonProtocol.DeserializeErrorType);

        var error = deserializer.Read(Response(HttpStatusCode.BadRequest, body));

        Assert.Null(error.ModeledError);
        Assert.Equal(expected, error.ErrorCode);
    }

    [Fact]
    public void WithoutModeledErrorsABodyTheDiscriminatorCannotReadNamesNoError()
    {
        var deserializer = Compile([], _ => throw new System.Xml.XmlException("not XML"));

        Assert.Null(
            deserializer.Read(Response(HttpStatusCode.ServiceUnavailable, "<html>")).ErrorCode
        );
    }

    [Fact]
    public void AnUnmodeledErrorCarriesItsCode()
    {
        var error = Compile(Errors, AwsJsonProtocol.DeserializeErrorType)
            .Read(Response(HttpStatusCode.BadRequest, "{\"__type\":\"ns#Other\"}"));

        Assert.Null(error.ModeledError);
        Assert.Equal("Other", error.ErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.NotModified, false)]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    public void ReadHttpErrorReadsOnlyAStatusOf400OrAbove(HttpStatusCode status, bool isError)
    {
        var error = Compile(Errors, AwsJsonProtocol.DeserializeErrorType)
            .ReadHttpError(Response(status, "{\"__type\":\"example#Exists\"}"));

        Assert.Equal(isError, error is not null);
    }

    [Fact]
    public void ARequiredDiscriminatorDoesNotFallBackToTheStatus()
    {
        var deserializer = ModeledErrorDeserializer.Compile(
            Errors,
            Reader,
            AwsJsonProtocol.DeserializeErrorType,
            ModeledErrorPolicy.DiscriminatorRequired
        );

        Assert.Null(
            deserializer.Read(Response(HttpStatusCode.Conflict, "{\"message\":\"x\"}")).ModeledError
        );
    }

    [Fact]
    public void AnEmptyBodyMatchingNoStatusIsUnmodeled() =>
        Assert.Null(Resolve(Response(HttpStatusCode.InternalServerError, "")));

    [Fact]
    public void AWireCodeSelectsItsError()
    {
        var deserializer = ModeledErrorDeserializer.Compile(
            Errors,
            Reader,
            AwsJsonProtocol.DeserializeErrorType,
            ModeledErrorPolicy.DiscriminatorOrHttpStatus,
            error => error.Id.Name == "Unavailable" ? "Store.Down" : null
        );

        var error = deserializer.Read(
            Response(HttpStatusCode.BadRequest, "{\"__type\":\"Store.Down\"}")
        );

        Assert.IsType<UserStoreUnavailable>(error.ModeledError);
    }

    [Fact]
    public void AQueryCompatiblePolicyReadsTheCodeFromTheQueryErrorHeader()
    {
        var deserializer = ModeledErrorDeserializer.Compile(
            Errors,
            Reader,
            AwsJsonProtocol.DeserializeErrorType,
            ModeledErrorPolicy.DiscriminatorOrHttpStatus.WithQueryErrorCode()
        );
        var response = Response(HttpStatusCode.BadRequest, "{\"__type\":\"ns#Other\"}") with
        {
            Headers = new Dictionary<string, IReadOnlyList<string>>
            {
                ["x-amzn-query-error"] = ["Customized;Sender"],
            },
        };

        Assert.Equal("Customized", deserializer.Read(response).ErrorCode);
    }

    [Theory]
    [InlineData("com.example#ValidationException", "ValidationException")]
    [InlineData("ValidationException:http://internal.amazon.com/", "ValidationException")]
    [InlineData("aws.protocoltests#Foo:bar", "Foo")]
    [InlineData("Plain", "Plain")]
    [InlineData(" ", "")]
    [InlineData(null, "")]
    public void NormalizeErrorTypeStripsNamespacesAndSuffixes(string? value, string expected) =>
        Assert.Equal(expected, ModeledErrorDeserializer.NormalizeErrorType(value));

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
            ModeledErrorDeserializer.TryGetFirstHeaderValue(headers, "X-Amzn-Errortype")
        );
        Assert.Null(ModeledErrorDeserializer.TryGetFirstHeaderValue(headers, "X-Empty"));
        Assert.Null(ModeledErrorDeserializer.TryGetFirstHeaderValue(headers, "X-Missing"));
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
        Compile(Errors, AwsJsonProtocol.DeserializeErrorType).Read(response).ModeledError;

    private static ModeledErrorDeserializer Compile(
        IReadOnlyList<IOperationErrorSchema> errors,
        Func<SmithyHttpClientResponse, string?> discriminator
    ) =>
        ModeledErrorDeserializer.Compile(
            errors,
            Reader,
            discriminator,
            ModeledErrorPolicy.DiscriminatorOrHttpStatus
        );

    private static SmithyHttpClientResponse Response(HttpStatusCode status, string body) =>
        new(
            status,
            null,
            Encoding.UTF8.GetBytes(body),
            new Dictionary<string, IReadOnlyList<string>>(),
            new Dictionary<string, IReadOnlyList<string>>()
        );
}
