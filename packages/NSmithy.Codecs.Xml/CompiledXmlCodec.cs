using System.Text;
using System.Xml;
using System.Xml.Linq;
using NSmithy.Core;
using NSmithy.Core.Serde;
using static NSmithy.Codecs.Xml.XmlWire;

namespace NSmithy.Codecs.Xml;

internal sealed class CompiledXmlCodec<T>(
    Schema<T> schema,
    bool materializeTopLevelDefaults,
    WireReadMode mode,
    IReadOnlyDictionary<ShapeId, Trait>? memberTraits = null,
    string? defaultNamespaceUri = null,
    string? defaultNamespacePrefix = null
) : IXmlCodec<T>
{
    private readonly XmlMemberPlan root = XmlPlans.Shared.ForRoot(schema, memberTraits);

    public byte[] Serialize(T value)
    {
        var element = new XElement(XmlTraits.GetXmlName(memberTraits) ?? RootElementName(schema));
        ApplyNamespace(
            element,
            XmlTraits.GetXmlNamespace(schema)
                ?? (
                    defaultNamespaceUri is null
                        ? null
                        : new XmlNamespace(defaultNamespaceUri, defaultNamespacePrefix)
                )
        );
        var serializer = new XmlShapeSerializer(element, root, materializeTopLevelDefaults);
        schema.Write(MemberIndex.Root, value, ref serializer);
        return Encoding.UTF8.GetBytes(
            element.ToString(SaveOptions.DisableFormatting | SaveOptions.OmitDuplicateNamespaces)
        );
    }

    public T Deserialize(ReadOnlyMemory<byte> payload)
    {
        if (payload.Length == 0)
        {
            return default!;
        }

        using var reader = XmlPayload.CreateReader(payload);
        var value = Deserialize(reader);
        XmlPayload.ReadToEnd(reader);
        return value;
    }

    public T Deserialize(XmlReader reader)
    {
        MoveToElement(reader);
        var deserializer = XmlShapeDeserializer.At(reader, root, mode);
        return schema.Read(ref deserializer);
    }
}

internal sealed class CompiledXmlProjectionCodec<T, TBuilder>(
    StructProjection<T, TBuilder> projection,
    bool materializeTopLevelDefaults,
    WireReadMode mode,
    string? defaultRootName,
    string? defaultNamespaceUri,
    string? defaultNamespacePrefix
) : IXmlProjectionCodec<T, TBuilder>
{
    private readonly XmlShapePlan plan = XmlPlans.Shared.ForProjection(
        (Schema)projection.Source,
        name => projection.GetMember(name) is not null
    );

    public byte[] Serialize(T value)
    {
        var source = (Schema)projection.Source;
        var element = new XElement(
            XmlTraits.GetXmlName(source) ?? defaultRootName ?? source.Id.Name
        );
        ApplyNamespace(
            element,
            XmlTraits.GetXmlNamespace(source)
                ?? (
                    defaultNamespaceUri is null
                        ? null
                        : new XmlNamespace(defaultNamespaceUri, defaultNamespacePrefix)
                )
        );
        if (value is not null)
        {
            var serializer = new XmlShapeSerializer(element, plan, materializeTopLevelDefaults);
            projection.Source.SerializeMembers(value, ref serializer);
        }

        return Encoding.UTF8.GetBytes(
            element.ToString(SaveOptions.DisableFormatting | SaveOptions.OmitDuplicateNamespaces)
        );
    }

    public void ReadInto(ReadOnlyMemory<byte> payload, TBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (payload.Length == 0)
        {
            return;
        }

        using var reader = XmlPayload.CreateReader(payload);
        ReadInto(reader, builder);
        XmlPayload.ReadToEnd(reader);
    }

    public void ReadInto(XmlReader reader, TBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        MoveToElement(reader);
        XmlShapeDeserializer.ReadMembers(reader, plan, projection.Source, builder, mode);
    }
}
