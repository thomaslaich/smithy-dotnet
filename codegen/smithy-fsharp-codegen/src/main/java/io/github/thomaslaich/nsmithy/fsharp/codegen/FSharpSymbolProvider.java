/*
 * Maps Smithy shapes to F# types. A generated type is a symbol in the shape's F# namespace that
 * the writer qualifies from `global`; every other type is a symbol with no namespace whose name is
 * the complete F# type expression, such as `string`, `int64 option list`, or
 * `global.Microsoft.FSharp.Collections.Map<string, int>`.
 */
package io.github.thomaslaich.nsmithy.fsharp.codegen;

import io.github.thomaslaich.nsmithy.codegen.core.ShapeSupport;
import io.github.thomaslaich.nsmithy.codegen.core.ValidationErrors;
import java.util.List;
import java.util.Optional;
import java.util.Set;
import java.util.TreeSet;
import java.util.stream.Collectors;
import software.amazon.smithy.codegen.core.CodegenException;
import software.amazon.smithy.codegen.core.Symbol;
import software.amazon.smithy.codegen.core.SymbolProvider;
import software.amazon.smithy.model.Model;
import software.amazon.smithy.model.knowledge.TopDownIndex;
import software.amazon.smithy.model.shapes.BigDecimalShape;
import software.amazon.smithy.model.shapes.BigIntegerShape;
import software.amazon.smithy.model.shapes.BlobShape;
import software.amazon.smithy.model.shapes.BooleanShape;
import software.amazon.smithy.model.shapes.ByteShape;
import software.amazon.smithy.model.shapes.DocumentShape;
import software.amazon.smithy.model.shapes.DoubleShape;
import software.amazon.smithy.model.shapes.EnumShape;
import software.amazon.smithy.model.shapes.FloatShape;
import software.amazon.smithy.model.shapes.IntEnumShape;
import software.amazon.smithy.model.shapes.IntegerShape;
import software.amazon.smithy.model.shapes.ListShape;
import software.amazon.smithy.model.shapes.LongShape;
import software.amazon.smithy.model.shapes.MapShape;
import software.amazon.smithy.model.shapes.MemberShape;
import software.amazon.smithy.model.shapes.OperationShape;
import software.amazon.smithy.model.shapes.ResourceShape;
import software.amazon.smithy.model.shapes.ServiceShape;
import software.amazon.smithy.model.shapes.Shape;
import software.amazon.smithy.model.shapes.ShapeId;
import software.amazon.smithy.model.shapes.ShapeVisitor;
import software.amazon.smithy.model.shapes.ShortShape;
import software.amazon.smithy.model.shapes.StringShape;
import software.amazon.smithy.model.shapes.StructureShape;
import software.amazon.smithy.model.shapes.TimestampShape;
import software.amazon.smithy.model.shapes.UnionShape;
import software.amazon.smithy.utils.SmithyInternalApi;

@SmithyInternalApi
public final class FSharpSymbolProvider implements SymbolProvider, ShapeVisitor<Symbol> {

  /** The child namespace that holds the generated schemas, so they never clash with model types. */
  public static final String SCHEMAS_NAMESPACE = "Schemas";

  /**
   * The child namespace that holds the exception class carrying each error record through the
   * runtime, named like the record.
   */
  public static final String EXCEPTIONS_NAMESPACE = "Exceptions";

  private final Model model;
  private final FSharpSettings settings;
  private Set<ShapeId> serviceOperations;

  public FSharpSymbolProvider(Model model, FSharpSettings settings) {
    this.model = model;
    this.settings = settings;
  }

  @Override
  public Symbol toSymbol(Shape shape) {
    return shape.accept(this);
  }

  @Override
  public String toMemberName(MemberShape shape) {
    return FSharpNaming.fieldName(shape);
  }

  /** The F# type expression for a symbol, qualified from {@code global} when it is generated. */
  public static String render(Symbol symbol) {
    return symbol.getNamespace().isEmpty()
        ? symbol.getName()
        : "global." + symbol.getNamespace() + "." + symbol.getName();
  }

  /** The type a shape's schema reads and writes, which the generated types and fields use. */
  public String typeOf(Shape shape) {
    return render(toSymbol(shape));
  }

  @Override
  public Symbol blobShape(BlobShape s) {
    return builtin("byte[]");
  }

  @Override
  public Symbol booleanShape(BooleanShape s) {
    return builtin("bool");
  }

  @Override
  public Symbol byteShape(ByteShape s) {
    return builtin("sbyte");
  }

  @Override
  public Symbol shortShape(ShortShape s) {
    return builtin("int16");
  }

  @Override
  public Symbol integerShape(IntegerShape s) {
    return builtin("int");
  }

