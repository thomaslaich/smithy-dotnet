using System.Xml;
using NSmithy.Codecs.Xml;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.Rest;

namespace NSmithy.Protocols.RestXml;

public sealed class RestXmlProtocol : IProtocol
{
    /// <summary>
    /// Binds the protocol to a service, yielding per-operation protocols. REST derives each
    /// operation's binding from its <c>@http</c> trait, so the service schema is accepted for a
    /// uniform factory signature but not otherwise consulted. restXml uses raw string payloads and
    /// encodes errors in the XML body (no error-type header); server-side error serialization isn't
    /// wired up yet, so no error-type header is supplied.
    /// </summary>
    public IServiceProtocol ForService(ServiceSchema service) =>
        new RestServiceProtocol(
            service,
            readMode => new XmlRestBodyCodecFactory(service, readMode),
            DeserializeErrorType,
            rawStringPayloads: true,
            errorTypeHeader: null
        );

    public static string? DeserializeErrorType(SmithyHttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Content.Length == 0)
        {
            return null;
        }

        // A wrapped error's code is in its Error element, or else in the wrapper itself.
        using (var reader = OpenDocument(response.Content))
        {
            if (!IsWrapped(reader))
            {
                return ReadCode(reader);
            }

            if (XmlPayload.MoveToChild(reader, "Error"))
            {
                return ReadCode(reader);
            }
        }

        using var wrapper = OpenDocument(response.Content);
        return ReadCode(wrapper);
    }

    // Whitespace-only text reads as empty in an error's code and in a wrapped error.
    private static XmlReader OpenDocument(
        ReadOnlyMemory<byte> content,
        bool ignoreWhitespace = true
    )
    {
        var reader = XmlPayload.CreateReader(content, ignoreWhitespace);
        reader.MoveToContent();
        return reader;
    }

    private static bool IsWrapped(XmlReader reader) =>
        string.Equals(reader.LocalName, "ErrorResponse", StringComparison.Ordinal);

    private static string? ReadCode(XmlReader reader)
    {
        var code = XmlPayload.MoveToChild(reader, "Code") ? XmlPayload.ReadText(reader) : null;
        XmlPayload.ReadToEnd(reader);
        return code;
    }

    private static void ReadInto<T, TBuilder>(
        IXmlProjectionCodec<T, TBuilder> codec,
        XmlReader reader,
        TBuilder builder
    )
    {
        codec.ReadInto(reader, builder);
        XmlPayload.ReadToEnd(reader);
    }

    private sealed class XmlRestBodyCodecFactory : IRestBodyCodecFactory
    {
        private static readonly ShapeId XmlNamespaceId = ShapeId.Parse("smithy.api#xmlNamespace");

        private readonly XmlCodecFactory codecFactory;
        private readonly WireReadMode readMode;

        public XmlRestBodyCodecFactory(ServiceSchema service, WireReadMode readMode)
        {
            this.readMode = readMode;
            if (service.GetTrait(XmlNamespaceId) is not { HasValue: true } trait)
            {
                codecFactory = XmlCodecFactory.Default;
                return;
            }

            var value = trait.Value.AsObject();
            var defaultNamespaceUri = value["uri"].AsString();
            var defaultNamespacePrefix = value.TryGetValue("prefix", out var prefix)
                ? prefix.AsString()
                : null;
            codecFactory = new XmlCodecFactory(defaultNamespaceUri, defaultNamespacePrefix);
        }

        public string ContentType => "application/xml";

        public string BlobContentType => "application/octet-stream";

        public ICodec<T> FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options = null) =>
            codecFactory.FromSchema(schema, ReadingAs(options));

        public ICodec<T> FromMember<T>(
            Schema<T> target,
            IReadOnlyDictionary<ShapeId, Trait> memberTraits,
            CodecFactoryOptions? options = null
        ) => codecFactory.FromMember(target, memberTraits, ReadingAs(options));

        public IProjectionCodec<T, TBuilder> FromProjection<T, TBuilder>(
            StructProjection<T, TBuilder> projection,
            CodecFactoryOptions? options = null
        ) => codecFactory.FromProjection(projection, ReadingAs(options));

        // Codecs read by this side's rules unless the caller picked a mode.
        private CodecFactoryOptions ReadingAs(CodecFactoryOptions? options) =>
            options?.ReadMode is not null
                ? options
                : (options ?? CodecFactoryOptions.Default) with
                {
                    ReadMode = readMode,
                };

        public void ReadErrorBody<T, TBuilder>(
            IProjectionCodec<T, TBuilder> codec,
            ReadOnlyMemory<byte> content,
            TBuilder builder
        )
        {
            if (codec is not IXmlProjectionCodec<T, TBuilder> xml)
            {
                codec.ReadInto(content, builder);
                return;
            }

            // An error wrapped in <ErrorResponse> is read from its <Error> element; anything else,
            // a wrapper without one included, is read as the error.
            using (var reader = OpenDocument(content, ignoreWhitespace: false))
            {
                if (!IsWrapped(reader))
                {
                    ReadInto(xml, reader, builder);
                    return;
                }
            }

            using (var reader = OpenDocument(content))
            {
                if (XmlPayload.MoveToChild(reader, "Error"))
                {
                    ReadInto(xml, reader, builder);
                    return;
                }
            }

            using var wrapper = OpenDocument(content, ignoreWhitespace: false);
            ReadInto(xml, wrapper, builder);
        }
    }
}
