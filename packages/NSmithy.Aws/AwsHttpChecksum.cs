using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>
/// The <c>aws.protocols#httpChecksum</c> trait: request checksums in
/// <c>x-amz-checksum-*</c> headers, and validation of the checksums responses carry.
/// </summary>
/// <remarks>
/// A request checksum is computed over a buffered body. A streamed body is sent without one, since
/// that takes an <c>aws-chunked</c> body with the checksum in a trailer.
/// </remarks>
public static class AwsHttpChecksum
{
    private static readonly ShapeId TraitId = ShapeId.Parse("aws.protocols#httpChecksum");

    /// <summary>
    /// The order in which a response's checksums are considered; the first one present is
    /// validated. Fastest first.
    /// </summary>
    private static readonly AwsChecksumAlgorithm[] ValidationOrder =
    [
        AwsChecksumAlgorithm.Crc64Nvme,
        AwsChecksumAlgorithm.Crc32C,
        AwsChecksumAlgorithm.Crc32,
        AwsChecksumAlgorithm.Sha1,
        AwsChecksumAlgorithm.Sha256,
    ];

    /// <summary>
    /// Applies the operation's <c>httpChecksum</c> trait to <paramref name="protocol"/>. Returns
    /// <paramref name="protocol"/> itself when the operation has no request or response checksum.
    /// </summary>
    /// <param name="protocol">The operation's protocol.</param>
    /// <param name="operation">The operation, whose <c>httpChecksum</c> trait is applied.</param>
    /// <param name="requestChecksumCalculation">When to send a request checksum.</param>
    /// <param name="responseChecksumValidation">When to enable the checksum mode.</param>
    /// <param name="requestAlgorithm">Reads the trait's <c>requestAlgorithmMember</c>, if modeled.</param>
    /// <param name="requestAlgorithmHeader">The header that member is bound to, if any; set to the default algorithm when the client picks it.</param>
    /// <param name="requestValidationMode">Reads the trait's <c>requestValidationModeMember</c>, if modeled.</param>
    /// <param name="requestValidationModeHeader">The header that member is bound to, if any; set to ENABLED when the client enables it.</param>
    public static IClientOperationProtocol<TInput, TOutput> Decorate<TInput, TOutput>(
        IClientOperationProtocol<TInput, TOutput> protocol,
        OperationSchema<TInput, TOutput> operation,
        AwsRequestChecksumCalculation requestChecksumCalculation,
        AwsResponseChecksumValidation responseChecksumValidation,
        Func<TInput, string?>? requestAlgorithm = null,
        string? requestAlgorithmHeader = null,
        Func<TInput, string?>? requestValidationMode = null,
        string? requestValidationModeHeader = null
    )
    {
        ArgumentNullException.ThrowIfNull(protocol);
        ArgumentNullException.ThrowIfNull(operation);

        if (operation.GetTrait(TraitId) is not { Value.Kind: DocumentKind.Object } trait)
        {
            return protocol;
        }

        var values = trait.Value.AsObject();
        var required =
            values.TryGetValue("requestChecksumRequired", out var requiredValue)
            && requiredValue.Kind == DocumentKind.Boolean
            && requiredValue.AsBoolean();
        var responseAlgorithms = ResponseAlgorithms(values);
        if (!required && requestAlgorithm is null && responseAlgorithms.Length == 0)
        {
            return protocol;
        }

        return new Protocol<TInput, TOutput>(
            protocol,
            required,
            requestChecksumCalculation,
            requestAlgorithm,
            requestAlgorithmHeader,
            responseAlgorithms.Length > 0
            && responseChecksumValidation == AwsResponseChecksumValidation.WhenSupported
                ? requestValidationMode
                : null,
            requestValidationModeHeader,
            responseAlgorithms
        );
    }

    private static AwsChecksumAlgorithm[] ResponseAlgorithms(
        IReadOnlyDictionary<string, Document> values
    )
    {
        if (
            !values.TryGetValue("responseAlgorithms", out var algorithms)
            || algorithms.Kind != DocumentKind.Array
        )
        {
            return [];
        }

        var modeled = new HashSet<AwsChecksumAlgorithm>();
        foreach (var name in algorithms.AsArray())
        {
            // An algorithm this runtime does not know is never validated.
            if (
                name.Kind == DocumentKind.String
                && AwsChecksums.TryParse(name.AsString(), out var algorithm)
            )
            {
                modeled.Add(algorithm);
            }
        }

        return [.. ValidationOrder.Where(modeled.Contains)];
    }

