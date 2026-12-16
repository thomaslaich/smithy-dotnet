using System.Net;
using System.Runtime.InteropServices;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Grpc;

/// <summary>Builds the server responses that carry outputs and modeled errors.</summary>
internal static class GrpcServerResponse
{
    // The message is framed in place: the header's bytes are reserved, the codec writes the payload
    // after them into pooled memory the response owns, and the header is filled in once the
    // payload's length is known. Nothing is copied into a frame of its own.
    public static SmithyHttpServerResponse Unary<T>(
        ICodec<T> codec,
        T value,
        ref int sizeHint,
        Func<Exception?, IReadOnlyList<KeyValuePair<string, string>>> trailers
    )
    {
        var buffer = new SmithyPooledBuffer(sizeHint);
        buffer.GetSpan(GrpcMessageFraming.HeaderLength);
        buffer.Advance(GrpcMessageFraming.HeaderLength);
        codec.Serialize(value, buffer);
        sizeHint = buffer.WrittenCount;
        GrpcMessageFraming.WriteHeader(
            MemoryMarshal.AsMemory(buffer.WrittenMemory).Span,
            buffer.WrittenCount - GrpcMessageFraming.HeaderLength
        );
        var response = new SmithyHttpServerResponse
        {
            StatusCode = (int)HttpStatusCode.OK,
            Body = SmithyHttpServerResponse.SingleChunk(buffer),
            ContentLength = buffer.WrittenCount,
            Trailers = trailers,
        };
        response.Headers["Content-Type"] = [GrpcProtocol.ContentType];
        return response;
    }

    public static SmithyHttpServerResponse Unary(
        byte[] framedBody,
        Func<Exception?, IReadOnlyList<KeyValuePair<string, string>>> trailers
    )
    {
        var response = new SmithyHttpServerResponse
        {
            StatusCode = (int)HttpStatusCode.OK,
            Body = SmithyHttpServerResponse.SingleChunk(framedBody),
            ContentLength = framedBody.Length,
            Trailers = trailers,
        };
        response.Headers["Content-Type"] = [GrpcProtocol.ContentType];
        return response;
    }

    public static SmithyHttpServerResponse Streaming(
        IAsyncEnumerable<ReadOnlyMemory<byte>> body,
        Func<Exception?, IReadOnlyList<KeyValuePair<string, string>>> trailers
    )
    {
        var response = new SmithyHttpServerResponse
        {
            StatusCode = (int)HttpStatusCode.OK,
            Body = body,
            Trailers = trailers,
        };
        response.Headers["Content-Type"] = [GrpcProtocol.ContentType];
        return response;
    }
}
