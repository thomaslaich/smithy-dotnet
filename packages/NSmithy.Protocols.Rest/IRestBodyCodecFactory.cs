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

    /// <summary>
    /// Reads the members of an error response's body into <paramref name="builder"/> with
    /// <paramref name="codec"/>, a codec this factory made. A wire format whose errors sit inside
    /// a wrapper reads them from there.
    /// </summary>
    void ReadErrorBody<T, TBuilder>(
        IProjectionCodec<T, TBuilder> codec,
        ReadOnlyMemory<byte> content,
        TBuilder builder
    ) => codec.ReadInto(PrepareErrorBody(content), builder);
}
