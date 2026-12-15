using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>An <c>@httpPayload</c> member as the body of an HTTP message, with its media type.</summary>
internal readonly record struct RestBody(
    byte[] Content,
    string? ContentType,
    Stream? StreamingContent = null,
    long? StreamingContentLength = null,
    IAsyncEnumerable<ReadOnlyMemory<byte>>? EventStreamingContent = null
)
{
    /// <summary>No body — the member was null/absent, so neither content nor Content-Type is written.</summary>
    public static RestBody None { get; } = new([], null);

    public bool HasContent =>
        EventStreamingContent is not null
        || StreamingContent is not null
        || Content.Length > 0
        || ContentType is not null;

    public SmithyHttpBody ToHttpBody() =>
        EventStreamingContent is not null ? new SmithyHttpBody.EventStreaming(EventStreamingContent)
        : StreamingContent is not null
            ? new SmithyHttpBody.Streaming(StreamingContent, StreamingContentLength)
        : HttpMessages.FromBytes(Content);
}
