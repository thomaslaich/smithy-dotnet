using BenchmarkDotNet.Running;

// Entry point for the codec, client and server suites.
//
//   dotnet run -c Release --project benchmarks/Benchmarks.Micro -- --filter '*'
//
// `-- --first-construction` measures the first client and server a fresh process constructs.
//
// Run the parity gate first. These numbers only mean something if every stack
// under comparison is known to serve the same bytes.
if (Bench.Micro.FirstConstruction.TryRun(args))
{
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);

internal sealed partial class Program;
