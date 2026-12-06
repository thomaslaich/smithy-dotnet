package io.github.thomaslaich.nsmithy.csharp.codegen.integrations;

import java.util.List;
import java.util.Objects;
import software.amazon.smithy.codegen.core.Symbol;
import software.amazon.smithy.utils.SmithyUnstableApi;

/**
 * An {@code IClientInterceptor} attached to one operation's binding. The generated client
 * constructs it once per client instance, at construction, as {@code new Type(arguments)}. An
 * integration describes the construction; the generator renders it, so integrations never write C#
 * and never depend on the generated constructor's local names.
 *
 * @param type the interceptor's C# type
 * @param genericOverOperation whether {@code type} takes the operation's input and output types as
 *     type arguments, rendered as {@code new Type<TInput, TOutput>(...)}
 * @param arguments the constructor arguments, in order
 */
@SmithyUnstableApi
public record ClientOperationInterceptor(
    Symbol type, boolean genericOverOperation, List<Argument> arguments) {

  public ClientOperationInterceptor {
    Objects.requireNonNull(type, "type");
    arguments = List.copyOf(arguments);
  }

  /** {@code new Type(arguments)}. */
  public static ClientOperationInterceptor of(Symbol type, Argument... arguments) {
    return new ClientOperationInterceptor(type, false, List.of(arguments));
  }

  /** {@code new Type<TInput, TOutput>(arguments)}, closed over the operation's types. */
  public static ClientOperationInterceptor genericOf(Symbol type, Argument... arguments) {
    return new ClientOperationInterceptor(type, true, List.of(arguments));
  }

  /** A constructor argument. */
  public sealed interface Argument {

    /**
     * The value of a client config property, read once at construction, of the property's type. The
     * property must be one an integration declares for the service through {@link
     * CSharpIntegration#clientConfigProperties}.
     */
    static Argument config(ClientConfigProperty property) {
      return new ConfigValue(property);
    }

    /** The operation's schema, an {@code OperationSchema<TInput, TOutput>}. */
    static Argument operationSchema() {
      return OperationSchema.INSTANCE;
    }

    /** A C# string literal. */
    static Argument string(String value) {
      return new StringValue(value);
    }

    /** A C# {@code bool} literal. */
    static Argument bool(boolean value) {
      return new BoolValue(value);
    }

    /** A C# integer literal, typed by C# as {@code int} or {@code long} by its value. */
    static Argument integer(long value) {
      return new IntegerValue(value);
    }
  }

  /** See {@link Argument#config}. */
  public record ConfigValue(ClientConfigProperty property) implements Argument {
    public ConfigValue {
      Objects.requireNonNull(property, "property");
    }
  }

  /** See {@link Argument#operationSchema}. */
  public enum OperationSchema implements Argument {
    INSTANCE
  }

  /** See {@link Argument#string}. */
  public record StringValue(String value) implements Argument {
    public StringValue {
      Objects.requireNonNull(value, "value");
    }
  }

  /** See {@link Argument#bool}. */
  public record BoolValue(boolean value) implements Argument {}

  /** See {@link Argument#integer}. */
  public record IntegerValue(long value) implements Argument {}
}
