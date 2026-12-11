using System.Buffers;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSmithy.Codecs.Json;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Core.Validation;
using NSmithy.Server;

namespace NSmithy.Server.Mcp;

/// <summary>Creates MCP tools from a generated service operation catalog.</summary>
public static class SmithyMcpTools
{
    /// <summary>
    /// Creates one tool for each unary operation in <paramref name="catalog"/>, described by the
    /// JSON Schemas in <paramref name="metadata"/>. Operations with a streaming input or output are
    /// omitted because MCP tool calls have unary JSON arguments and results.
    /// </summary>
    public static IReadOnlyList<McpServerTool> Create(
        ServiceOperationCatalog catalog,
        ISmithyMcpMetadata metadata
    )
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(metadata);
        List<McpServerTool> tools = [];
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in catalog.Operations)
        {
            SmithyMcpTool tool;
            try
            {
                tool = new SmithyMcpTool(catalog, operation, metadata);
            }
            catch (McpStreamingNotSupportedException)
            {
                continue;
            }

            if (!names.Add(tool.ProtocolTool.Name))
            {
                throw new InvalidOperationException(
                    $"Service '{catalog.Schema.Id}' contains more than one operation that maps to "
                        + $"MCP tool name '{tool.ProtocolTool.Name}'."
                );
            }

            tools.Add(tool);
        }

        return new ReadOnlyCollection<McpServerTool>(tools);
    }
}

internal sealed class SmithyMcpTool : McpServerTool
{
    private static readonly ShapeId IdempotentTrait = ShapeId.Parse("smithy.api#idempotent");
    private static readonly ShapeId ReadonlyTrait = ShapeId.Parse("smithy.api#readonly");

    private readonly ServiceOperationCatalog catalog;
    private readonly ServerOperation operation;
    private readonly IBoxedJsonCodec inputCodec;
    private readonly IBoxedJsonCodec outputCodec;

    public SmithyMcpTool(
        ServiceOperationCatalog catalog,
        ServerOperation operation,
        ISmithyMcpMetadata metadata
    )
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.operation = operation ?? throw new ArgumentNullException(nameof(operation));
        var schema = operation.Schema;
        if (schema.IsStreaming)
        {
            throw new McpStreamingNotSupportedException(schema.Id);
        }

        var jsonSchemas =
            metadata.GetJsonSchemas(schema.Id)
            ?? throw new InvalidOperationException(
                $"Operation '{schema.Id}' does not contain generated JSON Schema metadata."
            );
        var inputSchema = ParseSchema(jsonSchemas.Input, schema.Id, requireObject: true);
        var outputSchema = ParseSchema(jsonSchemas.Output, schema.Id, requireObject: false);
        (inputCodec, outputCodec) = schema.Accept(BoxedJsonCodec.Compiler.Instance);

