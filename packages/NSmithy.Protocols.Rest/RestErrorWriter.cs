using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// An error-response writer with every schema-derived decision already made. Produced by
/// <see cref="RestErrorWriter.CompileSerializer"/> once per error shape and invoked per response.
/// </summary>
internal delegate SmithyHttpServerResponse RestErrorSerializer<in TError>(
    TError value,
    string errorShapeId,
    int statusCode
);

/// <summary>
/// Writes a modeled error the way a response is written, naming the error in the dialect's error
/// type header.
/// </summary>
internal sealed class RestErrorWriter(
    IRestBodyCodecFactory codecFactory,
    bool stringPayloadsAsText,
    string errorTypeHeader
) : IErrorWriterCompiler
{
    public Func<TError, SmithyHttpServerResponse> Compile<TError>(
        OperationErrorSchema<TError> schema
    )
        where TError : Exception
    {
        var serialize = CompileSerializer(schema.Schema);
        var errorShapeId = schema.Id.ToString();
        var statusCode = schema.HttpStatusCode;
        return value => serialize(value, errorShapeId, statusCode);
    }

    /// <summary>
    /// Compiles an error shape into a response writer, resolving everything the shape determines —
    /// which members bind to headers, which to the body, the projected body codec — once instead of
    /// per response.
    /// </summary>
    /// <remarks>
    /// The shape id and status code stay parameters rather than being baked in, because the
    /// malformed-request schema is one shape serving several of each.
    /// </remarks>
    public RestErrorSerializer<TError> CompileSerializer<TError>(Schema<TError> errorSchema)
    {
        ArgumentNullException.ThrowIfNull(errorSchema);

        if (errorSchema.Resolved is not IStructSchema<TError> schema)
        {
            throw new InvalidOperationException(
                $"Error schema '{errorSchema.Id}' must be a structure schema."
            );
        }

        return schema.Accept(new StructuredErrorCompiler<TError>(this));
    }

    private sealed class StructuredErrorCompiler<TError>(RestErrorWriter writer)
        : IStructSchemaVisitor<TError, RestErrorSerializer<TError>>
    {
        public RestErrorSerializer<TError> Visit<TBuilder>(StructSchema<TError, TBuilder> schema) =>
            writer.CompileStructuredError(schema);
    }

    private RestErrorSerializer<TError> CompileStructuredError<TError, TBuilder>(
        StructSchema<TError, TBuilder> schema
    )
    {
        var bound = RestStructPlan<TError, TBuilder>.Compile(
            schema,
            HttpBindingSide.Response,
            codecFactory,
            stringPayloadsAsText,
            emptyStructOnNullPayload: false
        );

        // The body codec is compiled here, once: without that the projected schema was rebuilt and a
        // whole codec recompiled for every error served.
        var codec = bound.Payload is null
            ? bound.CompileBodyCodec(
                codecFactory,
                new CodecFactoryOptions { MaterializeTopLevelDefaults = true }
            )
            : null;
        var contentType = codecFactory.ContentType;

        return (value, errorShapeId, statusCode) =>
        {
            var headers = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.OrdinalIgnoreCase
            )
            {
                [errorTypeHeader] = [LocalName(errorShapeId)],
            };
            var parts = RestResponseWriter.WriteHeaders(bound, value, headers);

            var contentHeaders = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.OrdinalIgnoreCase
            );
            var body = codec is null
                ? parts.Payload
                : new RestBody(codec.Serialize(value), contentType);
            if (body.ContentType is not null)
            {
                contentHeaders["Content-Type"] = [body.ContentType];
            }

            return RestResponseWriter.ToServerResponse(
                statusCode,
                HttpMessages.FromBytes(body.Content),
                headers,
                contentHeaders
            );
        };
    }

    private static string LocalName(string shapeId)
    {
        var hash = shapeId.LastIndexOf('#');
        return hash >= 0 ? shapeId[(hash + 1)..] : shapeId;
    }
}