    private sealed class Protocol<TInput, TOutput>(
        IClientOperationProtocol<TInput, TOutput> inner,
        bool requestChecksumRequired,
        AwsRequestChecksumCalculation requestChecksumCalculation,
        Func<TInput, string?>? requestAlgorithm,
        string? requestAlgorithmHeader,
        Func<TInput, string?>? enableValidationMode,
        string? requestValidationModeHeader,
        AwsChecksumAlgorithm[] responseAlgorithms
    ) : DecoratedClientOperationProtocol<TInput, TOutput>(inner)
    {
        private static readonly IReadOnlyList<string> Enabled = ["ENABLED"];
        private static readonly IReadOnlyList<string> DefaultAlgorithmName =
        [
            AwsChecksums.GetName(AwsChecksumAlgorithm.Crc32),
        ];

        private readonly bool sendsRequestChecksum =
            requestChecksumRequired || requestAlgorithm is not null;

        public override SmithyHttpRequest SerializeRequest(
            TInput input,
            CancellationToken cancellationToken = default
        )
        {
            var request = Inner.SerializeRequest(input, cancellationToken);
            if (sendsRequestChecksum)
            {
                AddRequestChecksum(request, input);
            }

            // Ask for a response checksum unless the input already decided.
            if (
                enableValidationMode is not null
                && requestValidationModeHeader is not null
                && string.IsNullOrEmpty(enableValidationMode(input))
            )
            {
                request.Headers.TryAdd(requestValidationModeHeader, Enabled);
            }

            return request;
        }

        private void AddRequestChecksum(SmithyHttpRequest request, TInput input)
        {
            var name = requestAlgorithm?.Invoke(input);
            AwsChecksumAlgorithm algorithm;
            var defaulted = string.IsNullOrEmpty(name);
            if (!defaulted)
            {
                if (!AwsChecksums.TryParse(name, out algorithm))
                {
                    throw new NotSupportedException(
                        $"Checksum algorithm '{name}' is not supported; use CRC32, CRC32C, CRC64NVME, SHA1, or SHA256."
                    );
                }
            }
            else if (
                requestChecksumRequired
                || requestChecksumCalculation == AwsRequestChecksumCalculation.WhenSupported
            )
            {
                algorithm = AwsChecksumAlgorithm.Crc32;
            }
            else
            {
                return;
            }

            // A checksum the caller supplied through an input member is sent as it is.
            foreach (var candidate in AwsChecksums.All)
            {
                if (request.Headers.ContainsKey(AwsChecksums.GetHeaderName(candidate)))
                {
                    return;
                }
            }

            byte[] body;
            if (request.Body is SmithyHttpBody.Bytes bytes)
            {
                body = bytes.Content;
            }
            else if (ReferenceEquals(request.Body, SmithyHttpBody.Empty))
            {
                body = [];
            }
            else
            {
                // TODO: send a streamed body's checksum as an aws-chunked trailer (x-amz-trailer).
                // Until then it goes without one, and a defaulted algorithm is not announced, so
                // the service does not wait for a checksum that never comes.
                return;
            }

            request.Headers[AwsChecksums.GetHeaderName(algorithm)] =
            [
                AwsChecksums.ComputeBase64(algorithm, body),
            ];
            if (defaulted && requestAlgorithmHeader is not null)
            {
                request.Headers.TryAdd(requestAlgorithmHeader, DefaultAlgorithmName);
            }
        }

        public override ValueTask<TOutput> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            if (responseAlgorithms.Length > 0)
            {
                response = Validate(response);
            }

            return Inner.DeserializeResponseAsync(response, cancellationToken);
        }

        private SmithyHttpClientResponse Validate(SmithyHttpClientResponse response)
        {
            foreach (var algorithm in responseAlgorithms)
            {
                var header = AwsChecksums.GetHeaderName(algorithm);
                if (AwsResponseChecksums.Header(response, header) is not { Length: > 0 } value)
                {
                    continue;
                }

                // A multipart object's checksum is one of its parts' checksums, not the body's.
                if (AwsChecksums.IsComposite(value))
                {
                    return response;
                }

                Span<byte> expected = stackalloc byte[AwsChecksums.MaxHashSize];
                if (
                    !Convert.TryFromBase64String(value, expected, out var length)
                    || length != AwsChecksums.GetHashSize(algorithm)
                )
                {
                    throw new AwsChecksumMismatchException(
                        $"The response's {header} header '{value}' is not a {AwsChecksums.GetName(algorithm)} checksum."
                    );
                }

                return AwsResponseChecksums.Check(
                    response,
                    algorithm,
                    header,
                    expected[..length],
                    crc32Decimal: false
                );
            }

            return response;
        }
    }
}
