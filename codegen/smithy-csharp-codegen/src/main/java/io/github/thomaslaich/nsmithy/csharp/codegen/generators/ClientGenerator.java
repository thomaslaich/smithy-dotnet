/*
 * Renders the generated C# service client and client interface.
 * Protocol-specific wire behavior lives behind IServiceProtocol and the bound operation protocols;
 * this generator wires those protocols into idiomatic client methods and constructors.
 */
package io.github.thomaslaich.nsmithy.csharp.codegen.generators;

import io.github.thomaslaich.nsmithy.codegen.core.Paginators;
import io.github.thomaslaich.nsmithy.codegen.core.Protocols;
import io.github.thomaslaich.nsmithy.codegen.core.ShapeSupport;
import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpNaming;
import io.github.thomaslaich.nsmithy.csharp.codegen.GenerationContext;
import io.github.thomaslaich.nsmithy.csharp.codegen.RuntimeTypes;
import io.github.thomaslaich.nsmithy.csharp.codegen.SymbolProperties;
import io.github.thomaslaich.nsmithy.csharp.codegen.endpoints.EndpointRules;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpProtocol;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientConfigProperty;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientOperationInterceptor;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientOperationInterceptor.Argument;
import io.github.thomaslaich.nsmithy.csharp.codegen.sections.ClientConfigDefaultsSection;
import io.github.thomaslaich.nsmithy.csharp.codegen.support.ProtocolSupport;
import io.github.thomaslaich.nsmithy.csharp.codegen.waiters.WaiterMethods;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.stream.Collectors;
import software.amazon.smithy.codegen.core.CodegenException;
import software.amazon.smithy.codegen.core.SymbolProvider;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.knowledge.PaginationInfo;
import software.amazon.smithy.model.knowledge.ServiceIndex;
import software.amazon.smithy.model.knowledge.TopDownIndex;
import software.amazon.smithy.model.shapes.MemberShape;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.model.shapes.StructureShape;
import software.amazon.smithy.model.traits.DocumentationTrait;
import software.amazon.smithy.model.traits.EndpointTrait;
import software.amazon.smithy.model.traits.IdempotencyTokenTrait;
import software.amazon.smithy.utils.SmithyInternalApi;

@SmithyInternalApi
public final class ClientGenerator implements Runnable {

  private final GenerationContext context;
  private final CSharpWriter writer;
  private final ServiceShape service;
  private final Optional<EndpointRules> endpointRules;
  // Integrations are asked once per operation; every constructor writes the same arguments.
  private final Map<ShapeId, String> operationInterceptors = new LinkedHashMap<>();
  // The SmithyClientConfig members a generated config property must not hide.
  private static final Set<String> BASE_CONFIG_MEMBERS =
      Set.of(
          "Endpoint",
          "Protocol",
          "EndpointResolver",
          "DisableHostPrefixInjection",
          "UserAgent",
          "Interceptors",
          "RetryStrategy",
          "OperationTimeout",
          "AuthSchemes",
          "IdempotencyTokenProvider");
  private List<ClientConfigProperty> configProperties;

  public ClientGenerator(GenerationContext c, CSharpWriter w, ServiceShape s) {
    this(c, w, s, EndpointRules.of(c, s));
  }

  public ClientGenerator(
      GenerationContext c, CSharpWriter w, ServiceShape s, Optional<EndpointRules> endpointRules) {
    this.context = c;
    this.writer = w;
    this.service = s;
    this.endpointRules = endpointRules;
  }

  @Override
  public void run() {
    Model model = context.model();
    TopDownIndex idx = TopDownIndex.of(model);
    List<OperationShape> operations =
        idx.getContainedOperations(service).stream()
            .sorted(Comparator.comparing(o -> o.getId().toString()))
            .collect(Collectors.toList());
    Optional<CSharpProtocol> defaultProtocol = ProtocolSupport.clientDefault(context, service);

    String typeName = CSharpNaming.typeName(service.getId().getName()) + "Client";
    String interfaceName = "I" + typeName;

    // Interface — IDisposable so a client that owns its HttpClient is released via `using` or DI.
    writeInterface(model, operations, interfaceName);
    writer.write("");
    writeInputlessOverloads(model, operations, typeName, interfaceName);

    // Services with no supported protocol get the interface only; there is nothing to wire.
    if (defaultProtocol.isEmpty()) {
      return;
    }

    // The generated client only names the primary protocol (the default constructor argument);
    // callers selecting another declared protocol reference its namespace from their own code.

    writeClient(model, operations, typeName, interfaceName, defaultProtocol.get());
  }

  static String httpVersionPreferenceLiteral(
      CSharpWriter writer, Optional<Protocols.HttpVersionPreference> preference) {
    if (preference.isEmpty()) {
      return "null";
    }
    String version =
        switch (preference.get().alpnId()) {
          case "h3" -> writer.typeName(RuntimeTypes.HTTP_VERSION) + ".Version30";
          case "h2" -> writer.typeName(RuntimeTypes.HTTP_VERSION) + ".Version20";
          case "http/1.1" -> writer.typeName(RuntimeTypes.HTTP_VERSION) + ".Version11";
          default -> throw new IllegalArgumentException(preference.get().alpnId());
        };
    return writer.format(
        "new $T($L, allowDowngrade: $L)",
        RuntimeTypes.SMITHY_HTTP_VERSION_PREFERENCE,
        version,
        preference.get().allowDowngrade());
  }

  // ---------------- paginators ----------------

