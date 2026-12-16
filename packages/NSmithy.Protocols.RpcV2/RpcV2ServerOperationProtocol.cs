using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.RpcV2;

/// <summary>
/// The server side of an RPC v2 operation: reads the request by the operation's plan and writes the
/// response or a modeled error.
/// </summary>
internal sealed class RpcV2ServerOperationProtocol<TInput, TOutput>(
    RpcV2OperationPlan<TInput, TOutput> plan
) : IServerOperationProtocol<TInput, TOutput>
{
    private readonly RpcV2Format format = plan.Format;

    // A handler still takes an input, so a synthetic unit is handed one with no members.
    private readonly TInput unitInput =
        plan.InputStream is not null || plan.InputCodec is not null ? default!
        : typeof(TInput) == typeof(SmithyUnit) ? (TInput)(object)SmithyUnit.Value
        : ((IStructSchema<TInput>)plan.Operation.Input.Resolved).BuildZeroValue();

    private readonly Func<
        TOutput,
        CancellationToken,
        IAsyncEnumerable<ReadOnlyMemory<byte>>
    >? writeEvents = plan.OutputStream?.CompileWriter();

    private readonly ModeledErrorSerializer errors = ModeledErrorSerializer.Compile(
        plan.Errors,
        new RpcV2ErrorWriter(plan.Format, plan.QueryCompatible)
    );

    // The size of the last response body, so the next one usually fits its first buffer. Racy
    // across concurrent requests, which only costs a buffer that has to grow.
    private int responseSizeHint = 256;

    public bool StreamsRequestBody => plan.InputStream is not null;

    public ValueTask<TInput> DeserializeRequestAsync(
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        // RPC v2 routes by path alone; a target header is the awsJson way of naming the
        // operation, and the spec requires a server to reject a request that carries one.
        if (
            request.Headers.ContainsKey("X-Amz-Target")
            || request.Headers.ContainsKey("X-Amzn-Target")
        )
        {
            throw MalformedRequestException.Serialization(
                $"{format.ProtocolName} requests must not carry an X-Amz-Target or X-Amzn-Target header."
            );
        }

        if (plan.InputStream is { } stream)
        {
            // The host owns the request body.
            return stream.ReadAsync(request.Body.OpenRead(), disposeBody: false, cancellationToken);
        }

        if (plan.InputCodec is not { } codec)
        {
            return ValueTask.FromResult(unitInput);
        }

        // An empty body is an empty structure, read like one so that a required member is still
        // missing rather than filled in.
        var content = request.Body.BufferedContent;
        return ValueTask.FromResult(
            codec.Deserialize(content.Length == 0 ? format.EmptyStructure : content)
        );
    }

    public SmithyHttpServerResponse SerializeResponse(
        TOutput output,
        CancellationToken cancellationToken = default
    )
    {
        if (writeEvents is not null)
        {
            ArgumentNullException.ThrowIfNull(output);
            var streaming = new SmithyHttpServerResponse
            {
                StatusCode = 200,
                Body = writeEvents(output, cancellationToken),
            };
            streaming.Headers[RpcV2Wire.ProtocolHeaderName] = [format.ProtocolHeader];
            streaming.Headers["Content-Type"] = [RpcV2Wire.EventStreamContentType];
            return streaming;
        }

        if (plan.OutputCodec is not { } codec)
        {
            var empty = new SmithyHttpServerResponse
            {
                StatusCode = 200,
                Body = SmithyHttpServerResponse.SingleChunk(ReadOnlyMemory<byte>.Empty),
                ContentLength = 0,
            };
            empty.Headers[RpcV2Wire.ProtocolHeaderName] = [format.ProtocolHeader];
            return empty;
        }

        var buffer = new SmithyPooledBuffer(responseSizeHint);
        codec.Serialize(output, buffer);
        responseSizeHint = buffer.WrittenCount;
        var response = new SmithyHttpServerResponse
        {
            StatusCode = 200,
            Body = SmithyHttpServerResponse.SingleChunk(buffer),
            ContentLength = buffer.WrittenCount,
        };
        response.Headers[RpcV2Wire.ProtocolHeaderName] = [format.ProtocolHeader];
        response.Headers["Content-Type"] = [format.ContentType];
        return response;
    }

    public bool TrySerializeError(Exception exception, out SmithyHttpServerResponse response) =>
        errors.TrySerialize(exception, out response);
}
