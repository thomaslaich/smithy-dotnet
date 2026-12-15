using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>
/// A reusable operation handle created by <see cref="SmithyServiceClient.Operation{TInput, TOutput}"/>.
/// </summary>
public sealed class ClientOperation<TInput, TOutput>
{
    private readonly SmithyClientRuntime runtime;

    public ClientOperation(
        SmithyClientRuntime runtime,
        ShapeId serviceId,
        ShapeId operationId,
        IClientOperationProtocol<TInput, TOutput> protocol,
        IReadOnlyList<string>? authSchemeIds = null,
        Func<TInput, string>? hostPrefix = null,
        OperationSchema<TInput, TOutput>? operation = null
    )
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId.Name, nameof(serviceId));
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId.Name, nameof(operationId));
        ArgumentNullException.ThrowIfNull(protocol);

        if (operation is not null && operation.Id != operationId)
        {
            throw new ArgumentException(
                "Operation schema must match the operation ID.",
                nameof(operation)
            );
        }
        this.runtime = runtime;
        Operation = operation;
        ServiceId = serviceId;
        OperationId = operationId;
        Protocol = protocol;
        AuthSchemeIds = authSchemeIds ?? [];
        HostPrefix = hostPrefix;
        ActivityName = $"{serviceId.Name}.{operationId.Name}";
        ServiceIdTag = serviceId.ToString();
    }

    /// <summary>Invokes this operation on its client's runtime.</summary>
    public Task<TOutput> InvokeAsync(TInput input, CancellationToken cancellationToken = default) =>
        runtime.InvokeAsync(this, input, cancellationToken);

    /// <summary>The modeled operation, when available. Generated clients always supply it.</summary>
    public OperationSchema<TInput, TOutput>? Operation { get; }

    public ShapeId ServiceId { get; }

    public ShapeId OperationId { get; }

    public IClientOperationProtocol<TInput, TOutput> Protocol { get; }

    // Cache both strings per operation. StartActivity's name is evaluated even
    // without listeners, and ShapeId.ToString() allocates the service tag.
    internal string ActivityName { get; }

    internal string ServiceIdTag { get; }

    /// <summary>
    /// The operation's effective modeled auth scheme ids in Smithy priority order — the
    /// service's effective schemes, overridden by a per-operation <c>@auth</c> trait. Empty for
    /// anonymous operations.
    /// </summary>
    public IReadOnlyList<string> AuthSchemeIds { get; }

    /// <summary>
    /// Expands this operation's modeled endpoint host prefix from its typed input, or null when the
    /// operation has no <c>@endpoint</c> trait.
    /// </summary>
    public Func<TInput, string>? HostPrefix { get; }
}
