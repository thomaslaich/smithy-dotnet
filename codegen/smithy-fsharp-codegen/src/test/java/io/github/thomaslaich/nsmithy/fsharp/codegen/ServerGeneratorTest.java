package io.github.thomaslaich.nsmithy.fsharp.codegen;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.nio.file.Path;
import java.util.List;
import org.junit.jupiter.api.Test;
import software.amazon.smithy.build.MockManifest;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.node.Node;
import software.amazon.smithy.model.node.ObjectNode;

class ServerGeneratorTest {

  private static final Path SERVER = Path.of("Server.g.fs");
  private static final Path OPERATIONS = Path.of("Operations.g.fs");

  /** Stand-ins for the AWS and protocol traits packages, which define the real traits. */
  private static final String PROTOCOLS =
      """
      $version: "2"
      namespace aws.protocols

      @trait(selector: "service")
      @protocolDefinition
      structure restJson1 {}
      """;

  private static final String MODEL =
      """
      $version: "2"
      namespace example.cafe

      use aws.protocols#restJson1

      /// A cafe.
      @restJson1
      service Cafe {
          version: "2024-01-01"
          operations: [Order]
      }

      /// Orders a coffee.
      @http(method: "POST", uri: "/orders")
      operation Order {
          input := {
              type: String
          }
          output := {
              @required
              id: String
          }
      }
      """;

  @Test
  void generatesHandlersADefinitionAndExtensions() {
    MockManifest manifest = generate(MODEL, true);
    String server = manifest.expectFileString(SERVER);
    // An operation's handler interface is in Operations.g.fs, which every project compiles.
    String operations = manifest.expectFileString(OPERATIONS);

    assertTrue(operations.contains("namespace Example.Cafe\n"), operations);
    assertTrue(
        operations.contains(
            "abstract OrderAsync: input: global.Example.Cafe.OrderInput * cancellationToken:"
                + " global.System.Threading.CancellationToken ->"
                + " global.System.Threading.Tasks.Task<global.Example.Cafe.OrderOutput>"),
        operations);
    assertTrue(server.contains("namespace Example.Cafe"), server);
    assertTrue(
        server.contains(
            "type ICafeServiceHandler =\n    inherit global.Example.Cafe.IOrderHandler"),
        server);
    assertTrue(server.contains("type CafeServiceDefinition() ="), server);
    // Without generateMcp, the definition carries no MCP metadata.
    assertFalse(server.contains("NSmithy.Server.Mcp"), server);
    assertTrue(server.contains("static member AddCafeServiceHandler<'THandler"), server);
    assertTrue(
        server.contains(
            "static member AddCafeServiceHandler(services:"
                + " global.Microsoft.Extensions.DependencyInjection.IServiceCollection, handler:"
                + " ICafeServiceHandler)"),
        server);
    assertTrue(
        server.contains(
            "factory: global.System.IServiceProvider -> ICafeServiceHandler, ?lifetime:"
                + " global.Microsoft.Extensions.DependencyInjection.ServiceLifetime)"),
        server);
    assertFalse(server.contains("handler :> global.Example.Cafe.IOrderHandler"), server);
    assertTrue(
        server.contains(
            "lifetime: global.Microsoft.Extensions.DependencyInjection.ServiceLifetime)"),
        server);
    assertTrue(
        server.contains("| :? global.Example.Cafe.IOrderHandler as handler -> handler"), server);
    assertTrue(server.contains("static member MapCafeService("), server);
  }

  @Test
  void generateMcpAddsTheMcpMetadataToTheServiceDefinition() {
    String server = generate(MODEL, true, true).expectFileString(SERVER);

    assertTrue(
        server.contains("interface global.NSmithy.Server.Mcp.ISmithyMcpMetadata with"), server);
    assertTrue(server.contains("member _.Prompts = prompts"), server);
    assertTrue(
        server.contains(
            "(global.Example.Cafe.Schemas.OrderSchema.Schema.Id,"
                + " global.NSmithy.Server.Mcp.OperationJsonSchemas("),
        server);
    assertTrue(server.contains("draft/2020-12/schema"), server);
  }

