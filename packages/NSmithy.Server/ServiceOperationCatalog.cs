using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Server;

/// <summary>
/// The protocol- and host-neutral executable surface of a generated Smithy service: its operation
/// table, which every host adapter works from.
/// </summary>
public sealed class ServiceOperationCatalog
{
    private readonly ReadOnlyDictionary<ShapeId, ServerOperation> operationsById;
    private readonly Dictionary<ShapeId, ServerOperationIdentity> identities = [];

    public ServiceOperationCatalog(ServiceSchema schema, params ServerOperation[] operations)
    {
        Schema = schema ?? throw new ArgumentNullException(nameof(schema));
        ArgumentNullException.ThrowIfNull(operations);

        var copied = operations.ToArray();
        var byId = new Dictionary<ShapeId, ServerOperation>();
        foreach (var operation in copied)
        {
            ArgumentNullException.ThrowIfNull(operation);
            if (!byId.TryAdd(operation.Schema.Id, operation))
            {
                throw new ArgumentException(
                    $"Operation '{operation.Schema.Id}' is registered more than once.",
                    nameof(operations)
                );
            }

            identities.Add(
                operation.Schema.Id,
                new ServerOperationIdentity(schema, operation.Schema)
            );
        }

        Operations = Array.AsReadOnly(copied);
        operationsById = new ReadOnlyDictionary<ShapeId, ServerOperation>(byId);
    }

    public ServiceSchema Schema { get; }

    public IReadOnlyList<ServerOperation> Operations { get; }

    public ServerOperation GetOperation(ShapeId id) =>
        operationsById.TryGetValue(id, out var operation)
            ? operation
            : throw new KeyNotFoundException(
                $"Service '{Schema.Id}' does not contain operation '{id}'."
            );

    public bool TryGetOperation(ShapeId id, [NotNullWhen(true)] out ServerOperation? operation) =>
        operationsById.TryGetValue(id, out operation);

    /// <summary>
    /// Compiles a dispatcher per operation for <paramref name="protocol"/>, keyed by operation id.
    /// Call it once per mapped protocol.
    /// </summary>
    public IReadOnlyDictionary<ShapeId, OperationDispatcher> DispatchersFor(IProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        var serviceProtocol = protocol.ForService(Schema);
        return new ReadOnlyDictionary<ShapeId, OperationDispatcher>(
            Operations.ToDictionary(
                operation => operation.Schema.Id,
                operation =>
                    operation.DispatcherFor(identities[operation.Schema.Id], serviceProtocol)
            )
        );
    }

    /// <summary>
    /// Invokes <paramref name="operation"/> with an already-decoded <paramref name="input"/>
    /// through <paramref name="runtime"/>, which validates it and calls the handler resolved from
    /// <paramref name="services"/>, the services of the request being served. Adapters without a
    /// wire request use this, such as MCP after decoding tool arguments.
    /// </summary>
    public Task<object?> InvokeAsync(
        ShapeId operation,
        SmithyServerRuntime runtime,
        object input,
        IServiceProvider services,
        CancellationToken cancellationToken = default
    ) =>
        GetOperation(operation)
            .InvokeAsync(Identity(operation), runtime, input, services, cancellationToken);

    /// <summary>
    /// Names the call to <paramref name="operation"/> on <paramref name="activity"/>, the span the
    /// host records for the request, with <c>rpc.system</c>, <c>rpc.service</c> and
    /// <c>rpc.method</c>.
    /// </summary>
    public void DescribeRequest(ShapeId operation, Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        SmithyServerTelemetry.Describe(activity, Identity(operation));
    }

    /// <summary>
    /// Ends a call to <paramref name="operation"/> the host served: sets <c>error.type</c> for
    /// <paramref name="error"/>, if any, on <paramref name="activity"/>, the request's span, and
    /// records <c>smithy.server.operation.duration</c> since <paramref name="startTimestamp"/>, a
    /// <see cref="Stopwatch.GetTimestamp"/> taken before the request was read.
    /// </summary>
    public void CompleteRequest(
        ShapeId operation,
        Activity? activity,
        long startTimestamp,
        Exception? error
    ) => SmithyServerTelemetry.Complete(Identity(operation), activity, startTimestamp, error);

    private ServerOperationIdentity Identity(ShapeId operation) =>
        identities.TryGetValue(operation, out var identity)
            ? identity
            : throw new KeyNotFoundException(
                $"Service '{Schema.Id}' does not contain operation '{operation}'."
            );
}
