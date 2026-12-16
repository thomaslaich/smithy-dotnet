using System.Globalization;
using NSmithy.Codecs.Proto;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Grpc;

/// <summary>
/// Writes a modeled error as a framed message whose trailers carry the mapped
/// <c>grpc-status</c> and the error's shape id.
/// </summary>
internal sealed class GrpcErrorWriter : IErrorWriterCompiler
{
    public static GrpcErrorWriter Instance { get; } = new();

    public Func<TError, SmithyHttpServerResponse> Compile<TError>(
        OperationErrorSchema<TError> schema
    )
        where TError : Exception
    {
        var codec = ProtoCodecFactory.Default.FromSchema(schema.Schema);
        var errorShapeId = schema.Id.ToString();
        IReadOnlyList<KeyValuePair<string, string>> trailers =
        [
            new(
                GrpcProtocol.GrpcStatusHeader,
                ((int)GrpcStatusMapping.FromHttpStatus(schema.HttpStatusCode)).ToString(
                    CultureInfo.InvariantCulture
                )
            ),
            new(GrpcProtocol.GrpcMessageHeader, errorShapeId),
            new(GrpcProtocol.ErrorShapeHeader, errorShapeId),
        ];
        var sizeHint = 256;
        return value => GrpcServerResponse.Unary(codec, value, ref sizeHint, _ => trailers);
    }
}
