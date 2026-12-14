using NSmithy.Core.Serde;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// Supplies the body wire format for a REST protocol: the content types it emits and a factory for
/// building body codecs (JSON for restJson1 / simpleRestJson, XML for restXml). Codecs are compiled
/// once per operation, when its plan is compiled, never per call.
/// </summary>
public interface IRestBodyCodecFactory : IProjectionCodecFactory
{
    string ContentType { get; }

    string BlobContentType { get; }

    ReadOnlyMemory<byte> PrepareErrorBody(ReadOnlyMemory<byte> content) => content;
}
