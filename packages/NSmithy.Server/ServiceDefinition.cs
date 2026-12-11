using NSmithy.Core.Serde;

namespace NSmithy.Server;

/// <summary>
/// A generated Smithy service surface registered with dependency injection. Host adapters use the
/// definition to find the service's schema and operation table; each operation resolves its
/// handler from the services of the request it serves. An adapter that needs more, such as MCP,
/// looks for its own interface on the definition, which codegen implements when asked to.
/// </summary>
public interface IServiceDefinition
{
    ServiceSchema Schema { get; }

    ServiceOperationCatalog Operations { get; }
}
