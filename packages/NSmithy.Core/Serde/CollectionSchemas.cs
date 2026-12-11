namespace NSmithy.Core.Serde;

public interface IListSchema
{
    MemberSchema ElementMember { get; }

    Schema Element { get; }
}

public interface IListSchema<TCollection, TElement> : IListSchema
{
    Schema<TElement> ElementSchema { get; }

    IEnumerable<TElement> GetElements(TCollection value);

    /// <summary>Writes each element of <paramref name="value"/> as member 0.</summary>
    void SerializeElements<TSerializer>(TCollection value, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;
}

public interface IMapSchema
{
    /// <summary>
    /// The key as the model declares it. A map key is always a string on the wire — that is what a
    /// JSON object name is — but the shape it targets can still say more about which strings are
    /// allowed, and an enum shape says exactly that. Keeping the shape rather than flattening it to
    /// <see cref="Schemas.String"/> is what lets a server hold a key to it.
    /// </summary>
    MemberSchema KeyMember { get; }

    MemberSchema ValueMember { get; }

    Schema Value { get; }
}

public interface IMapSchema<TDictionary, TValue> : IMapSchema
{
    Schema<TValue> ValueSchema { get; }

    IEnumerable<KeyValuePair<string, TValue>> GetEntries(TDictionary value);

    /// <summary>Writes each entry of <paramref name="value"/>: its key as member 0, then its value as member 1.</summary>
    void SerializeEntries<TSerializer>(TDictionary value, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;
}

/// <summary>
/// A list or set. The C# collection is whatever the model's consumer wants it to be. Code
/// generation derives one class per list, which reads and writes the elements directly; this base
/// carries what every list has in common.
/// </summary>
public abstract class ListSchema<TCollection, TElement, TBuilder>
    : Schema<TCollection>,
        IListSchema<TCollection, TElement>
{
    protected ListSchema(
        ShapeId id,
        ShapeKind kind,
        Schema<TElement> element,
        IEnumerable<Trait>? traits = null,
        IEnumerable<Trait>? elementTraits = null
    )
        : base(id, kind, traits)
    {
        ArgumentNullException.ThrowIfNull(element);
        ElementSchema = element;
        ElementMember = new MemberSchema("member", element, isRequired: true, elementTraits).BindTo(
            id
        );
    }

    // An element is always present when the collection holds it; there is no absent case for a
    // consumer to check.
    public MemberSchema ElementMember { get; }

    public Schema<TElement> ElementSchema { get; }

    public Schema Element => ElementSchema;

    public abstract IEnumerable<TElement> GetElements(TCollection value);

    public abstract TBuilder CreateTypedBuilder();

    public abstract void Add(TBuilder builder, TElement value);

    public abstract TCollection Build(TBuilder builder);

    public override void Write<TSerializer>(
        int member,
        TCollection value,
        ref TSerializer serializer
    )
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteList(member, value, this);
        }
    }

    public override TCollection Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadList(this);

    public abstract void SerializeElements<TSerializer>(
        TCollection value,
        ref TSerializer serializer
    )
        where TSerializer : struct, IShapeSerializer, allows ref struct;

    public abstract void DeserializeElement<TDeserializer>(
        TBuilder builder,
        ref TDeserializer deserializer
    )
        where TDeserializer : struct, IShapeDeserializer, allows ref struct;
}

/// <summary>
/// A list whose elements go through its element schema, which leaves a derived class only the
/// non-generic members to override.
/// </summary>
public abstract class ElementListSchema<TCollection, TElement, TBuilder>(
    ShapeId id,
    ShapeKind kind,
    Schema<TElement> element,
    IEnumerable<Trait>? traits = null,
    IEnumerable<Trait>? elementTraits = null
) : ListSchema<TCollection, TElement, TBuilder>(id, kind, element, traits, elementTraits)
{
    public sealed override void SerializeElements<TSerializer>(
        TCollection value,
        ref TSerializer serializer
    )
    {
        // Indexed when possible: foreach over an IEnumerable boxes the collection's enumerator,
        // an allocation per list written.
        var elements = GetElements(value);
        if (elements is IReadOnlyList<TElement> list)
        {
            for (var index = 0; index < list.Count; index++)
            {
                ElementSchema.Write(0, list[index], ref serializer);
            }

            return;
        }

        foreach (var element in elements)
        {
            ElementSchema.Write(0, element, ref serializer);
        }
    }

    public sealed override void DeserializeElement<TDeserializer>(
        TBuilder builder,
        ref TDeserializer deserializer
    ) => Add(builder, ElementSchema.Read(ref deserializer));
}

/// <summary>
/// A map. Code generation derives one class per map, which reads and writes the entries directly;
/// this base carries what every map has in common.
/// </summary>
public abstract class MapSchema<TDictionary, TValue, TBuilder>
    : Schema<TDictionary>,
        IMapSchema<TDictionary, TValue>
{
    protected MapSchema(
        ShapeId id,
        Schema<TValue> value,
        IEnumerable<Trait>? traits = null,
        IEnumerable<Trait>? keyTraits = null,
        IEnumerable<Trait>? valueTraits = null,
        Schema? key = null
    )
        : base(id, ShapeKind.Map, traits)
    {
        ArgumentNullException.ThrowIfNull(value);
        KeyMember = new MemberSchema(
            "key",
            key ?? Schemas.String,
            isRequired: true,
            keyTraits
        ).BindTo(id);
        ValueMember = new MemberSchema("value", value, isRequired: true, valueTraits).BindTo(id);
        ValueSchema = value;
    }

    public MemberSchema KeyMember { get; }

    public MemberSchema ValueMember { get; }

    public Schema<TValue> ValueSchema { get; }

    public Schema Value => ValueSchema;

    public abstract IEnumerable<KeyValuePair<string, TValue>> GetEntries(TDictionary value);

    public abstract TBuilder CreateTypedBuilder();

    public abstract void Add(TBuilder builder, string key, TValue value);

    public abstract TDictionary Build(TBuilder builder);

    public override void Write<TSerializer>(
        int member,
        TDictionary value,
        ref TSerializer serializer
    )
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteMap(member, value, this);
        }
    }

    public override TDictionary Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadMap(this);

    public abstract void SerializeEntries<TSerializer>(
        TDictionary value,
        ref TSerializer serializer
    )
        where TSerializer : struct, IShapeSerializer, allows ref struct;

    public abstract void DeserializeEntry<TDeserializer>(
        TBuilder builder,
        string key,
        ref TDeserializer deserializer
    )
        where TDeserializer : struct, IShapeDeserializer, allows ref struct;
}

/// <summary>
/// A map whose values go through its value schema, which leaves a derived class only the non-generic
/// members to override.
/// </summary>
public abstract class EntryMapSchema<TDictionary, TValue, TBuilder>(
    ShapeId id,
    Schema<TValue> value,
    IEnumerable<Trait>? traits = null,
    IEnumerable<Trait>? keyTraits = null,
    IEnumerable<Trait>? valueTraits = null,
    Schema? key = null
) : MapSchema<TDictionary, TValue, TBuilder>(id, value, traits, keyTraits, valueTraits, key)
{
    public sealed override void SerializeEntries<TSerializer>(
        TDictionary value,
        ref TSerializer serializer
    )
    {
        foreach (var (key, entry) in GetEntries(value))
        {
            serializer.WriteString(0, key);
            ValueSchema.Write(1, entry, ref serializer);
        }
    }

    public sealed override void DeserializeEntry<TDeserializer>(
        TBuilder builder,
        string key,
        ref TDeserializer deserializer
    ) => Add(builder, key, ValueSchema.Read(ref deserializer));
}
