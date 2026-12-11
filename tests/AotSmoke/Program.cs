using NSmithy.Client;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.Rest;
using NSmithy.Protocols.RestJson;
using NSmithy.Server;
using NSmithy.Server.Mcp;

var inputSchema = new AotInputSchema();
var operation = Schemas.Operation(
    new ShapeId("example", "UpdateUser"),
    inputSchema,
    Schemas.Unit,
    traits: [RestTraits.HttpTrait("PUT", "/users/{userId}")]
);
var service = new RestJson1Protocol().ForService(
    Schemas.Service(new ShapeId("example", "Service"))
);
var clientProtocol = service.ForClientOperation(operation);
var serverProtocol = service.ForServerOperation(operation);
var expected = new AotInput("ada lovelace", "token-123", 25, "Ada");

var request = clientProtocol.SerializeRequest(expected);
var actual = await serverProtocol.DeserializeRequestAsync(request);

if (actual != expected)
{
    throw new InvalidOperationException($"REST/JSON NativeAOT round trip failed: {actual}");
}

// Exercise endpoint resolution with operation metadata through the native client runtime.
var endpointTransport = new AotEndpointTransport();
using var environment = SmithyHttpClientEnvironment.FromRuntime(
    Schemas.Service(new ShapeId("example", "Service")),
    new SmithyClientRuntime(endpointTransport, endpointResolver: new AotEndpointResolver()),
    new SmithyClientConfig(),
    static () => new RestJson1Protocol()
);
await environment.Runtime.InvokeAsync(environment.Bind(operation), expected);
if (endpointTransport.RequestUri != "https://aot.example/base/users/ada%20lovelace")
{
    throw new InvalidOperationException("NativeAOT endpoint resolution failed.");
}

var mcpTools = SmithyMcpTools.Create(
    new ServiceOperationCatalog(
        Schemas.Service(new ShapeId("example", "Service")),
        ServerOperation.Create(
            operation,
            static _ =>
                static (AotInput _, CancellationToken _) => Task.FromResult(SmithyUnit.Value)
        )
    ),
    new AotMcpMetadata(
        new OperationJsonSchemas(
            """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","properties":{"userId":{"type":"string"},"requestToken":{"type":"string"},"pageSize":{"type":"integer"},"displayName":{"type":"string"}},"required":["userId","pageSize","displayName"],"additionalProperties":false}
            """,
            """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","properties":{},"additionalProperties":false}
            """
        )
    )
);
var mcpTool = mcpTools.Single().ProtocolTool;
if (mcpTool.Name != "UpdateUser" || mcpTool.InputSchema.GetProperty("type").GetString() != "object")
{
    throw new InvalidOperationException("MCP NativeAOT tool projection failed.");
}

var mcpPrompt = SmithyMcpPrompts
    .Create([
        new ServicePromptDefinition(
            "update_user",
            "Update one user",
            "Use UpdateUser for {{userId}}.",
            arguments: [new ServicePromptArgumentDefinition("userId", null, true)]
        ),
    ])
    .Single()
    .ProtocolPrompt;
if (mcpPrompt.Name != "update_user" || mcpPrompt.Arguments?.Single().Name != "userId")
{
    throw new InvalidOperationException("MCP NativeAOT prompt projection failed.");
}

internal sealed class AotMcpMetadata(OperationJsonSchemas schemas) : ISmithyMcpMetadata
{
    public IReadOnlyList<ServicePromptDefinition> Prompts => [];

    public OperationJsonSchemas? GetJsonSchemas(ShapeId operation) => schemas;
}

internal sealed record AotInput(
    string UserId,
    string? RequestToken,
    int PageSize,
    string DisplayName
);

internal sealed class AotInputBuilder : StructBuilder
{
    public string? UserId { get; set; }

    public string? RequestToken { get; set; }

    public int PageSize { get; set; }

    public string? DisplayName { get; set; }
}

internal sealed class AotInputSchema()
    : StructSchema<AotInput, AotInputBuilder>(
        new ShapeId("example", "AotInput"),
        [
            new("userId", Schemas.String, isRequired: true, [RestTraits.HttpLabelTrait]),
            new(
                "requestToken",
                Schemas.String,
                traits: [RestTraits.HttpHeaderTrait("X-Request-Token")]
            ),
            new(
                "pageSize",
                Schemas.Integer,
                isRequired: true,
                [RestTraits.HttpQueryTrait("pageSize")]
            ),
            new("displayName", Schemas.String, isRequired: true),
        ]
    )
{
    private static readonly Schema<string?> OptionalString = Schemas.NullableReference(
        Schemas.String
    );

    public override AotInputBuilder CreateTypedBuilder() => new();

    public override AotInput Build(AotInputBuilder builder) =>
        new(builder.UserId!, builder.RequestToken, builder.PageSize, builder.DisplayName!);

    public override void SerializeMembers<TSerializer>(AotInput value, ref TSerializer serializer)
    {
        Schemas.String.Write(0, value.UserId, ref serializer);
        OptionalString.Write(1, value.RequestToken, ref serializer);
        Schemas.Integer.Write(2, value.PageSize, ref serializer);
        Schemas.String.Write(3, value.DisplayName, ref serializer);
    }

    protected override void DeserializeMember<TDeserializer>(
        AotInputBuilder builder,
        int index,
        ref TDeserializer deserializer
    )
    {
        switch (index)
        {
            case 0:
                builder.UserId = Schemas.String.Read(ref deserializer);
                break;
            case 1:
                builder.RequestToken = OptionalString.Read(ref deserializer);
                break;
            case 2:
                builder.PageSize = Schemas.Integer.Read(ref deserializer);
                break;
            case 3:
                builder.DisplayName = Schemas.String.Read(ref deserializer);
                break;
        }
    }
}

internal sealed class AotEndpointResolver : IEndpointResolver
{
    public ValueTask<SmithyEndpoint> ResolveEndpointAsync(
        SmithyEndpointParameters parameters,
        CancellationToken cancellationToken = default
    )
    {
        if (
            parameters.Operation?.Input is not IStructSchema schema
            || schema.GetMember("userId") is null
            || parameters.Input is not AotInput
        )
        {
            throw new InvalidOperationException(
                "NativeAOT endpoint operation metadata is missing."
            );
        }
        var endpoint = new SmithyEndpoint(new Uri("https://aot.example"));
        return ValueTask.FromResult(endpoint with { Uri = new Uri("https://aot.example/base") });
    }
}

internal sealed class AotEndpointTransport : IHttpTransport
{
    public string? RequestUri { get; private set; }

    public Task<SmithyHttpClientResponse> SendAsync(
        SmithyHttpRequest request,
        SmithyHttpClientResponseMode responseMode,
        CancellationToken cancellationToken = default
    )
    {
        RequestUri = request.RequestUri.Split('?')[0];
        return Task.FromResult(
            new SmithyHttpClientResponse(
                System.Net.HttpStatusCode.OK,
                "OK",
                "{}"u8.ToArray(),
                new Dictionary<string, IReadOnlyList<string>>(),
                new Dictionary<string, IReadOnlyList<string>>()
            )
        );
    }
}
