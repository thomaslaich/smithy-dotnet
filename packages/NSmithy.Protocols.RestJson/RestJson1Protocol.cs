using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.Rest;

namespace NSmithy.Protocols.RestJson;

/// <summary>
/// The restJson1 protocol: JSON bodies, string/enum payloads as raw text, and modeled errors named
/// in <c>X-Amzn-Errortype</c>.
/// </summary>
public sealed class RestJson1Protocol : IProtocol
{
    private const string ErrorTypeHeader = "X-Amzn-Errortype";

    private static readonly RestDialect Dialect = new()
    {
        BodyFormat = (_, readMode) => JsonRestBodyCodecFactory.For(readMode),
        ReadErrorType = DeserializeErrorType,
        WritesStringPayloadsAsText = true,
        ErrorTypeHeader = ErrorTypeHeader,
    };

    /// <summary>
    /// Applies the protocol to a service, yielding per-operation protocols. REST derives each
    /// operation's plan from its <c>@http</c> trait; the service contributes its errors.
    /// </summary>
    public IServiceProtocol ForService(ServiceSchema service) =>
        new RestServiceProtocol(service, Dialect);

    public static string? DeserializeErrorType(SmithyHttpClientResponse response) =>
        JsonErrorType.Read(response, ErrorTypeHeader, readCode: true);
}
