using System.Reflection;
using NSmithy.Client;

namespace Conformance.Shared;

/// <summary>
/// The generated clients in the suite's assembly, found once by reflection, and the means to
/// call one of their operations.
/// </summary>
internal static class ConformanceClients
{
    private static readonly Lazy<IReadOnlyList<Type>> Types = new(() =>
        [
            .. typeof(ConformanceClients)
                .Assembly.GetTypes()
                .Where(t =>
                    t is { IsClass: true, IsAbstract: false }
                    && t.Name.EndsWith("Client", StringComparison.Ordinal)
                    && HasHttpClientConstructor(t)
                ),
        ]
    );

    /// <summary>
    /// The generated client method for an operation, from its service's client when several
    /// clients have a method of that name.
    /// </summary>
    public static (Type ClientType, MethodInfo Method) ResolveOperation(string operationShapeId)
    {
        var methodName = operationShapeId.Split('#')[^1] + "Async";
        var candidates = Types
            .Value.Select(t =>
                (
                    ClientType: t,
                    Method: t.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)
                )
            )
            .Where(c => c.Method is not null)
            .Select(c => (c.ClientType, Method: c.Method!))
            .ToList();
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(
                $"Operation method {methodName} not found on any generated client ("
                    + string.Join(", ", Types.Value.Select(t => t.FullName))
                    + ")."
            );
        }

        return GeneratedTypes.Pick(candidates, c => c.ClientType, operationShapeId, "client");
    }

    /// <summary>
    /// Constructs a generated client through its HttpClient constructor, using the default
    /// protocol.
    /// </summary>
    public static object Build(
        Type clientType,
        HttpClient httpClient,
        Uri endpoint,
        Func<string>? idempotencyTokenProvider = null,
        IClientInterceptor? interceptor = null
    )
    {
        // Use the HttpClient constructor (endpoint comes from BaseAddress) so the recording handler
        // is honoured; this is also the constructor IHttpClientFactory uses. The optional knobs
        // live on the per-client {Service}ClientConfig; build one reflectively only when needed.
        httpClient.BaseAddress = endpoint;
        object? config = null;
        if (idempotencyTokenProvider is not null || interceptor is not null)
        {
            var configType =
                clientType.Assembly.GetType(clientType.FullName + "Config")
                ?? throw new InvalidOperationException(
                    $"Config type {clientType.FullName}Config not found."
                );
            config = Activator.CreateInstance(configType)!;
            if (idempotencyTokenProvider is not null)
            {
                configType
                    .GetProperty("IdempotencyTokenProvider")!
                    .SetValue(config, idempotencyTokenProvider);
            }
            if (interceptor is not null)
            {
                ((SmithyClientConfig)config).Interceptors.Add(interceptor);
            }
        }
        return Activator.CreateInstance(clientType, [httpClient, config])!;
    }

    private static bool HasHttpClientConstructor(Type clientType) =>
        clientType
            .GetConstructors()
            .Any(c =>
                c.GetParameters() is [{ ParameterType: var p }, ..] && p == typeof(HttpClient)
            );
}
