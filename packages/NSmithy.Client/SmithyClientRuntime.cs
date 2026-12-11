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

    // An array, not IReadOnlyList: this is foreach'd four times per invocation, and foreach over the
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

    public Task<TOutput> InvokeAsync<TInput, TOutput>(
        SmithyOperationBinding<TInput, TOutput> binding,
        TInput input,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(binding);
        return InvokeCoreAsync(binding, input, cancellationToken);
    }

    private bool CanInvokeDirect<TInput, TOutput>(
        SmithyOperationBinding<TInput, TOutput> binding
    ) =>
        operationTimeout is null
        && retryStrategy is null
        && interceptors.Length == 0
        && (endpointResolver is null || endpointResolver.StaticEndpoint is not null)
        && (binding.AuthSchemeIds.Count == 0 || authSchemes.Count == 0)
        && !SmithyClientTelemetry.ActivitySource.HasListeners()
        && !SmithyClientTelemetry.Attempts.Enabled
        && !SmithyClientTelemetry.Errors.Enabled
        && !SmithyClientTelemetry.OperationDuration.Enabled;

    // The operation lifecycle: resolve endpoint and auth, serialize, the attempt loop, deserialize.
    // An attempt prepares the request, runs the request hooks and the signer, sends the request, runs
    // the response hooks, buffers a unary response and classifies an error. The direct path is this
    // method without an execution: one attempt with no wrappers. Attempts run inline rather than in
    // a helper so that the direct path is a single async state machine.
    private async Task<TOutput> InvokeCoreAsync<TInput, TOutput>(
        SmithyOperationBinding<TInput, TOutput> binding,
        TInput input,
        CancellationToken callerToken
    )
    {
        using var execution = CanInvokeDirect(binding)
            ? null
            : BeginExecution(binding, callerToken);
        var cancellationToken = execution?.CancellationToken ?? callerToken;
        var bodies = new ResponseBodies();
        try
        {
            SmithyEndpoint? resolvedEndpoint;
            if (execution is null)
            {
                resolvedEndpoint = ApplyHostPrefix(
                    binding,
                    input,
                    endpointResolver?.StaticEndpoint
                );
            }
            else
            {
                await ResolveEndpointAndAuthAsync(execution, binding, input, cancellationToken)
                    .ConfigureAwait(false);
                resolvedEndpoint = execution.Endpoint;
                if (interceptors.Length > 0)
                {
                    input = BeforeSerialization(execution.Context!, input);
                }
            }

            var request = binding.Protocol.SerializeRequest(input, callerToken);
            if (execution is not null)
            {
                if (interceptors.Length > 0)
                {
                    request = await BeforeRetryLoopAsync(
                            execution.Context!,
                            request,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }

                execution.BeginAttempts(retryStrategy, request);
            }

            SmithyHttpClientResponse? response;
            var retryDelay = TimeSpan.Zero;
            for (var attempt = 1; ; attempt++)
            {
                execution?.Context?.Set(SmithyContextKeys.Attempt, attempt);
                using var attemptActivity = execution?.Telemetry.StartAttempt(attempt);

                var attemptRequest = AttemptRequest.Prepare(
                    request,
                    resolvedEndpoint,
                    userAgent,
                    clone: execution?.CanRetry == true
                );
                if (interceptors.Length > 0 || execution?.AuthScheme is not null)
                {
                    attemptRequest = await SignAsync(execution!, attemptRequest, cancellationToken)
                        .ConfigureAwait(false);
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
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }
                catch (Exception transportError)
                    when (execution?.CanRetry == true && !cancellationToken.IsCancellationRequested)
                {
                    OperationTelemetry.AttemptFailed(attemptActivity, transportError);
                    if (!execution.ShouldRetry(attempt, null, transportError, out retryDelay))
                    {
                        throw;
                    }

                    response = null;
                }

                // A transport failure the strategy retries. The delay is not awaited in the catch
                // block, which would grow the state machine.
                if (response is null)
                {
                    await DelayAsync(retryDelay, cancellationToken).ConfigureAwait(false);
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
                        var interceptor = interceptors[i];
                        response =
                            await interceptor
                                .OnBeforeDeserializationAsync(
                                    execution!.Context!,
                                    response,
                                    cancellationToken
                                )
                                .ConfigureAwait(false)
                            ?? throw new InvalidOperationException(
                                $"{interceptor.GetType().Name}.{nameof(IClientInterceptor.OnBeforeDeserializationAsync)} returned null."
                            );
                        bodies.Receive(response.Body);
                    }
                }

                // Protocols read a non-streaming response from bytes, so a stream that a transport or
                // hook returns for one is buffered. Buffering disposes the stream.
                if (!streamingResponse && response.Body is SmithyHttpBody.Streaming streaming)
                {
                    bodies.Disown();
                    response = await BufferAsync(response, streaming, cancellationToken)
                        .ConfigureAwait(false);
                    bodies.Receive(response.Body);
                }

                if (!binding.Protocol.IsErrorResponse(response))
                {
                    execution?.Session?.RecordSuccess();
                    break;
                }

                var error =
                    await binding
                        .Protocol.DeserializeErrorAsync(response, cancellationToken)
                        .ConfigureAwait(false)
                    ?? new SmithyClientException(
                        response.StatusCode,
                        response.ReasonPhrase,
                        binding.Protocol.ReadErrorCode(response)
                    );
                OperationTelemetry.AttemptFailed(attemptActivity, error);
                if (
                    execution is null
                    || !execution.ShouldRetry(attempt, response, error, out retryDelay)
                )
                {
                    throw error;
                }

                // The strategy has seen the response, so nothing reads it again.
                await bodies.ReleaseAsync().ConfigureAwait(false);
                await DelayAsync(retryDelay, cancellationToken).ConfigureAwait(false);
            }

            var output = await binding
                .Protocol.DeserializeResponseAsync(
                    response,
                    response.Body is SmithyHttpBody.Streaming ? callerToken : cancellationToken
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

            return output;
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
            try
            {
                if (execution is not null)
                {
                    for (var i = interceptors.Length - 1; i >= 0; i--)
                    {
                        interceptors[i].OnAfterExecution(execution.Context!, execution.Error);
                    }

                    execution.Telemetry.Complete(execution.Error);
                }
            }
            finally
            {
                // After the last hook, so a hook may still read a buffered body it kept.
                await bodies.ReleaseAsync().ConfigureAwait(false);
            }
        }
    }

    private ClientExecution BeginExecution<TInput, TOutput>(
        SmithyOperationBinding<TInput, TOutput> binding,
        CancellationToken callerToken
    )
    {
        var needsContext =
            interceptors.Length > 0
            || retryStrategy is not null
            || (binding.AuthSchemeIds.Count > 0 && authSchemes.Count > 0);
        return new ClientExecution(
            needsContext ? CreateContext(binding) : null,
            new OperationTelemetry(
                binding.ActivityName,
                binding.ServiceIdTag,
                binding.OperationId.Name
            ),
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
        SmithyOperationBinding<TInput, TOutput> binding,
        TInput input,
        CancellationToken cancellationToken
    )
    {
        if (endpointResolver is null || endpointResolver.StaticEndpoint is not null)
        {
            SelectEndpointAndAuth(execution, binding, input, endpointResolver?.StaticEndpoint);
            return ValueTask.CompletedTask;
        }

        return ResolveDynamicEndpointAndAuthAsync(execution, binding, input, cancellationToken);
    }

    private async ValueTask ResolveDynamicEndpointAndAuthAsync<TInput, TOutput>(
        ClientExecution execution,
        SmithyOperationBinding<TInput, TOutput> binding,
        TInput input,
        CancellationToken cancellationToken
    )
    {
        var resolvedEndpoint = await endpointResolver!
            .ResolveEndpointAsync(
                new SmithyEndpointParameters(
                    binding.ServiceId,
                    binding.OperationId,
                    endpoint,
                    input
                )
                {
                    Operation = binding.Operation,
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        SelectEndpointAndAuth(execution, binding, input, resolvedEndpoint);
    }

    private void SelectEndpointAndAuth<TInput, TOutput>(
        ClientExecution execution,
        SmithyOperationBinding<TInput, TOutput> binding,
        TInput input,
        SmithyEndpoint? resolvedEndpoint
    )
    {
        resolvedEndpoint = ApplyHostPrefix(binding, input, resolvedEndpoint);
        var authScheme = SmithyAuthSchemeResolver.SelectScheme(
            binding.AuthSchemeIds,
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
            : new SmithyIdentityProperties(
                binding.ServiceId,
                binding.OperationId,
                resolvedEndpoint
            );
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

    private async ValueTask<SmithyHttpRequest> BeforeRetryLoopAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken
    )
    {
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

        return request;
    }

    // User interceptors finish request preparation before the selected signer sees it.
    private async ValueTask<SmithyHttpRequest> SignAsync(
        ClientExecution execution,
        SmithyHttpRequest request,
        CancellationToken cancellationToken
    )
    {
        var context = execution.Context!;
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

        return request;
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
        SmithyOperationBinding<TInput, TOutput> binding,
        TInput input,
        SmithyEndpoint? resolvedEndpoint
    )
    {
        if (disableHostPrefixInjection || binding.HostPrefix is null)
        {
            return resolvedEndpoint;
        }

        if (resolvedEndpoint is null)
        {
            throw new InvalidOperationException(
                $"Operation '{binding.OperationId}' models an endpoint host prefix, but no endpoint was resolved."
            );
        }

        return SmithyHostPrefix.Apply(resolvedEndpoint, binding.HostPrefix(input));
    }

    // Service/operation ids and names, operation schema, resolved endpoint/URI, auth scheme, and
    // attempt.
    private const int ContextKeyCount = 9;

    private SmithyContext CreateContext<TInput, TOutput>(
        SmithyOperationBinding<TInput, TOutput> binding
    )
    {
        var context = new SmithyContext(ContextKeyCount);
        context.Set(SmithyContextKeys.ServiceId, binding.ServiceId);
        context.Set(SmithyContextKeys.ServiceName, binding.ServiceId.Name);
        context.Set(SmithyContextKeys.OperationId, binding.OperationId);
        context.Set(SmithyContextKeys.OperationName, binding.OperationId.Name);
        if (binding.Operation is { } operation)
        {
            context.Set<IOperationSchema>(SmithyContextKeys.Operation, operation);
        }

        if (endpoint is not null)
        {
            context.Set(SmithyContextKeys.Endpoint, endpoint);
        }

        return context;
    }
}
