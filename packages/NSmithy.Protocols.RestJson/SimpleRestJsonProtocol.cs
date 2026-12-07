using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.Rest;

namespace NSmithy.Protocols.RestJson;

/// <summary>
/// The alloy <c>simpleRestJson</c> protocol. It shares restJson1's JSON body format and HTTP binding
/// rules but differs in two wire details: string/enum <c>@httpPayload</c> members are JSON-encoded
/// (not raw <c>text/plain</c>), and the modeled-error discriminator travels in the <c>X-Error-Type</c>
/// header rather than <c>X-Amzn-Errortype</c>.
/// </summary>
public sealed class SimpleRestJsonProtocol : IProtocol
{
    private const string ErrorTypeHeader = "X-Error-Type";

    public IServiceProtocol ForService(ServiceSchema service) =>
        new RestServiceProtocol(
            service,
            JsonRestBodyCodecFactory.For,
            DeserializeErrorType,
            rawStringPayloads: false,
            errorTypeHeader: ErrorTypeHeader,
            // alloy's own protocol tests send JSON bodies with no Content-Type, so simpleRestJson
            // reads a body whose media type the caller did not declare.
            requiresDeclaredContentType: false
        );

    public static string? DeserializeErrorType(SmithyHttpClientResponse response) =>
        JsonErrorType.Read(response, ErrorTypeHeader, readCode: false);
}
