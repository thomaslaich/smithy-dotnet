using NSmithy.Codecs.Cbor;
using NSmithy.Codecs.Json;
using NSmithy.Codecs.Proto;
using NSmithy.Codecs.Xml;
using NSmithy.Core.Serde;
using Nsmithy.Tests.Proto;
using Nsmithy.Tests.Proto.Schemas;

namespace NSmithy.Tests.Codecs;

public sealed class SliceDeserializationTests
{
    public static TheoryData<string> Formats => ["json", "cbor", "proto", "xml"];

    public static TheoryData<string> ProjectionFormats => ["json", "cbor", "xml"];

    [Theory]
    [MemberData(nameof(Formats))]
    public void ACodecReadsASliceOfALargerBuffer(string format)
    {
        var codec = Factory(format).FromSchema(SimpleSchema.Schema);
        var value = new Simple("hi", 300);

        var slice = Surround(codec.Serialize(value));

        Assert.Equal(value, codec.Deserialize(slice));
    }

    [Theory]
    [MemberData(nameof(ProjectionFormats))]
    public void AProjectionReadsASliceOfALargerBuffer(string format)
    {
        var schema = SimpleSchema.Schema;
        var codec = ((IProjectionCodecFactory)Factory(format)).FromProjection(
            Schemas.Project(schema, _ => true)
        );
        var value = new Simple("hi", 300);
        var builder = schema.CreateTypedBuilder();

        codec.ReadInto(Surround(codec.Serialize(value)), builder);

        Assert.Equal(value, schema.Build(builder));
    }

    [Fact]
    public void TheArrayOverloadRejectsNull()
    {
        var codec = JsonCodecFactory.Default.FromSchema(SimpleSchema.Schema);

        Assert.Throws<ArgumentNullException>(() => codec.Deserialize((byte[])null!));
    }

    // Bytes on both sides of the payload that no format would read as part of it.
    private static ReadOnlyMemory<byte> Surround(byte[] payload)
    {
        var buffer = new byte[payload.Length + 6];
        buffer.AsSpan().Fill(0xFF);
        payload.CopyTo(buffer, 3);
        return buffer.AsMemory(3, payload.Length);
    }

    private static ICodecFactory Factory(string format) =>
        format switch
        {
            "json" => JsonCodecFactory.Default,
            "cbor" => CborCodecFactory.Default,
            "xml" => XmlCodecFactory.Default,
            _ => ProtoCodecFactory.Default,
        };
}
