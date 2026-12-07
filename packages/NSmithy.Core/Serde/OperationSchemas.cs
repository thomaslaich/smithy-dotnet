using NSmithy.Core.Validation;

namespace NSmithy.Core.Serde;

public interface IOperationSchema
{
    ShapeId Id { get; }

    ShapeKind Kind { get; }

    Schema Input { get; }

    Schema Output { get; }

    /// <summary>Whether the operation has a streaming input or output.</summary>
    bool IsStreaming { get; }

    IReadOnlyList<IOperationErrorSchema> Errors { get; }

    IReadOnlyDictionary<ShapeId, Trait> Traits { get; }

    Trait? GetTrait(ShapeId id);

    bool HasTrait(ShapeId id);

    /// <summary>Dispatches to <paramref name="visitor"/> with the input and output types in scope.</summary>
    TResult Accept<TResult>(IOperationSchemaVisitor<TResult> visitor);
}

/// <summary>
/// Recovers the input and output types hidden by <see cref="IOperationSchema"/> without reflection
/// or the runtime binder.
/// </summary>
public interface IOperationSchemaVisitor<out TResult>
{
    TResult Visit<TInput, TOutput>(OperationSchema<TInput, TOutput> schema);
}

public interface IOperationErrorSchema
{
    ShapeId Id { get; }

    Schema UntypedSchema { get; }

    int HttpStatusCode { get; }

    TResult Accept<TResult>(IOperationErrorSchemaVisitor<TResult> visitor);
}

/// <summary>Recovers a modeled error's exception type without runtime binder dispatch.</summary>
public interface IOperationErrorSchemaVisitor<out TResult>
{
    TResult Visit<TError>(OperationErrorSchema<TError> schema)
        where TError : Exception;
}

public sealed class OperationSchema<TInput, TOutput> : IOperationSchema
{
    internal OperationSchema(
        ShapeId id,
        Schema<TInput> input,
        Schema<TOutput> output,
        IEnumerable<IOperationErrorSchema>? errors = null,
        IEnumerable<Trait>? traits = null,
        bool isStreaming = false
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        Id = id;
        Input = input;
        Output = output;
        Errors = WithImplicitValidationError(errors);
        Traits = Trait.Index(traits);
        IsStreaming = isStreaming;
    }

    public ShapeId Id { get; }

    public ShapeKind Kind => ShapeKind.Operation;

    public Schema<TInput> Input { get; }

    public Schema<TOutput> Output { get; }

    Schema IOperationSchema.Input => Input;

    Schema IOperationSchema.Output => Output;

    public bool IsStreaming { get; }

    public TResult Accept<TResult>(IOperationSchemaVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public IReadOnlyList<IOperationErrorSchema> Errors { get; }

    public IReadOnlyDictionary<ShapeId, Trait> Traits { get; }

    public Trait? GetTrait(ShapeId id) => Traits.TryGetValue(id, out var trait) ? trait : null;

    public bool HasTrait(ShapeId id) => Traits.ContainsKey(id);

    // Every operation implicitly carries smithy.framework#ValidationException: the server runtime
    // returns it when input validation fails, and clients must be able to deserialize it. A model
    // that declares the error itself keeps its own registration.
    private static IOperationErrorSchema[] WithImplicitValidationError(
        IEnumerable<IOperationErrorSchema>? errors
    )
    {
        IOperationErrorSchema[] modeled = errors?.ToArray() ?? [];
        return modeled.Any(error => error.Id == ValidationExceptionSchema.Id)
            ? modeled
            : [.. modeled, ValidationExceptionSchema.OperationError];
    }
}

public sealed class OperationErrorSchema<TError>(
    ShapeId id,
    Schema<TError> schema,
    int httpStatusCode
) : IOperationErrorSchema
    where TError : Exception
{
    public ShapeId Id { get; } = id;

    public Schema<TError> Schema { get; } =
        schema ?? throw new ArgumentNullException(nameof(schema));

    public Schema UntypedSchema => Schema;

    public int HttpStatusCode { get; } = httpStatusCode;

    public TResult Accept<TResult>(IOperationErrorSchemaVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }
}
