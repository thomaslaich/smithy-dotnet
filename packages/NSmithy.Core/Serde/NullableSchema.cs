namespace NSmithy.Core.Serde;

public interface INullableSchema
{
    Schema Target { get; }
}

public sealed class NullableSchema<T> : Schema<T?>, INullableSchema
    where T : struct
{
    internal NullableSchema(Schema<T> target)
        : base(target.Id, target.Kind, target.Traits.Values)
    {
        TypedTarget = target;
    }

    public Schema<T> TypedTarget { get; }

    public Schema Target => TypedTarget;

    public override void Write<TSerializer>(int member, T? value, ref TSerializer serializer)
    {
        if (value is { } present)
        {
            TypedTarget.Write(member, present, ref serializer);
        }
        else
        {
            serializer.WriteNull(member);
        }
    }

    public override T? Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.TryReadNull() ? null : TypedTarget.Read(ref deserializer);
}
