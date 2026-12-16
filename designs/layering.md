# Layering

The NSmithy runtime is a stack of layers. Each knows only the layers it builds
on, so a codec, protocol, host, or transport can be replaced without touching
the others. This page names the layers, lowest first, and says which may
reference which. The linked documents cover each one in depth.

```text
              generated code
             /              \
            |          host adapters
            |                |
         client           server
             \              /
              protocol
                 |
               codec
                 |
           serde contract
                 |
              schema
```

## The Layers

### 1. Schema

A schema describes a Smithy shape: its id, kind, traits, and members. The main
types are `Schema<T>`, `StructSchema<T, TBuilder>`,
`OperationSchema<TInput, TOutput>`, and `ServiceSchema`, in `NSmithy.Core`.
Schemas know nothing about wire formats, HTTP, or hosts. See
[serialization.md](serialization.md).

### 2. Serde contract

The serde contract is how values move between a schema and whatever consumes
them. A schema writes its members to an `IShapeSerializer` and reads them from
an `IShapeDeserializer`. `ICodec<T>` and `ICodecFactory` are the contract of a
complete wire format. `IProjectionCodec<T, TBuilder>` and
`IProjectionCodecFactory` cover part of a structure. The contract is also in
`NSmithy.Core`: it and the schemas refer to each other and form one unit. The
constraint validator, built by `SmithyValidator.FromSchema`, is a shape
serializer in the same package.

### 3. Codec

A codec implements the serde contract for one body format: `JsonCodecFactory`,
`XmlCodecFactory`, `CborCodecFactory`, and `ProtoCodecFactory`, one package each
under `NSmithy.Codecs.*`. A codec turns a value into bytes and back, and knows
nothing about HTTP. `NSmithy.EventStream` sits at the same level: it frames
`vnd.amazon.eventstream` messages and references no other NSmithy package.

### 4. Protocol

A protocol maps operations to HTTP messages: routes, headers, bodies, and
errors. It is applied in three steps:

```text
IProtocol                                      the protocol itself
  -> IServiceProtocol                          applied to one service
    -> IClientOperationProtocol<TInput, TOutput>   one operation, client side
    -> IServerOperationProtocol<TInput, TOutput>   one operation, server side
```

`NSmithy.Http` holds these interfaces and the neutral messages they exchange,
such as `SmithyHttpRequest`. `NSmithy.Protocols.*` implements them, for example
`RestJson1Protocol`, with `RestClientOperationProtocol` and
`RestServerOperationProtocol` behind it. A protocol knows neither the client,
the server, nor a host. See [http-interfaces.md](http-interfaces.md).

### 5. Client

The client executes calls. `SmithyServiceClient` holds one service's protocol
and runtime and creates a `ClientOperation<TInput, TOutput>` per operation.
`SmithyClientRuntime` resolves endpoints, signs, retries, and runs
interceptors. `IHttpTransport` sends a single attempt. All are in
`NSmithy.Client`. `NSmithy.Aws` extends this layer with credentials, signing,
and checksums. See [client-architecture.md](client-architecture.md).

### 6. Server

The server executes requests without knowing the host. `ServiceOperationCatalog`
is a service's operation table, and each `ServerOperation` in it pairs a schema
with its handler. `DispatchersFor(protocol)` compiles an `OperationDispatcher`
per operation: one operation, with its handler, compiled for one protocol, which
dispatches HTTP requests. `SmithyServerRuntime` runs the algorithm: deserialize,
validate, call the handler, serialize. All are in `NSmithy.Server`. Client and
server are siblings: neither references the other. See
[server-architecture.md](server-architecture.md).

### 7. Host adapters

A host adapter connects the server to a framework and holds the only dependency
on it. `NSmithy.Server.AspNetCore` maps routes to endpoints with
`MapSmithyService` and converts requests and responses in
`SmithyAspNetCoreHost`. `NSmithy.Server.Mcp` exposes operations as tools with
`SmithyMcpTools`.

### 8. Generated code

Generated code describes a model in terms of the layers below: model types and
their schemas, `{Service}Client`, handler interfaces, and `{Service}Definition`
with its `ServiceOperationCatalog`. It names the protocols a service declares,
but holds no wire format, retry, or dispatch logic. It lives in the consumer's
project, so no NSmithy package references it. See
[codegen-architecture.md](codegen-architecture.md).

## Who May Reference Whom

References point down the stack only. Within that, each layer is limited to:

| Layer | Packages | May reference |
| --- | --- | --- |
| Schema, serde contract | `NSmithy.Core` | nothing |
| Codec | `NSmithy.Codecs.*`, `NSmithy.EventStream` | `NSmithy.Core` |
| Protocol interfaces | `NSmithy.Http` | `NSmithy.Core` |
| Protocols | `NSmithy.Protocols.*` | `NSmithy.Core`, `NSmithy.Http`, codecs, a shared protocol package (`NSmithy.Protocols.Rest`, `NSmithy.Protocols.RpcV2`) |
| Client | `NSmithy.Client`, `NSmithy.Aws` | `NSmithy.Core`, `NSmithy.Http`; `NSmithy.Aws` also `NSmithy.Client` |
| Server | `NSmithy.Server` | `NSmithy.Core`, `NSmithy.Http` |
| Host adapters | `NSmithy.Server.AspNetCore`, `NSmithy.Server.Mcp` | `NSmithy.Server` and what it references, the host framework; a codec only when the host delivers something other than HTTP requests |
| Generated code | the consumer's project | any layer |

- The client and server see protocols only through the `NSmithy.Http`
  interfaces, never a concrete protocol or a codec.
- `NSmithy.Server.Mcp` uses `NSmithy.Codecs.Json` under the codec exception: MCP
  delivers tool arguments as JSON, not as a request a protocol can read.
- Build tooling is not a layer. `NSmithy.Client` references `NSmithy.MSBuild`
  so its targets reach consumers, and uses none of its types.
- `NSmithy.Server.AspNetCore.Docs` serves API documentation pages from ASP.NET
  Core and references no NSmithy package.

## Vocabulary

**"Binding" means only a Smithy HTTP binding**: where a member goes in an HTTP
message, as set by traits such as `@httpLabel`, `@httpHeader`, `@httpQuery`,
and `@httpPayload`. `HttpBindingPlans` and `HttpBindingSerializer` in
`NSmithy.Protocols.Rest` are named for it.

Other relationships have their own words:

| Relationship | Word |
| --- | --- |
| A protocol and a service | the protocol is *applied* to the service (`ForService`) |
| An operation and a protocol | the operation is *compiled* for the protocol |
| An operation on a client | `ClientOperation` |
| An operation in a server's table | `ServerOperation` |
| An operation, its handler, and a protocol | `OperationDispatcher` |
| A protocol's side of one operation | `{Protocol}ClientOperationProtocol`, `{Protocol}ServerOperationProtocol` |

Two qualified names fall outside the rule. `EventStreamBinding` ties an
event-stream member to its structure's builder and event types, and
[endpoint rules](endpoint-rules.md#parameter-binding) use *parameter binding*
for the source of an endpoint parameter's value.

## Related Docs

- [serialization.md](serialization.md): schemas, the serde contract, and codecs
- [http-interfaces.md](http-interfaces.md): messages, transport, and protocol interfaces
- [client-architecture.md](client-architecture.md): the client layer
- [server-architecture.md](server-architecture.md): the server layer and host adapters
- [codegen-architecture.md](codegen-architecture.md): what is generated
