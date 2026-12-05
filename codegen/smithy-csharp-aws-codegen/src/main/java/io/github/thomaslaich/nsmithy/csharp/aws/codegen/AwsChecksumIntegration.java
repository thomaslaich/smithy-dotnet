/*
 * Request and response checksums for AWS services.
 */
package io.github.thomaslaich.nsmithy.csharp.aws.codegen;

import io.github.thomaslaich.nsmithy.codegen.core.ShapeSupport;
import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpNaming;
import io.github.thomaslaich.nsmithy.csharp.codegen.GenerationContext;
import io.github.thomaslaich.nsmithy.csharp.codegen.generators.SchemaGenerator;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpIntegration;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.ClientConfigProperty;
import io.github.thomaslaich.nsmithy.csharp.codegen.sections.ClientConfigDefaultsSection;
import io.github.thomaslaich.nsmithy.csharp.codegen.writer.CSharpWriter;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Optional;
import java.util.Set;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.knowledge.TopDownIndex;
import software.amazon.smithy.model.node.ObjectNode;
import software.amazon.smithy.model.node.StringNode;
import software.amazon.smithy.model.shapes.MemberShape;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.Shape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.model.shapes.StructureShape;
import software.amazon.smithy.model.traits.HttpHeaderTrait;
import software.amazon.smithy.model.traits.StreamingTrait;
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

  private static final String CHECKSUM_HEADER_PREFIX = "x-amz-checksum-";
  private static final List<String> DEFAULT_ALGORITHMS =
      List.of("crc32", "crc32c", "crc64nvme", "sha1", "sha256");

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
      List<String> arguments = new ArrayList<>();
      arguments.add(protocol);
      arguments.add(SchemaGenerator.operationSchemaAccessor(writer, context, operation));
      arguments.add("config." + REQUEST_CHECKSUM_CALCULATION);
      arguments.add("config." + RESPONSE_CHECKSUM_VALIDATION);
      algorithm.ifPresent(member -> {
        arguments.add("requestAlgorithm: " + accessor(model, member));
        // A streamed body is sent without a checksum, so its algorithm is not defaulted.
        if (!hasStreamingMember(model, input)) {
          arguments.add("withDefaultRequestAlgorithm: " + with(writer, context, member, "CRC32"));
        }
      });
      suppliedChecksum(model, input, algorithm)
          .ifPresent(check -> arguments.add("hasRequestChecksum: " + check));
      mode.ifPresent(member -> {
        arguments.add("requestValidationMode: " + accessor(model, member));
        arguments.add(
            "withRequestValidationModeEnabled: " + with(writer, context, member, "ENABLED"));
      });
      protocol =
          writer.format(
              "$T.Decorate($L)", AwsRuntimeTypes.AWS_HTTP_CHECKSUM, String.join(", ", arguments));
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

  /** A static lambda reading the member's string value from the operation input. */
  private static String accessor(Model model, MemberShape member) {
    String access = "input." + CSharpNaming.memberName(member);
    if (model.expectShape(member.getTarget()).isEnumShape()) {
      access += ShapeSupport.isNullable(member) ? "?.Value" : ".Value";
    }
    return "static input => " + access;
  }

  /** A static lambda copying the operation input with the member set to {@code value}. */
  private static String with(
      CSharpWriter writer, GenerationContext context, MemberShape member, String value) {
    Shape target = context.model().expectShape(member.getTarget());
    String literal = CSharpNaming.formatString(value);
    String expression =
        target.isEnumShape()
            ? writer.typeName(context.symbolProvider().toSymbol(target))
                + ".FromValue("
                + literal
                + ")"
            : literal;
    return "static input => input with { "
        + CSharpNaming.memberName(member)
        + " = "
        + expression
        + " }";
  }

  /**
   * A static lambda telling whether the input supplies a checksum itself, through a string member
   * bound to the {@code x-amz-checksum-*} header of an algorithm the model names. That includes
   * algorithms the runtime cannot compute, such as S3's SHA512.
   */
  private static Optional<String> suppliedChecksum(
      Model model, StructureShape input, Optional<MemberShape> algorithm) {
    Set<String> headers = new HashSet<>();
    algorithm
        .map(member -> model.expectShape(member.getTarget()))
        .flatMap(Shape::asEnumShape)
        .ifPresentOrElse(
            target ->
                target
                    .getEnumValues()
                    .values()
                    .forEach(name ->
                        headers.add(CHECKSUM_HEADER_PREFIX + name.toLowerCase(Locale.ROOT))),
            () -> DEFAULT_ALGORITHMS.forEach(name -> headers.add(CHECKSUM_HEADER_PREFIX + name)));
    List<String> checks =
        input.members().stream()
            .filter(member -> model.expectShape(member.getTarget()).isStringShape())
            .filter(member ->
                member
                    .getTrait(HttpHeaderTrait.class)
                    .map(trait -> headers.contains(trait.getValue().toLowerCase(Locale.ROOT)))
                    .orElse(false))
            .map(member -> "!string.IsNullOrEmpty(input." + CSharpNaming.memberName(member) + ")")
            .sorted()
            .toList();
    return checks.isEmpty()
        ? Optional.empty()
        : Optional.of("static input => " + String.join(" || ", checks));
  }

  private static boolean hasStreamingMember(Model model, StructureShape input) {
    return input.members().stream()
        .anyMatch(member -> model.expectShape(member.getTarget()).hasTrait(StreamingTrait.class));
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
