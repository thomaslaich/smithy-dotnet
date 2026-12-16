using System.Diagnostics;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Core.Validation;
using NSmithy.Http;

namespace NSmithy.Server;

/// <summary>
/// An operation a generated server exposes: its schema and how to resolve its handler for a
/// request. Through the service's <see cref="ServiceOperationCatalog"/>, hosts get an
/// <see cref="OperationDispatcher"/> for it per mapped protocol, or invoke it with decoded input.
/// Create one with <see cref="Create"/>; it cannot be derived from outside NSmithy.
/// </summary>
public abstract class ServerOperation
{
    /// <summary><c>smithy.api#noAuth</c>: the scheme of calls made without authentication.</summary>
    public static readonly ShapeId NoAuth = new("smithy.api", "noAuth");

    private protected ServerOperation(
        IReadOnlyList<ShapeId>? authSchemes,
        IReadOnlyList<Type>? handlerTypes
    )
    {
        AuthSchemes = CopyAuthSchemes(authSchemes);
        HandlerTypes = [.. handlerTypes ?? []];
    }

    public abstract IOperationSchema Schema { get; }

    /// <summary>
    /// The operation's effective auth schemes in priority order, as Smithy resolves them from the
    /// service's auth traits and the operation's <c>@auth</c>. Contains <see cref="NoAuth"/> when
    /// the operation can be invoked without authentication: when no scheme applies, or it has
    /// <c>@optionalAuth</c>.
    /// </summary>
    public IReadOnlyList<ShapeId> AuthSchemes { get; }

    /// <summary>Whether every call must authenticate with one of <see cref="AuthSchemes"/>.</summary>
    public bool RequiresAuthentication => !AuthSchemes.Contains(NoAuth);

    /// <summary>
    /// The services, any one of which serves the operation, so mapping can fail when none is
    /// registered. Empty when the operation does not say.
    /// </summary>
    public IReadOnlyList<Type> HandlerTypes { get; }

    /// <summary>
    /// An operation whose handler <paramref name="resolveHandler"/> resolves from each request's
    /// services, so handler lifetimes are the application's. Without
    /// <paramref name="authSchemes"/>, the operation needs no authentication.
    /// <paramref name="handlerTypes"/> are the services, any one of which serves it.
    /// </summary>
    public static ServerOperation<TInput, TOutput> Create<TInput, TOutput>(
        OperationSchema<TInput, TOutput> schema,
        Func<IServiceProvider, Func<TInput, CancellationToken, Task<TOutput>>> resolveHandler,
        IReadOnlyList<ShapeId>? authSchemes = null,
        IReadOnlyList<Type>? handlerTypes = null
    ) => new(schema, resolveHandler, authSchemes, handlerTypes);

    // Compiled and invoked through ServiceOperationCatalog, which knows the service a call is for.
    internal abstract OperationDispatcher DispatcherFor(
        ServerOperationIdentity identity,
        IServiceProtocol protocol
    );

    internal abstract Task<object?> InvokeAsync(
        ServerOperationIdentity identity,
        SmithyServerRuntime runtime,
        object input,
        IServiceProvider services,
        CancellationToken cancellationToken
    );

    // An empty list would mean neither authenticated nor anonymous calls can reach the operation.
    private static ShapeId[] CopyAuthSchemes(IReadOnlyList<ShapeId>? authSchemes) =>
        authSchemes switch
        {
            null => [NoAuth],
            [] => throw new ArgumentException(
                $"An operation needs at least one auth scheme; use {nameof(ServerOperation)}.{nameof(NoAuth)} for none.",
                nameof(authSchemes)
            ),
            _ => [.. authSchemes],
        };
}

/// <summary>
/// One operation of one service, with its handler, compiled for one protocol: it dispatches HTTP
/// requests. A host adapter gets one per operation from
/// <see cref="ServiceOperationCatalog.DispatchersFor"/>, dispatches each request through it, and
/// reports the call's telemetry with <see cref="DescribeRequest"/> and
/// <see cref="CompleteRequest"/>.
/// </summary>
public abstract class OperationDispatcher
{
    private protected OperationDispatcher(ServerOperationIdentity identity) => Identity = identity;

    internal ServerOperationIdentity Identity { get; }

    public abstract IOperationSchema Schema { get; }

    /// <inheritdoc cref="IServerOperationProtocol{TInput, TOutput}.StreamsRequestBody"/>
    public abstract bool StreamsRequestBody { get; }

