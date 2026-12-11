using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using NSmithy.Client;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>
/// Applies the <c>aws.protocols#httpChecksum</c> trait of each operation that has one: sends
/// request checksums in <c>x-amz-checksum-*</c> headers (or <c>Content-MD5</c>), and validates the
/// checksums responses carry. Operations without the trait pass through untouched.
/// </summary>
/// <remarks>
/// <para>
/// The trait's algorithm and validation-mode members are read and defaulted on the serialized
/// request, through their <c>@httpHeader</c> or <c>@httpQuery</c> binding, as the AWS SDKs do. A
/// member bound to the body is not read.
/// </para>
/// <para>
/// A request checksum is computed over a buffered body. A streamed body is sent without one, since
/// that takes an <c>aws-chunked</c> body with the checksum in a trailer.
/// </para>
/// </remarks>
public sealed class AwsHttpChecksumInterceptor(
    AwsRequestChecksumCalculation requestChecksumCalculation,
    AwsResponseChecksumValidation responseChecksumValidation
) : IClientInterceptor
{
    private const string Enabled = "ENABLED";
    private const string ChecksumHeaderPrefix = "x-amz-checksum-";

    private static readonly ShapeId TraitId = ShapeId.Parse("aws.protocols#httpChecksum");
    private static readonly ShapeId HttpHeader = ShapeId.Parse("smithy.api#httpHeader");
    private static readonly ShapeId HttpQuery = ShapeId.Parse("smithy.api#httpQuery");

    // Whether this call validates its response, decided with its request.
    private static readonly ContextKey<bool> ValidateKey = new("aws.httpChecksum.validate");

    // Plans per operation schema; schemas are static, so this stays small.
    private static readonly ConditionalWeakTable<IOperationSchema, Plan> Plans = [];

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

    public ValueTask<SmithyHttpRequest> OnBeforeRetryLoopAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    )
    {
        if (PlanFor(context) is { } plan)
        {
            Prepare(plan, context, request);
        }

        return ValueTask.FromResult(request);
    }

    public ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
        SmithyContext context,
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    )
    {
        if (
            PlanFor(context) is { ResponseAlgorithms.Length: > 0 } plan
            && AwsResponseChecksums.IsSuccess(response)
            && context.TryGet(ValidateKey, out var validate)
            && validate
        )
        {
            response = Validate(plan.ResponseAlgorithms, response);
        }

        return ValueTask.FromResult(response);
    }

    private void Prepare(Plan plan, SmithyContext context, SmithyHttpRequest request)
    {
        var supplied = HasSuppliedChecksum(request);
        var algorithm = plan.Algorithm is { } algorithmBinding
            ? Read(request, algorithmBinding)
            : null;
        if (
            plan.Algorithm is { } binding
            && string.IsNullOrEmpty(algorithm)
            && !supplied
            && !IsStreamed(request.Body)
            && (
                plan.Required
                || requestChecksumCalculation == AwsRequestChecksumCalculation.WhenSupported
            )
        )
        {
            algorithm = AwsChecksums.GetName(AwsChecksumAlgorithm.Crc32);
            Write(request, binding, algorithm);
        }

        if (plan.ResponseAlgorithms.Length > 0)
        {
            bool validate;
            if (plan.Mode is { } mode)
            {
                var value = Read(request, mode);
                if (
                    string.IsNullOrEmpty(value)
                    && responseChecksumValidation == AwsResponseChecksumValidation.WhenSupported
                )
                {
                    Write(request, mode, Enabled);
                    value = Enabled;
                }

                validate = string.Equals(value, Enabled, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                validate =
                    responseChecksumValidation == AwsResponseChecksumValidation.WhenSupported;
            }

            context.Set(ValidateKey, validate);
        }

        if (!supplied)
        {
            AddRequestChecksum(plan, request, algorithm);
        }
    }

    private static void AddRequestChecksum(Plan plan, SmithyHttpRequest request, string? name)
    {
        // An operation that selects its algorithm through a member sends a checksum only once the
        // member is set; one that has no such member sends one only when it is required.
        if (plan.HasAlgorithmMember ? string.IsNullOrEmpty(name) : !plan.Required)
        {
            return;
        }

        ReadOnlyMemory<byte> body;
        if (request.Body is SmithyHttpBody.Bytes bytes)
        {
            body = bytes.Content;
        }
        else if (ReferenceEquals(request.Body, SmithyHttpBody.Empty))
        {
            body = ReadOnlyMemory<byte>.Empty;
        }
        else
        {
            // TODO: send a streamed body's checksum as an aws-chunked trailer (x-amz-trailer).
            // Until then it goes without one; the algorithm of such a request is not defaulted,
            // so the service does not wait for a checksum that never comes.
            return;
        }

        if (!plan.HasAlgorithmMember)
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
                    Convert.ToBase64String(MD5.HashData(body.Span)),
                ];
#pragma warning restore CA5351
            }

            return;
        }

        if (!AwsChecksums.TryParse(name, out var algorithm))
        {
            throw new NotSupportedException(
                $"Checksum algorithm '{name}' is not supported; use CRC32, CRC32C, CRC64NVME, SHA1, or SHA256, or supply the checksum."
            );
        }

        request.Headers[AwsChecksums.GetHeaderName(algorithm)] =
        [
            AwsChecksums.ComputeBase64(algorithm, body.Span),
        ];
    }

    /// <summary>
    /// Whether the input supplies a checksum itself, such as S3's <c>ChecksumSHA256</c>, including
    /// one for an algorithm this runtime cannot compute.
    /// </summary>
    private static bool HasSuppliedChecksum(SmithyHttpRequest request)
    {
        foreach (var (name, values) in request.Headers)
        {
            if (
                values.Count > 0
                && name.StartsWith(ChecksumHeaderPrefix, StringComparison.OrdinalIgnoreCase)
                && !name.Equals("x-amz-checksum-mode", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("x-amz-checksum-type", StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static SmithyHttpClientResponse Validate(
        AwsChecksumAlgorithm[] algorithms,
        SmithyHttpClientResponse response
    )
    {
        var skipped = false;
        foreach (var algorithm in algorithms)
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

    private static bool IsStreamed(SmithyHttpBody body) =>
        body is SmithyHttpBody.Streaming or SmithyHttpBody.EventStreaming;

    private static Plan? PlanFor(SmithyContext context)
    {
        if (!context.TryGet(SmithyContextKeys.Operation, out IOperationSchema? operation))
        {
            return null;
        }

        var plan = Plans.GetValue(operation, CreatePlan);
        return ReferenceEquals(plan, Plan.None) ? null : plan;
    }

    private static Plan CreatePlan(IOperationSchema operation)
    {
        if (operation.GetTrait(TraitId) is not { Value.Kind: DocumentKind.Object } trait)
        {
            return Plan.None;
        }

        var values = trait.Value.AsObject();
        var required =
            values.TryGetValue("requestChecksumRequired", out var requiredValue)
            && requiredValue.Kind == DocumentKind.Boolean
            && requiredValue.AsBoolean();
        var algorithmMember = Member(operation, values, "requestAlgorithmMember");
        var modeMember = Member(operation, values, "requestValidationModeMember");
        var responseAlgorithms = ResponseAlgorithms(values);
        if (!required && algorithmMember is null && responseAlgorithms.Length == 0)
        {
            return Plan.None;
        }

        return new Plan(
            required,
            algorithmMember is not null,
            Binding(algorithmMember),
            Binding(modeMember),
            responseAlgorithms
        );
    }

    private static MemberSchema? Member(
        IOperationSchema operation,
        IReadOnlyDictionary<string, Document> values,
        string property
    ) =>
        values.TryGetValue(property, out var name)
        && name.Kind == DocumentKind.String
        && operation.Input.Resolved is IStructSchema input
            ? input.GetMember(name.AsString())
            : null;

    private static HttpBinding? Binding(MemberSchema? member)
    {
        if (member is null)
        {
            return null;
        }

        if (member.GetTrait(HttpHeader) is { Value.Kind: DocumentKind.String } header)
        {
            return new HttpBinding(header.Value.AsString(), Query: false);
        }

        if (member.GetTrait(HttpQuery) is { Value.Kind: DocumentKind.String } query)
        {
            return new HttpBinding(query.Value.AsString(), Query: true);
        }

        return null;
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

    private static string? Read(SmithyHttpRequest request, HttpBinding binding)
    {
        if (!binding.Query)
        {
            return request.Headers.TryGetValue(binding.Name, out var values) && values.Count > 0
                ? values[0]
                : null;
        }

        var uri = request.RequestUri;
        var start = uri.IndexOf('?', StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        foreach (var pair in uri[(start + 1)..].Split('&'))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? pair : pair[..separator];
            if (Uri.UnescapeDataString(name) == binding.Name)
            {
                return separator < 0 ? "" : Uri.UnescapeDataString(pair[(separator + 1)..]);
            }
        }

        return null;
    }

    private static void Write(SmithyHttpRequest request, HttpBinding binding, string value)
    {
        if (!binding.Query)
        {
            request.Headers[binding.Name] = [value];
            return;
        }

        var uri = request.RequestUri;
        var separator = uri.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        request.RequestUri =
            $"{uri}{separator}{Uri.EscapeDataString(binding.Name)}={Uri.EscapeDataString(value)}";
    }

    private readonly record struct HttpBinding(string Name, bool Query);

    /// <param name="Required">The trait's <c>requestChecksumRequired</c>.</param>
    /// <param name="HasAlgorithmMember">Whether the trait names a <c>requestAlgorithmMember</c>.</param>
    /// <param name="Algorithm">That member's binding; null when it has none or there is none.</param>
    /// <param name="Mode">The <c>requestValidationModeMember</c>'s binding, or null.</param>
    /// <param name="ResponseAlgorithms">The modeled response algorithms, in validation order.</param>
    private sealed record Plan(
        bool Required,
        bool HasAlgorithmMember,
        HttpBinding? Algorithm,
        HttpBinding? Mode,
        AwsChecksumAlgorithm[] ResponseAlgorithms
    )
    {
        public static readonly Plan None = new(false, false, null, null, []);
    }
}
