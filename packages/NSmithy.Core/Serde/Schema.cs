namespace NSmithy.Core.Serde;

public abstract class Schema
{
    private readonly ShapeId id;
    private readonly ShapeKind kind;
    private readonly IReadOnlyDictionary<ShapeId, Trait> traits;

    protected Schema(ShapeId id, ShapeKind kind, IEnumerable<Trait>? traits = null)
    {
        this.id = id;
        this.kind = kind;
        this.traits = Trait.Index(traits);
    }

    protected Schema()
    {
        traits = Trait.None;
    }

    public virtual ShapeId Id => id;

    public virtual ShapeKind Kind => kind;

    public virtual IReadOnlyDictionary<ShapeId, Trait> Traits => traits;

    public virtual Schema Resolved => this;

    public bool IsMember => Id.IsMember;

    public string? MemberName => Id.MemberName;

    public virtual Trait? GetTrait(ShapeId id) =>
        Traits.TryGetValue(id, out var trait) ? trait : null;

    public virtual bool HasTrait(ShapeId id) => Traits.ContainsKey(id);
}

public abstract class Schema<T> : Schema
{
    protected Schema()
        : base() { }

    protected Schema(ShapeId id, ShapeKind kind, IEnumerable<Trait>? traits = null)
        : base(id, kind, traits) { }

    /// <summary>
    /// Writes <paramref name="value"/> as member <paramref name="member"/> of the shape being
    /// serialized, or as the top-level value when <paramref name="member"/> is
    /// <see cref="MemberIndex.Root"/>.
    /// </summary>
    public abstract void Write<TSerializer>(int member, T value, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;

    /// <summary>Reads the value <paramref name="deserializer"/> is positioned on.</summary>
    public abstract T Read<TDeserializer>(ref TDeserializer deserializer)
        where TDeserializer : struct, IShapeDeserializer, allows ref struct;
}

public sealed class LazySchema<T> : Schema<T>
{
    private readonly Lazy<Schema<T>> target;

    internal LazySchema(Func<Schema<T>> resolve)
        : base()
    {
        ArgumentNullException.ThrowIfNull(resolve);
        target = new Lazy<Schema<T>>(resolve);
    }

    public Schema<T> TargetSchema => target.Value;

    public override ShapeId Id => TargetSchema.Id;

    public override ShapeKind Kind => TargetSchema.Kind;

    public override IReadOnlyDictionary<ShapeId, Trait> Traits => TargetSchema.Traits;

    public override Schema Resolved => TargetSchema.Resolved;

    public override void Write<TSerializer>(int member, T value, ref TSerializer serializer) =>
        TargetSchema.Write(member, value, ref serializer);

    public override T Read<TDeserializer>(ref TDeserializer deserializer) =>
        TargetSchema.Read(ref deserializer);
}
