using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// What sets one REST protocol apart from another that shares Smithy's HTTP binding rules:
/// restJson1, alloy simpleRestJson and restXml are each one value of this. A
/// <see cref="RestServiceProtocol"/> reads it when it is applied to a service and compiles an operation,
/// never per call.
/// </summary>
public sealed record RestDialect
{
    /// <summary>
    /// The body wire format (JSON, XML) for a service, whose codecs read by the given rules: a
    /// client reads <see cref="WireReadMode.Lenient"/>, a server <see cref="WireReadMode.Strict"/>.
    /// </summary>
    public required Func<
        ServiceSchema,
        WireReadMode,
        IRestBodyCodecFactory
    > BodyFormat { get; init; }

    /// <summary>Reads the modeled-error discriminator from an error response, or null.</summary>
    public required Func<SmithyHttpClientResponse, string?> ReadErrorType { get; init; }

    /// <summary>
    /// Whether a string or enum <c>@httpPayload</c> is sent as raw <c>text/plain</c> (restJson1,
    /// restXml) rather than encoded by the body codec (simpleRestJson).
    /// </summary>
    public required bool WritesStringPayloadsAsText { get; init; }

    /// <summary>
    /// The header a server names a modeled error in. Null for a dialect whose server writes no
    /// modeled errors, whose exceptions then propagate (surfaced as a 500 by the host).
    /// </summary>
    public required string? ErrorTypeHeader { get; init; }

    /// <summary>
    /// Whether a server rejects a request body that does not say its media type, with a 415. AWS's
    /// REST protocols do; simpleRestJson reads it, since alloy's own protocol tests send JSON bodies
    /// with no <c>Content-Type</c>.
    /// </summary>
    public bool RequiresRequestContentType { get; init; } = true;
}
