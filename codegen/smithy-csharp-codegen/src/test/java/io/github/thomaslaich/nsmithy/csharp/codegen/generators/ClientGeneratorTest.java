package io.github.thomaslaich.nsmithy.csharp.codegen.generators;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpSettings;
import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpSymbolProvider;
import io.github.thomaslaich.nsmithy.csharp.codegen.GenerationContext;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpDelegator;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.nio.file.Files;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;
import software.amazon.smithy.build.FileManifest;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.node.Node;
import software.amazon.smithy.model.node.ObjectNode;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.ShapeId;

final class ClientGeneratorTest {

  @TempDir java.nio.file.Path tempDir;

  private static final String MODEL =
      """
      $version: "2"

      namespace example.streaming

      use alloy.proto#grpc
      use smithy.api#streaming

      @grpc
      service StreamingService {
          version: "1"
          operations: [Watch, Upload, Chat]
      }

      operation Watch {
          input := {}
          output := {
              events: ChatEvent
          }
      }

      operation Upload {
          input := {
              events: ChatEvent
          }
          output := {}
      }

      operation Chat {
          input := {
              events: ChatEvent
          }
          output := {
              events: ChatEvent
          }
      }

      @streaming
      union ChatEvent {
          message: MessageEvent
      }

      structure MessageEvent {
          text: String
      }
      """;

  private static final String PROTOCOL_TRAITS =
      """
      $version: "2"

      namespace alloy.proto

      use smithy.api#protocolDefinition
      use smithy.api#trait

      @trait(selector: "service")
      @protocolDefinition
      structure grpc {}
      """;

  @Test
  void streamingOperationsUseAsyncEnumerableSignatures() throws Exception {
    String generated = renderClient();

    assertTrue(
        generated.contains(
            "Task<global::Example.Example.Streaming.WatchOutput>"
                + " WatchAsync(global::Example.Example.Streaming.WatchInput input,"
                + " CancellationToken cancellationToken = default);"),
        generated);
    // An empty input may be left out, through an extension method on the interface; one that
    // carries a stream may not.
    assertTrue(
        generated.contains("public static class StreamingServiceClientExtensions"), generated);
    assertTrue(
        generated.contains(
            "public static Task<global::Example.Example.Streaming.WatchOutput>"
                + " WatchAsync(this IStreamingServiceClient client,"
                + " CancellationToken cancellationToken = default)"),
        generated);
    assertTrue(
        generated.contains(
            "return client.WatchAsync(new global::Example.Example.Streaming.WatchInput(),"
                + " cancellationToken);"),
        generated);
    assertFalse(generated.contains("UploadAsync(this IStreamingServiceClient"), generated);
    assertTrue(
        generated.contains(
            "Task<global::Example.Example.Streaming.UploadOutput>"
                + " UploadAsync(global::Example.Example.Streaming.UploadInput input,"
                + " CancellationToken cancellationToken = default);"),
        generated);
    assertTrue(
        generated.contains(
            "Task<global::Example.Example.Streaming.ChatOutput>"
                + " ChatAsync(global::Example.Example.Streaming.ChatInput input,"
                + " CancellationToken cancellationToken = default);"),
        generated);
    assertFalse(generated.contains("ForOutputEventStreamOperation"), generated);
    assertFalse(generated.contains("Streaming operations are not wired"), generated);
    assertTrue(
        generated.contains(
            "private readonly"
                + " SmithyOperationBinding<global::Example.Example.Streaming.WatchInput,"
                + " global::Example.Example.Streaming.WatchOutput> WatchBinding;"));
    assertTrue(generated.contains("environment.Runtime.InvokeAsync(WatchBinding"), generated);
    assertFalse(generated.contains("SmithyEventStreamOperationInvoker"), generated);
  }

  @Test
  void outputOperationsReturnRuntimeTaskDirectly() throws Exception {
    String generated = renderClient();

    assertTrue(
        generated.contains(
            "return environment.Runtime.InvokeAsync(WatchBinding, input, cancellationToken);"),
        generated);
    assertFalse(generated.contains("return await environment.Runtime.InvokeAsync"), generated);
  }

