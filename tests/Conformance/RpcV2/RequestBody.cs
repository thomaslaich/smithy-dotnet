using RpcV2.Conformance;

namespace Conformance.Shared;

/// <summary>This suite's request body comparison, called by the shared request runner.</summary>
internal static class RequestBody
{
    public static void Assert(HttpRequestTestCase expected, byte[] actual) =>
        ConformanceProtocol.AssertBody(expected.Body, actual);
}
