/*
 * Server-side code generator. Emits:
 *   - aggregate `I{Service}ServiceHandler`, combining the `I{Operation}Handler` interfaces that
 *     OperationHandlerGenerator writes to a file per operation
 *   - a DI-registered service definition that binds each independently registered operation
 *     handler into a protocol-neutral executable catalog
 *   - `{Service}ServiceServerExtensions` with AddXxxHandler<THandler>(IServiceCollection)
 *   - `{Service}ServiceProtocols` flags and `Map{Service}Service(..., protocols)` that bind
 *     selected protocol routes to the shared handler
 *
 * Endpoints are thin: each maps a route to a handler method and the operation's bound protocol and
 * delegates to SmithyAspNetCoreHost, which runs the shared SmithyServerRuntime dispatch. No
 * per-operation deserialize/invoke/catch/serialize/write is generated.
 */
package io.github.thomaslaich.nsmithy.csharp.codegen.generators;

import io.github.thomaslaich.nsmithy.codegen.core.JsonSchemas;
import io.github.thomaslaich.nsmithy.codegen.core.ServicePrompts;
import io.github.thomaslaich.nsmithy.codegen.core.ShapeSupport;
import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpNaming;
import io.github.thomaslaich.nsmithy.csharp.codegen.GenerationContext;
import io.github.thomaslaich.nsmithy.csharp.codegen.RuntimeTypes;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpProtocol;
import io.github.thomaslaich.nsmithy.csharp.codegen.support.ProtocolSupport;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.util.Comparator;
import java.util.List;
import java.util.stream.Collectors;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.knowledge.ServiceIndex;
import software.amazon.smithy.model.knowledge.ServiceIndex.AuthSchemeMode;
import software.amazon.smithy.model.knowledge.TopDownIndex;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.model.traits.DocumentationTrait;
import software.amazon.smithy.model.traits.synthetic.NoAuthTrait;
import software.amazon.smithy.utils.SmithyInternalApi;

@SmithyInternalApi
public final class ServerGenerator implements Runnable {

  private final GenerationContext context;
  private final CSharpWriter writer;
  private final ServiceShape service;

  public ServerGenerator(GenerationContext c, CSharpWriter w, ServiceShape s) {
    this.context = c;
    this.writer = w;
    this.service = s;
  }

  @Override
  public void run() {
    Model model = context.model();
    TopDownIndex idx = TopDownIndex.of(model);
    List<OperationShape> ops =
        idx.getContainedOperations(service).stream()
            .sorted(Comparator.comparing(o -> o.getId().toString()))
            .collect(Collectors.toList());
    boolean generateMcp = context.settings().generateMcp();
    if (generateMcp) {
      ops.forEach(op -> writer.reserveName(operationJsonSchemasClass(op)));
    }

    List<CSharpProtocol> serverProtocols = ProtocolSupport.serverProtocols(context, service);
    List<ServicePrompts.Prompt> prompts =
        generateMcp ? ServicePrompts.of(model, service, ops) : List.of();
    boolean emitsAspNetCore = !serverProtocols.isEmpty();

    writer.addImport(RuntimeTypes.MS_EXT_DI);
    writer.addImport(RuntimeTypes.MS_EXT_DI_EXTENSIONS);
    if (emitsAspNetCore) {
      writer.addImport(RuntimeTypes.MS_ASPNETCORE_BUILDER);
      writer.addImport(RuntimeTypes.NSMITHY_SERVER_ASPNETCORE);
    }

    String serviceTypeName = CSharpNaming.typeName(service.getId().getName());
    String contract = serviceContractName(serviceTypeName);
    String aggInterface = "I" + contract + "Handler";

    String inherits =
        ops.isEmpty()
            ? ""
            : " : " + ops.stream().map(this::opHandlerName).collect(Collectors.joining(", "));
    writer.writeXmlDocs(service);
    writer.write("public interface $L$L { }", aggInterface, inherits);
    writer.write("");

    if (emitsAspNetCore) {
      writeProtocolEnum(contract, serverProtocols);
      writer.write("");
    }

    writeServiceDefinition(ops, generateMcp, prompts, contract, aggInterface);
    writer.write("");
    writeServerExtensions(ops, contract, aggInterface, serverProtocols);
  }

  // ---------------- DI registration ----------------

