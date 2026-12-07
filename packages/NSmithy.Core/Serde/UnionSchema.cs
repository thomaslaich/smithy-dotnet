namespace NSmithy.Core.Serde;

public interface IUnionSchema
{
    ShapeId Id { get; }

    IReadOnlyList<MemberSchema> Cases { get; }

    MemberSchema? GetCase(string name);

    /// <summary>The index of the case named <paramref name="name"/>, or -1.</summary>
    int IndexOf(string name);
}

/// <summary>
/// A union. Code generation derives one class per union, which tells the cases apart and reads and
/// writes the value each holds; this base carries what every union has in common.
/// </summary>
public abstract class UnionSchema<T> : Schema<T>, IUnionSchema
{
    private readonly MemberSchema[] cases;
    private readonly Dictionary<string, MemberSchema> casesByName;

    protected UnionSchema(
        ShapeId id,
        IEnumerable<MemberSchema> cases,
        IEnumerable<Trait>? traits = null
    )
        : base(id, ShapeKind.Union, traits)
    {
        ArgumentNullException.ThrowIfNull(cases);
        this.cases = [.. cases.Select(@case => @case.BindTo(id))];
        if (this.cases.Length == 0)
        {
            throw new ArgumentException($"Union schema '{id}' requires at least one case.");
        }

        casesByName = this.cases.ToDictionary(
            @case => @case.Name,
            @case => @case,
            StringComparer.Ordinal
        );
    }

    public IReadOnlyList<MemberSchema> Cases => cases;

    public MemberSchema? GetCase(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return casesByName.TryGetValue(name, out var @case) ? @case : null;
    }

    public int IndexOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (var index = 0; index < cases.Length; index++)
        {
            if (string.Equals(cases[index].Name, name, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    public abstract int CaseOf(T value);

    public override void Write<TSerializer>(int member, T value, ref TSerializer serializer)
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteUnion(member, value, this);
        }
    }

    public override T Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadUnion(this);

    public abstract void SerializeCase<TSerializer>(T value, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;

    public abstract T DeserializeCase<TDeserializer>(int index, ref TDeserializer deserializer)
        where TDeserializer : struct, IShapeDeserializer, allows ref struct;

    /// <summary>The error for a value holding no modeled case, such as a variant this client does not know.</summary>
    protected static InvalidOperationException NoCaseMatched() =>
        new($"No union case matched '{typeof(T).Name}'.");
}
