namespace RpcV2Json.Conformance;

/// <summary>
/// Every official rpcv2Json case applicable to a side runs, except the known gaps listed here.
/// A gap stays in the conformance denominator but not the numerator.
/// </summary>
internal static class RpcV2JsonAllowlist
{
    public const string Protocol = "smithy.protocols#rpcv2Json";

    /// <summary>Client-request cases the generated client fails today.</summary>
    public static readonly IReadOnlySet<string> KnownRequestGaps = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        // Blobs nested in lists and maps. Untriaged.
        "RpcV2JsonListOfListsSerialize",
        "RpcV2JsonListOfMapsSerialize",
        "RpcV2JsonMapOfListsSerialize",
        "RpcV2JsonMapOfMapsSerialize",
        // bigDecimal values beyond C# decimal precision.
        "RpcV2JsonScalarMembersArbitraryPrecision",
        // Idempotency tokens: the runner does not inject the fixture's token provider.
        "RpcV2JsonIdempotencyTokenAutoFill",
        // @requestCompression: the runner compares the compressed body as JSON.
        "RpcV2JsonRequestCompressionGzip",
    };

    /// <summary>Client-response cases the generated client fails today.</summary>
    public static readonly IReadOnlySet<string> KnownResponseGaps = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        // Their vendorParams give the error code, which modeled errors do not expose.
        "RpcV2JsonQueryCompatCustomCodeError",
        "RpcV2JsonQueryCompatNoCustomCodeError",
        // Blobs nested in lists and maps. Untriaged.
        "RpcV2JsonListOfListsDeserialize",
        "RpcV2JsonListOfMapsDeserialize",
        "RpcV2JsonMapOfListsDeserialize",
        "RpcV2JsonMapOfMapsDeserialize",
    };

    /// <summary>Server-request cases the generated server fails today.</summary>
    public static readonly IReadOnlySet<string> KnownServerRequestGaps = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        // Blobs nested in lists and maps. Untriaged.
        "RpcV2JsonListOfListsSerialize",
        "RpcV2JsonListOfMapsSerialize",
        "RpcV2JsonMapOfListsSerialize",
        "RpcV2JsonMapOfMapsSerialize",
        // @requestCompression: the runner compares the compressed body as JSON.
        "RpcV2JsonRequestCompressionGzip",
        // Empty and missing bodies. Untriaged.
        "RpcV2JsonEmptyInputOutputServerAllowsEmptyBody",
        "RpcV2JsonNoInputOutputSerialize",
    };

    /// <summary>Server-response cases the generated server fails today.</summary>
    public static readonly IReadOnlySet<string> KnownServerResponseGaps = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        // @awsQueryCompatible servers must send the error's awsQuery code in `x-amzn-query-error`.
        "RpcV2JsonQueryCompatCustomCodeError",
        // Blobs nested in lists and maps. Untriaged.
        "RpcV2JsonListOfListsDeserialize",
        "RpcV2JsonListOfMapsDeserialize",
        "RpcV2JsonMapOfListsDeserialize",
        "RpcV2JsonMapOfMapsDeserialize",
        // bigDecimal values beyond C# decimal precision.
        "RpcV2JsonScalarMembersArbitraryPrecisionDeserialize",
    };

    public static readonly IReadOnlySet<string> ExecutableRequestCases = Load(
        requests: true,
        client: true,
        KnownRequestGaps
    );

    public static readonly IReadOnlySet<string> ExecutableResponseCases = Load(
        requests: false,
        client: true,
        KnownResponseGaps
    );

    public static readonly IReadOnlySet<string> ExecutableServerRequestCases = Load(
        requests: true,
        client: false,
        KnownServerRequestGaps
    );

    public static readonly IReadOnlySet<string> ExecutableServerResponseCases = Load(
        requests: false,
        client: false,
        KnownServerResponseGaps
    );

    private static HashSet<string> Load(bool requests, bool client, IReadOnlySet<string> gaps)
    {
        var model = SmithyTestModel.Load();
        var cases = requests
            ? model
                .EnumerateHttpRequestTests(Protocol)
                .Select(c => (c.Id, c.AppliesToClient, c.AppliesToServer))
            : model
                .EnumerateHttpResponseTests(Protocol)
                .Select(c => (c.Id, c.AppliesToClient, c.AppliesToServer));
        return cases
            .Where(c => (client ? c.AppliesToClient : c.AppliesToServer) && !gaps.Contains(c.Id))
            .Select(c => c.Id)
            .ToHashSet(StringComparer.Ordinal);
    }
}
