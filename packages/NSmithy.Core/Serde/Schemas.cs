using System.Numerics;

namespace NSmithy.Core.Serde;

public static class Schemas
{
    private const string PreludeNamespace = "smithy.api";

    private static readonly ShapeId SyntheticOriginalShapeId = new(
        "smithy.synthetic",
        "originalShapeId"
    );

    private const string UnitShapeId = "smithy.api#Unit";

    /// <summary>Whether a structure schema has an event-stream member.</summary>
    public static bool HasEventStreamMember(Schema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return schema.Resolved is IStructSchema structure
            && structure.Members.Any(member => member.Target.Resolved is IEventStreamSchema);
    }

    /// <summary>
    /// Whether a schema is the empty structure Smithy synthesizes for an operation input or output
    /// of <c>smithy.api#Unit</c>. Protocols treat it differently from a declared structure without
    /// members: it has no body, where the declared one has an empty body. Only its
    /// <c>smithy.synthetic#originalShapeId</c> trait, pointing back at the unit, tells them apart.
    /// </summary>
    public static bool IsSyntheticUnit(Schema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return schema.GetTrait(SyntheticOriginalShapeId)?.Value is { Kind: DocumentKind.String } id
            && id.AsString() == UnitShapeId;
    }

    public static Schema<bool> Boolean { get; } =
        new BooleanSchema(new ShapeId(PreludeNamespace, "Boolean"));

    public static Schema<sbyte> Byte { get; } =
        new ByteSchema(new ShapeId(PreludeNamespace, "Byte"));

    public static Schema<short> Short { get; } =
        new ShortSchema(new ShapeId(PreludeNamespace, "Short"));

    public static Schema<int> Integer { get; } =
        new IntegerSchema(new ShapeId(PreludeNamespace, "Integer"));

    public static Schema<long> Long { get; } =
        new LongSchema(new ShapeId(PreludeNamespace, "Long"));

    public static Schema<float> Float { get; } =
        new FloatSchema(new ShapeId(PreludeNamespace, "Float"));

    public static Schema<double> Double { get; } =
        new DoubleSchema(new ShapeId(PreludeNamespace, "Double"));

    public static Schema<BigInteger> BigInteger { get; } =
        new BigIntegerSchema(new ShapeId(PreludeNamespace, "BigInteger"));

    public static Schema<decimal> BigDecimal { get; } =
        new BigDecimalSchema(new ShapeId(PreludeNamespace, "BigDecimal"));

    public static Schema<string> String { get; } =
        new StringSchema(new ShapeId(PreludeNamespace, "String"));

    public static Schema<byte[]> Blob { get; } =
        new BlobSchema(new ShapeId(PreludeNamespace, "Blob"));

    public static Schema<Stream> StreamingBlob { get; } =
        new StreamingBlobSchema(
            new ShapeId(PreludeNamespace, "Blob"),
            [new Trait(new ShapeId(PreludeNamespace, "streaming"))]
        );

    public static Schema<DateTimeOffset> Timestamp { get; } =
        new TimestampSchema(new ShapeId(PreludeNamespace, "Timestamp"));

    /// <summary>
    /// A timestamp schema carrying traits (e.g. <c>@timestampFormat</c>) so codecs can resolve the
    /// wire format from the schema rather than a shared singleton.
    /// </summary>
    public static Schema<DateTimeOffset> TimestampWithTraits(IEnumerable<Trait>? traits) =>
        new TimestampSchema(new ShapeId(PreludeNamespace, "Timestamp"), traits);

    public static Schema<Document> Document { get; } =
        new DocumentSchema(new ShapeId(PreludeNamespace, "Document"));

    public static Schema<SmithyUnit> Unit { get; } = new UnitSchema();

    public static Schema<T> Lazy<T>(Func<Schema<T>> resolve) => new LazySchema<T>(resolve);

    public static Schema<T?> Nullable<T>(Schema<T> target)
        where T : struct => new NullableSchema<T>(target);

    public static Schema<T?> NullableReference<T>(Schema<T> target)
        where T : class => (Schema<T?>)(object)target;

    /// <summary>
    /// A value held in a type of its own that says whether it is present, such as F#'s
    /// <c>option</c>.
    /// </summary>
    public static OptionalSchema<TOptional, T> Optional<TOptional, T>(
        Schema<T> target,
        Func<TOptional, bool> isPresent,
        Func<TOptional, T> valueOf,
        Func<T, TOptional> present,
        TOptional absent
    ) => new(target, isPresent, valueOf, present, absent);

    public static EventStreamSchema<TEvent> EventStream<TEvent>(Schema<TEvent> eventSchema) =>
        new(eventSchema);

    public static StringEnumSchema<T> StringEnum<T>(
        ShapeId id,
        IEnumerable<string>? values = null,
        IEnumerable<Trait>? traits = null,
        IEnumerable<string>? internalValues = null
    )
        where T : IStringEnumValue<T> => new(id, values, traits, internalValues);

    public static IntEnumSchema<T> IntEnum<T>(
        ShapeId id,
        IEnumerable<int>? values = null,
        IEnumerable<Trait>? traits = null
    )
        where T : struct, Enum => new(id, values, traits);

    public static OperationSchema<TInput, TOutput> Operation<TInput, TOutput>(
        ShapeId id,
        Schema<TInput> input,
        Schema<TOutput> output,
        IEnumerable<Trait>? traits = null,
        bool isStreaming = false
    ) => new(id, input, output, null, traits, isStreaming);

    public static OperationSchema<TInput, TOutput> Operation<TInput, TOutput>(
        ShapeId id,
        Schema<TInput> input,
        Schema<TOutput> output,
        IEnumerable<IOperationErrorSchema>? errors,
        IEnumerable<Trait>? traits = null,
        bool isStreaming = false
    ) => new(id, input, output, errors, traits, isStreaming);

    public static OperationErrorSchema<TError> OperationError<TError>(
        ShapeId id,
        Schema<TError> schema,
        int httpStatusCode
    )
        where TError : Exception => new(id, schema, httpStatusCode);

    public static ServiceSchema Service(ShapeId id, IEnumerable<Trait>? traits = null) =>
        new(id, traits);

    public static ServiceSchema Service(
        ShapeId id,
        string version,
        IEnumerable<Trait>? traits = null,
        IEnumerable<IOperationErrorSchema>? errors = null
    ) => new(id, version, traits, errors);

    /// <summary>The members of <paramref name="source"/> for which <paramref name="include"/> holds.</summary>
    public static StructProjection<T, TBuilder> Project<T, TBuilder>(
        StructSchema<T, TBuilder> source,
        Func<MemberSchema, bool> include
    ) => new(source, include);

    /// <summary>The members of <paramref name="source"/> named in <paramref name="memberNames"/>.</summary>
    public static StructProjection<T, TBuilder> Project<T, TBuilder>(
        StructSchema<T, TBuilder> source,
        IReadOnlySet<string> memberNames
    )
    {
        ArgumentNullException.ThrowIfNull(memberNames);
        return new(source, member => memberNames.Contains(member.Name));
    }

    /// <summary>
    /// Compiles the function that names the case a union value holds, e.g. for an event stream's
    /// <c>:event-type</c>.
    /// </summary>
    public static Func<TUnion, string> CompileCaseName<TUnion>(UnionSchema<TUnion> schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var names = schema.Cases.Select(@case => @case.Name).ToArray();
        return value => names[schema.CaseOf(value)];
    }
}
