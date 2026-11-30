using Xunit.Abstractions;

namespace AwsJson.Conformance;

/// <summary>
/// Reports the current pass rate of this protocol's conformance suite against the official
/// Smithy/AWS protocol test fixtures.
/// </summary>
public sealed class ConformanceRateTests(ITestOutputHelper output)
{
    private static readonly SmithyTestModel Model = SmithyTestModel.Load();

    [Fact]
    public void ReportConformanceRate()
    {
        var requests = Model.EnumerateHttpRequestTests(ProtocolAllowlist.Protocol).ToList();
        var responses = Model.EnumerateHttpResponseTests(ProtocolAllowlist.Protocol).ToList();

        var clientReqTotal = requests.Count(c => c.AppliesToClient);
        var clientRespTotal = responses.Count(c => c.AppliesToClient);

        var execClientReq = requests.Count(c =>
            c.AppliesToClient && ProtocolAllowlist.ExecutableRequestCases.Contains(c.Id)
        );
        var execClientResp = responses.Count(c =>
            c.AppliesToClient && ProtocolAllowlist.ExecutableResponseCases.Contains(c.Id)
        );

        output.WriteLine(
            $"[{ProtocolAllowlist.Protocol}] "
                + $"client-requests: {execClientReq}/{clientReqTotal} ({Pct(execClientReq, clientReqTotal)}), "
                + $"client-responses: {execClientResp}/{clientRespTotal} ({Pct(execClientResp, clientRespTotal)})"
        );
    }

    private static string Pct(int part, int whole) =>
        whole == 0 ? "n/a" : $"{(double)part / whole * 100:0.0}%";
}
