```

BenchmarkDotNet v0.15.8, macOS Tahoe 26.5.1 (25F80) [Darwin 25.5.0]
Apple M5 Max, 1 CPU, 18 logical and 18 physical cores
.NET SDK 10.0.403
  [Host] : .NET 10.0.14 (10.0.14, 10.0.1426.52326), Arm64 RyuJIT armv8.0-a

Toolchain=InProcessEmitToolchain  

```
| Method | Protocol   | Mean     | Error   | StdDev  | Gen0     | Gen1    | Allocated  |
|------- |----------- |---------:|--------:|--------:|---------:|--------:|-----------:|
| **Client** | **grpc**       | **157.6 μs** | **2.96 μs** | **2.77 μs** |  **87.6465** | **33.9355** |   **717.1 KB** |
| Server | grpc       | 164.3 μs | 3.00 μs | 3.21 μs |  87.8906 | 31.4941 |  718.95 KB |
| **Client** | **rest-json**  | **510.9 μs** | **5.24 μs** | **4.37 μs** | **159.1797** | **72.2656** | **1816.62 KB** |
| Server | rest-json  | 520.2 μs | 3.32 μs | 3.10 μs | 163.0859 | 69.3359 | 1818.47 KB |
| **Client** | **rest-xml**   | **288.8 μs** | **3.02 μs** | **2.68 μs** | **107.4219** | **35.6445** |  **988.33 KB** |
| Server | rest-xml   | 298.8 μs | 2.34 μs | 1.96 μs | 106.9336 | 41.5039 |  990.18 KB |
| **Client** | **rpcv2-cbor** | **146.8 μs** | **1.23 μs** | **1.09 μs** |  **82.5195** | **28.3203** |  **675.81 KB** |
| Server | rpcv2-cbor | 157.4 μs | 2.42 μs | 2.15 μs |  82.7637 | 28.5645 |  677.67 KB |
