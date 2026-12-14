using NSmithy.Core.Serde;
using NSmithy.Core.Validation;
using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// REST <see cref="IServiceProtocol"/> shared by restJson1, simpleRestJson and restXml, which differ
/// only in their <see cref="RestDialect"/>. Each operation side compiles its own
/// <see cref="RestOperationPlan{TInput, TOutput, TInputBuilder, TOutputBuilder}"/> with its own read
/// mode, and only what that side uses. Unlike rpcv2Cbor, REST's per-operation path is authored
/// <c>@http</c> data on the operation schema, so the service schema only contributes its errors and
/// what the body format reads from it.
/// </summary>
public sealed class RestServiceProtocol(ServiceSchema service, RestDialect dialect)
    : IServiceProtocol
{
    private readonly IRestBodyCodecFactory clientCodecs = dialect.BodyFormat(
        service,
        WireReadMode.Lenient
    );

    private readonly IRestBodyCodecFactory serverCodecs = dialect.BodyFormat(
        service,
        WireReadMode.Strict
    );

    public IClientOperationProtocol<TInput, TOutput> ForClientOperation<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation
    ) =>
        RestOperationPlan.Compile(
            operation,
            clientCodecs,
            dialect.WritesStringPayloadsAsText,
            new ClientSide<TInput, TOutput>(
                ModeledErrorDeserializer.Compile(
                    service.ErrorsOf(operation),
                    new RestErrorReader(clientCodecs, dialect.WritesStringPayloadsAsText),
                    dialect.ReadErrorType,
                    ModeledErrorPolicy.DiscriminatorOrHttpStatus
                ),
                SmithyRequestModifiers.Compile(operation)
            )
        );

    public IServerOperationProtocol<TInput, TOutput> ForServerOperation<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation
    )
    {
        ArgumentNullException.ThrowIfNull(operation);

        // A dialect with no error type header writes no modeled errors; with none compiled, such
        // exceptions propagate (surfaced as a 500 by the host).
        var errorWriter = dialect.ErrorTypeHeader is { } errorTypeHeader
            ? new RestErrorWriter(serverCodecs, dialect.WritesStringPayloadsAsText, errorTypeHeader)
            : null;
        return RestOperationPlan.Compile(
            operation,
            serverCodecs,
            dialect.WritesStringPayloadsAsText,
            new ServerSide<TInput, TOutput>(
                errorWriter is null
                    ? ModeledErrorSerializer.None
                    : ModeledErrorSerializer.Compile(service.ErrorsOf(operation), errorWriter),
                // One shape serves every malformed-request kind, differing only in shape id and
                // status code, so a single compiled writer covers them all. Compiled eagerly with
                // the rest of the operation: this is the validation-failure path, which for many
                // services is ordinary traffic.
                errorWriter?.CompileSerializer(MalformedRequestSchema.Schema),
                SmithyValidator.FromSchema(operation.Input),
                dialect.RequiresRequestContentType
            )
        );
    }

    /// <summary>One route per operation, from its <c>@http</c> method and URI.</summary>
    public ServerRouting GetServerRouting(IReadOnlyList<IOperationSchema> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        return new ServerRouting.ByRoute([.. operations.Select(Route)]);
    }

    private static ServerRoute Route(IOperationSchema operation)
    {
        var http =
            operation.GetTrait(RestTraits.Http)?.Value.AsObject()
            ?? throw new InvalidOperationException(
                $"Operation '{operation.Id}' is missing the @http trait."
            );
        var uri = http["uri"].AsString();
        var queryStart = uri.IndexOf('?', StringComparison.Ordinal);
        var path = queryStart >= 0 ? uri[..queryStart] : uri;
        var requiredQuery = new List<KeyValuePair<string, string?>>();
        if (queryStart >= 0)
        {
            foreach (
                var parameter in uri[(queryStart + 1)..]
                    .Split('&', StringSplitOptions.RemoveEmptyEntries)
            )
            {
                var equals = parameter.IndexOf('=', StringComparison.Ordinal);
                requiredQuery.Add(
                    equals >= 0
                        ? new(parameter[..equals], parameter[(equals + 1)..])
                        : new(parameter, null)
                );
            }
        }
        return new ServerRoute(operation.Id, http["method"].AsString(), path, requiredQuery);
    }

    private sealed class ClientSide<TInput, TOutput>(
        ModeledErrorDeserializer errors,
        Action<SmithyHttpRequest>? requestTransform
    ) : IRestOperationPlanVisitor<TInput, TOutput, IClientOperationProtocol<TInput, TOutput>>
    {
        public IClientOperationProtocol<TInput, TOutput> Visit<TInputBuilder, TOutputBuilder>(
            RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder> plan
        ) =>
            new RestClientOperation<TInput, TOutput, TInputBuilder, TOutputBuilder>(
                plan,
                errors,
                requestTransform
            );
    }

    private sealed class ServerSide<TInput, TOutput>(
        ModeledErrorSerializer errors,
        RestErrorSerializer<MalformedRequestException>? malformedRequestSerializer,
        ISmithyValidator<TInput>? inputValidator,
        bool requiresRequestContentType
    ) : IRestOperationPlanVisitor<TInput, TOutput, IServerOperationProtocol<TInput, TOutput>>
    {
        public IServerOperationProtocol<TInput, TOutput> Visit<TInputBuilder, TOutputBuilder>(
            RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder> plan
        ) =>
            new RestServerOperation<TInput, TOutput, TInputBuilder, TOutputBuilder>(
                plan,
                errors,
                malformedRequestSerializer,
                inputValidator,
                requiresRequestContentType
            );
    }
}
