using System.Text;
using System.Xml.Linq;
using NSmithy.Codecs.Xml;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.Rest;

namespace NSmithy.Protocols.RestXml;

/// <summary>
/// The restXml protocol: XML bodies, string/enum payloads as raw text, and errors encoded in the
/// XML body. Its server writes no modeled errors, so it names no error type header.
/// </summary>
public sealed class RestXmlProtocol : IProtocol
{
    private static readonly RestDialect Dialect = new()
    {
        BodyFormat = (service, readMode) => new XmlRestBodyCodecFactory(service, readMode),
        ReadErrorType = DeserializeErrorType,
        WritesStringPayloadsAsText = true,
        ErrorTypeHeader = null,
    };

    /// <summary>
    /// Applies the protocol to a service, yielding per-operation protocols. REST derives each
    /// operation's plan from its <c>@http</c> trait; the service contributes its errors and its
    /// <c>@xmlNamespace</c>.
    /// </summary>
    public IServiceProtocol ForService(ServiceSchema service) =>
        new RestServiceProtocol(service, Dialect);

    public static string? DeserializeErrorType(SmithyHttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Content.Length == 0)
        {
            return null;
        }

        var document = XDocument.Parse(response.ContentText);
        var root =
            document.Root
            ?? throw new InvalidOperationException(
                "Response body was missing an XML root element."
            );
        var errorRoot = string.Equals(
            root.Name.LocalName,
            "ErrorResponse",
            StringComparison.Ordinal
        )
            ? root.Elements().FirstOrDefault(element => element.Name.LocalName == "Error") ?? root
            : root;
        return errorRoot
            .Elements()
            .FirstOrDefault(element => element.Name.LocalName == "Code")
            ?.Value;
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

        public ReadOnlyMemory<byte> PrepareErrorBody(ReadOnlyMemory<byte> content)
        {
            var root = XElement.Parse(Encoding.UTF8.GetString(content.Span));
            if (!string.Equals(root.Name.LocalName, "ErrorResponse", StringComparison.Ordinal))
                return content;

            var error = root.Elements()
                .FirstOrDefault(element =>
                    string.Equals(element.Name.LocalName, "Error", StringComparison.Ordinal)
                );
            return error is null
                ? content
                : Encoding.UTF8.GetBytes(error.ToString(SaveOptions.DisableFormatting));
        }
    }
}
