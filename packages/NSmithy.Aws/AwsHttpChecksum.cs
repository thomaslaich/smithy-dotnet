using System.Security.Cryptography;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>
/// The <c>aws.protocols#httpChecksum</c> trait: request checksums in <c>x-amz-checksum-*</c>
/// headers (or <c>Content-MD5</c>), and validation of the checksums responses carry.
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
    /// <param name="requestAlgorithm">Reads the trait's <c>requestAlgorithmMember</c>; null when the model has none.</param>
    /// <param name="withDefaultRequestAlgorithm">Sets that member to CRC32; null when the client must not default it, as for a streamed body.</param>
    /// <param name="hasRequestChecksum">Whether the input supplies a checksum itself, such as S3's <c>ChecksumSHA256</c>.</param>
    /// <param name="requestValidationMode">Reads the trait's <c>requestValidationModeMember</c>; null when the model has none.</param>
    /// <param name="withRequestValidationModeEnabled">Sets that member to ENABLED.</param>
    public static IClientOperationProtocol<TInput, TOutput> Decorate<TInput, TOutput>(
        IClientOperationProtocol<TInput, TOutput> protocol,
        OperationSchema<TInput, TOutput> operation,
        AwsRequestChecksumCalculation requestChecksumCalculation,
        AwsResponseChecksumValidation responseChecksumValidation,
        Func<TInput, string?>? requestAlgorithm = null,
        Func<TInput, TInput>? withDefaultRequestAlgorithm = null,
        Func<TInput, bool>? hasRequestChecksum = null,
        Func<TInput, string?>? requestValidationMode = null,
        Func<TInput, TInput>? withRequestValidationModeEnabled = null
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
            responseChecksumValidation,
            requestAlgorithm,
            withDefaultRequestAlgorithm,
            hasRequestChecksum,
            requestValidationMode,
            withRequestValidationModeEnabled,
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

    /// <summary>
    /// Whether one call validates its response, carried from its request to its response, with the
    /// operation state of the protocol this decorates.
    /// </summary>
    private sealed class CallState(bool validate, object? inner)
    {
        public static readonly CallState Validate = new(true, null);
        public static readonly CallState Skip = new(false, null);

        public bool Validates { get; } = validate;

        public object? Inner { get; } = inner;

        public static CallState For(bool validate, object? inner) =>
            inner is not null ? new CallState(validate, inner)
            : validate ? Validate
            : Skip;
    }

    private sealed class Protocol<TInput, TOutput>(
        IClientOperationProtocol<TInput, TOutput> inner,
        bool requestChecksumRequired,
        AwsRequestChecksumCalculation requestChecksumCalculation,
        AwsResponseChecksumValidation responseChecksumValidation,
        Func<TInput, string?>? requestAlgorithm,
        Func<TInput, TInput>? withDefaultRequestAlgorithm,
        Func<TInput, bool>? hasRequestChecksum,
        Func<TInput, string?>? requestValidationMode,
        Func<TInput, TInput>? withRequestValidationModeEnabled,
        AwsChecksumAlgorithm[] responseAlgorithms
    ) : DecoratedClientOperationProtocol<TInput, TOutput>(inner)
    {
        private const string Enabled = "ENABLED";

        public override SmithyHttpRequest SerializeRequest(
            TInput input,
            CancellationToken cancellationToken = default
        )
        {
            var supplied = hasRequestChecksum?.Invoke(input) ?? false;
            var algorithm = requestAlgorithm?.Invoke(input);
            if (
                requestAlgorithm is not null
                && string.IsNullOrEmpty(algorithm)
                && !supplied
                && withDefaultRequestAlgorithm is not null
                && (
                    requestChecksumRequired
                    || requestChecksumCalculation == AwsRequestChecksumCalculation.WhenSupported
                )
            )
            {
                input = withDefaultRequestAlgorithm(input);
                algorithm = AwsChecksums.GetName(AwsChecksumAlgorithm.Crc32);
            }

            var validate = false;
            if (responseAlgorithms.Length > 0)
            {
                if (requestValidationMode is null)
                {
                    validate =
                        responseChecksumValidation == AwsResponseChecksumValidation.WhenSupported;
                }
                else
                {
                    var mode = requestValidationMode(input);
                    if (
                        string.IsNullOrEmpty(mode)
                        && withRequestValidationModeEnabled is not null
                        && responseChecksumValidation == AwsResponseChecksumValidation.WhenSupported
                    )
                    {
                        input = withRequestValidationModeEnabled(input);
                        mode = Enabled;
                    }

                    validate = string.Equals(mode, Enabled, StringComparison.OrdinalIgnoreCase);
                }
            }

            var request = Inner.SerializeRequest(input, cancellationToken);
            if (responseAlgorithms.Length > 0)
            {
                request.OperationState = CallState.For(validate, request.OperationState);
            }

            if (!supplied && (hasRequestChecksum is not null || !HasChecksumHeader(request)))
            {
                AddRequestChecksum(request, algorithm);
            }

            return request;
        }

        private void AddRequestChecksum(SmithyHttpRequest request, string? algorithmName)
        {
            if (requestAlgorithm is null && !requestChecksumRequired)
            {
                return;
            }

            if (requestAlgorithm is not null && string.IsNullOrEmpty(algorithmName))
            {
                return;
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
                // Until then it goes without one; the client does not default the algorithm of
                // such an input, so the service does not wait for a checksum that never comes.
                return;
            }

            if (requestAlgorithm is null)
            {
                // A required checksum with no algorithm member in the model is Content-MD5.
                if (
                    !request.Headers.ContainsKey("Content-MD5")
                    && !request.ContentHeaders.ContainsKey("Content-MD5")
                )
                {
#pragma warning disable CA5351 // MD5 is what the trait requires here, not a security choice.
                    request.ContentHeaders["Content-MD5"] =
                    [
                        Convert.ToBase64String(MD5.HashData(body)),
                    ];
#pragma warning restore CA5351
                }

                return;
            }

            if (!AwsChecksums.TryParse(algorithmName, out var algorithm))
            {
                throw new NotSupportedException(
                    $"Checksum algorithm '{algorithmName}' is not supported; use CRC32, CRC32C, CRC64NVME, SHA1, or SHA256, or supply the checksum."
                );
            }

            request.Headers[AwsChecksums.GetHeaderName(algorithm)] =
            [
                AwsChecksums.ComputeBase64(algorithm, body),
            ];
        }

        /// <summary>For a hand-wired decorator that cannot read the input's checksum members.</summary>
        private static bool HasChecksumHeader(SmithyHttpRequest request)
        {
            foreach (var candidate in AwsChecksums.All)
            {
                if (request.Headers.ContainsKey(AwsChecksums.GetHeaderName(candidate)))
                {
                    return true;
                }
            }

            return false;
        }

        public override ValueTask<TOutput> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            if (responseAlgorithms.Length > 0)
            {
                bool validate;
                if (response.OperationState is CallState state)
                {
                    validate = state.Validates;
                    response = response with { OperationState = state.Inner };
                }
                else
                {
                    // A response that did not come through the client runtime.
                    validate =
                        responseChecksumValidation == AwsResponseChecksumValidation.WhenSupported;
                }

                if (validate)
                {
                    response = Validate(response);
                }
            }

            return Inner.DeserializeResponseAsync(response, cancellationToken);
        }

        private SmithyHttpClientResponse Validate(SmithyHttpClientResponse response)
        {
            var skipped = false;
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
                    skipped = true;
                    continue;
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

            if (skipped)
            {
                AwsResponseChecksums.RecordSkipped();
            }

            return response;
        }
    }
}
