namespace RestJson1.Conformance;

/// <summary>
/// Which restJson1 cases run. Every case that applies to a side runs, except the known gaps
/// below, which stay in the published rate's denominator so a gap is never hidden.
/// </summary>
internal static class RestJson1Allowlist
{
    public const string Protocol = "aws.protocols#restJson1";

    /// <summary>
    /// Malformed-request cases the generated server is expected to satisfy — every case whose
    /// operation the generated service exposes. Nothing is filtered out: constraint violations,
    /// unreadable input, and content negotiation are all answered.
    /// </summary>
    internal static bool RunsMalformedCase(HttpMalformedRequestTestCase testCase) => true;

    /// <summary>Client response cases whose <c>params</c> the generated client does not yet match.</summary>
    public static readonly IReadOnlySet<string> KnownResponseParamGaps = new HashSet<string>(
        StringComparer.Ordinal
    );

    /// <summary>Server request cases whose <c>params</c> the generated server does not yet match.</summary>
    public static readonly IReadOnlySet<string> KnownServerRequestParamGaps = new HashSet<string>(
        StringComparer.Ordinal
    );
}
