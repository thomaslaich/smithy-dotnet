/*
 * Code sections generators expose to integrations' code interceptors.
 */
package io.github.thomaslaich.nsmithy.csharp.codegen.sections;

import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.utils.CodeSection;
import software.amazon.smithy.utils.SmithyUnstableApi;

/**
 * Statements that add the service's own client interceptors to {@code interceptors}, a {@code
 * List<IClientInterceptor>}, such as {@code interceptors.Add(new
 * ChecksumInterceptor(config.Mode));}. They run when a client is constructed, with {@code config}
 * the {@code {Service}ClientConfig} it is constructed with, so they read the caller's settings. The
 * interceptors run after the config's own {@code Interceptors} on the request side and before them
 * on the response side. A client built on an injected {@code SmithyClientRuntime} does not use
 * them. Empty unless an integration appends to it.
 *
 * @param service the service the client is generated for
 */
@SmithyUnstableApi
public record ClientInterceptorsSection(ServiceShape service) implements CodeSection {}
