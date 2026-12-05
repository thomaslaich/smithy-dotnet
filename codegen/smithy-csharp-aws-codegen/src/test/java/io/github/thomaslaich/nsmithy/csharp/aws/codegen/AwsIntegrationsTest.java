package io.github.thomaslaich.nsmithy.csharp.aws.codegen;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import io.github.thomaslaich.nsmithy.csharp.codegen.CSharpCodegenPlugin;
import io.github.thomaslaich.nsmithy.csharp.codegen.integrations.CSharpIntegration;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ServiceLoader;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;
import software.amazon.smithy.build.FileManifest;
import software.amazon.smithy.build.PluginContext;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.node.Node;
import software.amazon.smithy.model.node.ObjectNode;

class AwsIntegrationsTest {

  @TempDir Path tempDir;

  @Test
  void theIntegrationsAreDiscoveredThroughTheServiceLoader() {
    var types =
        ServiceLoader.load(CSharpIntegration.class).stream()
            .map(ServiceLoader.Provider::type)
            .toList();

    assertTrue(types.contains(AwsProtocolsIntegration.class), types.toString());
    assertTrue(types.contains(AwsEndpointsIntegration.class), types.toString());
    assertTrue(types.contains(GlacierIntegration.class), types.toString());
    assertTrue(types.contains(AwsChecksumIntegration.class), types.toString());
  }

  @Test
  void anHttpChecksumOperationIsDecoratedWithItsMembers() throws Exception {
    String client =
        generate(
            """
            $version: "2"
            namespace example.objects

            use aws.protocols#httpChecksum
            use aws.protocols#restJson1

            @restJson1
            service Objects {
                version: "2024-01-01"
                operations: [PutObject, Ping]
            }

            @http(method: "PUT", uri: "/{Key}")
            @httpChecksum(
                requestAlgorithmMember: "ChecksumAlgorithm"
                requestValidationModeMember: "ChecksumMode"
                responseAlgorithms: ["CRC32"]
            )
            operation PutObject {
                input := {
                    @required
                    @httpLabel
                    Key: String

                    @httpHeader("x-amz-sdk-checksum-algorithm")
                    ChecksumAlgorithm: ChecksumAlgorithm

                    @httpHeader("x-amz-checksum-mode")
                    ChecksumMode: ChecksumMode

                    @httpHeader("x-amz-checksum-sha256")
                    ChecksumSHA256: String

                    @httpHeader("x-amz-checksum-type")
                    ChecksumType: String
                }
            }

            @readonly
            @http(method: "GET", uri: "/ping")
            operation Ping {}

            enum ChecksumMode {
                ENABLED
            }

            enum ChecksumAlgorithm {
                CRC32
                SHA256
            }
            """,
            "example.objects#Objects",
            "Example/Objects/Objects.Client.g.cs");

    assertTrue(client.contains("AwsHttpChecksum.Decorate("), client);
    assertTrue(
        client.contains("requestAlgorithm: static input => input.ChecksumAlgorithm?.Value,"),
        client);
    assertTrue(
        client.contains("ChecksumAlgorithm = ChecksumAlgorithm.FromValue(\"CRC32\"),"), client);
    assertTrue(
        client.contains(
            "hasRequestChecksum: static input =>" + " !string.IsNullOrEmpty(input.ChecksumSHA256)"),
        client);
    // x-amz-checksum-type names no algorithm, so it is not a supplied checksum.
    assertFalse(client.contains("IsNullOrEmpty(input.ChecksumType)"), client);
    assertTrue(
        client.contains("requestValidationMode: static input => input.ChecksumMode?.Value,"),
        client);
    assertTrue(client.contains("ChecksumMode = ChecksumMode.FromValue(\"ENABLED\"),"), client);
    assertTrue(
        client.contains(
            "RequestChecksumCalculation ="
                + " AwsChecksumSettings.ResolveRequestChecksumCalculation();"),
        client);
    assertTrue(
        client.contains(
            "public AwsRequestChecksumCalculation RequestChecksumCalculation { get; set; }"),
        client);
    assertTrue(
        client.contains("RequestChecksumCalculation = source.RequestChecksumCalculation;"), client);
    // Each constructor binds PutObject once; Ping stays undecorated.
    assertEquals(3, countOf(client, "AwsHttpChecksum.Decorate("), client);
    assertFalse(client.contains("AwsResponseCrc32"), client);
  }

