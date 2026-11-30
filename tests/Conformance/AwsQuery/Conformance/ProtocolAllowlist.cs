namespace AwsJson.Conformance;

internal static class ProtocolAllowlist
{
    public const string Protocol = "aws.protocols#awsQuery";

    /// <summary>
    /// Official cases that stay in the conformance denominator but do not run, because their
    /// expectation cannot be checked yet.
    /// </summary>
    public static readonly IReadOnlySet<string> KnownResponseGaps = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        // Their vendorParams expect the error code the response carried on the thrown error.
        // That code is a wire detail NSmithy keeps out of generated types; the responses
        // themselves are read correctly.
        "QueryComplexError",
        "QueryCustomizedError",
        "QueryInvalidGreetingError",
    };

    public static readonly IReadOnlySet<string> ExecutableRequestCases = LoadRequestCases();

    public static readonly IReadOnlySet<string> ExecutableResponseCases = LoadResponseCases();

    private static HashSet<string> LoadRequestCases() =>
        SmithyTestModel
            .Load()
            .EnumerateHttpRequestTests(Protocol)
            .Where(test => test.AppliesToClient)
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