  /**
   * Resolved pagination for an operation: present when the operation carries {@code @paginated}
   * (merged with the service-level defaults). Event-stream operations are never paginated. Static
   * (like the signature helpers below) so FakeClientGenerator renders the same paginator surface.
   */
  static Optional<PaginationInfo> paginationInfo(
      GenerationContext context, ServiceShape service, OperationShape op) {
    return Paginators.of(context.model(), service, op);
  }

  static String paginatorPagesSignature(
      CSharpWriter writer, GenerationContext context, OperationShape op) {
    return writer.format(
        "$L $LPagesAsync($L, $T cancellationToken = default)",
        paginatorPagesReturnType(writer, context, op),
        CSharpNaming.typeName(op.getId().getName()),
        inputParameter(writer, context, op),
        RuntimeTypes.CANCELLATION_TOKEN);
  }

  static String paginatorPagesReturnType(
      CSharpWriter writer, GenerationContext context, OperationShape op) {
    SymbolProvider sp = context.symbolProvider();
    Model model = context.model();
    return writer.format(
        "$T<$L>",
        RuntimeTypes.I_ASYNC_ENUMERABLE,
        writer.typeName(sp.toSymbol(model.expectShape(op.getOutputShape()))));
  }

  /**
   * The items-level paginator signature, present when {@code @paginated} names an {@code items}
   * member that resolves to a list. Map-valued items are rare and not generated yet — the pages
   * paginator still covers them.
   */
  static Optional<String> paginatorItemsSignature(
      CSharpWriter writer, GenerationContext context, PaginationInfo info) {
    return paginatorItemsReturnType(writer, context, info)
        .map(returnType ->
            writer.format(
                "$L $LItemsAsync($L, $T cancellationToken = default)",
                returnType,
                CSharpNaming.typeName(info.getOperation().getId().getName()),
                inputParameter(writer, context, info.getOperation()),
                RuntimeTypes.CANCELLATION_TOKEN));
  }

  static Optional<String> paginatorItemsReturnType(
      CSharpWriter writer, GenerationContext context, PaginationInfo info) {
    return paginatorItemElementType(writer, context, info)
        .map(elementType -> writer.format("$T<$L>", RuntimeTypes.I_ASYNC_ENUMERABLE, elementType));
  }

  /** Renders a null-safe property access chain for a member path, e.g. {@code output.A?.B}. */
  static String memberPathExpr(String root, List<MemberShape> path) {
    StringBuilder expr = new StringBuilder(root);
    for (int i = 0; i < path.size(); i++) {
      expr.append(i == 0 ? "." : "?.").append(CSharpNaming.memberName(path.get(i)));
    }
    return expr.toString();
  }

  // =====================================================================
  // shared helpers
  // =====================================================================

  public static List<MemberShape> responseBodyMembers(StructureShape output) {
    return ShapeSupport.constructorMembers(output).stream()
        .filter(m ->
            !ShapeSupport.isHttpHeader(m)
                && !ShapeSupport.isHttpPrefixHeaders(m)
                && !ShapeSupport.isHttpResponseCode(m)
                && !ShapeSupport.isHttpPayload(m))
        .collect(Collectors.toList());
  }

  /** Adds [EnumeratorCancellation] to a paginator signature's cancellation-token parameter. */
  static String withEnumeratorCancellation(CSharpWriter writer, String signature) {
    return signature.replace(
        writer.typeName(RuntimeTypes.CANCELLATION_TOKEN) + " cancellationToken",
        "["
            + writer.attributeName(RuntimeTypes.ENUMERATOR_CANCELLATION_ATTRIBUTE)
            + "]"
            + " "
            + writer.typeName(RuntimeTypes.CANCELLATION_TOKEN)
            + " cancellationToken");
  }

  static String operationSignature(
      CSharpWriter writer, GenerationContext context, OperationShape op) {
    boolean hasInput = !ShapeSupport.isUnit(op.getInputShape());
    String params = hasInput ? inputParameter(writer, context, op) + ", " : "";
    return writer.format(
        "$L $LAsync($L$T cancellationToken = default)",
        operationReturnType(writer, context, op),
        CSharpNaming.typeName(op.getId().getName()),
        params,
        RuntimeTypes.CANCELLATION_TOKEN);
  }

  static String operationReturnType(
      CSharpWriter writer, GenerationContext context, OperationShape op) {
    if (ShapeSupport.isUnit(op.getOutputShape())) {
      return writer.typeName(RuntimeTypes.TASK);
    }
    String outputType =
        writer.typeName(
            context.symbolProvider().toSymbol(context.model().expectShape(op.getOutputShape())));
    return writer.typeName(RuntimeTypes.TASK) + "<" + outputType + ">";
  }

  /** The input parameter of a client method. */
  static String inputParameter(CSharpWriter writer, GenerationContext context, OperationShape op) {
    return writer.typeName(
            context.symbolProvider().toSymbol(context.model().expectShape(op.getInputShape())))
        + " input";
  }

  /**
   * Whether a caller may leave the input out: every member of the input structure is optional, so
   * an empty input is a valid one, and none of them is a stream, which the caller must supply. Such
   * an operation gets overloads without the input, as extension methods on the interface.
   */
  static boolean inputIsOmittable(Model model, OperationShape op) {
    if (ShapeSupport.isUnit(op.getInputShape())) {
      return false;
    }
    StructureShape input = model.expectShape(op.getInputShape(), StructureShape.class);
    return input.members().stream()
        .allMatch(m ->
            ShapeSupport.isOptionalParameter(m)
                && !ShapeSupport.isStreamingBlobMember(model, m)
                && !ShapeSupport.isEventStreamMember(model, m));
  }