  @Test
  void aHandlerReturnsTheOperationsErrorsInAResult() {
    String model =
        MODEL.replace(
                "        id: String\n    }\n}",
                "        id: String\n    }\n    errors: [SoldOut]\n}")
            + "\n@error(\"client\")\n@httpError(409)\nstructure SoldOut {}\n";
    MockManifest manifest = generate(model, true);
    String operations = manifest.expectFileString(OPERATIONS);
    String server = manifest.expectFileString(SERVER);

    assertTrue(
        operations.contains(
            " global.System.Threading.Tasks.Task<global.Microsoft.FSharp.Core.Result<"
                + "global.Example.Cafe.OrderOutput, OrderError>>"),
        operations);
    // The Error case becomes a faulted task, which the runtime writes without throwing.
    assertTrue(
        server.contains(
            "settle (handler.OrderAsync(input, cancellationToken))"
                + " global.Microsoft.FSharp.Core.Operators.id"
                + " (fun (error: global.Example.Cafe.OrderError) -> error.ToException())"),
        server);
  }

  @Test
  void selectsProtocolsAsFlags() {
    String server = generate(MODEL, true).expectFileString(SERVER);

    assertTrue(server.contains("[<global.System.Flags>]\ntype CafeServiceProtocols ="), server);
    assertTrue(server.contains("| RestJson1 = 1\n    | All = 1"), server);
    assertTrue(server.contains("global.NSmithy.Protocols.RestJson.RestJson1Protocol()"), server);
  }

  @Test
  void aServiceWithoutAServerProtocolHasNoEndpointMapping() {
    String server = generate(MODEL.replace("@restJson1\n", ""), true).expectFileString(SERVER);

    assertTrue(server.contains("type ICafeServiceHandler ="), server);
    assertFalse(server.contains("MapCafeService"), server);
    assertFalse(server.contains("AddSmithyServer"), server);
  }

  @Test
  void operationsCarryTheirEffectiveAuthSchemes() {
    String model =
        """
        $version: "2"
        namespace example.cafe

        use aws.protocols#restJson1

        @restJson1
        @httpBearerAuth
        @httpApiKeyAuth(name: "X-Api-Key", in: "header")
        service Cafe {
            version: "2024-01-01"
            operations: [Order, Menu, Status, Tab]
        }

        @http(method: "POST", uri: "/orders")
        operation Order {}

        @auth([])
        @http(method: "GET", uri: "/menu")
        operation Menu {}

        @optionalAuth
        @http(method: "GET", uri: "/status")
        operation Status {}

        @auth([httpApiKeyAuth])
        @http(method: "GET", uri: "/tab")
        operation Tab {}
        """;
    String server = generate(model, true).expectFileString(SERVER);
    String apiKey = "global.NSmithy.Core.ShapeId.Parse(\"smithy.api#httpApiKeyAuth\")";
    String bearer = "global.NSmithy.Core.ShapeId.Parse(\"smithy.api#httpBearerAuth\")";
    String noAuth = "global.NSmithy.Core.ShapeId.Parse(\"smithy.api#noAuth\")";

    // Without @auth, every scheme on the service applies, in alphabetical order.
    assertTrue(server.contains("authSchemes = [| " + apiKey + "; " + bearer + " |]"), server);
    assertTrue(server.contains("authSchemes = [| " + apiKey + " |]"), server);
    assertTrue(
        server.contains("authSchemes = [| " + apiKey + "; " + bearer + "; " + noAuth + " |]"),
        server);
    // @auth([]) leaves only noAuth, the runtime's default, so the argument is left out.
    assertEquals(3, server.split("authSchemes = ", -1).length - 1, server);
  }

  @Test
  void mapReturnsTheServicesRouteGroup() {
    String server = generate(MODEL, true).expectFileString(SERVER);

    assertTrue(
        server.contains(") : global.Microsoft.AspNetCore.Routing.RouteGroupBuilder ="), server);
  }

  @Test
  void generateServerFalseLeavesTheServerOut() {
    MockManifest manifest = generate(MODEL, false);

    assertFalse(manifest.hasFile(SERVER));
    // The service's operations are not this project's own, so they get no handler interfaces.
    assertFalse(manifest.expectFileString(OPERATIONS).contains("IOrderHandler"));
  }

  private static MockManifest generate(String model, boolean generateServer) {
    return generate(model, generateServer, false);
  }

  private static MockManifest generate(String model, boolean generateServer, boolean generateMcp) {
    Model assembled =
        Model.assembler()
            .addUnparsedModel("protocols.smithy", PROTOCOLS)
            .addUnparsedModel("model.smithy", model)
            .assemble()
            .unwrap();
    ObjectNode settings =
        Node.objectNodeBuilder()
            .withMember("service", "example.cafe#Cafe")
            .withMember("generateServer", generateServer)
            .withMember("generateMcp", generateMcp)
            .build();
    MockManifest manifest = new MockManifest();
    FSharpCodegenPlugin.generate(assembled, FSharpSettings.fromNode(settings), manifest, List.of());
    return manifest;
  }
}
