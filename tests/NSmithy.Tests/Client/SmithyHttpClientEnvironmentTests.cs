using System.Net;
using NSmithy.Client;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.RestJson;

namespace NSmithy.Tests.Client;

public sealed class SmithyHttpClientEnvironmentTests
{
    private static readonly ServiceSchema Service = Schemas.Service(
        new ShapeId("example", "Service")
    );

    [Fact]
    public async Task DisposingOwnedEnvironmentClosesItsTransport()
    {
        var environment = SmithyHttpClientEnvironment.Create(
            Service,
            new() { Endpoint = new Uri("https://example.test") },
            static () => new RestJson1Protocol(),
            []
        );
        environment.Dispose();
        environment.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            environment.Runtime.InvokeAsync(
                new SmithyOperationBinding<string, string>(
                    Service.Id,
                    new ShapeId("example", "Read"),
                    new EmptyProtocol()
                ),
                "input"
            )
        );
    }

    [Fact]
    public async Task SuppliedHttpClientSurvivesDisposalAndKeepsItsSettings()
    {
        using var http = new HttpClient(new OkHandler())
        {
            BaseAddress = new Uri("https://example.test"),
            DefaultRequestVersion = HttpVersion.Version30,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
        };
        var config = new SmithyClientConfig();
        var environment = SmithyHttpClientEnvironment.Create(
            Service,
            config,
            static () => new RestJson1Protocol(),
            [],
            SmithyHttpVersionPreference.Http2,
            http
        );
        environment.Dispose();

        using var response = await http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpVersion.Version30, http.DefaultRequestVersion);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrHigher, http.DefaultVersionPolicy);
        Assert.Null(config.Endpoint);
        Assert.Null(config.Protocol);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void ExplicitProtocolOverridesModeledVersion(bool explicitProtocol, int expectedMajor)
    {
        using var http = new HttpClient();
        SmithyHttpClientEnvironment.ConfigureHttpClient(
            http,
            new() { Protocol = explicitProtocol ? new RestJson1Protocol() : null },
            static () => new RestJson1Protocol(),
            SmithyHttpVersionPreference.Http2
        );
        Assert.Equal(expectedMajor, http.DefaultRequestVersion.Major);
        Assert.Equal(HttpVersionPolicy.RequestVersionExact, http.DefaultVersionPolicy);
    }

    [Fact]
    public async Task SuppliedRuntimeSurvivesDisposalAndIgnoresConstructionOptions()
    {
        using var http = new HttpClient(new OkHandler());
        var runtime = new SmithyClientRuntime(
            new HttpClientTransport(http),
            endpoint: new Uri("https://example.test")
        );
        var environment = SmithyHttpClientEnvironment.FromRuntime(
            Service,
            runtime,
            new() { OperationTimeout = TimeSpan.FromTicks(-1) },
            static () => new RestJson1Protocol()
        );
        environment.Dispose();
        Assert.Same(runtime, environment.Runtime);
        Assert.Equal(
            "output",
            await runtime.InvokeAsync(
                new SmithyOperationBinding<string, string>(
                    Service.Id,
                    new ShapeId("example", "Read"),
                    new EmptyProtocol()
                ),
                "input"
            )
        );
    }

    [Fact]
    public async Task BindTakesIdsFromTheServiceAndOperationSchemas()
    {
        using var http = new HttpClient(new OkHandler());
        var operation = Schemas.Operation(
            new ShapeId("example", "Read"),
            Schemas.String,
            Schemas.String
        );
        Func<string, string> hostPrefix = static input => input;
        using var environment = SmithyHttpClientEnvironment.FromRuntime(
            Service,
            new SmithyClientRuntime(
                new HttpClientTransport(http),
                endpoint: new Uri("https://example.test")
            ),
            new() { Protocol = new EmptyProtocolFactory() },
            static () => new RestJson1Protocol()
        );

        var binding = environment.Bind(operation, ["smithy.api#httpBearerAuth"], hostPrefix);

        Assert.Equal(Service.Id, binding.ServiceId);
        Assert.Equal(operation.Id, binding.OperationId);
        Assert.Same(operation, binding.Operation);
        Assert.IsType<EmptyProtocol>(binding.Protocol);
        Assert.Equal(["smithy.api#httpBearerAuth"], binding.AuthSchemeIds);
        Assert.Same(hostPrefix, binding.HostPrefix);
        Assert.Empty(environment.Bind(operation).AuthSchemeIds);
        Assert.Equal("output", await environment.Runtime.InvokeAsync(binding, "input"));
    }

    private sealed class EmptyProtocolFactory : IProtocol, IServiceProtocol
    {
        public IServiceProtocol ForService(ServiceSchema service) => this;

        public IClientOperationProtocol<TInput, TOutput> ForClientOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        ) => (IClientOperationProtocol<TInput, TOutput>)(object)new EmptyProtocol();

        public IServerOperationProtocol<TInput, TOutput> ForServerOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        ) => throw new NotSupportedException();
    }

    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) }
            );
    }

    private sealed class EmptyProtocol : IClientOperationProtocol<string, string>
    {
        public SmithyHttpRequest SerializeRequest(
            string input,
            CancellationToken cancellationToken = default
        ) => new(HttpMethod.Get, "/");

        public ValueTask<string> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult("output");

        public bool IsErrorResponse(SmithyHttpClientResponse response) => false;

        public ValueTask<Exception?> DeserializeErrorAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult<Exception?>(null);
    }
}
