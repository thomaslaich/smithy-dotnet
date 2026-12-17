# Changelog

All notable changes to NSmithy are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and NSmithy aims to follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> **Preview.** NSmithy is in preview — expect some API changes before 1.0.
> See [Protocol Status](https://thomaslaich.github.io/smithy-dotnet/protocols/status/)
> for supported surfaces, maturity, and official conformance coverage.

## [Unreleased]

### Performance

- **The XML codec reads directly from array-backed payloads with `XmlReader`.**
  The one-item and 100-item benchmarks ran about twice as fast and allocated
  69–77% fewer bytes. Query protocols and restXml read result and error elements in place.

### Added

- **`ModeledErrorDeserializer.NormalizeErrorType` and `TryGetFirstHeaderValue`.** The error-type
  helpers that restJson1, simpleRestJson, and AWS JSON each carried a private copy of are public,
  for protocol authors who read an error discriminator from a header or body.
- **Host adapters outside NSmithy.** `NSmithy.Server` no longer grants `NSmithy.Server.AspNetCore`
  and `NSmithy.Server.Mcp` access to its internals, so a host such as AWS Lambda or a test host can
  do everything they do with its public API. `OperationDispatcher.DescribeRequest` and
  `CompleteRequest`, and the same on `ServiceOperationCatalog` for decoded input, record a call's
  telemetry on the host's span.
- **`SmithyGenerateMcp`.** The MSBuild property, `generateMcp` in `smithy-build.json`, gives a
  generated service definition the JSON Schemas and prompts the MCP adapter reads, as
  `ISmithyMcpMetadata`. Referencing `NSmithy.Server.Mcp` sets it.

### Changed

- **"Binding" means only a Smithy HTTP binding (breaking).** Rebuild generated servers against the
  new packages; the generated code itself is unchanged.
  - `IServerOperationBinding` becomes the closed class `OperationDispatcher` (see below), also as
    the parameter type of `SmithyAspNetCoreHost.DispatchAsync`.
  - `ServiceOperationCatalog.Bind(protocol)` becomes `DispatchersFor(protocol)`.
- **RPC v2 and gRPC operations are split by side (breaking).** Every protocol returns a client-only
  object from `ForClientOperation` and a server-only object from `ForServerOperation`. Removed
  `IOperationProtocol<TInput, TOutput>` from `NSmithy.Http`: custom protocols implement
  `IClientOperationProtocol<TInput, TOutput>` and `IServerOperationProtocol<TInput, TOutput>`
  instead.
- **Server input validation (breaking).** `ServerOperation<TInput, TOutput>` shares one validator
  across HTTP bindings and decoded invocations. Removed
  `IServerOperationProtocol<TInput, TOutput>.InputValidator`. Direct callers of
  `SmithyServerRuntime.DispatchAsync<TInput, TOutput>` and
  `SmithyAspNetCoreHost.DispatchAsync<TInput, TOutput>` must pass an
  `ISmithyValidator<TInput>?` after the protocol. Compile it once with
  `SmithyValidator.FromSchema(operation.Input)`, which returns null for unconstrained inputs.

- **REST protocols are a dialect plus separate client and server operations.** restJson1,
  simpleRestJson and restXml each define a `RestDialect`, and `RestServiceProtocol` hands out a
  client operation and a server operation that each compile only what their side uses, with their
  own read mode. Generated code and `new RestJson1Protocol()`, `new SimpleRestJsonProtocol()` and
  `new RestXmlProtocol()` are unchanged. **Breaking** (`NSmithy.Protocols.Rest`):
  - New `RestDialect`, holding `BodyFormat`, `ReadErrorType`, `WritesStringPayloadsAsText`,
    `ErrorTypeHeader` and `RequiresRequestContentType`.
  - `RestServiceProtocol`'s constructor takes `(ServiceSchema, RestDialect)` in place of the codec
    factory function, error discriminator, `rawStringPayloads`, `errorTypeHeader` and
    `requiresDeclaredContentType`.
  - `RestServiceProtocol.ForClientOperation` and `ForServerOperation` return separate client
    and server implementations.
  - `RestOperationProtocol<TInput, TOutput, TInputBuilder, TOutputBuilder>`, the static
    `RestProtocol`, `RestOperationBinding<TInput, TOutput, TInputBuilder, TOutputBuilder>` and the
    static `RestOperationBinding` are removed; the compiled per-operation layout is the internal
    `RestOperationPlan`. `RestBody` is internal.
- **Client error model compiled per operation, like the server's.** `ModeledErrorDeserializer`,
  the client counterpart of `ModeledErrorSerializer`, is compiled once per operation from its
  errors, an `IErrorReaderCompiler`, the protocol's discriminator and a `ModeledErrorPolicy`
  (`DiscriminatorOrHttpStatus` or `DiscriminatorRequired`, optionally `WithQueryErrorCode()`), and
  every protocol uses it. Clients throw the same exceptions as before. **Breaking:**
  - `IClientOperationProtocol.IsErrorResponse`, `DeserializeErrorAsync` and `ReadErrorCode` are
    replaced by `ReadErrorAsync`, which returns null for a response that is not an error, else a
    `ResponseError` with the modeled exception (`ModeledError`) and the error code (`ErrorCode`).
    `ModeledErrorDeserializer.ReadHttpError` and `IsHttpError` apply the HTTP-status rule.
  - `HttpOperationError` and `OperationProtocolErrors` are removed. `DeserializeModeledError`,
    `ReadErrorName` and `ReadQueryErrorCode` live on in `ModeledErrorDeserializer.Read`.
- **Codecs and validators share plans across operations.** Each codec factory, and the
  validator, plans a shape once and every codec it creates reuses the plan, so a client or server
  no longer plans a shared shape once per operation. Constructing another client of a 60-operation
  service allocates 1.8 MB instead of 3.5 MB on restJson1 and 0.7 MB instead of 3.0 MB on gRPC, and
  is 2 to 6 times faster. The new public `SchemaPlanCache<TPlan>` is the thread-safe cache behind it, for
  custom codecs.

- **Breaking change to client operation handles.** Regenerate and rebuild C# and F# clients
  against the new packages. Generated client constructors and operation signatures are unchanged.
  - `SmithyHttpClientEnvironment` becomes `SmithyServiceClient`. Its `Bind` method becomes
    `Operation`. The seven-parameter `Create` overload is removed. The remaining overload has
    an optional `serviceInterceptors` parameter. `CreateIdempotencyToken()` uses the provider
    captured by `Create` or `FromRuntime`, defaulting to a new GUID.
  - `SmithyOperationBinding<TInput, TOutput>` becomes `ClientOperation<TInput, TOutput>`.
    Its constructor takes a `SmithyClientRuntime` as the first argument. Call
    `operation.InvokeAsync(input, cancellationToken)` directly. The runtime's handle-taking
    `InvokeAsync` is internal.
  - `IHttpTransport` and `HttpClientTransport` move from the `NSmithy.Http` package and namespace
    to `NSmithy.Client`, including the transport type accepted by the `SmithyClientRuntime`
    constructor. `SmithyHttpClientResponseMode` stays in `NSmithy.Http`.

- **Servers carry MCP metadata only when they use MCP.** Generated servers no longer embed every
  unary operation's JSON Schemas and the service's prompts unless `SmithyGenerateMcp` is set.
  **Breaking:** `IServiceDefinition.Prompts`, `IServerOperation.JsonSchemas` and the `jsonSchemas`
  parameter of `ServerOperation.Create` are removed. `OperationJsonSchemas`,
  `ServicePromptDefinition` and `ServicePromptArgumentDefinition` move to `NSmithy.Server.Mcp`.
  `SmithyMcpTools.Create` and `WithSmithyTools` take an `ISmithyMcpMetadata` with the catalog.
  `WithSmithyService` fails for a definition generated without `SmithyGenerateMcp`.
- **Server operations and dispatchers are closed classes.** **Breaking:** the abstract classes
  `ServerOperation` and `OperationDispatcher` replace the interfaces `IServerOperation` and
  `IServerOperationBinding`. Only NSmithy derives from them. Regenerate code built with an earlier
  version.
- **`XmlCodecFactory` now returns `IXmlCodec<T>` and `IXmlProjectionCodec<T, TBuilder>`.**
  Recompile callers of the concrete factory. The new overloads read from an `XmlReader`,
  and `XmlPayload` opens and navigates one. The reader honors a byte order mark or declared
  encoding and defaults to UTF-8. REST factories can override `ReadErrorBody` to read a wrapped
  error directly. The default continues to call `PrepareErrorBody`.
- **Codecs read from `ReadOnlyMemory<byte>`.** `ICodec<T>.Deserialize` and
  `IProjectionCodec<T, TBuilder>.ReadInto` take `ReadOnlyMemory<byte>`, so a caller can pass a
  slice or a pooled buffer. The `byte[]` overloads are gone: an array converts implicitly, and a
  custom codec implements the memory overload instead. `GrpcMessageFraming.ReadSingle` takes and returns
  `ReadOnlyMemory<byte>` (a slice of the body rather than a copy), and `CodecErrorReader` takes a
  payload function that returns `ReadOnlyMemory<byte>`. The gRPC, RPC v2, REST event stream and
  MCP read paths no longer copy payloads into new arrays.
- **A non-streaming operation's response is read from bytes.** In `Buffer` mode a transport
  returns `SmithyHttpBody.Bytes` or `SmithyHttpBody.Empty`. When a transport or an
  `OnBeforeDeserializationAsync` hook returns a streaming body for a non-streaming operation, the
  client runtime buffers it before deserialization; REST, AWS JSON and AWS Query previously read
  such a body as empty.
- **`NSmithy.Protocols.RestXml` no longer depends on `NSmithy.Protocols.RestJson`.** It never used
  it. A project that relied on getting `NSmithy.Protocols.RestJson` or `NSmithy.Codecs.Json`
  through RestXml must reference them itself.

- **Buffered bodies are pooled.** `HttpClientTransport` and the ASP.NET Core host read a
  buffered body into an `ArrayPool<byte>` buffer instead of a body-sized array. The client
  runtime returns the buffer once the operation has read the response; the host returns it when
  the request completes. Breaking:
  - `SmithyHttpBody.Bytes.Content`, `SmithyHttpBody.BufferedContent` and
    `SmithyHttpClientResponse.Content` are `ReadOnlyMemory<byte>`. `new SmithyHttpBody.Bytes(array)`
    still compiles; code that needs an array calls `ToArray()`.
  - `SmithyHttpBody.Bytes` is no longer a positional record: it has no `Deconstruct`, and
    `with { Content = ... }` no longer compiles; construct a new `Bytes` instead.
  - `IRestBodyCodecFactory.PrepareErrorBody` and `RpcV2Protocol.ReadErrorType` take
    `ReadOnlyMemory<byte>`.
  - A pooled body must not be read after the operation completes, for example by an interceptor
    or retry strategy that kept the response.

  New: `SmithyHttpBody.Bytes(SmithyPooledBuffer)` owns the buffer, `SmithyHttpBody.ReturnBuffer()`
  returns it, and `SmithyHttpBody.BufferAsync` reads a stream into a pooled body, for custom
  transports.

### Fixed

- **The validator checks constraints reached only through recursion.** A shape with no
  constraints of its own that recursed back into a constrained shape was skipped, so a violation
  nested below it went unreported.

- **`NSmithy.Codecs.Cbor` depends on `System.Formats.Cbor` 10.0.16**, which fixes a denial-of-service
  vulnerability in 10.0.15 and earlier
  ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg)).

