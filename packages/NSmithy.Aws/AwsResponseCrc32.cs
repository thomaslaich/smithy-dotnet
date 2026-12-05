using System.Buffers.Binary;
using System.Globalization;
using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>
/// DynamoDB's response checksum: the CRC32 of the body as sent, in decimal, in the
/// <c>x-amz-crc32</c> header. Not a modeled trait; the AWS SDKs validate it as a DynamoDB
/// customization.
/// </summary>
public static class AwsResponseCrc32
{
    public const string HeaderName = "x-amz-crc32";

    /// <summary>
    /// Validates every successful response that carries <c>x-amz-crc32</c>, throwing
    /// <see cref="AwsChecksumMismatchException"/> on a mismatch. Returns
    /// <paramref name="protocol"/> itself when <paramref name="disabled"/>. A response a handler
    /// decompressed no longer matches its checksum, so such a client must disable this.
    /// </summary>
    public static IClientOperationProtocol<TInput, TOutput> Decorate<TInput, TOutput>(
        IClientOperationProtocol<TInput, TOutput> protocol,
        bool disabled = false
    )
    {
        ArgumentNullException.ThrowIfNull(protocol);
        return disabled ? protocol : new Protocol<TInput, TOutput>(protocol);
    }

    private sealed class Protocol<TInput, TOutput>(IClientOperationProtocol<TInput, TOutput> inner)
        : DecoratedClientOperationProtocol<TInput, TOutput>(inner)
    {
        public override ValueTask<TOutput> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            if (AwsResponseChecksums.Header(response, HeaderName) is { } value)
            {
                if (
                    !uint.TryParse(
                        value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var crc
                    )
                )
                {
                    throw new AwsChecksumMismatchException(
                        $"The response's {HeaderName} header '{value}' is not a CRC32 checksum."
                    );
                }

                Span<byte> expected = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(expected, crc);
                response = AwsResponseChecksums.Check(
                    response,
                    AwsChecksumAlgorithm.Crc32,
                    HeaderName,
                    expected,
                    crc32Decimal: true
                );
            }

            return Inner.DeserializeResponseAsync(response, cancellationToken);
        }
    }
}
