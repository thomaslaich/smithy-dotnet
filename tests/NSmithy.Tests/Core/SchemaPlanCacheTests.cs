using NSmithy.Core.Serde;
using Nsmithy.Tests.Validation.Schemas;

namespace NSmithy.Tests.Core;

public sealed class SchemaPlanCacheTests
{
    private sealed class Plan(Schema schema)
    {
        public Schema Schema { get; } = schema;
    }

    [Fact]
    public void BuildReusesAPlanAcrossBuilds()
    {
        var cache = new SchemaPlanCache<Plan>();

        var first = cache.Build(() => GetOrAdd(cache, NoteSchema.Schema));
        var second = cache.Build(() => GetOrAdd(cache, NoteSchema.Schema));

        Assert.Same(first, second);
    }

    [Fact]
    public void PlansAreKeyedByTheResolvedSchema()
    {
        var cache = new SchemaPlanCache<Plan>();

        var direct = cache.Build(() => GetOrAdd(cache, NoteSchema.Schema));
        var lazy = cache.Build(() => GetOrAdd(cache, Schemas.Lazy(() => NoteSchema.Schema)));

        Assert.Same(direct, lazy);
    }

    [Fact]
    public void PlansAreUsedOnlyInsideABuild()
    {
        var cache = new SchemaPlanCache<Plan>();

        Assert.Throws<InvalidOperationException>(() => cache.TryGet(NoteSchema.Schema, out _));
        Assert.Throws<InvalidOperationException>(() =>
            cache.Add(NoteSchema.Schema, new Plan(NoteSchema.Schema))
        );
    }

    [Fact]
    public void AFailedBuildDiscardsThePlansItAdded()
    {
        var cache = new SchemaPlanCache<Plan>();

        Assert.Throws<InvalidOperationException>(() =>
            cache.Build<Plan>(() =>
            {
                GetOrAdd(cache, NoteSchema.Schema);
                throw new InvalidOperationException("unsupported shape");
            })
        );

        Assert.False(cache.Build(() => cache.TryGet(NoteSchema.Schema, out _)));
    }

    [Fact]
    public void ANestedBuildThatFailsFailsTheOutermostBuildEvenWhenCaught()
    {
        var cache = new SchemaPlanCache<Plan>();

        Assert.Throws<InvalidOperationException>(() =>
            cache.Build(() =>
            {
                try
                {
                    cache.Build<Plan>(() =>
                    {
                        // A placeholder whose members never get built.
                        GetOrAdd(cache, TreeNodeSchema.Schema);
                        throw new InvalidOperationException("unsupported shape");
                    });
                }
                catch (InvalidOperationException) { }

                return GetOrAdd(cache, NoteSchema.Schema);
            })
        );

        Assert.False(cache.Build(() => cache.TryGet(TreeNodeSchema.Schema, out _)));
        Assert.False(cache.Build(() => cache.TryGet(NoteSchema.Schema, out _)));
    }

    [Fact]
    public void CompleteBuildCannotRegisterPlans()
    {
        SchemaPlanCache<Plan>? cache = null;
        cache = new SchemaPlanCache<Plan>(_ => GetOrAdd(cache!, TreeNodeSchema.Schema));

        Assert.Throws<InvalidOperationException>(() =>
            cache.Build(() => GetOrAdd(cache, NoteSchema.Schema))
        );

        Assert.False(cache.Build(() => cache.TryGet(TreeNodeSchema.Schema, out _)));
        Assert.False(cache.Build(() => cache.TryGet(NoteSchema.Schema, out _)));
    }

    [Fact]
    public void CompleteBuildSeesThePlansOfOneOutermostBuild()
    {
        var completed = new List<IReadOnlyList<Plan>>();
        var cache = new SchemaPlanCache<Plan>(completed.Add);

        cache.Build(() =>
        {
            GetOrAdd(cache, NoteSchema.Schema);
            return cache.Build(() => GetOrAdd(cache, TreeNodeSchema.Schema));
        });
        cache.Build(() => GetOrAdd(cache, NoteSchema.Schema));

        var plans = Assert.Single(completed);
        Assert.Equal(
            [NoteSchema.Schema, TreeNodeSchema.Schema],
            plans.Select(plan => plan.Schema).ToArray()
        );
    }

    [Fact]
    public void ConcurrentBuildsShareOnePlan()
    {
        var created = 0;
        var cache = new SchemaPlanCache<Plan>();

        var plans = new Plan[64];
        Parallel.For(
            0,
            plans.Length,
            index =>
                plans[index] = cache.Build(() =>
                {
                    if (cache.TryGet(NoteSchema.Schema, out var existing))
                    {
                        return existing;
                    }

                    Interlocked.Increment(ref created);
                    var plan = new Plan(NoteSchema.Schema);
                    cache.Add(NoteSchema.Schema, plan);
                    return plan;
                })
        );

        Assert.Equal(1, created);
        Assert.All(plans, plan => Assert.Same(plans[0], plan));
    }

    private static Plan GetOrAdd(SchemaPlanCache<Plan> cache, Schema schema)
    {
        if (cache.TryGet(schema, out var existing))
        {
            return existing;
        }

        var plan = new Plan(schema.Resolved);
        cache.Add(schema, plan);
        return plan;
    }
}
