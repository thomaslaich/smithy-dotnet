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
        var binding = catalog.Bind(protocol)[schema.Id];
        using var services = new ServiceCollection().BuildServiceProvider();
        using var response = await binding.DispatchAsync(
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
    /// Both halves as one object. Production code takes one side or the other from
    /// <see cref="IServiceProtocol"/> so neither compiles the other's work, but a round-trip test
    /// wants a single object. A protocol whose server operation answers both sides is used as is
    /// and otherwise each half comes from its own side, as REST's do.
    /// </summary>
    public static IOperationProtocol<TInput, TOutput> ForOperation<TInput, TOutput>(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation
    )
    {
        var server = protocol.ForServerOperation(operation);
        return server as IOperationProtocol<TInput, TOutput>
            ?? new BothSides<TInput, TOutput>(protocol.ForClientOperation(operation), server);
    }

    private sealed class BothSides<TInput, TOutput>(
        IClientOperationProtocol<TInput, TOutput> client,
        IServerOperationProtocol<TInput, TOutput> server
    ) : IOperationProtocol<TInput, TOutput>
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

    public static IOperationProtocol<TInput, TOutput> ForOutputEventStreamOperation<
        TInput,
        TOutput,
        TOutputEvent
    >(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation,
        Schema<TOutputEvent> outputEvent
    ) => protocol.ForOperation(operation);

    public static IOperationProtocol<TInput, TOutput> ForInputEventStreamOperation<
        TInput,
        TInputEvent,
        TOutput
    >(
        this IServiceProtocol protocol,
        OperationSchema<TInput, TOutput> operation,
        Schema<TInputEvent> inputEvent
    ) => protocol.ForOperation(operation);

    public static IOperationProtocol<TInput, TOutput> ForDuplexEventStreamOperation<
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
