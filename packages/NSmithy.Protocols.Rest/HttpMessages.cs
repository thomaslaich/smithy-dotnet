using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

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
