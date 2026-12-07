namespace NSmithy.Core.Serde;

public interface IEventStreamSchema
{
    Schema EventSchema { get; }

    /// <summary>Dispatches to <paramref name="visitor"/> with the event type in scope.</summary>
    TResult Accept<TResult>(IEventStreamSchemaVisitor<TResult> visitor);
}

/// <summary>
/// Recovers the event type hidden by <see cref="IEventStreamSchema"/> without reflection or the
/// runtime binder.
/// </summary>
public interface IEventStreamSchemaVisitor<out TResult>
{
    TResult Visit<TEvent>(EventStreamSchema<TEvent> schema);
}

public sealed class EventStreamSchema<TEvent> : Schema<IAsyncEnumerable<TEvent>>, IEventStreamSchema
{
    internal EventStreamSchema(Schema<TEvent> eventSchema)
        : base(eventSchema.Id, eventSchema.Kind, eventSchema.Traits.Values)
    {
        ArgumentNullException.ThrowIfNull(eventSchema);
        TypedEventSchema = eventSchema;
    }

    public Schema<TEvent> TypedEventSchema { get; }

    public Schema EventSchema => TypedEventSchema;

    public TResult Accept<TResult>(IEventStreamSchemaVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public override void Write<TSerializer>(
        int member,
        IAsyncEnumerable<TEvent> value,
        ref TSerializer serializer
    )
    {
        if (value is null)
        {
            serializer.WriteNull(member);
        }
        else
        {
            serializer.WriteEventStream(member, value, TypedEventSchema);
        }
    }

    public override IAsyncEnumerable<TEvent> Read<TDeserializer>(ref TDeserializer deserializer) =>
        deserializer.ReadEventStream(TypedEventSchema);
}
