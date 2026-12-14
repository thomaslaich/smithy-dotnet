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
public sealed class RestServiceProtocol : IServiceProtocol
{
    private readonly ServiceSchema service;
    private readonly RestDialect dialect;

    // Each side's format is built by its first operation and shared by the rest, so a client never
    // builds the server's codecs, nor a server the client's. A race only builds one twice.
    private RestBodyFormat? clientFormat;
    private RestBodyFormat? serverFormat;

    public RestServiceProtocol(ServiceSchema service, RestDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(dialect);
        this.service = service;
        this.dialect = dialect;
    }

    private RestBodyFormat ClientFormat =>
        clientFormat ??= new(dialect, dialect.BodyFormat(service, WireReadMode.Lenient));

    private RestBodyFormat ServerFormat =>
        serverFormat ??= new(dialect, dialect.BodyFormat(service, WireReadMode.Strict));

    public IClientOperationProtocol<TInput, TOutput> ForClientOperation<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation
    )
    {
        ArgumentNullException.ThrowIfNull(operation);

        var format = ClientFormat;
        return RestOperationPlan.Compile(
            operation,
            format,
            new ClientSide<TInput, TOutput>(
                ModeledErrorDeserializer.Compile(
                    service.ErrorsOf(operation),
                    new RestErrorReader(format),
                    dialect.ReadErrorType,
                    ModeledErrorPolicy.DiscriminatorOrHttpStatus
                ),
                SmithyRequestModifiers.Compile(operation)
            )
        );
    }

    public IServerOperationProtocol<TInput, TOutput> ForServerOperation<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation
    )
    {
        ArgumentNullException.ThrowIfNull(operation);

        // A dialect with no error type header writes no modeled errors; with none compiled, such
        // exceptions propagate (surfaced as a 500 by the host).
        var format = ServerFormat;
        var errorWriter = dialect.ErrorTypeHeader is { } errorTypeHeader
            ? new RestErrorWriter(format, errorTypeHeader)
            : null;
        return RestOperationPlan.Compile(
            operation,
            format,
            new ServerSide<TInput, TOutput>(
                format,
                errorWriter is null
                    ? ModeledErrorSerializer.None
                    : ModeledErrorSerializer.Compile(service.ErrorsOf(operation), errorWriter),
                // One shape serves every malformed-request kind, differing only in shape id and
                // status code, so a single compiled writer covers them all. Compiled eagerly with
                // the rest of the operation: this is the validation-failure path, which for many
                // services is ordinary traffic.
                errorWriter?.CompileSerializer(MalformedRequestSchema.Schema),
                SmithyValidator.FromSchema(operation.Input)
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
        RestBodyFormat format,
        ModeledErrorSerializer errors,
        RestErrorSerializer<MalformedRequestException>? malformedRequestSerializer,
        ISmithyValidator<TInput>? inputValidator
    ) : IRestOperationPlanVisitor<TInput, TOutput, IServerOperationProtocol<TInput, TOutput>>
    {
        public IServerOperationProtocol<TInput, TOutput> Visit<TInputBuilder, TOutputBuilder>(
            RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder> plan
        ) =>
            new RestServerOperation<TInput, TOutput, TInputBuilder, TOutputBuilder>(
                plan,
                format,
                errors,
                malformedRequestSerializer,
                inputValidator
            );
    }
}
