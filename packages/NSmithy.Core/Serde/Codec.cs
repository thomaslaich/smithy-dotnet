using System.Buffers;

namespace NSmithy.Core.Serde;

// Codecs serialize Smithy shapes to and from the wire. The wire is always bytes;
// text formats (JSON, XML) encode to UTF-8 internally. A string view, when useful
// for debugging or tests, belongs in a format-specific convenience extension.
// Reads take ReadOnlyMemory<byte> so a caller can pass a slice or pooled buffer;
// memory rather than a span because CborReader holds its input as memory.
public interface ICodec<TValue>
{
    byte[] Serialize(TValue value);

    void Serialize(TValue value, IBufferWriter<byte> destination) =>
        destination.Write(Serialize(value));

    /// <summary>Reads one value from <paramref name="payload"/>, which holds exactly that value.</summary>
    TValue Deserialize(ReadOnlyMemory<byte> payload);

    sealed TValue Deserialize(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return Deserialize(payload.AsMemory());
    }
}

/// <summary>
/// Options that affect how a codec is created from a schema, targeted member, or projection.
/// </summary>
public sealed record CodecFactoryOptions
{
    public static CodecFactoryOptions Default { get; } = new();

    /// <summary>
    /// Whether modelled defaults on the top-level structure are written when their runtime value is
    /// null. Nested structures always materialize their defaults.
    /// </summary>
    public bool MaterializeTopLevelDefaults { get; init; } = true;

    /// <summary>
    /// Fallback document root name for a structure projection whose source schema does not declare
    /// one. Ignored by formats that do not represent named document roots.
    /// </summary>
    public string? DefaultRootName { get; init; }

    /// <summary>
    /// A string-valued entry, such as an error's <c>__type</c>, written ahead of the members of a
    /// top-level structure. Ignored by formats that do not support it.
    /// </summary>
    public KeyValuePair<string, string>? Discriminator { get; init; }

    /// <summary>
    /// How the codec holds what it reads to the model, overriding the factory's own mode, which is
    /// <see cref="WireReadMode.Strict"/> unless the factory says otherwise. Clients read responses
    /// and errors <see cref="WireReadMode.Lenient"/>; see <see cref="WireReadMode"/>.
    /// </summary>
    public WireReadMode? ReadMode { get; init; }
}

/// <summary>Creates complete codecs from Smithy schemas.</summary>
public interface ICodecFactory
{
    ICodec<T> FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options = null);

    /// <summary>
    /// Creates a codec for a member's target while retaining the traits declared on the member. The
    /// default is correct for formats whose representation is controlled entirely by the target
    /// schema; trait-sensitive factories can override it.
    /// </summary>
    ICodec<T> FromMember<T>(
        Schema<T> target,
        IReadOnlyDictionary<ShapeId, Trait> memberTraits,
        CodecFactoryOptions? options = null
    ) => FromSchema(target, options);
}

/// <summary>
/// Creates complete codecs and codecs for projections of structure members. Formats that always
/// encode whole messages, such as Protocol Buffers, need only <see cref="ICodecFactory"/>.
/// </summary>
public interface IProjectionCodecFactory : ICodecFactory
{
    IProjectionCodec<T, TBuilder> FromProjection<T, TBuilder>(
        StructProjection<T, TBuilder> projection,
        CodecFactoryOptions? options = null
    );
}

public interface IProjectionCodec<TValue, in TBuilder>
{
    byte[] Serialize(TValue value);

    void Serialize(TValue value, IBufferWriter<byte> destination) =>
        destination.Write(Serialize(value));

    /// <summary>Reads the projected members in <paramref name="payload"/> into <paramref name="builder"/>.</summary>
    void ReadInto(ReadOnlyMemory<byte> payload, TBuilder builder);

    sealed void ReadInto(byte[] payload, TBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ReadInto(payload.AsMemory(), builder);
    }
}
