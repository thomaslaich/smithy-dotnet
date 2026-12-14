using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// Reads a modeled error the way a response is read: header and payload bindings first, then
/// the remaining members from the body.
/// </summary>
internal sealed class RestErrorReader(RestBodyFormat format) : IErrorReaderCompiler
{
    public Func<SmithyHttpClientResponse, TError> Compile<TError>(
        OperationErrorSchema<TError> schema
    )
        where TError : Exception =>
        schema.Schema.Resolved is IStructSchema<TError> structure
            ? structure.Accept(new ErrorStructReader<TError>(format))
            : throw new InvalidOperationException(
                $"Error schema '{schema.Schema.Id}' must be a structure schema."
            );

    private sealed class ErrorStructReader<TError>(RestBodyFormat format)
        : IStructSchemaVisitor<TError, Func<SmithyHttpClientResponse, TError>>
    {
        public Func<SmithyHttpClientResponse, TError> Visit<TBuilder>(
            StructSchema<TError, TBuilder> schema
        )
        {
            var bound = RestStructPlan<TError, TBuilder>.Compile(
                schema,
                HttpBindingSide.Response,
                format,
                emptyStructOnNullPayload: false
            );
            if (bound.PayloadMember is null && bound.BodyMemberNames.Count > 0)
            {
                bound.BodyCodec = bound.CompileBodyCodec(
                    format.Codecs,
                    new CodecFactoryOptions
                    {
                        MaterializeTopLevelDefaults = true,
                        ReadMode = WireReadMode.Lenient,
                    }
                );
            }

            return response =>
                RestResponseReader.Read(bound, response, format.Codecs.PrepareErrorBody);
        }
    }
}
