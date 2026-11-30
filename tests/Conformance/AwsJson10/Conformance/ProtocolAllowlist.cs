namespace AwsJson.Conformance;

internal static class ProtocolAllowlist
{
    public const string Protocol = "aws.protocols#awsJson1_0";

    /// <summary>
    /// Official cases the client fails today. They stay in the conformance denominator but are
    /// not executed.
    /// </summary>
    public static readonly IReadOnlySet<string> KnownRequestGaps = new HashSet<string>(
        StringComparer.Ordinal
    )
    { };

    /// <summary>
    /// Official response cases whose <c>vendorParams</c> expect the error code the response
    /// carried on the thrown error. That code is a wire detail NSmithy keeps out of generated
    /// types; the responses themselves are read correctly.
    /// </summary>
    public static readonly IReadOnlySet<string> KnownResponseGaps = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        "QueryCompatibleAwsJson10CustomCodeError",
        "QueryCompatibleAwsJson10NoCustomCodeError",
    };

    public static readonly IReadOnlySet<string> ExecutableRequestCases = LoadRequestCases();

    public static readonly IReadOnlySet<string> ExecutableResponseCases = LoadResponseCases();

    private static HashSet<string> LoadRequestCases() =>
        SmithyTestModel
            .Load()
            .EnumerateHttpRequestTests(Protocol)
            .Where(test => test.AppliesToClient && !KnownRequestGaps.Contains(test.Id))
            .Select(test => test.Id)
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> LoadResponseCases() =>
        SmithyTestModel
            .Load()
            .EnumerateHttpResponseTests(Protocol)
            .Where(test => test.AppliesToClient && !KnownResponseGaps.Contains(test.Id))
            .Select(test => test.Id)
            .ToHashSet(StringComparer.Ordinal);
}
