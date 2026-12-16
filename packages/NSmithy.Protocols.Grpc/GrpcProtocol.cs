using NSmithy.Codecs.Proto;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Grpc;

/// <summary>
/// A native gRPC protocol for NSmithy: it speaks the gRPC HTTP/2 wire contract directly, using
/// <see cref="ProtoCodecFactory"/> for message bodies and <see cref="GrpcMessageFraming"/> for the
/// length-prefixed frames — no protoc, Grpc.Tools, or Grpc.Net required. It plugs into the same
/// <see cref="IServiceProtocol"/> abstraction the REST and rpcv2Cbor protocols use, so the generated
/// client/server glue is protocol-agnostic.
/// </summary>
/// <remarks>
/// The <c>grpc-status</c>/<c>grpc-message</c> trailers are protocol-owned content: server operations
/// attach them through <see cref="SmithyHttpServerResponse.Trailers"/>, and the host adapter renders
/// them as HTTP/2 trailers (or leading headers when the connection cannot carry trailers).
/// </remarks>
public sealed class GrpcProtocol : IProtocol
{
    internal const string ContentType = "application/grpc+proto";
    internal const string GrpcStatusHeader = "grpc-status";
    internal const string GrpcMessageHeader = "grpc-message";

    // gRPC has no native notion of a Smithy error shape id. NSmithy carries it in a custom trailer
    // so the client can dispatch to the modeled error type; this is an NSmithy convention pending a
    // standard Smithy↔gRPC error binding.
    internal const string ErrorShapeHeader = "x-smithy-grpc-error";

    /// <summary>Native gRPC requires HTTP/2 without downgrade.</summary>
    public SmithyHttpVersionPreference HttpVersionPreference => SmithyHttpVersionPreference.Http2;

    public IServiceProtocol ForService(ServiceSchema service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return new ServiceProtocol(service);
    }

    private sealed class ServiceProtocol(ServiceSchema service) : IServiceProtocol
    {
        public IClientOperationProtocol<TInput, TOutput> ForClientOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        )
        {
            ArgumentNullException.ThrowIfNull(operation);
            return new GrpcClientOperationProtocol<TInput, TOutput>(
                GrpcOperationPlan<TInput, TOutput>.Compile(service, operation)
            );
        }

        public IServerOperationProtocol<TInput, TOutput> ForServerOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        )
        {
            ArgumentNullException.ThrowIfNull(operation);
            return new GrpcServerOperationProtocol<TInput, TOutput>(
                GrpcOperationPlan<TInput, TOutput>.Compile(service, operation)
            );
        }

        public ServerRouting GetServerRouting(IReadOnlyList<IOperationSchema> operations)
        {
            ArgumentNullException.ThrowIfNull(operations);
            return new ServerRouting.ByRoute([
                .. operations.Select(operation => new ServerRoute(
                    operation.Id,
                    "POST",
                    MethodPath(service, operation.Id.Name),
                    []
                )),
            ]);
        }
    }

    internal static string MethodPath(ServiceSchema service, string operationName) =>
        $"/{service.Id.Namespace}.{service.Id.Name}/{operationName}";
}