  private void writeServiceDefinition(
      List<OperationShape> ops,
      boolean generateMcp,
      List<ServicePrompts.Prompt> prompts,
      String contract,
      String aggInterface) {
    writer.pushState();
    try {
      writer.putContext("contract", contract);
      writer.putContext("serviceDefinition", RuntimeTypes.I_SERVICE_DEFINITION);
      writer.putContext("mcpMetadata", generateMcp);
      writer.putContext("mcpMetadataType", RuntimeTypes.I_SMITHY_MCP_METADATA);
      writer.putContext("serviceSchema", RuntimeTypes.SERVICE_SCHEMA);
      writer.putContext("schema", SchemaGenerator.serviceSchemaAccessor(writer, context, service));
      writer.putContext("catalog", RuntimeTypes.SERVICE_OPERATION_CATALOG);
      writer.putContext("argumentNullException", RuntimeTypes.ARGUMENT_NULL_EXCEPTION);
      writer.putContext(
          "operations", writer.consumer(w -> writeCatalogOperations(ops, aggInterface)));
      writer.putContext(
          "mcp",
          writer.consumer(w -> {
            if (generateMcp) {
              w.write("");
              writeMcpMetadata(ops, prompts);
            }
          }));
      writer.write(
          """
          public sealed class ${contract:L}Definition : ${serviceDefinition:T}${?mcpMetadata}, ${mcpMetadataType:T}${/mcpMetadata}
          {
              public ${serviceSchema:T} Schema => ${schema:L};

              /// <summary>The service's operation table, shared by every host adapter.</summary>
              internal static ${catalog:T} Catalog { get; } = new(
                  ${schema:L},
                  ${operations:C|}
              );

              public ${catalog:T} Operations => Catalog;
              ${mcp:C|}
          }
          """);
    } finally {
      writer.popState();
    }
  }

  /**
   * What the MCP adapter needs of the service, for {@code generateMcp}: its prompts, and the JSON
   * Schemas of its unary operations, each in a class of its own so its strings load on first use.
   */
  private void writeMcpMetadata(List<OperationShape> ops, List<ServicePrompts.Prompt> prompts) {
    writePromptDefinitions(prompts);
    writer.write("");
    List<OperationShape> unary = ops.stream().filter(op -> !isStreaming(op)).toList();
    writer.pushState();
    try {
      writer.putContext("operationJsonSchemas", RuntimeTypes.OPERATION_JSON_SCHEMAS);
      writer.putContext("shapeId", RuntimeTypes.SHAPE_ID);
      writer.putContext("unary", !unary.isEmpty());
      // A switch on the name, which C# compiles to a hash lookup, with the full id as a guard.
      writer.putContext(
          "lookups",
          writer.consumer(w -> {
            for (OperationShape op : unary) {
              w.write(
                  "$L when operation == $L.Id => $L.Value,",
                  CSharpNaming.formatString(op.getId().getName()),
                  SchemaGenerator.operationSchemaAccessor(w, context, op),
                  operationJsonSchemasClass(op));
            }
          }));
      writer.write(
          """
          public ${operationJsonSchemas:T}? GetJsonSchemas(${shapeId:T} operation) =>${^unary} null;${/unary}
          ${?unary}    operation.Name switch
              {
                  ${lookups:C|}
                  _ => null,
              };
          ${/unary}\
          """);
    } finally {
      writer.popState();
    }
    if (!unary.isEmpty()) {
      writer.write("");
      writeOperationJsonSchemas(unary);
    }
  }

  private void writePromptDefinitions(List<ServicePrompts.Prompt> prompts) {
    writer.pushState();
    try {
      writer.putContext("promptDefinition", RuntimeTypes.SERVICE_PROMPT_DEFINITION);
      writer.putContext(
          "prompts", writer.consumer(w -> prompts.forEach(this::writePromptDefinition)));
      writer.write(
          """
          public IReadOnlyList<${promptDefinition:T}> Prompts { get; } =
          [
              ${prompts:C|}
          ];
          """);
    } finally {
      writer.popState();
    }
  }

