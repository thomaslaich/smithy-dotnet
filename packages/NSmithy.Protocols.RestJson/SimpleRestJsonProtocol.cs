using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.Rest;

namespace NSmithy.Protocols.RestJson;

/// <summary>
/// The alloy <c>simpleRestJson</c> protocol. It shares restJson1's JSON body format and HTTP binding
/// rules but differs in three wire details: string/enum <c>@httpPayload</c> members are JSON-encoded
/// (not raw <c>text/plain</c>), the modeled-error discriminator travels in the <c>X-Error-Type</c>
/// header rather than <c>X-Amzn-Errortype</c>, and a server reads a request body that declares no
/// <c>Content-Type</c>.
/// </summary>
public sealed class SimpleRestJsonProtocol : IProtocol
{
    private const string ErrorTypeHeader = "X-Error-Type";

    private static readonly RestDialect Dialect = new()
    {
        BodyFormat = (_, readMode) => JsonRestBodyCodecFactory.For(readMode),
        ReadErrorType = DeserializeErrorType,
        WritesStringPayloadsAsText = false,
        ErrorTypeHeader = ErrorTypeHeader,
        // alloy's own protocol tests send JSON bodies with no Content-Type.
        RequiresRequestContentType = false,
    };

    public IServiceProtocol ForService(ServiceSchema service) =>
        new RestServiceProtocol(service, Dialect);

    public static string? DeserializeErrorType(SmithyHttpClientResponse response) =>
        JsonErrorType.Read(response, ErrorTypeHeader, readCode: false);
}
