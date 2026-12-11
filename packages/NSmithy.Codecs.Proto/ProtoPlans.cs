using System.Collections.Frozen;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Proto;

/// <summary>What the Proto codec needs to know about one field: built once, read per value.</summary>
internal sealed class ProtoMemberPlan
{
    public ProtoMemberPlan(
        string name,
        int fieldNumber,
        Schema target,
        IReadOnlyDictionary<ShapeId, Trait> memberTraits,
        ProtoPlans plans,
        bool isRequired = false
    )
    {
        Name = name;
        IsRequired = isRequired;
        FieldNumber = fieldNumber;
        Target = target;
        var unwrapped = ProtoWire.Unwrap(target);
        Kind = unwrapped.Kind;
        IsInlinedUnion = ProtoWire.IsInlinedUnion(unwrapped);
        IsMessage =
            Kind
                is ShapeKind.Structure
                    or ShapeKind.Union
                    or ShapeKind.Timestamp
                    or ShapeKind.Document;
        Shape = plans.ForTarget(target);
        if (Kind is not (ShapeKind.List or ShapeKind.Set or ShapeKind.Map))
        {
            WireType = ProtoWire.WireTypeOf(Kind, memberTraits);
            Encoding = ProtoWire.IntEncodingOf(Kind, memberTraits);
        }

        if (Kind == ShapeKind.Enum)
        {
            EnumValues = ProtoWire.EnumValues(unwrapped);
            EnumOrdinals = ProtoWire.EnumOrdinals(unwrapped);
        }
    }

    /// <summary>The member's name in the model, used in error paths.</summary>
    public string Name { get; }

    public int FieldNumber { get; }

    /// <summary>Whether the member is a structure's <c>@required</c> member.</summary>
    public bool IsRequired { get; }

    public Schema Target { get; }

    public ShapeKind Kind { get; }

    public WireType WireType { get; }

    public ProtoWire.IntEncoding Encoding { get; }

    /// <summary>
    /// Whether a union member is written as its cases' fields in the enclosing message rather than
    /// as a nested message of its own.
    /// </summary>
    public bool IsInlinedUnion { get; }

    /// <summary>
    /// Whether the field is a proto message (structure, union, Timestamp, Value), which unlike a
    /// scalar has presence.
    /// </summary>
    public bool IsMessage { get; }

    /// <summary>
    /// Whether the field is a structure's singular message field, or an inlined union whose cases
    /// are fields of the structure, whose occurrences merge.
    /// </summary>
    public bool MergesOccurrences { get; private set; }

    internal void MarkStructureField() => MergesOccurrences = IsMessage;

    /// <summary>A string enum's values by proto ordinal minus one (0 is UNSPECIFIED).</summary>
    public string[]? EnumValues { get; }

    public FrozenDictionary<string, int>? EnumOrdinals { get; }

    /// <summary>The plan of the member's target when it is an aggregate.</summary>
    public ProtoShapePlan? Shape { get; }
}

/// <summary>The Proto codec's plan for one aggregate shape, indexed by member position.</summary>
internal sealed class ProtoShapePlan(ShapeKind kind, bool sparse)
{
    // Field numbers are usually small and dense, so a table indexed by number resolves a field in
    // one array read; the dictionary covers numbers too large for the table.
    private const int MaxTableFieldNumber = 256;
    private Dictionary<int, (int Member, int Case)> fields = [];
    private (int Member, int Case)[] fieldTable = [];

    public ShapeKind Kind { get; } = kind;

    /// <summary>Whether a map's values are google.protobuf.Value, so they can be null.</summary>
    public bool Sparse { get; } = sparse;

    public ProtoMemberPlan[] Members { get; set; } = [];

    /// <summary>
    /// Required members whose field is a proto3 scalar, which a sender leaves off the wire when it
    /// holds its zero value, so absent means zero rather than missing.
    /// </summary>
    public int[] RequiredScalars { get; private set; } = [];

    /// <summary>A structure's singular message fields and inlined unions, whose occurrences merge.</summary>
    public int[] Messages { get; private set; } = [];

    /// <summary>Whether a list's elements are packed into one length-delimited field.</summary>
    public bool Packed { get; private set; }