  private void writePromptDefinition(ServicePrompts.Prompt prompt) {
    writer.pushState();
    try {
      writer.putContext("promptDefinition", RuntimeTypes.SERVICE_PROMPT_DEFINITION);
      writer.putContext("name", CSharpNaming.formatString(prompt.name()));
      writer.putContext("description", CSharpNaming.formatString(prompt.description()));
      writer.putContext("template", CSharpNaming.formatString(prompt.template()));
      writer.putContext(
          "preferWhen",
          prompt.preferWhen() == null ? "null" : CSharpNaming.formatString(prompt.preferWhen()));
      writer.putContext(
          "arguments",
          writer.consumer(w -> {
            for (ServicePrompts.Argument argument : prompt.arguments()) {
              w.write(
                  "new $T($L, $L, $L),",
                  RuntimeTypes.SERVICE_PROMPT_ARGUMENT_DEFINITION,
                  CSharpNaming.formatString(argument.name()),
                  argument.description() == null
                      ? "null"
                      : CSharpNaming.formatString(argument.description()),
                  argument.required() ? "true" : "false");
            }
          }));
      writer.write(
          """
          new ${promptDefinition:T}(
              ${name:L},
              ${description:L},
              ${template:L},
              ${preferWhen:L},
              [
                  ${arguments:C|}
              ]
          ),
          """);
    } finally {
      writer.popState();
    }
  }

  /**
   * The operation table entries: each operation's schema, its handler resolved from a request's
   * services (the operation's own handler if one is registered, else the service's), and its
   * effective auth schemes unless it needs no authentication.
   */
  private void writeCatalogOperations(List<OperationShape> ops, String aggInterface) {
    for (int i = 0; i < ops.size(); i++) {
      OperationShape op = ops.get(i);
      String resolver =
          "services => "
              + unaryAdapter(
                  op,
                  writer.format(
                      "(services.GetService<$L>() ?? services.GetRequiredService<$L>())",
                      opHandlerName(op),
                      aggInterface));
      String separator = i + 1 == ops.size() ? "" : ",";
      String handlerTypes =
          writer.format(
              ", handlerTypes: [typeof($L), typeof($L)]", opHandlerName(op), aggInterface);
      writer.write(
          "$T.Create($L, $L$L$L)$L",
          RuntimeTypes.SERVER_OPERATION,
          SchemaGenerator.operationSchemaAccessor(writer, context, op),
          resolver,
          authSchemesArgument(op),
          handlerTypes,
          separator);
    }
  }

  private void writeServerExtensions(
      List<OperationShape> ops,
      String contract,
      String aggInterface,
      List<CSharpProtocol> serverProtocols) {
    writer.pushState();
    try {
      writer.putContext("contract", contract);
      writer.putContext("handler", aggInterface);
      writer.putContext("serviceCollection", RuntimeTypes.I_SERVICE_COLLECTION);
      writer.putContext("argumentNullException", RuntimeTypes.ARGUMENT_NULL_EXCEPTION);
      writer.putContext("serviceDescriptor", RuntimeTypes.SERVICE_DESCRIPTOR);
      writer.putContext("serviceLifetime", RuntimeTypes.SERVICE_LIFETIME);
      writer.putContext("serviceDefinition", RuntimeTypes.I_SERVICE_DEFINITION);
      writer.putContext(
          "registrations",
          writer.consumer(w -> {
            if (!serverProtocols.isEmpty()) {
              w.write("services.AddSmithyServer();");
            }
            // Only the service's interface: an operation without a handler of its own falls back to
            // it, so the container creates, and disposes, one handler per lifetime.
            w.write(
                """
                services.Add${contract:L}();
                services.Add(new ${serviceDescriptor:T}(typeof(${handler:L}), typeof(THandler), lifetime));\
                """);
          }));
      writer.putContext(
          "endpointMapping",
          writer.consumer(w -> {
            if (!serverProtocols.isEmpty()) {
              w.write("");
              writeEndpointMapping(contract, serverProtocols);
            }
          }));
      writer.write(
          """
          public static class ${contract:L}ServerExtensions
          {
              public static ${serviceCollection:T} Add${contract:L}(this ${serviceCollection:T} services)
              {
                  ${argumentNullException:T}.ThrowIfNull(services);
                  services.TryAddEnumerable(
                      ${serviceDescriptor:T}.Singleton<${serviceDefinition:T}, ${contract:L}Definition>());
                  return services;
              }

              public static ${serviceCollection:T} Add${contract:L}Handler<THandler>(
                  this ${serviceCollection:T} services)
                  where THandler : class, ${handler:L} =>
                  services.Add${contract:L}Handler<THandler>(${serviceLifetime:T}.Singleton);

              public static ${serviceCollection:T} Add${contract:L}Handler<THandler>(
                  this ${serviceCollection:T} services,
                  ${serviceLifetime:T} lifetime)
                  where THandler : class, ${handler:L}
              {
                  ${argumentNullException:T}.ThrowIfNull(services);

                  ${registrations:C|}
                  return services;
              }
              ${endpointMapping:C|}
          }
          """);
    } finally {
      writer.popState();
    }
  }