  private static final String REST_PROTOCOL_TRAITS =
      """
      $version: "2"

      namespace aws.protocols

      use smithy.api#protocolDefinition
      use smithy.api#trait

      @trait(selector: "service")
      @protocolDefinition
      structure restJson1 {}
      """;

  private static final String AUTH_MODEL =
      """
      $version: "2"

      namespace example.auth

      use aws.protocols#restJson1

      @restJson1
      @httpBearerAuth
      @httpApiKeyAuth(name: "x-api-key", in: "header")
      @auth([httpBearerAuth])
      service Secured {
          version: "1"
          operations: [ReadThing, AdminThing]
      }

      @http(method: "GET", uri: "/thing")
      operation ReadThing {
          input := {}
          output := {}
      }

      @auth([httpApiKeyAuth])
      @http(method: "GET", uri: "/admin")
      operation AdminThing {
          input := {}
          output := {}
      }
      """;

  private static final String REST_STREAMING_MODEL =
      """
      $version: "2"

      namespace example.reststreaming

      use aws.protocols#restJson1
      use smithy.api#streaming

      @restJson1
      service StreamingService {
          version: "1"
          operations: [Watch]
      }

      @http(method: "GET", uri: "/watch")
      operation Watch {
          input := {}
          output := {
              @httpPayload
              events: ChatEvent
          }
      }

      @streaming
      union ChatEvent {
          message: MessageEvent
      }

      structure MessageEvent {
          text: String
      }
      """;

  private static final String ENDPOINT_MODEL =
      """
      $version: "2"

      namespace example.endpoint

      use aws.protocols#restJson1

      @restJson1
      service EndpointService {
          version: "1"
          operations: [GetData]
      }

      @endpoint(hostPrefix: "{account}.data.")
      @http(method: "POST", uri: "/data")
      operation GetData {
          input := {
              @required
              @hostLabel
              account: String
          }
          output := {}
      }
      """;

  private static final String VERSIONED_RPC_PROTOCOL_TRAITS =
      """
      $version: "2"

      namespace smithy.protocols

      use smithy.api#protocolDefinition
      use smithy.api#trait

      list HttpVersions { member: String }

      @trait(selector: "service")
      @protocolDefinition
      structure rpcv2Cbor {
          http: HttpVersions
          eventStreamHttp: HttpVersions
      }
      """;

  private static final String VERSIONED_RPC_MODEL =
      """
      $version: "2"

      namespace example.versioned

      use smithy.protocols#rpcv2Cbor

      @rpcv2Cbor(http: ["h2", "http/1.1"])
      service VersionedService {
          version: "1"
          operations: [Ping]
      }

      operation Ping {
          input := {}
          output := {}
      }
      """;

  private static final String VERSIONED_STREAMING_RPC_MODEL =
      """
      $version: "2"

      namespace example.versionedstream

      use smithy.api#streaming
      use smithy.protocols#rpcv2Cbor

      @rpcv2Cbor(http: ["http/1.1", "h2"], eventStreamHttp: ["h2"])
      service VersionedStreamingService {
          version: "1"
          operations: [Watch]
      }

      operation Watch {
          input := {}
          output := { events: Events }
      }

      @streaming
      union Events { message: Message }

      structure Message { value: String }
      """;

  @Test
  void restJson1EventStreamOperationsAreBoundThroughSharedRuntime() throws Exception {
    String generated =
        renderClient(
            REST_PROTOCOL_TRAITS,
            REST_STREAMING_MODEL,
            "example.reststreaming#StreamingService",
            "Example.RestStreaming");

    assertTrue(
        generated.contains(
            "private readonly"
                + " SmithyOperationBinding<global::Example.Example.Reststreaming.WatchInput,"
                + " global::Example.Example.Reststreaming.WatchOutput> WatchBinding;"),
        generated);
    assertTrue(
        generated.contains(
            "this.WatchBinding ="
                + " environment.Bind(global::Example.Example.Reststreaming.Schemas.WatchSchema.Schema"),
        generated);
    assertTrue(generated.contains("environment.Runtime.InvokeAsync(WatchBinding"), generated);
    assertFalse(generated.contains("Event-stream operations are not supported"), generated);
  }

