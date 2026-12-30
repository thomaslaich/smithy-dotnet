# Build time

13 projects, 10 of which generate code. 3 runs per build.
Darwin arm64, 18 CPUs, .NET SDK 10.0.403.

| NSmithy | Build | Median | Min | Max | Smithy CLI runs | Maven caches filled |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 0.24.0 | clean | 13.4 s | 13.1 s | 13.8 s | 10 | 10 |
| 0.24.0 | no change | 0.8 s | 0.8 s | 0.8 s | 0 | 0 |
| 0.24.0 | model edit | 5.9 s | 5.6 s | 7.9 s | 3 | 1 |
| 0.0.0-SNAPSHOT | clean | 13.2 s | 13.0 s | 13.5 s | 10 | 10 |
| 0.0.0-SNAPSHOT | no change | 0.8 s | 0.8 s | 0.8 s | 0 | 0 |
| 0.0.0-SNAPSHOT | model edit | 5.5 s | 5.4 s | 5.8 s | 3 | 1 |
