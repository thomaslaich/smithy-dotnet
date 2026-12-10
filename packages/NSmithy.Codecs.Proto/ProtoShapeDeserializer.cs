using System.Globalization;
using System.Numerics;
using System.Text;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Proto;

/// <summary>One field occurrence: where its value lies in the payload, and how it is encoded.</summary>
internal readonly record struct ProtoOccurrence(int Start, int Length, WireType WireType);

/// <summary>
/// Reads one protobuf value: a range of the payload, described by the plan of the field it
/// belongs to. A repeated or map field instead reads every occurrence the enclosing message held,
/// since protobuf lets a message repeat a field anywhere among its others.
/// </summary>
/// <remarks>
/// proto3 leaves a scalar field off the wire when it holds its zero value, so an absent required
/// scalar reads as that zero value, or its modeled default, whatever the
/// <see cref="WireReadMode"/>. A message field (structure, union, Timestamp, Value) keeps presence,
/// so an absent required one is completed by the mode like on any other codec: read
/// <see cref="WireReadMode.Strict"/> it throws <see cref="MissingRequiredMemberException"/>, read
/// <see cref="WireReadMode.Lenient"/> it takes its zero value, and a union, which has none, throws.
/// </remarks>
internal readonly struct ProtoShapeDeserializer : IShapeDeserializer
{
    private readonly ReadOnlyMemory<byte> payload;
    private readonly ProtoOccurrence value;
    private readonly ProtoMemberPlan entry;
    private readonly WireReadMode mode;

    // The field number a repeated or map field is read under, scanned for across the range of the
    // enclosing message in `value`; 0 when this reads one value.
    private readonly int repeatedField;

    // The case an inlined oneof's field belongs to, or -1.
    private readonly int @case;

    // Whether the value is a sparse map's google.protobuf.Value rather than the value itself.
    private readonly bool sparse;

    public ProtoShapeDeserializer(
        ReadOnlyMemory<byte> payload,
        ProtoOccurrence value,
        ProtoMemberPlan entry,
        WireReadMode mode,
        int @case = -1,
        bool sparse = false
    )
    {
        this.payload = payload;
        this.value = value;
        this.entry = entry;
        this.mode = mode;
        this.@case = @case;
        this.sparse = sparse;
    }

    private ProtoShapeDeserializer(
        ReadOnlyMemory<byte> payload,
        ProtoMemberPlan entry,
        WireReadMode mode,
        int repeatedField,
        ProtoOccurrence range
    )
    {
        this.payload = payload;
        this.entry = entry;
        this.mode = mode;
        this.repeatedField = repeatedField;
        value = range;
        @case = -1;
    }

    private ReadOnlySpan<byte> Bytes => payload.Span.Slice(value.Start, value.Length);

    private ProtoReader Reader => new(Bytes);

    public bool TryReadNull() => sparse && ProtoSparseValues.IsNull(Bytes);

    public bool ReadBoolean() =>
        sparse ? ProtoSparseValues.ReadBoolean(Bytes) : Reader.ReadVarint() != 0;

    public sbyte ReadByte() => (sbyte)ReadInt64();

    public short ReadShort() => (short)ReadInt64();

    public int ReadInteger() => (int)ReadInt64();

    public long ReadLong() => ReadInt64();

    private long ReadInt64()
    {
        if (sparse)
        {
            return (long)ProtoSparseValues.ReadNumber(Bytes);
        }

        var reader = Reader;
        return ProtoWire.ReadInteger(ref reader, entry.Encoding);
    }

    public float ReadFloat() =>
        sparse
            ? (float)ProtoSparseValues.ReadNumber(Bytes)
            : BitConverter.UInt32BitsToSingle(Reader.ReadFixed32());

    public double ReadDouble() =>
        sparse
            ? ProtoSparseValues.ReadNumber(Bytes)
            : BitConverter.UInt64BitsToDouble(Reader.ReadFixed64());

    public BigInteger ReadBigInteger() =>
        BigInteger.Parse(Encoding.UTF8.GetString(Bytes), CultureInfo.InvariantCulture);

    public decimal ReadBigDecimal() =>
        decimal.Parse(Encoding.UTF8.GetString(Bytes), CultureInfo.InvariantCulture);

    public string ReadString() =>
        sparse ? ProtoSparseValues.ReadString(Bytes)! : Encoding.UTF8.GetString(Bytes);

    public byte[] ReadBlob() => Bytes.ToArray();

    public DateTimeOffset ReadTimestamp() => ProtoWire.DecodeTimestamp(Bytes);

    public Document ReadDocument() => ProtoWire.DecodeDocumentValue(Bytes);

    // 0 is the synthetic proto UNSPECIFIED, which has no Smithy enum member; it and any ordinal
    // this model does not know read as the unknown variant for a required member, the same value
    // an absent one completes to, and as no value elsewhere.
    public string ReadStringEnum()
    {
        var ordinal = Reader.ReadVarint();
        var values = entry.EnumValues!;
        return ordinal > 0 && ordinal <= (ulong)values.Length ? values[ordinal - 1]
            : entry.IsRequired ? string.Empty
            : null!;
    }

    public int ReadIntEnum() => (int)Reader.ReadVarint();

    public Stream ReadStream() =>
        throw new NotSupportedException("Proto codec does not support streaming blob schemas.");

    public IAsyncEnumerable<TEvent> ReadEventStream<TEvent>(Schema<TEvent> eventSchema) =>
        throw new NotSupportedException("Proto codec does not support event stream schemas.");

    public T ReadStruct<T, TBuilder>(StructSchema<T, TBuilder> schema)
    {
        var builder = schema.CreateTypedBuilder();
        ReadMessage(payload, value, entry.Shape!, mode, schema, builder);
        schema.CompleteMembers(builder, mode);
        return schema.Build(builder);
    }

    /// <summary>
    /// Reads a message's fields into <paramref name="builder"/> in one pass. A scalar field that
    /// occurs more than once is read each time, so the last occurrence wins. A singular message
    /// field's occurrences merge, as protobuf requires: they are read once, after the pass, as one
    /// message made of their concatenated bytes; an inlined oneof merges its active case's
    /// occurrences and starts over when the case changes. A repeated or map field is read once, at its first
    /// occurrence, by a deserializer that scans the rest of the message for all of them, since
    /// protobuf lets other fields come between. An absent required scalar takes its zero value.
    /// </summary>
    private static void ReadMessage<T, TBuilder>(
        ReadOnlyMemory<byte> payload,
        ProtoOccurrence message,
        ProtoShapePlan plan,
        WireReadMode mode,
        StructSchema<T, TBuilder> schema,
        TBuilder builder
    )
    {
        var members = plan.Members;
        Span<bool> read =
            members.Length <= 256 ? stackalloc bool[members.Length] : new bool[members.Length];

        // Each merging field's first occurrence and inlined oneof case, and every occurrence of one
        // that repeats.
        Span<ProtoOccurrence> firsts =
            plan.Messages.Length == 0 ? default
            : members.Length <= 64 ? stackalloc ProtoOccurrence[members.Length]
            : new ProtoOccurrence[members.Length];
        Span<int> cases =
            plan.Messages.Length == 0 ? default
            : members.Length <= 64 ? stackalloc int[members.Length]
            : new int[members.Length];
        List<ProtoOccurrence>?[]? repeats = null;

        // One handler for the whole message rather than one per field: a try region inside the loop
        // would keep the JIT from optimizing the loop body.
        ProtoMemberPlan? reading = null;
        try
        {
            var reader = new ProtoReader(payload.Span.Slice(message.Start, message.Length));
            while (!reader.End)
            {
                var tagStart = reader.Position;
                var (number, wireType) = reader.ReadTag();
                if (!plan.TryGetField(number, out var field))
                {
                    reader.SkipField(wireType);
                    continue;
                }

                var member = members[field.Member];
                if (member.Kind is ShapeKind.List or ShapeKind.Set or ShapeKind.Map)
                {
                    if (!read[field.Member])
                    {
                        read[field.Member] = true;
                        reading = member;
                        var all = new ProtoShapeDeserializer(
                            payload,
                            member,
                            mode,
                            number,
                            new ProtoOccurrence(
                                message.Start + tagStart,
                                message.Length - tagStart,
                                WireType.Len
                            )
                        );
                        schema.ReadMember(builder, field.Member, ref all);
                        reading = null;
                    }

                    reader.SkipField(wireType);
                    continue;
                }

                var (start, length) = reader.ReadValueRange(wireType);
                var occurrence = new ProtoOccurrence(message.Start + start, length, wireType);
                if (member.MergesOccurrences)
                {
                    if (
                        !read[field.Member]
                        || cases[field.Member] != field.Case
                        || !MergesCase(member, field.Case)
                    )
                    {
                        read[field.Member] = true;
                        firsts[field.Member] = occurrence;
                        cases[field.Member] = field.Case;
                        repeats?[field.Member] = null;
                    }
                    else
                    {
                        repeats ??= new List<ProtoOccurrence>?[members.Length];
                        (repeats[field.Member] ??= [firsts[field.Member]]).Add(occurrence);
                    }

                    continue;
                }

                var nested = new ProtoShapeDeserializer(
                    payload,
                    occurrence,
                    member,
                    mode,
                    field.Case
                );
                read[field.Member] = true;
                reading = member;
                schema.ReadMember(builder, field.Member, ref nested);
                reading = null;
            }

            foreach (var index in plan.Messages)
            {
                if (!read[index])
                {
                    continue;
                }

                var member = members[index];
                var nested = repeats?[index] is { } parts
                    ? Concatenate(payload, parts, member, mode, cases[index])
                    : new ProtoShapeDeserializer(
                        payload,
                        firsts[index],
                        member,
                        mode,
                        cases[index]
                    );
                reading = member;
                schema.ReadMember(builder, index, ref nested);
                reading = null;
            }
        }
        catch (MissingRequiredMemberException exception) when (reading is not null)
        {
            exception.PrependPathToken(reading.Name);
            throw;
        }

        // An absent repeated or map field is an empty collection, not an absent one.
        for (var index = 0; index < members.Length; index++)
        {
            var member = members[index];
            if (member.Kind is ShapeKind.List or ShapeKind.Set or ShapeKind.Map && !read[index])
            {
                var none = new ProtoShapeDeserializer(
                    payload,
                    member,
                    mode,
                    member.FieldNumber,
                    new ProtoOccurrence(message.Start + message.Length, 0, WireType.Len)
                );
                schema.ReadMember(builder, index, ref none);
            }
        }

        // An absent scalar field is its zero value, which proto3 leaves off the wire.
        foreach (var index in plan.RequiredScalars)
        {
            if (!read[index])
            {
                schema.CompleteMember(builder, index);
            }
        }
    }

    // A oneof's message case merges with an earlier occurrence of the same case; a scalar replaces it.
    private static bool MergesCase(ProtoMemberPlan union, int @case) =>
        @case < 0 || union.Shape!.Members[@case].IsMessage;

    // Merging protobuf messages is parsing their concatenation.
    private static ProtoShapeDeserializer Concatenate(
        ReadOnlyMemory<byte> payload,
        List<ProtoOccurrence> parts,
        ProtoMemberPlan member,
        WireReadMode mode,
        int @case = -1
    )
    {
        var merged = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            payload.Span.Slice(part.Start, part.Length).CopyTo(merged.AsSpan(offset));
            offset += part.Length;
        }

        return new ProtoShapeDeserializer(
            merged,
            new ProtoOccurrence(0, merged.Length, WireType.Len),
            member,
            mode,
            @case
        );
    }

    public TCollection ReadList<TCollection, TElement, TBuilder>(
        ListSchema<TCollection, TElement, TBuilder> schema
    )
    {
        var plan = entry.Shape!;
        var element = plan.Members[0];
        var builder = schema.CreateTypedBuilder();
        var fields = new ProtoReader(payload.Span.Slice(value.Start, value.Length));
        var index = 0;
        try
        {
            while (!fields.End)
            {
                var (fieldNumber, fieldWireType) = fields.ReadTag();
                if (fieldNumber != repeatedField)
                {
                    fields.SkipField(fieldWireType);
                    continue;
                }

                var (fieldStart, fieldLength) = fields.ReadValueRange(fieldWireType);
                var occurrence = new ProtoOccurrence(
                    value.Start + fieldStart,
                    fieldLength,
                    fieldWireType
                );
                // A packable element may arrive packed in one length-delimited field or one per field.
                if (occurrence.WireType == WireType.Len && plan.Packed)
                {
                    var packed = new ProtoReader(
                        payload.Span.Slice(occurrence.Start, occurrence.Length)
                    );
                    while (!packed.End)
                    {
                        var (start, length) = packed.ReadValueRange(element.WireType);
                        var item = new ProtoShapeDeserializer(
                            payload,
                            new ProtoOccurrence(occurrence.Start + start, length, element.WireType),
                            element,
                            mode
                        );
                        schema.DeserializeElement(builder, ref item);
                        index++;
                    }

                    continue;
                }

                var single = new ProtoShapeDeserializer(payload, occurrence, element, mode);
                schema.DeserializeElement(builder, ref single);
                index++;
            }
        }
        catch (MissingRequiredMemberException exception)
        {
            exception.PrependPathToken(index.ToString(CultureInfo.InvariantCulture));
            throw;
        }

        return schema.Build(builder);
    }

    public TDictionary ReadMap<TDictionary, TValue, TBuilder>(
        MapSchema<TDictionary, TValue, TBuilder> schema
    )
    {
        var plan = entry.Shape!;
        var valuePlan = plan.Members[1];
        var builder = schema.CreateTypedBuilder();
        var fields = new ProtoReader(payload.Span.Slice(value.Start, value.Length));
        string? reading = null;
        try
        {
            while (!fields.End)
            {
                var (fieldNumber, fieldWireType) = fields.ReadTag();
                if (fieldNumber != repeatedField)
                {
                    fields.SkipField(fieldWireType);
                    continue;
                }

                var (fieldStart, fieldLength) = fields.ReadValueRange(fieldWireType);
                var occurrence = new ProtoOccurrence(
                    value.Start + fieldStart,
                    fieldLength,
                    fieldWireType
                );
                var key = string.Empty;
                ProtoOccurrence? entryValue = null;
                var reader = new ProtoReader(
                    payload.Span.Slice(occurrence.Start, occurrence.Length)
                );
                while (!reader.End)
                {
                    var (number, wireType) = reader.ReadTag();
                    switch (number)
                    {
                        case 1:
                            var (keyStart, keyLength) = reader.ReadValueRange(wireType);
                            key = Encoding.UTF8.GetString(
                                payload.Span.Slice(occurrence.Start + keyStart, keyLength)
                            );
                            break;
                        case 2:
                            var (start, length) = reader.ReadValueRange(wireType);
                            entryValue = new ProtoOccurrence(
                                occurrence.Start + start,
                                length,
                                wireType
                            );
                            break;
                        default:
                            reader.SkipField(wireType);
                            break;
                    }
                }

                if (entryValue is not { } present)
                {
                    schema.Add(builder, key, default!);
                    continue;
                }

                var nested = new ProtoShapeDeserializer(
                    payload,
                    present,
                    valuePlan,
                    mode,
                    sparse: plan.Sparse
                );
                reading = key;
                schema.DeserializeEntry(builder, key, ref nested);
                reading = null;
            }
        }
        catch (MissingRequiredMemberException exception) when (reading is not null)
        {
            exception.PrependPathToken(reading);
            throw;
        }

        return schema.Build(builder);
    }

    public T ReadUnion<T>(UnionSchema<T> schema)
    {
        var plan = entry.Shape!;
        // An inlined oneof's field was found among the enclosing message's fields.
        if (@case >= 0)
        {
            var inlined = new ProtoShapeDeserializer(payload, value, plan.Members[@case], mode);
            return schema.DeserializeCase(@case, ref inlined);
        }

        // A union message holds one case's field; if several arrive, the last case wins, and its
        // occurrences merge if it is a message, as protobuf merges a oneof. A case this model does
        // not know (a newer peer's) reads as no value.
        var active = -1;
        ProtoOccurrence first = default;
        List<ProtoOccurrence>? parts = null;
        var reader = Reader;
        while (!reader.End)
        {
            var (number, wireType) = reader.ReadTag();
            if (!plan.TryGetField(number, out var field))
            {
                reader.SkipField(wireType);
                continue;
            }

            var (start, length) = reader.ReadValueRange(wireType);
            var occurrence = new ProtoOccurrence(value.Start + start, length, wireType);
            if (field.Member == active && plan.Members[active].IsMessage)
            {
                (parts ??= [first]).Add(occurrence);
            }
            else
            {
                active = field.Member;
                first = occurrence;
                parts = null;
            }
        }

        if (active < 0)
        {
            return default!;
        }

        var nested = parts is null
            ? new ProtoShapeDeserializer(payload, first, plan.Members[active], mode)
            : Concatenate(payload, parts, plan.Members[active], mode);
        return schema.DeserializeCase(active, ref nested);
    }
}

