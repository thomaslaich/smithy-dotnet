using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace Conformance.Shared;

/// <summary>
/// Builds a generated value from the <c>params</c> of a Smithy protocol test: the input a client
/// sends, or the output or error a server handler returns. It reflects over the generated types:
///   * structures: one primary constructor whose parameters are the members;
///   * string enums: a <c>readonly record struct</c> with a <c>(string Value)</c> constructor;
///   * int enums: a C# <c>enum</c>;
///   * unions: an abstract record with one <c>From{Member}</c> factory per case;
///   * list and map shapes: wrapper records over the collection.
/// Anything else throws, so a new pattern fails visibly instead of binding wrongly.
/// </summary>
internal static class ParamBinder
{
    public static object? Bind(Type targetType, JsonNode? value)
    {
        if (value is null)
            return null;

        var underlying = Nullable.GetUnderlyingType(targetType);
        if (underlying is not null)
            return Bind(underlying, value);

        if (targetType == typeof(string))
            return (string)value!;
        if (targetType == typeof(bool))
            return (bool)value!;
        if (targetType == typeof(sbyte))
            return (sbyte)(int)value!;
        if (targetType == typeof(byte))
            return (byte)(int)value!;
        if (targetType == typeof(short))
            return (short)value!;
        if (targetType == typeof(int))
            return (int)value!;
        if (targetType == typeof(long))
            return (long)value!;
        if (targetType == typeof(float))
            return (float)ParseDouble(value);
        if (targetType == typeof(double))
            return ParseDouble(value);
        if (targetType == typeof(decimal))
            return (decimal)value!;
        if (targetType == typeof(BigInteger))
            return BigInteger.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);
        // A fixture gives a blob as literal text, never base64: a value that happens to be valid
        // base64 must not be decoded.
        if (targetType == typeof(byte[]))
            return System.Text.Encoding.UTF8.GetBytes((string)value!);
        if (targetType == typeof(Stream))
            return new MemoryStream((byte[])Bind(typeof(byte[]), value)!, writable: false);
        if (targetType == typeof(Document))
            return BindDocument(value);
        if (targetType == typeof(SmithyUnit))
            return SmithyUnit.Value;
        if (targetType == typeof(DateTimeOffset))
            return BindTimestamp(value);
        if (targetType == typeof(DateTime))
            return BindTimestamp(value).UtcDateTime;
        if (targetType.IsEnum)
            return BindIntEnum(targetType, value);

        var kind = GeneratedTypes.KindOf(targetType);
        if (targetType.IsValueType && kind == ShapeKind.Enum)
            return Activator.CreateInstance(targetType, (string)value!);
        if (kind == ShapeKind.Union)
            return BindUnion(targetType, value);
        if (kind == ShapeKind.List)
            return BindWrapper(targetType, value, BindList);
        if (kind == ShapeKind.Map)
            return BindWrapper(targetType, value, BindMap);

        if (targetType.IsGenericType)
        {
            var definition = targetType.GetGenericTypeDefinition();
            if (
                definition == typeof(IReadOnlyList<>)
                || definition == typeof(List<>)
                || definition == typeof(IEnumerable<>)
            )
            {
                return BindList(targetType, value);
            }
            if (
                definition == typeof(IReadOnlyDictionary<,>)
                || definition == typeof(IDictionary<,>)
                || definition == typeof(Dictionary<,>)
            )
            {
                return BindMap(targetType, value);
            }
        }

