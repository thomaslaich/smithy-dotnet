using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Xml;

/// <summary>
/// Reads one XML value forward-only, described by the plan of the member it belongs to. A simple
/// value is the text of its element or attribute, read before this is created; an aggregate is the
/// element the reader is on, read by the matching <c>Read</c> method. A flattened list or map
/// instead reads the run of items named <c>itemName</c> the reader is on. Either way the reader
/// ends past what was read. Read <see cref="WireReadMode.Lenient"/>, as a client reads, a required
/// member left out is read as its zero value instead of failing.
/// </summary>
/// <remarks>
/// Elements match on local name only: AWS restXml responses carry a default xmlns on the root (via
/// <c>@xmlNamespace</c>) that all descendants inherit, whereas the schema's element names are
/// unqualified.
/// </remarks>
internal struct XmlShapeDeserializer : IShapeDeserializer
{
    private const byte FoundAnyCase = 1;
    private const byte FoundExact = 2;

    private readonly XmlReader? reader;
    private readonly string? text;
    private readonly XmlMemberPlan entry;
    private readonly WireReadMode mode;
    private readonly string? itemName;

    // The collection an earlier run of the same flattened items built, which this run extends.
    private readonly object? earlier;

    private XmlShapeDeserializer(
        XmlReader? reader,
        string? text,
        XmlMemberPlan entry,
        WireReadMode mode,
        string? itemName = null,
        object? earlier = null
    )
    {
        this.reader = reader;
        this.text = text;
        this.entry = entry;
        this.mode = mode;
        this.itemName = itemName;
        this.earlier = earlier;
    }

    /// <summary>The collection a flattened read built, for a later run of its items to extend.</summary>
    public object? Built { get; private set; }

    /// <summary>The value of the element <paramref name="reader"/> is on.</summary>
    public static XmlShapeDeserializer At(
        XmlReader reader,
        XmlMemberPlan entry,
        WireReadMode mode
    ) =>
        entry.Shape is null
            ? new(null, XmlPayload.ReadText(reader), entry, mode)
            : new(reader, null, entry, mode);

    private readonly string Text => text ?? string.Empty;

    public readonly bool TryReadNull() => reader is null && text is null;

    public readonly bool ReadBoolean() =>
        string.Equals(Text, "true", StringComparison.OrdinalIgnoreCase);

    public readonly sbyte ReadByte() => sbyte.Parse(Text, CultureInfo.InvariantCulture);

    public readonly short ReadShort() => short.Parse(Text, CultureInfo.InvariantCulture);

    public readonly int ReadInteger() => int.Parse(Text, CultureInfo.InvariantCulture);

    public readonly long ReadLong() => long.Parse(Text, CultureInfo.InvariantCulture);

    public readonly float ReadFloat() => float.Parse(Text, CultureInfo.InvariantCulture);

    public readonly double ReadDouble() => double.Parse(Text, CultureInfo.InvariantCulture);

    public readonly BigInteger ReadBigInteger() =>
        BigInteger.Parse(Text, CultureInfo.InvariantCulture);

    public readonly decimal ReadBigDecimal() => decimal.Parse(Text, CultureInfo.InvariantCulture);

    public readonly string ReadString() => Text;

    public readonly byte[] ReadBlob() => Convert.FromBase64String(Text);

    public readonly DateTimeOffset ReadTimestamp() =>
        XmlTimestamps.Parse(Text, entry.TimestampFormat);

    public readonly Document ReadDocument() =>
        throw new NotSupportedException("Smithy Document values are not supported in XML.");

    public readonly string ReadStringEnum() => Text;

    public readonly int ReadIntEnum() => int.Parse(Text, CultureInfo.InvariantCulture);

    public readonly Stream ReadStream() =>
        throw new NotSupportedException("XML codec does not support streaming blob schemas.");

    public readonly IAsyncEnumerable<TEvent> ReadEventStream<TEvent>(Schema<TEvent> eventSchema) =>
        throw new NotSupportedException("XML codec does not support event stream schemas.");

