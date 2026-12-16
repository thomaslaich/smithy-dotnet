using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.RpcV2;

/// <summary>
/// The Smithy RPC v2 protocol family: every operation is a <c>POST</c> to
/// <c>/service/{Service}/operation/{Operation}</c> carrying a <c>Smithy-Protocol</c> header, with a
/// body in one serialization format. A subclass supplies that format; routing, framing, event
/// streams, and error dispatch are shared.
/// </summary>
public abstract class RpcV2Protocol : IProtocol
{
    private readonly IProjectionCodecFactory codecFactory;
    private readonly string contentType;
    private readonly string protocolHeader;
    private readonly string protocolName;

    /// <param name="codecFactory">Creates the codecs for bodies and event payloads.</param>
    /// <param name="contentType">The media type of a buffered body, such as <c>application/cbor</c>.</param>
    /// <param name="protocolHeader">The <c>Smithy-Protocol</c> header value, such as <c>rpc-v2-cbor</c>.</param>
    /// <param name="protocolName">The protocol's name in error messages, such as <c>rpcv2Cbor</c>.</param>
    protected RpcV2Protocol(
        IProjectionCodecFactory codecFactory,
        string contentType,
        string protocolHeader,
        string protocolName
    )
    {
        ArgumentNullException.ThrowIfNull(codecFactory);
        ArgumentNullException.ThrowIfNull(contentType);
        ArgumentNullException.ThrowIfNull(protocolHeader);
        ArgumentNullException.ThrowIfNull(protocolName);
        this.codecFactory = codecFactory;
        this.contentType = contentType;
        this.protocolHeader = protocolHeader;
        this.protocolName = protocolName;
    }

    /// <summary>The <c>__type</c> of an error body, or null when it has none or is unreadable.</summary>
    protected abstract string? ReadErrorType(ReadOnlyMemory<byte> content);

    /// <summary>A structure with no members in this protocol's format, such as <c>{}</c>.</summary>
    protected abstract byte[] EmptyStructure { get; }

    /// <summary>
    /// Applies the protocol to a service, yielding per-operation protocols. The service schema
    /// supplies the service shape name used to derive each operation's request path.
    /// </summary>
    public IServiceProtocol ForService(ServiceSchema service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return new ServiceProtocol(
            service,
            new RpcV2Format
            {
                Codecs = codecFactory,
                ContentType = contentType,
                ProtocolHeader = protocolHeader,
                ProtocolName = protocolName,
                EmptyStructure = EmptyStructure,
                ReadErrorType = ReadErrorType,
            }
        );
    }

    private sealed class ServiceProtocol(ServiceSchema service, RpcV2Format format)
        : IServiceProtocol
    {
        public IClientOperationProtocol<TInput, TOutput> ForClientOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        )
        {
            ArgumentNullException.ThrowIfNull(operation);
            return new RpcV2ClientOperationProtocol<TInput, TOutput>(
                RpcV2OperationPlan<TInput, TOutput>.Compile(service, operation, format)
            );
        }

        public IServerOperationProtocol<TInput, TOutput> ForServerOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        )
        {
            ArgumentNullException.ThrowIfNull(operation);
            return new RpcV2ServerOperationProtocol<TInput, TOutput>(
                RpcV2OperationPlan<TInput, TOutput>.Compile(service, operation, format)
            );
        }

        public ServerRouting GetServerRouting(IReadOnlyList<IOperationSchema> operations)
        {
            ArgumentNullException.ThrowIfNull(operations);
            return new ServerRouting.ByRoute([
                .. operations.Select(operation => new ServerRoute(
                    operation.Id,
                    "POST",
                    RpcV2Wire.RequestUri(service, operation.Id),
                    []
                )),
            ]);
        }
    }
}
