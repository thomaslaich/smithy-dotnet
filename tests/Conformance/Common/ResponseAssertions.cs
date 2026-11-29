using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace Conformance.Shared;

/// <summary>
/// Asserts that a generated value matches the <c>params</c> of a Smithy protocol test: the output
/// or error a client read, or the input a server handler received. A member the fixture omits is
/// not asserted; a member it names that the value lacks fails. Timestamps accept epoch seconds or
/// ISO 8601, since a fixture uses whichever its author chose; everything else compares exactly.
/// </summary>
internal static class ResponseAssertions
{
    public static void AssertEquivalent(JsonNode? expected, object actual, string ownerLabel)
    {
        // A missing `params` field means "no expected value": the operation only has to succeed.
        if (expected is null)
            return;
        AssertEqual(expected, actual, ownerLabel);
    }

    /// <summary>
    /// As <see cref="AssertEquivalent"/>, for a value that may hold a streaming member, such as a
    /// server input whose payload is the request body. That stream can only be read
    /// asynchronously, so it is drained first.
    /// </summary>
    public static async Task AssertEquivalentAsync(
        JsonNode? expected,
        object actual,
        string ownerLabel
    )
    {
        if (expected is null)
            return;

        if (expected is JsonObject expectedObject && IsStructure(actual.GetType()))
        {
            var drained = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (name, property) in Members(actual.GetType(), ownerLabel))
            {
                if (property.GetValue(actual) is Stream stream)
                {
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer).ConfigureAwait(false);
                    drained[name] = buffer.ToArray();
                }
            }
            AssertStructure(expectedObject, actual, ownerLabel, drained);
            return;
        }

        AssertEqual(expected, actual, ownerLabel);
    }

    private static bool IsStructure(Type type) =>
        GeneratedTypes.KindOf(type) is ShapeKind.Structure
        || typeof(Exception).IsAssignableFrom(type);

    private static void AssertEqual(JsonNode? expected, object? actual, string path)
    {
        if (expected is null)
        {
            Assert.True(actual is null, $"[{path}] expected null, got {Describe(actual)}.");
            return;
        }
        if (actual is null)
        {
            Assert.Fail($"[{path}] expected {expected.ToJsonString()}, got null.");
            return;
        }

        if (actual is DateTimeOffset timestamp)
        {
            AssertTimestamp(expected, timestamp, path);
            return;
        }

        var actualType = actual.GetType();
        var kind = GeneratedTypes.KindOf(actualType);

        // A string enum is a record struct whose Value is the enum's string.
        if (actualType.IsValueType && kind == ShapeKind.Enum)
        {
            Assert.Equal(
                (string?)expected,
                (string?)actualType.GetProperty("Value")!.GetValue(actual)
            );
            return;
        }

        if (actualType.IsEnum)
        {
            var value = (JsonValue)expected;
            if (value.TryGetValue<long>(out var number))
            {
                Assert.Equal(number, Convert.ToInt64(actual, CultureInfo.InvariantCulture));
            }
            else
            {
                Assert.Equal((string?)expected, actual.ToString());
            }
            return;
        }

        // A union is a single-key object naming the case: {"memberName": <value>}.
        if (kind == ShapeKind.Union)
        {
            var obj = expected.AsObject();
            Assert.Single(obj);
            var (memberName, inner) = obj.First();
            Assert.Equal(memberName, GeneratedTypes.UnionCaseName(actual));
            AssertEqual(
                inner,
                actualType.GetProperty("Value")!.GetValue(actual),
                $"{path}.{memberName}"
            );
            return;
        }

        // List and map shapes are wrapper records holding their contents in `Values`; the
        // fixture gives the contents directly.
        if (kind == ShapeKind.List)
        {
            AssertSequence(
                expected,
                (IEnumerable)actualType.GetProperty("Values")!.GetValue(actual)!,
                path
            );
            return;
        }
        if (kind == ShapeKind.Map)
        {
            AssertMap(
                expected,
                ToDictionary(actualType.GetProperty("Values")!.GetValue(actual)!),
                path
            );
            return;
        }

        // A streaming blob read by a client is a Stream; a server's is drained beforehand.
        if (actual is Stream stream)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            actual = buffer.ToArray();
        }

        // Blobs implement IEnumerable<byte> but compare as a payload. A fixture gives a blob as
        // literal text, never base64: a value that happens to be valid base64 must not be decoded.
        if (actual is byte[] bytes)
        {
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes((string?)expected ?? ""), bytes);
            return;
        }

        if (actual is Document document)
        {
            AssertJsonEqual(expected, DocumentToJson(document), path);
            return;
        }

        // A list or map bound directly on a member, as IReadOnlyList<T> or a dictionary.
        if (actual is IEnumerable sequence and not string && kind != ShapeKind.Structure)
        {
            if (actual is IDictionary dictionary)
            {
                AssertMap(expected, dictionary, path);
                return;
            }
            AssertSequence(expected, sequence, path);
            return;
        }

        if (expected is JsonValue scalar)
        {
            AssertScalar(scalar, actual, path);
            return;
        }

        AssertStructure(expected.AsObject(), actual, path, drained: null);
    }

    private static void AssertTimestamp(JsonNode expected, DateTimeOffset actual, string path)
    {
        if (expected is JsonValue value)
        {
            if (value.TryGetValue<double>(out var epoch))
            {
                var actualEpoch = actual.ToUnixTimeMilliseconds() / 1000.0;
                Assert.True(
                    Math.Abs(actualEpoch - epoch) < 0.001,
                    $"[{path}] timestamp mismatch: expected {epoch}s, got {actualEpoch}s."
                );
                return;
            }
            if (value.TryGetValue<string>(out var iso))
            {
                var parsed = DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);
                Assert.Equal(parsed.ToUniversalTime(), actual.ToUniversalTime());
                return;
            }
        }
        Assert.Fail($"[{path}] cannot compare DateTimeOffset against {expected.ToJsonString()}.");
    }

    /// <param name="drained">Streaming members already read, by member name.</param>
    private static void AssertStructure(
        JsonObject expected,
        object actual,
        string path,
        Dictionary<string, object?>? drained
    )
    {
        // A unit union case: its only value is the empty object.
        if (actual is SmithyUnit)
        {
            Assert.True(
                expected.Count == 0,
                $"[{path}] expected {expected.ToJsonString()}, got a unit."
            );
            return;
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, property) in Members(actual.GetType(), path))
        {
            var memberName = ResolveExpectedKey(expected, name);
            if (memberName is null)
            {
                // Smithy protocol-test semantics: a member the fixture omits is not asserted.
                continue;
            }

            used.Add(memberName);
            var actualValue =
                drained is not null && drained.TryGetValue(name, out var read)
                    ? read
                    : property.GetValue(actual);
            AssertEqual(expected[memberName], actualValue, $"{path}.{memberName}");
        }

        // A member the fixture expects but no generated property matched is a mismatch, not
        // "omitted": skipping it let a union case, whose fixture key names the variant, pass
        // without any comparison.
        var unused = expected.Select(kv => kv.Key).Where(key => !used.Contains(key)).ToList();
        Assert.True(
            unused.Count == 0,
            $"[{path}] expected members {string.Join(", ", unused)} match no property of {actual.GetType().FullName}."
        );
    }

    /// <summary>
    /// A generated structure's members, by constructor parameter name, with the property each
    /// is read from.
    /// </summary>
    private static IEnumerable<(string Name, PropertyInfo Property)> Members(Type type, string path)
    {
        var ctor =
            type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .OrderByDescending(c => c.GetParameters().Length)
                .FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"[{path}] {type.FullName} has no public constructor to compare members by."
            );
        foreach (var p in ctor.GetParameters())
        {
            var name = p.Name!;
            // Generated records name the constructor parameter exactly as the property, but a
            // union case class takes a camelCase parameter and exposes a PascalCase property.
            var property =
                type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
                ?? type.GetProperty(
                    char.ToUpperInvariant(name[0]) + name[1..],
                    BindingFlags.Public | BindingFlags.Instance
                )
                ?? throw new InvalidOperationException(
                    $"[{path}] Cannot resolve property {name} on {type.FullName}."
                );
            yield return (name, property);
        }
    }

    /// <summary>
    /// Finds the fixture key matching a generated property, tolerating the PascalCase/camelCase
    /// difference between generated records and model member names. Returns null when the member
    /// is absent from `params`.
    /// </summary>
    private static string? ResolveExpectedKey(JsonObject expected, string propertyName)
    {
        if (expected.ContainsKey(propertyName))
            return propertyName;

        foreach (var (key, _) in expected)
        {
            if (string.Equals(key, propertyName, StringComparison.OrdinalIgnoreCase))
                return key;
        }

        return null;
    }

    private static void AssertSequence(JsonNode expected, IEnumerable actual, string path)
    {
        if (expected is not JsonArray array)
        {
            Assert.Fail(
                $"[{path}] expected {expected.ToJsonString()} but the value is a sequence of type "
                    + $"{actual.GetType().FullName}."
            );
            return;
        }

        var actualItems = actual.Cast<object?>().ToArray();
        Assert.Equal(array.Count, actualItems.Length);
        for (var i = 0; i < array.Count; i++)
            AssertEqual(array[i], actualItems[i], $"{path}[{i}]");
    }

    private static IDictionary ToDictionary(object enumerableOrDictionary)
    {
        if (enumerableOrDictionary is IDictionary dictionary)
            return dictionary;
        // IReadOnlyDictionary<K,V> isn't IDictionary, so project to a plain Hashtable.
        var result = new Hashtable();
        var type = enumerableOrDictionary.GetType();
        var keys = type.GetProperty("Keys");
        var indexer = type.GetProperties().FirstOrDefault(p => p.GetIndexParameters().Length == 1);
        if (keys is not null && indexer is not null)
        {
            foreach (var k in (IEnumerable)keys.GetValue(enumerableOrDictionary)!)
                result[k!] = indexer.GetValue(enumerableOrDictionary, [k]);
            return result;
        }
        foreach (var entry in (IEnumerable)enumerableOrDictionary)
        {
            var entryType = entry!.GetType();
            result[entryType.GetProperty("Key")!.GetValue(entry)!] = entryType
                .GetProperty("Value")!
                .GetValue(entry);
        }
        return result;
    }

    private static void AssertMap(JsonNode expected, IDictionary actual, string path)
    {
        var obj = expected.AsObject();
        Assert.Equal(obj.Count, actual.Count);
        foreach (var (key, value) in obj)
        {
            Assert.True(actual.Contains(key), $"[{path}] map missing key '{key}'.");
            AssertEqual(value, actual[key], $"{path}[{key}]");
        }
    }

    private static JsonNode? DocumentToJson(Document document) =>
        document.Kind switch
        {
            DocumentKind.Null => null,
            DocumentKind.Boolean => JsonValue.Create(document.AsBoolean()),
            DocumentKind.String => JsonValue.Create(document.AsString()),
            DocumentKind.Number => JsonValue.Create(document.AsNumber()),
            DocumentKind.Array => new JsonArray([.. document.AsArray().Select(DocumentToJson)]),
            DocumentKind.Object => new JsonObject(
                document.AsObject().ToDictionary(kv => kv.Key, kv => DocumentToJson(kv.Value))
            ),
            _ => throw new InvalidOperationException($"Unsupported document kind {document.Kind}."),
        };

    private static void AssertJsonEqual(JsonNode? expected, JsonNode? actual, string path)
    {
        if (expected is null || actual is null)
        {
            Assert.True(
                expected is null && actual is null,
                $"[{path}] expected {expected?.ToJsonString() ?? "null"}, got {actual?.ToJsonString() ?? "null"}."
            );
            return;
        }
        if (expected is JsonObject expectedObject && actual is JsonObject actualObject)
        {
            Assert.Equal(expectedObject.Count, actualObject.Count);
            foreach (var (key, value) in expectedObject)
            {
                Assert.True(
                    actualObject.TryGetPropertyValue(key, out var actualValue),
                    $"[{path}] missing key '{key}'."
                );
                AssertJsonEqual(value, actualValue, $"{path}.{key}");
            }
            return;
        }
        if (expected is JsonArray expectedArray && actual is JsonArray actualArray)
        {
            Assert.Equal(expectedArray.Count, actualArray.Count);
            for (var i = 0; i < expectedArray.Count; i++)
                AssertJsonEqual(expectedArray[i], actualArray[i], $"{path}[{i}]");
            return;
        }
        if (expected is JsonValue expectedValue && actual is JsonValue actualValue2)
        {
            Assert.True(
                expectedValue.GetValueKind() == actualValue2.GetValueKind(),
                $"[{path}] expected {expected.ToJsonString()}, got {actual.ToJsonString()}."
            );
            if (expectedValue.GetValueKind() == JsonValueKind.Number)
            {
                Assert.Equal(ParseDecimal(expectedValue, path), ParseDecimal(actualValue2, path));
                return;
            }
        }
        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
    }

    private static void AssertScalar(JsonValue expected, object actual, string path)
    {
        switch (actual)
        {
            case string text:
                Assert.Equal((string?)expected, text);
                return;
            case bool boolean:
                Assert.Equal((bool)expected!, boolean);
                return;
            case BigInteger bigInteger:
                Assert.Equal(
                    BigInteger.Parse(expected.ToJsonString(), CultureInfo.InvariantCulture),
                    bigInteger
                );
                return;
            // Integers and big decimals compare exactly, as decimals: through a double,
            // 1234567890123456789 and 1234567890123456790 are the same value, and so are
            // long.MaxValue and one past it.
            case int or long or short or byte or sbyte or decimal:
                Assert.True(
                    expected.GetValueKind() == JsonValueKind.Number,
                    $"[{path}] expected {expected.ToJsonString()}, got the number {actual}."
                );
                Assert.Equal(
                    ParseDecimal(expected, path),
                    Convert.ToDecimal(actual, CultureInfo.InvariantCulture)
                );
                return;
            case float single:
                AssertFloatingPoint(expected, single, (float)ParseDouble(expected), path);
                return;
            case double number:
                AssertFloatingPoint(expected, number, ParseDouble(expected), path);
                return;
        }
        Assert.Fail($"[{path}] don't know how to compare scalar {actual.GetType()}.");
    }

    /// <summary>
    /// Compares a float or double exactly, after rounding the fixture's number to the member's
    /// precision. NaN and the infinities come as the strings "NaN", "Infinity" and "-Infinity".
    /// </summary>
    private static void AssertFloatingPoint<T>(
        JsonValue expected,
        T actual,
        T expectedValue,
        string path
    )
        where T : IFloatingPoint<T>
    {
        if (T.IsNaN(expectedValue))
        {
            Assert.True(T.IsNaN(actual), $"[{path}] expected NaN, got {actual}.");
            return;
        }
        Assert.True(
            actual == expectedValue,
            $"[{path}] expected {expected.ToJsonString()}, got {actual}."
        );
    }

    private static double ParseDouble(JsonValue value) =>
        value.TryGetValue<string>(out var text)
            ? text switch
            {
                "NaN" => double.NaN,
                "Infinity" => double.PositiveInfinity,
                "-Infinity" => double.NegativeInfinity,
                _ => double.Parse(text, CultureInfo.InvariantCulture),
            }
            : value.GetValue<double>();

    private static decimal ParseDecimal(JsonValue value, string path)
    {
        Assert.True(
            decimal.TryParse(
                value.ToJsonString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var number
            ),
            $"[{path}] {value.ToJsonString()} is out of range."
        );
        return number;
    }

    private static string Describe(object? o) => o is null ? "null" : $"{o.GetType().Name}({o})";
}