  // =====================================================================
  // client
  // =====================================================================

  private void writeInterface(Model model, List<OperationShape> operations, String interfaceName) {
    writer.pushState();
    try {
      writer.putContext("interfaceName", interfaceName);
      writer.putContext("disposable", RuntimeTypes.I_DISPOSABLE);
      writer.putContext(
          "operations",
          writer.consumer(w -> {
            w.write("");
            for (OperationShape op : operations) {
              w.writeXmlDocs(op, operationParameterDocs(model, op));
              new ClientExamplesGenerator(context, w).write(op);
              w.write("$L;", operationSignature(w, context, op));
              paginationInfo(context, service, op)
                  .ifPresent(info -> {
                    w.writeXmlDocs(op, operationParameterDocs(model, op));
                    w.write("$L;", paginatorPagesSignature(w, context, op));
                    paginatorItemsSignature(w, context, info)
                        .ifPresent(signature -> {
                          w.writeXmlDocs(op, operationParameterDocs(model, op));
                          w.write("$L;", signature);
                        });
                  });
              WaiterMethods.writeDeclarations(w, context, op);
            }
          }));
      writer.writeXmlDocs(service);
      writer.write(
          """
          public interface ${interfaceName:L} : ${disposable:T}
          {
              ${operations:C|}
          }
          """);
    } finally {
      writer.popState();
    }
  }

  /**
   * Overloads without the input for the operations whose input may be left out: extension methods
   * on the interface, so every implementation has them, the generated client and fakes included,
   * without implementing them.
   */
  private void writeInputlessOverloads(
      Model model, List<OperationShape> operations, String typeName, String interfaceName) {
    List<OperationShape> omittable =
        operations.stream().filter(op -> inputIsOmittable(model, op)).collect(Collectors.toList());
    if (omittable.isEmpty()) {
      return;
    }
    writer.pushState();
    try {
      writer.putContext("extensions", typeName + "Extensions");
      writer.putContext(
          "overloads",
          writer.consumer(w -> {
            for (OperationShape op : omittable) {
              String name = CSharpNaming.typeName(op.getId().getName());
              writeInputlessOverload(
                  w, op, interfaceName, operationReturnType(w, context, op), name + "Async");
              paginationInfo(context, service, op)
                  .ifPresent(info -> {
                    writeInputlessOverload(
                        w,
                        op,
                        interfaceName,
                        paginatorPagesReturnType(w, context, op),
                        name + "PagesAsync");
                    paginatorItemsReturnType(w, context, info)
                        .ifPresent(returnType ->
                            writeInputlessOverload(
                                w, op, interfaceName, returnType, name + "ItemsAsync"));
                  });
            }
          }));
      writer.writeXmlDocs(
          "Overloads of " + interfaceName + " for the operations whose input may be left out.",
          Map.of());
      writer.write(
          """
          public static class ${extensions:L}
          {
              ${overloads:C|}
          }
          """);
      writer.write("");
    } finally {
      writer.popState();
    }
  }

  private void writeInputlessOverload(
      CSharpWriter w, OperationShape op, String interfaceName, String returnType, String method) {
    w.pushState();
    try {
      w.putContext("returnType", returnType);
      w.putContext("method", method);
      w.putContext("interfaceName", interfaceName);
      w.putContext("cancellationToken", RuntimeTypes.CANCELLATION_TOKEN);
      w.putContext("argumentNullException", RuntimeTypes.ARGUMENT_NULL_EXCEPTION);
      w.putContext(
          "input",
          w.typeName(
              context.symbolProvider().toSymbol(context.model().expectShape(op.getInputShape()))));
      w.writeXmlDocs(op, Map.of());
      w.write(
          """
          public static ${returnType:L} ${method:L}(this ${interfaceName:L} client, ${cancellationToken:T} cancellationToken = default)
          {
              ${argumentNullException:T}.ThrowIfNull(client);
              return client.${method:L}(new ${input:L}(), cancellationToken);
          }
          """);
      w.write("");
    } finally {
      w.popState();
    }
  }