    public readonly T ReadStruct<T, TBuilder>(StructSchema<T, TBuilder> schema)
    {
        if (reader is null)
        {
            return default!;
        }

        var builder = schema.CreateTypedBuilder();
        ReadMembers(reader, entry.Shape!, schema, builder, mode);
        schema.CompleteMembers(builder, mode);
        return schema.Build(builder);
    }

    /// <summary>
    /// Reads each member the plan includes from its attribute or child element, and moves past
    /// the element. An absent member is left unset; whoever builds the structure decides whether a
    /// required one may be. Child elements are read in document order: the first element of a
    /// member wins, except that one named exactly wins over one matched in any case, and every
    /// item of a flattened member is read wherever it appears. <paramref name="mode"/> is passed
    /// on to nested structures.
    /// </summary>
    internal static void ReadMembers<T, TBuilder>(
        XmlReader reader,
        XmlShapePlan plan,
        StructSchema<T, TBuilder> schema,
        TBuilder builder,
        WireReadMode mode
    )
    {
        var members = plan.Members;
        var self = -1;
        for (var index = 0; index < members.Length; index++)
        {
            if (!plan.IsIncluded(index))
            {
                continue;
            }

            var member = members[index];
            if (member.IsAttribute)
            {
                if (Attribute(reader, member.ElementName) is { } value)
                {
                    var nested = new XmlShapeDeserializer(null, value, member, mode);
                    schema.ReadMember(builder, index, ref nested);
                }
            }
            else if (
                self < 0
                && !member.IsFlattened
                && string.Equals(reader.LocalName, member.ElementName, StringComparison.Ordinal)
            )
            {
                self = index;
            }
        }

        Span<byte> found =
            members.Length <= 64 ? stackalloc byte[members.Length] : new byte[members.Length];
        if (self < 0)
        {
            ReadChildren(reader, plan, schema, builder, mode, found);
            ReadAbsentFlattened(plan, schema, builder, mode, found);
            return;
        }

        // A member named like the structure's own element, with no child of its own, is read from
        // that element. Which applies is known only once every child is read, so the element is
        // buffered to be read twice.
        var buffered = (XElement)XNode.ReadFrom(reader);
        using (var children = buffered.CreateReader())
        {
            children.MoveToContent();
            ReadChildren(children, plan, schema, builder, mode, found);
        }

        ReadAbsentFlattened(plan, schema, builder, mode, found);

        if (found[self] == 0)
        {
            using var whole = buffered.CreateReader();
            whole.MoveToContent();
            var nested = At(whole, members[self], mode);
            schema.ReadMember(builder, self, ref nested);
        }
    }

