/* Names a model declares that can hide the types generated files refer to. */
package io.github.thomaslaich.nsmithy.csharp.codegen.writer;

import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpNaming;
import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpSettings;
import io.github.thomaslaich.nsmithy.csharp.codegen.generators.SchemaGenerator;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import software.amazon.smithy.model.Model;

/**
 * Computed once per model, since every generated file needs these names. They count even for files
 * that never use the declarations.
 */
final class ReservedModelNames {
  private final Map<String, Set<String>> typeNamesByNamespace = new HashMap<>();
  private final Map<String, Set<String>> visibleTypeNames = new HashMap<>();
  private final Set<String> namespaceSegments;

  ReservedModelNames(Model model, CSharpSettings settings) {
    Map<String, String> csharpNamespaces = new HashMap<>();
    model
        .shapes()
        .filter(shape -> !shape.isMemberShape())
        .forEach(shape -> {
          String namespace =
              csharpNamespaces.computeIfAbsent(
                  shape.getId().getNamespace(), settings::csharpNamespace);
          Set<String> names =
              typeNamesByNamespace.computeIfAbsent(namespace, ignored -> new HashSet<>());
          String name = CSharpNaming.typeName(shape.getId().getName());
          names.add(name);
          names.add(name + "Schema");
          if (shape.isServiceShape()) {
            names.add(name + "Client");
            names.add(name + "ClientConfig");
          }
        });

    Set<String> segments = new HashSet<>();
    // Every model namespace has a child Schemas namespace, which hides the runtime Schemas type.
    segments.add(SchemaGenerator.SCHEMAS_NAMESPACE);
    for (String namespace : typeNamesByNamespace.keySet()) {
      segments.addAll(List.of(namespace.split("\\.")));
    }
    namespaceSegments = Collections.unmodifiableSet(segments);
  }

  /** Segments of every model namespace, which can hide imported types during C# name lookup. */
  Set<String> namespaceSegments() {
    return namespaceSegments;
  }

  /** Types declared in {@code namespace} or a parent of it. */
  Set<String> visibleTypeNames(String namespace) {
    return visibleTypeNames.computeIfAbsent(namespace, this::collectVisibleTypeNames);
  }

  private Set<String> collectVisibleTypeNames(String namespace) {
    Set<String> visible = new HashSet<>();
    typeNamesByNamespace.forEach((declaring, names) -> {
      if (namespace.equals(declaring) || namespace.startsWith(declaring + ".")) {
        visible.addAll(names);
      }
    });
    return Collections.unmodifiableSet(visible);
  }
}
