using System.Buffers.Binary;
using System.IO.Hashing;
using System.Security.Cryptography;

namespace NSmithy.Aws;

/// <summary>
/// The checksums of the AWS <c>httpChecksum</c> trait: their wire names, headers, and values. A
/// CRC is sent as its big-endian bytes, every checksum base64-encoded.
/// </summary>
public static class AwsChecksums
{
    /// <summary>The longest checksum, SHA-256, in bytes.</summary>
    public const int MaxHashSize = 32;

    /// <summary>The algorithm's name in a model's <c>ChecksumAlgorithm</c> enum, such as CRC32C.</summary>
    public static string GetName(AwsChecksumAlgorithm algorithm) =>
        algorithm switch
        {
            AwsChecksumAlgorithm.Crc32 => "CRC32",
            AwsChecksumAlgorithm.Crc32C => "CRC32C",
            AwsChecksumAlgorithm.Crc64Nvme => "CRC64NVME",
            AwsChecksumAlgorithm.Sha1 => "SHA1",
            AwsChecksumAlgorithm.Sha256 => "SHA256",
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null),
        };

    /// <summary>The header that carries the checksum, such as <c>x-amz-checksum-crc32c</c>.</summary>
    public static string GetHeaderName(AwsChecksumAlgorithm algorithm) =>
        algorithm switch
        {
            AwsChecksumAlgorithm.Crc32 => "x-amz-checksum-crc32",
            AwsChecksumAlgorithm.Crc32C => "x-amz-checksum-crc32c",
            AwsChecksumAlgorithm.Crc64Nvme => "x-amz-checksum-crc64nvme",
            AwsChecksumAlgorithm.Sha1 => "x-amz-checksum-sha1",
            AwsChecksumAlgorithm.Sha256 => "x-amz-checksum-sha256",
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null),
        };

    /// <summary>The checksum's length in bytes.</summary>
    public static int GetHashSize(AwsChecksumAlgorithm algorithm) =>
        algorithm switch
        {
            AwsChecksumAlgorithm.Crc32 or AwsChecksumAlgorithm.Crc32C => 4,
            AwsChecksumAlgorithm.Crc64Nvme => 8,
            AwsChecksumAlgorithm.Sha1 => 20,
            AwsChecksumAlgorithm.Sha256 => 32,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null),
        };

    /// <summary>Parses an algorithm name, ignoring case.</summary>
    public static bool TryParse(string? name, out AwsChecksumAlgorithm algorithm)
    {
        if (name is not null)
        {
            foreach (var candidate in All)
            {
                if (string.Equals(name, GetName(candidate), StringComparison.OrdinalIgnoreCase))
                {
                    algorithm = candidate;
                    return true;
                }
            }
        }

        algorithm = default;
        return false;
    }

    /// <summary>
    /// Writes the checksum of <paramref name="data"/> to <paramref name="destination"/> and returns
    /// its length.
    /// </summary>
    public static int Compute(
        AwsChecksumAlgorithm algorithm,
        ReadOnlySpan<byte> data,
        Span<byte> destination
    )
    {
        switch (algorithm)
        {
            case AwsChecksumAlgorithm.Crc32:
                BinaryPrimitives.WriteUInt32BigEndian(destination, Crc32.HashToUInt32(data));
                return 4;
            case AwsChecksumAlgorithm.Crc32C:
                BinaryPrimitives.WriteUInt32BigEndian(destination, Crc32C.Hash(data));
                return 4;
            case AwsChecksumAlgorithm.Crc64Nvme:
                BinaryPrimitives.WriteUInt64BigEndian(destination, Crc64Nvme.Hash(data));
                return 8;
            case AwsChecksumAlgorithm.Sha1:
#pragma warning disable CA5350 // SHA-1 is an algorithm the service offers, not a security choice.
                return SHA1.HashData(data, destination);
#pragma warning restore CA5350
            case AwsChecksumAlgorithm.Sha256:
                return SHA256.HashData(data, destination);
            default:
                throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null);
        }
    }

    /// <summary>The base64-encoded checksum of <paramref name="data"/>, as its header carries it.</summary>
    public static string ComputeBase64(AwsChecksumAlgorithm algorithm, ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[MaxHashSize];
        var length = Compute(algorithm, data, hash);
        return Convert.ToBase64String(hash[..length]);
    }

    internal static readonly AwsChecksumAlgorithm[] All =
    [
        AwsChecksumAlgorithm.Crc32,
        AwsChecksumAlgorithm.Crc32C,
        AwsChecksumAlgorithm.Crc64Nvme,
        AwsChecksumAlgorithm.Sha1,
        AwsChecksumAlgorithm.Sha256,
    ];

    /// <summary>
    /// Whether a response checksum is a composite of part checksums, such as an S3 multipart
    /// object's <c>abc==-3</c>: a checksum followed by '-' and the part count. It is not a checksum
    /// of the body, so it is not validated. Anything else with a '-' is malformed, as base64 has none.
    /// </summary>
    internal static bool IsComposite(string value)
    {
        var dash = value.LastIndexOf('-');
        if (dash <= 0 || dash == value.Length - 1)
        {
            return false;
        }

        foreach (var c in value.AsSpan(dash + 1))
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>A checksum computed over data that arrives in pieces.</summary>
internal abstract class AwsChecksumHasher : IDisposable
{
    public abstract void Append(ReadOnlySpan<byte> data);

    /// <summary>Writes the checksum of everything appended and returns its length.</summary>
    public abstract int GetHash(Span<byte> destination);

    public virtual void Dispose() { }

    public static AwsChecksumHasher Create(AwsChecksumAlgorithm algorithm) =>
        algorithm switch
        {
            AwsChecksumAlgorithm.Crc32 => new Crc32Hasher(),
            AwsChecksumAlgorithm.Crc32C => new Crc32CHasher(),
            AwsChecksumAlgorithm.Crc64Nvme => new Crc64NvmeHasher(),
            AwsChecksumAlgorithm.Sha1 => new IncrementalHasher(HashAlgorithmName.SHA1),
            AwsChecksumAlgorithm.Sha256 => new IncrementalHasher(HashAlgorithmName.SHA256),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null),
        };

    private sealed class Crc32Hasher : AwsChecksumHasher
    {
        private readonly Crc32 crc = new();

        public override void Append(ReadOnlySpan<byte> data) => crc.Append(data);

        public override int GetHash(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt32BigEndian(destination, crc.GetCurrentHashAsUInt32());
            return 4;
        }
    }

    private sealed class Crc32CHasher : AwsChecksumHasher
    {
        private uint state = Crc32C.Initial;

        public override void Append(ReadOnlySpan<byte> data) => state = Crc32C.Append(state, data);

        public override int GetHash(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt32BigEndian(destination, ~state);
            return 4;
        }
    }

    private sealed class Crc64NvmeHasher : AwsChecksumHasher
    {
        private ulong state = Crc64Nvme.Initial;

        public override void Append(ReadOnlySpan<byte> data) =>
            state = Crc64Nvme.Append(state, data);

        public override int GetHash(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt64BigEndian(destination, ~state);
            return 8;
        }
    }

    private sealed class IncrementalHasher(HashAlgorithmName name) : AwsChecksumHasher
    {
        private readonly IncrementalHash hash = IncrementalHash.CreateHash(name);

        public override void Append(ReadOnlySpan<byte> data) => hash.AppendData(data);

        public override int GetHash(Span<byte> destination) => hash.GetHashAndReset(destination);

        public override void Dispose()
        {
            hash.Dispose();
            base.Dispose();
        }
    }
}
