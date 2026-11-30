using System.Text.Json.Nodes;

namespace RestJson1.Conformance;

public sealed class HttpResponseConformanceTests
{
    private static readonly SmithyTestModel Model = SmithyTestModel.Load();

    public static IEnumerable<object[]> ExecutableCases() =>
        Model
            .EnumerateHttpResponseTests(RestJson1Allowlist.Protocol)
            .Where(tc => tc.AppliesToClient)
            .Where(tc => !RestJson1Allowlist.KnownResponseParamGaps.Contains(tc.Id))
            .Select(tc => new object[] { tc.Id });

    [Theory]
    [MemberData(nameof(ExecutableCases))]
    public async Task ExecutableHttpResponseCasePassesGeneratedClientConformance(string caseId)
    {
        var testCase = Model
            .EnumerateHttpResponseTests(RestJson1Allowlist.Protocol)
            .Single(tc => tc.Id == caseId);
        await HttpResponseRunner.RunAsync(testCase, Model.RawShapes);
    }
}
