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

/// <summary>Reads bodies and headers of HTTP messages, and builds bodies, for the plans.</summary>
internal static class HttpMessages
{
    public static SmithyHttpBody FromBytes(byte[] content) =>
        content.Length == 0 ? SmithyHttpBody.Empty : new SmithyHttpBody.Bytes(content);

    public static ReadOnlyMemory<byte>? BytesOrNull(SmithyHttpBody body) =>
        body is SmithyHttpBody.Bytes bytes ? bytes.Content : null;

    public static Stream? StreamOrNull(SmithyHttpBody body) =>
        body is SmithyHttpBody.Streaming stream ? stream.Content : null;

    public static bool TryGetFirstHeader(
        IEnumerable<KeyValuePair<string, IReadOnlyList<string>>> headers,
        string name,
        out string value
    )
    {
        foreach (var header in headers)
        {
            if (
                string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)
                && header.Value.Count > 0
            )
            {
                value = header.Value[0];
                return true;
            }
        }

        value = string.Empty;
        return false;
    }
}
