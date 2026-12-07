using System.Collections.Frozen;
using System.Globalization;

namespace NSmithy.Core.Serde;

public interface IStringEnumSchema
{
    /// <summary>Whether the value is one the model declares.</summary>
    bool Contains(string value);

    /// <summary>Every value the model declares.</summary>
    IReadOnlyList<string> Values { get; }

    /// <summary>
    /// The values without <c>@internal</c> — what a caller is told when a value is rejected. See
    /// <see cref="StringEnumSchema{T}.PublishedValues"/>.
    /// </summary>
    IReadOnlyList<string> PublishedValues { get; }
}

public interface IStringEnumValue
{
    string Value { get; }
}

public interface IStringEnumValue<TSelf> : IStringEnumValue
    where TSelf : IStringEnumValue<TSelf>
{
    static abstract TSelf FromValue(string value);
}

public sealed class StringEnumSchema<T> : Schema<T>, IStringEnumSchema
    where T : IStringEnumValue<T>
{
    internal StringEnumSchema(
        ShapeId id,
        IEnumerable<string>? values = null,
        IEnumerable<Trait>? traits = null,
        IEnumerable<string>? internalValues = null
    )
        : base(id, ShapeKind.Enum, traits)
    {
        Values = values is null ? [] : [.. values];
        lookup = Values.ToFrozenSet(StringComparer.Ordinal);
        var hidden = internalValues is null
            ? []
            : internalValues.ToFrozenSet(StringComparer.Ordinal);
        PublishedValues = hidden.Count == 0 ? Values : [.. Values.Where(v => !hidden.Contains(v))];
    }

    private readonly FrozenSet<string> lookup;

    public bool Contains(string value) => lookup.Contains(value);

    /// <summary>Every value the model declares, which is what membership is decided against.</summary>
    public IReadOnlyList<string> Values { get; }

    /// <summary>
    /// The values without <c>@internal</c>. A caller sees these listed when a value is rejected: an
    /// internal member is still accepted on the wire, but naming it back would advertise it.
    /// </summary>
    public IReadOnlyList<string> PublishedValues { get; }

    public T Create(string value) => T.FromValue(value);

    public override void Write<TSerializer>(int member, T value, ref TSerializer serializer)
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteStringEnum(member, value.Value);
        }
    }

    // A format whose enums are ordinals (protobuf) has no value for an ordinal the model does not
    // know, and reads it as null.
    public override T Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadStringEnum() is { } value ? T.FromValue(value) : default!;
}

public interface IIntEnumSchema
{
    /// <summary>Whether the value is one the model declares.</summary>
    bool Contains(int value);

    IReadOnlyList<int> Values { get; }
}

public sealed class IntEnumSchema<T> : Schema<T>, IIntEnumSchema
    where T : struct, Enum
{
    internal IntEnumSchema(
        ShapeId id,
        IEnumerable<int>? values = null,
        IEnumerable<Trait>? traits = null
    )
        : base(id, ShapeKind.IntEnum, traits)
    {
        Values = values is null ? [] : [.. values];
        lookup = Values.ToFrozenSet();
    }

    private readonly FrozenSet<int> lookup;

    public bool Contains(int value) => lookup.Contains(value);

    public IReadOnlyList<int> Values { get; }

    public int GetIntegerValue(T value) => Convert.ToInt32(value, CultureInfo.InvariantCulture);

    public T Create(int value) => (T)Enum.ToObject(typeof(T), value);

    public override void Write<TSerializer>(int member, T value, ref TSerializer serializer) =>
        serializer.WriteIntEnum(member, GetIntegerValue(value));

    public override T Read<TDeserializer>(ref TDeserializer deserializer) =>
        Create(deserializer.ReadIntEnum());
}
