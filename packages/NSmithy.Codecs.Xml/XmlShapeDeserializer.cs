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
/// element the reader is on. A flattened collection accumulates one item at a time until the
/// enclosing structure ends. In <see cref="WireReadMode.Lenient"/>, as a client reads, a required
/// member left out is read as its zero value instead of failing.
/// </summary>
/// <remarks>
/// Elements match on local name only: AWS restXml responses carry a default xmlns on the root (via
/// <c>@xmlNamespace</c>) that all descendants inherit, whereas the schema's element names are
/// unqualified.
/// </remarks>
internal readonly struct XmlShapeDeserializer(
    XmlReader? reader,
    string? text,
    XmlMemberPlan entry,
    WireReadMode mode,
    object?[]? collections = null,
    int memberIndex = -1,
    bool replay = false
) : IShapeDeserializer
{
    private const byte FoundAnyCase = 1;
    private const byte FoundExact = 2;

    /// <summary>The value of the element <paramref name="reader"/> is on.</summary>
    public static XmlShapeDeserializer At(
        XmlReader reader,
        XmlMemberPlan entry,
        WireReadMode mode,
        bool replay = false
    ) =>
        entry.Shape is null
            ? new(null, XmlPayload.ReadText(reader), entry, mode)
            : new(reader, null, entry, mode, replay: replay);

    private string Text => text ?? string.Empty;

    public bool TryReadNull() => reader is null && text is null && memberIndex < 0;

    public bool ReadBoolean() => string.Equals(Text, "true", StringComparison.OrdinalIgnoreCase);

    public sbyte ReadByte() => sbyte.Parse(Text, CultureInfo.InvariantCulture);

    public short ReadShort() => short.Parse(Text, CultureInfo.InvariantCulture);

    public int ReadInteger() => int.Parse(Text, CultureInfo.InvariantCulture);

    public long ReadLong() => long.Parse(Text, CultureInfo.InvariantCulture);

    public float ReadFloat() => float.Parse(Text, CultureInfo.InvariantCulture);

    public double ReadDouble() => double.Parse(Text, CultureInfo.InvariantCulture);

    public BigInteger ReadBigInteger() => BigInteger.Parse(Text, CultureInfo.InvariantCulture);

    public decimal ReadBigDecimal() => decimal.Parse(Text, CultureInfo.InvariantCulture);

    public string ReadString() => Text;

    public byte[] ReadBlob() => Convert.FromBase64String(Text);

    public DateTimeOffset ReadTimestamp() => XmlTimestamps.Parse(Text, entry.TimestampFormat);

    public Document ReadDocument() =>
        throw new NotSupportedException("Smithy Document values are not supported in XML.");

    public string ReadStringEnum() => Text;

    public int ReadIntEnum() => int.Parse(Text, CultureInfo.InvariantCulture);

    public Stream ReadStream() =>
        throw new NotSupportedException("XML codec does not support streaming blob schemas.");

    public IAsyncEnumerable<TEvent> ReadEventStream<TEvent>(Schema<TEvent> eventSchema) =>
        throw new NotSupportedException("XML codec does not support event stream schemas.");

    public T ReadStruct<T, TBuilder>(StructSchema<T, TBuilder> schema)
    {
        if (reader is null)
        {
            return default!;
        }

        var builder = schema.CreateTypedBuilder();
        ReadMembers(reader, entry.Shape!, schema, builder, mode, replay);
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
        WireReadMode mode,
        bool replay = false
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
                && !replay
                && member.Shape?.Members != members
                && !member.IsFlattened
                && string.Equals(reader.LocalName, member.ElementName, StringComparison.Ordinal)
            )
            {
                self = index;
            }
        }

        Span<byte> found =
            members.Length <= 64 ? stackalloc byte[members.Length] : new byte[members.Length];
        found.Clear();
        if (self < 0)
        {
            ReadChildren(reader, plan, schema, builder, mode, found);
            return;
        }

        // A member named like the structure's own element, with no child of its own, is read from
        // that element. Which applies is known only once every child is read, so the element is
        // buffered to be read twice.
        var buffered = BufferElement(reader);
        using (var children = buffered.CreateReader())
        {
            children.MoveToContent();
            ReadChildren(children, plan, schema, builder, mode, found);
        }

        if (found[self] == 0)
        {
            using var whole = buffered.CreateReader();
            whole.MoveToContent();
            // A replay must consume a child before another self-named fallback is possible.
            var nested = At(whole, members[self], mode, replay: true);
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
        object?[]? collections = null;
        var empty = reader.IsEmptyElement;
        reader.Read();
        while (!empty && XmlPayload.AtChild(reader))
        {
            var name = reader.LocalName;
            var index = plan.IndexOfElement(name);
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
                    collections ??= new object?[plan.Members.Length];
                    var item = new XmlShapeDeserializer(
                        reader,
                        null,
                        member,
                        mode,
                        collections,
                        index
                    );
                    schema.ReadMember(builder, index, ref item);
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

        if (!empty)
        {
            reader.Read();
        }

        // Finalize each collection once, including those with no items.
        for (var index = 0; index < plan.Members.Length; index++)
        {
            var member = plan.Members[index];
            if (IsFlattenedCollection(member) && plan.IsIncluded(index))
            {
                var items = new XmlShapeDeserializer(null, null, member, mode, collections, index);
                schema.ReadMember(builder, index, ref items);
            }
        }
    }

    private static bool IsFlattenedCollection(XmlMemberPlan member) =>
        member.IsFlattened
        && member.Shape?.Kind is ShapeKind.List or ShapeKind.Set or ShapeKind.Map;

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

    // A modeled attribute prefix may be declared above the buffered element, even if the
    // document uses another prefix for the same namespace.
    private static XElement BufferElement(XmlReader reader)
    {
        var prefixes = (reader as IXmlNamespaceResolver)?.GetNamespacesInScope(
            XmlNamespaceScope.ExcludeXml
        );
        var element = (XElement)XNode.ReadFrom(reader);
        if (prefixes is not null)
        {
            foreach (var (prefix, uri) in prefixes)
            {
                if (prefix.Length > 0 && element.GetNamespaceOfPrefix(prefix) is null)
                {
                    element.SetAttributeValue(XNamespace.Xmlns + prefix, uri);
                }
            }
        }

        return element;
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
        var builder = collections?[memberIndex] is TBuilder pending
            ? pending
            : schema.CreateTypedBuilder();
        if (memberIndex >= 0 && reader is not null)
        {
            // ReadMember supplies the collection schema. Its final call sets the completed value.
            collections![memberIndex] = builder;
            var nested = At(reader, item, mode);
            schema.DeserializeElement(builder, ref nested);
            return default!;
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
        while (XmlPayload.AtChild(reader))
        {
            if (string.Equals(reader.LocalName, item.ElementName, StringComparison.Ordinal))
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
        var builder = collections?[memberIndex] is TBuilder pending
            ? pending
            : schema.CreateTypedBuilder();
        if (memberIndex >= 0 && reader is not null)
        {
            collections![memberIndex] = builder;
            ReadEntry(reader, schema, builder, keyName, value, mode);
            return default!;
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
        while (XmlPayload.AtChild(reader))
        {
            ReadEntry(reader, schema, builder, keyName, value, mode);
        }

        reader.Read();
        return schema.Build(builder);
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
        string? textBeforeKey = null;
        XElement? valueBeforeKey = null;
        reader.Read();
        while (XmlPayload.AtChild(reader))
        {
            var name = reader.LocalName;
            if (key is null && string.Equals(name, keyName, StringComparison.Ordinal))
            {
                key = XmlPayload.ReadText(reader);
            }
            else if (!valueSeen && string.Equals(name, value.ElementName, StringComparison.Ordinal))
            {
                valueSeen = true;
                if (key is not null)
                {
                    var nested = At(reader, value, mode);
                    schema.DeserializeEntry(builder, key, ref nested);
                }
                else if (value.Shape is null)
                {
                    textBeforeKey = XmlPayload.ReadText(reader);
                }
                else
                {
                    valueBeforeKey = BufferElement(reader);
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
        else if (textBeforeKey is not null || !valueSeen)
        {
            var nested = new XmlShapeDeserializer(null, textBeforeKey, value, mode);
            schema.DeserializeEntry(builder, key, ref nested);
        }
    }

    public T ReadUnion<T>(UnionSchema<T> schema)
    {
        if (reader is null || reader.IsEmptyElement)
        {
            throw new InvalidOperationException("Union payload was empty.");
        }

        reader.Read();
        if (!XmlPayload.AtChild(reader))
        {
            throw new InvalidOperationException("Union payload was empty.");
        }

        var plan = entry.Shape!;
        var index = plan.IndexOfElement(reader.LocalName);
        if (index < 0)
        {
            throw new InvalidOperationException($"Unknown union member '{reader.LocalName}'.");
        }

        var nested = At(reader, plan.Members[index], mode);
        var value = schema.DeserializeCase(index, ref nested);
        while (XmlPayload.AtChild(reader))
        {
            reader.Skip();
        }

        reader.Read();
        return value;
    }
}
