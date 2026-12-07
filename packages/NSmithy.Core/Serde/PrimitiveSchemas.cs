using System.Numerics;

namespace NSmithy.Core.Serde;

public abstract class PrimitiveSchema<T> : Schema<T>
{
    private protected PrimitiveSchema(ShapeId id, ShapeKind kind, IEnumerable<Trait>? traits = null)
        : base(id, kind, traits) { }
}

public sealed class BooleanSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<bool>(id, ShapeKind.Boolean, traits)
{
    public override void Write<TSerializer>(int member, bool value, ref TSerializer serializer) =>
        serializer.WriteBoolean(member, value);

    public override bool Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadBoolean();
}

public sealed class ByteSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<sbyte>(id, ShapeKind.Byte, traits)
{
    public override void Write<TSerializer>(int member, sbyte value, ref TSerializer serializer) =>
        serializer.WriteByte(member, value);

    public override sbyte Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadByte();
}

public sealed class ShortSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<short>(id, ShapeKind.Short, traits)
{
    public override void Write<TSerializer>(int member, short value, ref TSerializer serializer) =>
        serializer.WriteShort(member, value);

    public override short Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadShort();
}

public sealed class IntegerSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<int>(id, ShapeKind.Integer, traits)
{
    public override void Write<TSerializer>(int member, int value, ref TSerializer serializer) =>
        serializer.WriteInteger(member, value);

    public override int Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadInteger();
}

public sealed class LongSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<long>(id, ShapeKind.Long, traits)
{
    public override void Write<TSerializer>(int member, long value, ref TSerializer serializer) =>
        serializer.WriteLong(member, value);

    public override long Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadLong();
}

public sealed class FloatSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<float>(id, ShapeKind.Float, traits)
{
    public override void Write<TSerializer>(int member, float value, ref TSerializer serializer) =>
        serializer.WriteFloat(member, value);

    public override float Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadFloat();
}

public sealed class DoubleSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<double>(id, ShapeKind.Double, traits)
{
    public override void Write<TSerializer>(int member, double value, ref TSerializer serializer) =>
        serializer.WriteDouble(member, value);

    public override double Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadDouble();
}

public sealed class BigIntegerSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<BigInteger>(id, ShapeKind.BigInteger, traits)
{
    public override void Write<TSerializer>(
        int member,
        BigInteger value,
        ref TSerializer serializer
    ) => serializer.WriteBigInteger(member, value);

    public override BigInteger Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadBigInteger();
}

public sealed class BigDecimalSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<decimal>(id, ShapeKind.BigDecimal, traits)
{
    public override void Write<TSerializer>(
        int member,
        decimal value,
        ref TSerializer serializer
    ) => serializer.WriteBigDecimal(member, value);

    public override decimal Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadBigDecimal();
}

public sealed class StringSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<string>(id, ShapeKind.String, traits)
{
    public override void Write<TSerializer>(int member, string value, ref TSerializer serializer)
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteString(member, value);
        }
    }

    public override string Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadString();
}

public sealed class BlobSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<byte[]>(id, ShapeKind.Blob, traits)
{
    public override void Write<TSerializer>(int member, byte[] value, ref TSerializer serializer)
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteBlob(member, value);
        }
    }

    public override byte[] Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadBlob();
}

public sealed class StreamingBlobSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<Stream>(id, ShapeKind.Blob, traits)
{
    public override void Write<TSerializer>(int member, Stream value, ref TSerializer serializer)
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteStream(member, value);
        }
    }

    public override Stream Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadStream();
}

public sealed class TimestampSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<DateTimeOffset>(id, ShapeKind.Timestamp, traits)
{
    public override void Write<TSerializer>(
        int member,
        DateTimeOffset value,
        ref TSerializer serializer
    ) => serializer.WriteTimestamp(member, value);

    public override DateTimeOffset Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadTimestamp();
}

public sealed class DocumentSchema(ShapeId id, IEnumerable<Trait>? traits = null)
    : PrimitiveSchema<Document>(id, ShapeKind.Document, traits)
{
    public override void Write<TSerializer>(
        int member,
        Document value,
        ref TSerializer serializer
    ) => serializer.WriteDocument(member, value);

    public override Document Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadDocument();
}
