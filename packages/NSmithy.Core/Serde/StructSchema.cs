namespace NSmithy.Core.Serde;

public interface IStructSchema
{
    MemberSchema? GetMember(string name);

    /// <summary>The members in declaration order; a member's position is its index.</summary>
    IReadOnlyList<MemberSchema> Members { get; }

    /// <summary>Writes a value of this structure with no member set, as member <paramref name="member"/>.</summary>
    void WriteEmpty<TSerializer>(int member, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;
}

public interface IStructSchema<T> : IStructSchema
{
    /// <summary>
    /// Dispatches to <paramref name="visitor"/> with this structure's otherwise hidden builder type.
    /// </summary>
    TResult Accept<TResult>(IStructSchemaVisitor<T, TResult> visitor);

    T BuildEmpty();

    /// <summary>
    /// Builds the structure a client reads from an empty payload: each required member at its zero
    /// value (see <see cref="StructSchema{T, TBuilder}.CompleteMembers"/>), and each other member
    /// at its modeled default or unset.
    /// </summary>
    T BuildZeroValue();

    /// <summary>Writes each member of <paramref name="value"/> under its index.</summary>
    void SerializeMembers<TSerializer>(T value, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;
}

/// <summary>
/// Recovers the builder type hidden by <see cref="IStructSchema{T}"/> without reflection or the
/// runtime binder.
/// </summary>
public interface IStructSchemaVisitor<T, out TResult>
{
    TResult Visit<TBuilder>(StructSchema<T, TBuilder> schema);
}

/// <summary>
/// A structure. Code generation derives one class per structure, which reads and writes the
/// structure's properties directly; this base carries what every structure has in common.
/// </summary>
public abstract class StructSchema<T, TBuilder> : Schema<T>, IStructSchema<T>
{
    private readonly MemberSchema[] members;
    private readonly Dictionary<string, MemberSchema> membersByName;

    private readonly RequiredMembers required;

    protected StructSchema(
        ShapeId id,
        IEnumerable<MemberSchema> members,
        IEnumerable<Trait>? traits = null
    )
        : base(id, ShapeKind.Structure, traits)
    {
        ArgumentNullException.ThrowIfNull(members);
        this.members = [.. members.Select(member => member.BindTo(id))];
        membersByName = this.members.ToDictionary(
            member => member.Name,
            member => member,
            StringComparer.Ordinal
        );
        required = new RequiredMembers(id, this.members, typeof(TBuilder));
    }

    public IReadOnlyList<MemberSchema> Members => members;

    public MemberSchema? GetMember(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return membersByName.TryGetValue(name, out var member) ? member : null;
    }

    public override void Write<TSerializer>(int member, T value, ref TSerializer serializer)
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteStruct(member, value, this);
        }
    }

    public override T Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadStruct(this);

