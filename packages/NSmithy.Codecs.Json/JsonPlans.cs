using System.Text;
using System.Text.Json;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Json;

/// <summary>What the JSON codec needs to know about one member: built once, read per value.</summary>
internal sealed class JsonMemberPlan(
    string name,
    string wireName,
    bool isRequired,
    Schema target,
    Func<ShapeId, Trait?> getTrait,
    JsonPlans plans
)
{
    /// <summary>The member's name in the model, used in error paths.</summary>
    public string Name { get; } = name;

    public string WireName { get; } = wireName;

    public JsonEncodedText EncodedName { get; } = JsonEncodedText.Encode(wireName);

    public byte[] Utf8Name { get; } = Encoding.UTF8.GetBytes(wireName);

    public bool IsRequired { get; } = isRequired;

    public Schema Target { get; } = target;

    public string TimestampFormat { get; } =
        plans.HonorTimestampFormatTrait ? Json.TimestampFormat.Resolve(getTrait) : "epoch-seconds";

    /// <summary>Whether a <c>bigInteger</c> or <c>bigDecimal</c> value is a JSON string.</summary>
    public bool BigNumbersAsStrings { get; } = plans.BigNumbersAsStrings;

    /// <summary>The plan of the member's target when it is an aggregate.</summary>
    public JsonShapePlan? Shape { get; } = plans.ForTarget(target);

    /// <summary>An entry written ahead of a top-level structure's members; only a root has one.</summary>
    public KeyValuePair<string, string>? Discriminator { get; init; }
}

/// <summary>The JSON codec's plan for one aggregate shape, indexed by member position.</summary>
internal sealed class JsonShapePlan(ShapeKind kind, bool sparse)
{
    public ShapeKind Kind { get; } = kind;

    /// <summary>Whether a list or map may hold nulls.</summary>
    public bool Sparse { get; } = sparse;

    public JsonMemberPlan[] Members { get; set; } = [];

    /// <summary>Members a projection excludes; null when every member is written and read.</summary>
    public bool[]? Excluded { get; init; }

    /// <summary>The discriminator property of an <c>@alloy#discriminated</c> union.</summary>
    public string? Discriminator { get; set; }

    /// <summary><see cref="Discriminator"/> as UTF-8, to match against property names.</summary>
    public byte[]? Utf8Discriminator { get; set; }

    /// <summary>The <c>@alloy#jsonUnknown</c> case of an open union, or -1.</summary>
    public int UnknownCase { get; set; } = -1;

    public bool IsOpenUnion => Discriminator is not null || UnknownCase >= 0;

    public bool IsIncluded(int member) => Excluded is null || !Excluded[member];

    public int IndexOf(ref Utf8JsonReader reader)
    {
        for (var index = 0; index < Members.Length; index++)
        {
            if (reader.ValueTextEquals(Members[index].Utf8Name))
            {
                return index;
            }
        }

        return -1;
    }

