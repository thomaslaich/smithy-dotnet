using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Protocols.Rest;

/// <summary>The media type of an <c>@httpPayload</c> member, decided from its schema alone.</summary>
internal static class PayloadMediaType
{
    public const string EventStream = "application/vnd.amazon.eventstream";

    private static readonly ShapeId DefaultTrait = new("smithy.api", "default");

    /// <summary>
    /// Content-Type advertised for an <c>@httpPayload</c> member; used to precompute the request
    /// Accept header. Schema-kind based, so no value is needed.
    /// </summary>
    public static string Of(
        Schema target,
        IReadOnlyDictionary<ShapeId, Trait> traits,
        IRestBodyCodecFactory codecFactory,
        bool stringPayloadsAsText
    )
    {
        if (Declared(target, traits) is { } mediaType)
        {
            return mediaType;
        }

        return HttpBindingPlans.UnwrapNullable(target).Kind switch
        {
            _ when target.Resolved is IEventStreamSchema => EventStream,
            ShapeKind.Blob => codecFactory.BlobContentType,
            ShapeKind.String
            or ShapeKind.Enum when !UsesBodyCodec(target, traits, stringPayloadsAsText) =>
                "text/plain",
            _ => codecFactory.ContentType,
        };
    }

    public static bool UsesBodyCodec(
        Schema schema,
        IReadOnlyDictionary<ShapeId, Trait> traits,
        bool stringPayloadsAsText
    )
    {
        var kind = HttpBindingPlans.UnwrapNullable(schema).Kind;
        if (kind is not (ShapeKind.String or ShapeKind.Enum))
        {
            return true;
        }

        // String/enum payloads are raw text under restJson1/restXml; protocols that don't use raw
        // string payloads (alloy simpleRestJson) route them through the body codec, as do members
        // carrying an explicit @default.
        return traits.ContainsKey(DefaultTrait) || !stringPayloadsAsText;
    }

    /// <summary>The member's or its target's <c>@mediaType</c>, or null.</summary>
    public static string? Declared(Schema schema, IReadOnlyDictionary<ShapeId, Trait> traits) =>
        (
            traits.TryGetValue(RestTraits.MediaType, out var trait)
                ? trait
                : schema.GetTrait(RestTraits.MediaType)
        )?.Value.AsString();

    /// <summary>
    /// Whether an <c>@httpPayload</c> member carries bytes the protocol assigns no meaning to: a blob
    /// the model does not give a <c>@mediaType</c>. <c>application/octet-stream</c> is what such a
    /// payload is written as, not what it has to be read as, so a caller may label those bytes
    /// however it likes and a caller's <c>Accept</c> constrains nothing.
    /// </summary>
    public static bool IsOpaque(Schema target, IReadOnlyDictionary<ShapeId, Trait> traits) =>
        Declared(target, traits) is null
        && target.Resolved is not IEventStreamSchema
        && HttpBindingPlans.UnwrapNullable(target).Kind == ShapeKind.Blob;
}