  private void writeClient(
      Model model,
      List<OperationShape> operations,
      String typeName,
      String interfaceName,
      CSharpProtocol defaultProtocol) {
    String primaryProtocol = writer.typeName(defaultProtocol.runtimeType());
    String modeledHttpVersionPreference =
        httpVersionPreferenceLiteral(
            writer,
            ProtocolSupport.httpVersionPreference(
                service,
                defaultProtocol,
                ProtocolSupport.hasEventStreamOperations(model, service)));
    String serviceSchema = SchemaGenerator.serviceSchemaAccessor(writer, context, service);
    // The idempotency-token provider is only stored/used when an operation has a nullable
    // @idempotencyToken member; emitting the field unconditionally would be an unused private
    // field.
    boolean needsRuntime = operations.stream().anyMatch(op -> canBindOperation(op));
    boolean needsIdempotency =
        operations.stream().anyMatch(op -> operationCanDefaultIdempotencyToken(model, op));
    writer.pushState();
    try {
      writer.putContext("client", typeName);
      writer.putContext("interfaceName", interfaceName);
      writer.putContext(
          "fields", writer.consumer(w -> writeFields(operations, needsRuntime, needsIdempotency)));
      writer.putContext(
          "constructors",
          writer.consumer(w ->
              writeConstructors(
                  typeName,
                  serviceSchema,
                  primaryProtocol,
                  modeledHttpVersionPreference,
                  needsRuntime,
                  needsIdempotency,
                  operations)));
      writer.putContext("readOnlyList", RuntimeTypes.I_READ_ONLY_LIST);
      // Include auth schemes introduced by operation-level overrides for constructor validation.
      writer.putContext("authSchemes", modeledAuthSchemesLiteral());
      writer.putContext(
          "lifecycle",
          writer.consumer(w -> {
            if (needsIdempotency) {
              w.write("");
              w.write(
                  "private static string DefaultIdempotencyToken() => $T.NewGuid().ToString();",
                  RuntimeTypes.GUID);
            }
            w.write("");
            // Only dispose resources owned by the environment; injected transports stay open.
            w.write(
                needsRuntime
                    ? "public void Dispose() => environment.Dispose();"
                    : "public void Dispose() { }");
            w.write("");
          }));
      writer.putContext(
          "operations",
          writer.consumer(w -> {
            for (OperationShape op : operations) {
              writeOperationMethod(model, op);
              paginationInfo(context, service, op)
                  .ifPresent(info -> writePaginatorMethods(op, info));
              WaiterMethods.writeImplementations(w, context, service, op, "public ");
            }
          }));
      writer.writeXmlDocs(service);
      writer.write(
          """
          public sealed class ${client:L} : ${interfaceName:L}
          {
              ${fields:C|}

              ${constructors:C|}
              private static readonly ${readOnlyList:T}<string> ModeledAuthSchemes = ${authSchemes:L};

              ${lifecycle:C|}
              ${operations:C|}
          }
          """);
    } finally {
      writer.popState();
    }
    writer.write("");
    writeConfigClass(typeName);
  }

  private void writeFields(
      List<OperationShape> operations, boolean needsRuntime, boolean needsIdempotency) {
    if (needsRuntime) {
      writer.write("private readonly $T runtime;", RuntimeTypes.SMITHY_CLIENT_RUNTIME);
      writer.write("private readonly $T environment;", RuntimeTypes.SMITHY_HTTP_CLIENT_ENVIRONMENT);
    }
    if (needsIdempotency) {
      writer.write("private readonly $T<string> idempotencyTokenProvider;", RuntimeTypes.FUNC);
    }
    // Bind each operation's protocol once, during construction.
    for (OperationShape op : operations) {
      if (canBindOperation(op)) {
        writer.write(
            "private readonly $T<$L, $L> $LBinding;",
            RuntimeTypes.SMITHY_OPERATION_BINDING,
            SchemaGenerator.operationShapeType(writer, context, op.getInputShape()),
            SchemaGenerator.operationShapeType(writer, context, op.getOutputShape()),
            CSharpNaming.typeName(op.getId().getName()));
      }
    }
  }

  private void writeConstructors(
      String typeName,
      String serviceSchema,
      String primaryProtocol,
      String modeledHttpVersionPreference,
      boolean needsRuntime,
      boolean needsIdempotency,
      List<OperationShape> operations) {
    writer.pushState();
    try {
      writer.putContext("client", typeName);
      writer.putContext("uri", RuntimeTypes.URI);
      writer.putContext("httpClient", RuntimeTypes.HTTP_CLIENT);
      writer.putContext("runtime", RuntimeTypes.SMITHY_CLIENT_RUNTIME);
      writer.putContext("environment", RuntimeTypes.SMITHY_HTTP_CLIENT_ENVIRONMENT);
      writer.putContext("argumentNullException", RuntimeTypes.ARGUMENT_NULL_EXCEPTION);
      writer.putContext("serviceSchema", serviceSchema);
      writer.putContext("protocol", primaryProtocol);
      writer.putContext(
          "ownedInitialization",
          writer.consumer(w -> {
            if (needsRuntime) {
              writeEnvironmentCreation(
                  serviceSchema, primaryProtocol, modeledHttpVersionPreference, "null");
            }
            writeConstructorBindings(needsRuntime, needsIdempotency, operations);
          }));
      writer.putContext(
          "httpClientInitialization",
          writer.consumer(w -> {
            if (needsRuntime) {
              w.write("config ??= new ${client:L}Config();");
              writeEnvironmentCreation(
                  serviceSchema, primaryProtocol, modeledHttpVersionPreference, "httpClient");
            }
            writeConstructorBindings(needsRuntime, needsIdempotency, operations);
          }));
      writer.putContext(
          "bindings",
          writer.consumer(
              w -> writeConstructorBindings(needsRuntime, needsIdempotency, operations)));

      // The explicit endpoint wins over config.Endpoint. The configuration constructor receives a
      // copy.
      writer.write(
          """
          public ${client:L}(${uri:T} endpoint, ${client:L}Config? config = null)
              : this(WithEndpoint(endpoint, config))
          {
          }

          public ${client:L}(${client:L}Config config)
          {
              ${argumentNullException:T}.ThrowIfNull(config);
              ${ownedInitialization:C|}
          }

          public ${client:L}(${httpClient:T} httpClient, ${client:L}Config? config = null)
          {
              ${argumentNullException:T}.ThrowIfNull(httpClient);
              ${httpClientInitialization:C|}
          }
          """);
      writer.write("");

      if (needsRuntime) {
        // An injected runtime already owns its transport and interceptor pipeline.
        // Only Protocol and IdempotencyTokenProvider are read from config in this overload.
        writer.write(
            """
            public ${client:L}(${runtime:T} runtime, ${client:L}Config? config = null)
            {
                config ??= new ${client:L}Config();
                this.environment = ${environment:T}.FromRuntime(
                    ${serviceSchema:L}, runtime, config, static () => new ${protocol:L}());
                this.runtime = environment.Runtime;
                var serviceProtocol = environment.ServiceProtocol;
                ${bindings:C|}
            }
            """);
        writer.write("");
      }

      // Copy before assigning the endpoint so a config shared by callers remains unchanged.
      writer.write(
          """
          private static ${client:L}Config WithEndpoint(${uri:T} endpoint, ${client:L}Config? config)
          {
              ${argumentNullException:T}.ThrowIfNull(endpoint);
              var copy = config is null ? new ${client:L}Config() : new ${client:L}Config(config);
              copy.Endpoint = endpoint;
              return copy;
          }
          """);
      writer.write("");
    } finally {
      writer.popState();
    }
  }

