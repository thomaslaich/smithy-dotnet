using System.Globalization;
using System.Runtime.CompilerServices;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Grpc;

/// <summary>
/// The server side of a gRPC operation: reads the request by the operation's plan and writes the
/// response or a modeled error, with the status trailers that end it.
/// </summary>
internal sealed class GrpcServerOperationProtocol<TInput, TOutput>(
    GrpcOperationPlan<TInput, TOutput> plan
) : IServerOperationProtocol<TInput, TOutput>
{
    private readonly Func<SmithyHttpRequest, CancellationToken, TInput>? readEvents =
        plan.InputStream?.Accept(new EventReaderCompiler());

    private readonly ModeledErrorSerializer errors = ModeledErrorSerializer.Compile(
        plan.Errors,
        GrpcErrorWriter.Instance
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
        if (readEvents is not null)
        {
            return ValueTask.FromResult(readEvents(request, cancellationToken));
        }

        return plan.InputCodec is { } codec
            ? ValueTask.FromResult(
                codec.Deserialize(GrpcMessageFraming.ReadSingle(request.Body.BufferedContent))
            )
            : default;
    }

    public SmithyHttpServerResponse SerializeResponse(
        TOutput output,
        CancellationToken cancellationToken = default
    )
    {
        if (plan.OutputStream is { } stream)
        {
            ArgumentNullException.ThrowIfNull(output);
            return GrpcServerResponse.Streaming(
                stream.Write(output, cancellationToken),
                StreamTrailers
            );
        }

        return plan.OutputCodec is { } codec
            ? GrpcServerResponse.Unary(codec, output, ref responseSizeHint, OkTrailers)
            : GrpcServerResponse.Unary(GrpcMessageFraming.Frame([]), OkTrailers);
    }

    public bool TrySerializeError(Exception exception, out SmithyHttpServerResponse response) =>
        errors.TrySerialize(exception, out response);

    private sealed class EventReaderCompiler
        : IGrpcEventStreamVisitor<TInput, Func<SmithyHttpRequest, CancellationToken, TInput>>
    {
        public Func<SmithyHttpRequest, CancellationToken, TInput> Visit<TBuilder, TEvent>(
            EventStreamBinding<TInput, TBuilder, TEvent> binding,
            ICodec<TEvent> codec
        ) =>
            (request, cancellationToken) =>
                binding.Build(ReadEventsAsync(request.Body.OpenRead(), codec, cancellationToken));
    }

    private static async IAsyncEnumerable<T> ReadEventsAsync<T>(
        Stream body,
        ICodec<T> codec,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await foreach (
            var payload in GrpcMessageFraming
                .ReadAllAsync(body, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            // An all-default message proto-encodes to zero bytes; deserialize it to an empty
            // instance rather than null. A frame the codec cannot map to a known case (e.g. a newer
            // peer's unknown union case) deserializes to null — skip it for forward-compatibility
            // instead of surfacing a null event.
            var value = codec.Deserialize(payload);
            if (value is not null)
            {
                yield return value;
            }
        }
    }

    private static IReadOnlyList<KeyValuePair<string, string>> OkTrailers(Exception? _) =>
        [new(GrpcProtocol.GrpcStatusHeader, "0")];

    // A stream that completes cleanly reports OK; a mid-stream failure becomes grpc-status INTERNAL.
    private static IReadOnlyList<KeyValuePair<string, string>> StreamTrailers(Exception? error) =>
        error is null
            ? [new(GrpcProtocol.GrpcStatusHeader, "0")]
            :
            [
                new(
                    GrpcProtocol.GrpcStatusHeader,
                    ((int)GrpcStatus.Internal).ToString(CultureInfo.InvariantCulture)
                ),
                new(GrpcProtocol.GrpcMessageHeader, error.Message),
            ];
}
