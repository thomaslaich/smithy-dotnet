package io.github.thomaslaich.nsmithy.csharp.codegen;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.nio.file.Path;
import java.util.List;
import java.util.stream.Collectors;
import org.junit.jupiter.api.Test;
import software.amazon.smithy.build.MockManifest;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.node.Node;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.rulesengine.traits.EndpointBddTrait;
import software.amazon.smithy.rulesengine.traits.EndpointRuleSetTrait;
import software.amazon.smithy.rulesengine.transforms.CompileBdd;

/** Traits the generator consumes at build time stay out of the emitted runtime schemas. */
class RuntimeSchemaTraitsIntegrationTest {

  @Test
  void emittedSchemasOmitEndpointRulesPaginationAndNullabilityTraits() {
    Model assembled =
        Model.assembler()
            .discoverModels(getClass().getClassLoader())
            .addUnparsedModel(
                "boxed.smithy",
                """
                $version: "1.0"
                namespace example.weather

                @box
                integer BoxedCount
                """)
            .addUnparsedModel(
                "model.smithy",
                """
                $version: "2"
                namespace example.weather

                use smithy.rules#clientContextParams
                use smithy.rules#contextParam
                use smithy.rules#endpointRuleSet
                use smithy.rules#staticContextParams

                @clientContextParams(Region: { type: "string", documentation: "Region." })
                @endpointRuleSet({
                    version: "1.0",
                    parameters: {
                        Region: { type: "string", documentation: "Region." },
                        City: { type: "string", documentation: "City." }
                    },
                    rules: [{
                        type: "endpoint",
                        conditions: [],
                        endpoint: { url: "https://weather.example.com" }
                    }]
                })
                service Weather { version: "1", operations: [ListCities] }

                @readonly
                @staticContextParams(Region: { value: "eu" })
                @paginated(inputToken: "token", outputToken: "token", items: "cities")
                operation ListCities {
                    input := {
                        @contextParam(name: "City")
                        city: String
                        token: String
                    }
                    output := {
                        token: String
                        cities: Cities
                        @required
                        @clientOptional
                        region: String
                        count: BoxedCount
                    }
                }

                list Cities { member: String }
                """)
            .assemble()
            .unwrap();
    // Services such as S3 carry both the rule set and its compiled BDD.
    ServiceShape service =
        assembled.expectShape(ShapeId.from("example.weather#Weather"), ServiceShape.class);
    EndpointBddTrait bdd =
        CompileBdd.compileBdd(service.expectTrait(EndpointRuleSetTrait.class).getEndpointRuleSet());
    Model model = assembled.toBuilder().addShape(service.toBuilder().addTrait(bdd).build()).build();
    assertTrue(model.expectShape(service.getId()).hasTrait(EndpointBddTrait.class));

    MockManifest manifest = new MockManifest();
    CSharpCodegenPlugin.generate(
        model,
        CSharpSettings.fromNode(
            Node.objectNodeBuilder()
                .withMember("service", "example.weather#Weather")
                .withMember("generateServer", false)
                .build()),
        manifest,
        List.of());

    String serviceSchema =
        manifest.expectFileString(Path.of("Example/Weather/Weather.Schema.g.cs"));
    assertTrue(serviceSchema.contains("\"example.weather#Weather\""), serviceSchema);
    String schemas =
        manifest.getFiles().stream()
            .filter(file -> file.toString().endsWith(".Schema.g.cs"))
            .map(manifest::expectFileString)
            .collect(Collectors.joining("\n"));
    assertTrue(schemas.contains("\"smithy.api#readonly\""), schemas);
    for (String omitted :
        List.of(
            "smithy.rules#",
            "smithy.api#paginated",
            "smithy.api#box",
            "smithy.api#clientOptional")) {
      assertFalse(schemas.contains(omitted), omitted + " in\n" + schemas);
    }
  }
}