        var readOnly = schema.HasTrait(ReadonlyTrait);
        ProtocolTool = new Tool
        {
            Name = schema.Id.Name,
            Description = jsonSchemas.Description,
            InputSchema = inputSchema,
            OutputSchema = outputSchema,
            Annotations = new ToolAnnotations
            {
                ReadOnlyHint = readOnly,
                DestructiveHint = readOnly ? false : null,
                IdempotentHint = schema.HasTrait(IdempotentTrait),
            },
        };
    }

    public override Tool ProtocolTool { get; }

    public override IReadOnlyList<object> Metadata { get; } = [];

    private static JsonElement ParseSchema(string json, ShapeId operationId, bool requireObject)
    {
        using var document = JsonDocument.Parse(json);
        var schema = document.RootElement;
        if (
            requireObject
            && (!schema.TryGetProperty("type", out var type) || type.GetString() != "object")
        )
        {
            throw new NotSupportedException(
                $"MCP tool input for operation '{operationId}' must be a JSON object schema."
            );
        }

        return schema.Clone();
    }

    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        // The MCP SDK records the request's span; the call is described there, as on ASP.NET Core's.
        var startTimestamp = Stopwatch.GetTimestamp();
        var activity = ServerSpan(Activity.Current);
        if (activity is not null)
        {
            catalog.DescribeRequest(operation.Schema.Id, activity);
        }

        Exception? error = null;
        try
        {
            return await CallAsync(request, failure => error = failure, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            error = exception;
            throw;
        }
        finally
        {
            catalog.CompleteRequest(operation.Schema.Id, activity, startTimestamp, error);
        }
    }

    // The nearest recorded server span from activity up, so a span a filter starts inside the
    // request does not hide the request's own.
    private static Activity? ServerSpan(Activity? activity)
    {
        for (var current = activity; current is not null; current = current.Parent)
        {
            if (current.Kind == ActivityKind.Server)
            {
                return current.IsAllDataRequested ? current : null;
            }
        }

        return null;
    }

    // A failure answered as a tool error, rather than thrown, is reported through failed.
    private async ValueTask<CallToolResult> CallAsync(
        RequestContext<CallToolRequestParams> request,
        Action<Exception> failed,
        CancellationToken cancellationToken
    )
    {
        object input;
        try
        {
            input = inputCodec.Deserialize(WriteArguments(request.Params.Arguments));
        }
        catch (MissingRequiredMemberException exception)
        {
            var invalid = ValidationException.FromMissingRequiredMember(exception);
            failed(invalid);
            return Error(invalid.Message);
        }
        catch (MalformedRequestException exception)
        {
            failed(exception);
            return Error(exception.Message);
        }

        object? output;
        try
        {
            var services =
                request.Services
                ?? throw new InvalidOperationException(
                    $"The MCP request for '{operation.Schema.Id}' carries no services to resolve its handler from."
                );
            output = await catalog
                .InvokeAsync(
                    operation.Schema.Id,
                    services.GetService<SmithyServerRuntime>() ?? SmithyServerRuntime.Default,
                    input,
                    services,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsModeledError(exception))
        {
            failed(exception);
            return Error(exception.Message);
        }

        var payload = outputCodec.Serialize(output);
        using var document = JsonDocument.Parse(payload);
        var structuredContent = document.RootElement.Clone();
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = structuredContent.GetRawText() }],
            StructuredContent = structuredContent,
        };
    }

    private bool IsModeledError(Exception exception)
    {
        var matcher = new OperationErrorMatcher(exception);
        return catalog.Schema.ErrorsOf(operation.Schema).Any(error => error.Accept(matcher));
    }

    private static ReadOnlyMemory<byte> WriteArguments(IDictionary<string, JsonElement>? arguments)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (arguments is not null)
            {
                foreach (var argument in arguments)
                {
                    writer.WritePropertyName(argument.Key);
                    argument.Value.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenMemory;
    }

    private static CallToolResult Error(string message) =>
        new() { Content = [new TextContentBlock { Text = message }], IsError = true };

    private sealed class OperationErrorMatcher(Exception exception)
        : IOperationErrorSchemaVisitor<bool>
    {
        public bool Visit<TError>(OperationErrorSchema<TError> schema)
            where TError : Exception => exception is TError;
    }
}

internal interface IBoxedJsonCodec
{
    object Deserialize(ReadOnlyMemory<byte> payload);

    byte[] Serialize(object? value);
}

internal static class BoxedJsonCodec
{
    /// <summary>Compiles the codecs for an operation's input and output.</summary>
    public sealed class Compiler
        : IOperationSchemaVisitor<(IBoxedJsonCodec Input, IBoxedJsonCodec Output)>
    {
        public static Compiler Instance { get; } = new();

        public (IBoxedJsonCodec Input, IBoxedJsonCodec Output) Visit<TInput, TOutput>(
            OperationSchema<TInput, TOutput> schema
        ) => (new JsonCodec<TInput>(schema.Input), new JsonCodec<TOutput>(schema.Output));
    }

    private sealed class JsonCodec<T>(Schema<T> schema) : IBoxedJsonCodec
    {
        private readonly ICodec<T> codec = JsonCodecFactory.Default.FromSchema(schema);

        public object Deserialize(ReadOnlyMemory<byte> payload) => codec.Deserialize(payload)!;

        public byte[] Serialize(object? value)
        {
            if (value is not T && (value is not null || default(T) is not null))
            {
                throw new ArgumentException(
                    $"Expected a value assignable to '{typeof(T).FullName}'.",
                    nameof(value)
                );
            }

            return codec.Serialize((T)value!);
        }
    }
}

internal sealed class McpStreamingNotSupportedException(ShapeId id)
    : NotSupportedException($"MCP tools do not support streaming shape '{id}'.");