  @Test
  void aStreamedInputGetsNoDefaultAlgorithm() throws Exception {
    String client =
        generate(
            """
            $version: "2"
            namespace example.uploads

            use aws.protocols#httpChecksum
            use aws.protocols#restJson1

            @restJson1
            service Uploads {
                version: "2024-01-01"
                operations: [Upload]
            }

            @http(method: "PUT", uri: "/upload")
            @httpChecksum(requestAlgorithmMember: "ChecksumAlgorithm")
            operation Upload {
                input := {
                    @httpHeader("x-amz-sdk-checksum-algorithm")
                    ChecksumAlgorithm: ChecksumAlgorithm

                    @required
                    @httpPayload
                    Body: Stream
                }
            }

            @streaming
            blob Stream

            enum ChecksumAlgorithm {
                CRC32
            }
            """,
            "example.uploads#Uploads",
            "Example/Uploads/Uploads.Client.g.cs");

    assertTrue(client.contains("requestAlgorithm: static input =>"), client);
    assertFalse(client.contains("withDefaultRequestAlgorithm"), client);
  }

  @Test
  void anotherDecoratorOfTheSameOperationIsKept() throws Exception {
    String client =
        generate(
            """
            $version: "2"
            namespace example.decorated

            use aws.protocols#httpChecksum
            use aws.protocols#restJson1

            @restJson1
            service Decorated {
                version: "2024-01-01"
                operations: [Put]
            }

            @http(method: "PUT", uri: "/")
            @httpChecksum(requestChecksumRequired: true)
            operation Put {
                input := { Content: String }
            }
            """,
            "example.decorated#Decorated",
            "Example/Decorated/Decorated.Client.g.cs");

    assertTrue(client.contains("AwsHttpChecksum.Decorate("), client);
    assertTrue(client.contains("TestDecorator.Wrap("), client);
    assertTrue(
        client.indexOf("AwsHttpChecksum.Decorate(") < client.indexOf("TestDecorator.Wrap("),
        client);
  }

  @Test
  void aServiceWithoutHttpChecksumGetsNoChecksumSettings() throws Exception {
    String client =
        generate(
            dynamoDbModel("example.tables", ""),
            "example.tables#Tables",
            "Example/Tables/Tables.Client.g.cs");

    assertFalse(client.contains("ChecksumCalculation"), client);
    assertFalse(client.contains("AwsResponseCrc32"), client);
  }

  @Test
  void dynamoDbValidatesItsResponseCrc32() throws Exception {
    String client =
        generate(
            dynamoDbModel("example.tables", "@aws.api#service(sdkId: \"DynamoDB\")"),
            "example.tables#Tables",
            "Example/Tables/Tables.Client.g.cs");

    assertTrue(client.contains("AwsResponseCrc32.Decorate("), client);
    assertTrue(client.contains("config.DisableResponseCrc32Validation"), client);
    assertTrue(client.contains("public bool DisableResponseCrc32Validation { get; set; }"), client);
  }

  private static int countOf(String text, String part) {
    int count = 0;
    for (int i = text.indexOf(part); i >= 0; i = text.indexOf(part, i + 1)) {
      count++;
    }
    return count;
  }

  private static String dynamoDbModel(String namespace, String serviceTrait) {
    return """
    $version: "2"
    namespace %s

    use aws.protocols#awsJson1_0

    @awsJson1_0
    %s
    service Tables {
        version: "2012-08-10"
        operations: [ListTables]
    }

    operation ListTables {
        input := {}
    }
    """
        .formatted(namespace, serviceTrait);
  }

