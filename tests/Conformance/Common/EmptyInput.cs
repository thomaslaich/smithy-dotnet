using System.Reflection;
using NSmithy.Core;

namespace Conformance.Shared;

/// <summary>
/// The smallest valid instance of a generated input, for response tests, where the request only
/// has to be sent. Required members get a value so their null guards pass, and so do the input's
/// own simple members, so that a request with URI labels can still be built.
/// </summary>
internal static class EmptyInput
{
    public static object Build(Type inputType) => BuildDefault(inputType, depth: 0)!;

    private static object? BuildDefault(Type type, int depth)
    {
        if (depth > 6)
            return null;
        if (type == typeof(string))
            return string.Empty;
        if (type.IsValueType)
        {
            // Smithy enums are generated as readonly record structs whose Value property is set
            // only by static instances. Pick the first static instance so the codec can read a
            // non-null Value.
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
        // IEnumerable<T> / IReadOnlyList<T> / etc. ctor parameters: hand back an empty array.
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
        // Abstract type (e.g. a Smithy union base): pick the first concrete subclass declared
        // in the same assembly so we can satisfy the ctor's null-guard.
        if (type.IsAbstract)
        {
            var concrete = type
                .Assembly.GetTypes()
                .FirstOrDefault(t => !t.IsAbstract && type.IsAssignableFrom(t));
            return concrete is null ? null : BuildDefault(concrete, depth + 1);
        }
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
                p.HasDefaultValue && !(depth == 0 && IsSimple(parameterType))
                    ? p.DefaultValue
                    : BuildDefault(parameterType, depth + 1);
        }
        return ctor.Invoke(args);
    }

    private static bool IsSimple(Type type) => type == typeof(string) || type.IsValueType;
}
