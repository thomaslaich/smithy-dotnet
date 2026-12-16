using System.Globalization;
using System.Text;
using System.Xml;
using NSmithy.Codecs.Xml;
using NSmithy.Core.Serde;
using Nsmithy.Tests.Xml;
using Nsmithy.Tests.Xml.Schemas;

namespace NSmithy.Tests.Codecs.Xml;

public sealed class XmlCodecTests
{
    [Fact]
    public void DeserializesWrappedListUnderDefaultNamespace()
    {
        // Real AWS restXml responses (e.g. S3 ListBuckets) put a default xmlns on the
        // root that every descendant inherits, while the schema's element names are
        // unqualified. Element lookups must match on local name; namespace-sensitive
        // matching misses every child and the wrapped list comes back empty.
        var codec = XmlCodecFactory.Default.FromSchema(CatalogSchema.Schema);

        var xml =
            "<Catalog xmlns=\"urn:example\"><items><member>a</member><member>b</member></items></Catalog>";
        var decoded = codec.DeserializeText(xml);

        Assert.Equal(["a", "b"], decoded.Items!);
    }

    [Fact]
    public void SerializesDefaultNamespaceAcrossDescendants()
    {
        var xml = XmlCodecFactory
            .Default.FromSchema(NamespacedCatalogSchema.Schema)
            .SerializeText(new NamespacedCatalog(["a", "b"]));

        Assert.Equal(
            "<Catalog xmlns=\"urn:example\"><items><member>a</member><member>b</member></items></Catalog>",
            xml
        );
    }

    [Fact]
    public void DeserializesWhitespaceOnlyScalar()
    {
        var decoded = XmlCodecFactory
            .Default.FromSchema(Schemas.String)
            .DeserializeText("<String>  </String>");

        Assert.Equal("  ", decoded);
    }

    [Fact]
    public void DeserializesRealS3ListBucketsResponse()
    {
        // The exact shape of a real S3 ListBuckets response: a default xmlns on the root, a
        // non-flattened list whose items are named by the member's @xmlName ("Bucket") rather than
        // the default "member". Requires both the local-name element matching and the element-schema
        // trait overlay that carries the member's @xmlName.
        var codec = XmlCodecFactory.Default.FromSchema(ListAllMyBucketsResultSchema.Schema);

        var xml =
            "<ListAllMyBucketsResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">"
            + "<Buckets><Bucket><Name>assets</Name></Bucket><Bucket><Name>logs</Name></Bucket></Buckets>"
            + "</ListAllMyBucketsResult>";
        var decoded = codec.DeserializeText(xml);

        Assert.Equal(["assets", "logs"], decoded.Buckets!.Select(bucket => bucket.Name));
    }

    [Fact]
    public void XmlCodecRoundTripsNestedStructure()
    {
        var input = new Person(Name: "Ada", Age: 36, Address: new Address("London"));
        var expectedXml =
            "<Person><name>Ada</name><age>36</age><address><city>London</city></address></Person>";
        var codec = XmlCodecFactory.Default.FromSchema(PersonSchema.Schema);

        var xml = codec.SerializeText(input);
        var decoded = codec.DeserializeText(xml);

        Assert.Equal(expectedXml, xml);
        Assert.Equal(input, decoded);
    }

    [Fact]
    public void NonErrorMessageMemberMatchesCaseSensitively()
    {
        var codec = XmlCodecFactory.Default.FromSchema(NoteSchema.Schema);

        Assert.Equal("hi", codec.DeserializeText("<Note><message>hi</message></Note>").Message);
        Assert.Null(codec.DeserializeText("<Note><Message>hi</Message></Note>").Message);
    }

    [Fact]
    public void XmlCodecFillsMissingRequiredMembersWhenAsked()
    {
        const string xml = "<Person><address/></Person>";
        var filling = XmlCodecFactory.Default.FromSchema(
            PersonSchema.Schema,
            new CodecFactoryOptions { ReadMode = WireReadMode.Lenient }
        );
        var strict = XmlCodecFactory.Default.FromSchema(PersonSchema.Schema);

        Assert.Equal(
            new Person(Name: "", Age: 0, Address: new Address("")),
            filling.DeserializeText(xml)
        );
        Assert.Throws<MissingRequiredMemberException>(() => strict.DeserializeText(xml));
    }