  @Test
  void operationBindingsExpandModeledHostLabels() throws Exception {
    String generated =
        renderClient(
            REST_PROTOCOL_TRAITS,
            ENDPOINT_MODEL,
            "example.endpoint#EndpointService",
            "Example.Endpoint");

    assertTrue(
        generated.contains(
            "static input => SmithyHostPrefix.Expand(\"{account}.data.\", new"
                + " SmithyHostLabel(\"account\", input.Account))"),
        generated);
  }

  @Test
  void modeledHttpPreferencesConfigureOwnedClientWithDowngrade() throws Exception {
    String generated =
        renderClient(
            VERSIONED_RPC_PROTOCOL_TRAITS,
            VERSIONED_RPC_MODEL,
            "example.versioned#VersionedService",
            "Example.Versioned");

    assertTrue(
        generated.contains(
            "new"
                + " SmithyHttpVersionPreference(HttpVersion.Version20,"
                + " allowDowngrade: true)"),
        generated);
  }

  @Test
  void modeledHttpPreferencesConfigureGeneratedDiClient() throws Exception {
    String generated =
        renderDependencyInjection(
            VERSIONED_RPC_PROTOCOL_TRAITS,
            VERSIONED_RPC_MODEL,
            "example.versioned#VersionedService",
            "Example.Versioned");

    assertTrue(
        generated.contains(
            "new SmithyHttpVersionPreference(HttpVersion.Version20," + " allowDowngrade: true));"),
        generated);
    assertTrue(
        generated.indexOf("SmithyHttpClientEnvironment.ConfigureHttpClient(client,")
            < generated.indexOf("configureClient?.Invoke(client);"),
        generated);
  }

  @Test
  void eventStreamHttpPreferencesWinForStreamingClients() throws Exception {
    String generated =
        renderClient(
            VERSIONED_RPC_PROTOCOL_TRAITS,
            VERSIONED_STREAMING_RPC_MODEL,
            "example.versionedstream#VersionedStreamingService",
            "Example.VersionedStream");

    assertTrue(
        generated.contains(
            "new"
                + " SmithyHttpVersionPreference(HttpVersion.Version20,"
                + " allowDowngrade: false)"),
        generated);
  }

  @Test
  void operationBindingsCarryEffectiveAuthSchemes() throws Exception {
    String generated =
        renderClient(REST_PROTOCOL_TRAITS, AUTH_MODEL, "example.auth#Secured", "Example.Auth");

    assertTrue(
        generated.contains(
            "ModeledAuthSchemes = new string[] { \"smithy.api#httpBearerAuth\","
                + " \"smithy.api#httpApiKeyAuth\" };"),
        generated);
    // ReadThing inherits the service's explicitly selected default.
    assertTrue(
        containsIgnoringWhitespace(
            generated,
            "environment.Bind(global::Example.Example.Auth.Schemas.ReadThingSchema.Schema,"
                + " new string[] { \"smithy.api#httpBearerAuth\" });"),
        generated);
    // AdminThing's @auth trait overrides the service default.
    assertTrue(
        containsIgnoringWhitespace(
            generated,
            "environment.Bind(global::Example.Example.Auth.Schemas.AdminThingSchema.Schema,"
                + " new string[] { \"smithy.api#httpApiKeyAuth\" });"),
        generated);
  }

  private static final String PAGINATED_MODEL =
      """
      $version: "2"

      namespace example.pages

      use aws.protocols#restJson1

      @restJson1
      @paginated(inputToken: "nextToken", outputToken: "nextToken", pageSize: "pageSize")
      service Catalog {
          version: "1"
          operations: [ListThings, GetThing]
      }

      @readonly
      @paginated(items: "items")
      @http(method: "GET", uri: "/things")
      operation ListThings {
          input := {
              @httpQuery("nextToken")
              nextToken: String

              @httpQuery("pageSize")
              pageSize: Integer
          }
          output := {
              nextToken: String

              @required
              items: Things
          }
      }

      @readonly
      @http(method: "GET", uri: "/things/{id}")
      operation GetThing {
          input := {
              @required
              @httpLabel
              id: String
          }
          output := {
              name: String
          }
      }

      list Things {
          member: Thing
      }

      structure Thing {
          @required
          name: String
      }
      """;