    public abstract void SerializeMembers<TSerializer>(T value, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct;

    /// <summary>
    /// Sets the member at <paramref name="index"/> on <paramref name="builder"/>. Generated code
    /// implements it; readers call <see cref="ReadMember"/>, which also records the member as set.
    /// </summary>
    protected abstract void DeserializeMember<TDeserializer>(
        TBuilder builder,
        int index,
        ref TDeserializer deserializer
    )
        where TDeserializer : struct, IShapeDeserializer, allows ref struct;

    public abstract TBuilder CreateTypedBuilder();

    public abstract T Build(TBuilder builder);

    public T BuildEmpty() => Build(CreateTypedBuilder());

    /// <summary>
    /// Reads one member into <paramref name="builder"/> and records that the payload set it. Every
    /// reader goes through here rather than <see cref="DeserializeMember"/>, so
    /// <see cref="CompleteMembers"/> knows which required members arrived.
    /// </summary>
    public void ReadMember<TDeserializer>(
        TBuilder builder,
        int index,
        ref TDeserializer deserializer
    )
        where TDeserializer : struct, IShapeDeserializer, allows ref struct
    {
        MarkMemberSet(builder, index);
        DeserializeMember(builder, index, ref deserializer);
    }

    /// <summary>
    /// Records that a binding supplied a member without reading a value, such as an empty
    /// <c>@httpPayload</c>, which keeps the member's modeled default.
    /// </summary>
    public void MarkMemberSet(TBuilder builder, int index)
    {
        var ordinal = required.OrdinalOf(index);
        if (ordinal >= 0)
        {
            Presence(builder).MarkSet(ordinal);
        }
    }

    /// <summary>
    /// Finishes reading <paramref name="builder"/>: each required member no reader set, including
    /// one with a modeled default, throws <see cref="MissingRequiredMemberException"/>, as a server
    /// rejects it. Read <see cref="WireReadMode.Lenient"/>, as a client reads, it instead takes its
    /// zero value, Smithy's client error correction: <c>false</c>, <c>0</c>, an empty string,
    /// blob, list, or map, the epoch, a null document, an enum's unknown value, or a structure
    /// completed the same way. A member with a modeled default keeps it, and a union, which has no
    /// zero value, still throws. A null a payload sent for a member never sets it, so it counts as
    /// missing.
    /// </summary>
    public void CompleteMembers(TBuilder builder, WireReadMode mode)
    {
        if (required.Count == 0)
        {
            return;
        }

        var presence = Presence(builder);
        for (var ordinal = 0; ordinal < required.Count; ordinal++)
        {
            if (presence.IsSet(ordinal))
            {
                continue;
            }

            var index = required.IndexOf(ordinal);
            if (mode == WireReadMode.Strict)
            {
                throw new MissingRequiredMemberException(members[index].Name);
            }

            FillMissingMember(builder, index);
        }
    }

    /// <summary>
    /// Completes one member the payload left out as <see cref="CompleteMembers"/> does read
    /// <see cref="WireReadMode.Lenient"/>, whatever the reader's mode: it keeps its modeled default
    /// or takes its target's zero value, and counts as set. For a wire format that cannot tell an
    /// absent value from its zero value, where leaving the member out is how a sender writes zero.
    /// </summary>
    public void CompleteMember(TBuilder builder, int index)
    {
        MarkMemberSet(builder, index);
        FillMissingMember(builder, index);
    }

    // The constructor checked that a builder with required members to track is a StructBuilder.
    private static StructBuilder Presence(TBuilder builder) =>
        System.Runtime.CompilerServices.Unsafe.As<TBuilder, StructBuilder>(ref builder);

    /// <inheritdoc cref="IStructSchema{T}.BuildZeroValue"/>
    public T BuildZeroValue()
    {
        var builder = CreateTypedBuilder();
        CompleteMembers(builder, WireReadMode.Lenient);
        return Build(builder);
    }

    // A member with a modeled default already holds it; any other takes its target's zero value.
    private void FillMissingMember(TBuilder builder, int index)
    {
        if (members[index].HasDefault)
        {
            return;
        }

        var deserializer = new ZeroValueDeserializer(members[index].Name);
        DeserializeMember(builder, index, ref deserializer);
    }

    public void WriteEmpty<TSerializer>(int member, ref TSerializer serializer)
        where TSerializer : struct, IShapeSerializer, allows ref struct =>
        Write(member, BuildEmpty(), ref serializer);

    public TResult Accept<TResult>(IStructSchemaVisitor<T, TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }
}

/// <summary><c>smithy.api#Unit</c>: a structure with no members, and one value.</summary>
public sealed class UnitSchema : StructSchema<SmithyUnit, SmithyUnit>
{
    internal UnitSchema()
        : base(new ShapeId("smithy.api", "Unit"), []) { }

    public override SmithyUnit CreateTypedBuilder() => SmithyUnit.Value;

    public override SmithyUnit Build(SmithyUnit builder) => SmithyUnit.Value;

    public override void SerializeMembers<TSerializer>(
        SmithyUnit value,
        ref TSerializer serializer
    ) { }

    protected override void DeserializeMember<TDeserializer>(
        SmithyUnit builder,
        int index,
        ref TDeserializer deserializer
    ) { }
}

/// <summary>
/// A subset of a structure's members, as a protocol sees a structure once it has bound some members
/// elsewhere: the members it keeps are the ones the body codec reads and writes.
/// </summary>
public sealed class StructProjection<T, TBuilder>
{
    private readonly Dictionary<string, MemberSchema> membersByName;

    internal StructProjection(StructSchema<T, TBuilder> source, Func<MemberSchema, bool> include)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(include);
        Source = source;
        membersByName = source
            .Members.Where(include)
            .ToDictionary(member => member.Name, StringComparer.Ordinal);
    }

    public StructSchema<T, TBuilder> Source { get; }

    public MemberSchema? GetMember(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return membersByName.TryGetValue(name, out var member) ? member : null;
    }
}
