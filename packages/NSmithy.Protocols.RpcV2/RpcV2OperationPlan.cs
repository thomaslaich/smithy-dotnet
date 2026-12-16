using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Protocols.RpcV2;

/// <summary>
/// What an RPC v2 client and server operation both need, derived once from the operation: the
/// request path, the codecs of each direction, and the modeled errors. A direction is either
/// buffered, a bare document at the format's content type, or an event stream, chosen independently
/// for the input and the output.
/// </summary>
internal sealed class RpcV2OperationPlan<TInput, TOutput>
{
    private static readonly ShapeId AwsQueryCompatibleTrait = new(
        "aws.protocols",
        "awsQueryCompatible"
    );

    public required OperationSchema<TInput, TOutput> Operation { get; init; }
    public required RpcV2Format Format { get; init; }
    public required string RequestUri { get; init; }

    /// <summary>The operation's modeled errors, service errors included.</summary>
    public required IReadOnlyList<IOperationErrorSchema> Errors { get; init; }

    /// <summary>Whether errors also carry the code their awsQuery form used.</summary>
    public required bool QueryCompatible { get; init; }

    /// <summary>The codec of a buffered input, or null for a unit or an event stream.</summary>
    public required ICodec<TInput>? InputCodec { get; init; }

    public required RpcV2EventStreamPlan<TInput>? InputStream { get; init; }

    /// <summary>The codec of a buffered output, or null for a unit or an event stream.</summary>
    public required ICodec<TOutput>? OutputCodec { get; init; }

    public required RpcV2EventStreamPlan<TOutput>? OutputStream { get; init; }

    public static RpcV2OperationPlan<TInput, TOutput> Compile(
        ServiceSchema service,
        OperationSchema<TInput, TOutput> operation,
        RpcV2Format format
    )
    {
        var inputStream = RpcV2EventStreamPlan<TInput>.TryCompile(
            operation.Input,
            format,
            isOutput: false
        );
        var outputStream = RpcV2EventStreamPlan<TOutput>.TryCompile(
            operation.Output,
            format,
            isOutput: true
        );
        return new RpcV2OperationPlan<TInput, TOutput>
        {
            Operation = operation,
            Format = format,
            RequestUri = RpcV2Wire.RequestUri(service, operation.Id),
            Errors = service.ErrorsOf(operation),
            QueryCompatible = service.HasTrait(AwsQueryCompatibleTrait),
            InputCodec =
                inputStream is not null || RpcV2Wire.IsUnit<TInput>(operation.Input)
                    ? null
                    : format.Codecs.FromSchema(
                        operation.Input,
                        new CodecFactoryOptions { MaterializeTopLevelDefaults = false }
                    ),
            InputStream = inputStream,
            OutputCodec =
                outputStream is not null || RpcV2Wire.IsUnit<TOutput>(operation.Output)
                    ? null
                    : CompileOutputCodec(operation.Output, format),
            OutputStream = outputStream,
        };
    }

    // Only a client reads an output, and it fills a required member the service left out rather
    // than failing.
    public static ICodec<TOutput> CompileOutputCodec(Schema<TOutput> schema, RpcV2Format format) =>
        format.Codecs.FromSchema(
            schema,
            new CodecFactoryOptions { ReadMode = WireReadMode.Lenient }
        );
}
