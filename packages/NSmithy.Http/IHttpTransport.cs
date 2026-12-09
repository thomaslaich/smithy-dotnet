namespace NSmithy.Http;

public enum SmithyHttpClientResponseMode
{
    /// <summary>Read the whole body: return it as <see cref="SmithyHttpBody.Bytes"/>, or <see cref="SmithyHttpBody.Empty"/> when there is none.</summary>
    Buffer,

    /// <summary>Return the body as a <see cref="SmithyHttpBody.Streaming"/> for the caller to read.</summary>
    Stream,
}

public interface IHttpTransport
{
    Task<SmithyHttpClientResponse> SendAsync(
        SmithyHttpRequest request,
        SmithyHttpClientResponseMode responseMode,
        CancellationToken cancellationToken = default
    );
}
