using System.Text;

namespace Conformance.Shared;

/// <summary>
/// This suite's comparison of a body the generated code wrote with a fixture's: a client's
/// request or a server's response. The shared runners call it.
/// </summary>
internal static class ProtocolBody
{
    public static void Assert(string caseId, string? mediaType, string expected, byte[] actual)
    {
        // These cases check that map keys keep their order, which a structural comparison
        // ignores.
        if (caseId.Contains("PreserveKeyOrder", StringComparison.Ordinal))
        {
            Xunit.Assert.Equal(expected, Encoding.UTF8.GetString(actual));
            return;
        }

        // alloy's fixtures leave bodyMediaType out; every body of this protocol is JSON.
        BodyAssertions.Assert(mediaType ?? "application/json", expected, actual);
    }
}
