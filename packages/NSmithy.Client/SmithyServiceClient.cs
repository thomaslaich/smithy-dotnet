using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>
/// The runtime and protocol for one service. Disposing the client releases only the
/// HttpClient it created. Supplied clients and runtimes remain caller-owned.
/// </summary>
public sealed class SmithyServiceClient : IDisposable
{
    private readonly ShapeId serviceId;
    private readonly Func<string>? idempotencyTokenProvider;
    private readonly HttpClient? ownedHttpClient;

    private SmithyServiceClient(
        ShapeId serviceId,
        SmithyClientRuntime runtime,
        IServiceProtocol serviceProtocol,
        Func<string>? idempotencyTokenProvider,
        HttpClient? ownedHttpClient = null
    )
    {
        this.serviceId = serviceId;
        Runtime = runtime;
        ServiceProtocol = serviceProtocol;
        this.idempotencyTokenProvider = idempotencyTokenProvider;
        this.ownedHttpClient = ownedHttpClient;
    }

    public SmithyClientRuntime Runtime { get; }

    public IServiceProtocol ServiceProtocol { get; }

    /// <summary>Provides a token for an omitted <c>@idempotencyToken</c> member.</summary>
    public string CreateIdempotencyToken() =>
        idempotencyTokenProvider is null ? Guid.NewGuid().ToString() : idempotencyTokenProvider();

    /// <summary>Creates a reusable handle for an operation of this service.</summary>
    /// <param name="authSchemeIds">The operation's effective auth scheme ids, in priority order.</param>
    /// <param name="hostPrefix">Expands the operation's <c>@endpoint</c> host prefix, if any.</param>
    public ClientOperation<TInput, TOutput> Operation<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation,
        IReadOnlyList<string>? authSchemeIds = null,
        Func<TInput, string>? hostPrefix = null
    )
    {
        ArgumentNullException.ThrowIfNull(operation);
        return new ClientOperation<TInput, TOutput>(
            Runtime,
            serviceId,
            operation.Id,
            ServiceProtocol.ForClientOperation(operation),
            authSchemeIds,
            hostPrefix,
            operation
        );
    }

    /// <summary>
    /// Creates a runtime using common configuration and generated service defaults. A supplied
    /// HttpClient retains its version settings; modeled preferences apply only to an owned client
    /// using the default protocol. The caller's configuration is never modified.
    /// </summary>
    /// <param name="modeledEndpointResolver">
    /// Creates the service's generated endpoint resolver from the configured endpoint (null when
    /// none is set). Used unless <c>Config.EndpointResolver</c> is set; a service without endpoint
    /// rules passes null and requires either a configured endpoint or a custom resolver.
    /// </param>
    /// <param name="serviceInterceptors">
    /// Interceptors the generated client adds for its service, such as AWS checksums. They run
    /// after <c>Config.Interceptors</c> on the request side and before them on the response side.
    /// </param>
    public static SmithyServiceClient Create(
        ServiceSchema service,
        SmithyClientConfig config,
        Func<IProtocol> defaultProtocol,
        IReadOnlyList<string> modeledAuthSchemes,
        SmithyHttpVersionPreference? modeledHttpVersion = null,
        HttpClient? httpClient = null,
        Func<Uri?, IEndpointResolver>? modeledEndpointResolver = null,
        IReadOnlyList<IClientInterceptor>? serviceInterceptors = null
    )
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(defaultProtocol);
        ArgumentNullException.ThrowIfNull(modeledAuthSchemes);

        var endpoint = config.Endpoint ?? httpClient?.BaseAddress;
        var endpointResolver = config.EndpointResolver ?? modeledEndpointResolver?.Invoke(endpoint);
        if (endpoint is null && endpointResolver is null)
        {
            throw new ArgumentException(
                "Set Config.Endpoint, httpClient.BaseAddress, or Config.EndpointResolver, or provide modeled endpoint rules.",
                nameof(config)
            );
        }
        var protocol = config.Protocol ?? defaultProtocol();
        var serviceProtocol = protocol.ForService(service);
        var authSchemes = SmithyAuthSchemeResolver.ResolveSchemes(
            service,
            modeledAuthSchemes,
            config.AuthSchemes
        );
        HttpClient? ownedClient = null;
        try
        {
            if (httpClient is null)
            {
                ownedClient = new HttpClient();
                ConfigureHttpClient(ownedClient, config, () => protocol, modeledHttpVersion);
                httpClient = ownedClient;
            }

            var runtime = new SmithyClientRuntime(
                new HttpClientTransport(httpClient),
                serviceInterceptors is { Count: > 0 }
                    ? [.. config.Interceptors, .. serviceInterceptors]
                    : config.Interceptors,
                config.RetryStrategy,
                endpoint,
                config.OperationTimeout,
                endpointResolver,
                authSchemes,
                config.DisableHostPrefixInjection,
                config.UserAgent
            );
            return new SmithyServiceClient(
                service.Id,
                runtime,
                serviceProtocol,
                config.IdempotencyTokenProvider,
                ownedClient
            );
        }
        catch
        {
            ownedClient?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Applies protocol defaults to an owned or factory-created HttpClient. Factory registrations
    /// call this before application configuration so the application's overrides take precedence.
    /// Do not call this on a caller-supplied client whose settings should be preserved.
    /// </summary>
    public static void ConfigureHttpClient(
        HttpClient client,
        SmithyClientConfig config,
        Func<IProtocol> defaultProtocol,
        SmithyHttpVersionPreference? modeledHttpVersion = null
    )
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(defaultProtocol);
        var preference = config.Protocol is { } protocol
            ? protocol.HttpVersionPreference
            : modeledHttpVersion ?? defaultProtocol().HttpVersionPreference;
        preference.Apply(client);
    }

    /// <summary>
    /// Uses a caller-owned runtime. Only Protocol and IdempotencyTokenProvider come from config.
    /// </summary>
    public static SmithyServiceClient FromRuntime(
        ServiceSchema service,
        SmithyClientRuntime runtime,
        SmithyClientConfig config,
        Func<IProtocol> defaultProtocol
    )
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(defaultProtocol);
        return new SmithyServiceClient(
            service.Id,
            runtime,
            (config.Protocol ?? defaultProtocol()).ForService(service),
            config.IdempotencyTokenProvider
        );
    }

    public void Dispose() => ownedHttpClient?.Dispose();
}
