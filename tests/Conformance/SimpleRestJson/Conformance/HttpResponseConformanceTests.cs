using System.Text.Json.Nodes;

namespace SimpleRestJson.Conformance;

public sealed class HttpResponseConformanceTests
{
    private const string Protocol = "alloy#simpleRestJson";
    private static readonly SmithyTestModel Model = SmithyTestModel.Load();

    public static IEnumerable<object[]> ExecutableCases() =>
        Model
            .EnumerateHttpResponseTests(Protocol)
            .Where(tc => tc.AppliesToClient)
            .Where(tc => !KnownParamGaps.Response.Contains(tc.Id))
            .Select(tc => new object[] { tc.Id });

    [Theory]
    [MemberData(nameof(ExecutableCases))]
    public async Task ExecutableHttpResponseCasePassesGeneratedClientConformance(string caseId)
    {
        var testCase = Model.EnumerateHttpResponseTests(Protocol).Single(tc => tc.Id == caseId);
        await HttpResponseRunner.RunAsync(testCase, Model.RawShapes);
    }
}
