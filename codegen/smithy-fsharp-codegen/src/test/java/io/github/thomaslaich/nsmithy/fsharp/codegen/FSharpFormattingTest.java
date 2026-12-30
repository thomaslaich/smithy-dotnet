package io.github.thomaslaich.nsmithy.fsharp.codegen;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.stream.Stream;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;
import software.amazon.smithy.build.FileManifest;
import software.amazon.smithy.build.PluginContext;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.node.Node;
import software.amazon.smithy.model.node.ObjectNode;

/** The {@code formatGeneratedCode} setting of the F# plugin. */
class FSharpFormattingTest {

  private static final ObjectNode SETTINGS =
      Node.objectNode().withMember("service", "example.club#Club");

  @TempDir Path directory;

  @Test
  void unsetDoesNotFormat() throws IOException {
    assertTrue(formatterCalls(SETTINGS).isEmpty());
  }

  @Test
  void falseDoesNotFormat() throws IOException {
    assertTrue(formatterCalls(SETTINGS.withMember("formatGeneratedCode", false)).isEmpty());
  }

  @Test
  void trueFormatsTheGeneratedFiles() throws IOException {
    List<List<String>> calls = formatterCalls(SETTINGS.withMember("formatGeneratedCode", true));

    assertEquals(1, calls.size());
    assertEquals("fantomas", calls.getFirst().getFirst());
    List<String> arguments = calls.getFirst().subList(1, calls.getFirst().size());
    assertFalse(arguments.isEmpty());
    assertTrue(arguments.stream().allMatch(file -> Files.isRegularFile(Path.of(file))));
  }

  /** Runs the plugin and returns the formatter commands it asked for. */
  private List<List<String>> formatterCalls(ObjectNode settings) throws IOException {
    Model model =
        Model.assembler()
            .addUnparsedModel(
                "club.smithy",
                """
                $version: "2"
                namespace example.club
                service Club { operations: [Join] }
                operation Join { input := { name: String } }
                """)
            .assemble()
            .unwrap();
    List<List<String>> calls = new ArrayList<>();
    new FSharpCodegenPlugin()
        .execute(
            PluginContext.builder()
                .model(model)
                .settings(settings)
                .fileManifest(FileManifest.create(directory))
                .build(),
            (tool, arguments) ->
                calls.add(Stream.concat(Stream.of(tool), arguments.stream()).toList()));
    try (Stream<Path> files = Files.walk(directory)) {
      assertTrue(files.anyMatch(file -> file.toString().endsWith(".fs")));
    }
    return calls;
  }
}
