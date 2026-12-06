using System.Runtime.CompilerServices;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>
/// A precomputed operation handle: the Smithy identifiers plus the operation-bound protocol.
/// Generated clients build one binding per unary operation at construction and pass it to
/// <see cref="SmithyClientRuntime.InvokeAsync{TInput, TOutput}"/> on every call. Built once —
/// request-mutating traits (<c>@requestCompression</c>, <c>@httpChecksumRequired</c>) are applied
/// by the protocol during serialization, and per-operation concerns by its
/// <see cref="Interceptors"/>.
/// </summary>
public sealed class SmithyOperationBinding<TInput, TOutput>
{
    // Kept for libraries compiled against the constructor without interceptors.
    public SmithyOperationBinding(
        ShapeId serviceId,
        ShapeId operationId,
        IClientOperationProtocol<TInput, TOutput> protocol,
        IReadOnlyList<string>? authSchemeIds,
        Func<TInput, string>? hostPrefix,
        OperationSchema<TInput, TOutput>? operation
    )
        : this(serviceId, operationId, protocol, authSchemeIds, hostPrefix, operation, null) { }

    public SmithyOperationBinding(
        ShapeId serviceId,
        ShapeId operationId,
        IClientOperationProtocol<TInput, TOutput> protocol,
        IReadOnlyList<string>? authSchemeIds = null,
        Func<TInput, string>? hostPrefix = null,
        OperationSchema<TInput, TOutput>? operation = null,
        IReadOnlyList<IClientInterceptor>? interceptors = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId.Name, nameof(serviceId));
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId.Name, nameof(operationId));
        ArgumentNullException.ThrowIfNull(protocol);

        if (operation is not null && operation.Id != operationId)
        {
            throw new ArgumentException(
                "Operation schema must match the binding's operation ID.",
                nameof(operation)
            );
        }
        Operation = operation;
        ServiceId = serviceId;
        OperationId = operationId;
        Protocol = protocol;
        AuthSchemeIds = authSchemeIds ?? [];
        HostPrefix = hostPrefix;
        ActivityName = $"{serviceId.Name}.{operationId.Name}";
        ServiceIdTag = serviceId.ToString();
        if (interceptors is { Count: > 0 })
        {
            this.interceptors = [.. interceptors];
            if (Array.IndexOf(this.interceptors, null) >= 0)
            {
                throw new ArgumentException(
                    "Interceptors must not contain null.",
                    nameof(interceptors)
                );
            }

            mergedInterceptors = [];
        }
    }

    private readonly IClientInterceptor[] interceptors = [];

    // Keyed weakly by the client's interceptor array, so a binding shared by several runtimes
    // allocates nothing per call and keeps no runtime's interceptors alive.
    private readonly ConditionalWeakTable<
        IClientInterceptor[],
        IClientInterceptor[]
    >? mergedInterceptors;

    /// <summary>
    /// Interceptors for this operation only. They run after the client's interceptors on the
    /// request side and before them on the response side.
    /// </summary>
    public IReadOnlyList<IClientInterceptor> Interceptors => interceptors;

    // Checked on every call; reads the array directly rather than through the interface.
    internal bool HasInterceptors => interceptors.Length != 0;

    /// <summary>
    /// The client's interceptors followed by this binding's, merged once per client array.
    /// </summary>
    internal IClientInterceptor[] EffectiveInterceptors(IClientInterceptor[] client)
    {
        if (interceptors.Length == 0)
        {
            return client;
        }

        if (client.Length == 0)
        {
            return interceptors;
        }

        return mergedInterceptors!.TryGetValue(client, out var merged)
            ? merged
            : mergedInterceptors.GetValue(client, key => [.. key, .. interceptors]);
    }

    /// <summary>The modeled operation, when available. Generated clients always supply it.</summary>
    public OperationSchema<TInput, TOutput>? Operation { get; }

    public ShapeId ServiceId { get; }

    public ShapeId OperationId { get; }

    public IClientOperationProtocol<TInput, TOutput> Protocol { get; }

    /// <summary>
    /// The span name for this operation, built once here rather than interpolated per invocation.
    /// <see cref="System.Diagnostics.ActivitySource.StartActivity(string, System.Diagnostics.ActivityKind)"/>
    /// returns null when nothing is subscribed, but its argument is evaluated either way, so
    /// interpolating at the call site allocated a string on every call to hand to a method that
    /// usually discards it.
    /// </summary>
    internal string ActivityName { get; }

    /// <summary>
    /// The <c>rpc.service</c> metric dimension. <see cref="ShapeId.ToString"/> allocates, and the
    /// value is constant per binding, so it is materialized once with the binding.
    /// </summary>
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
