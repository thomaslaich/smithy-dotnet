using System.Runtime.CompilerServices;
using NSmithy.Core.Serde;
using NSmithy.EventStream;

namespace NSmithy.Protocols.RpcV2;

/// <summary>
/// An event-stream shape as RPC v2 frames it: the members other than the events travel in an
/// initial message ahead of them. One side writes it and the other reads it.
/// </summary>
internal abstract class RpcV2EventStreamPlan<TShape>
{
    /// <summary>Compiles the plan, or returns null when the shape has no event stream.</summary>
    public static RpcV2EventStreamPlan<TShape>? TryCompile(
        Schema<TShape> schema,
        RpcV2Format format,
        bool isOutput
    ) =>
        EventStreamBinding.TryBind(schema, new Compiler(format, isOutput), out var plan)
            ? plan
            : null;

    /// <summary>Compiles what only the writing side needs: the name of each event's case.</summary>
    public abstract Func<
        TShape,
        CancellationToken,
        IAsyncEnumerable<ReadOnlyMemory<byte>>
    > CompileWriter();

    public abstract ValueTask<TShape> ReadAsync(
        Stream body,
        bool disposeBody,
        CancellationToken cancellationToken
    );

    private sealed class Compiler(RpcV2Format format, bool isOutput)
        : IEventStreamBindingVisitor<TShape, RpcV2EventStreamPlan<TShape>>
    {
        public RpcV2EventStreamPlan<TShape> Visit<TBuilder, TEvent>(
            EventStreamBinding<TShape, TBuilder, TEvent> binding
        ) => new RpcV2EventStreamPlan<TShape, TBuilder, TEvent>(binding, format, isOutput);
    }
}

/// <inheritdoc />
internal sealed class RpcV2EventStreamPlan<TShape, TBuilder, TEvent>(
    EventStreamBinding<TShape, TBuilder, TEvent> stream,
    RpcV2Format format,
    bool isOutput
) : RpcV2EventStreamPlan<TShape>
{
    private readonly UnionSchema<TEvent> eventSchema =
        stream.EventSchema.Resolved as UnionSchema<TEvent>
        ?? throw new InvalidOperationException(
            $"{format.ProtocolName} event streams must target a union schema."
        );

    private readonly ICodec<TEvent> eventCodec = format.Codecs.FromSchema(stream.EventSchema);

    private readonly string initialEventType = isOutput
        ? RpcV2Wire.InitialResponseEventType
        : RpcV2Wire.InitialRequestEventType;

    // Only a client reads an output, and it fills a required member the service left out rather
    // than failing.
    private readonly WireReadMode readMode = isOutput ? WireReadMode.Lenient : WireReadMode.Strict;

    // A request does not materialize top-level defaults.
    private readonly IProjectionCodec<TShape, TBuilder> initialCodec = format.Codecs.FromProjection(
        stream.InitialMembers,
        new CodecFactoryOptions
        {
            MaterializeTopLevelDefaults = isOutput,
            ReadMode = isOutput ? WireReadMode.Lenient : WireReadMode.Strict,
        }
    );

    public override Func<
        TShape,
        CancellationToken,
        IAsyncEnumerable<ReadOnlyMemory<byte>>
    > CompileWriter()
    {
        var eventTypeOf = Schemas.CompileCaseName(eventSchema);
        return (shape, cancellationToken) => FrameAsync(shape, eventTypeOf, cancellationToken);
    }

    public override async ValueTask<TShape> ReadAsync(
        Stream body,
        bool disposeBody,
        CancellationToken cancellationToken
    )
    {
        var enumerator = EventStreamMessageReader
            .ReadAllAsync(body, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        EventStreamMessage? firstEvent = null;
        var initialPayload = ReadOnlyMemory<byte>.Empty;
        var ownsEnumerator = true;

        try
        {
            if (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                var first = enumerator.Current;
                EventStreamEvents.EnsureEvent(first);
                var eventType = first.StringHeader(EventStreamHeaders.EventType);
                if (string.Equals(eventType, initialEventType, StringComparison.Ordinal))
                {
                    initialPayload = EventStreamEvents.ReadPayload(first, format.ContentType);
                }
                else
                {
                    firstEvent = first;
                }
            }

            var shape = Build(
                initialPayload,
                ReadRemainingEventsAsync(
                    firstEvent,
                    enumerator,
                    body,
                    disposeBody,
                    eventCodec,
                    format.ContentType,
                    cancellationToken
                )
            );
            ownsEnumerator = false;
            return shape;
        }
        finally
        {
            if (ownsEnumerator)
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
                if (disposeBody)
                {
                    await body.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        static async IAsyncEnumerable<TEvent> ReadRemainingEventsAsync(
            EventStreamMessage? first,
            IAsyncEnumerator<EventStreamMessage> enumerator,
            Stream body,
            bool disposeBody,
            ICodec<TEvent> eventCodec,
            string payloadContentType,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            await using (enumerator.ConfigureAwait(false))
            {
                try
                {
                    if (first is not null)
                    {
                        var firstValue = DeserializeEventMessage(
                            eventCodec,
                            first,
                            payloadContentType
                        );
                        if (firstValue is not null)
                        {
                            yield return firstValue;
                        }
                    }

                    while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        var value = DeserializeEventMessage(
                            eventCodec,
                            enumerator.Current,
                            payloadContentType
                        );
                        if (value is not null)
                        {
                            yield return value;
                        }
                    }
                }
                finally
                {
                    if (disposeBody)
                    {
                        await body.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }
    }

    private TShape Build(ReadOnlyMemory<byte> initialPayload, IAsyncEnumerable<TEvent> events) =>
        stream.Build(
            events,
            initialPayload.Length > 0
                ? builder => initialCodec.ReadInto(initialPayload, builder)
                : null,
            readMode
        );

    private async IAsyncEnumerable<ReadOnlyMemory<byte>> FrameAsync(
        TShape shape,
        Func<TEvent, string> eventTypeOf,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        if (stream.HasInitialMembers)
        {
            yield return EventStreamEvents
                .Create(initialEventType, initialCodec.Serialize(shape), format.ContentType)
                .Encode();
        }

        await foreach (
            var chunk in EventStreamEvents
                .EncodeAsync(
                    stream.GetEvents(shape),
                    eventTypeOf,
                    eventCodec.Serialize,
                    format.ContentType,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            yield return chunk;
        }
    }

    private static TEvent? DeserializeEventMessage(
        ICodec<TEvent> codec,
        EventStreamMessage message,
        string payloadContentType
    ) => codec.Deserialize(EventStreamEvents.ReadPayload(message, payloadContentType));
}
