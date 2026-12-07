using NSmithy.Codecs.Cbor;
using NSmithy.Codecs.Json;
using NSmithy.Codecs.Proto;
using NSmithy.Codecs.Xml;
using NSmithy.Core.Serde;
using Nsmithy.Tests.Core;
using Nsmithy.Tests.Core.Schemas;
using JsonFixtures = Nsmithy.Tests.Json;
using JsonSchemas = Nsmithy.Tests.Json.Schemas;

namespace NSmithy.Tests.Codecs;

public sealed class CodecFactoryTests
{
    [Fact]
    public void FactoriesExposeTheirSupportedCapabilities()
    {
        Assert.IsAssignableFrom<IProjectionCodecFactory>(JsonCodecFactory.Default);
        Assert.IsAssignableFrom<IProjectionCodecFactory>(XmlCodecFactory.Default);
        Assert.IsAssignableFrom<IProjectionCodecFactory>(CborCodecFactory.Default);
        Assert.IsAssignableFrom<ICodecFactory>(ProtoCodecFactory.Default);
        Assert.IsNotAssignableFrom<IProjectionCodecFactory>(ProtoCodecFactory.Default);
    }

    [Fact]
    public void JsonFactoryRetainsTraitsFromTargetedMember()
    {
        var member = TimestampMember();
        var codec = JsonCodecFactory.Default.FromMember(
            TimestampTarget(member),
            member.MemberTraits
        );
        var value = new DateTimeOffset(2026, 8, 9, 12, 34, 56, TimeSpan.Zero);

        var json = codec.SerializeText(value);

        Assert.Equal("\"2026-08-09T12:34:56Z\"", json);
        Assert.Equal(value, codec.DeserializeText(json));
    }

    [Fact]
    public void XmlFactoryRetainsTraitsFromTargetedMember()
    {
        var member = TimestampMember();
        var codec = XmlCodecFactory.Default.FromMember(
            TimestampTarget(member),
            member.MemberTraits
        );
        var value = new DateTimeOffset(2026, 8, 9, 12, 34, 56, TimeSpan.Zero);

        var xml = codec.SerializeText(value);

        Assert.Equal("<CreatedAt>2026-08-09T12:34:56Z</CreatedAt>", xml);
        Assert.Equal(value, codec.DeserializeText(xml));
    }

    [Fact]
    public void CodecsCompiledConcurrentlyShareCompletePlans()
    {
        // Codecs of one factory share plans, and clients are constructed concurrently: every codec
        // must see a recursive shape's plan whole, never one another thread is still building.
        var input = new JsonFixtures.TreeNode(
            "root",
            [new JsonFixtures.TreeNode("leaf", [new JsonFixtures.TreeNode("deep")])]
        );
        // From a factory of its own, so the factory under test starts with no plans and its
        // workers race to build them.
        var expected = new JsonCodecFactory(honorJsonNameTrait: false)
            .FromSchema(JsonSchemas.TreeNodeSchema.Schema)
            .SerializeText(input);
        var factory = new JsonCodecFactory(honorJsonNameTrait: false);
        // Dedicated threads, so every worker is running when the barrier releases them.
        var payloads = new string[Math.Clamp(Environment.ProcessorCount, 4, 16)][];
        using var start = new Barrier(payloads.Length);
        var workers = Enumerable
            .Range(0, payloads.Length)
            .Select(index => new Thread(() =>
            {
                start.SignalAndWait();
                var json = factory.FromSchema(JsonSchemas.TreeNodeSchema.Schema);
                var cbor = CborCodecFactory.Default.FromSchema(JsonSchemas.TreeNodeSchema.Schema);
                var xml = XmlCodecFactory.Default.FromSchema(JsonSchemas.TreeNodeSchema.Schema);
                payloads[index] =
                [
                    json.SerializeText(input),
                    json.SerializeText(cbor.Deserialize(cbor.Serialize(input))),
                    json.SerializeText(xml.Deserialize(xml.Serialize(input))),
                ];
            }))
            .ToList();
        workers.ForEach(worker => worker.Start());
        workers.ForEach(worker => worker.Join());

        Assert.All(
            payloads.SelectMany(payload => payload),
            payload => Assert.Equal(expected, payload)
        );
    }

    private static MemberSchema TimestampMember() =>
        Assert.IsAssignableFrom<IStructSchema>(TimestampPayloadSchema.Schema).GetMember("value")!;

    private static Schema<DateTimeOffset?> TimestampTarget(MemberSchema member) =>
        Assert.IsAssignableFrom<Schema<DateTimeOffset?>>(member.Target);
}
