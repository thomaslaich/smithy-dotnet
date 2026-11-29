using RpcV2Cbor.Conformance;

namespace Conformance.Shared;

/// <summary>
/// This suite's comparison of a body the generated code wrote with a fixture's: a client's
/// request or a server's response. The shared runners call it. A fixture gives a CBOR body as
/// base64.
/// </summary>
internal static class ProtocolBody
{
    public static void Assert(string caseId, string? mediaType, string expected, byte[] actual)
    {
        if (expected.Length == 0)
        {
            Xunit.Assert.Empty(actual);
            return;
        }

        CborAssert.AreStructurallyEqual(Convert.FromBase64String(expected), actual);
    }
}
