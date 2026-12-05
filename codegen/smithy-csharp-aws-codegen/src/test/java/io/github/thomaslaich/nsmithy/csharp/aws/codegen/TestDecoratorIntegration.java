package io.github.thomaslaich.nsmithy.csharp.aws.codegen;

import io.github.thomaslaich.nsmithy.csharp.codegen.GenerationContext;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpIntegration;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.util.List;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ServiceShape;

/** Decorates operations of {@code example.decorated} services before the checksum integration. */
public final class TestDecoratorIntegration implements CSharpIntegration {

  @Override
  public String name() {
    return "test-decorator";
  }

  @Override
  public List<String> runBefore() {
    return List.of("aws-checksums");
  }

  @Override
  public String decorateClientOperationProtocol(
      GenerationContext context,
      CSharpWriter writer,
      ServiceShape service,
      OperationShape operation,
      String protocol) {
    return service.getId().getNamespace().equals("example.decorated")
        ? "TestDecorator.Wrap(" + protocol + ")"
        : protocol;
  }
}
