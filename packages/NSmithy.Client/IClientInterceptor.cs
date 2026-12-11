using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>
/// Hooks into the client request lifecycle, registered on
/// <see cref="SmithyClientConfig.Interceptors"/>. Request-side hooks run in registration order and
/// response-side hooks in reverse. An interceptor that applies to some operations only checks
/// <see cref="SmithyContextKeys.Operation"/>, for example for a trait.
/// </summary>
public interface IClientInterceptor
{
    void OnBeforeExecution(SmithyContext context) { }

    /// <summary>
    /// Runs once per call, after <see cref="OnBeforeExecution"/> and before any
    /// <see cref="OnBeforeSerialization"/>, and may replace the input. Returning the given value,
    /// even null, keeps it; a replacement must be an instance of the operation's input type.
    /// Endpoint resolution, host prefix and auth scheme selection have already used the original
    /// input.
    /// </summary>
    object? ModifyBeforeSerialization(SmithyContext context, object? input) => input;

    void OnBeforeSerialization(SmithyContext context, object? input) { }

    /// <summary>
    /// Runs once per call, after serialization and before the first attempt, and may replace the
    /// request. The request is as serialized: its URI may still be relative, and endpoint headers
    /// and User-Agent are applied per attempt. Every attempt starts from the returned request.
    /// </summary>
    ValueTask<SmithyHttpRequest> OnBeforeRetryLoopAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    ) => ValueTask.FromResult(request);

    /// <summary>Runs per attempt, before signing, and may replace the request.</summary>
    ValueTask<SmithyHttpRequest> OnBeforeSigningAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    ) => ValueTask.FromResult(request);

    /// <summary>Runs per attempt, after signing, and may replace the request.</summary>
    ValueTask<SmithyHttpRequest> OnBeforeTransmitAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    ) => ValueTask.FromResult(request);

    void OnAfterTransmit(SmithyContext context, SmithyHttpClientResponse response) { }

    /// <summary>
    /// Runs per attempt, after <see cref="OnAfterTransmit"/> and before error classification
    /// and deserialization, and may replace the response. A hook that replaces a streaming body
    /// owns the original: it must wrap or dispose it. A replaced buffered body may still be read
    /// from: the runtime returns the pooled buffer of every body the operation received, replaced
    /// or not, once the operation completes, after <see cref="OnAfterExecution"/>, or when the
    /// attempt that received it is retried. A streaming body returned for a non-streaming
    /// operation is buffered before deserialization. A failure here is not retried.
    /// </summary>
    ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
        SmithyContext context,
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) => ValueTask.FromResult(response);

    void OnAfterDeserialization(SmithyContext context, object? output) { }

    /// <summary>
    /// Runs once per execution, after success or failure, and is the last hook to run: a buffered
    /// response body a hook kept may be read here and no later. <paramref name="exception"/> is null
    /// when the operation succeeded; otherwise it is the exception that will propagate to the
    /// caller (a modeled error, a <see cref="SmithyClientException"/>, or a transport failure).
    /// </summary>
    void OnAfterExecution(SmithyContext context, Exception? exception) { }
}