  private void writeConstructorBindings(
      boolean needsRuntime, boolean needsIdempotency, List<OperationShape> operations) {
    writeIdempotencyAssignment(needsIdempotency);
    if (needsRuntime) {
      writeSafeOperationBindings(operations);
    }
  }

  private void writeSafeOperationBindings(List<OperationShape> operations) {
    writer.pushState();
    try {
      writer.putContext("bindings", writer.consumer(w -> writeOperationBindings(operations)));
      writer.write(
          """
          try
          {
              ${bindings:C|}
          }
          catch
          {
              environment.Dispose();
              throw;
          }\
          """);
    } finally {
      writer.popState();
    }
  }

  private void writeEnvironmentCreation(
      String serviceSchema, String primaryProtocol, String preference, String httpClient) {
    writer.pushState();
    try {
      writer.putContext("environment", RuntimeTypes.SMITHY_HTTP_CLIENT_ENVIRONMENT);
      writer.putContext("serviceSchema", serviceSchema);
      writer.putContext("protocol", primaryProtocol);
      writer.putContext("preference", preference);
      writer.putContext("httpClientArgument", httpClient);
      writer.putContext("endpointResolver", modeledEndpointResolverArgument());
      writer.write(
          """
          this.environment = ${environment:T}.Create(
              ${serviceSchema:L}, config, static () => new ${protocol:L}(),
              ModeledAuthSchemes, ${preference:L}, ${httpClientArgument:L}${endpointResolver:L});
          this.runtime = environment.Runtime;
          var serviceProtocol = environment.ServiceProtocol;\
          """);
    } finally {
      writer.popState();
    }
  }

  /**
   * Renders the per-service client config: a sealed subclass of the runtime's {@code
   * SmithyClientConfig}, with a property per endpoint rule parameter bound to client config. The
   * copy constructor backs the client's copy-at-construction semantics.
   */
  private void writeConfigClass(String typeName) {
    List<EndpointRules.ConfigParameter> parameters =
        endpointRules.map(EndpointRules::configParameters).orElse(List.of());
    writer.pushState();
    try {
      writer.putContext("config", typeName + "Config");
      writer.putContext("baseConfig", RuntimeTypes.SMITHY_CLIENT_CONFIG);
      writer.putContext("defaults", writer.consumer(this::writeConfigDefaults));
      List<ClientConfigProperty> integrationProperties = configProperties();
      writer.putContext("hasParameters", !parameters.isEmpty() || !integrationProperties.isEmpty());
      writer.putContext(
          "assignments",
          writer.consumer(w -> {
            parameters.forEach(p -> w.write("$1L = source.$1L;", p.property()));
            integrationProperties.forEach(p -> w.write("$1L = source.$1L;", p.name()));
          }));
      writer.putContext(
          "properties",
          writer.consumer(w -> {
            for (ClientConfigProperty property : integrationProperties) {
              w.write("");
              if (property.documentation() != null) {
                w.writeXmlDocs(property.documentation(), Map.of());
              }
              boolean nullable =
                  property.type().getProperty(SymbolProperties.IS_NULLABLE).isPresent();
              w.write(
                  "public $T$L $L { get; set; }",
                  property.type(),
                  nullable ? "?" : "",
                  property.name());
            }
            for (EndpointRules.ConfigParameter parameter : parameters) {
              w.write("");
              if (parameter.documentation() != null) {
                w.writeXmlDocs(parameter.documentation(), Map.of());
              }
              w.write(
                  "public $L? $L { get; set; }",
                  endpointValueType(parameter),
                  parameter.property());
            }
          }));
      writer.write(
          """
          public sealed class ${config:L} : ${baseConfig:T}
          {
              public ${config:L}()
              {
                  ${defaults:C|}
              }

              ${^hasParameters}
              public ${config:L}(${config:L} source) : base(source) { }
              ${/hasParameters}
              ${?hasParameters}
              public ${config:L}(${config:L} source) : base(source)
              {
                  ${assignments:C|}
              }
              ${/hasParameters}
              ${properties:C|}
          }
          """);
    } finally {
      writer.popState();
    }
  }

  private String endpointValueType(EndpointRules.ConfigParameter parameter) {
    return switch (parameter.parameter().getType()) {
      case STRING -> "string";
      case BOOLEAN -> "bool";
      case STRING_ARRAY -> writer.typeName(RuntimeTypes.I_READ_ONLY_LIST) + "<string>";
    };
  }