  @Test
  void aPaginatorNamedLikeAnotherOperationIsLeftOut() throws Exception {
    String model =
        PAGINATED_MODEL.replace(
                "operations: [ListThings, GetThing]",
                "operations: [ListThings, GetThing, ListThingsItems]")
            + """

            @readonly
            @http(method: "GET", uri: "/things/items")
            operation ListThingsItems {
                input := {}
                output := {}
            }
            """;
    String generated =
        renderClient(REST_PROTOCOL_TRAITS, model, "example.pages#Catalog", "Example.Pages");

    assertTrue(generated.contains("ListThingsPagesAsync("), generated);
    assertFalse(
        generated.contains("IAsyncEnumerable<global::Example.Example.Pages.Thing>"), generated);
  }

  @Test
  void aMapTokenEndsThePagesWhenEmpty() throws Exception {
    String model =
        PAGINATED_MODEL
                .replace(
                    "$version: \"2\"\n",
                    "$version: \"2\"\n"
                        + "metadata suppressions = [{ id: \"PaginatedTrait\", namespace: \"*\""
                        + " }]\n")
                .replace("@httpQuery(\"nextToken\")", "@httpQueryParams")
                .replace("nextToken: String", "nextToken: Token")
            + """

            map Token {
                key: String
                value: String
            }
            """;
    String generated =
        renderClient(REST_PROTOCOL_TRAITS, model, "example.pages#Catalog", "Example.Pages");

    assertTrue(generated.contains("while (token is { Count: > 0 })"), generated);
  }

  @Test
  void paginatedOperationsGeneratePagesAndItemsPaginators() throws Exception {
    String generated =
        renderClient(
            REST_PROTOCOL_TRAITS, PAGINATED_MODEL, "example.pages#Catalog", "Example.Pages");

    // Pages paginator: repeats the call while the response carries a token.
    assertTrue(
        generated.contains(
            "IAsyncEnumerable<global::Example.Example.Pages.ListThingsOutput>"
                + " ListThingsPagesAsync(global::Example.Example.Pages.ListThingsInput input,"
                + " CancellationToken cancellationToken = default);"),
        generated);
    // The paginators of an operation whose input may be left out get the overloads too.
    assertTrue(
        generated.contains(
            "ListThingsPagesAsync(this ICatalogClient client,"
                + " CancellationToken cancellationToken = default)"),
        generated);
    assertTrue(
        generated.contains(
            "return client.ListThingsItemsAsync(new"
                + " global::Example.Example.Pages.ListThingsInput(), cancellationToken);"),
        generated);
    assertTrue(generated.contains("input = input with { NextToken = token };"), generated);
    assertTrue(generated.contains("while (!string.IsNullOrEmpty(token))"), generated);

    // Items paginator: flattens the pages' list member.
    assertTrue(
        generated.contains(
            "IAsyncEnumerable<global::Example.Example.Pages.Thing>"
                + " ListThingsItemsAsync(global::Example.Example.Pages.ListThingsInput input,"
                + " CancellationToken cancellationToken = default);"),
        generated);
    assertTrue(generated.contains("foreach (var item in items)"), generated);
    assertTrue(generated.contains("using System.Collections.Generic;"), generated);
    assertTrue(generated.contains("using System.Threading;"), generated);
    assertTrue(generated.contains("using System.Runtime.CompilerServices;"), generated);
    assertTrue(
        generated.contains("[EnumeratorCancellation] CancellationToken cancellationToken"),
        generated);
    assertFalse(generated.contains("System.Collections.Generic.IAsyncEnumerable<"), generated);
    assertFalse(
        generated.contains("System.Threading.CancellationToken cancellationToken"), generated);

    // Unpaginated operations get no paginators.
    assertFalse(generated.contains("GetThingPagesAsync"), generated);
    // A required member keeps the input mandatory.
    assertTrue(
        generated.contains(
            "GetThingAsync(global::Example.Example.Pages.GetThingInput input,"
                + " CancellationToken cancellationToken = default);"),
        generated);
    assertFalse(generated.contains("GetThingAsync(this ICatalogClient"), generated);
  }

