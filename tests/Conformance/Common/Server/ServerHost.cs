using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSmithy.Server.AspNetCore;

namespace Conformance.Shared;

/// <summary>Implements a generated service handler interface with one callback.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1852:Seal internal types")]
internal class ServerDispatchProxy : DispatchProxy
{
    public required Func<MethodInfo, object?[]?, object?> Invoker { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        return Invoker(targetMethod, args);
    }
}

/// <summary>
/// Serves the generated server of the service that owns one operation, on a loopback port, with
/// every handler call going to <c>invoker</c>.
/// </summary>
internal sealed class ServerHost : IAsyncDisposable
{
    private readonly WebApplication app;

    private ServerHost(WebApplication app, HttpClient client)
    {
        this.app = app;
        Client = client;
    }

    public HttpClient Client { get; }

    public static async Task<ServerHost> StartAsync(
        string operationShapeId,
        string protocolShapeId,
        Func<MethodInfo, object?[]?, object?> invoker,
        CancellationToken cancellationToken = default
    )
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var operationHandler = ResolveOperationHandlerInterface(operationShapeId);
        var aggregateHandler = ResolveAggregateHandlerInterface(operationHandler);
        var map = ResolveMapMethod(aggregateHandler, protocolShapeId);
        var handler = CreateProxy(aggregateHandler, invoker);

        builder.Services.AddSmithyServer();
        builder.Services.AddSingleton(aggregateHandler, handler);
        foreach (var contract in aggregateHandler.GetInterfaces())
        {
            builder.Services.AddSingleton(contract, _ => handler);
        }

        var app = builder.Build();
        // An exception the server lets through becomes a 500 carrying it, so a failure reports
        // its cause instead of a bare status code.
        app.Use(
            async (ctx, next) =>
            {
                try
                {
                    await next().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ctx.Response.StatusCode = 500;
                    await ctx.Response.WriteAsync(ex.ToString()).ConfigureAwait(false);
                }
            }
        );
        map.MapMethod.Invoke(null, [app, map.Protocol]);
        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        var address =
            app.Urls.FirstOrDefault(url => url.StartsWith("http://", StringComparison.Ordinal))
            ?? app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()
                ?.Addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("Unable to determine the test server address.");

        return new ServerHost(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await app.DisposeAsync().ConfigureAwait(false);
    }

    private static Type ResolveOperationHandlerInterface(string operationShapeId)
    {
        var handlerName = "I" + operationShapeId.Split('#')[^1] + "Handler";
        var candidates = typeof(ServerHost)
            .Assembly.GetTypes()
            .Where(t =>
                t.IsInterface && string.Equals(t.Name, handlerName, StringComparison.Ordinal)
            )
            .ToList();
        return GeneratedTypes.Pick(candidates, t => t, operationShapeId, "handler");
    }

    private static Type ResolveAggregateHandlerInterface(Type operationHandler) =>
        operationHandler
            .Assembly.GetTypes()
            .Single(t =>
                t.IsInterface
                && t != operationHandler
                && t.Name.EndsWith("ServiceHandler", StringComparison.Ordinal)
                && operationHandler.IsAssignableFrom(t)
            );

    /// <summary>
    /// The generated <c>Map{Service}</c> extension and the member of its protocol enum that the
    /// case's protocol names: <c>aws.protocols#restJson1</c> is <c>RestJson1</c>.
    /// </summary>
    private static (MethodInfo MapMethod, object Protocol) ResolveMapMethod(
        Type aggregateHandler,
        string protocolShapeId
    )
    {
        var serviceName = aggregateHandler.Name["I".Length..^"Handler".Length];
        var protocolType = aggregateHandler
            .Assembly.GetTypes()
            .Single(t =>
                t.IsEnum
                && string.Equals(t.Name, serviceName + "Protocols", StringComparison.Ordinal)
            );
        var protocol = Enum.Parse(protocolType, protocolShapeId.Split('#')[^1], ignoreCase: true);
        var endpointRouteBuilderType = typeof(IEndpointRouteBuilder);
        var method = aggregateHandler
            .Assembly.GetTypes()
            .Where(t => t.IsSealed && t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Single(m =>
            {
                var parameters = m.GetParameters();
                return m.Name == $"Map{serviceName}"
                    && parameters.Length == 2
                    && parameters[0].ParameterType == endpointRouteBuilderType
                    && parameters[1].ParameterType == protocolType;
            });
        return (method, protocol);
    }

    private static object CreateProxy(
        Type aggregateHandler,
        Func<MethodInfo, object?[]?, object?> invoker
    )
    {
        var create = typeof(DispatchProxy)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == nameof(DispatchProxy.Create) && m.IsGenericMethodDefinition)
            .MakeGenericMethod(aggregateHandler, typeof(ServerDispatchProxy));
        var proxy =
            create.Invoke(null, null)
            ?? throw new InvalidOperationException(
                $"Unable to create proxy for {aggregateHandler}."
            );
        ((ServerDispatchProxy)proxy).Invoker = invoker;
        return proxy;
    }
}

/// <summary>
/// Which operations the generated server exposes. The protocol-test bundle carries fixtures for
/// auxiliary services (Glacier, API Gateway, …) that are not generated as servers, so the server
/// suites only drive operations with a generated <c>I{Operation}Handler</c>.
/// </summary>
internal static class GeneratedService
{
    private static readonly HashSet<string> HandlerOperations = typeof(ServerHost)
        .Assembly.GetTypes()
        .Where(t =>
            t.IsInterface
            && t.Name.StartsWith('I')
            && t.Name.EndsWith("Handler", StringComparison.Ordinal)
            && !t.Name.EndsWith("ServiceHandler", StringComparison.Ordinal)
        )
        .Select(t => t.Name["I".Length..^"Handler".Length])
        .ToHashSet(StringComparer.Ordinal);

    public static bool HasHandler(string operationName) =>
        HandlerOperations.Contains(operationName);
}
