/*
 * Request and response checksums for AWS services.
 */
package io.github.thomaslaich.nsmithy.csharp.aws.codegen;

import io.github.thomaslaich.nsmithy.codegen.core.ShapeSupport;
import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpNaming;
import io.github.thomaslaich.nsmithy.csharp.codegen.GenerationContext;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpIntegration;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientConfigProperty;
import io.github.thomaslaich.nsmithy.csharp.codegen.sections.ClientConfigDefaultsSection;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.knowledge.TopDownIndex;
import software.amazon.smithy.model.node.ObjectNode;
import software.amazon.smithy.model.node.StringNode;
import software.amazon.smithy.model.shapes.MemberShape;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.model.shapes.StructureShape;
import software.amazon.smithy.model.traits.HttpHeaderTrait;
import software.amazon.smithy.utils.CodeInterceptor;
import software.amazon.smithy.utils.CodeSection;
import software.amazon.smithy.utils.SmithyInternalApi;

/**
 * Wraps the client protocol of every operation with the {@code aws.protocols#httpChecksum} trait in
 * {@code NSmithy.Aws.AwsHttpChecksum}, which sends request checksums and validates response
 * checksums, and adds the settings that control them to the client configuration. Wraps every
 * DynamoDB operation in {@code NSmithy.Aws.AwsResponseCrc32}, which validates the {@code
 * x-amz-crc32} header DynamoDB sends.
 */
@SmithyInternalApi
public final class AwsChecksumIntegration implements CSharpIntegration {

  // Read by id, as smithy-aws-traits is only on the runtime classpath.
  private static final ShapeId HTTP_CHECKSUM = ShapeId.from("aws.protocols#httpChecksum");
  private static final ShapeId AWS_SERVICE = ShapeId.from("aws.api#service");
  private static final ShapeId DYNAMODB = ShapeId.from("com.amazonaws.dynamodb#DynamoDB_20120810");

  static final String REQUEST_CHECKSUM_CALCULATION = "RequestChecksumCalculation";
  static final String RESPONSE_CHECKSUM_VALIDATION = "ResponseChecksumValidation";
  static final String DISABLE_RESPONSE_CRC32_VALIDATION = "DisableResponseCrc32Validation";

  @Override
  public String name() {
    return "aws-checksums";
  }

  @Override
  public List<ClientConfigProperty> clientConfigProperties(
      GenerationContext context, ServiceShape service) {
    List<ClientConfigProperty> properties = new ArrayList<>();
    if (hasChecksumOperations(context.model(), service)) {
      properties.add(
          new ClientConfigProperty(
              REQUEST_CHECKSUM_CALCULATION,
              AwsRuntimeTypes.AWS_REQUEST_CHECKSUM_CALCULATION,
              "When request checksums are sent: for every operation that supports one, or only"
                  + " where the operation requires one or the input selects an algorithm. Defaults"
                  + " to AWS_REQUEST_CHECKSUM_CALCULATION or the shared config's"
                  + " request_checksum_calculation, else WhenSupported."));
      properties.add(
          new ClientConfigProperty(
              RESPONSE_CHECKSUM_VALIDATION,
              AwsRuntimeTypes.AWS_RESPONSE_CHECKSUM_VALIDATION,
              "When response checksums are requested and validated: for every operation that"
                  + " supports them, or only where the input enables checksum mode. Defaults to"
                  + " AWS_RESPONSE_CHECKSUM_VALIDATION or the shared config's"
                  + " response_checksum_validation, else WhenSupported."));
    }
    if (isDynamoDb(service)) {
      properties.add(
          new ClientConfigProperty(
              DISABLE_RESPONSE_CRC32_VALIDATION,
              AwsRuntimeTypes.BOOL,
              "Disables validating responses against the CRC32 checksum DynamoDB sends in the"
                  + " x-amz-crc32 header. Set it when a handler decompresses responses, since the"
                  + " checksum covers the body as sent."));
    }
    return properties;
  }