    private static void ReadChildren<T, TBuilder>(
        XmlReader reader,
        XmlShapePlan plan,
        StructSchema<T, TBuilder> schema,
        TBuilder builder,
        WireReadMode mode,
        Span<byte> found
    )
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }

        object?[]? runs = null;
        reader.Read();
        while (reader.NodeType != XmlNodeType.EndElement)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }

            var name = reader.LocalName;
            var index = ElementIndex(plan, name);
            if (index >= 0)
            {
                var member = plan.Members[index];
                if (!plan.IsIncluded(index))
                {
                    reader.Skip();
                    continue;
                }

                if (IsFlattenedCollection(member))
                {
                    // Items of one member may be split by other elements; each run extends the
                    // collection the runs before it built.
                    runs ??= new object?[plan.Members.Length];
                    var items = new XmlShapeDeserializer(
                        reader,
                        null,
                        member,
                        mode,
                        member.ElementName,
                        runs[index]
                    );
                    schema.ReadMember(builder, index, ref items);
                    runs[index] = items.Built;
                    found[index] = FoundExact;
                    continue;
                }

                if (found[index] == FoundExact)
                {
                    reader.Skip();
                    continue;
                }

                found[index] = FoundExact;
            }
            else
            {
                index = AnyCaseIndex(plan, name);
                if (index < 0 || !plan.IsIncluded(index) || found[index] != 0)
                {
                    reader.Skip();
                    continue;
                }

                found[index] = FoundAnyCase;
            }

            var nested = At(reader, plan.Members[index], mode);
            schema.ReadMember(builder, index, ref nested);
        }

        reader.Read();
    }

    // A flattened collection without items is empty, not absent.
    private static void ReadAbsentFlattened<T, TBuilder>(
        XmlShapePlan plan,
        StructSchema<T, TBuilder> schema,
        TBuilder builder,
        WireReadMode mode,
        Span<byte> found
    )
    {
        var members = plan.Members;
        for (var index = 0; index < members.Length; index++)
        {
            if (
                found[index] == 0
                && plan.IsIncluded(index)
                && IsFlattenedCollection(members[index])
            )
            {
                var empty = new XmlShapeDeserializer(null, null, members[index], mode);
                schema.ReadMember(builder, index, ref empty);
            }
        }
    }

    private static bool IsFlattenedCollection(XmlMemberPlan member) =>
        member.IsFlattened
        && member.Shape?.Kind is ShapeKind.List or ShapeKind.Set or ShapeKind.Map;

    // The element member named exactly localName.
    private static int ElementIndex(XmlShapePlan plan, string localName)
    {
        var members = plan.Members;
        for (var index = 0; index < members.Length; index++)
        {
            if (
                !members[index].IsAttribute
                && string.Equals(members[index].ElementName, localName, StringComparison.Ordinal)
            )
            {
                return index;
            }
        }

        return -1;
    }

    // The member that matches localName in any case; called once no member's name is exactly it.
    private static int AnyCaseIndex(XmlShapePlan plan, string localName)
    {
        var members = plan.Members;
        for (var index = 0; index < members.Length; index++)
        {
            if (
                members[index].MatchesAnyCase
                && !members[index].IsAttribute
                && string.Equals(
                    members[index].ElementName,
                    localName,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                return index;
            }
        }

        return -1;
    }

    private static string? Attribute(XmlReader reader, string name)
    {
        var separator = name.IndexOf(':', StringComparison.Ordinal);
        if (separator < 0)
        {
            return reader.GetAttribute(name);
        }

        var prefix = name[..separator];
        var xmlNamespace =
            reader.LookupNamespace(prefix)
            ?? throw new InvalidOperationException(
                $"XML attribute prefix '{prefix}' has no namespace declaration."
            );
        return reader.GetAttribute(name[(separator + 1)..], xmlNamespace);
    }

    public TCollection ReadList<TCollection, TElement, TBuilder>(
        ListSchema<TCollection, TElement, TBuilder> schema
    )
    {
        var item = entry.Shape!.Members[0];
        var builder = schema.CreateTypedBuilder();
        if (itemName is not null)
        {
            if (earlier is TCollection previous)
            {
                foreach (var element in schema.GetElements(previous))
                {
                    schema.Add(builder, element);
                }
            }

            while (NextItem(reader!, itemName))
            {
                var nested = At(reader!, item, mode);
                schema.DeserializeElement(builder, ref nested);
            }

            var collection = schema.Build(builder);
            Built = collection;
            return collection;
        }

        if (reader is null)
        {
            return schema.Build(builder);
        }

        if (reader.IsEmptyElement)
        {
            reader.Read();
            return schema.Build(builder);
        }

        reader.Read();
        while (reader.NodeType != XmlNodeType.EndElement)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
            }
            else if (string.Equals(reader.LocalName, item.ElementName, StringComparison.Ordinal))
            {
                var nested = At(reader, item, mode);
                schema.DeserializeElement(builder, ref nested);
            }
            else
            {
                reader.Skip();
            }
        }

        reader.Read();
        return schema.Build(builder);
    }

    public TDictionary ReadMap<TDictionary, TValue, TBuilder>(
        MapSchema<TDictionary, TValue, TBuilder> schema
    )
    {
        var plan = entry.Shape!;
        var keyName = plan.Members[0].ElementName;
        var value = plan.Members[1];
        var builder = schema.CreateTypedBuilder();
        if (itemName is not null)
        {
            if (earlier is TDictionary previous)
            {
                foreach (var (key, item) in schema.GetEntries(previous))
                {
                    schema.Add(builder, key, item);
                }
            }

            while (NextItem(reader!, itemName))
            {
                ReadEntry(reader!, schema, builder, keyName, value, mode);
            }

            var dictionary = schema.Build(builder);
            Built = dictionary;
            return dictionary;
        }

        if (reader is null)
        {
            return schema.Build(builder);
        }

        if (reader.IsEmptyElement)
        {
            reader.Read();
            return schema.Build(builder);
        }

        reader.Read();
        while (reader.NodeType != XmlNodeType.EndElement)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                ReadEntry(reader, schema, builder, keyName, value, mode);
            }
            else
            {
                reader.Read();
            }
        }

        reader.Read();
        return schema.Build(builder);
    }

    // Moves to the next item of a flattened run; false at the first other element or the end of
    // the enclosing element.
    private static bool NextItem(XmlReader reader, string itemName)
    {
        while (true)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    return string.Equals(reader.LocalName, itemName, StringComparison.Ordinal);
                case XmlNodeType.EndElement:
                    return false;
                default:
                    reader.Read();
                    break;
            }
        }
    }

    // Reads one entry: its first key and first value, in either order. An entry without a key is
    // skipped; one without a value holds null.
    private static void ReadEntry<TDictionary, TValue, TBuilder>(
        XmlReader reader,
        MapSchema<TDictionary, TValue, TBuilder> schema,
        TBuilder builder,
        string keyName,
        XmlMemberPlan value,
        WireReadMode mode
    )
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }

        string? key = null;
        var valueSeen = false;
        XElement? valueBeforeKey = null;
        reader.Read();
        while (reader.NodeType != XmlNodeType.EndElement)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }

            var name = reader.LocalName;
            if (key is null && string.Equals(name, keyName, StringComparison.Ordinal))
            {
                key = XmlPayload.ReadText(reader);
            }
            else if (!valueSeen && string.Equals(name, value.ElementName, StringComparison.Ordinal))
            {
                valueSeen = true;
                if (key is null)
                {
                    // The key decides whether the value is read at all, so the value waits.
                    valueBeforeKey = (XElement)XNode.ReadFrom(reader);
                }
                else
                {
                    var nested = At(reader, value, mode);
                    schema.DeserializeEntry(builder, key, ref nested);
                }
            }
            else
            {
                reader.Skip();
            }
        }

        reader.Read();
        if (key is null)
        {
            return;
        }

        if (valueBeforeKey is not null)
        {
            using var buffered = valueBeforeKey.CreateReader();
            buffered.MoveToContent();
            var nested = At(buffered, value, mode);
            schema.DeserializeEntry(builder, key, ref nested);
        }
        else if (!valueSeen)
        {
            var absent = new XmlShapeDeserializer(null, null, value, mode);
            schema.DeserializeEntry(builder, key, ref absent);
        }
    }

    public readonly T ReadUnion<T>(UnionSchema<T> schema)
    {
        if (reader is null || reader.IsEmptyElement)
        {
            throw new InvalidOperationException("Union payload was empty.");
        }

        reader.Read();
        while (reader.NodeType != XmlNodeType.Element)
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                throw new InvalidOperationException("Union payload was empty.");
            }

            reader.Read();
        }

        var plan = entry.Shape!;
        var index = plan.IndexOfElement(reader.LocalName);
        if (index < 0)
        {
            throw new InvalidOperationException($"Unknown union member '{reader.LocalName}'.");
        }

        var nested = At(reader, plan.Members[index], mode);
        var value = schema.DeserializeCase(index, ref nested);
        while (reader.NodeType != XmlNodeType.EndElement)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                reader.Skip();
            }
            else
            {
                reader.Read();
            }
        }

        reader.Read();
        return value;
    }
}
