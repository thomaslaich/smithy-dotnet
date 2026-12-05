using System.Buffers.Binary;
using System.Globalization;
using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>Validates a response body against a checksum its headers carry.</summary>
internal static class AwsResponseChecksums
{
    /// <summary>
    /// Validates a buffered body now and wraps a streamed one so the read that reaches its end
    /// validates it. Returns the response to deserialize.
    /// </summary>
    public static SmithyHttpClientResponse Check(
        SmithyHttpClientResponse response,
        AwsChecksumAlgorithm algorithm,
        string header,
        ReadOnlySpan<byte> expected,
        bool crc32Decimal
    )
    {
        switch (response.Body)
        {
            case SmithyHttpBody.Streaming streaming:
                return response with
                {
                    Body = new SmithyHttpBody.Streaming(
                        new AwsChecksumValidatingStream(
                            streaming.Content,
                            AwsChecksumHasher.Create(algorithm),
                            expected.ToArray(),
                            header,
                            crc32Decimal
                        ),
                        streaming.ContentLength
                    ),
                };
            case SmithyHttpBody.EventStreaming:
                return response;
            default:
                // A buffered body, or none: BufferedContent is empty for the latter.
                Span<byte> actual = stackalloc byte[AwsChecksums.MaxHashSize];
                var length = AwsChecksums.Compute(algorithm, response.Body.BufferedContent, actual);
                if (!actual[..length].SequenceEqual(expected))
                {
                    throw new AwsChecksumMismatchException(
                        header,
                        Format(expected, crc32Decimal),
                        Format(actual[..length], crc32Decimal)
                    );
                }

                return response;
        }
    }

    /// <summary>The first value of a response header, or null.</summary>
    public static string? Header(SmithyHttpClientResponse response, string name) =>
        response.Headers.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;

    private static string Format(ReadOnlySpan<byte> hash, bool crc32Decimal) =>
        crc32Decimal
            ? BinaryPrimitives.ReadUInt32BigEndian(hash).ToString(CultureInfo.InvariantCulture)
            : Convert.ToBase64String(hash);
}
