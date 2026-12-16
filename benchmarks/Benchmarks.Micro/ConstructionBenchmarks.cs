using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using Nsmithy.Bench.Large;
using NSmithy.Http;
using NSmithy.Protocols.Grpc;
using NSmithy.Protocols.RestJson;
using NSmithy.Protocols.RestXml;
using NSmithy.Protocols.RpcV2Cbor;

namespace Bench.Micro;

/// <summary>
/// The construction suite: what compiling every operation of a large service costs, for a client
/// constructor and a server's mapping. The model is <c>contract/large</c>, 60 operations over
/// shared shapes, served as restJson1, rpcv2Cbor, restXml and gRPC. No request is sent.
/// </summary>
/// <remarks>
/// These rows measure steady state: every iteration constructs another client in a process that
/// has constructed one before. <see cref="FirstConstruction"/> measures the first one.
/// </remarks>
[MemoryDiagnoser]
public class ConstructionBenchmarks : IDisposable
{
    private readonly HttpClient httpClient = new() { BaseAddress = new Uri("http://localhost") };
    private LargeServiceClientConfig config = null!;
    private IProtocol protocol = null!;

    [Params("rest-json", "rpcv2-cbor", "rest-xml", "grpc")]
    public string Protocol { get; set; } = "rest-json";

    [GlobalSetup]
    public void Setup()
    {
        protocol = Construction.CreateProtocol(Protocol);
        config = new LargeServiceClientConfig { Protocol = protocol };
    }

    /// <summary>A client constructor, which compiles all 60 operations.</summary>
    [Benchmark]
    public object Client()
    {
        var client = new LargeServiceClient(httpClient, config);
        client.Dispose();
        return client;
    }

    /// <summary>A server's mapping, which compiles all 60 operations with their validators.</summary>
    [Benchmark]
    public object Server() => Construction.CreateDispatchers(protocol);

    public void Dispose()
    {
        httpClient.Dispose();
        GC.SuppressFinalize(this);
    }
}

internal static class Construction
{
    public static IProtocol CreateProtocol(string name) =>
        name switch
        {
            "rest-json" => new RestJson1Protocol(),
            "rpcv2-cbor" => new RpcV2CborProtocol(),
            "rest-xml" => new RestXmlProtocol(),
            "grpc" => new GrpcProtocol(),
            _ => throw new ArgumentException($"Unknown protocol '{name}'.", nameof(name)),
        };

    public static object CreateDispatchers(IProtocol protocol) =>
        new LargeServiceDefinition().Operations.DispatchersFor(protocol);

    public static void Construct(string side, IProtocol protocol, HttpClient httpClient)
    {
        if (side == "client")
        {
            using var client = new LargeServiceClient(
                httpClient,
                new LargeServiceClientConfig { Protocol = protocol }
            );
        }
        else
        {
            CreateDispatchers(protocol);
        }
    }
}

/// <summary>
/// The first client or server a process constructs, which pays for compiling every plan. Each
/// measurement runs in a fresh process, so the time includes JIT; allocated bytes are the plans.
/// </summary>
/// <remarks>
/// <c>dotnet run -c Release --project benchmarks/Benchmarks.Micro -- --first-construction</c>
/// </remarks>
internal static class FirstConstruction
{
    // Odd, so the median is one observation.
    private const int Runs = 11;

    public static bool TryRun(string[] args)
    {
        if (args is ["--first-construction-child", var childProtocol, var childSide])
        {
            RunChild(childProtocol, childSide);
            return true;
        }

        if (args is not ["--first-construction"])
        {
            return false;
        }

        Console.WriteLine(
            "| Protocol | Side | First (ms) | First allocated (KB) | Second (ms) | Second allocated (KB) |"
        );
        Console.WriteLine("| --- | --- | ---: | ---: | ---: | ---: |");
        foreach (var protocolName in new[] { "rest-json", "rpcv2-cbor", "rest-xml", "grpc" })
        {
            foreach (var side in new[] { "client", "server" })
            {
                var samples = Enumerable
                    .Range(0, Runs)
                    .Select(_ => RunInChildProcess(protocolName, side))
                    .ToList();
                static double Median(IEnumerable<double> values)
                {
                    var sorted = values.Order().ToArray();
                    return sorted[sorted.Length / 2];
                }

                Console.WriteLine(
                    $"| {protocolName} | {side} "
                        + $"| {Median(samples.Select(s => s[0])):F1} "
                        + $"| {Median(samples.Select(s => s[1])) / 1024:F0} "
                        + $"| {Median(samples.Select(s => s[2])):F2} "
                        + $"| {Median(samples.Select(s => s[3])) / 1024:F0} |"
                );
            }
        }

        return true;
    }

    private static double[] RunInChildProcess(string protocolName, string side)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        // Under `dotnet run` the process is the app host; under `dotnet Bench.Micro.dll` it is
        // dotnet, which needs the assembly first.
        if (
            Path.GetFileNameWithoutExtension(Environment.ProcessPath!)
                .Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        )
        {
            start.ArgumentList.Add(typeof(FirstConstruction).Assembly.Location);
        }

        start.ArgumentList.Add("--first-construction-child");
        start.ArgumentList.Add(protocolName);
        start.ArgumentList.Add(side);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return
        [
            .. output
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(value =>
                    double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)
                ),
        ];
    }

    private static void RunChild(string protocolName, string side)
    {
        using var httpClient = new HttpClient { BaseAddress = new Uri("http://localhost") };
        var first = Measure(() =>
            Construction.Construct(side, Construction.CreateProtocol(protocolName), httpClient)
        );
        var second = Measure(() =>
            Construction.Construct(side, Construction.CreateProtocol(protocolName), httpClient)
        );
        Console.WriteLine(
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{first.Milliseconds} {first.Bytes} {second.Milliseconds} {second.Bytes}"
            )
        );
    }

    private static (double Milliseconds, long Bytes) Measure(Action action)
    {
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        action();
        stopwatch.Stop();
        return (
            stopwatch.Elapsed.TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - bytes
        );
    }
}
