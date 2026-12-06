package io.github.thomaslaich.nsmithy.csharp.codegen;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpIntegration;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpProtocol;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientConfigProperty;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientOperationInterceptor;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientOperationInterceptor.Argument;
import java.nio.file.Path;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;
import software.amazon.smithy.build.MockManifest;
import software.amazon.smithy.codegen.core.CodegenException;
import software.amazon.smithy.codegen.core.Symbol;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.node.Node;
import software.amazon.smithy.model.node.ObjectNode;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ServiceShape;

class ClientOperationInterceptorsIntegrationTest {

  private static final String PROTOCOL_TRAIT =
      """
      $version: "2"
      namespace smithy.protocols

      @trait(selector: "service")
      @protocolDefinition
      structure rpcv2Cbor {}
      """;

  private static final String MODEL =
      """
      $version: "2"
      namespace example.messaging

      use smithy.protocols#rpcv2Cbor

      @rpcv2Cbor
      service Messaging {
          version: "2024-01-01"
          operations: [Send, Receive]
      }

      operation Send {
          input := { text: String }
      }

      operation Receive {
          output := { text: String }
      }
      """;

  private static final Symbol SEND_INTERCEPTOR = CSharpProtocol.runtimeType("Acme.SendInterceptor");
  private static final Symbol FIRST = CSharpProtocol.runtimeType("Acme.FirstInterceptor");
  private static final Symbol SECOND = CSharpProtocol.runtimeType("Acme.SecondInterceptor");
  private static final ClientConfigProperty PAYLOAD_KEY =
      new ClientConfigProperty(
          "PayloadKey",
          CSharpProtocol.runtimeType("System.String").toBuilder()
              .putProperty(SymbolProperties.IS_NULLABLE, true)
              .build(),
          "The key payloads are signed with.");

  @Test
  void anIntegrationAttachesInterceptorsToOneOperation() {
    String client =
        generateClient(
            List.of(new SendInterceptors(ClientOperationInterceptor.of(SEND_INTERCEPTOR))));

    List<String> send = bindings(client, "Send");
    List<String> receive = bindings(client, "Receive");
    assertFalse(send.isEmpty(), client);
    assertEquals(send.size(), receive.size(), client);
    send.forEach(binding ->
        assertTrue(binding.endsWith(", interceptors: [new SendInterceptor()]);"), binding));
    receive.forEach(binding -> assertFalse(binding.contains("interceptors:"), binding));
    assertTrue(client.contains("using Acme;"), client);
  }

  @Test
  void interceptorsFromSeveralIntegrationsKeepIntegrationOrder() {
    String client =
        generateClient(
            List.of(
                new SendInterceptors(ClientOperationInterceptor.of(FIRST)),
                new SendInterceptors(ClientOperationInterceptor.of(SECOND))));

    bindings(client, "Send")
        .forEach(binding ->
            assertTrue(
                binding.endsWith(
                    ", interceptors: [new FirstInterceptor(), new SecondInterceptor()]);"),
                binding));
  }

  @Test
  void argumentsAreRenderedByKind() {
    String client =
        generateClient(
            List.of(
                new SendInterceptors(
                    ClientOperationInterceptor.of(
                        SEND_INTERCEPTOR,
                        Argument.string("say \"hi\"\n"),
                        Argument.bool(true),
                        Argument.integer(42),
                        Argument.operationSchema()))));

    bindings(client, "Send")
        .forEach(binding ->
            assertTrue(
                binding.endsWith(
                    ", interceptors: [new SendInterceptor(\"say \\\"hi\\\"\\n\", true, 42,"
                        + " global::Example.Messaging.Schemas.SendSchema.Schema)]);"),
                binding));
  }

  @Test
  void aGenericInterceptorIsClosedOverTheOperationTypes() {
    String client =
        generateClient(
            List.of(new SendInterceptors(ClientOperationInterceptor.genericOf(SEND_INTERCEPTOR))));

    bindings(client, "Send")
        .forEach(binding ->
            assertTrue(
                binding.endsWith(
                    ", interceptors: [new SendInterceptor<SendInput, SendOutput>()]);"),
                binding));
  }

