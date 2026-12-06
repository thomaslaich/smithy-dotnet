/*
 * SmithyIntegration extension point for the C# generator. Third parties can
 * implement this on the classpath and CodegenDirector will discover them via
 * the Java SPI. Mirrors PythonIntegration / TypeScriptIntegration.
 */
package io.github.thomaslaich.nsmithy.csharp.codegen.integrations;

import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpSettings;
import io.github.thomaslaich.nsmithy.csharp.codegen.GenerationContext;
import io.github.thomaslaich.nsmithy.csharp.codegen.endpoints.EndpointBuiltIn;
import io.github.thomaslaich.nsmithy.csharp.codegen.endpoints.EndpointDefaultAuthScheme;
import io.github.thomaslaich.nsmithy.csharp.codegen.endpoints.EndpointFunction;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import software.amazon.smithy.codegen.core.SmithyIntegration;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.utils.SmithyUnstableApi;

@SmithyUnstableApi
public interface CSharpIntegration
    extends SmithyIntegration<CSharpSettings, CSharpWriter, GenerationContext> {

  /**
   * Request/response protocols this integration supplies. A service carrying a protocol's trait
   * gets a client and server that use the protocol's runtime type, as for a built-in protocol.
   */
  default List<CSharpProtocol> protocols() {
    return List.of();
  }

  /**
   * Shapes to generate with {@code service} that the service does not reach through its operations,
   * such as the events it publishes. Each shape is generated with the shapes it references. Called
   * with the prepared model, before any integration preprocesses it, and only when a service is
   * generated. The prepared model has mixins flattened and a dedicated input and output for every
   * operation.
   */
  default Set<ShapeId> additionalShapes(
      Model model, CSharpSettings settings, ServiceShape service) {
    return Set.of();
  }

  /**
   * Replaces the generated client and server surface of {@code service}, for a protocol this
   * integration supplies. Shapes, schemas, and operations are still generated as usual. At most one
   * integration may provide a service generator for a service.
   */
  default Optional<CSharpServiceGenerator> serviceGenerator(
      GenerationContext context, ServiceShape service) {
    return Optional.empty();
  }

  /** Endpoint rule functions this integration implements, beyond the standard library. */
  default List<EndpointFunction> endpointFunctions() {
    return List.of();
  }

  /** Endpoint rule built-ins this integration binds to client configuration. */
  default List<EndpointBuiltIn> endpointBuiltIns() {
    return List.of();
  }

  /**
   * Auth scheme names used in endpoint {@code authSchemes} properties, mapped to the shape id of
   * the auth trait the client's schemes are keyed by.
   */
  default Map<String, String> endpointAuthSchemeIds() {
    return Map.of();
  }

  /**
   * Properties of the service's modeled auth schemes on endpoints whose rules set no {@code
   * authSchemes}, and for the properties an endpoint's auth scheme of the same id leaves out.
   */
  default List<EndpointDefaultAuthScheme> endpointDefaultAuthSchemes(ServiceShape service) {
    return List.of();
  }

  /**
   * C# expressions of type {@code IClientInterceptor} to attach to {@code operation}'s binding.
   * They run after the client's interceptors on the request side and before them on the response
   * side, for this operation only. Expressions from all integrations are combined in integration
   * order.
   *
   * <p>Each expression is emitted in every client constructor and evaluated once per client
   * instance. In scope there: {@code config} (the non-null {@code {Service}ClientConfig}; read
   * values from it, do not capture it), {@code serviceProtocol}, {@code this.runtime}, {@code
   * this.environment}, and static members such as schema accessors. Constructor parameters such as
   * {@code endpoint}, {@code httpClient} and {@code runtime} are not in scope in every constructor
   * and must not be used. Render type names with {@code writer} so their namespaces are imported.
   */
  default List<String> clientOperationInterceptors(
      GenerationContext context,
      CSharpWriter writer,
      ServiceShape service,
      OperationShape operation) {
    return List.of();
  }
}