  @Test
  void endpointConstructorCopiesCallerConfig() throws Exception {
    String generated = renderClient();

    // The endpoint constructor must never mutate the caller's config instance.
    assertTrue(
        generated.contains(
            "var copy = config is null ? new StreamingServiceClientConfig() : new"
                + " StreamingServiceClientConfig(config);"),
        generated);
    assertTrue(
        generated.contains(
            "public StreamingServiceClientConfig(StreamingServiceClientConfig source) :"
                + " base(source) { }"),
        generated);
  }

  @Test
  void publicConstructorsDelegateToOnePrivateBindingConstructor() throws Exception {
    String generated = renderClient();

    // Operations are bound once, in the private constructor; the public ones only create the
    // environment.
    int bindings = generated.split("Binding;", -1).length - 1;
    assertTrue(bindings > 0, generated);
    assertEquals(bindings, generated.split("= environment\\.Bind\\(", -1).length - 1, generated);
    assertEquals(1, generated.split("environment\\.Dispose\\(\\);\\s*throw;", -1).length - 1);
    assertTrue(
        generated.contains(
            "private StreamingServiceClient(SmithyHttpClientEnvironment environment)"),
        generated);
    assertTrue(generated.contains(": this(CreateEnvironment(config, null))"), generated);
    assertFalse(generated.contains("SmithyClientRuntime runtime;"), generated);
  }

  private static boolean containsIgnoringWhitespace(String actual, String expected) {
    return actual.replaceAll("\\s+", "").contains(expected.replaceAll("\\s+", ""));
  }

  private String renderClient() throws Exception {
    return renderClient(
        PROTOCOL_TRAITS, MODEL, "example.streaming#StreamingService", "Example.Streaming");
  }

  private String renderClient(
      String protocolTraits, String serviceModel, String serviceId, String writerNamespace)
      throws Exception {
    Model model =
        Model.assembler()
            .addUnparsedModel("protocol-traits.smithy", protocolTraits)
            .addUnparsedModel("model.smithy", serviceModel)
            .assemble()
            .unwrap();
    CSharpSettings settings =
        CSharpSettings.fromNode(
            ObjectNode.builder()
                .withMember("service", Node.from(serviceId))
                .withMember("baseNamespace", Node.from("Example"))
                .build());
    var symbolProvider = new CSharpSymbolProvider(model, settings);
    var manifest =
        FileManifest.create(
            Files.createDirectory(tempDir.resolve("manifest-" + serviceId.replace('#', '-'))));
    var context =
        GenerationContext.builder()
            .model(model)
            .settings(settings)
            .symbolProvider(symbolProvider)
            .fileManifest(manifest)
            .writerDelegator(new CSharpDelegator(manifest, symbolProvider, model, settings))
            .build();
    var writer =
        new CSharpWriter.CSharpWriterFactory(context.model(), context.settings())
            .apply("test.g.cs", writerNamespace);
    var service = model.expectShape(ShapeId.from(serviceId), ServiceShape.class);

    new ClientGenerator(context, writer, service).run();

    return writer.toString();
  }

  private String renderDependencyInjection(
      String protocolTraits, String serviceModel, String serviceId, String writerNamespace)
      throws Exception {
    Model model =
        Model.assembler()
            .addUnparsedModel("protocol-traits.smithy", protocolTraits)
            .addUnparsedModel("model.smithy", serviceModel)
            .assemble()
            .unwrap();
    CSharpSettings settings =
        CSharpSettings.fromNode(
            ObjectNode.builder()
                .withMember("service", Node.from(serviceId))
                .withMember("baseNamespace", Node.from("Example"))
                .build());
    var symbolProvider = new CSharpSymbolProvider(model, settings);
    var manifest =
        FileManifest.create(
            Files.createDirectory(tempDir.resolve("di-" + serviceId.replace('#', '-'))));
    var context =
        GenerationContext.builder()
            .model(model)
            .settings(settings)
            .symbolProvider(symbolProvider)
            .fileManifest(manifest)
            .writerDelegator(new CSharpDelegator(manifest, symbolProvider, model, settings))
            .build();
    var writer =
        new CSharpWriter.CSharpWriterFactory(context.model(), context.settings())
            .apply("test.g.cs", writerNamespace);
    var service = model.expectShape(ShapeId.from(serviceId), ServiceShape.class);

    new ClientDependencyInjectionGenerator(context, writer, service).run();

    return writer.toString();
  }
}
