using NSmithy.Codecs.Proto;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Core.Validation;
using Nsmithy.Tests.Proto;
using Nsmithy.Tests.Proto.Schemas;

namespace NSmithy.Tests.Codecs.Proto;

/// <summary>
/// Verifies the schema-driven protobuf codec against the canonical proto3 wire format. The
/// byte-level assertions use hand-computed encodings that any protobuf implementation would produce
/// for the same field numbers, which is what makes the output gRPC-interoperable.
/// </summary>
public sealed class ProtoCodecTests
{
    [Fact]
    public void EncodesScalarsToCanonicalProtoBytes()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(SimpleSchema.Schema);

        var bytes = codec.Serialize(new Simple("hi", 300));

        // 0A 02 'h' 'i'   (field 1, LEN, "hi")
        // 10 AC 02         (field 2, varint, 300)
        byte[] expected = [0x0A, 0x02, 0x68, 0x69, 0x10, 0xAC, 0x02];
        Assert.Equal(expected, bytes);
        Assert.Equal(new Simple("hi", 300), codec.Deserialize(bytes));
    }

    [Fact]
    public void EncodesSignedIntegerAsZigZag()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(SignedSchema.Schema);

        // zigzag(-1) == 1 → 08 01
        byte[] expected = [0x08, 0x01];
        Assert.Equal(expected, codec.Serialize(new Signed(-1)));
        Assert.Equal(new Signed(-1), codec.Deserialize(codec.Serialize(new Signed(-1))));
        Assert.Equal(new Signed(75), codec.Deserialize(codec.Serialize(new Signed(75))));
    }

    [Fact]
    public void EncodesFixedIntegerAsLittleEndian()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(FixedSchema.Schema);

        // field 1, I32 wire (0x0D), 1 little-endian
        byte[] expected = [0x0D, 0x01, 0x00, 0x00, 0x00];
        Assert.Equal(expected, codec.Serialize(new Fixed(1)));
        Assert.Equal(new Fixed(70000), codec.Deserialize(codec.Serialize(new Fixed(70000))));
    }

    [Fact]
    public void PacksRepeatedScalars()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(RepeatedSchema.Schema);

        // field 1, LEN (0x0A), len 3, packed varints 1 2 3
        var bytes = codec.Serialize(new Repeated([1, 2, 3]));
        byte[] expected = [0x0A, 0x03, 0x01, 0x02, 0x03];
        int[] expectedNums = [1, 2, 3];
        Assert.Equal(expected, bytes);
        Assert.Equal(expectedNums, codec.Deserialize(bytes).Nums);
    }

    [Fact]
    public void DecodesPackedScalarsWithProtoNumType()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(RepeatedSignedSchema.Schema);

        // field 1, LEN, packed sint32 values: zigzag(-1)=1, zigzag(75)=150.
        byte[] bytes = [0x0A, 0x03, 0x01, 0x96, 0x01];
        int[] expectedNums = [-1, 75];

        Assert.Equal(expectedNums, codec.Deserialize(bytes).Nums);
        Assert.Equal(bytes, codec.Serialize(new RepeatedSigned(expectedNums)));
    }

    [Fact]
    public void EncodesMapValuesWithValueProtoNumType()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(IntMapHolderSchema.Schema);

        // field 1, LEN, entry { key: "a", value: sint32(-1) }
        byte[] bytes = [0x0A, 0x05, 0x0A, 0x01, 0x61, 0x10, 0x01];
        var expected = new Dictionary<string, int> { ["a"] = -1 };

        Assert.Equal(bytes, codec.Serialize(new IntMapHolder(expected)));
        Assert.Equal(expected, codec.Deserialize(bytes).Values);
    }

    [Fact]
    public void DecodesAbsentRepeatedAndMapFieldsAsEmptyCollections()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(EmptyCollectionsSchema.Schema);

        var result = codec.DeserializeBytes([]);

        Assert.Empty(result.Nums);
        Assert.Empty(result.Metadata.Values);
        Assert.Empty(codec.Serialize(result));
    }

    // ---- a rich message exercising nested/map/enum/timestamp/optional presence ----

    private static Book EmptyBook(string id, DateTimeOffset? publishedAt) =>
        new(
            Cat: Category.Unspecified,
            Id: id,
            Metadata: new Dictionary<string, string>(),
            Tags: [],
            PublishedAt: publishedAt
        );

    [Fact]
    public void RoundTripsRichMessage()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(BookSchema.Schema);
        var book = new Book(
            Id: "abc",
            PageCount: 534,
            Checksum: unchecked((long)0xF05CA1A5CA1A5CA1UL),
            Tags: ["fp", "scala"],
            Metadata: new Dictionary<string, string> { ["publisher"] = "Manning" },
            Detail: new Nested(42),
            Cat: Category.Science,
            PublishedAt: new DateTimeOffset(2023, 8, 29, 0, 0, 0, TimeSpan.Zero)
        );

        var result = codec.Deserialize(codec.Serialize(book));

        Assert.Equal(book.Id, result.Id);
        Assert.Equal(book.PageCount, result.PageCount);
        Assert.Equal(book.Checksum, result.Checksum);
        Assert.Equal(book.Tags, result.Tags);
        Assert.Equal(book.Metadata.Values, result.Metadata.Values);
        Assert.Equal(book.Detail, result.Detail);
        Assert.Equal(book.Cat, result.Cat);
        Assert.Equal(book.PublishedAt, result.PublishedAt);
    }

    [Fact]
    public void EncodesPreUnixFractionalTimestampCanonically()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(BookSchema.Schema);
        var book = EmptyBook(
            "pre",
            new DateTimeOffset(1969, 12, 31, 23, 59, 59, 500, TimeSpan.Zero)
        );

        var bytes = codec.Serialize(book);

        // field 11 (timestamp), LEN 17:
        //   seconds = -1 as int64 varint (10 bytes)
        //   nanos = 500000000
        byte[] timestampField =
        [
            0x5A,
            0x11,
            0x08,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0x01,
            0x10,
            0x80,
            0xCA,
            0xB5,
            0xEE,
            0x01,
        ];
        Assert.True(bytes.AsSpan().IndexOf(timestampField) >= 0);
        Assert.Equal(book.PublishedAt, codec.Deserialize(bytes).PublishedAt);
    }

    [Fact]
    public void OmitsAbsentOptionalFields()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(BookSchema.Schema);
        var book = EmptyBook("x", publishedAt: null);

        var bytes = codec.Serialize(book);

        // Only id (field 1, "x") and cat (field 7, value 0) are present.
        // id:  0A 01 78    cat: 38 00
        byte[] expected = [0x0A, 0x01, 0x78, 0x38, 0x00];
        Assert.Equal(expected, bytes);
        var result = codec.Deserialize(bytes);
        Assert.Null(result.PageCount);
        Assert.Null(result.Detail);
        Assert.Null(result.PublishedAt);
    }

    [Fact]
    public void EncodesStringEnumAsProtoOrdinal()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(PaintingSchema.Schema);

        // UNSPECIFIED=0, RED=1, GREEN=2, BLUE=3 → field 1 varint 2 for GREEN.
        byte[] expected = [0x08, 0x02];
        Assert.Equal(expected, codec.Serialize(new Painting(Color.Green)));
        Assert.Equal(
            new Painting(Color.Blue),
            codec.Deserialize(codec.Serialize(new Painting(Color.Blue)))
        );
    }

    [Fact]
    public void RoundTripsSparseMapWithNullValues()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(AttributedSchema.Schema);
        var input = new Attributed(
            new Dictionary<string, string?> { ["subtitle"] = "An Intro", ["series"] = null }
        );

        var result = codec.Deserialize(codec.Serialize(input));

        Assert.Equal("An Intro", result.Attrs["subtitle"]);
        Assert.Null(result.Attrs["series"]);
    }

    [Fact]
    public void InlinesOneOfIntoParentMessage()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(QuerySchema.Schema);

        // filter=byId("z") is written at the case's own field 3 (LEN), not the member's field 2,
        // and not wrapped in a sub-message: 1A 01 7A
        byte[] expected = [0x1A, 0x01, 0x7A];
        Assert.Equal(expected, codec.Serialize(new Query(Filter: new Filter.ById("z"))));

        var result = codec.Deserialize(codec.Serialize(new Query(new Filter.ByNum(42), 7)));
        Assert.Equal(7, result.Page);
        Assert.Equal(new Filter.ByNum(42), result.Filter);
    }

    [Fact]
    public void RoundTripsDocumentAsValue()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(EnvelopeSchema.Schema);

        var payload = Document.From(
            new Dictionary<string, Document>
            {
                ["name"] = Document.From("ada"),
                ["age"] = Document.From(36m),
                ["admin"] = Document.From(true),
                ["tags"] = Document.From([Document.From("x"), Document.From("y")]),
            }
        );

        var result = codec.Deserialize(codec.Serialize(new Envelope(payload))).Payload.AsObject();

        Assert.Equal("ada", result["name"].AsString());
        Assert.Equal(36m, result["age"].AsNumber());
        Assert.True(result["admin"].AsBoolean());
        Assert.Equal("y", result["tags"].AsArray()[1].AsString());
    }

    [Fact]
    public void BackpatchesMultiByteNestedMessageLengths()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(EnvelopeSchema.Schema);
        var payload = Document.From(new string('x', 128));

        var bytes = codec.Serialize(new Envelope(payload));

        Assert.Equal([0x0A, 0x83, 0x01, 0x1A, 0x80, 0x01], bytes[..6]);
        Assert.Equal(payload, codec.Deserialize(bytes).Payload);
    }

    /// <summary>
    /// A framework shape carries no <c>@protoIndex</c> — it comes from the runtime, not a model file
    /// — so the codec numbers its members by declaration order instead. The server runtime can
    /// return one from any operation, so a gRPC service has to be able to put it on the wire.
    /// </summary>
    [Fact]
    public void NumbersFrameworkShapeMembersByDeclarationOrder()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(ValidationExceptionSchema.Schema);

        var bytes = codec.Serialize(
            new ValidationException("nope", [new ValidationExceptionField("/a", "bad")])
        );

        // 0A 04 'n' 'o' 'p' 'e'                  (message = field 1, LEN)
        // 12 09 0A 02 '/' 'a' 12 03 'b' 'a' 'd'  (fieldList = field 2, holding path=1, message=2)
        Assert.Equal(
            "0A046E6F706512090A022F611203626164",
            Convert.ToHexString(bytes),
            StringComparer.Ordinal
        );

        var round = codec.Deserialize(bytes);
        Assert.Equal("nope", round.Message);
        Assert.Equal("/a", Assert.Single(round.FieldList).Path);
    }

    /// <summary>A modeled shape still has to say so: order is not a number a model may omit.</summary>
    [Fact]
    public void RejectsAModeledMemberWithNoProtoIndex()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ProtoCodecFactory.Default.FromSchema(UnnumberedSchema.Schema)
        );

        Assert.Contains(
            "nsmithy.tests.proto#Unnumbered$name",
            ex.Message,
            StringComparison.Ordinal
        );
    }

    private static readonly CodecFactoryOptions Lenient = new() { ReadMode = WireReadMode.Lenient };

    public static TheoryData<WireReadMode> ReadModes() =>
        new(WireReadMode.Strict, WireReadMode.Lenient);

    private static ICodec<T> Codec<T>(Schema<T> schema, WireReadMode mode) =>
        ProtoCodecFactory.Default.FromSchema(schema, new CodecFactoryOptions { ReadMode = mode });

    /// <summary>
    /// proto3 leaves a zero-valued scalar off the wire, so <c>Simple("", 5)</c> arrives as only its
    /// value field. The empty name is the sender's value, not a missing one.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReadModes))]
    public void ReadsAnAbsentRequiredStringAsEmpty(WireReadMode mode)
    {
        var codec = Codec(SimpleSchema.Schema, mode);

        Assert.Equal(new Simple("", 5), codec.DeserializeBytes([0x10, 0x05]));
        Assert.Equal(new Simple("", 0), codec.DeserializeBytes([]));
    }

    [Theory]
    [MemberData(nameof(ReadModes))]
    public void ReadsAbsentRequiredScalarsAsZeroValues(WireReadMode mode)
    {
        var codec = Codec(ZeroValuesSchema.Schema, mode);

        var result = codec.DeserializeBytes([]);

        Assert.Equal("", result.Text);
        Assert.Empty(result.Data);
        Assert.Equal("", result.Shade.Value);
        Assert.Equal(Category.Unspecified, result.Cat);
        Assert.False(result.Flag);
        Assert.Equal(0, result.Count);
        Assert.Equal(0, result.Ratio);

        var round = codec.Deserialize(codec.Serialize(result));
        Assert.Equal(result with { Data = round.Data }, round);
        Assert.Empty(round.Data);
    }

    /// <summary>
    /// Ordinal 0 is the synthetic UNSPECIFIED value, which no Smithy member names, so it and an
    /// ordinal this model does not know read as the enum's unknown variant.
    /// </summary>
    [Theory]
    [InlineData((byte)0x00)]
    [InlineData((byte)0x09)]
    public void ReadsAStringEnumOrdinalWithNoMemberAsUnknown(byte ordinal)
    {
        var codec = ProtoCodecFactory.Default.FromSchema(PaintingSchema.Schema);

        var result = codec.DeserializeBytes([0x08, ordinal]);

        Assert.Equal("", result.Shade.Value);
        Assert.Equal([0x08, 0x00], codec.Serialize(result));
    }

    /// <summary>
    /// The last occurrence of a scalar field wins, including an ordinal with no member, which
    /// reads as the unknown variant rather than leaving the earlier value in place.
    /// </summary>
    [Theory]
    [InlineData((byte)0x00)]
    [InlineData((byte)0x09)]
    public void LastStringEnumOccurrenceWins(byte ordinal)
    {
        var codec = ProtoCodecFactory.Default.FromSchema(PaintingSchema.Schema);

        var result = codec.DeserializeBytes([0x08, 0x02, 0x08, ordinal]);

        Assert.Equal("", result.Shade.Value);
        Assert.Equal([0x08, 0x00], codec.Serialize(result));
        Assert.Equal(
            new Painting(Color.Green),
            codec.DeserializeBytes([0x08, ordinal, 0x08, 0x02])
        );
    }

    /// <summary>
    /// protobuf merges the occurrences of a singular message field, so a message split across
    /// several of them reads as one, completed once.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReadModes))]
    public void MergesASplitMessageField(WireReadMode mode)
    {
        // inner: name "a" (0A 03 0A 01 61), then inner: value 5 (0A 02 10 05).
        Assert.Equal(
            new Outer(new Simple("a", 5)),
            Codec(OuterSchema.Schema, mode)
                .DeserializeBytes([0x0A, 0x03, 0x0A, 0x01, 0x61, 0x0A, 0x02, 0x10, 0x05])
        );

        // A later occurrence supplies the required timestamp the first left out.
        Assert.Equal(
            DateTimeOffset.UnixEpoch.AddSeconds(5),
            Codec(StampedHolderSchema.Schema, mode)
                .DeserializeBytes([0x0A, 0x00, 0x0A, 0x04, 0x0A, 0x02, 0x08, 0x05])
                .Stamped.At
        );

        // Nested message fields merge too, and the last scalar wins.
        Assert.Equal(
            new Wrapper(new Outer(new Simple("b", 5))),
            Codec(WrapperSchema.Schema, mode)
                .DeserializeBytes([
                    .. (byte[])[0x0A, 0x07, 0x0A, 0x05, 0x0A, 0x01, 0x61, 0x10, 0x05],
                    .. (byte[])[0x0A, 0x05, 0x0A, 0x03, 0x0A, 0x01, 0x62],
                ])
        );
    }

    [Theory]
    [MemberData(nameof(ReadModes))]
    public void ReadsAbsentScalarsInANestedMessageAsZeroValues(WireReadMode mode)
    {
        var codec = Codec(OuterSchema.Schema, mode);

        Assert.Equal(
            new Outer(new Simple("", 5)),
            codec.DeserializeBytes([0x0A, 0x02, 0x10, 0x05])
        );
        Assert.Equal(new Outer(new Simple("", 0)), codec.DeserializeBytes([0x0A, 0x00]));
    }

    /// <summary>
    /// A message field, unlike a scalar, can be absent, so a missing required structure fails as a
    /// server reads it and takes its zero value as a client reads it.
    /// </summary>
    [Fact]
    public void AbsentRequiredStructureFollowsTheReadMode()
    {
        var strict = Assert.Throws<MissingRequiredMemberException>(() =>
            ProtoCodecFactory.Default.FromSchema(OuterSchema.Schema).DeserializeBytes([])
        );
        Assert.Equal("inner", strict.MemberName);
        Assert.Equal(
            new Outer(new Simple("", 0)),
            ProtoCodecFactory.Default.FromSchema(OuterSchema.Schema, Lenient).DeserializeBytes([])
        );

        var nested = Assert.Throws<MissingRequiredMemberException>(() =>
            ProtoCodecFactory
                .Default.FromSchema(WrapperSchema.Schema)
                .DeserializeBytes([0x0A, 0x00])
        );
        Assert.Equal(["outer", "inner"], nested.PathTokens);
        Assert.Equal(
            new Wrapper(new Outer(new Simple("", 0))),
            ProtoCodecFactory
                .Default.FromSchema(WrapperSchema.Schema, Lenient)
                .DeserializeBytes([0x0A, 0x00])
        );
    }

    [Fact]
    public void ReadModeReachesListElementsAndMapValues()
    {
        byte[] list = [0x0A, 0x00];
        Assert.Equal(
            ["items", "0", "inner"],
            Assert
                .Throws<MissingRequiredMemberException>(() =>
                    ProtoCodecFactory.Default.FromSchema(OutersSchema.Schema).Deserialize(list)
                )
                .PathTokens
        );
        Assert.Equal(
            new Outer(new Simple("", 0)),
            Assert.Single(
                ProtoCodecFactory
                    .Default.FromSchema(OutersSchema.Schema, Lenient)
                    .Deserialize(list)
                    .Items
            )
        );

        // One entry: key "k" (0A 01 6B), value an empty Outer (12 00).
        byte[] map = [0x0A, 0x05, 0x0A, 0x01, 0x6B, 0x12, 0x00];
        Assert.Equal(
            ["items", "k", "inner"],
            Assert
                .Throws<MissingRequiredMemberException>(() =>
                    ProtoCodecFactory
                        .Default.FromSchema(OuterMapHolderSchema.Schema)
                        .Deserialize(map)
                )
                .PathTokens
        );
        Assert.Equal(
            new Outer(new Simple("", 0)),
            ProtoCodecFactory
                .Default.FromSchema(OuterMapHolderSchema.Schema, Lenient)
                .Deserialize(map)
                .Items["k"]
        );
    }

    [Fact]
    public void AbsentRequiredTimestampAndDocumentFollowTheReadMode()
    {
        Assert.Throws<MissingRequiredMemberException>(() =>
            ProtoCodecFactory.Default.FromSchema(StampedSchema.Schema).DeserializeBytes([])
        );
        Assert.Equal(
            DateTimeOffset.UnixEpoch,
            ProtoCodecFactory
                .Default.FromSchema(StampedSchema.Schema, Lenient)
                .DeserializeBytes([])
                .At
        );

        Assert.Throws<MissingRequiredMemberException>(() =>
            ProtoCodecFactory.Default.FromSchema(EnvelopeSchema.Schema).DeserializeBytes([])
        );
        Assert.Equal(
            Document.Null,
            ProtoCodecFactory
                .Default.FromSchema(EnvelopeSchema.Schema, Lenient)
                .DeserializeBytes([])
                .Payload
        );
    }

    /// <summary>A union has no zero value, so a missing required one fails on either side.</summary>
    [Theory]
    [MemberData(nameof(ReadModes))]
    public void AbsentRequiredUnionThrows(WireReadMode mode)
    {
        Assert.Equal(
            "choice",
            Assert
                .Throws<MissingRequiredMemberException>(() =>
                    Codec(ChosenSchema.Schema, mode).DeserializeBytes([])
                )
                .MemberName
        );
        Assert.Equal(
            "filter",
            Assert
                .Throws<MissingRequiredMemberException>(() =>
                    Codec(FilteredSchema.Schema, mode).DeserializeBytes([])
                )
                .MemberName
        );
    }

    /// <summary>
    /// protobuf merges repeated occurrences of a oneof's message case and starts over when the case
    /// changes, whether the case sits in the union's own message or inlined in the structure's.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReadModes))]
    public void MergesSplitUnionMessageCases(WireReadMode mode)
    {
        var chosen = Codec(ChosenSchema.Schema, mode);
        var merged = new Chosen(new Choice.Simple(new Simple("a", 5)));

        // choice { simple { name: "a" } simple { value: 5 } }
        Assert.Equal(
            merged,
            chosen.DeserializeBytes([
                0x0A,
                0x09,
                0x12,
                0x03,
                0x0A,
                0x01,
                0x61,
                0x12,
                0x02,
                0x10,
                0x05,
            ])
        );
        // choice { simple { name: "a" } } choice { simple { value: 5 } }
        Assert.Equal(
            merged,
            chosen.DeserializeBytes([
                0x0A,
                0x05,
                0x12,
                0x03,
                0x0A,
                0x01,
                0x61,
                0x0A,
                0x04,
                0x12,
                0x02,
                0x10,
                0x05,
            ])
        );
        // choice { simple { name: "a" } text: "b" simple { value: 5 } }: the case change resets.
        Assert.Equal(
            new Chosen(new Choice.Simple(new Simple("", 5))),
            chosen.DeserializeBytes([
                0x0A,
                0x0C,
                0x12,
                0x03,
                0x0A,
                0x01,
                0x61,
                0x0A,
                0x01,
                0x62,
                0x12,
                0x02,
                0x10,
                0x05,
            ])
        );

        var filtered = Codec(FilteredSchema.Schema, mode);
        // simple { name: "a" } simple { value: 5 }
        Assert.Equal(
            new Filtered(new InlinedChoice.Simple(new Simple("a", 5))),
            filtered.DeserializeBytes([0x1A, 0x03, 0x0A, 0x01, 0x61, 0x1A, 0x02, 0x10, 0x05])
        );
        // simple { name: "a" } num: 7 simple { value: 5 }
        Assert.Equal(
            new Filtered(new InlinedChoice.Simple(new Simple("", 5))),
            filtered.DeserializeBytes([
                0x1A,
                0x03,
                0x0A,
                0x01,
                0x61,
                0x10,
                0x07,
                0x1A,
                0x02,
                0x10,
                0x05,
            ])
        );
        // simple { name: "a" } num: 7
        Assert.Equal(
            new Filtered(new InlinedChoice.Num(7)),
            filtered.DeserializeBytes([0x1A, 0x03, 0x0A, 0x01, 0x61, 0x10, 0x07])
        );
    }

    /// <summary>
    /// A google.protobuf.Value merges like any message: a repeated list_value or struct_value
    /// accumulates, and a different kind replaces it.
    /// </summary>
    [Fact]
    public void MergesSplitDocumentValues()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(EnvelopeSchema.Schema);
        // Value { list_value { values { string_value: "x" } } }
        byte[] listX = [0x0A, 0x07, 0x32, 0x05, 0x0A, 0x03, 0x1A, 0x01, 0x78];
        byte[] listY = [0x0A, 0x07, 0x32, 0x05, 0x0A, 0x03, 0x1A, 0x01, 0x79];
        // Value { struct_value { fields { key: "k" value { bool_value: true } } } }
        byte[] structK =
        [
            0x0A,
            0x0B,
            0x2A,
            0x09,
            0x0A,
            0x07,
            0x0A,
            0x01,
            0x6B,
            0x12,
            0x02,
            0x20,
            0x01,
        ];
        byte[] structJ =
        [
            0x0A,
            0x0B,
            0x2A,
            0x09,
            0x0A,
            0x07,
            0x0A,
            0x01,
            0x6A,
            0x12,
            0x02,
            0x20,
            0x01,
        ];

        var list = codec.DeserializeBytes([.. listX, .. listY]).Payload.AsArray();
        Assert.Equal(["x", "y"], list.Select(item => item.AsString()));

        var fields = codec.DeserializeBytes([.. structK, .. structJ]).Payload.AsObject();
        Assert.Equal(["j", "k"], fields.Keys.Order());

        Assert.Equal(
            ["y"],
            codec
                .DeserializeBytes([.. listX, .. structK, .. listY])
                .Payload.AsArray()
                .Select(item => item.AsString())
        );
    }

    /// <summary>
    /// The encoder writes a set zero value explicitly rather than omitting it, which every proto3
    /// parser accepts and which reads back the same as the omitted form.
    /// </summary>
    [Fact]
    public void WritesSetZeroValuesExplicitly()
    {
        var codec = ProtoCodecFactory.Default.FromSchema(SimpleSchema.Schema);

        var bytes = codec.Serialize(new Simple("", 0));

        Assert.Equal([0x0A, 0x00, 0x10, 0x00], bytes);
        Assert.Equal(new Simple("", 0), codec.Deserialize(bytes));
        Assert.Equal(new Simple("", 0), codec.DeserializeBytes([]));
    }
}
