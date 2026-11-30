namespace SimpleRestJson.Conformance;

/// <summary>
/// Cases whose <c>params</c> the generated code does not yet match. They stay in the published
/// rate's denominator, so a gap is never hidden.
/// </summary>
internal static class KnownParamGaps
{
    /// <summary>Client-response cases whose params assertions do not yet pass.</summary>
    public static readonly IReadOnlySet<string> Response = new HashSet<string>(
        StringComparer.Ordinal
    )
    { };

    /// <summary>Server-request cases whose params assertions do not yet pass.</summary>
    public static readonly IReadOnlySet<string> ServerRequest = new HashSet<string>(
        StringComparer.Ordinal
    )
    { };
}
