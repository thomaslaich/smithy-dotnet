using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// Builds a server response from a structure's plan, the way a server writes an operation output
/// and a modeled error alike.
/// </summary>
internal static class RestResponseWriter
{
    /// <summary>Writes a response's bound members, and its headers into <paramref name="headers"/>.</summary>
    public static HttpMessageParts WriteHeaders<T, TBuilder>(
        RestStructPlan<T, TBuilder> bound,
        T value,
        Dictionary<string, IReadOnlyList<string>> headers
    )
    {
        var parts = new HttpMessageParts(uri: null);
        bound.Write(value, parts);
        if (parts.Headers is { } boundHeaders)
        {
            foreach (var (header, text) in boundHeaders)
            {
                headers[header.Name] = [text];
            }
        }

        if (parts.PrefixHeaders is { } boundPrefixHeaders)
        {
            foreach (var (name, text) in boundPrefixHeaders)
            {
                headers.TryAdd(name, [text]);
            }
        }

        return parts;
    }

    public static SmithyHttpServerResponse ToServerResponse(
        int statusCode,
        SmithyHttpBody body,
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers,
        IReadOnlyDictionary<string, IReadOnlyList<string>> contentHeaders
    ) => ToServerResponse(statusCode, ToChunks(body), ContentLength(body), headers, contentHeaders);

    public static SmithyHttpServerResponse ToServerResponse(
        int statusCode,
        IAsyncEnumerable<ReadOnlyMemory<byte>> body,
        long? contentLength,
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers,
        IReadOnlyDictionary<string, IReadOnlyList<string>> contentHeaders
    )
    {
        var response = new SmithyHttpServerResponse
        {
            StatusCode = statusCode,
            Body = body,
            ContentLength = contentLength,
        };
        foreach (var header in headers)
        {
            response.Headers[header.Key] = header.Value;
        }

        foreach (var header in contentHeaders)
        {
            response.Headers[header.Key] = header.Value;
        }

        return response;
    }

    private static IAsyncEnumerable<ReadOnlyMemory<byte>> ToChunks(SmithyHttpBody body) =>
        body switch
        {
            SmithyHttpBody.Bytes bytes => SmithyHttpServerResponse.SingleChunk(bytes.Content),
            SmithyHttpBody.Streaming streaming => ReadStream(streaming.Content),
            SmithyHttpBody.EventStreaming eventStreaming => eventStreaming.Content,
            _ => AsyncEnumerable.Empty<ReadOnlyMemory<byte>>(),
        };

    private static long? ContentLength(SmithyHttpBody body) =>
        body switch
        {
            SmithyHttpBody.Bytes bytes => bytes.Content.Length,
            SmithyHttpBody.Streaming streaming => streaming.ContentLength,
            SmithyHttpBody.EventStreaming => null,
            _ => 0L,
        };

    // A handler hands its response stream to the runtime, so the stream is disposed once written
    // (or once the host abandons the enumeration). The buffer is reused across iterations: valid
    // because the host writer consumes each chunk before pulling the next.
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadStream(
        Stream stream,
        [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default
    )
    {
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            int read;
            while (
                (read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0
            )
            {
                yield return buffer.AsMemory(0, read);
            }
        }
    }
}
