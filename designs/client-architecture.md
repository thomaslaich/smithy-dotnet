# Client Architecture

Target architecture for generated NSmithy clients and the shared client runtime.

## Goal

Generated clients should expose a natural .NET surface while delegating wire
behavior to protocol implementations and cross-cutting behavior to a shared
client lifecycle. The generated method should describe the modeled operation;
the runtime should own execution.

The desired shape is:

```text
start execution
  -> create execution context
  -> resolve endpoint and select auth scheme
  -> run before-execution interceptors
  -> prepare typed input (interceptors may replace it)
  -> serialize request
  -> run before-retry-loop interceptors (once per call)
  -> resolve auth identity and signer
  -> sign request
  -> transmit attempt
  -> run before-deserialization interceptors (may replace the response)
  -> deserialize response or modeled error
  -> run completion interceptors
  -> return typed output
```

Endpoint resolution and auth scheme selection run before the before-execution
interceptors so every hook observes the effective endpoint in the context.

Retries wrap the attempt portion of the lifecycle. Telemetry observes both the
overall execution and individual attempts.

### Runtime structure

`SmithyClientRuntime` implements the lifecycle in one method, in the order
above: resolve endpoint and auth, serialize, the attempt loop, deserialize. An
attempt prepares the request (endpoint URI and headers, User-Agent), runs the
signing and transmit hooks and the signer, sends it, runs the response hooks,
buffers a unary response and classifies an error response
(`ReadErrorAsync`, then the modeled error or a `SmithyClientException` when no
modeled error matches). The retry strategy classifies a failed attempt.

The runtime takes the direct path when nothing needs a wrapper: no
interceptors, retry strategy, deadline, auth scheme for the operation, dynamic
endpoint resolver, or telemetry listener. The direct path is the same method
with no execution: one attempt without hooks, whose request is prepared as it
is serialized. Everything else hangs off a per-call `ClientExecution` that the
full path creates: the context, the deadline, the operation span, tags and
duration (`OperationTelemetry`), the resolved endpoint and auth scheme, the
retry session, and the current attempt with its span and retry delay.
`AttemptRequest` resolves the request URI against the endpoint and clones a
request that later attempts start from again.

Attempts run inline rather than through a helper or a middleware chain, so the
direct path is one async state machine. When the transport completes
asynchronously, as a real HTTP call does, that state machine is boxed, and the
full path's state stays on `ClientExecution` rather than in the box: the
request hooks hand their result back through the execution so their awaits
share one awaiter. Against a direct path written as its own method, the box is
8 bytes larger and a call a few nanoseconds slower
(`ClientRuntimeAsyncTransportBenchmarks`), the cost of one attempt
implementation.