  private void writeEndpointMapping(String contract, List<CSharpProtocol> serverProtocols) {
    writeSelectableMapMethod(contract, serverProtocols, protocolEnumName(contract));
  }

  private void writeOperationJsonSchemas(List<OperationShape> unary) {
    for (int i = 0; i < unary.size(); i++) {
      OperationShape op = unary.get(i);
      if (i > 0) {
        writer.write("");
      }
      writer.pushState();
      try {
        writer.putContext("schemaClass", operationJsonSchemasClass(op));
        writer.putContext("operationJsonSchemas", RuntimeTypes.OPERATION_JSON_SCHEMAS);
        writer.putContext(
            "inputSchema",
            CSharpNaming.formatString(JsonSchemas.generate(context.model(), op.getInputShape())));
        writer.putContext(
            "outputSchema",
            CSharpNaming.formatString(JsonSchemas.generate(context.model(), op.getOutputShape())));
        op.getTrait(DocumentationTrait.class)
            .ifPresent(trait ->
                writer.putContext("description", CSharpNaming.formatString(trait.getValue())));
        writer.write(
            """
            private static class ${schemaClass:L}
            {
                public static ${operationJsonSchemas:T} Value { get; } = new(
                    ${inputSchema:L},
                    ${outputSchema:L}${?description},
                    ${description:L}${/description}
                );
            }
            """);
      } finally {
        writer.popState();
      }
    }
  }

  /**
   * The operation's effective auth schemes as a named {@code authSchemes} argument, with {@code
   * smithy.api#noAuth} when it can be invoked without authentication. Empty when that is the only
   * scheme, the runtime's default.
   */
  private String authSchemesArgument(OperationShape op) {
    List<ShapeId> schemes =
        List.copyOf(
            ServiceIndex.of(context.model())
                .getEffectiveAuthSchemes(service, op, AuthSchemeMode.NO_AUTH_AWARE)
                .keySet());
    if (schemes.equals(List.of(NoAuthTrait.ID))) {
      return "";
    }
    return schemes.stream()
        .map(id -> SchemaGenerator.shapeIdExpr(writer, id))
        .collect(Collectors.joining(", ", ", authSchemes: [", "]"));
  }

  private boolean isStreaming(OperationShape op) {
    return ShapeSupport.isStreamingShape(context.model(), op.getInputShape())
        || ShapeSupport.isStreamingShape(context.model(), op.getOutputShape());
  }

  private static String operationJsonSchemasClass(OperationShape op) {
    return CSharpNaming.typeName(op.getId().getName()) + "JsonSchemas";
  }

  // ---------------- endpoint mapping ----------------

  private void writeProtocolEnum(String contract, List<CSharpProtocol> serverProtocols) {
    writer.pushState();
    try {
      writer.putContext("flags", writer.attributeName(RuntimeTypes.FLAGS_ATTRIBUTE));
      writer.putContext("enumName", protocolEnumName(contract));
      writer.putContext(
          "allProtocols",
          serverProtocols.stream().map(CSharpProtocol::name).collect(Collectors.joining(" | ")));
      writer.putContext(
          "protocols",
          writer.consumer(w -> {
            for (int i = 0; i < serverProtocols.size(); i++) {
              w.write("$L = $L,", serverProtocols.get(i).name(), 1 << i);
            }
          }));
      writer.write(
          """
          [${flags:L}]
          public enum ${enumName:L}
          {
              None = 0,
              ${protocols:C|}
              All = ${allProtocols:L},
          }
          """);
    } finally {
      writer.popState();
    }
  }

