using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>
/// The HTTP execution environment of a generated client: the runtime that invokes operations and
/// the protocol bound to the client's service. Generated clients bind each operation once with
/// <see cref="Bind{TInput, TOutput}"/>. Disposing the environment releases only the HttpClient it
/// created; supplied clients and runtimes remain caller-owned.
/// </summary>
public sealed class SmithyHttpClientEnvironment : IDisposable
{
    private readonly ShapeId serviceId;
    private readonly HttpClient? ownedHttpClient;

    private SmithyHttpClientEnvironment(
        ShapeId serviceId,
        SmithyClientRuntime runtime,
        IServiceProtocol serviceProtocol,
        HttpClient? ownedHttpClient = null
    )
    {
        this.serviceId = serviceId;
        Runtime = runtime;
        ServiceProtocol = serviceProtocol;
        this.ownedHttpClient = ownedHttpClient;
    }

    public SmithyClientRuntime Runtime { get; }

    public IServiceProtocol ServiceProtocol { get; }

    /// <summary>
    /// Binds an operation of this environment's service: the service id comes from the service
    /// schema the environment was created with, the operation id and protocol from
    /// <paramref name="operation"/>. Pass the result to <see cref="SmithyClientRuntime.InvokeAsync{TInput, TOutput}"/>.
    /// </summary>
    /// <param name="authSchemeIds">The operation's effective auth scheme ids, in priority order.</param>
    /// <param name="hostPrefix">Expands the operation's <c>@endpoint</c> host prefix, if any.</param>
    public SmithyOperationBinding<TInput, TOutput> Bind<TInput, TOutput>(
        OperationSchema<TInput, TOutput> operation,
        IReadOnlyList<string>? authSchemeIds = null,
        Func<TInput, string>? hostPrefix = null
    )
    {
        ArgumentNullException.ThrowIfNull(operation);
        return new SmithyOperationBinding<TInput, TOutput>(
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
    public static SmithyHttpClientEnvironment Create(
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
            return new SmithyHttpClientEnvironment(
                service.Id,
                runtime,
                serviceProtocol,
                ownedClient
            );
        }
        catch
        {
            ownedClient?.Dispose();
            throw;
        }
    }

    // Kept for client libraries compiled against Create without serviceInterceptors.
    public static SmithyHttpClientEnvironment Create(
        ServiceSchema service,
        SmithyClientConfig config,
        Func<IProtocol> defaultProtocol,
        IReadOnlyList<string> modeledAuthSchemes,
        SmithyHttpVersionPreference? modeledHttpVersion,
        HttpClient? httpClient,
        Func<Uri?, IEndpointResolver>? modeledEndpointResolver
    ) =>
        Create(
            service,
            config,
            defaultProtocol,
            modeledAuthSchemes,
            modeledHttpVersion,
            httpClient,
            modeledEndpointResolver,
            null
        );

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
    /// Binds the service to a caller-owned runtime. Only Protocol is read from config;
    /// the supplied runtime already defines transport, authentication, retries and interceptors.
    /// </summary>
    public static SmithyHttpClientEnvironment FromRuntime(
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
        return new SmithyHttpClientEnvironment(
            service.Id,
            runtime,
            (config.Protocol ?? defaultProtocol()).ForService(service)
        );
    }

    public void Dispose() => ownedHttpClient?.Dispose();
}
