package io.github.thomaslaich.nsmithy.csharp.codegen.integrations;

import java.util.Objects;
import java.util.regex.Pattern;
import software.amazon.smithy.codegen.core.Symbol;
import software.amazon.smithy.utils.SmithyUnstableApi;

/**
 * A property an integration adds to a service's generated {@code {Service}ClientConfig}, rendered
 * as {@code public Type Name { get; set; }} and copied by the config's copy constructor. A type
 * with {@code SymbolProperties.IS_NULLABLE} is rendered nullable ({@code Type?}); otherwise the
 * integration sets a default in {@code ClientConfigDefaultsSection}. Interceptors read it through
 * {@link ClientOperationInterceptor.Argument#config}.
 *
 * @param name the C# property name, such as {@code PayloadKey}; it must start with an uppercase
 *     letter
 * @param type the property's C# type
 * @param documentation the property's XML documentation summary, or null
 */
@SmithyUnstableApi
public record ClientConfigProperty(String name, Symbol type, String documentation) {

  // PascalCase, which also rules out C# keywords and the copy constructor's `source` parameter.
  private static final Pattern PROPERTY_NAME = Pattern.compile("[A-Z][A-Za-z0-9_]*");

  public ClientConfigProperty {
    Objects.requireNonNull(name, "name");
    Objects.requireNonNull(type, "type");
    if (!PROPERTY_NAME.matcher(name).matches()) {
      throw new IllegalArgumentException(
          "Client config property name '"
              + name
              + "' must be a C# identifier starting with an uppercase letter.");
    }
  }
}
