using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;
using NSmithy.Protocols.RestJson;
using NSmithy.Server;
using Nsmithy.Tests.Server;
using Nsmithy.Tests.Server.Schemas;

namespace NSmithy.Tests.Server;

/// <summary>
/// A host adapter written against the public surface of NSmithy.Server alone, as one for another
/// framework would be: this assembly sees none of its internals.
/// </summary>
public sealed class InMemoryHostTests
{
    [Fact]
    public async Task DispatchesARequestThroughAnOperationDispatcher()
    {
        var host = Host((input, _) => Task.FromResult(new CreateUserOutput(input.Name)));

        var (status, body) = await host.SendAsync(Request(new CreateUserInput("Ada")));

        Assert.Equal(200, status);
        Assert.Contains("\"name\":\"Ada\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnswersAModeledErrorAndAConstraintViolationThroughTheProtocol()
    {
        var host = Host(
            (_, _) => Task.FromException<CreateUserOutput>(new UserExists("Ada exists."))
        );

        var (exists, _) = await host.SendAsync(Request(new CreateUserInput("Ada")));
        var (invalid, body) = await host.SendAsync(Request(new CreateUserInput("Al")));

        Assert.Equal(409, exists);
        Assert.Equal(400, invalid);
        Assert.Contains("/name", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnswersAnUnknownRouteWith404()
    {
        var host = Host((input, _) => Task.FromResult(new CreateUserOutput(input.Name)));

        var (status, _) = await host.SendAsync(new SmithyHttpRequest(HttpMethod.Get, "/nowhere"));

        Assert.Equal(404, status);
    }

    [Fact]
    public async Task DescribesTheCallOnTheHostsRequestSpan()
    {
        using var source = new ActivitySource("NSmithy.Tests.Server.InMemoryHost");
        using var listener = new ActivityListener
        {
            ShouldListenTo = candidate => candidate == source,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        var host = Host(
            (_, _) => Task.FromException<CreateUserOutput>(new UserExists("Ada exists.")),
            source
        );

        await host.SendAsync(Request(new CreateUserInput("Ada")));

        var span = Assert.Single(host.Spans);
        Assert.Equal("smithy", span.GetTagItem("rpc.system"));
        Assert.Equal(FixturesSchema.Schema.Id.ToString(), span.GetTagItem("rpc.service"));
        Assert.Equal("CreateUser", span.GetTagItem("rpc.method"));
        Assert.Equal(typeof(UserExists).FullName, span.GetTagItem("error.type"));
    }

    private static InMemoryHost Host(
        Func<CreateUserInput, CancellationToken, Task<CreateUserOutput>> handler,
        ActivitySource? source = null
    )
    {
        var services = new ServiceCollection()
            .AddSingleton<ICreateUserHandler>(new CreateUserHandler(handler))
            .BuildServiceProvider();
        return new InMemoryHost(
            new FixturesServiceDefinition(),
            new RestJson1Protocol(),
            services,
            source
        );
    }

    private static SmithyHttpRequest Request(CreateUserInput input) =>
        new RestJson1Protocol()
            .ForService(FixturesSchema.Schema)
            .ForClientOperation(CreateUserSchema.Schema)
            .SerializeRequest(input);

    private sealed class CreateUserHandler(
        Func<CreateUserInput, CancellationToken, Task<CreateUserOutput>> handler
    ) : ICreateUserHandler
    {
        public Task<CreateUserOutput> CreateUserAsync(
            CreateUserInput input,
            CancellationToken cancellationToken = default
        ) => handler(input, cancellationToken);
    }

    /// <summary>
    /// Serves one service over one protocol from memory. It routes literal paths only, which is
    /// all the fixture's operations use.
    /// </summary>
    private sealed class InMemoryHost
    {
        private readonly Dictionary<(string Method, string Path), OperationDispatcher> routes = [];
        private readonly IServiceProvider services;
        private readonly ActivitySource? source;

        public InMemoryHost(
            IServiceDefinition definition,
            IProtocol protocol,
            IServiceProvider services,
            ActivitySource? source
        )
        {
            this.services = services;
            this.source = source;
            var catalog = definition.Operations;
            var dispatchers = catalog.DispatchersFor(protocol);
            var routing = protocol
                .ForService(catalog.Schema)
                .GetServerRouting([.. catalog.Operations.Select(operation => operation.Schema)]);
            foreach (var route in Assert.IsType<ServerRouting.ByRoute>(routing).Routes)
            {
                routes.Add((route.Method, route.Path), dispatchers[route.Operation]);
            }
        }

        public List<Activity> Spans { get; } = [];

        public async Task<(int Status, string Body)> SendAsync(SmithyHttpRequest request)
        {
            var path = request.RequestUri.Split('?')[0];
            if (!routes.TryGetValue((request.Method.Method, path), out var operation))
            {
                return (404, "");
            }

            var startTimestamp = Stopwatch.GetTimestamp();
            using var span = source?.StartActivity("POST " + path, ActivityKind.Server);
            if (span is not null)
            {
                operation.DescribeRequest(span);
                Spans.Add(span);
            }

            Exception? error = null;
            try
            {
                using var response = await operation.DispatchAsync(
                    services.GetService<SmithyServerRuntime>() ?? SmithyServerRuntime.Default,
                    request,
                    services
                );
                error = response.Error;
                using var body = new MemoryStream();
                await foreach (var chunk in response.Body)
                {
                    body.Write(chunk.Span);
                }

                return (response.StatusCode, Encoding.UTF8.GetString(body.ToArray()));
            }
            catch (Exception exception)
            {
                error = exception;
                throw;
            }
            finally
            {
                operation.CompleteRequest(span, startTimestamp, error);
            }
        }
    }
}
