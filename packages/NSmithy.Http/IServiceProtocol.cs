using NSmithy.Core.Serde;

namespace NSmithy.Http;

/// <summary>
/// A protocol applied to a single service. Produced from a <see cref="ServiceSchema"/>; hands out
/// per-operation protocols. Service-level concerns (e.g. deriving the rpcv2Cbor request path from
/// the service shape name, and — in future — auth and endpoint resolution) live here, set up once.
/// </summary>
/// <remarks>
/// The two call sides are handed out separately, mirroring the split between
/// <see cref="IClientOperationProtocol{TInput, TOutput}"/> and
/// <see cref="IServerOperationProtocol{TInput, TOutput}"/>. An implementation can share one
/// object across both sides or compile each side separately. For example, REST compiles modeled
/// error writers only for the server.
/// </remarks>
public interface IServiceProtocol
{
    IClientOperationProtocol<TInput, TOutput> ForClientOperation<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation
    );

    IServerOperationProtocol<TInput, TOutput> ForServerOperation<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation
    );

    /// <summary>
    /// How requests reach <paramref name="operations"/> over this protocol. A protocol that does
    /// not serve requests returns <see cref="ServerRouting.None"/>, the default.
    /// </summary>
    ServerRouting GetServerRouting(IReadOnlyList<IOperationSchema> operations) =>
        ServerRouting.None;
}
