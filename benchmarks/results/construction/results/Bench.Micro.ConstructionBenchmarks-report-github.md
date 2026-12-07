```

BenchmarkDotNet v0.15.8, macOS Tahoe 26.5.1 (25F80) [Darwin 25.5.0]
Apple M5 Max, 1 CPU, 18 logical and 18 physical cores
.NET SDK 10.0.403
  [Host] : .NET 10.0.14 (10.0.14, 10.0.1426.52326), Arm64 RyuJIT armv8.0-a

Toolchain=InProcessEmitToolchain  

```
| Method | Protocol   | Mean     | Error    | StdDev   | Median   | Gen0     | Gen1    | Allocated  |
|------- |----------- |---------:|---------:|---------:|---------:|---------:|--------:|-----------:|
| **Client** | **rest-json**  | **542.0 μs** |  **9.55 μs** | **18.63 μs** | **535.1 μs** | **149.4141** | **60.5469** |  **1822.9 KB** |
| Server | rest-json  | 709.3 μs | 29.63 μs | 82.10 μs | 713.5 μs | 161.1328 | 65.4297 | 1824.75 KB |
| **Client** | **rest-xml**   | **302.6 μs** |  **6.05 μs** | **14.72 μs** | **295.1 μs** | **107.9102** | **40.0391** |  **991.61 KB** |
| Server | rest-xml   | 299.0 μs |  2.64 μs |  2.34 μs | 299.1 μs | 104.0039 | 36.1328 |  993.46 KB |
| **Client** | **rpcv2-cbor** | **158.1 μs** |  **1.06 μs** |  **0.99 μs** | **157.9 μs** |  **82.5195** | **28.3203** |  **675.81 KB** |
| Server | rpcv2-cbor | 168.2 μs |  1.18 μs |  1.10 μs | 168.2 μs |  82.7637 | 28.5645 |  677.67 KB |