  /**
   * The trailing argument that hands the environment the generated endpoint resolver. A rule set
   * without an {@code SDK::Endpoint} parameter cannot take a custom endpoint, so a configured one
   * bypasses the rules.
   */
  private String modeledEndpointResolverArgument() {
    if (endpointRules.isEmpty()) {
      return "";
    }
    String resolver = EndpointRules.resolverTypeName(service);
    if (endpointRules.get().endpointParameter().isPresent()) {
      return ", modeledEndpointResolver: endpoint => new " + resolver + "(config, endpoint)";
    }
    return writer.format(
        ", modeledEndpointResolver: endpoint => endpoint is null ? new $L(config) : new"
            + " $T(endpoint)",
        resolver,
        RuntimeTypes.STATIC_ENDPOINT_RESOLVER);
  }

  private void writeConfigDefaults(CSharpWriter writer) {
    writer.injectSection(new ClientConfigDefaultsSection(service));
  }

  /**
   * Renders every auth scheme that can be effective for an operation in the service. Service-level
   * schemes are followed by schemes introduced by operation-level {@code @auth} overrides, with
   * duplicates removed while preserving their first occurrence. An empty result renders as an empty
   * array.
   */
  private String modeledAuthSchemesLiteral() {
    var serviceIndex = ServiceIndex.of(context.model());
    Map<String, Boolean> uniqueIds = new LinkedHashMap<>();
    serviceIndex
        .getEffectiveAuthSchemes(service)
        .keySet()
        .forEach(id -> uniqueIds.put(id.toString(), Boolean.TRUE));
    TopDownIndex.of(context.model()).getContainedOperations(service).stream()
        .sorted(Comparator.comparing(operation -> operation.getId().toString()))
        .forEach(operation ->
            serviceIndex
                .getEffectiveAuthSchemes(service, operation)
                .keySet()
                .forEach(id -> uniqueIds.put(id.toString(), Boolean.TRUE)));
    List<String> ids = uniqueIds.keySet().stream().toList();
    if (ids.isEmpty()) {
      return writer.typeName(RuntimeTypes.ARRAY) + ".Empty<string>()";
    }
    return "new string[] { "
        + ids.stream().map(CSharpNaming::formatString).collect(Collectors.joining(", "))
        + " }";
  }

  /**
   * In a constructor body, binds the idempotency-token provider field when the service needs it.
   */
  private void writeIdempotencyAssignment(boolean needsIdempotency) {
    if (needsIdempotency) {
      writer.write(
          "this.idempotencyTokenProvider = config.IdempotencyTokenProvider ??"
              + " DefaultIdempotencyToken;");
    }
  }

  private boolean operationNeedsIdempotencyToken(Model model, OperationShape op) {
    if (ShapeSupport.isUnit(op.getInputShape())) {
      return false;
    }
    StructureShape input = model.expectShape(op.getInputShape(), StructureShape.class);
    return ShapeSupport.sortedMembers(input).stream()
        .anyMatch(m -> m.hasTrait(IdempotencyTokenTrait.class) && ShapeSupport.isNullable(m));
  }

  private boolean operationCanDefaultIdempotencyToken(Model model, OperationShape op) {
    return operationNeedsIdempotencyToken(model, op);
  }

  // ---------------- operation bindings ----------------

  /**
   * Binds each operation's protocol from the local {@code serviceProtocol} in a constructor body.
   */
  private void writeOperationBindings(List<OperationShape> operations) {
    writer.pushState();
    try {
      writer.putContext("binding", RuntimeTypes.SMITHY_OPERATION_BINDING);
      writer.putContext(
          "serviceSchema", SchemaGenerator.serviceSchemaAccessor(writer, context, service));
      for (OperationShape op : operations) {
        if (!canBindOperation(op)) {
          continue;
        }
        writer.putContext("operation", CSharpNaming.typeName(op.getId().getName()));
        writer.putContext(
            "inputType", SchemaGenerator.operationShapeType(writer, context, op.getInputShape()));
        writer.putContext(
            "outputType", SchemaGenerator.operationShapeType(writer, context, op.getOutputShape()));
        writer.putContext(
            "operationSchema", SchemaGenerator.operationSchemaAccessor(writer, context, op));
        writer.putContext("authSchemes", operationAuthSchemesLiteral(op));
        writer.putContext("hostPrefix", operationHostPrefixLiteral(op));
        writer.putContext(
            "interceptors",
            operationInterceptors.computeIfAbsent(
                op.getId(), id -> operationInterceptorsArgument(op)));
        writer.write(
            """
            this.${operation:L}Binding = new ${binding:T}<${inputType:L}, ${outputType:L}>(
                ${serviceSchema:L}.Id, ${operationSchema:L}.Id,
                serviceProtocol.ForClientOperation(${operationSchema:L}),
                ${authSchemes:L}, ${hostPrefix:L}, ${operationSchema:L}${interceptors:L});\
            """);
      }
    } finally {
      writer.popState();
    }
  }

  /**
   * The trailing {@code interceptors:} argument collected from integrations in their order, or an
   * empty string so bindings without interceptors are unchanged.
   */
  private String operationInterceptorsArgument(OperationShape op) {
    List<String> expressions =
        context.integrations().stream()
            .flatMap(i -> i.clientOperationInterceptors(context, service, op).stream())
            .map(interceptor -> interceptorExpression(op, interceptor))
            .toList();
    if (expressions.isEmpty()) {
      return "";
    }
    return ", interceptors: [" + String.join(", ", expressions) + "]";
  }

  private String interceptorExpression(OperationShape op, ClientOperationInterceptor interceptor) {
    String typeArguments =
        interceptor.genericOverOperation()
            ? "<"
                + SchemaGenerator.operationShapeType(writer, context, op.getInputShape())
                + ", "
                + SchemaGenerator.operationShapeType(writer, context, op.getOutputShape())
                + ">"
            : "";
    String arguments =
        interceptor.arguments().stream()
            .map(argument -> interceptorArgument(op, interceptor, argument))
            .collect(Collectors.joining(", "));
    return "new " + writer.typeName(interceptor.type()) + typeArguments + "(" + arguments + ")";
  }