    [Fact]
    public void ReadsFlattenedItemsSplitByOtherElements()
    {
        var codec = XmlCodecFactory.Default.FromSchema(BagSchema.Schema);

        var decoded = codec.DeserializeText(
            "<Bag xmlns:xsi=\"urn:x\"><item>a</item><other>x</other><unknown><item>no</item></unknown><item>b</item>"
                + "<item>c</item></Bag>"
        );

        Assert.Equal(["a", "b", "c"], decoded.Item!);
        Assert.Equal("x", decoded.Other);
    }

    [Fact]
    public void InterleavedCollectionsDoNotCopyEarlierItems()
    {
        var codec = XmlCodecFactory.Default.FromSchema(BagSchema.Schema);
        const int count = 1000;
        var body = new StringBuilder("<Bag xmlns:xsi='urn:x'>");
        for (var i = 0; i < count; i++)
        {
            body.Append(
                CultureInfo.InvariantCulture,
                $"<item>{i}</item><Entry><key>{i}</key><value>x</value></Entry>"
            );
        }

        var payload = Encoding.UTF8.GetBytes(body.Append("</Bag>").ToString());
        var before = GC.GetAllocatedBytesForCurrentThread();
        var decoded = codec.Deserialize(payload);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(count, decoded.Item!.Count);
        Assert.Equal(count, decoded.Entries!.Count);
        Assert.Equal("999", decoded.Item[^1]);
        // Rebuilding both collections per run used about 50 MB for this payload.
        Assert.InRange(allocated, 0, 4L * 1024 * 1024);
    }

    [Fact]
    public void BufferedMapValueRetainsInheritedAttributeNamespaces()
    {
        var decoded = XmlCodecFactory
            .Default.FromSchema(BagMapSchema.Schema)
            .DeserializeText(
                "<BagMap xmlns:xsi='urn:x' xmlns:x='urn:x'><entry><value x:kind='k'><item>a</item></value><key>b</key></entry></BagMap>"
            );

        Assert.Equal("k", decoded["b"].Kind);
        Assert.Equal(["a"], decoded["b"].Item!);
    }

    [Fact]
    public void RecursiveMemberStopsAtTheLastChild()
    {
        var decoded = XmlCodecFactory
            .Default.FromSchema(ChainSchema.Schema)
            .DeserializeText("<Chain><next><label>last</label></next></Chain>");

        Assert.Equal("last", decoded.Next!.Label);
        Assert.Null(decoded.Next.Next);
    }

    [Fact]
    public void ReadsMapEntriesWithTheValueFirst()
    {
        var codec = XmlCodecFactory.Default.FromSchema(BagSchema.Schema);

        var decoded = codec.DeserializeText(
            "<Bag xmlns:xsi=\"urn:x\"><Entry><value>1</value><key>k1</key></Entry><other>x</other>"
                + "<Entry><key>k2</key><value>2</value></Entry><Entry><value>3</value></Entry>"
                + "<map><entry><value>4</value><key>m</key></entry></map></Bag>"
        );

        Assert.Equal(
            new Dictionary<string, string> { ["k1"] = "1", ["k2"] = "2" },
            decoded.Entries
        );
        Assert.Equal(new Dictionary<string, string> { ["m"] = "4" }, decoded.Map);
    }

    [Fact]
    public void ReadsAttributesUnionsAndSkipsUnknownElements()
    {
        var codec = XmlCodecFactory.Default.FromSchema(BagSchema.Schema);

        var decoded = codec.DeserializeText(
            "<Bag xmlns:xsi=\"urn:x\" id=\"7\" xsi:kind=\"k\"><unknown><other>no</other></unknown>"
                + "<choice><b>3</b><a>ignored</a></choice><other>x</other><other>later</other></Bag>"
        );

        Assert.Equal("7", decoded.Id);
        Assert.Equal("k", decoded.Kind);
        Assert.Equal(Choice.FromB(3), decoded.Choice);
        Assert.Equal("x", decoded.Other);
    }

    [Theory]
    [InlineData("<Echo>hello</Echo>", "hello")]
    [InlineData("<Echo><Echo>inner</Echo></Echo>", "inner")]
    public void ReadsAMemberNamedLikeItsStructureFromTheStructure(string xml, string expected)
    {
        var codec = XmlCodecFactory.Default.FromSchema(EchoSchema.Schema);

        Assert.Equal(expected, codec.DeserializeText(xml).Text);
    }

