using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// Reads a response into a structure by its plan, the way a client reads an operation output and a
/// modeled error alike.
/// </summary>
internal static class RestResponseReader
{
    public static T Read<T, TBuilder>(
        RestStructPlan<T, TBuilder> bound,
        SmithyHttpClientResponse response,
        IRestBodyCodecFactory? errorBody
    )
    {
        var builder = bound.Schema.CreateTypedBuilder();
        bound.ReadStatusCode(builder, (int)response.StatusCode);
        foreach (var header in bound.Headers)
        {
            if (
                HttpMessages.TryGetFirstHeader(response.Headers, header.Name, out var value)
                || HttpMessages.TryGetFirstHeader(response.ContentHeaders, header.Name, out value)
            )
            {
                bound.ReadHeader(builder, header, value);
            }
        }

        bound.ReadPrefixHeaders(builder, response.Headers);

        if (bound.Payload is not null)
        {
            bound.ReadPayload(
                builder,
                HttpMessages.BytesOrNull(response.Body),
                HttpMessages.StreamOrNull(response.Body)
            );
        }
        else if (bound.BodyCodec is { } codec && response.Content.Length > 0)
        {
            if (errorBody is null)
            {
                codec.ReadInto(response.Content, builder);
            }
            else
            {
                errorBody.ReadErrorBody(codec, response.Content, builder);
            }
        }

        // A client is not authoritative for @required: a member the service left out anywhere is
        // read as its zero value (Smithy's client error correction) instead of failing the call.
        bound.Schema.CompleteMembers(builder, WireReadMode.Lenient);
        return bound.Schema.Build(builder);
    }
}
