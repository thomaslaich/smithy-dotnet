using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Http;

/// <summary>
/// Resolves an error response to one of an operation's modeled errors, and reads the error code
/// it carries. The client counterpart of <see cref="ModeledErrorSerializer"/>: built once per
/// operation from the operation's errors, an <see cref="IErrorReaderCompiler"/>, the protocol's
/// error discriminator, and its <see cref="ModeledErrorPolicy"/>.
/// </summary>
public sealed class ModeledErrorDeserializer
{
    private readonly CompiledError[] errors;
    private readonly Func<SmithyHttpClientResponse, string?> discriminator;
    private readonly ModeledErrorPolicy policy;

    private ModeledErrorDeserializer(
        CompiledError[] errors,
        Func<SmithyHttpClientResponse, string?> discriminator,
        ModeledErrorPolicy policy
    )
    {
        this.errors = errors;
        this.discriminator = discriminator;
        this.policy = policy;
    }

    /// <summary>Compiles each of an operation's modeled errors with <paramref name="reader"/>.</summary>
    /// <param name="errors">The operation's modeled errors, service errors included.</param>
    /// <param name="reader">Compiles the function that reads each error from a response.</param>
    /// <param name="discriminator">
    /// Reads the error type a response names (a shape name or id, or a wire code), or null.
    /// </param>
    /// <param name="policy">How a response without a matching discriminator resolves.</param>
    /// <param name="wireCode">
    /// The code a response names an error by when it differs from the shape name, such as an
    /// <c>awsQueryError</c> code. Null to match shape names and ids only.
    /// </param>
    public static ModeledErrorDeserializer Compile(
        IReadOnlyList<IOperationErrorSchema> errors,
        IErrorReaderCompiler reader,
        Func<SmithyHttpClientResponse, string?> discriminator,
        ModeledErrorPolicy policy,
        Func<IOperationErrorSchema, string?>? wireCode = null
    )
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(discriminator);
        ArgumentNullException.ThrowIfNull(policy);
        var compiler = new Compiler(reader, wireCode);
        return new ModeledErrorDeserializer(
            [.. errors.Select(error => error.Accept(compiler))],
            discriminator,
            policy
        );
    }

    /// <summary>
    /// Whether a response is an error by its HTTP status: 400 or above. The rule every HTTP
    /// protocol but gRPC applies.
    /// </summary>
    public static bool IsHttpError(SmithyHttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return (int)response.StatusCode >= 400;
    }

    /// <summary>
    /// The error a response carries when it is an error by <see cref="IsHttpError"/>, else null.
    /// </summary>
    public ResponseError? ReadHttpError(SmithyHttpClientResponse response) =>
        IsHttpError(response) ? Read(response) : null;

    /// <summary>
    /// Reads an error response: the modeled error it resolves to, if any, and its error code.
    /// The caller has already decided that the response is an error.
    /// </summary>
    public ResponseError Read(SmithyHttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        if (errors.Length == 0)
        {
            return new ResponseError(null, ReadErrorCode(response, TryDiscriminate(response)));
        }

        var errorType = discriminator(response);
        return new ResponseError(Resolve(response, errorType), ReadErrorCode(response, errorType));
    }

    private Exception? Resolve(SmithyHttpClientResponse response, string? errorType)
    {
        if (errorType is not null)
        {
            // A response that names an error the operation does not model is not one of its
            // modeled errors, whatever its status code.
            foreach (var error in errors)
            {
                if (error.Matches(errorType))
                {
                    return error.Deserialize(response);
                }
            }

            return null;
        }

        if (policy.RequiresDiscriminator)
        {
            return null;
        }

        if (policy.HttpStatusFallback)
        {
            var status = (int)response.StatusCode;
            foreach (var error in errors)
            {
                if (error.HttpStatusCode == status)
                {
                    return error.Deserialize(response);
                }
            }

            if (response.Content.Length == 0)
            {
                return null;
            }
        }

        return errors[0].Deserialize(response);
    }

    private string? ReadErrorCode(SmithyHttpClientResponse response, string? errorType) =>
        (policy.QueryErrorCode ? ReadQueryErrorCode(response) : null)
        ?? (string.IsNullOrWhiteSpace(errorType) ? null : NormalizeErrorType(errorType));

    // With no modeled error to resolve, a body the discriminator cannot read only means the
    // response names no error.
    private string? TryDiscriminate(SmithyHttpClientResponse response)
    {
        try
        {
            return discriminator(response);
        }
        catch (Exception exception)
            when (exception
                    is FormatException
                        or InvalidOperationException
                        or System.Xml.XmlException
                        or System.Text.Json.JsonException
            )
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="value"/> without a namespace (<c>ns#Name</c>) or a trailing <c>:</c>
    /// suffix. Empty when <paramref name="value"/> is null or whitespace.
    /// </summary>
    public static string NormalizeErrorType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var text = value;
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            text = text[..colon];
        }

        var hash = text.LastIndexOf('#');
        if (hash >= 0)
        {
            text = text[(hash + 1)..];
        }

        return text;
    }

    /// <summary>
    /// The first value of the header <paramref name="name"/>, matched case-insensitively, or null
    /// when <paramref name="headers"/> has no value for it.
    /// </summary>
    public static string? TryGetFirstHeaderValue(
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers,
        string name
    )
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(name);

        foreach (var header in headers)
        {
            if (
                string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)
                && header.Value.Count > 0
            )
            {
                return header.Value[0];
            }
        }

        return null;
    }

    /// <summary>
    /// The code in an <c>x-amzn-query-error</c> header, such as <c>Customized</c> from
    /// <c>Customized;Sender</c>, through which an <c>@awsQueryCompatible</c> service tells a client
    /// the code its awsQuery form used for an error. Null when the response carries none.
    /// </summary>
    private static string? ReadQueryErrorCode(SmithyHttpClientResponse response)
    {
        var value = TryGetFirstHeaderValue(response.Headers, "x-amzn-query-error");
        if (value is null)
        {
            return null;
        }

        var semicolon = value.IndexOf(';', StringComparison.Ordinal);
        var code = (semicolon >= 0 ? value[..semicolon] : value).Trim();
        return code.Length == 0 ? null : code;
    }

    private sealed class CompiledError(
        ShapeId id,
        string? wireCode,
        int httpStatusCode,
        Func<SmithyHttpClientResponse, Exception> deserialize
    )
    {
        private readonly string name = id.Name;
        private readonly string absolute = id.ToString();

        public int HttpStatusCode { get; } = httpStatusCode;

        public Func<SmithyHttpClientResponse, Exception> Deserialize { get; } = deserialize;

        public bool Matches(string errorType) =>
            string.Equals(errorType, wireCode, StringComparison.Ordinal)
            || string.Equals(errorType, name, StringComparison.Ordinal)
            || string.Equals(errorType, absolute, StringComparison.Ordinal);
    }

    private sealed class Compiler(
        IErrorReaderCompiler reader,
        Func<IOperationErrorSchema, string?>? wireCode
    ) : IOperationErrorSchemaVisitor<CompiledError>
    {
        public CompiledError Visit<TError>(OperationErrorSchema<TError> error)
            where TError : Exception
        {
            var read = reader.Compile(error);
            return new CompiledError(
                error.Id,
                wireCode?.Invoke(error),
                error.HttpStatusCode,
                response => read(response)
            );
        }
    }
}