    [Theory]
    [InlineData("<Oops><Message>any</Message></Oops>", "any")]
    [InlineData("<Oops><Message>any</Message><message>exact</message></Oops>", "exact")]
    [InlineData("<Oops><message>exact</message><Message>any</Message></Oops>", "exact")]
    public void ErrorMessagePrefersItsExactName(string xml, string expected)
    {
        var codec = XmlCodecFactory.Default.FromSchema(OopsSchema.Schema);

        Assert.Equal(expected, codec.DeserializeText(xml).Message);
    }

    [Fact]
    public void ReadsAnElementInsideALargerDocument()
    {
        var codec = XmlCodecFactory.Default.FromSchema(NoteSchema.Schema);
        using var reader = XmlPayload.CreateReader(
            Encoding.UTF8.GetBytes(
                "<Response><skip><message>no</message></skip><Note><message>hi</message></Note>"
                    + "<after/></Response>"
            )
        );
        reader.MoveToContent();

        Assert.True(XmlPayload.MoveToChild(reader, "Note"));
        Assert.Equal("hi", codec.Deserialize(reader).Message);
        Assert.Equal("after", reader.LocalName);
    }

    [Fact]
    public void ReaderHelpersRequireAnElement()
    {
        using var reader = XmlPayload.CreateReader("<a><b/></a>"u8.ToArray());
        Assert.True(XmlPayload.MoveToChild(reader, "b"));
        Assert.Equal("", XmlPayload.ReadText(reader));
        Assert.Throws<InvalidOperationException>(() => XmlPayload.ReadText(reader));
        XmlPayload.ReadToEnd(reader);
        Assert.Throws<InvalidOperationException>(() => XmlPayload.MoveToChild(reader, "b"));
        Assert.Throws<InvalidOperationException>(() => XmlPayload.ReadText(reader));
    }

    [Fact]
    public void ReadsMixedTextAndLeavesTheReaderOnTheNextSibling()
    {
        using var reader = XmlPayload.CreateReader(
            "<a><b>one<c>two</c><![CDATA[three]]></b><d/></a>"u8.ToArray()
        );
        Assert.True(XmlPayload.MoveToChild(reader, "b"));
        Assert.Equal("onetwothree", XmlPayload.ReadText(reader));
        Assert.Equal("d", reader.LocalName);
    }

    [Fact]
    public void RejectsMalformedXmlAfterTheValue()
    {
        var codec = XmlCodecFactory.Default.FromSchema(NoteSchema.Schema);

        Assert.Throws<XmlException>(() => codec.DeserializeText("<Note></Note><Note>"));
    }

    [Theory]
    [InlineData("<Bag xmlns:xsi=\"urn:x\"/>")]
    [InlineData("<Bag xmlns:xsi=\"urn:x\"></Bag>")]
    [InlineData("<Bag xmlns:xsi=\"urn:x\"><other>x</other></Bag>")]
    public void ReadsFlattenedCollectionsWithoutItemsAsEmpty(string xml)
    {
        var decoded = XmlCodecFactory.Default.FromSchema(BagSchema.Schema).DeserializeText(xml);

        Assert.Empty(decoded.Item!);
        Assert.Empty(decoded.Entries!);
    }

    [Fact]
    public void RequiredFlattenedListWithoutItemsIsSet()
    {
        var decoded = XmlCodecFactory
            .Default.FromSchema(TallySchema.Schema)
            .DeserializeText("<Tally/>");

        Assert.Empty(decoded.Count);
    }

    [Fact]
    public void WrappedListSkipsOtherChildren()
    {
        var decoded = XmlCodecFactory
            .Default.FromSchema(CatalogSchema.Schema)
            .DeserializeText(
                "<Catalog><items><member>a</member><other>x</other><member>b</member></items></Catalog>"
            );

        Assert.Equal(["a", "b"], decoded.Items!);
    }

    [Fact]
    public void RejectsAUnionWhoseFirstElementIsUnknown()
    {
        var codec = XmlCodecFactory.Default.FromSchema(BagSchema.Schema);

        Assert.Throws<InvalidOperationException>(() =>
            codec.DeserializeText(
                "<Bag xmlns:xsi=\"urn:x\"><choice><c>1</c><a>x</a></choice></Bag>"
            )
        );
    }
}
