using NSmithy.Core;

namespace NSmithy.Server.Mcp;

/// <summary>
/// What MCP needs of a service beyond its operation table: the JSON Schemas of its unary
/// operations and its prompts. Generated service definitions implement it when MCP generation is
/// on (<c>SmithyGenerateMcp</c>, or <c>generateMcp</c> in <c>smithy-build.json</c>), so a server
/// that does not use MCP carries none of it.
/// </summary>
public interface ISmithyMcpMetadata
{
    /// <summary>The prompts declared on the service and its operations.</summary>
    IReadOnlyList<ServicePromptDefinition> Prompts { get; }

    /// <summary>
    /// The JSON Schemas of <paramref name="operation"/>'s input and output, or null when there
    /// are none, as for a streaming operation.
    /// </summary>
    OperationJsonSchemas? GetJsonSchemas(ShapeId operation);
}
