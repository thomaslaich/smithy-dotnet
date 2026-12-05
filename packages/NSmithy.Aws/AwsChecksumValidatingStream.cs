using System.Diagnostics;

namespace NSmithy.Aws;

/// <summary>
/// A streamed response body that is checksummed as the caller reads it and compared with the
/// checksum the service sent once it is consumed: when the last byte of a declared length is read,
/// or at the end of a body of unknown length. That read throws
/// <see cref="AwsChecksumMismatchException"/> on a mismatch. A body the caller stops reading early
/// is not validated.
/// </summary>
public sealed class AwsChecksumValidatingStream : Stream
{
    private readonly Stream inner;
    private readonly AwsChecksumHasher hasher;
    private readonly byte[] expected;
    private readonly string header;
    private readonly bool crc32Decimal;
    private readonly long? contentLength;
    private readonly Activity? activity;
    private long consumed;
    private bool done;

    internal AwsChecksumValidatingStream(
        Stream inner,
        AwsChecksumAlgorithm algorithm,
        byte[] expected,
        string header,
        bool crc32Decimal,
        long? contentLength,
        Activity? activity
    )
    {
        this.inner = inner;
        hasher = AwsChecksumHasher.Create(algorithm);
        this.expected = expected;
        this.header = header;
        this.crc32Decimal = crc32Decimal;
        this.contentLength = contentLength;
        this.activity = activity;
        Algorithm = algorithm;
    }

    /// <summary>The algorithm of the checksum the body is validated against.</summary>
    public AwsChecksumAlgorithm Algorithm { get; }

    /// <summary>Whether the whole body was read and matched its checksum.</summary>
    public bool IsValidated { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => contentLength ?? inner.Length;

    public override long Position
    {
        get => consumed;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        Observe(buffer[..read], buffer.Length);
        return read;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Observe(buffer.Span[..read], buffer.Length);
        return read;
    }

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            hasher.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        hasher.Dispose();
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void Observe(ReadOnlySpan<byte> read, int requested)
    {
        if (done)
        {
            return;
        }

        if (read.Length > 0)
        {
            hasher.Append(read);
            consumed += read.Length;
            // The last declared byte completes the body; validate without waiting for an end read.
            if (contentLength is { } length && consumed >= length)
            {
                Complete();
            }

            return;
        }

        // Zero bytes for a non-empty request is the end of the body.
        if (requested > 0)
        {
            Complete();
        }
    }

    private void Complete()
    {
        done = true;
        Span<byte> actual = stackalloc byte[AwsChecksums.MaxHashSize];
        var length = hasher.GetHash(actual);
        AwsResponseChecksums.Verify(
            Algorithm,
            header,
            expected,
            actual[..length],
            crc32Decimal,
            activity
        );
        IsValidated = true;
    }
}
