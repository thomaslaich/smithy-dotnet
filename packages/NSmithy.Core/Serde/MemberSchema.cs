namespace NSmithy.Core.Serde;

/// <summary>
/// A member of a structure, union, list, or map: its name, the shape it targets, and the traits
/// declared on it. A member's position in its container is its index on the wire; the container
/// gives the member its id. A union's members are its cases.
/// </summary>
public sealed class MemberSchema
{
    private ShapeId? id;

    public MemberSchema(
        string name,
        Schema target,
        bool isRequired = false,
        IEnumerable<Trait>? traits = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(target);
        Name = name;
        Target = target;
        IsRequired = isRequired;
        MemberTraits = Trait.Index(traits);
    }

    public ShapeId Id =>
        id ?? throw new InvalidOperationException($"Member '{Name}' belongs to no shape.");

    public string Name { get; }

    public IReadOnlyDictionary<ShapeId, Trait> MemberTraits { get; }

    public Schema Target { get; }

    public bool IsRequired { get; }

    internal bool HasDefault =>
        MemberTraits.TryGetValue(DefaultTrait, out var trait)
        && trait.Value.Kind != DocumentKind.Null;

    private static readonly ShapeId DefaultTrait = new("smithy.api", "default");

    /// <summary>The effective trait: one on the member wins over the same trait on its target.</summary>
    public Trait? GetTrait(ShapeId id) =>
        MemberTraits.TryGetValue(id, out var trait) ? trait : Target.GetTrait(id);

    public bool HasTrait(ShapeId id) => GetTrait(id) is not null;

    internal MemberSchema BindTo(ShapeId container)
    {
        if (id is not null)
        {
            throw new InvalidOperationException($"Member '{Name}' already belongs to '{id}'.");
        }

        id = container.WithMember(Name);
        return this;
    }
}