    public int IndexOf(string wireName)
    {
        for (var index = 0; index < Members.Length; index++)
        {
            if (string.Equals(Members[index].WireName, wireName, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>A copy that excludes every member <paramref name="include"/> rejects.</summary>
    public JsonShapePlan Project(Func<string, bool> include) =>
        new(Kind, Sparse)
        {
            Members = Members,
            Excluded = [.. Members.Select(member => !include(member.Name))],
        };
}

/// <summary>
/// Builds and memoizes plans for one codec configuration. Every codec of a factory shares one
/// instance, so a shape is planned once however many codecs reach it.
/// </summary>
internal sealed class JsonPlans(
    bool honorJsonNameTrait,
    bool honorTimestampFormatTrait = true,
    bool bigNumbersAsStrings = false
)
{
    public bool HonorTimestampFormatTrait { get; } = honorTimestampFormatTrait;

    public bool BigNumbersAsStrings { get; } = bigNumbersAsStrings;

    private static readonly ShapeId SparseTrait = new("smithy.api", "sparse");
    private static readonly ShapeId JsonNameTrait = new("smithy.api", "jsonName");
    private static readonly ShapeId AlloyDiscriminatedTrait = new("alloy", "discriminated");
    private static readonly ShapeId AlloyJsonUnknownTrait = new("alloy", "jsonUnknown");

    // Smithy's own form of alloy#discriminated, with the same wire shape.
    private static readonly ShapeId DiscriminatedTrait = new("smithy.api", "discriminated");

    // Codecs are compiled concurrently, each build inside the cache's lock.
    private readonly SchemaPlanCache<JsonShapePlan> plans = new();

    /// <summary>The plan for a top-level value, which is no member of anything.</summary>
    public JsonMemberPlan ForRoot(
        Schema schema,
        IReadOnlyDictionary<ShapeId, Trait>? traits,
        KeyValuePair<string, string>? discriminator = null
    ) =>
        plans.Build(() =>
            new JsonMemberPlan(
                schema.Id.Name,
                schema.Id.Name,
                isRequired: true,
                schema,
                id =>
                    traits is not null && traits.TryGetValue(id, out var trait)
                        ? trait
                        : schema.Resolved.GetTrait(id),
                this
            )
            {
                Discriminator = discriminator,
            }
        );

    /// <summary>
    /// The plan for a structure that excludes every member <paramref name="include"/> rejects. Only
    /// the source plan is built under the cache's lock; the projection's mask is computed after.
    /// </summary>
    public JsonShapePlan ForProjection(Schema source, Func<string, bool> include) =>
        plans.Build(() => ForTarget(source)!).Project(include);

    /// <summary>
    /// The plan for a member's target, or null when the target is a simple shape. Called inside a
    /// build.
    /// </summary>
    internal JsonShapePlan? ForTarget(Schema target)
    {
        var resolved = Unwrap(target);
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
        var plan = new JsonShapePlan(resolved.Kind, resolved.HasTrait(SparseTrait));
        plans.Add(resolved, plan);
        plan.Members = resolved switch
        {
            IStructSchema structure => [.. structure.Members.Select(Member)],
            IListSchema list => [Member(list.ElementMember)],
            IMapSchema map => [Member(map.KeyMember), Member(map.ValueMember)],
            IUnionSchema union => [.. union.Cases.Select(Case)],
            _ => [],
        };
        if (resolved is IUnionSchema unionSchema)
        {
            if (
                resolved.Traits.TryGetValue(DiscriminatedTrait, out var discriminated)
                || resolved.Traits.TryGetValue(AlloyDiscriminatedTrait, out discriminated)
            )
            {
                plan.Discriminator = discriminated.Value.AsString();
                plan.Utf8Discriminator = Encoding.UTF8.GetBytes(plan.Discriminator);
            }

            for (var index = 0; index < unionSchema.Cases.Count; index++)
            {
                if (unionSchema.Cases[index].MemberTraits.ContainsKey(AlloyJsonUnknownTrait))
                {
                    plan.UnknownCase = index;
                }
            }
        }

        return plan;
    }

    private JsonMemberPlan Member(MemberSchema member) =>
        new(
            member.Name,
            WireName(member.MemberTraits, member.Name),
            member.IsRequired,
            member.Target,
            member.GetTrait,
            this
        );

    private JsonMemberPlan Case(MemberSchema @case) =>
        new(
            @case.Name,
            WireName(@case.MemberTraits, @case.Name),
            isRequired: true,
            @case.Target,
            @case.GetTrait,
            this
        );

    private string WireName(IReadOnlyDictionary<ShapeId, Trait> traits, string name) =>
        honorJsonNameTrait && traits.TryGetValue(JsonNameTrait, out var trait)
            ? trait.Value.AsString()
            : name;

    private static Schema Unwrap(Schema schema)
    {
        var resolved = schema.Resolved;
        return resolved is INullableSchema nullable ? nullable.Target.Resolved : resolved;
    }
}
