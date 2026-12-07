using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Cbor;

/// <summary>What the CBOR codec needs to know about one member: built once, read per value.</summary>
internal sealed class CborMemberPlan(string name, bool isRequired, Schema target, CborPlans plans)
{
    public string Name { get; } = name;

    public bool IsRequired { get; } = isRequired;

    public Schema Target { get; } = target;

    /// <summary>The plan of the member's target when it is an aggregate.</summary>
    public CborShapePlan? Shape { get; } = plans.ForTarget(target);

    /// <summary>An entry written ahead of a top-level structure's members; only a root has one.</summary>
    public KeyValuePair<string, string>? Discriminator { get; init; }
}

/// <summary>The CBOR codec's plan for one aggregate shape, indexed by member position.</summary>
internal sealed class CborShapePlan(ShapeKind kind, bool sparse)
{
    private Dictionary<string, int> indexes = [];

    public ShapeKind Kind { get; } = kind;

    /// <summary>Whether a list or map may hold nulls.</summary>
    public bool Sparse { get; } = sparse;

    public CborMemberPlan[] Members { get; private set; } = [];

    /// <summary>Members a projection excludes; null when every member is written and read.</summary>
    public bool[]? Excluded { get; private init; }

    public void SetMembers(CborMemberPlan[] members)
    {
        Members = members;
        indexes = [];
        for (var index = 0; index < members.Length; index++)
        {
            indexes.TryAdd(members[index].Name, index);
        }
    }

    public bool IsIncluded(int member) => Excluded is null || !Excluded[member];

    public int IndexOf(string name) => indexes.TryGetValue(name, out var index) ? index : -1;

    /// <summary>
    /// A copy that excludes every member <paramref name="include"/> rejects. It shares this plan's
    /// members and their index; only the exclusion mask is its own.
    /// </summary>
    public CborShapePlan Project(Func<string, bool> include) =>
        new(Kind, Sparse)
        {
            Members = Members,
            indexes = indexes,
            Excluded = [.. Members.Select(member => !include(member.Name))],
        };
}

/// <summary>
/// Builds and memoizes plans. Every codec of the factory shares one instance, so a shape is
/// planned once however many codecs reach it.
/// </summary>
internal sealed class CborPlans
{
    private static readonly ShapeId SparseTrait = new("smithy.api", "sparse");

    // Codecs are compiled concurrently, each build inside the cache's lock.
    private readonly SchemaPlanCache<CborShapePlan> plans = new();

    /// <summary>The plan for a top-level value, which is no member of anything.</summary>
    public CborMemberPlan ForRoot(
        Schema schema,
        KeyValuePair<string, string>? discriminator = null
    ) =>
        plans.Build(() =>
            new CborMemberPlan(schema.Id.Name, isRequired: true, schema, this)
            {
                Discriminator = discriminator,
            }
        );

    /// <summary>
    /// The plan for a structure that excludes every member <paramref name="include"/> rejects. Only
    /// the source plan is built under the cache's lock; the projection's mask is computed after.
    /// </summary>
    public CborShapePlan ForProjection(Schema source, Func<string, bool> include) =>
        plans.Build(() => ForTarget(source)!).Project(include);

    /// <summary>
    /// The plan for a member's target, or null when the target is a simple shape. Called inside a
    /// build.
    /// </summary>
    internal CborShapePlan? ForTarget(Schema target)
    {
        var resolved = target.Resolved;
        if (resolved is INullableSchema nullable)
        {
            resolved = nullable.Target.Resolved;
        }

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
        var plan = new CborShapePlan(resolved.Kind, resolved.HasTrait(SparseTrait));
        plans.Add(resolved, plan);
        plan.SetMembers(
            resolved switch
            {
                IStructSchema structure => [.. structure.Members.Select(Member)],
                IListSchema list => [Member(list.ElementMember)],
                IMapSchema map => [Member(map.KeyMember), Member(map.ValueMember)],
                IUnionSchema union =>
                [
                    .. union.Cases.Select(@case => new CborMemberPlan(
                        @case.Name,
                        isRequired: true,
                        @case.Target,
                        this
                    )),
                ],
                _ => [],
            }
        );
        return plan;
    }

    private CborMemberPlan Member(MemberSchema member) =>
        new(member.Name, member.IsRequired, member.Target, this);
}
