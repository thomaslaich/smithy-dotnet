/*
 * A property an integration adds to a generated client configuration.
 */
package io.github.thomaslaich.nsmithy.csharp.codegen.integrations;

import software.amazon.smithy.codegen.core.Symbol;
import software.amazon.smithy.utils.SmithyUnstableApi;

/**
 * A property on the generated {@code {Service}ClientConfig}. The copy constructor copies it; an
 * integration sets its default in {@code ClientConfigDefaultsSection}.
 *
 * @param name the C# property name.
 * @param type the property's type.
 * @param documentation the property's documentation.
 */
@SmithyUnstableApi
public record ClientConfigProperty(String name, Symbol type, String documentation) {}
