using System.Runtime.ExceptionServices;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Client;

public sealed class SmithyClientRuntime(
    IHttpTransport transport,
    IEnumerable<IClientInterceptor>? interceptors = null,
    ISmithyRetryStrategy? retryStrategy = null,
    Uri? endpoint = null,
    TimeSpan? operationTimeout = null,
    IEndpointResolver? endpointResolver = null,
    IReadOnlyDictionary<string, ISmithyAuthScheme>? authSchemes = null,
    bool disableHostPrefixInjection = false,
    string? userAgent = null
)
{
    private static readonly IReadOnlyDictionary<string, ISmithyAuthScheme> NoAuthSchemes =
        new Dictionary<string, ISmithyAuthScheme>(StringComparer.Ordinal);
    private static readonly string DefaultUserAgent =
        $"NSmithy.Client/{typeof(SmithyClientRuntime).Assembly.GetName().Version?.ToString(3) ?? "unknown"}";

    private readonly IHttpTransport transport =
        transport ?? throw new ArgumentNullException(nameof(transport));

    // An array, not IReadOnlyList: this is iterated on every invocation, and foreach over the
    // interface binds to IEnumerable<T>.GetEnumerator, which boxes an enumerator each time. Same
    // reasoning as the codec member-writer arrays.
    private readonly IClientInterceptor[] interceptors = [.. interceptors ?? []];
    private readonly ISmithyRetryStrategy? retryStrategy = retryStrategy;
    private readonly Uri? endpoint =
        endpoint is null || endpoint.IsAbsoluteUri
            ? endpoint
            : throw new ArgumentException("Endpoint must be an absolute URI.", nameof(endpoint));
    private readonly IEndpointResolver? endpointResolver =
        endpointResolver
        ?? (endpoint is { IsAbsoluteUri: true } ? new StaticEndpointResolver(endpoint) : null);
    private readonly IReadOnlyDictionary<string, ISmithyAuthScheme> authSchemes =
        authSchemes ?? NoAuthSchemes;
    private readonly bool disableHostPrefixInjection = disableHostPrefixInjection;
    private readonly string userAgent =
        userAgent is null ? DefaultUserAgent
        : !string.IsNullOrWhiteSpace(userAgent) ? userAgent
        : throw new ArgumentException("User-Agent must not be empty.", nameof(userAgent));
    private readonly TimeSpan? operationTimeout =
        operationTimeout is null || operationTimeout > TimeSpan.Zero
            ? operationTimeout
            : throw new ArgumentOutOfRangeException(
                nameof(operationTimeout),
                operationTimeout,
                "Operation timeout must be positive."
            );

    private bool CanInvokeDirect<TInput, TOutput>(ClientOperation<TInput, TOutput> handle) =>
        operationTimeout is null
        && retryStrategy is null
        && interceptors.Length == 0
        && (endpointResolver is null || endpointResolver.StaticEndpoint is not null)
        && (handle.AuthSchemeIds.Count == 0 || authSchemes.Count == 0)
        && !SmithyClientTelemetry.ActivitySource.HasListeners()
        && !SmithyClientTelemetry.Attempts.Enabled
        && !SmithyClientTelemetry.Errors.Enabled
        && !SmithyClientTelemetry.OperationDuration.Enabled;

    // The operation lifecycle: resolve endpoint and auth, serialize, the attempt loop, deserialize.
    // An attempt prepares the request, runs the request hooks and the signer, sends the request, runs
    // the response hooks, buffers a unary response and classifies an error. The direct path is this
    // method without an execution: one attempt with no wrappers. Attempts run inline rather than in
    // a helper so that the direct path is a single async state machine.
    internal async Task<TOutput> InvokeAsync<TInput, TOutput>(
        ClientOperation<TInput, TOutput> handle,
        TInput input,
        CancellationToken callerToken
    )
    {
        using var execution = CanInvokeDirect(handle) ? null : BeginExecution(handle, callerToken);
        var bodies = new ResponseBodies();
        TOutput output;
        try
        {
            SmithyHttpRequest request;
            if (execution is null)
            {
                // The direct path makes one attempt, so its request is prepared as serialized.
                var resolvedEndpoint = ApplyHostPrefix(
                    handle,
                    input,
                    endpointResolver?.StaticEndpoint
                );
                request = AttemptRequest.Prepare(
                    handle.Protocol.SerializeRequest(input, callerToken),
                    resolvedEndpoint,
                    userAgent,
                    clone: false
                );
            }
            else
            {
                await ResolveEndpointAndAuthAsync(
                        execution,
                        handle,
                        input,
                        execution.CancellationToken
                    )
                    .ConfigureAwait(false);
                if (interceptors.Length > 0)
                {
                    input = BeforeSerialization(execution.Context!, input);
                }

                request = handle.Protocol.SerializeRequest(input, callerToken);
                if (interceptors.Length > 0)
                {
                    // The request hooks hand their result back through the execution, so these
                    // awaits share the state machine's ValueTask awaiter.
                    await BeforeRetryLoopAsync(execution, request).ConfigureAwait(false);
                    request = execution.Request!;
                }

                execution.BeginAttempts(retryStrategy, request);
            }

            // The attempt number, its span and the retry delay live on the execution: the direct
            // path makes one attempt and carries none of them.
            SmithyHttpClientResponse? response;
            while (true)
            {
                execution?.StartAttempt();
                // Every attempt starts again from the request the retry loop began with.
                var attemptRequest = execution is null
                    ? request
                    : AttemptRequest.Prepare(
                        request,
                        execution.Endpoint,
                        userAgent,
                        clone: execution.CanRetry
                    );
                if (interceptors.Length > 0 || execution?.AuthScheme is not null)
                {
                    await SignAsync(execution!, attemptRequest).ConfigureAwait(false);
                    attemptRequest = execution!.Request!;
                }

                var streamingResponse = attemptRequest.ExpectStreamingResponse;
                try
                {
                    response = await transport
                        .SendAsync(
                            attemptRequest,
                            streamingResponse
                                ? SmithyHttpClientResponseMode.Stream
                                : SmithyHttpClientResponseMode.Buffer,
                            execution?.CancellationToken ?? callerToken
                        )
                        .ConfigureAwait(false);
                }
                catch (Exception transportError)
                    when (execution is { CanRetry: true }
                        && !execution.CancellationToken.IsCancellationRequested
                    )
                {
                    if (!execution.ShouldRetry(null, transportError))
                    {
                        throw;
                    }

                    response = null;
                }

                // A transport failure the strategy retries. The delay is not awaited in the catch
                // block, which would grow the state machine.
                if (response is null)
                {
                    await DelayAsync(execution!.RetryDelay, execution.CancellationToken)
                        .ConfigureAwait(false);
                    execution.EndAttempt();
                    continue;
                }

                bodies.Receive(response.Body);
                if (interceptors.Length > 0)
                {
                    for (var i = interceptors.Length - 1; i >= 0; i--)
                    {
                        interceptors[i].OnAfterTransmit(execution!.Context!, response);
                    }

                    for (var i = interceptors.Length - 1; i >= 0; i--)
                    {
                        response =
                            await interceptors[i]
                                .OnBeforeDeserializationAsync(
                                    execution!.Context!,
                                    response,
                                    execution.CancellationToken
                                )
                                .ConfigureAwait(false)
                            ?? throw ReturnedNull(
                                interceptors[i],
                                nameof(IClientInterceptor.OnBeforeDeserializationAsync)
                            );
                        bodies.Receive(response.Body);
                    }
                }

                // Protocols read a non-streaming response from bytes, so a stream that a transport or
                // hook returns for one is buffered. Buffering disposes the stream.
                if (!streamingResponse && response.Body is SmithyHttpBody.Streaming streaming)
                {
                    bodies.Disown();
                    response = await BufferAsync(
                            response,
                            streaming,
                            execution?.CancellationToken ?? callerToken
                        )
                        .ConfigureAwait(false);
                    bodies.Receive(response.Body);
                }

                var responseError = await handle
                    .Protocol.ReadErrorAsync(response, execution?.CancellationToken ?? callerToken)
                    .ConfigureAwait(false);
                if (responseError is null)
                {
                    execution?.Session?.RecordSuccess();
                    execution?.EndAttempt();
                    break;
                }

                var error =
                    responseError.ModeledError
                    ?? new SmithyClientException(
                        response.StatusCode,
                        response.ReasonPhrase,
                        responseError.ErrorCode
                    );
                if (execution is null || !execution.ShouldRetry(response, error))
                {
                    throw error;
                }

                // The strategy has seen the response, so nothing reads it again.
                await bodies.ReleaseAsync().ConfigureAwait(false);
                await DelayAsync(execution.RetryDelay, execution.CancellationToken)
                    .ConfigureAwait(false);
                execution.EndAttempt();
            }

            output = await handle
                .Protocol.DeserializeResponseAsync(
                    response,
                    response.Body is SmithyHttpBody.Streaming
                        ? callerToken
                        : execution?.CancellationToken ?? callerToken
                )
                .ConfigureAwait(false);
            if (request.ExpectStreamingResponse)
            {
                bodies.HandOver();
            }

            for (var i = interceptors.Length - 1; i >= 0; i--)
            {
                interceptors[i].OnAfterDeserialization(execution!.Context!, output);
            }
        }
        catch (OperationCanceledException) when (execution?.TimedOut(callerToken) == true)
        {
            // The deadline fired, not the caller: surface a TimeoutException so the two are
            // distinguishable. Interceptors observe the translated exception.
            var timeoutError = new TimeoutException(
                $"The operation did not complete within {operationTimeout!.Value}."
            );
            execution.Error = timeoutError;
            throw timeoutError;
        }
        catch (Exception error) when (execution is not null)
        {
            execution.Error = error;
            throw;
        }
        finally
        {
            if (execution is not null)
            {
                Complete(execution);
            }

            // After the last hook, so a hook may still read a buffered body it kept.
            await bodies.ReleaseAsync().ConfigureAwait(false);
            execution?.ThrowIfCompletionFailed();
        }

        return output;
    }

    // Ends the execution: runs OnAfterExecution and records the outcome. A hook's exception is
    // kept on the execution rather than thrown, so the caller releases the response bodies first.
    private void Complete(ClientExecution execution)
    {
        execution.EndAttempt();
        try
        {
            for (var i = interceptors.Length - 1; i >= 0; i--)
            {
                interceptors[i].OnAfterExecution(execution.Context!, execution.Error);
            }

            execution.Telemetry.Complete(execution.Error);
        }
        catch (Exception hookError)
        {
            execution.CompletionError = ExceptionDispatchInfo.Capture(hookError);
        }
    }

    private static InvalidOperationException ReturnedNull(object source, string member) =>
        new($"{source.GetType().Name}.{member} returned null.");

    private ClientExecution BeginExecution<TInput, TOutput>(
        ClientOperation<TInput, TOutput> handle,
        CancellationToken callerToken
    )
    {
        var needsContext =
            interceptors.Length > 0
            || retryStrategy is not null
            || (handle.AuthSchemeIds.Count > 0 && authSchemes.Count > 0);
        return new ClientExecution(
            needsContext ? CreateContext(handle) : null,
            handle.ActivityName,
            handle.ServiceIdTag,
            handle.OperationId.Name,
            operationTimeout,
            callerToken
        );
    }

    // Endpoint resolution runs once per invocation, before any lifecycle hooks, so interceptors
    // observe the effective endpoint from OnBeforeExecution on.
    //
    // A resolver that answers StaticEndpoint returns the same endpoint whatever it is handed, so the
    // parameters are skipped rather than allocated and discarded. That is the common case — most
    // clients are configured with one fixed endpoint — and it also keeps the await, and its state
    // machine, off the path entirely.
    private ValueTask ResolveEndpointAndAuthAsync<TInput, TOutput>(
        ClientExecution execution,
        ClientOperation<TInput, TOutput> handle,
        TInput input,
        CancellationToken cancellationToken
    )
    {
        if (endpointResolver is null || endpointResolver.StaticEndpoint is not null)
        {
            SelectEndpointAndAuth(execution, handle, input, endpointResolver?.StaticEndpoint);
            return ValueTask.CompletedTask;
        }

        return ResolveDynamicEndpointAndAuthAsync(execution, handle, input, cancellationToken);
    }

    private async ValueTask ResolveDynamicEndpointAndAuthAsync<TInput, TOutput>(
        ClientExecution execution,
        ClientOperation<TInput, TOutput> handle,
        TInput input,
        CancellationToken cancellationToken
    )
    {
        var resolvedEndpoint = await endpointResolver!
            .ResolveEndpointAsync(
                new SmithyEndpointParameters(handle.ServiceId, handle.OperationId, endpoint, input)
                {
                    Operation = handle.Operation,
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        SelectEndpointAndAuth(execution, handle, input, resolvedEndpoint);
    }

    private void SelectEndpointAndAuth<TInput, TOutput>(
        ClientExecution execution,
        ClientOperation<TInput, TOutput> handle,
        TInput input,
        SmithyEndpoint? resolvedEndpoint
    )
    {
        resolvedEndpoint = ApplyHostPrefix(handle, input, resolvedEndpoint);
        var authScheme = SmithyAuthSchemeResolver.SelectScheme(
            handle.AuthSchemeIds,
            resolvedEndpoint?.AuthSchemes,
            authSchemes
        );
        var context = execution.Context;
        if (context is not null && resolvedEndpoint is not null)
        {
            context.Set(SmithyContextKeys.Endpoint, resolvedEndpoint.Uri);
            context.Set(SmithyContextKeys.ResolvedEndpoint, resolvedEndpoint);
        }

        if (context is not null && authScheme is not null)
        {
            context.Set(SmithyContextKeys.AuthSchemeId, authScheme.SchemeId);
        }

        execution.Endpoint = resolvedEndpoint;
        execution.AuthScheme = authScheme;
        execution.IdentityProperties = authScheme is null
            ? null
            : new SmithyIdentityProperties(handle.ServiceId, handle.OperationId, resolvedEndpoint);
    }

    // Runs OnBeforeExecution, ModifyBeforeSerialization and OnBeforeSerialization.
    private TInput BeforeSerialization<TInput>(SmithyContext context, TInput input)
    {
        foreach (var interceptor in interceptors)
        {
            interceptor.OnBeforeExecution(context);
        }

        input = ModifyInput(context, input);

        foreach (var interceptor in interceptors)
        {
            interceptor.OnBeforeSerialization(context, input);
        }

        return input;
    }

    private TInput ModifyInput<TInput>(SmithyContext context, TInput input)
    {
        object? current = input;
        var changed = false;
        foreach (var interceptor in interceptors)
        {
            var next = interceptor.ModifyBeforeSerialization(context, current);
            if (ReferenceEquals(next, current))
            {
                continue;
            }

            // Checked per hook so the next interceptor never sees a value of the wrong type.
            if (next is not TInput)
            {
                throw new InvalidOperationException(
                    $"{interceptor.GetType().Name}.{nameof(IClientInterceptor.ModifyBeforeSerialization)} returned null or a value that is not {typeof(TInput).Name}."
                );
            }

            current = next;
            changed = true;
        }

        return changed ? (TInput)current! : input;
    }

    // Leaves the result in execution.Request.
    private async ValueTask BeforeRetryLoopAsync(
        ClientExecution execution,
        SmithyHttpRequest request
    )
    {
        var context = execution.Context!;
        var cancellationToken = execution.CancellationToken;
        foreach (var interceptor in interceptors)
        {
            request =
                await interceptor
                    .OnBeforeRetryLoopAsync(context, request, cancellationToken)
                    .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"{interceptor.GetType().Name}.{nameof(IClientInterceptor.OnBeforeRetryLoopAsync)} returned null."
                );
        }

        execution.Request = request;
    }

    // User interceptors finish request preparation before the selected signer sees it.
    // Leaves the result in execution.Request.
    private async ValueTask SignAsync(ClientExecution execution, SmithyHttpRequest request)
    {
        var context = execution.Context!;
        var cancellationToken = execution.CancellationToken;
        foreach (var interceptor in interceptors)
        {
            request =
                await interceptor
                    .OnBeforeSigningAsync(context, request, cancellationToken)
                    .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"{interceptor.GetType().Name}.{nameof(IClientInterceptor.OnBeforeSigningAsync)} returned null."
                );
        }

        if (execution.AuthScheme is { } authScheme)
        {
            var identity =
                await authScheme
                    .IdentityResolver.ResolveIdentityAsync(
                        execution.IdentityProperties!,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"{authScheme.IdentityResolver.GetType().Name} returned a null identity."
                );
            request =
                await authScheme
                    .Signer.SignAsync(context, request, identity, cancellationToken)
                    .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"{authScheme.Signer.GetType().Name}.{nameof(ISmithySigner.SignAsync)} returned null."
                );
        }

        foreach (var interceptor in interceptors)
        {
            request =
                await interceptor
                    .OnBeforeTransmitAsync(context, request, cancellationToken)
                    .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"{interceptor.GetType().Name}.{nameof(IClientInterceptor.OnBeforeTransmitAsync)} returned null."
                );
        }

        execution.Request = request;
    }

    private static async ValueTask<SmithyHttpClientResponse> BufferAsync(
        SmithyHttpClientResponse response,
        SmithyHttpBody.Streaming streaming,
        CancellationToken cancellationToken
    )
    {
        await using (streaming.Content.ConfigureAwait(false))
        {
            return response with
            {
                Body = await SmithyHttpBody
                    .BufferAsync(streaming.Content, streaming.ContentLength, cancellationToken)
                    .ConfigureAwait(false),
            };
        }
    }

    private static ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        delay > TimeSpan.Zero
            ? new ValueTask(Task.Delay(delay, cancellationToken))
            : ValueTask.CompletedTask;

    private SmithyEndpoint? ApplyHostPrefix<TInput, TOutput>(
        ClientOperation<TInput, TOutput> handle,
        TInput input,
        SmithyEndpoint? resolvedEndpoint
    )
    {
        if (disableHostPrefixInjection || handle.HostPrefix is null)
        {
            return resolvedEndpoint;
        }

        if (resolvedEndpoint is null)
        {
            throw new InvalidOperationException(
                $"Operation '{handle.OperationId}' models an endpoint host prefix, but no endpoint was resolved."
            );
        }

        return SmithyHostPrefix.Apply(resolvedEndpoint, handle.HostPrefix(input));
    }

    // Service/operation ids and names, operation schema, resolved endpoint/URI, auth scheme, and
    // attempt.
    private const int ContextKeyCount = 9;

    private SmithyContext CreateContext<TInput, TOutput>(ClientOperation<TInput, TOutput> handle)
    {
        var context = new SmithyContext(ContextKeyCount);
        context.Set(SmithyContextKeys.ServiceId, handle.ServiceId);
        context.Set(SmithyContextKeys.ServiceName, handle.ServiceId.Name);
        context.Set(SmithyContextKeys.OperationId, handle.OperationId);
        context.Set(SmithyContextKeys.OperationName, handle.OperationId.Name);
        if (handle.Operation is { } schema)
        {
            context.Set<IOperationSchema>(SmithyContextKeys.Operation, schema);
        }

        if (endpoint is not null)
        {
            context.Set(SmithyContextKeys.Endpoint, endpoint);
        }

        return context;
    }
}