/// <summary>
/// How a <see cref="ModeledErrorDeserializer"/> resolves a response whose discriminator names no
/// error, and where it reads the error code from.
/// </summary>
public sealed class ModeledErrorPolicy
{
    private ModeledErrorPolicy(
        bool requiresDiscriminator,
        bool httpStatusFallback,
        bool queryErrorCode
    )
    {
        RequiresDiscriminator = requiresDiscriminator;
        HttpStatusFallback = httpStatusFallback;
        QueryErrorCode = queryErrorCode;
    }

    /// <summary>
    /// For REST, AWS JSON and AWS Query: a response without a discriminator resolves to the error
    /// whose HTTP status it has, else to the first error unless its body is empty.
    /// </summary>
    public static ModeledErrorPolicy DiscriminatorOrHttpStatus { get; } = new(false, true, false);

    /// <summary>
    /// For rpc-style protocols (rpcv2Cbor, gRPC), whose modeled errors always carry a
    /// discriminator: a response without one carries no modeled error.
    /// </summary>
    public static ModeledErrorPolicy DiscriminatorRequired { get; } = new(true, false, false);

    /// <summary>A response without a discriminator carries no modeled error.</summary>
    public bool RequiresDiscriminator { get; }

    /// <summary>A response without a discriminator resolves by its HTTP status.</summary>
    public bool HttpStatusFallback { get; }

    /// <summary>
    /// The error code comes from an <c>x-amzn-query-error</c> header first, as an
    /// <c>@awsQueryCompatible</c> service sends it.
    /// </summary>
    public bool QueryErrorCode { get; }

    /// <summary>
    /// This policy, reading the error code from an <c>x-amzn-query-error</c> header first when
    /// <paramref name="enabled"/>.
    /// </summary>
    public ModeledErrorPolicy WithQueryErrorCode(bool enabled = true) =>
        enabled == QueryErrorCode ? this : new(RequiresDiscriminator, HttpStatusFallback, enabled);
}

/// <summary>
/// An error response as a protocol reads it: the modeled error it resolves to, if any, and the
/// error code it carries.
/// </summary>
public sealed class ResponseError(Exception? modeledError, string? errorCode)
{
    /// <summary>
    /// One of the operation's modeled exceptions, or null when the response matches none. The
    /// client runtime disposes a streaming response body after reading the error, so it must not
    /// retain the live stream.
    /// </summary>
    public Exception? ModeledError { get; } = modeledError;

    /// <summary>
    /// The error's name without a namespace, such as <c>InvalidInstanceID.NotFound</c>, by the
    /// protocol's own rules. Null when the response names no error.
    /// </summary>
    public string? ErrorCode { get; } = errorCode;
}

/// <summary>
/// Compiles one modeled error into the function that reads it from an error response, with the
/// error's CLR type in scope. Compilation runs once per operation; the returned function runs per
/// response.
/// </summary>
public interface IErrorReaderCompiler
{
    Func<SmithyHttpClientResponse, TError> Compile<TError>(OperationErrorSchema<TError> schema)
        where TError : Exception;
}

/// <summary>
/// Reads errors whose payload is the whole error structure in a codec's format.
/// <paramref name="payload"/> extracts that payload from the response, applying any protocol
/// framing.
/// </summary>
public sealed class CodecErrorReader(
    ICodecFactory codecs,
    Func<SmithyHttpClientResponse, ReadOnlyMemory<byte>> payload
) : IErrorReaderCompiler
{
    public Func<SmithyHttpClientResponse, TError> Compile<TError>(
        OperationErrorSchema<TError> schema
    )
        where TError : Exception
    {
        ArgumentNullException.ThrowIfNull(schema);
        // Only a client reads an error response, and it fills a required member the service left
        // out rather than failing.
        var codec = codecs.FromSchema(
            schema.Schema,
            new CodecFactoryOptions { ReadMode = WireReadMode.Lenient }
        );
        return response => codec.Deserialize(payload(response));
    }
}
