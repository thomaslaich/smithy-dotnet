using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Xml;

/// <summary>
/// Creates XML codecs with an optional service-level namespace inherited by document roots.
/// </summary>
public sealed class XmlCodecFactory(
    string? defaultNamespaceUri = null,
    string? defaultNamespacePrefix = null
) : IProjectionCodecFactory
{
    public static XmlCodecFactory Default { get; } = new();

    public IXmlCodec<T> FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var resolved = options ?? CodecFactoryOptions.Default;
        return new CompiledXmlCodec<T>(
            schema,
            resolved.MaterializeTopLevelDefaults,
            resolved.ReadMode ?? WireReadMode.Strict,
            memberTraits: null,
            defaultNamespaceUri,
            defaultNamespacePrefix
        );
    }

    public IXmlCodec<T> FromMember<T>(
        Schema<T> target,
        IReadOnlyDictionary<ShapeId, Trait> memberTraits,
        CodecFactoryOptions? options = null
    )
    {
        ArgumentNullException.ThrowIfNull(target);
        var resolved = options ?? CodecFactoryOptions.Default;
        return new CompiledXmlCodec<T>(
            target,
            resolved.MaterializeTopLevelDefaults,
            resolved.ReadMode ?? WireReadMode.Strict,
            memberTraits,
            defaultNamespaceUri,
            defaultNamespacePrefix
        );
    }

    public IXmlProjectionCodec<T, TBuilder> FromProjection<T, TBuilder>(
        StructProjection<T, TBuilder> projection,
        CodecFactoryOptions? options = null
    )
    {
        ArgumentNullException.ThrowIfNull(projection);
        var resolved = options ?? CodecFactoryOptions.Default;
        return new CompiledXmlProjectionCodec<T, TBuilder>(
            projection,
            resolved.MaterializeTopLevelDefaults,
            resolved.ReadMode ?? WireReadMode.Strict,
            resolved.DefaultRootName,
            defaultNamespaceUri,
            defaultNamespacePrefix
        );
    }

    ICodec<T> ICodecFactory.FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options) =>
        FromSchema(schema, options);

    ICodec<T> ICodecFactory.FromMember<T>(
        Schema<T> target,
        IReadOnlyDictionary<ShapeId, Trait> memberTraits,
        CodecFactoryOptions? options
    ) => FromMember(target, memberTraits, options);

    IProjectionCodec<T, TBuilder> IProjectionCodecFactory.FromProjection<T, TBuilder>(
        StructProjection<T, TBuilder> projection,
        CodecFactoryOptions? options
    ) => FromProjection(projection, options);
}