  private String interceptorArgument(
      OperationShape op, ClientOperationInterceptor interceptor, Argument argument) {
    return switch (argument) {
      case ClientOperationInterceptor.ConfigValue config -> {
        if (!configProperties().contains(config.property())) {
          throw new CodegenException(
              "Interceptor "
                  + interceptor.type().getFullName()
                  + " for "
                  + op.getId()
                  + " reads client config property '"
                  + config.property().name()
                  + "', which no integration declares for "
                  + service.getId()
                  + " in clientConfigProperties.");
        }
        yield "config." + config.property().name();
      }
      case ClientOperationInterceptor.OperationSchema schema ->
          SchemaGenerator.operationSchemaAccessor(writer, context, op);
      case ClientOperationInterceptor.StringValue string ->
          CSharpNaming.formatString(string.value());
      case ClientOperationInterceptor.BoolValue bool -> bool.value() ? "true" : "false";
      case ClientOperationInterceptor.IntegerValue integer -> Long.toString(integer.value());
    };
  }

  /**
   * The client config properties integrations declare for the service, in integration order. Names
   * must be unique and must not clash with endpoint parameters or base config members.
   */
  private List<ClientConfigProperty> configProperties() {
    if (configProperties != null) {
      return configProperties;
    }
    Set<String> taken = new HashSet<>(BASE_CONFIG_MEMBERS);
    taken.add(CSharpNaming.typeName(service.getId().getName()) + "ClientConfig");
    endpointRules.ifPresent(
        rules -> rules.configParameters().forEach(p -> taken.add(p.property())));
    List<ClientConfigProperty> properties = new ArrayList<>();
    for (var integration : context.integrations()) {
      for (ClientConfigProperty property : integration.clientConfigProperties(context, service)) {
        if (!taken.add(property.name())) {
          throw new CodegenException(
              "Integration "
                  + integration.name()
                  + " declares client config property '"
                  + property.name()
                  + "' for "
                  + service.getId()
                  + ", but another integration, an endpoint parameter or SmithyClientConfig"
                  + " already defines it.");
        }
        properties.add(property);
      }
    }
    configProperties = List.copyOf(properties);
    return configProperties;
  }

  /**
   * The operation's effective auth schemes in Smithy priority order: the service's effective
   * schemes, overridden by a per-operation {@code @auth} trait. Rendered as a C# array literal of
   * shape-id strings for the operation binding; the runtime selects the configured auth scheme per
   * invocation from this list.
   */
  private String operationAuthSchemesLiteral(OperationShape op) {
    List<String> ids =
        ServiceIndex.of(context.model()).getEffectiveAuthSchemes(service, op).keySet().stream()
            .map(ShapeId::toString)
            .collect(Collectors.toList());
    if (ids.isEmpty()) {
      return writer.typeName(RuntimeTypes.ARRAY) + ".Empty<string>()";
    }
    return "new string[] { "
        + ids.stream().map(CSharpNaming::formatString).collect(Collectors.joining(", "))
        + " }";
  }

  /** Renders a typed host-prefix expander for an operation's {@code @endpoint} trait. */
  private String operationHostPrefixLiteral(OperationShape op) {
    Optional<EndpointTrait> endpoint = op.getTrait(EndpointTrait.class);
    if (endpoint.isEmpty()) {
      return "null";
    }

    StructureShape input = context.model().expectShape(op.getInputShape(), StructureShape.class);
    String labels =
        endpoint.get().getHostPrefix().getLabels().stream()
            .map(label -> {
              String name = label.getContent();
              MemberShape member = input.getMember(name).orElseThrow();
              return ("new " + writer.typeName(RuntimeTypes.SMITHY_HOST_LABEL) + "(")
                  + CSharpNaming.formatString(name)
                  + ", input."
                  + CSharpNaming.memberName(member)
                  + ")";
            })
            .collect(Collectors.joining(", "));
    String arguments =
        labels.isEmpty()
            ? CSharpNaming.formatString(endpoint.get().getHostPrefix().toString())
            : CSharpNaming.formatString(endpoint.get().getHostPrefix().toString()) + ", " + labels;
    return ("static input => " + writer.typeName(RuntimeTypes.SMITHY_HOST_PREFIX) + ".Expand(")
        + arguments
        + ")";
  }

  // ---------------- per-operation method ----------------

