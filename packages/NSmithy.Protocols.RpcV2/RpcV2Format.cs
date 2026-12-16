using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Protocols.RpcV2;

/// <summary>What differs between the RPC v2 protocols: the body format and how it is named.</summary>
internal sealed class RpcV2Format
{
    public required IProjectionCodecFactory Codecs { get; init; }

    /// <summary>The media type of a buffered body and of an event's payload.</summary>
    public required string ContentType { get; init; }

    /// <summary>The <c>Smithy-Protocol</c> header value.</summary>
    public required string ProtocolHeader { get; init; }

    /// <summary>The protocol's name in error messages.</summary>
    public required string ProtocolName { get; init; }

    /// <summary>A structure with no members.</summary>
    public required byte[] EmptyStructure { get; init; }

    /// <summary>The <c>__type</c> of an error body, or null.</summary>
    public required Func<ReadOnlyMemory<byte>, string?> ReadErrorType { get; init; }
}

/// <summary>Wire details that do not depend on the body format.</summary>
internal static class RpcV2Wire
{
    public const string ProtocolHeaderName = "Smithy-Protocol";
    public const string EventStreamContentType = "application/vnd.amazon.eventstream";
    public const string InitialRequestEventType = "initial-request";
    public const string InitialResponseEventType = "initial-response";

    public static string RequestUri(ServiceSchema service, ShapeId operation) =>
        $"/service/{service.Id.Name}/operation/{operation.Name}";

    /// <summary>Whether a body is never written for the shape.</summary>
    public static bool IsUnit<T>(Schema schema) =>
        typeof(T) == typeof(SmithyUnit) || Schemas.IsSyntheticUnit(schema);
}
