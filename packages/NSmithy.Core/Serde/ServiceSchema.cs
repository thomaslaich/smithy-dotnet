using NSmithy.Core.Validation;

namespace NSmithy.Core.Serde;

/// <summary>
/// Runtime schema for a service shape. Unlike <see cref="OperationSchema{TInput, TOutput}"/> this
/// is deliberately service-scoped: it carries the service's shape id (so protocols can derive
/// service-named wire artifacts such as the rpcv2Cbor request path), its service-level traits, and
/// the errors every operation of the service can raise. Operations remain service-agnostic and
/// never reference a service; a protocol applied to a service combines the two with
/// <see cref="ErrorsOf"/>.
/// </summary>
public sealed class ServiceSchema
{
    internal ServiceSchema(ShapeId id, IEnumerable<Trait>? traits = null)
        : this(id, string.Empty, traits) { }

    internal ServiceSchema(
        ShapeId id,
        string version,
        IEnumerable<Trait>? traits = null,
        IEnumerable<IOperationErrorSchema>? errors = null
    )
    {
        Id = id;
        Version = version ?? throw new ArgumentNullException(nameof(version));
        Traits = Trait.Index(traits);
        Errors = errors?.ToArray() ?? [];
    }

    public ShapeId Id { get; }

    /// <summary>
    /// The service's Smithy <c>version</c>. Protocols such as AWS Query and EC2 Query serialize
    /// this value in every request. Manually constructed schemas that use the compatibility
    /// overload expose an empty version.
    /// </summary>
    public string Version { get; }

    /// <summary>The errors every operation of the service can raise.</summary>
    public IReadOnlyList<IOperationErrorSchema> Errors { get; }

    public IReadOnlyDictionary<ShapeId, Trait> Traits { get; }

    public Trait? GetTrait(ShapeId id) => Traits.TryGetValue(id, out var trait) ? trait : null;

    public bool HasTrait(ShapeId id) => Traits.ContainsKey(id);

    /// <summary>
    /// The errors <paramref name="operation"/> can raise in this service: its own and the
    /// service's. An error it declares itself keeps its registration. Protocols fall back to the
    /// first error whose status matches a response and then to the first error, so the list is
    /// sorted by shape id with the validation error last, as generated operation schemas have it.
    /// </summary>
    public IReadOnlyList<IOperationErrorSchema> ErrorsOf(IOperationSchema operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (Errors.Count == 0)
        {
            return operation.Errors;
        }

        return
        [
            .. operation
                .Errors.Concat(
                    Errors.Where(error => operation.Errors.All(own => own.Id != error.Id))
                )
                .OrderBy(error => error.Id == ValidationExceptionSchema.Id)
                .ThenBy(error => error.Id.ToString(), StringComparer.Ordinal),
        ];
    }
}
