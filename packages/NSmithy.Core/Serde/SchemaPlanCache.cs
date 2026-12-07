using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace NSmithy.Core.Serde;

/// <summary>
/// Memoizes one plan per shape for every compile that shares the cache, such as all codecs of one
/// factory, so a shape reached by many operations is planned once.
/// <para>
/// Plans are read and registered inside <see cref="Build{TResult}"/>, which holds the cache's lock
/// for the whole build. A plan is registered before its members are built, so a shape that reaches
/// itself links back to it; holding the lock means no other thread sees a plan still being built.
/// When a build throws, every plan it registered is discarded. Plans are held weakly by shape, so
/// a cache does not keep a collectible assembly's schemas alive.
/// </para>
/// <para>
/// Like <see cref="SchemaCompilationCache"/>, the key is <see cref="Schema.Resolved"/>.
/// </para>
/// </summary>
/// <param name="completeBuild">
/// Runs at the end of each outermost build with the plans it registered, before the lock is
/// released: for anything that needs the whole graph, such as a property derived across a cycle.
/// </param>
public sealed class SchemaPlanCache<TPlan>(Action<IReadOnlyList<TPlan>>? completeBuild = null)
    where TPlan : class
{
    private readonly Lock gate = new();
    private readonly ConditionalWeakTable<Schema, TPlan> plans = [];
    private readonly List<KeyValuePair<Schema, TPlan>> added = [];
    private int depth;

    /// <summary>
    /// Runs <paramref name="build"/> with the cache to itself. Builds nest: only the outermost
    /// completes or discards the plans registered within it.
    /// </summary>
    public TResult Build<TResult>(Func<TResult> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        lock (gate)
        {
            if (depth > 0)
            {
                return build();
            }

            depth++;
            try
            {
                var result = build();
                if (completeBuild is not null && added.Count > 0)
                {
                    completeBuild([.. added.Select(entry => entry.Value)]);
                }

                return result;
            }
            catch
            {
                foreach (var (schema, _) in added)
                {
                    plans.Remove(schema);
                }

                throw;
            }
            finally
            {
                added.Clear();
                depth--;
            }
        }
    }

    /// <summary>The plan already registered for <paramref name="schema"/>, if any.</summary>
    public bool TryGet(Schema schema, [MaybeNullWhen(false)] out TPlan plan)
    {
        ArgumentNullException.ThrowIfNull(schema);
        EnsureBuilding();
        return plans.TryGetValue(schema.Resolved, out plan);
    }

    /// <summary>
    /// Registers <paramref name="plan"/> for <paramref name="schema"/>. Register a plan before
    /// building its members, so a shape that reaches itself links back to it.
    /// </summary>
    public void Add(Schema schema, TPlan plan)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(plan);
        EnsureBuilding();
        var resolved = schema.Resolved;
        plans.Add(resolved, plan);
        added.Add(new(resolved, plan));
    }

    // Plans are read and registered only inside Build, under the lock.
    private void EnsureBuilding()
    {
        if (!gate.IsHeldByCurrentThread)
        {
            throw new InvalidOperationException("Plans are used inside SchemaPlanCache.Build.");
        }
    }
}
