# Designs

Public design documents for NSmithy. Each document covers a specific area of
the system: its goals, the chosen design, alternatives considered, and
tradeoffs.

## Index

| Document | Area |
| --- | --- |
| [codegen-architecture.md](codegen-architecture.md) | Java plugin + MSBuild integration pipeline |
| [build-configuration.md](build-configuration.md) | How `smithy-build.json` and MSBuild properties combine into the effective build |
| [shapes.md](shapes.md) | Smithy shape → C# type mapping |
| [serialization.md](serialization.md) | Schema algebra, compiled codecs, protocol binding, and constraint validation |
| [http-interfaces.md](http-interfaces.md) | HTTP transport abstractions |
| [client-architecture.md](client-architecture.md) | Generated client lifecycle, config, interceptors, auth, retries |
| [operation-interceptors.md](operation-interceptors.md) | Operation-scoped client interceptors and the hooks that replace input, request, and response |
| [endpoint-rules.md](endpoint-rules.md) | Generated endpoint resolvers from Smithy endpoint rules (BDD) |
| [aws-credentials.md](aws-credentials.md) | AWS credential chain and default region resolution |
| [waiters.md](waiters.md) | Generated waiters from `@waitable`, with acceptors compiled to C# |
| [smoke-tests.md](smoke-tests.md) | Generated smoke tests from `@smokeTests`, runnable without a test framework |
| [server-architecture.md](server-architecture.md) | Generated server dispatch, shared server runtime, host adapter |
| [native-grpc.md](native-grpc.md) | Native proto codec + gRPC protocol (no protoc/Grpc.Tools) |
| [streaming.md](streaming.md) | Event streams and streaming blob payloads |
| [shape-ownership.md](shape-ownership.md) | Each project generates the shapes in its own model files and references the rest |

## Background

Smithy code generators are typically structured as a repository containing a
Java plugin (published to Maven Central), runtime libraries for the target
language, and build tooling that connects the two. See
[Creating a Codegen Repo](https://smithy.io/2.0/guides/building-codegen/creating-codegen-repo.html)
for the recommended layout.

NSmithy follows this pattern:

- `codegen/smithy-csharp-codegen` — Java Smithy plugin (Gradle, published to Maven Central)
- `codegen/smithy-csharp-aws-codegen` — AWS integration for the plugin (published alongside it)
- `codegen/smithy-fsharp-codegen` — Java Smithy plugin that generates F# types, schemas, clients, and servers
- `codegen/smithy-dotnet-codegen-core` — language-neutral support both plugins share
- `packages/` — .NET runtime libraries (NuGet)
- `packages/NSmithy.MSBuild` — MSBuild integration that connects the two
