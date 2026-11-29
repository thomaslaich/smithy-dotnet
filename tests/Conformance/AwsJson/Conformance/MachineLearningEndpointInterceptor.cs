using NSmithy.Client;
using NSmithy.Http;

namespace AwsJson.Conformance;

/// <summary>
/// Sends <c>Predict</c> to its <c>PredictEndpoint</c> input member, as the AWS SDKs customize
/// Amazon Machine Learning; its protocol test expects that host.
/// </summary>
internal sealed class MachineLearningEndpointInterceptor : IClientInterceptor
{
    private Uri? endpoint;

    public static MachineLearningEndpointInterceptor? For(HttpRequestTestCase testCase) =>
        testCase.ShapeId == "com.amazonaws.machinelearning#Predict"
            ? new MachineLearningEndpointInterceptor()
            : null;

    public void OnBeforeSerialization(SmithyContext context, object? input)
    {
        var endpointText =
            input?.GetType().GetProperty("PredictEndpoint")?.GetValue(input) as string;
        endpoint = string.IsNullOrWhiteSpace(endpointText) ? null : new Uri(endpointText);
    }

    public ValueTask<SmithyHttpRequest> OnBeforeSigningAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    )
    {
        if (endpoint is not null)
        {
            var current = new Uri(request.RequestUri, UriKind.Absolute);
            request.RequestUri = new Uri(endpoint, current.PathAndQuery).AbsoluteUri;
        }

        return ValueTask.FromResult(request);
    }
}
