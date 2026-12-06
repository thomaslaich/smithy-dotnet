/*
 * The C# runtime types generated code for AWS services references.
 */
package io.github.thomaslaich.nsmithy.csharp.aws.codegen;

import static io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpProtocol.runtimeType;

import software.amazon.smithy.codegen.core.Symbol;
import software.amazon.smithy.utils.SmithyInternalApi;

@SmithyInternalApi
final class AwsRuntimeTypes {
  static final Symbol AWS_JSON10_PROTOCOL =
      runtimeType("NSmithy.Protocols.AwsJson.AwsJson10Protocol");
  static final Symbol AWS_JSON11_PROTOCOL =
      runtimeType("NSmithy.Protocols.AwsJson.AwsJson11Protocol");
  static final Symbol AWS_QUERY_PROTOCOL =
      runtimeType("NSmithy.Protocols.AwsQuery.AwsQueryProtocol");
  static final Symbol EC2_QUERY_PROTOCOL =
      runtimeType("NSmithy.Protocols.AwsQuery.Ec2QueryProtocol");
  static final Symbol REST_XML_PROTOCOL = runtimeType("NSmithy.Protocols.RestXml.RestXmlProtocol");

  static final Symbol AWS_ARN = runtimeType("NSmithy.Aws.AwsArn");
  static final Symbol AWS_ENDPOINT_FUNCTIONS = runtimeType("NSmithy.Aws.AwsEndpointFunctions");
  static final Symbol AWS_PARTITION = runtimeType("NSmithy.Aws.AwsPartition");
  static final Symbol AWS_REGION = runtimeType("NSmithy.Aws.AwsRegion");
  static final Symbol GLACIER_INTERCEPTOR = runtimeType("NSmithy.Aws.GlacierInterceptor");
  static final Symbol AWS_HTTP_CHECKSUM_INTERCEPTOR =
      runtimeType("NSmithy.Aws.AwsHttpChecksumInterceptor");
  static final Symbol AWS_RESPONSE_CRC32_INTERCEPTOR =
      runtimeType("NSmithy.Aws.AwsResponseCrc32Interceptor");
  static final Symbol AWS_CHECKSUM_SETTINGS = runtimeType("NSmithy.Aws.AwsChecksumSettings");
  static final Symbol AWS_REQUEST_CHECKSUM_CALCULATION =
      runtimeType("NSmithy.Aws.AwsRequestChecksumCalculation");
  static final Symbol AWS_RESPONSE_CHECKSUM_VALIDATION =
      runtimeType("NSmithy.Aws.AwsResponseChecksumValidation");
  static final Symbol BOOL = Symbol.builder().name("bool").build();

  private AwsRuntimeTypes() {}
}
