using System.Buffers.Binary;
using System.Globalization;

namespace NSmithy.Aws;

/// <summary>
/// Checksums a response body as the caller reads it and, at its end, compares the result with the
/// checksum the service sent. The read that reaches the end throws
/// <see cref="AwsChecksumMismatchException"/> on a mismatch. A body the caller stops reading early
/// is not validated.
/// </summary>
internal sealed class AwsChecksumValidatingStream(
    Stream inner,
    AwsChecksumHasher hasher,
    byte[] expected,
    string header,
    bool crc32Decimal
) : Stream
{
    private bool validated;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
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
        if (read.Length > 0)
        {
            hasher.Append(read);
            return;
        }

        // Zero bytes for a non-empty request is the end of the body.
        if (requested == 0 || validated)
        {
            return;
        }

        validated = true;
        Span<byte> actual = stackalloc byte[AwsChecksums.MaxHashSize];
        var length = hasher.GetHash(actual);
        if (!actual[..length].SequenceEqual(expected))
        {
            throw new AwsChecksumMismatchException(
                header,
                Format(expected),
                Format(actual[..length])
            );
        }
    }

    private string Format(ReadOnlySpan<byte> hash) =>
        crc32Decimal
            ? BinaryPrimitives.ReadUInt32BigEndian(hash).ToString(CultureInfo.InvariantCulture)
            : Convert.ToBase64String(hash);
}
