using NSmithy.Codecs.Proto;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Grpc;

/// <summary>
/// What a gRPC client and server operation both need, derived once from the operation: the method
/// path, the codecs of each direction, and the modeled errors. A direction is either one message or
/// an event stream, chosen independently for the input and the output.
/// </summary>
internal sealed class GrpcOperationPlan<TInput, TOutput>
{
    // Responses are only read by clients, which complete a missing required message.
    private static readonly CodecFactoryOptions ClientRead = new()
    {
        ReadMode = WireReadMode.Lenient,
    };

    /// <summary>
    /// The gRPC full method name, <c>/{package}.{Service}/{Method}</c>. The proto package mirrors
    /// the Smithy namespace, matching what smithy-proto-codegen emits.
    /// </summary>
    public required string MethodPath { get; init; }

    /// <summary>The operation's modeled errors, service errors included.</summary>
    public required IReadOnlyList<IOperationErrorSchema> Errors { get; init; }

    /// <summary>The codec of a single input message, or null for a unit or an event stream.</summary>
    public required ICodec<TInput>? InputCodec { get; init; }

    public required GrpcEventStreamPlan<TInput>? InputStream { get; init; }

    /// <summary>The codec of a single output message, or null for a unit or an event stream.</summary>
    public required ICodec<TOutput>? OutputCodec { get; init; }

    public required GrpcEventStreamPlan<TOutput>? OutputStream { get; init; }

    public static GrpcOperationPlan<TInput, TOutput> Compile(
        ServiceSchema service,
        OperationSchema<TInput, TOutput> operation
    )
    {
        if (SmithyRequestModifiers.HasRequestCompression(operation))
        {
            // gRPC compresses per message inside the length-prefixed framing
            // (grpc-encoding), not via Content-Encoding on the HTTP body; applying the
            // HTTP-style transform would produce broken requests. Fail when the operation is
            // compiled until message-level compression is implemented.
            throw new NotSupportedException(
                $"@requestCompression on '{operation.Id}' is not supported by the gRPC "
                    + "protocol yet."
            );
        }

        var inputStream = GrpcEventStreamPlan<TInput>.TryCompile(operation.Input, options: null);
        var outputStream = GrpcEventStreamPlan<TOutput>.TryCompile(operation.Output, ClientRead);
        return new GrpcOperationPlan<TInput, TOutput>
        {
            MethodPath = GrpcProtocol.MethodPath(service, operation.Id.Name),
            Errors = service.ErrorsOf(operation),
            InputCodec =
                inputStream is not null || IsUnit(operation.Input)
                    ? null
                    : ProtoCodecFactory.Default.FromSchema(operation.Input),
            InputStream = inputStream,
            OutputCodec =
                outputStream is not null || IsUnit(operation.Output)
                    ? null
                    : ProtoCodecFactory.Default.FromSchema(operation.Output, ClientRead),
            OutputStream = outputStream,
        };
    }

    private static bool IsUnit<T>(Schema<T> schema) =>
        typeof(T) == typeof(SmithyUnit) || Schemas.IsSyntheticUnit(schema);
}
