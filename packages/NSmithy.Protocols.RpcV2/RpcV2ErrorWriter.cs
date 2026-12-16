using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.RpcV2;

/// <summary>
/// Writes a modeled error as its members behind a <c>__type</c> discriminator holding the error's
/// absolute shape id.
/// </summary>
internal sealed class RpcV2ErrorWriter(RpcV2Format format, bool queryCompatible)
    : IErrorWriterCompiler
{
    private static readonly ShapeId AwsQueryErrorTrait = new("aws.protocols", "awsQueryError");
    private static readonly ShapeId ErrorTrait = new("smithy.api", "error");

    public Func<TError, SmithyHttpServerResponse> Compile<TError>(
        OperationErrorSchema<TError> schema
    )
        where TError : Exception
    {
        var codec = format.Codecs.FromSchema(
            schema.Schema,
            new CodecFactoryOptions { Discriminator = new("__type", schema.Id.ToString()) }
        );
        var statusCode = schema.HttpStatusCode;
        var queryError = queryCompatible ? QueryErrorHeader(schema.Schema) : null;
        return value =>
        {
            var body = codec.Serialize(value);
            var response = new SmithyHttpServerResponse
            {
                StatusCode = statusCode,
                Body = SmithyHttpServerResponse.SingleChunk(body),
                ContentLength = body.Length,
            };
            response.Headers[RpcV2Wire.ProtocolHeaderName] = [format.ProtocolHeader];
            response.Headers["Content-Type"] = [format.ContentType];
            if (queryError is not null)
            {
                response.Headers["x-amzn-query-error"] = [queryError];
            }

            return response;
        };
    }

    /// <summary>
    /// The <c>x-amzn-query-error</c> value of an error with an awsQuery code, such as
    /// <c>Customized;Sender</c>, through which an @awsQueryCompatible service tells clients the
    /// code its awsQuery form used. Null for an error without one.
    /// </summary>
    private static string? QueryErrorHeader(Schema error)
    {
        if (
            error.GetTrait(AwsQueryErrorTrait)?.Value is not { Kind: DocumentKind.Object } trait
            || !trait.AsObject().TryGetValue("code", out var code)
            || code.Kind != DocumentKind.String
        )
        {
            return null;
        }

        var fault =
            error.GetTrait(ErrorTrait)?.Value is { Kind: DocumentKind.String } kind
            && kind.AsString() == "server"
                ? "Receiver"
                : "Sender";
        return $"{code.AsString()};{fault}";
    }
}