- **Protocol status matches the conformance suites.** The page still listed the RPC v2 gaps that
  0.24.0 closed. rpcv2Cbor and rpcv2Json now show their measured totals, and the roadmap no longer
  calls suites with known response gaps fully conformant.

## [0.24.0]

Clients compute and check AWS checksums, interceptors can replace the input, request and response,
and gRPC reads empty required strings from proto3 peers.

### Fixed

- **gRPC reads an empty required string from a proto3 peer.** proto3 leaves a zero value off the
  wire, so a Google.Protobuf or Grpc.Net peer sends a `@required` string set to `""` as no field,
  which the proto codec rejected with `MissingRequiredMemberException`. An absent required
  scalar now reads as its zero value on both sides (`""`, an empty blob, `0` for an `intEnum`,
  a string enum's unknown value), unless the member has a nonzero `@default`, which an absent
  field still reads as. Occurrences of a singular message field, a oneof's message case, and a `google.protobuf.Value`
  now merge, as protobuf requires.
  A missing required structure, timestamp, or document still fails on a server and is filled on a
  client; a server now rejects a missing required timestamp instead of reading year 0001.
  `ProtoCodecFactory` now honors `CodecFactoryOptions.ReadMode`.
- **Content headers bound to a member reach the wire.** A member bound to a content header other
  than `Content-Type` and `Content-Encoding`, such as S3's `Content-MD5`, was silently dropped by
  the HTTP transport. It is now sent on the request content.
- **AWS JSON requests leave out unset top-level defaults.** An `awsJson1_0` or `awsJson1_1`
  request no longer sends the modeled default of a top-level input member the caller did not set,
  as Smithy requires of `@input` structures and as the other protocols already did. Nested
  structures still send theirs. The C# input types do not change.
- **AWS JSON clients of `@awsQueryCompatible` services send `x-amzn-query-mode: true`.** The
  header tells a service such as SQS that the client understands its awsQuery error codes, as the
  trait requires.
- **XML errors keep their message.** An awsQuery, ec2Query, or restXml error whose model names
  the member `message` now reads the `<Message>` the service sends, so the exception's `Message`
  is the service's text rather than "Exception of type ... was thrown". The error message element
  matches in any case, as the protocols require; other members still match exactly.
- **`@awsQueryCompatible` error codes.** RPC v2 clients of such a service send
  `x-amzn-query-mode: true`, and RPC v2 servers answer a modeled error that has an `@awsQueryError`
  code with `x-amzn-query-error`. RPC v2 and AWS JSON clients take an unmodeled error's
  `SmithyClientException.ErrorCode` from that header.
- **JSON unions honor `smithy.api#discriminated`.** The JSON codec reads and writes such a union
  with its discriminator property, as it already did for `alloy#discriminated`.
- **JSON unions ignore members set to `null`.** A response union such as
  `{"stringValue": null, "structureValue": {...}}` failed with "Expected a union with exactly one
  member set", because a member whose value is `null` counted as set. It now counts as unset, as
  Smithy's JSON protocols require.

### Added

- **AWS checksums.** Operations with the `aws.protocols#httpChecksum` trait send a CRC32, CRC32C,
  CRC64NVME, SHA1, or SHA256 request checksum for buffered bodies (or `Content-MD5` when the model
  has no algorithm member), keep a checksum the input supplies, and validate the checksum a
  response carries when the call enables checksum mode, skipping multipart composites, as the AWS
  SDKs do. The new `RequestChecksumCalculation` and `ResponseChecksumValidation` client settings
  default to `AWS_REQUEST_CHECKSUM_CALCULATION` / `AWS_RESPONSE_CHECKSUM_VALIDATION` or the shared
  config. DynamoDB clients validate `x-amz-crc32`, unless `DisableResponseCrc32Validation` is set.
  A mismatch throws `AwsChecksumMismatchException`; the outcome is recorded on the attempt's
  activity. Both checks are client interceptors, and code generation integrations can add their
  own through the new `ClientInterceptorsSection`. Streamed request bodies are still sent without a checksum. See
  [Checksums](https://thomaslaich.github.io/smithy-dotnet/guides/client-configuration/checksums/).
- **AWS JSON 1.0 conformance.** The official `awsJson1_0` client cases now run, including the
  `@awsQueryCompatible` fixture service: 29/29 requests and 39/41 responses pass. See
  [Protocol Status](https://thomaslaich.github.io/smithy-dotnet/protocols/status/) for the gaps.
- **Interceptor hooks that replace input, request and response.** `IClientInterceptor` has
  `ModifyBeforeSerialization` to replace the typed input, `OnBeforeRetryLoopAsync` to replace the
  serialized request once per call, and `OnBeforeDeserializationAsync` to replace the response per
  attempt, before error classification, so it can validate or wrap a streamed body. All three have
  default implementations. `SmithyContextKeys.Operation` gives interceptors the operation's schema,
  so an interceptor can act only on operations with a given trait.

### Changed

- **Runtime schemas leave out endpoint rules, `@paginated`, `@box`, and `@clientOptional`.** No
  runtime code reads them. The `smithy.rules` traits (`@endpointRuleSet`, `@endpointBdd`, and the
  context-param traits) compile into the generated C# endpoint resolver, and F# clients take an
  explicit endpoint. Paginators are generated code, and nullability is fixed in the generated
  types. DynamoDB's service schema drops from 1.7 MB of C# to 3 KB, and first access to S3's
  service schema from 85 ms to 4 ms.
- **RPC v2 servers read an empty request body as an empty structure.** A request without a body
  for an operation with a `@required` input member is now rejected as missing that member, instead
  of the handler receiving a null input. **Breaking:** subclasses of `RpcV2Protocol` must
  implement `EmptyStructure`, the format's encoding of a structure with no members.

## [0.23.0]

F# clients get paginators, and members named `Clone` no longer break the build.

### Added

- **F# paginators.** F# clients get pages and items paginators for `@paginated` operations, as
  `IAsyncEnumerable` extensions of `I{Service}Client`. When the operation returns a `Result`, so
  does each element, and a modeled error is the last one.

### Fixed

- **Paginators stop on an empty continuation token.** An empty string, or an empty map token in
  C#, ends the pages as an absent token does, as the Smithy spec requires, instead of requesting
  again. A paginator named like another operation of the service, such as `ListOrdersPagesAsync`
  next to a `ListOrdersPages` operation, is left out instead of breaking the client's build.
- **Members named `Clone`.** A C# member, enum value, or type named `Clone`, such as the enum value
  `CLONE` since 0.22.0, takes the `Value` suffix (`CloneValue`), because C# records reserve the
  name.

## [0.22.0]

Servers describe calls in OpenTelemetry, enum members are Pascal case, and Smithy is updated to
1.75.0.

### Added

- **Server telemetry.** A request's server span, ASP.NET Core's or the MCP SDK's, carries
  `rpc.system`, `rpc.service` (the service shape id), `rpc.method`, and `error.type`, as the
  client's spans do. Subscribing to `NSmithy.Server` (`SmithyServerTelemetry`) adds an internal span
  around each handler call and records `smithy.server.operation.duration`, measured to the last
  byte of the response.
- **`SmithyHttpServerResponse.Error`**, the failure a response answers.

### Changed

- **Enum members are Pascal case.** String and int enum members follow .NET naming in C# and F#:
  `QUEUED` becomes `Queued` and `IN_PROGRESS` becomes `InProgress`, while wire values stay as
  modeled. Two members of one enum that would get the same name fail generation. **Breaking:**
  code that refers to enum members by their old names must use the new ones.
- **Smithy 1.75.0.** Updated the bundled CLI, `SmithyVersion`, and Smithy dependencies. With the
  default exact version check, projects that reference `NSmithy.SmithyCli` must update it to
  1.75.0, and `software.amazon.smithy` Maven dependencies should use 1.75.0.
- **Operations bind through their catalog.** Hosts bind and invoke operations with
  `ServiceOperationCatalog.Bind(protocol)` and `ServiceOperationCatalog.InvokeAsync(operation, …)`,
  which know the service a call is for. Generated code is unchanged. **Breaking:**
  `IServerOperation.Bind` and `IServerOperation.InvokeAsync` are no longer public, so
  `IServerOperation` cannot be implemented outside NSmithy.

## [0.21.0]

F# handlers return modeled errors as a `Result` of record errors, and servers choose handler
lifetimes and fail at startup when an operation has no handler.

### Added

- **F# handlers register as an instance or a factory.** `Add{Service}Handler` has an overload that
  takes a handler, such as an object expression, and one that takes a factory over the container
  with an optional `ServiceLifetime`, by default a singleton.
- **Handler lifetime.** `Add{Service}Handler<THandler>` has an overload that takes a
  `ServiceLifetime`, so a handler that depends on a scoped service such as a `DbContext` registers
  with `ServiceLifetime.Scoped`. The overload without one still registers a singleton. In C# and
  F#.

- **Missing handlers fail at startup.** `Map{Service}` throws if an operation has neither its own
  handler nor the service handler registered, and names the operations, instead of failing on the
  operation's first call. `IServerOperation.HandlerTypes` lists the services that can serve an
  operation.

### Changed

- **Service handlers register once.** `Add{Service}Handler<THandler>` registers only
  `I{Service}Handler`, created as `THandler`, and each operation uses its own interface's handler if
  one is registered, else the service handler. A handler that implements `IDisposable` was disposed
  once per resolved interface; it is now disposed once. The container no longer resolves `THandler`
  or an operation's interface unless the application registers them.
- **F# handlers return modeled errors as a `Result`, and errors are records.** An operation that
  can return modeled errors gets a `{Operation}Error` union in `Operations.g.fs` with a case for
  each of its errors and each error its service declares, generated by the project that owns the
  operation. Its handler returns `Task<Result<Output, {Operation}Error>>` and never raises a
  modeled error; the server writes the `Error` case without throwing it. Clients return the same
  union. An `@error` structure is a record with `[<RequireQualifiedAccess>]`, so it compares by
  value and its labels never capture an input record's inference; a same-named class in the child
  `Exceptions` namespace carries it through the runtime. When a module project owns operations of
  a service another project generates, those operations declare the service's errors
  themselves, or the service's project fails generation. **BREAKING** for
  F#: handlers of operations with errors return `Ok output` or `Error(...)` instead of raising;
  errors are built as records, such as `{ Reader = reader }` instead of `AlreadyLent(reader)`,
  and an error's message member is `Message`, not `ErrorMessage`.
- **F# client template uses `task { match! }`.** The `nsmithy-client -lang F#` template blocked
  on `SayHelloAsync(...).GetAwaiter().GetResult()` inside `match`. It now awaits the call with
  `match!` in a `task` and blocks once, in `main`. The quick start's F# snippet follows suit.

## [0.20.1]

Clients of IAM, Route53, and other global AWS services now sign their requests.

### Fixed

- **SigV4 signs requests to global AWS services.** Calls to IAM and Route53 failed before sending
  with "AWS SigV4 needs a signing name": their endpoint rules return a SigV4 auth scheme that sets
  the signing region but no signing name, and the generated endpoint resolver used it as is. An
  endpoint's auth scheme now takes the properties it leaves out from the service's modeled scheme,
  such as the signing name of its `@aws.auth#sigv4` trait.
  ([#365](https://github.com/thomaslaich/smithy-dotnet/issues/365))

## [0.20.0]

Servers require the model to declare `ValidationException`, clients fill required members a
response leaves out, and client-only projects follow Smithy's client rules for member optionality.

### Changed

- **Client-only projects follow Smithy's client nullability rules.** A project that generates a
  client, no server, and owns no operation makes every member of an operation's input, and every
  `@clientOptional` member, optional, as Smithy requires of clients. A model that later drops
  `@required` from such a member then no longer breaks client code. Input members keep their
  defaults, which the client still sends. Every other project, and shapes from references, keep
  the server rules, so handlers still get exact types. **BREAKING** for client-only projects: those
  members become nullable in C# and `option` in F#, and the parameters of an input's constructor
  are all optional and ordered by name, so pass them by name. See
  [Member optionality](https://thomaslaich.github.io/smithy-dotnet/reference/generated-code/#member-optionality).
  ([#354](https://github.com/thomaslaich/smithy-dotnet/issues/354))
- **Servers serialize response bodies into pooled memory.** The REST, RPCv2 and gRPC servers write
  a unary response body into pooled memory the response owns rather than a new array, and gRPC
  frames it in place, which cuts what a large response allocates by up to a third.
- **A server requires the model to declare `ValidationException`.** The server returns
  `smithy.framework#ValidationException` for a request that violates the model's constraint traits,
  and the model is the contract for every client of the service, whichever toolchain generates it.
  So generating a server now fails when an operation whose input reaches a constraint the server
  enforces, or an enum, does not list the error, itself or through its service; the message names
  the operations to fix. The shape comes from the Maven dependency
  `software.amazon.smithy:smithy-validation-model`. Clients follow the model. The framework's
  shapes are never generated: they bind to the runtime's `ValidationException` and
  `ValidationExceptionField`, so with the error declared the operation's schema lists it, smoke
  tests accept it, and an F# client returns it as the `ValidationException` case of the operation's
  `Result` instead of raising it. Nothing on the wire changes. **F# callers** of an operation that
  declares the error get a `Result` where they may have had a plain output, and a new case to
  match; `try ... with :? ValidationException` around such a call no longer fires. See
  [Validation](https://thomaslaich.github.io/smithy-dotnet/servers/validation/#declaring-the-error).
- **Structure builders record which required members were read.** Every generated builder derives
  from `StructBuilder` (or `LargeStructBuilder` past 64 required members), and
  `StructSchema.ReadMember` and `CompleteMembers` decide once, for every codec and HTTP binding,
  whether a required member nobody set fails or is filled. Behaviour does not change: a server
  still rejects an omitted required member, including one with a default, except an empty
  `@httpPayload`, which keeps its default. **BREAKING** for hand-written structure schemas: a
  builder with required members must derive from `StructBuilder`, and readers call `ReadMember`
  instead of `DeserializeMember`.
- **Codecs read strictly unless told otherwise.** `CodecFactoryOptions.ReadMode` picks a codec's
  `WireReadMode`, and the protocols pass `Lenient` for the responses and errors a client reads.
  **BREAKING:** `JsonCodecFactory` reads `WireReadMode.Strict`, as the CBOR and XML factories do,
  and loses its `readMode` constructor parameter and `JsonCodecFactory.Strict`. Code that reads a
  peer's payloads through `JsonCodecFactory.Default` rejects a `date-time` with a UTC offset and a
  missing required member; pass `ReadMode = WireReadMode.Lenient` to read as a client.
- **awsJson and rpcv2Json servers reject a `date-time` with a UTC offset.** They shared one codec
  factory with their clients and read requests leniently; they now read them `Strict`, as restJson1
  servers already did and Smithy's protocol tests require. Clients still accept the offset.

### Added

- **Codecs serialize into an `IBufferWriter<byte>`.** `ICodec<T>` and
  `IProjectionCodec<T, TBuilder>` can write into one; the JSON, CBOR and proto codecs do so
  directly, and other codecs copy their array in. `SmithyPooledBuffer` is a growable buffer of
  pooled memory, and `SmithyHttpServerResponse.SingleChunk(SmithyPooledBuffer)` a body that owns
  one. `SmithyHttpServerResponse` is now `IDisposable` and returns that memory when disposed.
- **`attachValidationException` setting** of `csharp-codegen` and `fsharp-codegen`, default
  `false`, for a model the project does not own: the generator declares
  `smithy.framework#ValidationException` on every operation whose input is constrained, so a
  server can be generated from it.

### Fixed

- **gRPC `.proto` imports across namespaces.** A model whose shapes span Smithy namespaces generates
  one `.proto` file per namespace, and the service's file imports the others. The MSBuild
  integration now hands Grpc.Tools the generated files' root, so those imports resolve, and the
  service's file imports only the namespaces it names, so protoc no longer warns about unused ones.
- **`smithy.framework` shapes in gRPC services.** `ValidationException` and its field shapes carry
  no `@protoIndex`, so the `.proto` generator numbers their fields by declaration order, as the
  proto codec does, instead of failing.
- **Clients fill required members a response leaves out.** Clients no longer throw
  `MissingRequiredMemberException` when an output or error omits a `@required` member, or sends it
  as null: the member takes its zero value (`""`, `0`, `false`, an empty collection, the epoch, an
  enum's unknown value), as Smithy's client error correction describes. Members with a modeled
  default keep it, and a required union still fails. Servers still reject a request that omits a
  required member. ([#349](https://github.com/thomaslaich/smithy-dotnet/issues/349))

### Security

- **`NSmithy.Codecs.Cbor` depends on `System.Formats.Cbor` 10.0.15**, which fixes CVE-2026-118747.

## [0.19.0]

Operations whose input members are all optional no longer need an input argument, and `@smokeTests`
cases generate runnable smoke tests.

### Added

- **Overloads without the input.** When every member of an operation's input is optional and none
  is a stream, the C# client interface gets overloads of the operation and its paginators that take
  only a cancellation token, as extension methods in `{Service}ClientExtensions`, and the F# client
  and its interface get the same overloads, so `client.ListQueuesAsync()` works. The input-taking
  methods are unchanged, so implementations of the interface and subclasses of the fake client are
  not affected.
- **`generateSmokeTests` setting of `csharp-codegen`.** A client gains `{Service}SmokeTests.All`,
  one `SmithySmokeTest` per `@smokeTests` case, which runs the operation against the live service
  and checks the expected success or error without a test framework. The AWS integration applies
  `aws.test` vendor params such as the region, FIPS, dual-stack, and S3 addressing. See
  [Smoke tests](https://thomaslaich.github.io/smithy-dotnet/guides/client-configuration/smoke-tests/).
- **`SmokeTestConfigSection`**, a code section integrations append to through Smithy's
  `interceptors` hook to apply a smoke test's vendor params to its configuration.

## [0.18.2]

A fix for five AWS services whose documentation broke the generated code under 0.18.1.

### Fixed

- **Unicode line separators no longer break generated doc comments.** Thirteen AWS models carry
  U+2028 inside documentation. The C# compiler ends a line there, which ended the `///` comment
  mid-sentence and turned the rest of the text into code. The documentation renderer now treats
  NEL, LINE SEPARATOR and PARAGRAPH SEPARATOR as ordinary line breaks.

## [0.18.1]

The generated XML documentation now renders the HTML the AWS models write.

### Changed

- **HTML documentation becomes XML documentation markup.** The AWS models write their
  `@documentation` as HTML, which the generated `///` comments used to carry as escaped text.
  `<p>`, lists, `<code>`, links, `<b>`/`<i>`, `<note>`, `<dl>`, `<pre>` and headings now become
  `<para>`, `<list>`, `<c>`, `<see href>`, `<b>`/`<i>`, a labelled paragraph, a `<list>` with
  `<term>`s, `<code>` and bold text, so IntelliSense shows the documentation as written.
  Other tags, such as the `<account-id>` placeholders in ARN examples, stay literal text, and
  documentation without HTML is unchanged.

## [0.18.0]

This release gives every project ownership of the shapes in its own model files: projects generate
those shapes and use the types their references generated, so a client and a server of one contract
share types, and a server's modules can each own their operations. It also adds F# project
templates. When upgrading, a contracts project without `SmithyService` needs a `NSmithy.Core`
reference or `SmithyGenerateCode` set to `false`, the latter also when F# projects reference a C#
contracts project. A project that generates code now takes the model of every referenced project
that has a `smithy-build.json`; mark a reference whose model it does not build on, such as another
service's client, with `SmithyModel="false"`. F# client operations that declare errors now return a
`Result`, with the service's errors behind a `Service` case, and code that reads a service's errors
from `{Operation}Schema.Schema.Errors` or constructs `RestServiceProtocol` must move to the
`ServiceSchema`.

### Added

- **F# project templates.** `dotnet new nsmithy-contracts`, `nsmithy-server`, and `nsmithy-client`
  scaffold F# projects with `-lang F#`, with the same options and protocols as the C# templates.
- **`ownedSources` setting of `csharp-codegen`.** Lists a project's own model files and
  directories. Without `closure`, the project generates the shapes defined there, operations
  included with their schemas and handler interfaces, and everything they target, also without a
  service. MSBuild sets it from the `sources` of the project's `smithy-build.json`. See
  [Shape ownership](https://github.com/thomaslaich/smithy-dotnet/blob/main/designs/shape-ownership.md).
- **Shape manifest.** Every `csharp-codegen` run writes `nsmithy-shapes.json` next to the generated
  files: the shapes it generated and the C# type, schema class, and handler interface of each.
- **Contracts packages import themselves.** A package packed from a project with `SmithyPublish=true`
  contains the shape manifest and `buildTransitive/<PackageId>.props`, which declares its model,
  build file, and manifest. A `PackageReference` is all a consumer needs: it uses the package's types
  and generates only its client or server. Projects that reference the package without generating
  code are unaffected, and hand-written `SmithySource` and `SmithyContractsBuildFile` items for the
  package keep working.
- **`providedShapes` setting of `csharp-codegen`.** Lists the shape manifests of referenced
  projects. The shapes they list are not generated again; generated code refers to the referenced
  projects' types. A shape listed twice, a manifest from another NSmithy version, a service `rename`
  of a provided error, and a provided operation without the handler interface the server needs fail
  code generation. MSBuild sets it from the project's references.

### Changed

- **F# projects generate the shapes in their own model files**, like C# projects: `fsharp-codegen`
  takes `ownedSources` and `providedShapes` and writes a shape manifest, and each operation's schema
  and `I{Operation}Handler` are generated into a new `Operations.g.fs`, compiled whatever
  `SmithyGenerateServer` says. A service's errors are on its service schema, as in C#. C# and F#
  projects do not share generated types; a project that would generate a shape the other
  language's manifest lists fails. See `examples/fsharp-modules`.
- **BREAKING: a contracts project packs the model files its `smithy-build.json` names.**
  `SmithyPublish` packs the `sources` and `imports` of the project's `smithy-build.json`, the files
  it generates its own shapes from, instead of `$(SmithySources)/**/*.smithy`. The `SmithySources`
  property is gone, and the model files move from `build/smithy/` to their paths under it, for
  example `build/smithy/model/`. A model file outside the project directory fails `dotnet pack`.
- **BREAKING: one MSBuild target returns what a project reference contributes.**
  `GetSmithyShapeReferences` returns its model files, build file, and shape manifest, and those of
  the contracts it references. `GetSmithyContractItems` and `GetSmithyBuildFile` are gone.
- `NSmithy.MSBuild` no longer has `build/` props; every default is in its `buildTransitive` targets.
- **BREAKING: F# client operations that declare errors return a `Result`.** `OrderAsync` returns
  `Task<Result<OrderOutput, OrderError>>`, where `OrderError` has a case for each error the operation
  declares and, when the service declares errors, a `Service` case holding `KitchenError`, one
  union for the whole service. Other failures stay exceptions.
- **BREAKING: a service's `errors` are on its `ServiceSchema`.** They are in `Errors` instead of
  being copied into each operation's schema, and protocols combine the two when they bind an
  operation (`ServiceSchema.ErrorsOf`). `{Operation}Schema.Schema.Errors` lists only the errors the
  operation declares. `RestServiceProtocol` takes the `ServiceSchema` as its first constructor
  argument.
- **BREAKING: a C# project generates the shapes in its own model files, also without
  `SmithyService`.** That includes their operations' schemas and handler interfaces. Projects that
  reference it, directly or transitively, use those types instead of generating them again, so a
  client and a server of one contract share types, and a server's modules can each own their
  operations while one project ties them into a service. `SmithyService` adds the service on top.
  A contracts project without `SmithyService` therefore needs a `NSmithy.Core` reference
  (`NSMITHYRUNTIME` names it), or `SmithyGenerateCode` set to `false` to keep only validating and
  packaging its model, for example for F# consumers. Projects whose `smithy-build.json` configures
  `csharp-codegen` in several projections keep their settings. See
  [Distributing contracts](https://thomaslaich.github.io/smithy-dotnet/guides/distributing-contracts/).
- Each operation's handler interface, `I{Operation}Handler`, is generated into a file of its own,
  `{Operation}.Handler.g.cs`, instead of `{Service}.Server.g.cs`, and in the operation's namespace.
  A project always generates the handler interfaces of the operations it owns, also with
  `generateServer` set to `false`. For operations in the service's namespace nothing else changes, so handler
  implementations compile unchanged; an operation from another Smithy namespace now has its handler
  interface in that namespace.

- **BREAKING: a project with a `smithy-build.json` offers its model to the projects that reference
  it.** `SmithyPublish` no longer gates that; it only packs the model, the shape manifest, and the
  props file into the NuGet package, and the Maven JAR with `SmithyMavenGroupId`. A module of a
  service therefore needs no property at all, and a client project can generate from a server
  project's model. A project that generates code and references a project with a
  `smithy-build.json` now loads that model with its own and combines their Maven dependencies, which
  it did not when that project left `SmithyPublish` unset: a shape both define differently, or a
  Maven artifact at two versions, now fails the build. Mark a reference whose model the project does
  not build on, such as the client of another service, with `SmithyModel="false"`; it then
  contributes nothing, nor does anything it reaches. `dotnet pack` of a `SmithyPublish` project
  fails when a referenced project whose model it takes does not pack its own, since no package would
  carry those shapes to the consumer.

### Fixed

- A project that references a project using only `NSmithy.Client` no longer fails with `MSB5029`,
  a wildcard that enumerated every file on the drive.
- A project with no model files and no `SmithyService` generates nothing, whatever its references
  publish. Before, one that got the NSmithy targets, for example through `NSmithy.Client`, and
  referenced a `SmithyPublish` project failed with "SmithyService must be set", although the
  referenced project had generated the shapes it needs.

## [0.17.0]

This release packages contracts as Maven JARs with the new `contracts-jar` Smithy build plugin.
When upgrading, a contracts project that sets `SmithyMavenGroupId` must list the POM's dependencies
in `plugins.contracts-jar.dependencies` of its `smithy-build.json` (`[]` for none), and publish the
JAR and POM with Maven tooling instead of `dotnet nsmithy push`.

### Added

- **`contracts-jar` Smithy build plugin** (`io.github.thomaslaich.nsmithy:smithy-contracts-jar`).
  Packages a projection's model as a Maven JAR, POM, and checksums from any `smithy build`, so
  projects outside .NET publish contracts the same way. See
  [Distributing contracts](https://thomaslaich.github.io/smithy-dotnet/guides/distributing-contracts/).

### Changed

- **BREAKING: Contracts JARs are built by the `contracts-jar` plugin.** With `SmithyMavenGroupId`
  set, the contracts project's build runs the plugin and `dotnet pack` copies its output next to the
  `.nupkg`. The POM declares the explicit `plugins.contracts-jar.dependencies` list (`[]` for no
  external dependencies) instead of copying every entry in `maven.dependencies`.
  `SmithyMavenGroupId` now requires a `smithy-build.json` at the project root.

### Deprecated

- **`dotnet nsmithy push`.** Publish the contracts JAR and POM with `mvn deploy:deploy-file` or
  other Maven tooling.

## [0.16.0]

This release generates F# types, schemas, clients, and servers, and authorizes server operations
from their modeled auth. When upgrading, update `NSmithy.SmithyCli` and `software.amazon.smithy`
Maven dependencies to Smithy 1.74.1, and derive a hand-written list or map schema from
`ListSchema` or `MapSchema` instead of calling `Schemas.List`, `Schemas.Set`, or `Schemas.Map`.

### Added

- F# code generation. An F# project that references `NSmithy.MSBuild` generates F# types
  and runtime schemas with the new `fsharp-codegen` plugin (`smithy-fsharp-codegen`):
  records, discriminated unions for unions and enums, `option` for members that may be
  absent, F# `list` and `Map`, and exception classes for errors. The schemas work with
  every NSmithy codec. Clients and servers are generated too, on the same runtime as C#:
  `I{Service}Client` and `{Service}Client` with `Task`-returning methods, and handler
  interfaces with `Add{Service}ServiceHandler` and `Map{Service}Service` for ASP.NET Core.
  Paginators, waiters, endpoint-rule resolvers, and fakes are not generated for F# yet. The
  generated `{Service}Definition` works with `NSmithy.Server.Mcp`, and `WithModeledAuthorization`
  authorizes F# operations from their modeled auth, as in C#.
- Schema bases that own the generic reading and writing, for a language that cannot override
  those methods: `AccessorStructSchema` with a `StructMember` per member, `AccessorUnionSchema`
  with a `UnionCase` per case, `ElementListSchema`, `EntryMapSchema`, and `Schemas.Optional` for
  a value in a type that says whether it is present, such as F#'s `option`.
- `WithModeledAuthorization` on a mapped service adds `[Authorize]` to the operations whose
  modeled auth requires authentication and `[AllowAnonymous]` to those that allow none, such as
  `@auth([])` and `@optionalAuth`. Generated operations carry their effective auth schemes in
  `IServerOperation.AuthSchemes`, and every mapped endpoint carries `SmithyEndpointMetadata`.

### Changed

- **Smithy 1.74.1.** Updated the bundled CLI, `SmithyVersion`, and Smithy dependencies. With the
  default exact version check, projects that reference `NSmithy.SmithyCli` must update it to
  1.74.1, and `software.amazon.smithy` Maven dependencies should use 1.74.1.
- `Map{Service}` maps the service into a route group and returns its `RouteGroupBuilder`, so
  conventions such as `RequireRateLimiting` apply to the service's endpoints. It is still an
  `IEndpointRouteBuilder`, so existing calls compile unchanged.
- The language-neutral parts of the C# plugin moved to `smithy-dotnet-codegen-core`.
  Integrations that use `TraitIds` or `ShapeSupport` import them from
  `io.github.thomaslaich.nsmithy.codegen.core`; the C#-specific helpers of `ShapeSupport`
  are now `CSharpShapeSupport`.

### Fixed

- A structure with a member named `type` no longer fails server code generation.

### Removed

- **BREAKING: `Schemas.List`, `Schemas.Set`, and `Schemas.Map`.** Generated code never used them; a
  hand-written list or map schema derives from `ListSchema` or `MapSchema` instead.

## [0.15.1]

This release fixes two bugs: `ValidationException` paths for missing JSON members, and the
missing Maven dependencies in a contracts JAR's POM.

### Fixed

- A `ValidationException` path for a required member missing from a JSON payload used the
  member's `@jsonName`, while constraint violations, the other codecs, and HTTP bindings use the
  member name. A request with both violations reported the same field two ways. Missing members
  are now reported by member name as well.
- The POM of a contracts JAR declared no dependencies, so a consumer resolving the JAR could not
  load a model that uses traits from another package, such as `aws.protocols#restJson1`. The
  `maven.dependencies` of the contracts project's `smithy-build.json` are now POM dependencies.
  The POM's elements are also in the POM namespace now, rather than rendered with `xmlns=""`.

## [0.15.0]

This release resolves AWS credentials and the region the way the AWS SDKs do: web identity,
assumed roles, container credentials, and credential processes join the default chain, and
generated AWS clients default `Region` from the environment or profile. JSON reading and
writing and the ASP.NET Core server get faster. When upgrading, sign with
`AwsSigV4AuthScheme` instead of `AwsSigV4Interceptor`, presign with `AwsSigV4Signer.Presign`
instead of `AwsSigV4Presigner`, and set the client's `Endpoint` instead of using
`AwsRegionalEndpointResolver`.

### Added

- `DefaultAwsCredentialsProvider` covers the AWS SDKs' default chain: environment, web
  identity, shared profile, container credentials, then instance metadata. It sticks to the
  source that succeeds, and stops at a configured source that fails instead of falling through.
- `WebIdentityAwsCredentialsProvider`, `AssumeRoleAwsCredentialsProvider`,
  `ContainerAwsCredentialsProvider` (ECS, Fargate, App Runner, CodeBuild, EKS Pod Identity), and
  `ProcessAwsCredentialsProvider`.
- Shared profiles assume roles through `source_profile`, `credential_source`, and
  `web_identity_token_file`, and run `credential_process`.
- `AwsRegion.Resolve()` reads `AWS_REGION`, `AWS_DEFAULT_REGION`, and the profile's `region`.
  Generated configurations of AWS services whose endpoint rules read `AWS::Region` default
  `Region` to it.
- `SmithyHttpServerResponse.SingleChunk` and `TryGetSingleChunk`: a body of one buffered chunk,
  which a host can recognize and write in one call. The built-in protocols use it for unary
  responses.

### Changed

- The JSON codec types its serializer by the container it writes into and writes a structure
  member's name and value in one call, which makes writing 5–7% faster.
- The JSON codec reads a payload forward-only with `Utf8JsonReader` instead of parsing it into a
  `JsonDocument` first, which makes reading about a third faster.
- The ASP.NET Core adapter copies request headers directly, skips a request body declared empty,
  reads a body into a pooled buffer that grows as bytes arrive, and writes a unary response in one
  call, which makes small requests 4–11% faster and allocate up to 2 KB less.
- The server reads a modeled error an `async` handler raises off the handler's task instead of
  awaiting the task, which threw the error a second time. Such an error response is about 20%
  faster.
- The published packages require the lowest dependency versions they work with:
  `System.Formats.Cbor` and `System.IO.Hashing` 10.0.0 and `Scalar.AspNetCore` 2.11.3.

### Fixed

- A waiter whose last delay came to under a millisecond never stopped on a test clock such as
  `FakeTimeProvider`: `Task.Delay` takes such a delay as none and completes without consulting the
  clock. Delays are now rounded up to whole milliseconds.

### Removed

- **BREAKING:** `AwsSigV4Interceptor`, a leftover from before auth schemes. Use
  `AwsSigV4AuthScheme`, which generated AWS clients already do.
- **BREAKING:** `AwsSigV4Presigner`. Call `AwsSigV4Signer.Presign` with resolved credentials
  instead.
- **BREAKING:** `AwsRegionalEndpointResolver`. Services with endpoint rules generate their own
  resolver; for a model without them, set the client's `Endpoint`.
- **BREAKING:** `AwsSigV4Signer` no longer takes an endpoint and signs only absolute request
  URIs.

## [0.14.0]

This release generates endpoint resolvers from Smithy endpoint rules and waiters from
`@waitable`, moves server routing into the runtime, and lets integrations in separate
packages add protocols, service generators, and shapes. NSmithy's own AWS support is now
such an integration, `smithy-csharp-aws-codegen`. When upgrading, implement
`StreamsRequestBody` on custom server protocols, replace `IServiceOperation` and
`ServiceOperation.Create` with `IServerOperation` and `ServerOperation.Create`, read
`SmithyEndpoint.Headers` as lists and `AuthSchemes` as records in custom endpoint resolvers,
expect an unmodeled `SmithyClientException` for error codes an operation does not model, and
add `smithy-csharp-aws-codegen` to builds that run the Smithy CLI directly for AWS services.

### Added

- Generated waiters for `@waitable` operations: a `WaitUntil{Waiter}Async` method per waiter on
  the client, its interface, and the fake client. Acceptor paths compile to C# at build time.
- `SmithyClientException.ErrorCode`, the error code the protocol read from an error response
  that matched no modeled error, through the new `IClientOperationProtocol.ReadErrorCode`.
- `IServiceProtocol.GetServerRouting`, through which a protocol reports how requests reach a
  service's operations: a route per operation, or one route on which the protocol names the
  operation from the request.
- `MapSmithyService` maps any service from its operation catalog and the protocols to serve it
  over.
- `CSharpIntegration.serviceGenerator`, which lets an integration in a separate
  package generate the service surface for a protocol it supplies.
- `CSharpIntegration.protocols()`, which lets an integration add a request/response protocol:
  a service carrying the protocol's trait gets a client and server that use its runtime type,
  as for a built-in protocol.
- The `defaultProtocol` code generation setting selects the generated client's default
  protocol for a service with several.
- Generated endpoint resolvers for services with `@endpointRuleSet` or
  `@endpointBdd`. Clients use them by default, and each rule parameter a client
  supplies becomes a `{Service}ClientConfig` property, such as `Region`.
- `NSmithy.Aws` implements the `aws.partition`, `aws.parseArn`, and
  `aws.isVirtualHostableS3Bucket` rule functions and the `AWS::*` built-ins.
- `AwsSigV4AuthScheme(credentialsProvider)`, which takes the signing name and
  region from the resolved endpoint.
- `CSharpIntegration` hooks for endpoint rule functions, built-ins, and auth
  scheme properties.
- Generated S3 clients omit the modeled `/{Bucket}` path segment, since S3's
  endpoint rules place the bucket in the host or endpoint path.
- `SmithyEndpointParameters.Operation` gives custom endpoint resolvers the
  operation's schema.
- Every generated client can be constructed from its configuration alone, for
  example with only an `EndpointResolver`.
- `ClientConfigDefaultsSection`, a code section integrations can append to through Smithy's
  `interceptors` hook to set a generated client configuration's defaults.
- The `closure` code generation setting generates the types of a `shapeClosures` metadata
  entry, with or without a service, and `CSharpIntegration.additionalShapes` lets an
  integration add shapes that a service's operations do not reach, such as published events.
- An `Add{Service}Client` overload whose configuration callback receives the
  `IServiceProvider`, to resolve dependencies such as endpoint resolvers.

### Changed

- **BREAKING:** An error response whose error code names none of the operation's modeled
  errors is now an unmodeled `SmithyClientException`, instead of the modeled error its HTTP
  status matched.
- **BREAKING:** AWS support moved out of `smithy-csharp-codegen` into the
  `smithy-csharp-aws-codegen` integration: the AWS JSON, AWS Query, EC2 Query, and restXml
  protocols, the AWS endpoint rule functions and built-ins, and the Glacier client
  customization. `NSmithy.MSBuild` adds it to every build. Builds that run the Smithy CLI
  directly add `io.github.thomaslaich.nsmithy:smithy-csharp-aws-codegen` to
  `maven.dependencies` for AWS services.
- `AwsQueryProtocol` takes an error's status code from its `@awsQueryError` trait at
  runtime. The status code in generated error schemas no longer comes from that trait.
- Generated servers route at runtime. `Map{Service}` keeps its signature and maps the
  protocols' routes, and the generated code holds an operation table instead of an endpoint
  per operation and protocol. Endpoints are plain request delegates, with no minimal-API
  parameter binding.
- Mapped services use a default `SmithyServerRuntime` when the application registers none,
  so registering operation handlers individually no longer requires `AddSmithyServer()`.
- Generated servers have one operation table, the `ServiceOperationCatalog` of their
  `{Service}Definition`, which HTTP routing and MCP both use. MCP tool calls now resolve
  their handler from the call's services, so scoped handlers work with MCP, and run through
  `SmithyServerRuntime` like HTTP requests.
- **BREAKING:** `IServerOperation` replaces `IServiceOperation`, and `ServerOperation.Create`
  replaces `ServiceOperation.Create`: it takes a function that resolves the handler from a
  request's services. `IServiceDefinition.Operations` replaces `CreateOperationCatalog`, and
  `MapSmithyService` takes the catalog.
- An event-stream input or output with sibling members on a gRPC service is now a model
  validation error (`GrpcEventStream`) instead of a code generation failure.
- **BREAKING:** `IServerOperationProtocol` has a required `StreamsRequestBody` member.
  Custom server protocols must say whether the request body streams.
- **BREAKING:** `SmithyEndpoint.Headers` values are lists, and
  `SmithyEndpoint.AuthSchemes` holds `SmithyEndpointAuthScheme` records with
  scheme properties instead of scheme ids. `SmithyEndpoint` also carries the
  endpoint's other `Properties`.

### Fixed

- SigV4 double-encodes and normalizes the canonical path for services other than
  S3, as the specification requires. It previously signed every path the S3 way,
  which differs for paths with reserved characters, such as a Lambda function ARN.

## [0.13.0]

This release adds the rpcv2Json protocol and reshapes parts of the generated API.
Lists and maps are now plain `IReadOnlyList<T>` and `IReadOnlyDictionary<string, T>`,
schema classes move to a `Schemas` namespace, and colliding generated names get a
suffix. Every service in the AWS model catalog now generates code that compiles.
When upgrading, replace `.Values` on list and map wrappers with the collection itself,
update references to schema classes, and add the protocol package your server uses
(`NSmithy.Protocols.RestJson` or `NSmithy.Protocols.Grpc`) next to
`NSmithy.Server.AspNetCore`.

### Changed

- **BREAKING: the ASP.NET Core host is protocol-agnostic.**
  `NSmithy.Server.AspNetCore` no longer depends on `NSmithy.Codecs.Json`,
  `NSmithy.Protocols.RestJson`, or `NSmithy.Protocols.Grpc`. Existing REST/JSON
  servers must add `NSmithy.Protocols.RestJson`; gRPC servers must add
  `NSmithy.Protocols.Grpc`, using the same NSmithy version as the host. Servers
  generating multiple protocols need each corresponding protocol package.
  `NSmithy.Protocols.RpcV2Cbor` remains required for CBOR servers. The server
  template and examples now reference their protocol packages explicitly, so
  servers no longer acquire unrelated protocols and codecs through the host.
- **BREAKING: lists and maps are generated as read-only collections.** Named list
  and map shapes no longer generate wrapper records with a `Values` property;
  members are typed `IReadOnlyList<T>` and `IReadOnlyDictionary<string, T>`
  directly. restJson1 and rpcv2Cbor move back to Preview.
- **BREAKING: schema classes live in `<Namespace>.Schemas`.** All generated schema
  classes take the `Schema` suffix and move to their own namespace, so they never
  clash with a model type. A model type named `Schemas` fails generation.
- **BREAKING: generated name collisions are resolved.** Members, enum values, and
  types named like their type or an inherited member (`Equals`, `ToString`, ...)
  take a `Value` suffix (`EqualsValue`). Union variant classes named `Value`, `Tag`,
  `Unknown`, `Match`, an inherited member, or their union take a `Case` suffix
  (`ValueCase`); the factory stays `FromValue`.
- **BREAKING: error discriminators are a codec option.** The JSON and CBOR codecs
  write `CodecFactoryOptions.Discriminator` ahead of a top-level structure's
  members. The public `SerializeError` helpers on `RestProtocol` and
  `RpcV2CborProtocol` are removed.

### Added

- `smithy.protocols#rpcv2Json` client and server support in the new
  `NSmithy.Protocols.RpcV2Json` package, including event streams. It shares a new
  `NSmithy.Protocols.RpcV2` base with `NSmithy.Protocols.RpcV2Cbor`.
- `JsonCodecFactory` options `honorTimestampFormatTrait` and `bigNumbersAsStrings`.
- Operation `@examples` render as `<example>` blocks in generated client XML docs.

### Fixed

- RPC v2 servers reject requests that carry an `X-Amz-Target` or `X-Amzn-Target`
  header, as the specification requires.
- Generated code compiles for `bigInteger` trait values outside the `long` range.
- String literals escape U+2028, U+2029, U+0085, and other control characters.
- The deprecated `smithy.api#Primitive*` prelude shapes are supported.
- Error structure members with a `@default` fall back to the modeled default when
  omitted, instead of failing to compile or throwing `ArgumentNullException`.
- Union examples with no variant no longer crash doc generation.

## [0.12.0]

This release moves the Smithy CLI out of `NSmithy.MSBuild` and makes one effective
`smithy-build.json` the way NSmithy configures every build. `NSmithy.MSBuild` drops
from about 157 MB to about 3 MB; the CLI now comes from the new `NSmithy.SmithyCli`
package or from your own installation, and code generation checks its version.
When upgrading, reference `NSmithy.SmithyCli` or install Smithy CLI 1.73.0 or later,
move `SmithyBaseNamespace`, `SmithyGenerateDependencyInjection`, and
`SmithyGenerateFakes` into `smithy-build.json` as `csharp-codegen` settings, and
remove `service` and NSmithy's plugin artifacts from the `smithy-build.json` of
projects that set `SmithyService`. Templates now use the Smithy CLI on `PATH` unless
you pass `--smithy-cli-package`.

### Changed

- **BREAKING: the Smithy CLI ships as its own package.** `NSmithy.MSBuild` no longer
  bundles the Smithy CLI and its Java runtime, which drops it from about 157 MB to
  about 3 MB. Add `<PackageReference Include="NSmithy.SmithyCli" Version="1.73.0" />`
  to each project that generates code, or once in `Directory.Build.props`. The
  package is versioned by the Smithy CLI it contains, so NSmithy upgrades reuse the
  copy in the NuGet cache. Without it, NSmithy runs `SmithyCliPath` or `smithy` on
  `PATH`, so a CLI from pixi, Nix, or Homebrew works without downloading the
  package. See [Smithy CLI](https://thomaslaich.github.io/smithy-dotnet/reference/smithy-cli/).
- **BREAKING: one effective `smithy-build.json`.** NSmithy now always merges the
  project's own `smithy-build.json` (if any), the referenced contracts, and the
  plugin settings from properties into one build file under `obj/`. Properties say
  what a project builds (`SmithyService`, `SmithyGenerateClient`,
  `SmithyGenerateServer`, `SmithyGenerateDocs`, `SmithyOpenApiProtocol`,
  `SmithyGrpc`); every other plugin setting goes in `smithy-build.json`, and a
  setting given both ways fails the build (`NSMITHYPLUGIN`). `SmithyBaseNamespace`,
  `SmithyGenerateDependencyInjection`, and `SmithyGenerateFakes` are removed: set
  `baseNamespace`, `generateDependencyInjection`, and `generateFakes` on the
  `csharp-codegen` plugin instead. A project that sets `SmithyService` must no
  longer set `service` in its `smithy-build.json`, and NSmithy adds its plugin
  artifacts itself. Maven Central is listed when no repository is.
- **BREAKING: template contracts options renamed.** The server template's
  `--contracts <project>` is now `--contracts-project <project>`, matching the
  client's new option, and the client template's `--contracts maven|nuget` is now
  `--contracts-package maven|nuget`.

### Added

- **Smithy CLI version check.** Code generation fails with `NSMITHYCLIVERSION` when
  `NSmithy.SmithyCli` differs from `SmithyVersion` or a Smithy CLI you provide is
  older than it, and with `NSMITHYCLIMISSING` when no CLI can be run.
  `SmithyCliVersionCheck` (`exact`, `minimum`, or `none`) overrides the default.
- **`dotnet nsmithy smithy`.** Runs the Smithy CLI a project's build uses, with the
  same Maven setup, e.g. `dotnet nsmithy smithy -- validate`.
- **`--contracts-project` client template option.** References a contracts project
  in the same solution, so the client generates its types from it without a
  `smithy-build.json`, as the server template already could.
- **`--smithy-cli-package` template option.** By default the templates use the
  Smithy CLI on `PATH`; with `--smithy-cli-package` they reference
  `NSmithy.SmithyCli` instead.
- **`SmithyUseBundledMavenRepo`.** Set it to `false` to resolve NSmithy's plugins
  and every other Maven dependency from Maven repositories, as the plain Smithy CLI
  does, instead of from the repository bundled in `NSmithy.MSBuild`. See
  [Maven dependencies](https://thomaslaich.github.io/smithy-dotnet/reference/maven-dependencies/).

### Fixed

- **`SmithyCliPath` on a read-only path.** NSmithy no longer runs `chmod` on a
  user-supplied Smithy CLI, which failed for read-only installs such as the Nix
  store.

## [0.11.0]

This release generates a schema class and a shape serializer for every shape, which
makes serialization faster and removes the schema visitor and builder APIs. It also
reports Smithy validation errors as MSBuild errors, describes integer shapes as
OpenAPI integers, and fixes stream ownership and empty awsJson errors. Regenerate
models with the matching codegen version when upgrading, and review the breaking
changes below if you use low-level runtime APIs.

### Changed

- **BREAKING: generated schema classes and shape serializers.** Each structure, union,
  list, and map schema is now a generated class deriving from `StructSchema`,
  `UnionSchema`, `ListSchema`, or `MapSchema`, in its own `Person.Schema.g.cs` file
  beside `Person.g.cs`. Operation schemas live in `GetPerson.Schema.g.cs`. Generated code
  reads and writes each member with one direct call on an `IShapeSerializer` or
  `IShapeDeserializer`. Codecs, the validator, HTTP bindings, and AWS Query forms
  consume values through those interfaces. Regenerate models with the matching codegen
  version when upgrading runtime packages. (#227)
- **BREAKING: removed schema visitors and fluent builders.** Removed `ISchemaVisitor`,
  `PartialSchemaVisitor`, `IMemberVisitor`, `IUnionCaseVisitor`, the typed member
  interfaces (`IMemberSchema`, `ITypedTargetMemberSchema<TValue>`,
  `IBuilderMemberSchema`), `IStructValueSerializer`, `DocumentDeserializer`,
  `Schemas.Structure`, and `Schemas.Union`. A hand-written schema derives from the
  schema base classes; see the hand-written schemas in `NSmithy.Core` for examples.
  Members and union cases are `MemberSchema`. A custom value consumer implements
  `IShapeSerializer`. `ICodecFactory.FromMember` takes the target schema and the
  member's traits. (#227)
- **Typed defaults.** Modeled `@default` values are generated into each builder and
  each serializer, so no codec reads defaults from traits at runtime. XML and protobuf
  reads now fill defaults for absent members, as JSON and CBOR reads already did.
  (#227)
- **Faster serialization and request handling.** The generated code calls the
  serializer directly. Server round trips with request bodies are up to 29% faster
  with up to 36% less allocation, XML serialization is up to 25% faster, protobuf
  serialization up to 11% faster with up to 35% less allocation, CBOR serialization
  allocates up to 31% less, and JSON serialization is about 5% faster. JSON and
  protobuf deserialization and gRPC round trips perform as before. See the benchmark
  results in `benchmarks/results/`. (#227)
- **Less allocation reading client responses.** With a declared `Content-Length`,
  `HttpClientTransport` reads a buffered response into one array of that size
  instead of copying it out of a growing stream. Large list responses allocate
  about 18% less. (#228)
- **Updated build dependencies.** The MSBuild tasks are compiled against MSBuild
  18.0.2, the version in the oldest supported .NET 10 SDK, which removes the
  unsupported target framework warning. Scalar is updated. (#231)

### Fixed

- **Smithy errors in the build output.** When the Smithy CLI fails, each validation
  error is reported as an MSBuild error with its event id and file location, so it
  appears with the terminal logger and in IDE error lists. Other CLI failures report
  the end of the CLI output. (#230)
- **Request stream ownership.** `HttpClientTransport` no longer disposes a request
  stream the caller passed in, so callers can rewind and resend it. The REST server
  disposes a stream returned by a handler once the response body is written. (#229)
- **Empty awsJson errors.** An awsJson error response with an empty body is built
  from the error's schema. It previously threw `MissingMethodException` for
  generated errors with members. (#229)
- **Integer types in generated OpenAPI.** With `SmithyOpenApiProtocol` set, Byte,
  Short, Integer, and Long members are described as OpenAPI `integer`, with `int32`
  and `int64` formats for Integer and Long, instead of an untyped `number`. (#235)

- **Stale generated files.** A shape the model no longer produces, such as a renamed
  shape, no longer leaves its old generated file behind to collide with the new one.
  A Smithy CLI run that succeeds without producing any of the previously generated
  files now fails the build with `NSMITHYGEN`. (#227)

### Packages

All packages are prepared for publication at `0.11.0`. Codegen JARs and NuGet
packages must use the same release version.

## [0.10.1]

Maintenance release with updated runtime and tooling dependencies, refreshed
templates, and clearer documentation and examples.

### Changed

- **Updated runtime and build dependencies.** Refresh CBOR, hashing, Scalar, and
  MSBuild dependencies. The `dotnet-nsmithy` tool now uses the stable
  System.CommandLine API.
- **Updated Alloy traits.** The bundled Maven repository and project templates
  now use `alloy-core` 0.3.40.
- **Clearer guides and examples.** Rework the getting-started and Concepts pages,
  and organize examples by protocol and unary or streaming interaction style.

### Packages

All packages are prepared for publication at `0.10.1`. Codegen JARs and NuGet
packages must use the same release version.

## [0.10.0]

This release adds MCP tools and prompts backed by generated service handlers,
completes the applicable official HTTP protocol conformance suites, and simplifies
the generated C#. It also makes codec construction consistent and removes the
untyped schema API. Applications using low-level runtime APIs should review the
migration notes below.

### Added

- **MCP tools and prompts.** The new `NSmithy.Server.Mcp` package exposes generated
  unary service operations as MCP tools, with typed handlers, strict JSON codecs,
  validation, modeled errors, and Smithy-derived annotations. Service and operation
  `smithy.ai#prompts` traits produce MCP prompts with modeled arguments. The
  restJson1 example includes an MCP stdio mode. (#165, #168, #169)
- **Service catalogs for custom integrations.** Generated service definitions expose
  registered operation handlers and JSON Schema metadata for non-streaming inputs
  and outputs, allowing custom hosts to reuse the same handlers. (#166, #168)

### Fixed

- **Official HTTP protocol conformance gaps.** restJson1, simpleRestJson, and
  rpcv2Cbor now pass every applicable official request and response case on their
  client and server surfaces; restJson1 also passes all applicable malformed-request
  cases. AWS JSON 1.1, AWS Query, EC2 Query, and restXml pass every applicable
  official client request and response case. See [Protocol Status](https://thomaslaich.github.io/smithy-dotnet/protocols/status/)
  for coverage by protocol and surface. (#157, #158, #161, #162)

### Changed

- **BREAKING: consistent codec factories.** Replace the removed static codec entry
  points with `JsonCodecFactory`, `XmlCodecFactory`, `CborCodecFactory`, or
  `ProtoCodecFactory`. For example, construct a JSON codec with
  `JsonCodecFactory.Default.FromSchema(schema)`. Custom factories implement
  `ICodecFactory`, or `IProjectionCodecFactory` when projection support is needed;
  construction options now use `CodecFactoryOptions`. (#159)
- **BREAKING: typed schema APIs.** Removed the untyped/object schema tier, including
  `GetObject`/`SetObject`, object-based collection and enum/union accessors, and
  `Schemas.GetMembers`. Custom schema integrations should use typed schema visitors
  and member APIs, including `PartialSchemaVisitor`, `IBuilderMemberSchema`, and
  `ITypedTargetMemberSchema<TValue>.TypedTarget`. Structure projections now snapshot
  their selected members. Regenerate models with the matching codegen version when
  upgrading runtime packages. (#167)
- **BREAKING: explicit server runtime registration for manual hosting.** Generated
  aggregate handler registration calls `AddSmithyServer()` automatically.
  Applications registering individual operation handlers must call it themselves.
  Direct callers of `SmithyAspNetCoreHost.DispatchAsync` must supply the
  `SmithyServerRuntime` as the first argument. Existing application runtime
  registrations are preserved. (#170)
- **Earlier errors for unsupported HTTP bindings.** Unsupported binding kinds and
  non-integer `@httpResponseCode` members now fail during operation protocol
  construction, before the first request. (#167)
- **More readable generated C#.** Model and framework references use short names
  and collected imports where unambiguous, with `global::` qualification for name
  collisions. (#171)

### Packages

All packages are prepared for publication at `0.10.0`, including the new
`NSmithy.Server.Mcp` package. Codegen JARs and NuGet packages must use the same
release version.

## [0.9.0]

Adds generated fakes, AWS Query and EC2 Query clients, and broader AWS endpoint,
credential, and authentication support.

### Added

- **Fake handlers and clients.** Enable `SmithyGenerateFakes` (or `generateFakes`
  in codegen settings) to generate `Fake{Service}Handler` and `Fake{Service}Client`.
  They match inputs against modeled `@examples`, return canned responses or modeled
  errors, and fall back to deterministic placeholder values. Operation methods are
  virtual; fake client paginators yield a single page. Register fake handlers with
  `Add{Service}Handler<T>()`. (#147, #148, #150)
- **AWS Query and EC2 Query clients.** The new `NSmithy.Protocols.AwsQuery` package
  supports both protocols and passes their applicable official client conformance
  cases. (#155)
- **AWS endpoints and credentials.** `NSmithy.Aws` adds regional endpoint resolution
  across AWS partitions; environment, shared-profile, IAM Identity Center/SSO, and
  IMDSv2 credential providers; a default provider chain; credential caching; and
  SigV4 presigning. (#152, #155)
- **Modeled client behavior.** Generated clients support operation host prefixes,
  per-operation auth overrides, endpoint-provided auth narrowing, modeled HTTP
  version preferences, and a default NSmithy user agent. Host-prefix injection and
  the user agent are configurable through `SmithyClientConfig`. (#152)

### Changed

- **BREAKING: auth scheme interfaces.** Replace `ISmithyAuthScheme.CreateInterceptor`
  with `IdentityResolver` and `Signer`, implementing `ISmithyIdentityResolver` and
  `ISmithySigner` for custom schemes. `SmithyAuthSchemeContext`, `ISmithyAuthHandler`,
  `HeaderAuthInterceptor`, and `QueryParameterAuthInterceptor` are removed.
  `SmithyClientRuntime`'s auth map now contains `ISmithyAuthScheme` values. (#152)
- **BREAKING: protocol HTTP preferences.** Replace `IProtocol.RequiresHttp2` with
  `HttpVersionPreference`, which supports HTTP/1.1, HTTP/2, and HTTP/3 plus downgrade
  policy. Custom protocols using the default continue to use HTTP/1.1. (#152)
- **Lower codec and client overhead.** Reduced processing time and allocations for
  JSON, CBOR, Proto, modeled errors, and client calls without changing the wire
  format. (#143, #146, #149, #151, #154)

## [0.8.1]

### Fixed

- **Generated template projects build correctly.** Fixed the obsolete server mapper
  call, missing `NSmithy.MSBuild` reference in servers created without `--contracts`,
  and obsolete gRPC client constructor arguments. (#142)

## [0.8.0]

Adds server-side model validation and structured errors for malformed requests.

### Added

- **Modeled constraint validation.** Generated servers enforce `@length`, `@range`,
  `@pattern`, `@required`, and enum values before invoking handlers. Clients receive
  typed `NSmithy.Core.Validation.ValidationException` errors containing the member
  path and failed constraint. (#131)
- **Structured request errors.** Malformed values produce 400 `SerializationException`
  responses, unsupported request media types produce 415 `UnsupportedMediaTypeException`,
  and unacceptable response media types produce 406 `NotAcceptableException`.
  Generated restJson1 servers pass all 655 applicable official malformed-request
  cases. (#135)
- **Legacy `@enum` validation.** Servers validate values on string shapes carrying
  the deprecated trait. `@internal` values are accepted but omitted from rejection
  messages. (#131, #135)
- **Model documentation in IntelliSense.** Smithy documentation traits become XML
  comments on generated models, clients, servers, and errors. (#129)

### Changed

- **BREAKING: schema codec APIs.** Runtime schema member access now uses typed
  visitors. Top-level default materialization is aligned across JSON, CBOR, XML,
  and Proto codecs. (#134)
- **BREAKING: server mapper methods.** Use the single service mapper with protocol
  flags instead of protocol-specific methods: `app.MapWeatherServiceRpcV2Cbor()`
  becomes `app.MapWeatherService()`. Mapping conflicting routes is rejected. (#128)
- **BREAKING: REST codec factory argument.** `RestServiceProtocol` now takes
  `Func<WireReadMode, IRestBodyCodecFactory>` as its first constructor argument,
  allowing strict server reads and permissive client reads. (#135)
- **BREAKING: map key schemas.** `Schemas.Map` accepts a key schema, defaulting to
  `Schemas.String`. Replace `IMapSchema.TypedKeyMember` with `IMapSchema.KeyMember`.
  Enum-keyed maps generate `string` keys, while server validation enforces the
  modeled enum values. (#134, #135)
- **BREAKING: legacy enum generation.** String shapes with deprecated `@enum` traits
  no longer generate enum types; they map to `string` and retain server-side value
  validation. (#131)
- **Faster JSON codecs.** Reduced serialization and deserialization time and
  allocations without changing wire output. (#136)
- **Smithy 1.73.0.** Updated the bundled CLI and Smithy dependencies. `NSmithy.MSBuild`
  grows by roughly 20 MB with the bundled JRE 25; custom Java codegen integrations
  must account for the plugin's bytecode target moving from Java 17 to 21. (#139)
- **Clearer model errors.** Unsupported schemas, gRPC stream wrappers, and other
  unsupported constructs produce diagnostics naming the shape and reason. (#124–#127)

### Fixed

- **Defaults on explicit null.** Codecs now apply a member's modeled `@default`
  when its input value is explicitly null. (#136)

## [0.7.0]

Adds event streaming across rpcv2Cbor and restJson1.

### Added

- **`NSmithy.EventStream`.** A standalone library for `vnd.amazon.eventstream`
  message framing. (#94)
- **rpcv2Cbor event streaming.** Supports event-stream operations and their initial
  request and response messages. (#106, #108)
- **restJson1 streaming.** Adds streaming support to the protocol. (#110)

### Changed

- **BREAKING: protocol interfaces.** Client and server interfaces are separate;
  custom protocol implementations own their streaming framing. (#93)
- **BREAKING: streaming operation signatures.** Streaming operations now use
  `Task<TOutput>(TInput)`, with the event stream carried inside the input/output
  structure alongside any initial fields. This applies to gRPC as well. (#93, #108)
- **Bundled codegen dependencies.** `NSmithy.MSBuild` includes the codegen
  dependencies, so clean-machine builds need no locally built codegen JAR. (#105)

### Fixed

- **rpcv2Cbor example.** Corrected the runnable example. (#111)
- **Prerelease templates.** Scaffolded projects reference the actual published
  prerelease version. (#109)

## [0.6.0]

### Added

- **`DebugInterceptor`.** Logs typed input/output, each transport attempt's request
  and response, and body bytes as hex. Enable it in the rpcv2Cbor example client
  with `--debug`. (#100)
- **rpcv2Cbor templates.** `dotnet new` accepts `--protocol rpcv2Cbor`. (#97)
- **Expanded rpcv2Cbor example.** Demonstrates resources, pagination, modeled errors,
  and retries with the Weather service. (#98, #99)

### Fixed

- **Client template setup.** Corrected project setup and stale template references
  in the quick-start flow. (#97)

## [0.5.0]

Adds client observability, pagination, operation timeouts, and more capable retries.

### Added

- **OpenTelemetry instrumentation.** Client operations emit spans and metrics;
  the restJson1 example demonstrates an observability setup. (#86, #90)
- **Generated paginators.** `@paginated` operations expose `IAsyncEnumerable`
  paginator methods on generated clients. (#89)
- **Per-operation endpoint and auth selection.** Resolution runs for each operation
  rather than once per client. (#87)
- **Operation timeout.** `OperationTimeout` covers the entire execution, including
  retries. (#85)

### Changed

- **BREAKING: HTTP body APIs.** `SmithyHttpBody.Empty`, `Bytes`, and `Streaming`
  replace separate buffered/streaming request and response fields. Streaming bodies
  preserve their content length. (#79)
- **BREAKING: retry and interceptor APIs.** Custom retry strategies now return an
  `ISmithyRetrySession` from `Begin()`. `IClientInterceptor.OnAfterExecution` receives
  an additional `Exception?` argument. Direct runtime callers use
  `InvokeAsync(binding, input, ct)`. (#82)
- **Standard retries.** `SmithyStandardRetryStrategy` supports jittered exponential
  backoff, a shared retry quota, and `Retry-After`. Transport failures and modeled
  `@retryable` errors participate in retry classification; interceptors observe
  failures as well as successes. (#82)

### Fixed

- **Release packages build on clean machines.** `NSmithy.MSBuild` now references
  the published codegen version instead of an unpublished `-SNAPSHOT` JAR. (#95)
- **Streaming response cleanup.** The client runtime disposes abandoned streaming
  response bodies. (#84)
- **Client configuration isolation.** Client construction takes a copy of
  caller-supplied configuration. (#83)

## [0.4.0]

Adds AWS JSON, SigV4 authentication, and bidirectional gRPC streaming.

### Added

- **AWS JSON clients.** The new `NSmithy.Protocols.AwsJson` package supports AWS JSON
  services. (#60)
- **AWS authentication.** The new `NSmithy.Aws` package supports SigV4 signing and
  generated auth configuration. An AWS LocalStack example demonstrates usage. (#61)
- **Bidirectional gRPC streams.** Generated clients and ASP.NET Core servers support
  bidirectional event streams, with a `Grpc.Net` interoperability example. (#62)
- **Client interception and retries.** Generated clients use `SmithyClientRuntime`
  with interceptor hooks, auth resolution, and configurable retries. (#65–#67)

### Changed

- **Client middleware removed.** Migrate custom middleware to client interceptors.
  (#69)

## [0.3.0]

Adds native gRPC and clients that can use any protocol declared by a service.

### Added

- **Native gRPC.** New packages `NSmithy.Codecs.Proto` and `NSmithy.Protocols.Grpc`
  support HTTP/2 gRPC calls, modeled errors, and ASP.NET Core server mapping without
  `protoc`, `Grpc.Tools`, or `Grpc.Net.Client`. `Map{Service}Grpc` can coexist with
  REST mappings for services declaring both protocols. (#58)
- **Protocol selection on clients.** A single `{Service}Client` accepts an endpoint,
  `HttpClient`, or invoker, with an optional protocol defaulting to the service's
  primary declared protocol. (#58)
- **Opt-in dependency injection.** Set `SmithyGenerateDependencyInjection=true`
  (or `generateDependencyInjection` in codegen settings) to generate
  `Add{Service}Client(...)`. It configures HTTP/2 when required and only adds the
  `Microsoft.Extensions.Http` dependency when enabled. (#58)

### Changed

- **Protocol construction.** Instantiate protocols, such as `new GrpcProtocol()`,
  instead of using `.Instance`. `IProtocol` now exposes `RequiresHttp2`. (#58)
- **`SmithyClientOptions` removed.** Pass `middleware` and `idempotencyTokenProvider`
  directly to the generated client constructor. (#58)
- **Low-level HTTP APIs.** Request compression and content-MD5 handling move to
  `NSmithy.Http/SmithyRequestModifiers`. Custom operation protocols use
  `RequiresErrorDiscriminator` and `SupportsHttpStatusErrorFallback` for error
  dispatch. (#58)

## [0.2.0]

### Added

- **rpcv2Cbor servers.** Generated ASP.NET Core servers handle CBOR requests,
  responses, and modeled errors at
  `POST /service/{Service}/operation/{Operation}`. (#54)
- **REST server responses.** Generated servers honor `@http(code)`, output header,
  payload, and document bindings, plus modeled-error headers and status codes. (#55)

### Changed

- **Server-only generation by default.** `NSmithy.Server.AspNetCore` sets
  `SmithyGenerateServer=true` and `SmithyGenerateClient=false`. Server projects no
  longer require `NSmithy.Client` or a manual setting to disable client generation.
  (#53)

## [0.1.0]

First tagged release, superseding `0.1.0-preview.*`. Generate typed C# clients,
ASP.NET Core server stubs, and shared models from Smithy during `dotnet build`,
without a separate codegen step or a Java installation.

### Added

- **Project templates.** `NSmithy.Templates` provides `nsmithy-server`,
  `nsmithy-client`, and `nsmithy-contracts` templates.
- **REST clients and servers.** Supports `alloy#simpleRestJson` and
  `aws.protocols#restJson1`.
- **Additional client protocols.** Supports `aws.protocols#restXml` and
  `smithy.protocols#rpcv2Cbor` clients.
- **Experimental gRPC.** Supports `.proto` emission, clients, and ASP.NET Core
  servers for `alloy.proto#grpc`.

### Packages

- **Runtime and build integration:** `NSmithy.Core`, `NSmithy.Http`, `NSmithy.MSBuild`.
- **Client and server:** `NSmithy.Client`, `NSmithy.Server.AspNetCore`,
  `NSmithy.Server.AspNetCore.Docs`.
- **Codecs:** `NSmithy.Codecs.Json`, `NSmithy.Codecs.Cbor`, `NSmithy.Codecs.Xml`.
- **Protocols:** `NSmithy.Protocols.Rest`, `NSmithy.Protocols.RestJson`,
  `NSmithy.Protocols.RestXml`, `NSmithy.Protocols.RpcV2Cbor`.
- **Tooling:** `NSmithy.Templates`, `dotnet-nsmithy`.

[Unreleased]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.24.0...HEAD
[0.24.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.23.0...v0.24.0
[0.23.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.22.0...v0.23.0
[0.22.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.21.0...v0.22.0
[0.21.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.20.1...v0.21.0
[0.20.1]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.20.0...v0.20.1
[0.20.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.19.0...v0.20.0
[0.19.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.18.2...v0.19.0
[0.18.2]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.18.1...v0.18.2
[0.18.1]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.18.0...v0.18.1
[0.18.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.17.0...v0.18.0
[0.17.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.16.0...v0.17.0
[0.16.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.15.1...v0.16.0
[0.15.1]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.15.0...v0.15.1
[0.15.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.14.0...v0.15.0
[0.14.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.13.0...v0.14.0
[0.13.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.12.0...v0.13.0
[0.12.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.11.0...v0.12.0
[0.11.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.10.1...v0.11.0
[0.10.1]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.10.0...v0.10.1
[0.10.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.9.0...v0.10.0
[0.9.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.8.1...v0.9.0
[0.8.1]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.8.0...v0.8.1
[0.8.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.7.0...v0.8.0
[0.7.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.5.0...v0.6.0
[0.5.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/thomaslaich/smithy-dotnet/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/thomaslaich/smithy-dotnet/releases/tag/v0.1.0