        return BindStructure(targetType, value);
    }

    private static double ParseDouble(JsonNode value)
    {
        var scalar = value.AsValue();
        return scalar.TryGetValue<string>(out var text)
            ? text switch
            {
                "NaN" => double.NaN,
                "Infinity" => double.PositiveInfinity,
                "-Infinity" => double.NegativeInfinity,
                _ => double.Parse(text, CultureInfo.InvariantCulture),
            }
            : (double)scalar;
    }

    private static DateTimeOffset BindTimestamp(JsonNode value)
    {
        var scalar = value.AsValue();
        if (scalar.TryGetValue<string>(out var text))
            return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

        // Epoch seconds, possibly fractional. Read from the number's text: through a double, a
        // present-day timestamp keeps only about a microsecond.
        var seconds = decimal.Parse(
            value.ToJsonString(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture
        );
        var ticks = (long)(seconds * TimeSpan.TicksPerSecond);
        return new DateTimeOffset(DateTime.UnixEpoch.AddTicks(ticks), TimeSpan.Zero);
    }

    private static object BindUnion(Type unionType, JsonNode value)
    {
        var obj = value.AsObject();
        if (obj.Count != 1)
        {
            throw new InvalidOperationException(
                $"Union {unionType.FullName} expects a single-key object, got {obj.Count} keys."
            );
        }
        var (memberName, inner) = obj.First();
        var factoryName = "From" + char.ToUpperInvariant(memberName[0]) + memberName[1..];
        // The unknown-variant factory overloads its case's name with (tag, value).
        var factory =
            unionType
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .SingleOrDefault(m => m.Name == factoryName && m.GetParameters().Length == 1)
            ?? throw new InvalidOperationException(
                $"Union {unionType.FullName} has no factory {factoryName}."
            );
        var bound = factory.Invoke(null, [Bind(factory.GetParameters()[0].ParameterType, inner)])!;

        // The factory was found by spelling, so check it builds the case the fixture names.
        var built = GeneratedTypes.UnionCaseName(bound);
        if (built != memberName)
        {
            throw new InvalidOperationException(
                $"{unionType.FullName}.{factoryName} builds case {built}, not {memberName}."
            );
        }
        return bound;
    }

    /// <summary>A list or map shape: a wrapper record over the collection.</summary>
    private static object BindWrapper(Type shape, JsonNode value, Func<Type, JsonNode, object> bind)
    {
        var ctor = SelectConstructor(shape);
        return ctor.Invoke([bind(ctor.GetParameters()[0].ParameterType, value)]);
    }

    private static object BindIntEnum(Type enumType, JsonNode value)
    {
        var scalar = value.AsValue();
        if (scalar.TryGetValue<long>(out var number))
            return Enum.ToObject(enumType, number);
        if (scalar.TryGetValue<string>(out var name))
            return Enum.Parse(enumType, name, ignoreCase: true);
        throw new InvalidOperationException($"Cannot bind {value} to enum {enumType}.");
    }

    private static object BindList(Type listType, JsonNode value)
    {
        var elementType = listType.GetGenericArguments()[0];
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
        foreach (var item in value.AsArray())
            list.Add(Bind(elementType, item));
        return list;
    }

    private static object BindMap(Type mapType, JsonNode value)
    {
        var args = mapType.GetGenericArguments();
        var map = (IDictionary)
            Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(args))!;
        foreach (var (key, item) in value.AsObject())
            map[Bind(args[0], JsonValue.Create(key))!] = Bind(args[1], item);
        return map;
    }

    private static Document BindDocument(JsonNode? value) =>
        value switch
        {
            null => Document.Null,
            JsonObject obj => Document.From(
                obj.ToDictionary(kv => kv.Key, kv => BindDocument(kv.Value), StringComparer.Ordinal)
            ),
            JsonArray array => Document.From(array.Select(BindDocument)),
            JsonValue scalar when scalar.TryGetValue<string>(out var text) => Document.From(text),
            JsonValue scalar when scalar.TryGetValue<bool>(out var boolean) => Document.From(
                boolean
            ),
            JsonValue scalar => Document.From(
                decimal.Parse(
                    scalar.ToJsonString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture
                )
            ),
            _ => throw new InvalidOperationException(
                $"Unsupported document node {value.GetType()}."
            ),
        };

    private static object BindStructure(Type type, JsonNode value)
    {
        var obj = value.AsObject();
        var ctor = SelectConstructor(type);
        var parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            // The fixture key is the Smithy member name, which may be camelCase (`greeting`) or
            // PascalCase (`Message`), while the parameter's casing is the generator's.
            var (key, node) = Lookup(obj, p.Name!);
            if (key is not null)
                used.Add(key);
            if (node is not null)
            {
                args[i] = Bind(p.ParameterType, node);
            }
            else if (
                key is not null
                && (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType)
                    == typeof(Document)
            )
            {
                // An explicit null is a document holding null, which is not an unset member.
                args[i] = Document.Null;
            }
            else if (p.HasDefaultValue)
            {
                args[i] = p.DefaultValue;
            }
            else if (p.ParameterType.IsValueType)
            {
                args[i] = Activator.CreateInstance(p.ParameterType);
            }
        }

        // A key no member takes would otherwise be dropped, and a test whose params name a member
        // the type lacks would pass on the members it does have.
        var unknown = obj.Select(kv => kv.Key).Where(k => !used.Contains(k)).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidOperationException(
                $"{type.FullName} has no member for params key(s) {string.Join(", ", unknown)}."
            );
        }
        return ctor.Invoke(args);
    }

    private static (string? Key, JsonNode? Node) Lookup(JsonObject obj, string parameterName)
    {
        string[] candidates =
        [
            parameterName,
            char.ToLowerInvariant(parameterName[0]) + parameterName[1..],
            char.ToUpperInvariant(parameterName[0]) + parameterName[1..],
        ];
        foreach (var name in candidates)
        {
            if (obj.TryGetPropertyValue(name, out var node))
                return (name, node);
        }
        return (null, null);
    }

    private static ConstructorInfo SelectConstructor(Type type) =>
        type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault()
        ?? throw new InvalidOperationException($"No public constructor on {type.FullName}.");
}