  @Override
  public List<? extends CodeInterceptor<? extends CodeSection, CSharpWriter>> interceptors(
      GenerationContext context) {
    return List.of(
        CodeInterceptor.appender(
            ClientConfigDefaultsSection.class,
            (writer, section) -> {
              if (hasChecksumOperations(context.model(), section.service())) {
                writer.write(
                    "$L = $T.ResolveRequestChecksumCalculation();",
                    REQUEST_CHECKSUM_CALCULATION,
                    AwsRuntimeTypes.AWS_CHECKSUM_SETTINGS);
                writer.write(
                    "$L = $T.ResolveResponseChecksumValidation();",
                    RESPONSE_CHECKSUM_VALIDATION,
                    AwsRuntimeTypes.AWS_CHECKSUM_SETTINGS);
              }
            }));
  }

  @Override
  public String decorateClientOperationProtocol(
      GenerationContext context,
      CSharpWriter writer,
      ServiceShape service,
      OperationShape operation,
      String protocol) {
    Model model = context.model();
    Optional<ObjectNode> checksum =
        operation.findTrait(HTTP_CHECKSUM).flatMap(trait -> trait.toNode().asObjectNode());
    if (checksum.isPresent()) {
      StructureShape input = model.expectShape(operation.getInputShape(), StructureShape.class);
      Optional<MemberShape> algorithm =
          checksum
              .get()
              .getStringMember("requestAlgorithmMember")
              .map(StringNode::getValue)
              .flatMap(input::getMember);
      Optional<MemberShape> mode =
          checksum
              .get()
              .getStringMember("requestValidationModeMember")
              .map(StringNode::getValue)
              .flatMap(input::getMember);
      protocol =
          writer.format(
              "$T.Decorate($L, $L, config.$L, config.$L, $L, $L, $L, $L)",
              AwsRuntimeTypes.AWS_HTTP_CHECKSUM,
              protocol,
              operationSchemaArgument(protocol),
              REQUEST_CHECKSUM_CALCULATION,
              RESPONSE_CHECKSUM_VALIDATION,
              algorithm.map(member -> accessor(model, member)).orElse("null"),
              algorithm.map(AwsChecksumIntegration::header).orElse("null"),
              mode.map(member -> accessor(model, member)).orElse("null"),
              mode.map(AwsChecksumIntegration::header).orElse("null"));
    }
    if (isDynamoDb(service)) {
      protocol =
          writer.format(
              "$T.Decorate($L, config.$L)",
              AwsRuntimeTypes.AWS_RESPONSE_CRC32,
              protocol,
              DISABLE_RESPONSE_CRC32_VALIDATION);
    }
    return protocol;
  }

  /** The operation schema the undecorated {@code ForClientOperation(...)} call is bound to. */
  private static String operationSchemaArgument(String protocol) {
    String call = "serviceProtocol.ForClientOperation(";
    if (!protocol.startsWith(call) || !protocol.endsWith(")")) {
      throw new IllegalStateException(
          "httpChecksum must decorate the operation's own protocol, not: " + protocol);
    }
    return protocol.substring(call.length(), protocol.length() - 1);
  }

  /** A static lambda reading the member's string value from the operation input. */
  private static String accessor(Model model, MemberShape member) {
    String access = "input." + CSharpNaming.memberName(member);
    if (model.expectShape(member.getTarget()).isEnumShape()) {
      access += ShapeSupport.isNullable(member) ? "?.Value" : ".Value";
    }
    return "static input => " + access;
  }

  private static String header(MemberShape member) {
    return member
        .getTrait(HttpHeaderTrait.class)
        .map(trait -> CSharpNaming.formatString(trait.getValue()))
        .orElse("null");
  }

  private static boolean hasChecksumOperations(Model model, ServiceShape service) {
    return TopDownIndex.of(model).getContainedOperations(service).stream()
        .anyMatch(operation -> operation.findTrait(HTTP_CHECKSUM).isPresent());
  }

  /** DynamoDB, by shape id or by its SDK id. */
  private static boolean isDynamoDb(ServiceShape service) {
    return service.getId().equals(DYNAMODB)
        || service
            .findTrait(AWS_SERVICE)
            .flatMap(trait -> trait.toNode().asObjectNode())
            .flatMap(node -> node.getStringMember("sdkId"))
            .map(sdkId -> sdkId.getValue().equals("DynamoDB"))
            .orElse(false);
  }
}
