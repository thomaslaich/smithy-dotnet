using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>Validates a response body against a checksum its headers carry.</summary>
/// <remarks>
/// The outcome is recorded on the attempt's <see cref="Activity"/> as
/// <c>aws.response_checksum.algorithm</c> and <c>aws.response_checksum.status</c> (succeeded,
/// failed, or skipped for a composite checksum). A streamed body records it when the read that
/// reaches its end validates it; its <see cref="AwsChecksumValidatingStream"/> also reports it.
/// </remarks>
internal static class AwsResponseChecksums
{
    public const string AlgorithmTag = "aws.response_checksum.algorithm";
    public const string StatusTag = "aws.response_checksum.status";

    /// <summary>
    /// Validates a buffered or empty body now and wraps a streamed one so the read that consumes it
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
            case SmithyHttpBody.Streaming { ContentLength: not 0 } streaming:
                return response with
                {
                    Body = new SmithyHttpBody.Streaming(
                        new AwsChecksumValidatingStream(
                            streaming.Content,
                            algorithm,
                            expected.ToArray(),
                            header,
                            crc32Decimal,
                            streaming.ContentLength,
                            Activity.Current
                        ),
                        streaming.ContentLength
                    ),
                };
            case SmithyHttpBody.EventStreaming:
                return response;
            default:
                // A buffered body, none, or a stream declared empty: BufferedContent is empty for
                // the latter two.
                Span<byte> actual = stackalloc byte[AwsChecksums.MaxHashSize];
                var length = AwsChecksums.Compute(
                    algorithm,
                    response.Body.BufferedContent.Span,
                    actual
                );
                Verify(
                    algorithm,
                    header,
                    expected,
                    actual[..length],
                    crc32Decimal,
                    Activity.Current
                );
                return response;
        }
    }

    /// <summary>Compares the checksums, records the outcome, and throws on a mismatch.</summary>
    public static void Verify(
        AwsChecksumAlgorithm algorithm,
        string header,
        ReadOnlySpan<byte> expected,
        ReadOnlySpan<byte> actual,
        bool crc32Decimal,
        Activity? activity
    )
    {
        var matches = actual.SequenceEqual(expected);
        if (activity is not null)
        {
            activity.SetTag(AlgorithmTag, AwsChecksums.GetName(algorithm));
            activity.SetTag(StatusTag, matches ? "succeeded" : "failed");
        }

        if (!matches)
        {
            throw new AwsChecksumMismatchException(
                header,
                Format(expected, crc32Decimal),
                Format(actual, crc32Decimal)
            );
        }
    }

    /// <summary>Records that the response's only checksums were composites.</summary>
    public static void RecordSkipped() => Activity.Current?.SetTag(StatusTag, "skipped");

    /// <summary>Whether the response is a 2xx; only those carry a checksum of the requested body.</summary>
    public static bool IsSuccess(SmithyHttpClientResponse response) =>
        (int)response.StatusCode is >= 200 and < 300;

    /// <summary>The first value of a response header, or null.</summary>
    public static string? Header(SmithyHttpClientResponse response, string name) =>
        response.Headers.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;

    private static string Format(ReadOnlySpan<byte> hash, bool crc32Decimal) =>
        crc32Decimal
            ? BinaryPrimitives.ReadUInt32BigEndian(hash).ToString(CultureInfo.InvariantCulture)
            : Convert.ToBase64String(hash);
}
