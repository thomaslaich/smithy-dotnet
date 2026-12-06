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
        }
    }

    private readonly IClientInterceptor[] interceptors = [];
    private InterceptorCache? interceptorCache;

    /// <summary>
    /// Interceptors for this operation only. They run after the client's interceptors on the
    /// request side and before them on the response side.
    /// </summary>
    public IReadOnlyList<IClientInterceptor> Interceptors => interceptors;

    /// <summary>
    /// The client's interceptors followed by this binding's. The merged array is cached per client
    /// array, so a call allocates nothing; a race only rebuilds it.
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

        var cache = interceptorCache;
        if (cache is null || !ReferenceEquals(cache.Client, client))
        {
            cache = new InterceptorCache(client, [.. client, .. interceptors]);
            interceptorCache = cache;
        }

        return cache.All;
    }

    private sealed record InterceptorCache(IClientInterceptor[] Client, IClientInterceptor[] All);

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
