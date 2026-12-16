using Microsoft.Extensions.DependencyInjection;
using NSmithy.Core.Serde;
using NSmithy.Core.Validation;
using NSmithy.Http;
using NSmithy.Server;

internal static class ProtocolTestExtensions
{
    public static async Task AssertValidationErrorAsync<TInput, TOutput>(
        this IProtocol protocol,
        ServiceSchema service,
        OperationSchema<TInput, TOutput> schema,
        SmithyHttpRequest request,
        string expectedPath
    )
    {
        var operation = ServerOperation.Create(
            schema,
            _ => (_, _) => throw new InvalidOperationException("Invalid input reached the handler.")
        );
        var catalog = new ServiceOperationCatalog(service, operation);
        var dispatcher = catalog.DispatchersFor(protocol)[schema.Id];
        using var services = new ServiceCollection().BuildServiceProvider();
        using var response = await dispatcher.DispatchAsync(
            SmithyServerRuntime.Default,
            request,
            services
        );
        var error = Assert.IsType<ValidationException>(response.Error);
        Assert.Equal(expectedPath, Assert.Single(error.FieldList).Path);
    }

    public static SmithyHttpRequest SerializeRequest<TInput, TOutput>(
        this IClientOperationProtocol<TInput, TOutput> protocol,
        TInput input
    ) => protocol.SerializeRequest(input);

    public static TOutput DeserializeResponse<TInput, TOutput>(
        this IClientOperationProtocol<TInput, TOutput> protocol,
        SmithyHttpClientResponse response
    ) => protocol.DeserializeResponseAsync(response).AsTask().GetAwaiter().GetResult();

    /// <summary>The modeled error a response resolves to, or null.</summary>
    public static async Task<Exception?> ReadModeledErrorAsync<TInput, TOutput>(
        this IClientOperationProtocol<TInput, TOutput> protocol,
        SmithyHttpClientResponse response
    ) => (await protocol.ReadErrorAsync(response))?.ModeledError;

    public static TInput DeserializeRequest<TInput, TOutput>(
        this IServerOperationProtocol<TInput, TOutput> protocol,
        SmithyHttpRequest request
    ) => protocol.DeserializeRequestAsync(request).AsTask().GetAwaiter().GetResult();

    public static SmithyHttpServerResponse SerializeResponse<TInput, TOutput>(
        this IServerOperationProtocol<TInput, TOutput> protocol,
        TOutput output
    ) => protocol.SerializeResponse(output);

    /// <summary>
    /// Both sides of an operation, each from its own <see cref="IServiceProtocol"/> method, as one
    /// object for round-trip tests.
    /// </summary>
    public static ProtocolSides<TInput, TOutput> ForOperation<TInput, TOutput>(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation
    ) => new(protocol.ForClientOperation(operation), protocol.ForServerOperation(operation));

    /// <summary>Asserts that each side implements only its own interface.</summary>
    public static void AssertSeparateSides<TInput, TOutput>(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation
    )
    {
        Assert.False(
            protocol.ForClientOperation(operation) is IServerOperationProtocol<TInput, TOutput>
        );
        Assert.False(
            protocol.ForServerOperation(operation) is IClientOperationProtocol<TInput, TOutput>
        );
    }

    public static ProtocolSides<TInput, TOutput> ForOutputEventStreamOperation<
        TInput,
        TOutput,
        TOutputEvent
    >(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation,
        Schema<TOutputEvent> outputEvent
    ) => protocol.ForOperation(operation);

    public static ProtocolSides<TInput, TOutput> ForInputEventStreamOperation<
        TInput,
        TInputEvent,
        TOutput
    >(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation,
        Schema<TInputEvent> inputEvent
    ) => protocol.ForOperation(operation);

    public static ProtocolSides<TInput, TOutput> ForDuplexEventStreamOperation<
        TInput,
        TOutput,
        TInputEvent,
        TOutputEvent
    >(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation,
        Schema<TInputEvent> inputEvent,
        Schema<TOutputEvent> outputEvent
    ) => protocol.ForOperation(operation);
}

internal sealed class ProtocolSides<TInput, TOutput>(
    IClientOperationProtocol<TInput, TOutput> client,
    IServerOperationProtocol<TInput, TOutput> server
) : IClientOperationProtocol<TInput, TOutput>, IServerOperationProtocol<TInput, TOutput>
{
    public bool StreamsRequestBody => server.StreamsRequestBody;

    public SmithyHttpRequest SerializeRequest(
        TInput input,
        CancellationToken cancellationToken = default
    ) => client.SerializeRequest(input, cancellationToken);

    public ValueTask<TOutput> DeserializeResponseAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) => client.DeserializeResponseAsync(response, cancellationToken);

    public ValueTask<ResponseError?> ReadErrorAsync(
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default
    ) => client.ReadErrorAsync(response, cancellationToken);

    public ValueTask<TInput> DeserializeRequestAsync(
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default
    ) => server.DeserializeRequestAsync(request, cancellationToken);

    public SmithyHttpServerResponse SerializeResponse(
        TOutput output,
        CancellationToken cancellationToken = default
    ) => server.SerializeResponse(output, cancellationToken);

    public bool TrySerializeError(Exception exception, out SmithyHttpServerResponse response) =>
        server.TrySerializeError(exception, out response);
}
