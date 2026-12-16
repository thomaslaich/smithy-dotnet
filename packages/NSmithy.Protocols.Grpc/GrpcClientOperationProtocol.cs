using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using NSmithy.Codecs.Proto;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Grpc;

/// <summary>
/// The client side of a gRPC operation: writes the request by the operation's plan and reads the
/// response, or the modeled error its trailers name, by it.
/// </summary>
internal sealed class GrpcClientOperationProtocol<TInput, TOutput>(
    GrpcOperationPlan<TInput, TOutput> plan
) : IClientOperationProtocol<TInput, TOutput>
{
    private readonly Func<SmithyHttpClientResponse, CancellationToken, TOutput>? readEvents =
        plan.OutputStream?.Accept(new EventReaderCompiler());

    private readonly ModeledErrorDeserializer errors = ModeledErrorDeserializer.Compile(
        plan.Errors,
        new CodecErrorReader(
            ProtoCodecFactory.Default,
            response => GrpcMessageFraming.ReadSingle(response.Content)
        ),
        ErrorDiscriminator,
        ModeledErrorPolicy.DiscriminatorRequired
    );

    public SmithyHttpRequest SerializeRequest(
        TInput input,
        CancellationToken cancellationToken = default
    )
    {
        var request = new SmithyHttpRequest(HttpMethod.Post, plan.MethodPath)
        {
            Body = WriteBody(input, cancellationToken),
            ContentType = GrpcProtocol.ContentType,
            ExpectStreamingResponse = plan.OutputStream is not null,
        };
        request.Headers["te"] = ["trailers"];
        return request;
    }

    private SmithyHttpBody WriteBody(TInput input, CancellationToken cancellationToken)
    {
        if (plan.InputStream is { } stream)
        {
            ArgumentNullException.ThrowIfNull(input);
            return new SmithyHttpBody.EventStreaming(stream.Write(input, cancellationToken));
        }

        return new SmithyHttpBody.Bytes(
            GrpcMessageFraming.Frame(plan.InputCodec is { } codec ? codec.Serialize(input) : [])
        );
    }

    public ValueTask<TOutput> DeserializeResponseAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(response);
        EnsureGrpcResponse(response);
        if (readEvents is not null)
        {
            return ValueTask.FromResult(readEvents(response, cancellationToken));
        }

        if (plan.OutputCodec is not { } codec)
        {
            response.Body.DisposeStream();
            return ValueTask.FromResult((TOutput)(object)SmithyUnit.Value);
        }

        // No frame is no message. A zero-length frame is an all-default one, which the codec turns
        // into an empty instance rather than null.
        cancellationToken.ThrowIfCancellationRequested();
        var content = response.Body.BufferedContent;
        return ValueTask.FromResult(
            content.Length == 0
                ? default!
                : codec.Deserialize(GrpcMessageFraming.ReadSingle(content))
        );
    }

    // A gRPC error is named by its grpc-status trailer, not the HTTP status.
    public ValueTask<ResponseError?> ReadErrorAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) =>
        ValueTask.FromResult(
            IsErrorResponse(response) ? errors.Read(response) : (ResponseError?)null
        );

    private sealed class EventReaderCompiler
        : IGrpcEventStreamVisitor<
            TOutput,
            Func<SmithyHttpClientResponse, CancellationToken, TOutput>
        >
    {
        public Func<SmithyHttpClientResponse, CancellationToken, TOutput> Visit<TBuilder, TEvent>(
            EventStreamBinding<TOutput, TBuilder, TEvent> binding,
            ICodec<TEvent> codec
        ) =>
            (response, cancellationToken) =>
                binding.Build(ReadEventsAsync(response, codec, cancellationToken));
    }

    private static async IAsyncEnumerable<T> ReadEventsAsync<T>(
        SmithyHttpClientResponse response,
        ICodec<T> codec,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var body = response.Body.OpenRead();
        await using (body.ConfigureAwait(false))
        {
            await foreach (
                var payload in GrpcMessageFraming
                    .ReadAllAsync(body, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                var value = codec.Deserialize(payload);
                if (value is not null)
                {
                    yield return value;
                }
            }
        }

        ThrowIfGrpcError(response.Trailer);
    }

    private static string? ErrorDiscriminator(SmithyHttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return IsErrorResponse(response)
            ? response.Trailer?.Invoke(GrpcProtocol.ErrorShapeHeader)
            : null;
    }

    private static bool IsErrorResponse(SmithyHttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        // A non-zero grpc-status is a modeled/runtime gRPC error.
        var status = response.Trailer?.Invoke(GrpcProtocol.GrpcStatusHeader);
        if (status is not null && !string.Equals(status, "0", StringComparison.Ordinal))
        {
            return true;
        }

        // Anything that is not a 200 application/grpc response is a transport-level failure (a 404,
        // a 500 HTML page, an HTTP/1.1 downgrade, …) — treat it as an error so the client surfaces
        // it instead of trying to parse a non-gRPC body as a frame.
        return response.StatusCode != HttpStatusCode.OK || !IsGrpcContentType(response);
    }

    private static void EnsureGrpcResponse(SmithyHttpClientResponse response)
    {
        if (response.StatusCode == HttpStatusCode.OK && IsGrpcContentType(response))
        {
            return;
        }

        // Transport-level failure (a 404, a 500 page, an HTTP/1.1 downgrade, ...). Release the
        // connection eagerly; the informative error comes from the captured status/headers.
        response.Body.DisposeStream();
        var message =
            response.Headers.TryGetValue(GrpcProtocol.GrpcMessageHeader, out var values)
            && values.Count > 0
                ? values[0]
                : response.ReasonPhrase;
        throw new InvalidOperationException(
            $"Expected a gRPC stream but received HTTP {(int)response.StatusCode}: {message}"
        );
    }

    /// <summary>
    /// gRPC signals stream success in the grpc-status trailer, which only materializes after the
    /// body is fully read. A non-zero (or missing) status means the server-side call failed.
    /// </summary>
    private static void ThrowIfGrpcError(Func<string, string?>? trailer)
    {
        var status = trailer?.Invoke(GrpcProtocol.GrpcStatusHeader);
        if (status is null)
        {
            throw new InvalidOperationException(
                "gRPC stream ended without a grpc-status trailer; treating it as an incomplete, failed response."
            );
        }

        if (string.Equals(status, "0", StringComparison.Ordinal))
        {
            return;
        }

        var message = trailer!.Invoke(GrpcProtocol.GrpcMessageHeader);
        var name =
            int.TryParse(status, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)
            && Enum.IsDefined(typeof(GrpcStatus), code)
                ? ((GrpcStatus)code).ToString()
                : "Unknown";
        throw new InvalidOperationException(
            $"gRPC stream failed with status {status} ({name})"
                + (string.IsNullOrEmpty(message) ? "." : $": {message}")
        );
    }

    private static bool IsGrpcContentType(SmithyHttpClientResponse response) =>
        response.ContentHeaders.TryGetValue("Content-Type", out var contentType)
        && contentType.Any(value =>
            value.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase)
        );
}
