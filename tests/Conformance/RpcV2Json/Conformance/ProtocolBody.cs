namespace Conformance.Shared;

/// <summary>
/// This suite's comparison of a body the generated code wrote with a fixture's: a client's
/// request or a server's response. The shared runners call it.
/// </summary>
internal static class ProtocolBody
{
    public static void Assert(string caseId, string? mediaType, string expected, byte[] actual) =>
        BodyAssertions.Assert(mediaType ?? "application/json", expected, actual);
}