  private void writeSelectableMapMethod(
      String contract, List<CSharpProtocol> serverProtocols, String protocolEnum) {
    writer.pushState();
    try {
      writer.putContext("contract", contract);
      writer.putContext("protocolEnum", protocolEnum);
      writer.putContext("defaultProtocol", serverProtocols.get(0).name());
      writer.putContext("endpointRouteBuilder", RuntimeTypes.I_ENDPOINT_ROUTE_BUILDER);
      writer.putContext("routeGroupBuilder", RuntimeTypes.ROUTE_GROUP_BUILDER);
      writer.putContext("argumentNullException", RuntimeTypes.ARGUMENT_NULL_EXCEPTION);
      writer.putContext(
          "argumentOutOfRangeException", RuntimeTypes.ARGUMENT_OUT_OF_RANGE_EXCEPTION);
      writer.putContext("list", RuntimeTypes.LIST);
      writer.putContext("serverProtocol", RuntimeTypes.SMITHY_SERVER_PROTOCOL);
      writer.putContext(
          "protocolMappings",
          writer.consumer(w -> writeSelectedProtocolMappings(serverProtocols, protocolEnum)));
      writer.write(
          """
          public static ${routeGroupBuilder:T} Map${contract:L}(
              this ${endpointRouteBuilder:T} endpoints,
              ${protocolEnum:L} protocols = ${protocolEnum:L}.${defaultProtocol:L})
          {
              ${argumentNullException:T}.ThrowIfNull(endpoints);
              if ((protocols & ~${protocolEnum:L}.All) != 0)
              {
                  throw new ${argumentOutOfRangeException:T}(
                      nameof(protocols), protocols, "Unknown ${protocolEnum:L} value.");
              }

              var selected = new ${list:T}<${serverProtocol:T}>();
              ${protocolMappings:C|}

              return endpoints.MapSmithyService(${contract:L}Definition.Catalog, selected);
          }
          """);
    } finally {
      writer.popState();
    }
  }

  private void writeSelectedProtocolMappings(
      List<CSharpProtocol> serverProtocols, String protocolEnum) {
    writer.pushState();
    try {
      writer.putContext("protocolEnum", protocolEnum);
      for (CSharpProtocol protocol : serverProtocols) {
        writer.putContext("protocol", protocol.name());
        writer.putContext("protocolType", protocol.runtimeType());
        writer.write(
            """
            if ((protocols & ${protocolEnum:L}.${protocol:L}) != 0)
            {
                selected.Add(new("${protocol:L}", new ${protocolType:T}()));
            }
            """);
      }
    } finally {
      writer.popState();
    }
  }

  // ---------------- handler adapters ----------------

  // Use a method group when the handler's arity and return type match the runtime delegate.
  // Adapt unit input (no input parameter) and unit output (Task instead of Task<SmithyUnit>)
  // with a lambda.

  private String unaryAdapter(OperationShape op, String handlerVariable) {
    boolean hasInput = !ShapeSupport.isUnit(op.getInputShape());
    boolean hasOutput = !ShapeSupport.isUnit(op.getOutputShape());
    String method = handlerMethod(op, handlerVariable);
    if (hasInput && hasOutput) {
      return method;
    }

    String call = hasInput ? method + "(input, ct)" : method + "(ct)";
    String param = hasInput ? "input" : "_";
    return hasOutput
        ? writer.format("($L, ct) => $L", param, call)
        : writer.format(
            "async ($L, ct) => { await $L.ConfigureAwait(false); return $T.Value; }",
            param,
            call,
            RuntimeTypes.SMITHY_UNIT);
  }

  private String handlerMethod(OperationShape op, String handlerVariable) {
    return handlerVariable + "." + CSharpNaming.typeName(op.getId().getName()) + "Async";
  }

  // ---------------- helpers ----------------

  private static String protocolEnumName(String contract) {
    return contract + "Protocols";
  }

  private static String serviceContractName(String serviceTypeName) {
    return serviceTypeName.endsWith("Service") ? serviceTypeName : serviceTypeName + "Service";
  }

  /**
   * The handler interface of an operation as this file refers to it. It lives in the operation's
   * namespace, so an operation from another namespace than the service's is qualified.
   */
  private String opHandlerName(OperationShape op) {
    if (op.getId().getNamespace().equals(service.getId().getNamespace())
        && !context.settings().providedShapes().contains(op.getId())) {
      return OperationHandlerGenerator.handlerName(op);
    }
    return writer.typeName(OperationHandlerGenerator.handlerSymbol(context.settings(), op));
  }
}
