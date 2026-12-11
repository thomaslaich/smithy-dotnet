using System.Runtime.InteropServices;

namespace NSmithy.Http;

public abstract record SmithyHttpBody
{
    private SmithyHttpBody() { }

    public static SmithyHttpBody Empty { get; } = new EmptyBody();

    private const int FirstReadSize = 4096;

    /// <summary>The buffered content of a <see cref="Bytes"/> body; empty for any other body.</summary>
    public ReadOnlyMemory<byte> BufferedContent =>
        this is Bytes bytes ? bytes.Content : ReadOnlyMemory<byte>.Empty;

    /// <summary>
    /// Opens the body for reading: a streaming body's own stream, a buffered body over its bytes,
    /// and an empty stream for anything else.
    /// </summary>
    public Stream OpenRead() =>
        this switch
        {
            Streaming streaming => streaming.Content,
            Bytes bytes => MemoryMarshal.TryGetArray(bytes.Content, out var segment)
                ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
                : new MemoryStream(bytes.Content.ToArray(), writable: false),
            _ => Stream.Null,
        };

    /// <summary>Disposes a streaming body's stream; other bodies hold nothing to release.</summary>
    public void DisposeStream()
    {
        if (this is Streaming streaming)
        {
            streaming.Content.Dispose();
        }
    }

    /// <summary>
    /// Reads <paramref name="stream"/> to its end into a pooled <see cref="Bytes"/> body, or
    /// returns <see cref="Empty"/> when it has no bytes. The first read goes into a small buffer;
    /// once bytes have arrived, a known length sizes the buffer, with a byte to spare so that a body
    /// of that length needs no further growth. A length that no array can hold counts as unknown,
    /// and a body longer or shorter than declared is still read whole. The stream is not disposed.
    /// </summary>
    public static async Task<SmithyHttpBody> BufferAsync(
        Stream stream,
        long? contentLength = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (contentLength == 0)
        {
            return Empty;
        }

        // Sized from the declared length only once a byte exists: a HEAD response declares the
        // length of a body it does not send.
        var declared = contentLength is { } length && length < Array.MaxLength ? (int)length : 0;
        var buffer = new SmithyPooledBuffer(
            declared > 0 ? Math.Min(declared + 1, FirstReadSize) : FirstReadSize
        );
        try
        {
            int read;
            while (
                (
                    read = await stream
                        .ReadAsync(buffer.GetMemory(), cancellationToken)
                        .ConfigureAwait(false)
                ) > 0
            )
            {
                var first = buffer.WrittenCount == 0;
                buffer.Advance(read);
                if (first && declared >= buffer.WrittenCount)
                {
                    _ = buffer.GetMemory(declared + 1 - buffer.WrittenCount);
                }
            }
        }
        catch
        {
            buffer.Dispose();
            throw;
        }

        if (buffer.WrittenCount == 0)
        {
            buffer.Dispose();
            return Empty;
        }

        return new Bytes(buffer);
    }

    /// <summary>
    /// Returns a pooled <see cref="Bytes"/> body's buffer to its pool; any other body holds none.
    /// Nothing may read the body afterwards. Returning it again does nothing.
    /// </summary>
    public void ReturnBuffer() => (this as Bytes)?.Owner?.Dispose();

    /// <summary>
    /// A buffered body. One built over a <see cref="SmithyPooledBuffer"/> owns that buffer until
    /// <see cref="ReturnBuffer"/> is called.
    /// </summary>
    public sealed record Bytes : SmithyHttpBody
    {
        public Bytes(ReadOnlyMemory<byte> content) => Content = content;

        /// <summary>A body over <paramref name="buffer"/>'s written bytes, which it takes over.</summary>
        public Bytes(SmithyPooledBuffer buffer)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            Content = buffer.WrittenMemory;
            Owner = buffer;
        }

        public ReadOnlyMemory<byte> Content { get; }

        internal SmithyPooledBuffer? Owner { get; }
    }

    public sealed record Streaming(Stream Content, long? ContentLength = null) : SmithyHttpBody
    {
        public Stream Content { get; } =
            Content ?? throw new ArgumentNullException(nameof(Content));
    }

    /// <summary>
    /// An event-stream body: protocol-framed message chunks, each written and flushed as one unit
    /// to preserve message boundaries on the wire. Carries an input or duplex event stream's
    /// request body; the protocol owns all framing, so the transport writes chunks and nothing more.
    /// </summary>
    public sealed record EventStreaming(IAsyncEnumerable<ReadOnlyMemory<byte>> Content)
        : SmithyHttpBody
    {
        public IAsyncEnumerable<ReadOnlyMemory<byte>> Content { get; } =
            Content ?? throw new ArgumentNullException(nameof(Content));
    }

    private sealed record EmptyBody : SmithyHttpBody;
}