  @Override
  public Symbol longShape(LongShape s) {
    return builtin("int64");
  }

  @Override
  public Symbol floatShape(FloatShape s) {
    return builtin("float32");
  }

  @Override
  public Symbol doubleShape(DoubleShape s) {
    return builtin("float");
  }

  @Override
  public Symbol bigIntegerShape(BigIntegerShape s) {
    return builtin("global.System.Numerics.BigInteger");
  }

  @Override
  public Symbol bigDecimalShape(BigDecimalShape s) {
    return builtin("decimal");
  }

  /**
   * A string with the deprecated {@code @enum} trait stays a {@code string}: an {@code @enum} entry
   * need not carry the name a case would need. Its values still reach the runtime as traits.
   */
  @Override
  public Symbol stringShape(StringShape s) {
    return builtin("string");
  }

  @Override
  public Symbol timestampShape(TimestampShape s) {
    return builtin("global.System.DateTimeOffset");
  }

  @Override
  public Symbol documentShape(DocumentShape s) {
    return builtin("global.NSmithy.Core.Document");
  }

  @Override
  public Symbol enumShape(EnumShape s) {
    return declared(s);
  }

  @Override
  public Symbol intEnumShape(IntEnumShape s) {
    return declared(s);
  }

  @Override
  public Symbol structureShape(StructureShape s) {
    if (ShapeSupport.isUnit(s.getId())) {
      return builtin("global.NSmithy.Core.SmithyUnit");
    }
    // The server runtime throws this error itself, so a model that declares it binds to the
    // runtime's type.
    if (ShapeSupport.isValidationException(s.getId())) {
      return Symbol.builder()
          .name("ValidationException")
          .namespace("NSmithy.Core.Validation", ".")
          .build();
    }
    if (ValidationErrors.FIELD.equals(s.getId())) {
      return Symbol.builder()
          .name("ValidationExceptionField")
          .namespace("NSmithy.Core.Validation", ".")
          .build();
    }
    return declared(s);
  }

  @Override
  public Symbol unionShape(UnionShape s) {
    return declared(s);
  }

  @Override
  public Symbol listShape(ListShape s) {
    return builtin(element(s.getMember(), ShapeSupport.isSparse(s)) + " list");
  }

  /** A map key is always a string: the key's target shape is kept in the schema only. */
  @Override
  public Symbol mapShape(MapShape s) {
    return builtin(
        "global.Microsoft.FSharp.Collections.Map<string, "
            + element(s.getValue(), ShapeSupport.isSparse(s))
            + ">");
  }

  @Override
  public Symbol memberShape(MemberShape s) {
    return toSymbol(model.expectShape(s.getTarget()));
  }

  @Override
  public Symbol operationShape(OperationShape s) {
    return declared(s);
  }

  @Override
  public Symbol resourceShape(ResourceShape s) {
    return declared(s);
  }

  @Override
  public Symbol serviceShape(ServiceShape s) {
    return declared(s);
  }

  /** The schema class of a shape: {@code Example.Weather.Schemas.CitySchema}. */
  public Symbol schemaSymbol(Shape shape) {
    if (ShapeSupport.isValidationException(shape.getId())) {
      return Symbol.builder()
          .name("ValidationExceptionSchema")
          .namespace("NSmithy.Core.Validation", ".")
          .build();
    }
    if (ValidationErrors.FIELD.equals(shape.getId())) {
      return Symbol.builder()
          .name("ValidationExceptionFieldSchema")
          .namespace("NSmithy.Core.Validation", ".")
          .build();
    }
    // A shape another project generated keeps the name its manifest records.
    Optional<Symbol> provided = settings.providedShapes().schema(shape.getId());
    if (provided.isPresent()) {
      return provided.get();
    }
    return Symbol.builder()
        .name(FSharpNaming.typeName(shape.getId().getName()) + "Schema")
        .namespace(schemaNamespace(shape.getId().getNamespace()), ".")
        .build();
  }

  /**
   * The handler interface of an operation: {@code I{Operation}Handler} in the operation's
   * namespace, or the one its manifest records when another project generated the operation.
   */
  public Symbol handlerSymbol(OperationShape operation) {
    return settings
        .providedShapes()
        .handler(operation.getId())
        .orElseGet(() ->
            Symbol.builder()
                .name("I" + FSharpNaming.typeName(operation.getId().getName()) + "Handler")
                .namespace(settings.fsharpNamespace(operation.getId().getNamespace()), ".")
                .build());
  }