  @Test
  void anAwsJsonServiceGetsAClientOverTheAwsJsonProtocol() throws Exception {
    String client =
        generate(
            """
            $version: "2"
            namespace example.queue

            use aws.protocols#awsJson1_0

            @awsJson1_0
            service Queue {
                version: "2024-01-01"
                operations: [Send]
            }

            operation Send {
                input := { body: String }
            }
            """,
            "example.queue#Queue",
            "Example/Queue/Queue.Client.g.cs");

    assertTrue(client.contains("AwsJson10Protocol()"), client);
  }

  @Test
  void theGlacierClientConfigAddsTheGlacierInterceptor() throws Exception {
    String client =
        generate(
            glacierModel("com.amazonaws.glacier"),
            "com.amazonaws.glacier#Glacier",
            "Com/Amazonaws/Glacier/Glacier.Client.g.cs");

    assertTrue(client.contains("Interceptors.Add(new GlacierInterceptor());"), client);
  }

  @Test
  void anotherServiceNamedGlacierDoesNot() throws Exception {
    String client =
        generate(
            glacierModel("example.glacier"),
            "example.glacier#Glacier",
            "Example/Glacier/Glacier.Client.g.cs");

    assertFalse(client.contains("GlacierInterceptor"), client);
  }

  @Test
  void aServiceWhoseRulesReadTheRegionDefaultsItFromTheEnvironment() throws Exception {
    String client =
        generate(
            regionModel("builtIn: \"AWS::Region\"", ""),
            "example.regional#Regional",
            "Example/Regional/Regional.Client.g.cs");

    assertTrue(client.contains("Region = AwsRegion.Resolve();"), client);
  }

  @Test
  void aServiceWhoseRulesDoNotReadTheRegionGetsNoDefault() throws Exception {
    String client =
        generate(
            regionModel(
                "documentation: \"A client setting.\"",
                "@clientContextParams(Region: { type: \"string\", documentation: \"A client"
                    + " setting.\" })"),
            "example.regional#Regional",
            "Example/Regional/Regional.Client.g.cs");

    assertFalse(client.contains("AwsRegion"), client);
  }

  @Test
  void smokeTestVendorParamsSetTheBuiltInsTheRulesRead() throws Exception {
    String tests = smokeTests();

    assertTrue(tests.contains("configured.Region = \"eu-west-1\";"), tests);
    assertTrue(tests.contains("configured.UseFips = true;"), tests);
    assertTrue(tests.contains("configured.ForcePathStyle = true;"), tests);
    assertTrue(tests.contains("configured.Endpoint = new Uri(\"https://localhost:4566\");"), tests);
    // The rules read neither built-in.
    assertFalse(tests.contains("UseDualStack"), tests);
    assertFalse(tests.contains("DisableMultiRegionAccessPoints"), tests);
  }

  @Test
  void smokeTestVendorParamsDefaultToTheirShapesDefaults() throws Exception {
    String tests = smokeTests();

    assertTrue(tests.contains("configured.Region = \"us-west-2\";"), tests);
    assertTrue(tests.contains("configured.UseFips = false;"), tests);
  }

