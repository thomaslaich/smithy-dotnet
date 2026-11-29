using System.Text;

namespace Conformance.Shared;

/// <summary>This suite's request body comparison, called by the shared request runner.</summary>
internal static class RequestBody
{
    public static void Assert(HttpRequestTestCase expected, byte[] actual)
    {
        // These cases check that map keys keep their order, which a structural comparison
        // ignores.
        if (expected.Id.Contains("PreserveKeyOrder", StringComparison.Ordinal))
        {
            Xunit.Assert.Equal(expected.Body, Encoding.UTF8.GetString(actual));
            return;
        }

        // alloy's fixtures leave bodyMediaType out; every body of this protocol is JSON.
        BodyAssertions.Assert(expected.BodyMediaType ?? "application/json", expected.Body!, actual);
    }
}