  /**
   * The union of the errors an operation can return: {@code {Operation}Error} in the operation's
   * namespace, or the one its manifest records when another project generated the operation. Empty
   * when the operation can return no modeled error.
   */
  public Optional<Symbol> errorsSymbol(OperationShape operation) {
    if (settings.providedShapes().contains(operation.getId())) {
      return settings.providedShapes().errors(operation.getId());
    }
    if (operationErrors(operation).isEmpty()) {
      return Optional.empty();
    }
    return Optional.of(
        Symbol.builder()
            .name(FSharpNaming.typeName(operation.getId().getName()) + "Error")
            .namespace(settings.fsharpNamespace(operation.getId().getNamespace()), ".")
            .build());
  }

  /**
   * The errors an operation can return, sorted by shape id: its own, and those of the service this
   * run generates when it contains the operation, so a handler returns every modeled error and
   * never raises one. Another service's errors are not added, since the run may not have their
   * types; a service's own project checks that the unions of its operations cover them (see
   * OperationHandlerGenerator).
   */
  public List<StructureShape> operationErrors(OperationShape operation) {
    if (serviceOperations == null) {
      serviceOperations =
          settings
              .service()
              .flatMap(model::getShape)
              .flatMap(Shape::asServiceShape)
              .map(service ->
                  TopDownIndex.of(model).getContainedOperations(service).stream()
                      .map(OperationShape::getId)
                      .collect(Collectors.toSet()))
              .orElse(Set.of());
    }
    Set<ShapeId> errors = new TreeSet<>(operation.getErrors());
    if (serviceOperations.contains(operation.getId())) {
      errors.addAll(model.expectShape(settings.service().get(), ServiceShape.class).getErrors());
    }
    return errors.stream().map(id -> model.expectShape(id, StructureShape.class)).toList();
  }

  /**
   * The exception class that carries an error's record through the runtime: the same name in the
   * child Exceptions namespace, or the runtime's ValidationException, which is a class already.
   */
  public Symbol exceptionSymbol(StructureShape error) {
    if (ShapeSupport.isValidationException(error.getId())) {
      return toSymbol(error);
    }
    Optional<Symbol> provided = settings.providedShapes().exception(error.getId());
    if (provided.isPresent()) {
      return provided.get();
    }
    Symbol type = toSymbol(error);
    return Symbol.builder()
        .name(type.getName())
        .namespace(type.getNamespace() + "." + EXCEPTIONS_NAMESPACE, ".")
        .build();
  }

  /**
   * The schema of the exception class that carries an error's record, which operation and service
   * schemas list: in the child Schemas namespace of the exception's namespace, or the runtime's
   * ValidationExceptionSchema.
   */
  public Symbol exceptionSchemaSymbol(StructureShape error) {
    if (ShapeSupport.isValidationException(error.getId())) {
      return schemaSymbol(error);
    }
    Symbol exception = exceptionSymbol(error);
    return Symbol.builder()
        .name(exception.getName() + "Schema")
        .namespace(exception.getNamespace() + "." + SCHEMAS_NAMESPACE, ".")
        .build();
  }

  /** The F# namespace of a Smithy namespace's schemas. */
  public String schemaNamespace(String smithyNamespace) {
    return settings.fsharpNamespace(smithyNamespace) + "." + SCHEMAS_NAMESPACE;
  }

  /** The type of a list's elements. */
  public String elementOf(ListShape list) {
    return element(list.getMember(), ShapeSupport.isSparse(list));
  }

  private String element(MemberShape member, boolean sparse) {
    String type = typeOf(model.expectShape(member.getTarget()));
    return sparse ? type + " option" : type;
  }

  private Symbol declared(Shape shape) {
    // A shape another project generated is that project's type, under the name its manifest
    // records.
    Optional<Symbol> provided = settings.providedShapes().type(shape.getId());
    if (provided.isPresent()) {
      return provided.get();
    }
    String name = FSharpNaming.typeName(shape.getId().getName());
    if (name.equals(SCHEMAS_NAMESPACE) || name.equals(EXCEPTIONS_NAMESPACE)) {
      throw new CodegenException(
          "Shape "
              + shape.getId()
              + " would generate an F# type named "
              + name
              + ", which clashes with the "
              + settings.fsharpNamespace(shape.getId().getNamespace())
              + "."
              + name
              + " namespace that holds generated "
              + (name.equals(SCHEMAS_NAMESPACE) ? "schemas" : "error exceptions")
              + ". Rename the shape, for example with the renameShapes build transform.");
    }
    return Symbol.builder()
        .name(name)
        .namespace(settings.fsharpNamespace(shape.getId().getNamespace()), ".")
        .build();
  }

  private static Symbol builtin(String type) {
    return Symbol.builder().name(type).namespace("", ".").build();
  }
}
