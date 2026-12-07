using System.Buffers;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Proto;

internal sealed class CompiledProtoCodec<T> : ICodec<T>
{
    private readonly Schema<T> schema;
    private readonly ProtoMemberPlan root;
    private readonly WireReadMode mode;
    private int sizeHint = 64;

    public CompiledProtoCodec(Schema<T> schema, WireReadMode mode, ProtoPlans plans)
    {
        ArgumentNullException.ThrowIfNull(schema);
        this.schema = schema;
        this.mode = mode;
        root = plans.ForRoot(schema);
    }

    public byte[] Serialize(T value)
    {
        if (value is null)
        {
            return [];
        }

        var writer = ProtoWriterCache.Rent(sizeHint);
        try
        {
            Write(writer, value);
            var result = writer.ToArray();
            sizeHint = result.Length;
            return result;
        }
        finally
        {
            ProtoWriterCache.Return(writer);
        }
    }

    public void Serialize(T value, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (value is null)
        {
            return;
        }

        var writer = ProtoWriterCache.Rent(sizeHint);
        try
        {
            Write(writer, value);
            sizeHint = writer.Length;
            destination.Write(writer.WrittenSpan);
        }
        finally
        {
            ProtoWriterCache.Return(writer);
        }
    }

    private void Write(ProtoWriter writer, T value)
    {
        var serializer = new ProtoShapeSerializer(writer, root);
        schema.Write(MemberIndex.Root, value, ref serializer);
    }

    public T Deserialize(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var deserializer = new ProtoShapeDeserializer(
            payload,
            new ProtoOccurrence(0, payload.Length, WireType.Len),
            root,
            mode
        );
        return schema.Read(ref deserializer);
    }
}