  private String smokeTests() throws Exception {
    Model assembled =
        Model.assembler()
            .discoverModels(AwsIntegrationsTest.class.getClassLoader())
            .addUnparsedModel(
                "model.smithy",
                """
                $version: "2"
                metadata suppressions = [{ id: "UnstableTrait", namespace: "example.buckets" }]
                namespace example.buckets

                use aws.protocols#restXml
                use aws.test#AwsVendorParams
                use aws.test#S3VendorParams
                use smithy.rules#endpointRuleSet
                use smithy.test#smokeTests

                @restXml
                @endpointRuleSet({
                    version: "1.0"
                    parameters: {
                        Region: { type: "string", builtIn: "AWS::Region" }
                        UseFIPS: { type: "boolean", builtIn: "AWS::UseFIPS", required: true, default: false }
                        ForcePathStyle: { type: "boolean", builtIn: "AWS::S3::ForcePathStyle", required: true, default: false }
                    }
                    rules: [
                        {
                            conditions: [{ fn: "isSet", argv: [{ ref: "Region" }] }]
                            type: "endpoint"
                            endpoint: { url: "https://buckets.{Region}.example.com" }
                        }
                        { conditions: [], type: "error", error: "Region is required" }
                    ]
                })
                service Buckets {
                    version: "2024-01-01"
                    operations: [ListBuckets]
                }

                @readonly
                @http(method: "GET", uri: "/")
                @smokeTests([
                    {
                        id: "ListBucketsInIreland"
                        vendorParamsShape: S3VendorParams
                        vendorParams: {
                            region: "eu-west-1"
                            useFips: true
                            forcePathStyle: true
                            useMultiRegionAccessPoints: false
                            uri: "https://localhost:4566"
                        }
                        expect: { success: {} }
                    }
                    {
                        id: "ListBucketsByDefault"
                        vendorParamsShape: AwsVendorParams
                        expect: { success: {} }
                    }
                ])
                operation ListBuckets {}
                """)
            .assemble()
            .unwrap();
    new CSharpCodegenPlugin()
        .execute(
            PluginContext.builder()
                .model(assembled)
                .fileManifest(FileManifest.create(tempDir))
                .settings(
                    ObjectNode.builder()
                        .withMember("service", Node.from("example.buckets#Buckets"))
                        .withMember("baseNamespace", Node.from(""))
                        .withMember("generateServer", Node.from(false))
                        .withMember("generateSmokeTests", Node.from(true))
                        .build())
                .build());
    return Files.readString(tempDir.resolve("Example/Buckets/Buckets.SmokeTests.Client.g.cs"));
  }

  private static String regionModel(String regionParameter, String serviceTrait) {
    return """
    $version: "2"
    metadata suppressions = [{ id: "UnstableTrait", namespace: "example.regional" }]
    namespace example.regional

    use aws.protocols#awsJson1_0
    use smithy.rules#clientContextParams
    use smithy.rules#endpointRuleSet

    %s
    @awsJson1_0
    @endpointRuleSet({
        version: "1.0"
        parameters: { Region: { type: "string", %s } }
        rules: [
            {
                conditions: [{ fn: "isSet", argv: [{ ref: "Region" }] }]
                type: "endpoint"
                endpoint: { url: "https://regional.{Region}.example.com" }
            }
            { conditions: [], type: "error", error: "Region is required" }
        ]
    })
    service Regional {
        version: "2024-01-01"
        operations: [Ping]
    }

    operation Ping {}
    """
        .formatted(serviceTrait, regionParameter);
  }

  private static String glacierModel(String namespace) {
    return """
    $version: "2"
    namespace %s

    use aws.protocols#restJson1

    @restJson1
    service Glacier {
        version: "2012-06-01"
        operations: [ListVaults]
    }

    @http(method: "GET", uri: "/{accountId}/vaults")
    operation ListVaults {
        input := { @required @httpLabel accountId: String }
    }
    """
        .formatted(namespace);
  }

  private String generate(String model, String service, String file) throws Exception {
    Model assembled =
        Model.assembler()
            .discoverModels(AwsIntegrationsTest.class.getClassLoader())
            .addUnparsedModel("model.smithy", model)
            .assemble()
            .unwrap();
    new CSharpCodegenPlugin()
        .execute(
            PluginContext.builder()
                .model(assembled)
                .fileManifest(FileManifest.create(tempDir))
                .settings(
                    ObjectNode.builder()
                        .withMember("service", Node.from(service))
                        .withMember("baseNamespace", Node.from(""))
                        // A client of an AWS service; its model does not declare
                        // ValidationException.
                        .withMember("generateServer", Node.from(false))
                        .build())
                .build());
    return Files.readString(tempDir.resolve(file));
  }
}
