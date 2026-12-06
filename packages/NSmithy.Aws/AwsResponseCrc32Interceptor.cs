using System.Buffers.Binary;
using System.Globalization;
using NSmithy.Client;
using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>
/// DynamoDB's response checksum: validates every successful response that carries the CRC32 of
/// its body as sent, in decimal, in the <c>x-amz-crc32</c> header, and throws
/// <see cref="AwsChecksumMismatchException"/> on a mismatch. Not a modeled trait; the AWS SDKs
/// validate it as a DynamoDB customization. A response a handler decompressed no longer matches
/// its checksum, so such a client must not use this.
/// </summary>
public sealed class AwsResponseCrc32Interceptor : IClientInterceptor
{
    public const string HeaderName = "x-amz-crc32";

    public ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
        SmithyContext context,
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    )
    {
        if (
            AwsResponseChecksums.IsSuccess(response)
            && AwsResponseChecksums.Header(response, HeaderName) is { } value
        )
        {
            if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var crc))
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

        return ValueTask.FromResult(response);
    }
}
