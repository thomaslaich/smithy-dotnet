using System.Reflection;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace Conformance.Shared;

/// <summary>
/// Picks the generated type for a Smithy shape when several fixture services generate types of
/// the same name into one assembly, such as an <c>EmptyInputOutput</c> operation in both the
/// protocol service and the corpus service.
/// </summary>
internal static class GeneratedTypes
{
    /// <summary>
    /// Whether a type was generated from the namespace of <paramref name="shapeId"/>. C#
    /// namespaces are the Smithy namespace in Pascal case, behind a projection's
    /// <c>baseNamespace</c>, so dots and case are ignored.
    /// </summary>
    public static bool BelongsTo(Type type, string shapeId)
    {
        var smithyNamespace = shapeId.Split('#')[0].Replace(".", "", StringComparison.Ordinal);
        var csharpNamespace = (type.Namespace ?? "").Replace(".", "", StringComparison.Ordinal);
        return csharpNamespace.EndsWith(smithyNamespace, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The only candidate, or the only one from the namespace of <paramref name="shapeId"/>.
    /// </summary>
    public static T Pick<T>(
        IReadOnlyList<T> candidates,
        Func<T, Type> typeOf,
        string shapeId,
        string what
    )
    {
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var matching = candidates.Where(c => BelongsTo(typeOf(c), shapeId)).ToList();
        return matching.Count == 1
            ? matching[0]
            : throw new InvalidOperationException(
                $"Expected one generated {what} for {shapeId} but found {candidates.Count}, "
                    + $"{matching.Count} of them in its namespace."
            );
    }

    /// <summary>
    /// The schema on a type's generated companion <c>{Type}Schema</c> class. A union case is a
    /// nested record deriving from its union, so base types are searched too: without that a
    /// union case read as a structure and none of its value was compared.
    /// </summary>
    public static Schema? SchemaOf(Type type)
    {
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            // A nested type, such as a union case, has no companion of its own, and its simple
            // name may be another shape's (a `pizza` case beside a `Pizza` structure).
            if (t.IsNested)
            {
                continue;
            }

            var schemaType = t.Assembly.GetType($"{t.Namespace}.Schemas.{t.Name}Schema");
            var schemaProperty = schemaType?.GetProperty(
                "Schema",
                BindingFlags.Public | BindingFlags.Static
            );
            if (schemaProperty?.GetValue(null) is Schema schema)
            {
                return schema;
            }
        }

        return null;
    }

    public static ShapeKind? KindOf(Type type) => SchemaOf(type)?.Kind;

    /// <summary>
    /// The modeled member name of the case a union value holds. A case class is not always named
    /// after its member (`value` becomes `ValueCase`), so the union's schema says which it is.
    /// </summary>
    public static string UnionCaseName(object value)
    {
        var schema =
            SchemaOf(value.GetType())
            ?? throw new InvalidOperationException($"{value.GetType()} has no schema.");
        var caseOf = schema
            .GetType()
            .GetMethods()
            .Single(m => m.Name == "CaseOf" && m.GetParameters().Length == 1);
        var index = (int)caseOf.Invoke(schema, [value])!;
        return ((IUnionSchema)schema).Cases[index].Name;
    }
}
