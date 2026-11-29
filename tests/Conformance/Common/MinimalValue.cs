using System.Reflection;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace Conformance.Shared;

/// <summary>
/// The smallest valid instance of a generated type, for where a test needs a value but makes no
/// claim about it: the input a response test sends, or the output a request test's handler
/// returns. Required members get a value so their null guards pass.
/// </summary>
internal static class MinimalValue
{
    /// <summary>
    /// An input whose top-level simple members are set too, so that a request with URI labels
    /// can still be built and routed.
    /// </summary>
    public static object Input(Type type) => BuildDefault(type, depth: 0, fillTopLevel: true)!;

    /// <summary>
    /// An output that leaves optional members unset: a value the handler did not choose, such as
    /// an <c>@httpResponseCode</c> of 0, would become the response.
    /// </summary>
    public static object Output(Type type) => BuildDefault(type, depth: 0, fillTopLevel: false)!;

    private static object? BuildDefault(Type type, int depth, bool fillTopLevel = false)
    {
        if (depth > 6)
            return null;
        // Non-empty, so a URI label routes: an empty one turns `/a/{x}/b` into `/a//b`.
        if (type == typeof(string))
            return "x";
        if (type.IsEnum)
        {
            // An intEnum has only its declared members, and 0 is rarely one of them.
            var members = Enum.GetValues(type);
            if (members.Length > 0)
                return members.GetValue(0);
        }
        if (type.IsValueType)
        {
            // A string enum is a record struct whose Value only its static instances set.
            if (GeneratedTypes.KindOf(type) == ShapeKind.Enum)
            {
                var instance = type.GetProperties(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(p => p.PropertyType == type)
                    ?.GetValue(null);
                if (instance is not null)
                    return instance;
            }
            return Activator.CreateInstance(type);
        }
        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            if (
                def == typeof(IEnumerable<>)
                || def == typeof(IReadOnlyList<>)
                || def == typeof(IList<>)
                || def == typeof(ICollection<>)
                || def == typeof(IReadOnlyCollection<>)
                || def == typeof(List<>)
            )
            {
                return Array.CreateInstance(type.GetGenericArguments()[0], 0);
            }
            if (
                def == typeof(IDictionary<,>)
                || def == typeof(IReadOnlyDictionary<,>)
                || def == typeof(Dictionary<,>)
            )
            {
                return Activator.CreateInstance(
                    typeof(Dictionary<,>).MakeGenericType(type.GetGenericArguments())
                );
            }
        }
        if (type.IsAbstract)
            return BuildUnion(type, depth);

        // Generated structures and list/map wrappers expose a single most-arity public ctor.
        var ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();
        if (ctor is null)
            return null;
        var parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            var parameterType = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            args[i] =
                p.HasDefaultValue && !(fillTopLevel && depth == 0 && IsSimple(parameterType))
                    ? p.DefaultValue
                    : BuildDefault(parameterType, depth + 1);
        }
        return ctor.Invoke(args);
    }

    /// <summary>
    /// A union is an abstract base with one record per case and an open <c>Unknown</c> case. Pick
    /// a case that survives a round trip: a simple payload first, never the unknown case, and a
    /// document last, since a default document is null.
    /// </summary>
    private static object? BuildUnion(Type type, int depth)
    {
        var cases = type
            .Assembly.GetTypes()
            .Where(t =>
                !t.IsAbstract
                && type.IsAssignableFrom(t)
                && !t.Name.Contains("Unknown", StringComparison.Ordinal)
            )
            .OrderBy(CasePreference);
        foreach (var unionCase in cases)
        {
            var built = BuildDefault(unionCase, depth + 1);
            if (built is not null)
                return built;
        }
        return null;
    }

    private static int CasePreference(Type caseType)
    {
        var ctor = caseType
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();
        var parameters = ctor?.GetParameters() ?? [];
        if (parameters.Length != 1)
            return 4;
        var payload = parameters[0].ParameterType;
        if (payload == typeof(Document))
            return 3;
        return IsSimple(payload) ? 0 : 1;
    }

    private static bool IsSimple(Type type) => type == typeof(string) || type.IsValueType;
}
