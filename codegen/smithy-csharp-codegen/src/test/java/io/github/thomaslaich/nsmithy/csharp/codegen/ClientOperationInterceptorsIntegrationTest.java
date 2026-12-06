package io.github.thomaslaich.nsmithy.csharp.codegen;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpIntegration;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.nio.file.Path;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;
import software.amazon.smithy.build.MockManifest;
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

  @Test
  void anIntegrationAttachesInterceptorsToOneOperation() {
    String client = generateClient(List.of(new SendInterceptors("new SendInterceptor()")));

    List<String> send = bindings(client, "Send");
    List<String> receive = bindings(client, "Receive");
    assertFalse(send.isEmpty(), client);
    assertEquals(send.size(), receive.size(), client);
    send.forEach(binding ->
        assertTrue(binding.endsWith(", interceptors: [new SendInterceptor()]);"), binding));
    receive.forEach(binding -> assertFalse(binding.contains("interceptors:"), binding));
  }

  @Test
  void interceptorsFromSeveralIntegrationsKeepIntegrationOrder() {
    String client =
        generateClient(
            List.of(
                new SendInterceptors("new FirstInterceptor()"),
                new SendInterceptors("new SecondInterceptor()")));

    bindings(client, "Send")
        .forEach(binding ->
            assertTrue(
                binding.endsWith(
                    ", interceptors: [new FirstInterceptor(), new SecondInterceptor()]);"),
                binding));
  }

  @Test
  void withoutInterceptorsBindingsHaveNoInterceptorsArgument() {
    String client = generateClient(List.of(new PlainIntegration()));

    assertFalse(client.contains("interceptors:"), client);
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
    private final String expression;

    SendInterceptors(String expression) {
      this.expression = expression;
    }

    @Override
    public String name() {
      return "send-interceptors-" + System.identityHashCode(this);
    }

    @Override
    public List<String> clientOperationInterceptors(
        GenerationContext context,
        CSharpWriter writer,
        ServiceShape service,
        OperationShape operation) {
      return operation.getId().getName().equals("Send") ? List.of(expression) : List.of();
    }
  }

  private static final class PlainIntegration implements CSharpIntegration {}
}
