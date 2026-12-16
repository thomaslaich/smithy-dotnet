using NSmithy.Core.Serde;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// Supplies the body wire format for a REST protocol: the content types it emits and a factory for
/// building body codecs (JSON for restJson1 / simpleRestJson, XML for restXml). Codecs are compiled
/// for body projections when an operation is compiled and for payload members on first use.
/// </summary>
public interface IRestBodyCodecFactory : IProjectionCodecFactory
{
    string ContentType { get; }

    string BlobContentType { get; }

    ReadOnlyMemory<byte> PrepareErrorBody(ReadOnlyMemory<byte> content) => content;
}
