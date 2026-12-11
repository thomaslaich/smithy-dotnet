using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Proto;

/// <summary>
/// Creates complete Protocol Buffer codecs from Smithy schemas. Codecs read
/// <see cref="WireReadMode.Strict"/> unless <see cref="CodecFactoryOptions.ReadMode"/> says
/// otherwise; the mode only decides whether an absent required message field throws, since an
/// absent proto3 scalar always reads as its zero value.
/// </summary>
public sealed class ProtoCodecFactory : ICodecFactory
{
    public static ProtoCodecFactory Default { get; } = new();

    // Shared by every codec this factory creates: a shape is planned once.
    private readonly ProtoPlans plans = new();

    private ProtoCodecFactory() { }

    public ICodec<T> FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return new CompiledProtoCodec<T>(schema, options?.ReadMode ?? WireReadMode.Strict, plans);
    }
}
