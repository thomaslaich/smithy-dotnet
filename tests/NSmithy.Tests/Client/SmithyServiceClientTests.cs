using System.Net;
using NSmithy.Client;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.RestJson;

namespace NSmithy.Tests.Client;

public sealed class SmithyServiceClientTests
{
    private static readonly ServiceSchema Service = Schemas.Service(
        new ShapeId("example", "Service")
    );

    private static readonly OperationSchema<string, string> Read = Schemas.Operation(
        new ShapeId("example", "Read"),
        Schemas.String,
        Schemas.String
    );

    [Fact]
    public async Task DisposingOwnedClientClosesItsTransport()
    {
        var client = SmithyServiceClient.Create(
            Service,
            new() { Endpoint = new Uri("https://example.test") },
            static () => new EmptyProtocolFactory(),
            []
        );
        var read = client.Operation(Read);
        Assert.True(Guid.TryParse(client.CreateIdempotencyToken(), out var first));
        Assert.True(Guid.TryParse(client.CreateIdempotencyToken(), out var second));
        Assert.NotEqual(first, second);
        client.Dispose();
        client.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => read.InvokeAsync("input"));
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
        var config = new SmithyClientConfig { IdempotencyTokenProvider = static () => "token" };
        var client = SmithyServiceClient.Create(
            Service,
            config,
            static () => new RestJson1Protocol(),
            [],
            SmithyHttpVersionPreference.Http2,
            http
        );
        config.IdempotencyTokenProvider = null;
        Assert.Equal("token", client.CreateIdempotencyToken());
        client.Dispose();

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
        SmithyServiceClient.ConfigureHttpClient(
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
        var config = new SmithyClientConfig
        {
            OperationTimeout = TimeSpan.FromTicks(-1),
            IdempotencyTokenProvider = static () => "token",
        };
        var client = SmithyServiceClient.FromRuntime(
            Service,
            runtime,
            config,
            static () => new EmptyProtocolFactory()
        );
        var read = client.Operation(Read);
        config.IdempotencyTokenProvider = null;
        Assert.Equal("token", client.CreateIdempotencyToken());
        client.Dispose();

        Assert.Same(runtime, client.Runtime);
        Assert.Equal("output", await read.InvokeAsync("input"));
    }

    [Fact]
    public async Task OperationTakesIdsFromTheServiceAndOperationSchemas()
    {
        using var http = new HttpClient(new OkHandler());
        Func<string, string> hostPrefix = static input => input;
        using var client = SmithyServiceClient.FromRuntime(
            Service,
            new SmithyClientRuntime(
                new HttpClientTransport(http),
                endpoint: new Uri("https://example.test")
            ),
            new() { Protocol = new EmptyProtocolFactory() },
            static () => new RestJson1Protocol()
        );

        var read = client.Operation(Read, ["smithy.api#httpBearerAuth"], hostPrefix);

        Assert.Equal(Service.Id, read.ServiceId);
        Assert.Equal(Read.Id, read.OperationId);
        Assert.Same(Read, read.Operation);
        Assert.IsType<EmptyProtocol>(read.Protocol);
        Assert.Equal(["smithy.api#httpBearerAuth"], read.AuthSchemeIds);
        Assert.Same(hostPrefix, read.HostPrefix);
        Assert.Empty(client.Operation(Read).AuthSchemeIds);
        Assert.Equal("output", await read.InvokeAsync("input"));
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

        public ValueTask<ResponseError?> ReadErrorAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult<ResponseError?>(null);
    }
}
