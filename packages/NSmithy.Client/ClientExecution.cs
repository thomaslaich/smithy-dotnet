using System.Diagnostics;
using System.Runtime.ExceptionServices;
using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>
/// What one operation carries beyond its exchange: the context interceptors and the retry strategy
/// see, the deadline, telemetry, and the endpoint and auth scheme resolved for it. The direct path,
/// which needs none of these, has no execution.
/// </summary>
internal sealed class ClientExecution : IDisposable
{
    private readonly CancellationTokenSource? timeoutSource;
    private Activity? attemptActivity;

    // The deadline covers establishing the exchange: endpoint resolution, serialization, every
    // attempt, backoff delays, and receiving the response. An established streaming response body
    // is consumed after the operation returns, so it uses the caller's token instead.
    public ClientExecution(
        SmithyContext? context,
        string activityName,
        string service,
        string method,
        TimeSpan? timeout,
        CancellationToken callerToken
    )
    {
        Context = context;
        if (timeout is { } deadline)
        {
            timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
            timeoutSource.CancelAfter(deadline);
            CancellationToken = timeoutSource.Token;
        }
        else
        {
            CancellationToken = callerToken;
        }

        // Started last, so nothing above can fail with the span open.
        Telemetry = new OperationTelemetry(activityName, service, method);
    }

    /// <summary>Null when no interceptor, retry strategy or auth scheme needs one.</summary>
    public SmithyContext? Context { get; }

    // A field, not a property, so a call does not copy the struct.
    public readonly OperationTelemetry Telemetry;

    /// <summary>The caller's token, linked to the deadline when there is one.</summary>
    public CancellationToken CancellationToken { get; }

    public SmithyEndpoint? Endpoint { get; set; }

    public ISmithyAuthScheme? AuthScheme { get; set; }

    /// <summary>The request the last request-hook stage returned.</summary>
    public SmithyHttpRequest? Request { get; set; }

    public SmithyIdentityProperties? IdentityProperties { get; set; }

    /// <summary>The exception the operation ends with, or null while it has not failed.</summary>
    public Exception? Error { get; set; }

    public ISmithyRetrySession? Session { get; private set; }

    /// <summary>
    /// True when a retry strategy is configured and the request body can be replayed; a streaming
    /// request body gets exactly one attempt.
    /// </summary>
    public bool CanRetry { get; private set; }

    public void BeginAttempts(ISmithyRetryStrategy? retryStrategy, SmithyHttpRequest request)
    {
        Session = retryStrategy?.Begin();
        CanRetry =
            Session is not null
            && request.Body is not SmithyHttpBody.Streaming and not SmithyHttpBody.EventStreaming;
    }

    /// <summary>The 1-based number of the current attempt.</summary>
    public int Attempt { get; private set; }

    /// <summary>The delay before the next attempt, once <see cref="ShouldRetry"/> says to retry.</summary>
    public TimeSpan RetryDelay { get; private set; }

    public void StartAttempt()
    {
        Attempt++;
        Context?.Set(SmithyContextKeys.Attempt, Attempt);
        attemptActivity = Telemetry.StartAttempt(Attempt);
    }

    public void EndAttempt()
    {
        attemptActivity?.Dispose();
        attemptActivity = null;
    }

    /// <summary>
    /// Records a failed attempt on its span and asks the retry strategy about it, if the request
    /// can be retried.
    /// </summary>
    public bool ShouldRetry(SmithyHttpClientResponse? response, Exception error)
    {
        OperationTelemetry.AttemptFailed(attemptActivity, error);
        var decision = CanRetry
            ? Session!.Classify(new SmithyRetryOutcome(Attempt, response, error, Context!))
            : SmithyRetryDecision.GiveUp;
        RetryDelay = decision.Delay;
        return decision.ShouldRetry;
    }

    /// <summary>An exception an <see cref="IClientInterceptor.OnAfterExecution"/> hook threw.</summary>
    public ExceptionDispatchInfo? CompletionError { get; set; }

    public void ThrowIfCompletionFailed() => CompletionError?.Throw();

    /// <summary>True when the deadline, not the caller, cancelled the operation.</summary>
    public bool TimedOut(CancellationToken callerToken) =>
        timeoutSource?.IsCancellationRequested == true && !callerToken.IsCancellationRequested;

    public void Dispose()
    {
        EndAttempt();
        Telemetry.Dispose();
        timeoutSource?.Dispose();
    }
}
