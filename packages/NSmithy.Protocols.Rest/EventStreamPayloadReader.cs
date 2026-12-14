using System.Runtime.CompilerServices;
using NSmithy.Core.Serde;
using NSmithy.EventStream;

namespace NSmithy.Protocols.Rest;

/// <summary>Reads an event-stream <c>@httpPayload</c> as the events it frames.</summary>
internal static class EventStreamPayloadReader
{
    public static async IAsyncEnumerable<TEvent> ReadAsync<TEvent>(
        Stream stream,
        ICodec<TEvent> codec,
        string payloadContentType,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await using (stream.ConfigureAwait(false))
        {
            await foreach (
                var message in EventStreamMessageReader
                    .ReadAllAsync(stream, cancellationToken)
                    .WithCancellation(cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                var value = codec.Deserialize(
                    EventStreamEvents.ReadPayload(message, payloadContentType)
                );
                if (value is not null)
                {
                    yield return value;
                }
            }
        }
    }
}