    /// <summary>
    /// Dispatches <paramref name="request"/> to the handler resolved from
    /// <paramref name="services"/>, the request's services.
    /// </summary>
    public abstract Task<SmithyHttpServerResponse> DispatchAsync(
        SmithyServerRuntime runtime,
        SmithyHttpRequest request,
        IServiceProvider services,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Names the call on <paramref name="activity"/>, the span the host records for the request,
    /// with <c>rpc.system</c>, <c>rpc.service</c> and <c>rpc.method</c>.
    /// </summary>
    public void DescribeRequest(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        SmithyServerTelemetry.Describe(activity, Identity);
    }

    /// <summary>
    /// Ends a call the host served: sets <c>error.type</c> for <paramref name="error"/>, if any, on
    /// <paramref name="activity"/>, the request's span, and records
    /// <c>smithy.server.operation.duration</c> since <paramref name="startTimestamp"/>, a
    /// <see cref="Stopwatch.GetTimestamp"/> taken before the request was read.
    /// </summary>
    public void CompleteRequest(Activity? activity, long startTimestamp, Exception? error) =>
        SmithyServerTelemetry.Complete(Identity, activity, startTimestamp, error);
}

/// <summary>
/// A server operation that keeps its input and output types, so compiling and dispatching it
/// need no reflection.
/// </summary>
public sealed class ServerOperation<TInput, TOutput>(
    OperationSchema<TInput, TOutput> schema,
    Func<IServiceProvider, Func<TInput, CancellationToken, Task<TOutput>>> resolveHandler,
    IReadOnlyList<ShapeId>? authSchemes = null,
    IReadOnlyList<Type>? handlerTypes = null
) : ServerOperation(authSchemes, handlerTypes)
{
    private readonly Func<
        IServiceProvider,
        Func<TInput, CancellationToken, Task<TOutput>>
    > resolveHandler = resolveHandler ?? throw new ArgumentNullException(nameof(resolveHandler));

    public override OperationSchema<TInput, TOutput> Schema { get; } =
        schema ?? throw new ArgumentNullException(nameof(schema));

    private readonly ISmithyValidator<TInput>? inputValidator = SmithyValidator.FromSchema(
        schema.Input
    );

    internal override OperationDispatcher DispatcherFor(
        ServerOperationIdentity identity,
        IServiceProtocol protocol
    )
    {
        ArgumentNullException.ThrowIfNull(protocol);
        return new Dispatcher(this, identity, protocol.ForServerOperation(Schema));
    }

    internal override async Task<object?> InvokeAsync(
        ServerOperationIdentity identity,
        SmithyServerRuntime runtime,
        object input,
        IServiceProvider services,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);
        if (input is not TInput typedInput)
        {
            var actualType = input is null ? "<null>" : input.GetType().FullName;
            throw new ArgumentException(
                $"Operation '{Schema.Id}' expects input assignable to "
                    + $"'{typeof(TInput).FullName}', but received '{actualType}'.",
                nameof(input)
            );
        }

        return await runtime
            .InvokeAsync(inputValidator, typedInput, Handler(identity, services), cancellationToken)
            .ConfigureAwait(false);
    }

    // The handler for one call, in a span when an application subscribes to the source.
    private Func<TInput, CancellationToken, Task<TOutput>> Handler(
        ServerOperationIdentity identity,
        IServiceProvider services
    )
    {
        var handler = resolveHandler(services);
        return SmithyServerTelemetry.ActivitySource.HasListeners()
            ? (input, cancellationToken) =>
                ObserveAsync(identity, handler, input, cancellationToken)
            : handler;
    }

    private static async Task<TOutput> ObserveAsync(
        ServerOperationIdentity identity,
        Func<TInput, CancellationToken, Task<TOutput>> handler,
        TInput input,
        CancellationToken cancellationToken
    )
    {
        using var activity = SmithyServerTelemetry.ActivitySource.StartActivity(
            identity.ActivityName,
            ActivityKind.Internal
        );
        if (activity is { IsAllDataRequested: true })
        {
            SmithyServerTelemetry.Describe(activity, identity);
        }

        Task<TOutput> invocation;
        try
        {
            invocation = handler(input, cancellationToken);
        }
        catch (Exception exception)
        {
            Fail(activity, identity, exception);
            throw;
        }

        // Read off the task, as the runtime does, so a modeled error is not thrown twice here.
        await ((Task)invocation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (invocation.Exception?.InnerExceptions is [var raised])
        {
            Fail(activity, identity, raised);
        }

        return await invocation.ConfigureAwait(false);
    }

    // A modeled client error is the caller's mistake, so only a fault marks the span.
    private static void Fail(
        Activity? activity,
        ServerOperationIdentity identity,
        Exception exception
    )
    {
        if (activity is null)
        {
            return;
        }

        activity.SetTag("error.type", SmithyServerTelemetry.ErrorType(exception));
        if (identity.IsFault(exception))
        {
            activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        }
    }

    private sealed class Dispatcher(
        ServerOperation<TInput, TOutput> operation,
        ServerOperationIdentity identity,
        IServerOperationProtocol<TInput, TOutput> protocol
    ) : OperationDispatcher(identity)
    {
        public override IOperationSchema Schema => operation.Schema;

        public override bool StreamsRequestBody => protocol.StreamsRequestBody;

        public override Task<SmithyHttpServerResponse> DispatchAsync(
            SmithyServerRuntime runtime,
            SmithyHttpRequest request,
            IServiceProvider services,
            CancellationToken cancellationToken = default
        )
        {
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentNullException.ThrowIfNull(services);
            return runtime.DispatchAsync(
                protocol,
                operation.inputValidator,
                request,
                operation.Handler(Identity, services),
                cancellationToken
            );
        }
    }
}