  @Test
  void aConfigPropertyIsDeclaredCopiedAndReadByInterceptors() {
    String client =
        generateClient(
            List.of(
                new ConfigProperties(PAYLOAD_KEY),
                new SendInterceptors(
                    ClientOperationInterceptor.of(
                        SEND_INTERCEPTOR, Argument.config(PAYLOAD_KEY)))));

    assertTrue(client.contains("public String? PayloadKey { get; set; }"), client);
    assertTrue(client.contains("The key payloads are signed with."), client);
    assertTrue(client.contains("PayloadKey = source.PayloadKey;"), client);
    bindings(client, "Send")
        .forEach(binding ->
            assertTrue(
                binding.endsWith(", interceptors: [new SendInterceptor(config.PayloadKey)]);"),
                binding));
  }

  @Test
  void readingAnUndeclaredConfigPropertyFails() {
    var integration =
        new SendInterceptors(
            ClientOperationInterceptor.of(SEND_INTERCEPTOR, Argument.config(PAYLOAD_KEY)));

    var error = assertThrows(CodegenException.class, () -> generateClient(List.of(integration)));
    assertTrue(error.getMessage().contains("'PayloadKey'"), error.getMessage());
  }

  @Test
  void aConfigPropertyDeclaredTwiceFails() {
    var error =
        assertThrows(
            CodegenException.class,
            () ->
                generateClient(
                    List.of(new ConfigProperties(PAYLOAD_KEY), new ConfigProperties(PAYLOAD_KEY))));
    assertTrue(error.getMessage().contains("'PayloadKey'"), error.getMessage());
  }

  @Test
  void aConfigPropertyMustNotHideABaseConfigMember() {
    var endpoint =
        new ClientConfigProperty("Endpoint", CSharpProtocol.runtimeType("System.String"), null);

    var error =
        assertThrows(
            CodegenException.class, () -> generateClient(List.of(new ConfigProperties(endpoint))));
    assertTrue(error.getMessage().contains("'Endpoint'"), error.getMessage());
  }

  @Test
  void aConfigPropertyNameMustBePascalCase() {
    var type = CSharpProtocol.runtimeType("System.String");

    // Keywords and the copy constructor's parameter are lowercase, so PascalCase excludes them.
    for (String name : List.of("class", "source", "payloadKey", "_Key", "Payload-Key", "")) {
      assertThrows(
          IllegalArgumentException.class, () -> new ClientConfigProperty(name, type, null), name);
    }
  }

  @Test
  void withoutContributionsTheClientAndConfigAreUnchanged() {
    String plain = generateClient(List.of(new PlainIntegration()));

    assertFalse(plain.contains("interceptors:"), plain);
    assertEquals(generateClient(List.of()), plain);
  }

  private static List<String> bindings(String client, String operation) {
    Matcher matcher =
        Pattern.compile("this\\." + operation + "Binding = new [^;]*;", Pattern.DOTALL)
            .matcher(client);
    return matcher.results().map(m -> m.group()).toList();
  }

  private static String generateClient(List<CSharpIntegration> integrations) {
    Model model =
        Model.assembler()
            .addUnparsedModel("protocol.smithy", PROTOCOL_TRAIT)
            .addUnparsedModel("messaging.smithy", MODEL)
            .assemble()
            .unwrap();
    CSharpSettings settings =
        CSharpSettings.fromNode(
            ObjectNode.builder()
                .withMember("service", Node.from("example.messaging#Messaging"))
                .withMember("baseNamespace", Node.from(""))
                .build());
    MockManifest manifest = new MockManifest();

    CSharpCodegenPlugin.generate(model, settings, manifest, integrations);
    return manifest.expectFileString(Path.of("Example/Messaging/Messaging.Client.g.cs"));
  }

  private static final class SendInterceptors implements CSharpIntegration {
    private final ClientOperationInterceptor interceptor;

    SendInterceptors(ClientOperationInterceptor interceptor) {
      this.interceptor = interceptor;
    }

    @Override
    public String name() {
      return "send-interceptors-" + System.identityHashCode(this);
    }

    @Override
    public List<ClientOperationInterceptor> clientOperationInterceptors(
        GenerationContext context, ServiceShape service, OperationShape operation) {
      return operation.getId().getName().equals("Send") ? List.of(interceptor) : List.of();
    }
  }

  private static final class ConfigProperties implements CSharpIntegration {
    private final ClientConfigProperty property;

    ConfigProperties(ClientConfigProperty property) {
      this.property = property;
    }

    @Override
    public String name() {
      return "config-properties-" + System.identityHashCode(this);
    }

    @Override
    public List<ClientConfigProperty> clientConfigProperties(
        GenerationContext context, ServiceShape service) {
      return List.of(property);
    }
  }

  private static final class PlainIntegration implements CSharpIntegration {}
}
