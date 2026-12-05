using NSmithy.Http;

namespace NSmithy.Aws;

/// <summary>A client operation protocol that forwards everything to another.</summary>
internal abstract class DecoratedClientOperationProtocol<TInput, TOutput>(
    IClientOperationProtocol<TInput, TOutput> inner
) : IClientOperationProtocol<TInput, TOutput>
{
    protected IClientOperationProtocol<TInput, TOutput> Inner { get; } = inner;

    public virtual SmithyHttpRequest SerializeRequest(
        TInput input,
        CancellationToken cancellationToken = default
    ) => Inner.SerializeRequest(input, cancellationToken);

    public virtual ValueTask<TOutput> DeserializeResponseAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) => Inner.DeserializeResponseAsync(response, cancellationToken);

    public bool IsErrorResponse(SmithyHttpClientResponse response) =>
        Inner.IsErrorResponse(response);

    public ValueTask<Exception?> DeserializeErrorAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) => Inner.DeserializeErrorAsync(response, cancellationToken);

    public string? ReadErrorCode(SmithyHttpClientResponse response) =>
        Inner.ReadErrorCode(response);
}
