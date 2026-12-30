package io.github.thomaslaich.nsmithy.csharp.codegen;

import io.github.thomaslaich.nsmithy.codegen.core.CodegenModel;
import io.github.thomaslaich.nsmithy.codegen.core.GeneratedCodeFormatter;
import io.github.thomaslaich.nsmithy.codegen.core.OwnedShapes;
import io.github.thomaslaich.nsmithy.codegen.core.ShapeClosures;
import io.github.thomaslaich.nsmithy.codegen.core.ShapeManifest;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpIntegration;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import java.util.ServiceLoader;
import java.util.Set;
import java.util.TreeSet;
import java.util.function.BiConsumer;
import software.amazon.smithy.build.FileManifest;
import software.amazon.smithy.build.PluginContext;
import software.amazon.smithy.build.SmithyBuildPlugin;
import software.amazon.smithy.codegen.core.CodegenException;
import software.amazon.smithy.codegen.core.directed.CodegenDirector;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.utils.SmithyUnstableApi;

@SmithyUnstableApi
public final class CSharpCodegenPlugin implements SmithyBuildPlugin {

  @Override
  public String getName() {
    return "csharp-codegen";
  }

  @Override
  public void execute(PluginContext context) {
    execute(context, GeneratedCodeFormatter::format);
  }

  /** Runs the plugin with {@code formatter}, which tests replace. */
  void execute(PluginContext context, BiConsumer<String, List<String>> formatter) {
    CSharpSettings settings = CSharpSettings.fromNode(context.getSettings());
    List<CSharpIntegration> integrations = new ArrayList<>();
    ServiceLoader.load(CSharpIntegration.class, CodegenDirector.class.getClassLoader())
        .forEach(integrations::add);

    generate(context.getModel(), settings, context.getFileManifest(), integrations);

    if (settings.formatGeneratedCode()) {
      formatGeneratedCode(context.getFileManifest().getBaseDir(), formatter);
    }
  }

  /** Runs directed codegen for {@code settings} with the given integrations. */
  static void generate(
      Model sourceModel,
      CSharpSettings settings,
      FileManifest manifest,
      List<CSharpIntegration> integrations) {
    Model model =
        CodegenModel.prepare(
            sourceModel,
            settings.service(),
            settings.attachValidationException(),
            settings.generateClient(),
            settings.generateServer(),
            settings.ownedSources(),
            settings.providedShapes());
    CodegenDirector<CSharpWriter, CSharpIntegration, GenerationContext, CSharpSettings> runner =
        new CodegenDirector<>();

    runner.settings(settings);
    runner.directedCodegen(new DirectedCSharpCodegen());
    runner.fileManifest(manifest);
    runner.model(model);
    runner.integrationClass(CSharpIntegration.class);
    runner.integrationFinder(() -> integrations);

    Optional<ServiceShape> service =
        settings.service().map(id -> model.expectShape(id, ServiceShape.class));
    Set<ShapeId> additionalShapes =
        service
            .map(shape -> additionalShapes(model, settings, shape, integrations))
            .orElseGet(TreeSet::new);
    Set<ShapeId> owned = OwnedShapes.of(model, settings.ownedSources());
    settings.providedShapes().check(model, service, owned, settings.generateServer());
    if (settings.generatesOwnedShapes()) {
      if (!ShapeClosures.configureOwned(runner, service, owned, additionalShapes)) {
        // Nothing to generate; the empty manifest still tells consumers this project owns nothing.
        new ShapeManifest(ShapeManifest.CSHARP_GENERATOR)
            .write(manifest, settings.providedShapes());
        return;
      }
    } else {
      ShapeClosures.configure(runner, model, service, settings.closure(), additionalShapes);
    }

    runner.run();
  }

  private static Set<ShapeId> additionalShapes(
      Model model,
      CSharpSettings settings,
      ServiceShape service,
      List<CSharpIntegration> integrations) {
    Set<ShapeId> shapes = new TreeSet<>();
    for (CSharpIntegration integration : integrations) {
      for (ShapeId id : integration.additionalShapes(model, settings, service)) {
        if (model.getShape(id).isEmpty()) {
          throw new CodegenException(
              "C# integration "
                  + integration.name()
                  + " adds shape "
                  + id
                  + " to "
                  + service.getId()
                  + ", but the model has no such shape.");
        }
        shapes.add(id);
      }
    }
    return shapes;
  }

  private static void formatGeneratedCode(
      Path outputDir, BiConsumer<String, List<String>> formatter) {
    formatter.accept(
        "csharpier",
        List.of(
            "format",
            "--include-generated",
            "--ignore-path",
            GeneratedCodeFormatter.NULL_DEVICE,
            outputDir.toAbsolutePath().toString()));
  }
}