/// <summary>Reads the google.protobuf.Value a sparse map value is encoded as.</summary>
internal static class ProtoSparseValues
{
    private const int NumberField = 2;
    private const int StringField = 3;
    private const int BoolField = 4;

    public static bool IsNull(ReadOnlySpan<byte> bytes)
    {
        var reader = new ProtoReader(bytes);
        while (!reader.End)
        {
            var (number, wireType) = reader.ReadTag();
            if (number is NumberField or StringField or BoolField)
            {
                return false;
            }

            reader.SkipField(wireType);
        }

        return true;
    }

    public static double ReadNumber(ReadOnlySpan<byte> bytes)
    {
        var reader = new ProtoReader(bytes);
        double result = 0;
        while (!reader.End)
        {
            var (number, wireType) = reader.ReadTag();
            if (number == NumberField)
            {
                result = BitConverter.UInt64BitsToDouble(reader.ReadFixed64());
            }
            else
            {
                reader.SkipField(wireType);
            }
        }

        return result;
    }

    public static string? ReadString(ReadOnlySpan<byte> bytes)
    {
        var reader = new ProtoReader(bytes);
        string? result = null;
        while (!reader.End)
        {
            var (number, wireType) = reader.ReadTag();
            if (number == StringField)
            {
                result = Encoding.UTF8.GetString(reader.ReadLengthDelimited());
            }
            else
            {
                reader.SkipField(wireType);
            }
        }

        return result;
    }

    public static bool ReadBoolean(ReadOnlySpan<byte> bytes)
    {
        var reader = new ProtoReader(bytes);
        var result = false;
        while (!reader.End)
        {
            var (number, wireType) = reader.ReadTag();
            if (number == BoolField)
            {
                result = reader.ReadVarint() != 0;
            }
            else
            {
                reader.SkipField(wireType);
            }
        }

        return result;
    }
}