    /// <summary>
    /// Derives the field tables from <see cref="Members"/>. Runs once the whole graph is built,
    /// because an inlined union's cases are fields of this message and the union may be reached
    /// through a cycle that is still being built when this plan's members are.
    /// </summary>
    public void Index()
    {
        var members = Members;
        RequiredScalars =
        [
            .. Enumerable
                .Range(0, members.Length)
                .Where(index =>
                    members[index] is { IsRequired: true, IsMessage: false } member
                    && member.Kind is not (ShapeKind.List or ShapeKind.Set or ShapeKind.Map)
                ),
        ];
        if (Kind == ShapeKind.Structure)
        {
            foreach (var member in members)
            {
                member.MarkStructureField();
            }

            Messages =
            [
                .. Enumerable
                    .Range(0, members.Length)
                    .Where(index => members[index].MergesOccurrences),
            ];
        }

        Packed =
            Kind is ShapeKind.List or ShapeKind.Set && ProtoWire.IsPackableScalar(members[0].Kind);
        fields = [];
        for (var index = 0; index < members.Length; index++)
        {
            var member = members[index];
            if (member.IsInlinedUnion)
            {
                // An inlined union's cases are fields of this message.
                var cases = member.Shape!.Members;
                for (var @case = 0; @case < cases.Length; @case++)
                {
                    AddField(cases[@case].FieldNumber, index, @case);
                }
            }
            else
            {
                AddField(member.FieldNumber, index, -1);
            }
        }

        var largest = fields.Count == 0 ? 0 : fields.Keys.Max();
        fieldTable = new (int Member, int Case)[Math.Min(largest, MaxTableFieldNumber) + 1];
        Array.Fill(fieldTable, (-1, -1));
        foreach (var (number, field) in fields)
        {
            if (number <= MaxTableFieldNumber)
            {
                fieldTable[number] = field;
            }
        }
    }

    /// <summary>The member, and for an inlined union the case, a field number belongs to.</summary>
    public bool TryGetField(int fieldNumber, out (int Member, int Case) field)
    {
        if ((uint)fieldNumber < (uint)fieldTable.Length)
        {
            field = fieldTable[fieldNumber];
            return field.Member >= 0;
        }

        return fields.TryGetValue(fieldNumber, out field);
    }

    private void AddField(int fieldNumber, int member, int @case)
    {
        if (!fields.TryAdd(fieldNumber, (member, @case)))
        {
            throw new InvalidOperationException($"Duplicate protobuf field number {fieldNumber}.");
        }
    }
}

/// <summary>
/// Builds and memoizes plans. Every codec of the factory shares one instance, so a shape is planned
/// once however many codecs reach it.
/// </summary>
internal sealed class ProtoPlans
{
    // Codecs are compiled concurrently, each build inside the cache's lock.
    private readonly SchemaPlanCache<ProtoShapePlan> plans = new(built =>
    {
        foreach (var plan in built)
        {
            plan.Index();
        }
    });

    /// <summary>The plan for a top-level message, which is no field of anything.</summary>
    public ProtoMemberPlan ForRoot(Schema schema)
    {
        var kind = ProtoWire.Unwrap(schema).Kind;
        if (kind is not (ShapeKind.Structure or ShapeKind.Union))
        {
            throw new InvalidOperationException(
                "Protobuf messages must be backed by a structure or union schema."
            );
        }

        return plans.Build(() =>
            new ProtoMemberPlan(schema.Id.Name, 0, schema, new Dictionary<ShapeId, Trait>(), this)
        );
    }

    /// <summary>
    /// The plan for a field's target, or null when the target is a simple shape. Called inside a
    /// build.
    /// </summary>
    internal ProtoShapePlan? ForTarget(Schema target)
    {
        var resolved = ProtoWire.Unwrap(target);
        if (
            resolved.Kind
                is not (
                    ShapeKind.Structure
                    or ShapeKind.Union
                    or ShapeKind.List
                    or ShapeKind.Set
                    or ShapeKind.Map
                )
            || resolved is IEventStreamSchema
        )
        {
            return null;
        }

        if (plans.TryGet(resolved, out var existing))
        {
            return existing;
        }

        // Registered before its members are built, so a shape that reaches itself links back to
        // this plan rather than recursing forever.
        var plan = new ProtoShapePlan(resolved.Kind, ProtoWire.IsSparse(resolved));
        plans.Add(resolved, plan);
        plan.Members = resolved switch
        {
            IStructSchema structure =>
            [
                .. structure.Members.Select(
                    (member, index) =>
                        new ProtoMemberPlan(
                            member.Name,
                            member.Target.Resolved is var memberTarget
                            && ProtoWire.IsInlinedUnion(ProtoWire.Unwrap(memberTarget))
                                ? 0
                                : ProtoWire.FieldNumber(member.Id, member.MemberTraits, index),
                            member.Target,
                            member.MemberTraits,
                            this,
                            member.IsRequired
                        )
                ),
            ],
            IListSchema list =>
            [
                new ProtoMemberPlan(
                    list.ElementMember.Name,
                    0,
                    list.ElementMember.Target,
                    list.ElementMember.MemberTraits,
                    this
                ),
            ],
            IMapSchema map =>
            [
                new ProtoMemberPlan(
                    map.KeyMember.Name,
                    1,
                    map.KeyMember.Target,
                    map.KeyMember.MemberTraits,
                    this
                ),
                new ProtoMemberPlan(
                    map.ValueMember.Name,
                    2,
                    map.ValueMember.Target,
                    map.ValueMember.MemberTraits,
                    this
                ),
            ],
            IUnionSchema union =>
            [
                .. union.Cases.Select(
                    (@case, index) =>
                        new ProtoMemberPlan(
                            @case.Name,
                            ProtoWire.FieldNumber(@case.Id, @case.MemberTraits, index),
                            @case.Target,
                            @case.MemberTraits,
                            this
                        )
                ),
            ],
            _ => [],
        };
        return plan;
    }
}