  private void writeOperationMethod(Model model, OperationShape op) {
    writer.writeXmlDocs(op, operationParameterDocs(model, op));
    new ClientExamplesGenerator(context, writer).write(op);
    writer.pushState();
    try {
      writer.putContext("signature", operationSignature(writer, context, op));
      if (!canBindOperation(op)) {
        writer.putContext("notSupportedException", RuntimeTypes.NOT_SUPPORTED_EXCEPTION);
        writer.write(
            """
            public ${signature:L}
            {
                throw new ${notSupportedException:T}(
                  "Event-stream operations are not supported by the declared service protocols.");
            }
            """);
        writer.write("");
        return;
      }

      boolean hasInput = !ShapeSupport.isUnit(op.getInputShape());
      boolean hasOutput = !ShapeSupport.isUnit(op.getOutputShape());
      writer.putContext("operation", CSharpNaming.typeName(op.getId().getName()));
      writer.putContext(
          "inputArgument",
          hasInput ? "input" : writer.typeName(RuntimeTypes.SMITHY_UNIT) + ".Value");
      writer.putContext(
          "prepareInput",
          writer.consumer(w -> {
            if (hasInput) {
              w.write("$T.ThrowIfNull(input);", RuntimeTypes.ARGUMENT_NULL_EXCEPTION);
              writeIdempotencyTokenDefaults(
                  model.expectShape(op.getInputShape(), StructureShape.class));
            }
          }));
      if (hasOutput) {
        writer.write(
            """
            public ${signature:L}
            {
                ${prepareInput:C|}
                return runtime.InvokeAsync(${operation:L}Binding, ${inputArgument:L}, cancellationToken);
            }
            """);
      } else {
        writer.write(
            """
            public async ${signature:L}
            {
                ${prepareInput:C|}
                await runtime.InvokeAsync(${operation:L}Binding, ${inputArgument:L}, cancellationToken)
                  .ConfigureAwait(false);
                return;
            }
            """);
      }
      writer.write("");
    } finally {
      writer.popState();
    }
  }

  private void writeIdempotencyTokenDefaults(StructureShape input) {
    List<MemberShape> idempotencyMembers =
        ShapeSupport.sortedMembers(input).stream()
            .filter(m -> m.hasTrait(IdempotencyTokenTrait.class))
            .filter(ShapeSupport::isNullable)
            .collect(Collectors.toList());
    if (idempotencyMembers.isEmpty()) {
      return;
    }

    writer.pushState();
    try {
      writer.putContext(
          "defaults",
          writer.consumer(w -> {
            for (MemberShape member : idempotencyMembers) {
              String property = CSharpNaming.memberName(member);
              w.write("$L = input.$L ?? this.idempotencyTokenProvider(),", property, property);
            }
          }));
      writer.write(
          """
          input = input with
          {
              ${defaults:C|}
          };\
          """);
    } finally {
      writer.popState();
    }
  }

  private static Optional<String> paginatorItemElementType(
      CSharpWriter writer, GenerationContext context, PaginationInfo info) {
    return Paginators.items(context.model(), info)
        .map(list -> context.model().expectShape(list.getMember().getTarget()))
        .map(element -> writer.typeName(context.symbolProvider().toSymbol(element)));
  }

  /**
   * Renders the paginator methods for one {@code @paginated} operation. Pages repeat the unary call
   * while the response carries a continuation token, so every page flows through the normal client
   * lifecycle (auth, retries, endpoint resolution, telemetry).
   */
  private void writePaginatorMethods(OperationShape op, PaginationInfo info) {
    writer.pushState();
    try {
      writer.putContext("operation", CSharpNaming.typeName(op.getId().getName()));
      writer.putContext("tokenProperty", CSharpNaming.memberName(info.getInputTokenMember()));
      writer.putContext("outputToken", memberPathExpr("output", info.getOutputTokenMemberPath()));
      writer.putContext(
          "hasToken",
          Paginators.hasStringTokens(context.model(), info)
              ? "!string.IsNullOrEmpty(token)"
              : "token is { Count: > 0 }");
      writer.putContext("argumentNullException", RuntimeTypes.ARGUMENT_NULL_EXCEPTION);
      writer.putContext(
          "pagesSignature",
          withEnumeratorCancellation(writer, paginatorPagesSignature(writer, context, op)));
      writer.writeXmlDocs(op, operationParameterDocs(context.model(), op));
      writer.write(
          """
          public async ${pagesSignature:L}
          {
              ${argumentNullException:T}.ThrowIfNull(input);
              var output = await ${operation:L}Async(input, cancellationToken).ConfigureAwait(false);
              yield return output;
              var token = ${outputToken:L};
              while (${hasToken:L})
              {
                  input = input with { ${tokenProperty:L} = token };
                  output = await ${operation:L}Async(input, cancellationToken).ConfigureAwait(false);
                  yield return output;
                  token = ${outputToken:L};
              }
          }
          """);
      writer.write("");

      paginatorItemsSignature(writer, context, info)
          .ifPresent(signature -> {
            writer.putContext("itemsSignature", withEnumeratorCancellation(writer, signature));
            writer.putContext("items", memberPathExpr("page", info.getItemsMemberPath()));
            writer.writeXmlDocs(op, operationParameterDocs(context.model(), op));
            writer.write(
                """
                  public async ${itemsSignature:L}
                  {
                      await foreach (var page in ${operation:L}PagesAsync(input, cancellationToken)
                .ConfigureAwait(false))
                      {
                          var items = ${items:L};
                          if (items is null)
                          {
                              continue;
                          }
                          foreach (var item in items)
                          {
                              yield return item;
                          }
                      }
                  }
                """);
            writer.write("");
          });
    } finally {
      writer.popState();
    }
  }

  private Map<String, String> operationParameterDocs(Model model, OperationShape op) {
    if (ShapeSupport.isUnit(op.getInputShape())) {
      return Map.of();
    }
    Map<String, String> docs = new LinkedHashMap<>();
    model
        .expectShape(op.getInputShape())
        .getTrait(DocumentationTrait.class)
        .ifPresent(trait -> docs.put("input", trait.getValue()));
    return docs;
  }

  private boolean canBindOperation(OperationShape op) {
    if (!ShapeSupport.isEventStreamOperation(context.model(), op)) {
      return true;
    }
    return ProtocolSupport.protocols(context, service).stream()
        .anyMatch(CSharpProtocol::eventStreams);
  }
}
