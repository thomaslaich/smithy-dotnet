using System.Runtime.CompilerServices;
using NSmithy.Codecs.Proto;
using NSmithy.Core.Serde;

namespace NSmithy.Protocols.Grpc;

/// <summary>
/// An event-stream shape as gRPC frames it: one message per event. Both sides write one the same
/// way. Reading differs, because only a client's ends in a status trailer, so the reading side
/// compiles its own reader through <see cref="Accept{TResult}"/>.
/// </summary>
internal abstract class GrpcEventStreamPlan<TShape>
{
    /// <summary>Compiles the plan, or returns null when the shape has no event stream.</summary>
    public static GrpcEventStreamPlan<TShape>? TryCompile(
        Schema<TShape> schema,
        CodecFactoryOptions? options
    ) => EventStreamBinding.TryBind(schema, new Compiler(options), out var plan) ? plan : null;

    public abstract IAsyncEnumerable<ReadOnlyMemory<byte>> Write(
        TShape shape,
        CancellationToken cancellationToken
    );

    public abstract TResult Accept<TResult>(IGrpcEventStreamVisitor<TShape, TResult> visitor);

    private sealed class Compiler(CodecFactoryOptions? options)
        : IEventStreamBindingVisitor<TShape, GrpcEventStreamPlan<TShape>>
    {
        public GrpcEventStreamPlan<TShape> Visit<TBuilder, TEvent>(
            EventStreamBinding<TShape, TBuilder, TEvent> binding
        )
        {
            if (binding.HasInitialMembers)
            {
                throw new NotSupportedException(
                    "gRPC event streaming with non-streaming initial members is not supported."
                );
            }

            return new GrpcEventStreamPlan<TShape, TBuilder, TEvent>(
                binding,
                ProtoCodecFactory.Default.FromSchema(binding.EventSchema, options)
            );
        }
    }
}

/// <summary>Receives an event stream's binding and codec with its event type in scope.</summary>
internal interface IGrpcEventStreamVisitor<TShape, out TResult>
{
    TResult Visit<TBuilder, TEvent>(
        EventStreamBinding<TShape, TBuilder, TEvent> binding,
        ICodec<TEvent> codec
    );
}

/// <inheritdoc />
internal sealed class GrpcEventStreamPlan<TShape, TBuilder, TEvent>(
    EventStreamBinding<TShape, TBuilder, TEvent> binding,
    ICodec<TEvent> codec
) : GrpcEventStreamPlan<TShape>
{
    public override IAsyncEnumerable<ReadOnlyMemory<byte>> Write(
        TShape shape,
        CancellationToken cancellationToken
    ) => FrameEventsAsync(binding.GetEvents(shape), codec, cancellationToken);

    public override TResult Accept<TResult>(IGrpcEventStreamVisitor<TShape, TResult> visitor) =>
        visitor.Visit(binding, codec);

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> FrameEventsAsync(
        IAsyncEnumerable<TEvent> events,
        ICodec<TEvent> codec,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await foreach (
            var value in events.WithCancellation(cancellationToken).ConfigureAwait(false)
        )
        {
            yield return GrpcMessageFraming.Frame(codec.Serialize(value));
        }
    }
}