Response bodies have one owner per operation, `ResponseBodies`, a
single-field struct in the operation's state machine. It records every body the operation receives,
including bodies an `OnBeforeDeserializationAsync` hook replaced, and releases
them once, after `OnAfterExecution`; a retried attempt's body is released once
the retry strategy has classified it. A streaming output takes over its body.
See [streaming.md](streaming.md#buffered-bodies).

## Generated Client Surface

Each generated service has one interface and one concrete client:

```csharp
public interface IWeatherClient : IDisposable
{
    Task<GetForecastOutput> GetForecastAsync(
        GetForecastInput input,
        CancellationToken cancellationToken = default);
}
```

The concrete client has a per-service config type:

```csharp
public sealed class WeatherClientConfig : SmithyClientConfig
{
}
```

`SmithyHttpClientEnvironment` is the client's execution environment. It owns
common construction: endpoint fallback, service protocol binding, auth scheme
resolution, runtime creation, and owned transport cleanup. Its `Create` factory
handles endpoint and supplied-`HttpClient` construction; `FromRuntime` binds the
service to a caller-owned runtime. `ConfigureHttpClient` shares version selection
with generated DI: modeled preferences apply to the default protocol, while an
explicitly selected protocol supplies its own preference. Supplied HTTP clients
keep their settings. `IHttpClientFactory` registration uses the same helper, then
applies the application's `configureClient` callback so explicit settings win.

The environment also binds operations. `Bind(operationSchema, authSchemeIds,
hostPrefix)` returns a `SmithyOperationBinding`: the service id comes from the
service schema the environment was created with, the operation id and protocol
from the operation schema. A generated client has one construction path:

```csharp
public sealed class WeatherClient : IWeatherClient
{
    private readonly SmithyHttpClientEnvironment environment;
    private readonly SmithyOperationBinding<GetForecastInput, GetForecastOutput> GetForecastBinding;

    public WeatherClient(WeatherClientConfig config)
        : this(CreateEnvironment(config, null)) { }

    public WeatherClient(HttpClient httpClient, WeatherClientConfig? config = null)
        : this(CreateEnvironment(config ??= new(), httpClient ?? throw ...)) { }

    public WeatherClient(SmithyClientRuntime runtime, WeatherClientConfig? config = null)
        : this(SmithyHttpClientEnvironment.FromRuntime(..., runtime, config ??= new(), ...)) { }

    private WeatherClient(SmithyHttpClientEnvironment environment)
    {
        this.environment = environment;
        try
        {
            this.GetForecastBinding = environment.Bind(GetForecastSchema.Schema, ["smithy.api#httpBearerAuth"]);
        }
        catch
        {
            environment.Dispose();
            throw;
        }
    }

    public Task<GetForecastOutput> GetForecastAsync(GetForecastInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return environment.Runtime.InvokeAsync(GetForecastBinding, input, cancellationToken);
    }
}
```

The public constructors only create the environment and delegate; the private
constructor binds every operation once, one line per operation, and is the one
place that disposes the environment when binding fails. The client keeps a single
field for its execution environment. A service whose operations carry a nullable
`@idempotencyToken` also passes the config to the private constructor for
`IdempotencyTokenProvider`. The F# client has the same shape: one private
constructor takes the environment and binds operations into an anonymous record.

Operation methods pass the precomputed binding to
`SmithyClientRuntime.InvokeAsync` rather than invoking a handle that wraps the
runtime. The binding stays plain data that hand-written tests and clients
generated by earlier versions build with its public constructor, and the runtime
remains the single invocation entry point. Reading `environment.Runtime` is an
inlined property load: one dependent field load more than a stored runtime field,
which does not show up in the client benchmarks.
The binding constructor, `ServiceProtocol`, and the `Create` overload without
`serviceInterceptors` stay public for client libraries compiled against them.

The public constructors keep transport ownership explicit:

```csharp
new WeatherClient(endpoint, config);      // client owns HttpClient
new WeatherClient(httpClient, config);    // caller owns HttpClient
new WeatherClient(runtime, config);       // caller owns full execution pipeline
```

`Endpoint` lives on config internally. The endpoint convenience constructor is
the common path: it copies the supplied config (shallow — strategy, interceptor,
and auth-scheme instances are shared by reference), sets the endpoint on the
copy, and delegates to the internal config-based construction path. Construction
never mutates a caller's config, so one config instance can safely parameterize
several clients. For static endpoints, the effective endpoint is resolved during
construction and placed into each invocation's `SmithyContext`.

Generated clients implement `IDisposable`. Disposal releases only resources the
client created itself.

## Configuration

`SmithyClientConfig` is the stable home for client knobs:

```csharp
public class SmithyClientConfig
{
    public Uri? Endpoint { get; set; }
    public IProtocol? Protocol { get; set; }
    public IEndpointResolver? EndpointResolver { get; set; }
    public bool DisableHostPrefixInjection { get; set; }
    public string? UserAgent { get; set; }
    public IList<IClientInterceptor> Interceptors { get; }
    public IList<ISmithyAuthScheme> AuthSchemes { get; }
    public ISmithyRetryStrategy? RetryStrategy { get; set; }
    public TimeSpan? OperationTimeout { get; set; }
    public Func<string>? IdempotencyTokenProvider { get; set; }
}
```

Adding a property is version-friendly; adding constructor parameters is not. The
config object also maps cleanly to `IHttpClientFactory` and DI callback patterns.

## Execution Context

Every operation invocation gets a typed context:

```csharp
public sealed class ContextKey<T>(string name);

public sealed class SmithyContext
{
    public T? Get<T>(ContextKey<T> key);
    public void Set<T>(ContextKey<T> key, T value);
}
```

The context carries operation metadata, endpoint resolution state, selected auth
scheme, retry attempt state, telemetry objects, deadlines, and user-defined
values. It avoids untyped string bags while still allowing protocol and runtime
features to compose without adding parameters to every method.

## Interceptors

Interceptors are the primary extension point. They observe and modify named
lifecycle stages:

```csharp
public interface IClientInterceptor
{
    void OnBeforeExecution(SmithyContext context) { }
    object? ModifyBeforeSerialization(SmithyContext context, object? input) => input;
    void OnBeforeSerialization(SmithyContext context, object? input) { }

    ValueTask<SmithyHttpRequest> OnBeforeRetryLoopAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default);

    ValueTask<SmithyHttpRequest> OnBeforeSigningAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default);

    ValueTask<SmithyHttpRequest> OnBeforeTransmitAsync(
        SmithyContext context,
        SmithyHttpRequest request,
        CancellationToken cancellationToken = default);

    void OnAfterTransmit(SmithyContext context, SmithyHttpClientResponse response) { }

    ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
        SmithyContext context,
        SmithyHttpClientResponse response,
        CancellationToken cancellationToken = default);

    void OnAfterDeserialization(SmithyContext context, object? output) { }
    void OnAfterExecution(SmithyContext context, Exception? exception) { }
}
```

Every hook has a default implementation, so an interceptor overrides only the
stages it cares about. The signing and transmit hooks are async so they can do
I/O before the request goes out. The selected auth scheme resolves its identity
and invokes its signer between the user `OnBeforeSigningAsync` and
`OnBeforeTransmitAsync` hooks.

`OnAfterExecution` runs on both success and failure; on failure it receives the
exception that will propagate to the caller (a modeled error, a client
exception, or a transport failure), so logging and metrics interceptors can
observe outcomes. The signing, transmit, after-transmit, and
before-deserialization hooks run once per attempt — each retry is re-signed —
while the remaining hooks run once per execution. Interceptors must be safe for
concurrent calls unless explicitly documented otherwise.

### Replacing input, request, and response

- `ModifyBeforeSerialization` runs once per call, after `OnBeforeExecution`, and
  may replace the typed input. Each hook's result is checked before the next
  hook runs: returning the value it was given is always allowed (including a
  null input), and a replacement must be an instance of the operation's input
  type. Anything else, including a null replacement, throws
  `InvalidOperationException` naming the hook. Changing the input is
  protocol-agnostic, where patching headers after serialization only works for
  header-bound members.
- `OnBeforeRetryLoopAsync` runs once per call, after serialization and before
  the first attempt. Every attempt starts from the request it returns, so work
  such as a body checksum happens once per call. The request is as serialized:
  the URI may still be relative, and endpoint headers and User-Agent are added
  per attempt. It runs before the runtime decides whether the body is
  replayable, so a hook may replace the body.
- `OnBeforeDeserializationAsync` runs per attempt, after `OnAfterTransmit` and
  before error classification, and may replace the response. Error
  classification, modeled error deserialization, the retry strategy, and output
  deserialization all see the replacement. A null result throws
  `InvalidOperationException`. A failure ends the call like a deserialization
  failure and is not retried.

The runtime owns a streamed response body until it hands the response to the
protocol. When `OnAfterTransmit`, `OnBeforeDeserializationAsync`, or
`ReadErrorAsync` throws, or a response hook returns
null, the runtime disposes the streamed body of the latest response once the
operation completes, after `OnAfterExecution`. A hook that
replaces a streamed body owns the original and wraps or disposes it.

Streaming and event-stream operations go through the same path as unary ones,
so the response hook covers them; for an event-stream response it sees the raw
stream.

### Order and operation selection

Interceptors come from `SmithyClientConfig.Interceptors`, followed by the
service's own interceptors, which the generated client adds (see below).
Request-side hooks,
up to and including `OnBeforeTransmitAsync`, run in registration order;
response-side hooks, from `OnAfterTransmit` on, run in reverse. Within a stage,
a later interceptor sees the request after earlier ones changed it, and the
response before they see it.

Every interceptor runs for every operation. Each call's context carries the
operation's schema under `SmithyContextKeys.Operation` (`IOperationSchema`), so
an interceptor that applies to some operations only checks the schema's traits
and returns early for the rest, as interceptors do in smithy-java through
`hook.operation()`. The schema also gives the input's members and their traits,
so an interceptor needs no schema lookup of its own.

A code generation integration adds a service's own interceptors through
`ClientInterceptorsSection`. The generated client constructs them when it is
constructed, from the configuration it was given, so they take the caller's
settings as constructor arguments, and passes them to
`SmithyHttpClientEnvironment.Create` as `serviceInterceptors`. They run after
the configuration's interceptors on the request side and before them on the
response side, so a checksum covers the request a user interceptor produced
and a response is validated before user interceptors see it. A client built on
an injected `SmithyClientRuntime` uses that runtime's interceptors only.
AWS checksums (`AwsHttpChecksumInterceptor`) and DynamoDB's `x-amz-crc32` check
(`AwsResponseCrc32Interceptor`) are added this way.

### Example: AWS checksums

`AwsHttpChecksumInterceptor` applies `aws.protocols#httpChecksum` to the
operations whose schema carries it, and builds a plan per operation schema once:
the trait's settings and the `@httpHeader` or `@httpQuery` binding of its
algorithm and validation-mode members.

- `OnBeforeRetryLoopAsync` reads those members from the serialized request,
  defaults them through the same binding (CRC32, `ENABLED`) as the AWS SDKs do,
  computes the checksum over a buffered body once, and stores whether the call
  validates its response under a private `ContextKey`. Members are read on the
  request because a C# schema has no generic member accessors; a member bound
  to the body is not read.
- `OnBeforeDeserializationAsync` reads that decision and, for a 2xx response,
  validates a buffered body or wraps a streamed one in a validating stream.

`AwsResponseCrc32Interceptor` validates DynamoDB's `x-amz-crc32` with the
response hook alone.

### Open questions

- **Retrying response-hook failures.** A checksum mismatch on a transient
  corruption could be retried: pass the exception to the retry session's
  `Classify` and let an `ISmithyRetryableError` opt in.
- **Typed hooks.** Hooks take `object?` input and output, so an interceptor
  casts to the operation's input type. A typed
  `IClientInterceptor<TInput, TOutput>` is possible.
- **Input replacement and endpoint resolution.** Endpoint resolution, host
  prefix expansion, and auth scheme selection run before the hooks and use the
  original input, so `ModifyBeforeSerialization` must not change members those
  depend on. Running them after the hook would change what `OnBeforeExecution`
  observes.
- **Per-attempt body changes.** An interceptor that changes the body in
  `OnBeforeSigningAsync` invalidates a checksum `OnBeforeRetryLoopAsync`
  computed. The checksum interceptor could recompute in its own
  `OnBeforeSigningAsync`, registered after the others, at the cost of
  per-attempt work.
## Endpoint Resolution

Endpoint resolution can be per operation. The resolver sees the operation's
Smithy identifiers, the statically configured endpoint, and the typed input;
it is async so discovery-style resolvers can do I/O:

```csharp
public interface IEndpointResolver
{
    ValueTask<SmithyEndpoint> ResolveEndpointAsync(
        SmithyEndpointParameters parameters,
        CancellationToken cancellationToken = default);
}

public sealed record SmithyEndpoint(
    Uri Uri,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Headers = null,
    IReadOnlyList<SmithyEndpointAuthScheme>? AuthSchemes = null,
    IReadOnlyDictionary<string, Document>? Properties = null);

public sealed record SmithyEndpointParameters(
    ShapeId ServiceId,
    ShapeId OperationId,
    Uri? ConfiguredEndpoint,
    object? Input);
```

Services with endpoint rules get a generated resolver, described in
[endpoint-rules.md](endpoint-rules.md). Otherwise a static `Config.Endpoint` is
the simplest resolver (`StaticEndpointResolver`) and is used when no resolver is
configured; `Config.EndpointResolver` overrides it for request routing.
Resolution runs once per invocation, before serialization. Resolved endpoint headers are added to every request sent to
that endpoint. Protocols and generated code apply host labels and operation
endpoint traits through the same resolution path when an endpoint depends on
operation metadata or input.

Resolved endpoints may narrow auth schemes: when `SmithyEndpoint.AuthSchemes`
is non-null, only modeled schemes also present there are considered by auth
selection, and each entry's properties reach the selected scheme's signer. That
lets endpoint rules and auth selection compose without protocol-specific
branches in generated clients.

## Auth

Auth has three separable concepts:

- **scheme resolution** chooses the effective modeled auth scheme for the
  operation.
- **identity resolution** obtains credentials or tokens for that scheme.
- **signing** mutates the serialized request before transmit.

Auth schemes are keyed by Smithy auth trait shape id. Per-operation `@auth`
overrides, endpoint-driven auth overrides, and anonymous operations all feed the
same resolver: each operation binding carries the operation's effective modeled
scheme ids (the service default, overridden by `@auth`), the resolved endpoint
may narrow that list, and the runtime selects the first configured scheme per
invocation. Configured schemes expose an identity resolver and signer; selection
is per call. Identity resolution and signing run once per attempt after user
request preparation, so retries are re-signed.

Identity providers own caching and refresh. Signers are stateless or explicitly
thread-safe services that operate on a request plus context.

## Retries

Retries are part of the client lifecycle, not a transport wrapper. A retry
strategy decides whether to retry after modeled errors, response metadata, or
transport failures. The runtime classifies each failed attempt first —
deserializing the modeled error when there is one — and then asks the strategy
for a decision that carries the backoff delay:

```csharp
public interface ISmithyRetryStrategy
{
    ISmithyRetrySession Begin();
}

public interface ISmithyRetrySession
{
    SmithyRetryDecision Classify(SmithyRetryOutcome outcome);
    void RecordSuccess();
}
```

A strategy is long-lived and shared by every execution of its client; it owns
client-wide state such as the retry quota and must be thread-safe. `Begin`
runs once per operation execution and returns that execution's session, which
owns per-execution state (for example, how much quota this execution
acquired). `SmithyRetryOutcome` is a failed attempt: the response (null on
transport failure) plus the exception that will propagate if the attempt is
not retried. The session owns the whole decision — attempt budgeting, failure
classification, and delay — and `RecordSuccess` lets quota-based strategies
refund what the execution's retries consumed. Stateless strategies return
themselves as the session.

The standard strategy uses:

- exponential backoff with full jitter
- a maximum backoff cap
- retry quota shared by the client
- `Retry-After` when present
- retryability from Smithy traits and protocol error classification
- `TimeProvider` for deterministic tests

Request streams are retried only when they can be replayed or when the caller
provides a replay strategy.

## Protocol Boundary

Protocols own wire behavior:

- request serialization
- response and error deserialization
- protocol-specific error discrimination
- event-stream framing
- payload binding
- trailer interpretation

Generated clients should not branch on protocol-specific wire rules. They
select the configured protocol when creating the environment and bind each
operation schema once through `SmithyHttpClientEnvironment.Bind`, which asks the
service-bound protocol for the operation's client protocol and precomputes an
operation binding with the service and operation shape ids, the operation-bound
protocol, auth scheme ids, and host prefix. Generated code never calls
`IServiceProtocol` itself. The operation-bound protocol owns modeled error
deserialization and applies request-mutating traits (`@requestCompression`,
`@httpChecksumRequired`) during serialization — compression is a wire concern,
and its meaning differs by protocol (HTTP `Content-Encoding` vs gRPC
message-level compression). The operation method hot path then passes the
binding and typed input into the runtime.

The client half of a protocol has one error member, `ReadErrorAsync`. It
returns null when the response is not an error by the protocol's rules, else a
`ResponseError` with the modeled exception, if any, and the error code. The
runtime throws the modeled exception, or a `SmithyClientException` carrying the
code, and hands the same exception to the retry strategy. Protocols build the
answer from a `ModeledErrorDeserializer` compiled once per operation, the
counterpart of the server's `ModeledErrorSerializer`; see
[serialization.md](serialization.md#protocol-model).

## Observability

The runtime exposes OpenTelemetry-friendly primitives:

- `ActivitySource` spans for operation execution and retry attempts
- `Meter` counters/histograms for attempts, retries, latency, failures, and
  stream duration
- interceptor hooks for custom logging and diagnostics

Telemetry uses Smithy operation and service identifiers as stable names and
dimensions.

## Pagination

Operations with `@paginated` generate paginator helpers that return
`IAsyncEnumerable<T>`: `{Operation}PagesAsync` yields each response page while
the response carries a continuation token, and, when the trait names an
`items` list member, `{Operation}ItemsAsync` flattens the pages into their
items. In F#, an operation that returns a `Result` pages through `Result`s, and
a modeled error is the last element. Paginators use the normal client lifecycle for each page, so auth,
retries, endpoint resolution, and telemetry behave like any other operation
call.

## Streaming

Event-stream and streaming-blob operations go through the same operation
protocols, runtime, and interceptor model as unary operations. Event streams
surface as `IAsyncEnumerable<TEvent>` members and streaming blobs as `Stream`
members.

See [streaming.md](streaming.md) for the dedicated streaming architecture.
