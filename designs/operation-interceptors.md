# Operation Interceptors

Per-operation client concerns, such as AWS flexible checksums, are client
interceptors attached to the operations that need them.

## Requirements

Some client features apply only to operations that carry a trait, and touch the
input, the request, and the response of one call. AWS flexible checksums
(`@httpChecksum`) are the driving case. They:

- run only for the operations with the trait, configured per operation by
  generated code (values from the client config, the operation's members);
- read the typed input (the algorithm and validation-mode members), and default
  those members before serialization;
- add a header and a body checksum before signing, once per call rather than per
  retry attempt;
- replace the response before the protocol reads it: validate a buffered body,
  wrap a streamed body in a validating stream;
- carry a per-call decision from the request side to the response side, through
  `SmithyContext`;
- cost nothing for operations that do not use them.

## Runtime

### Hooks

Besides the observation and request hooks, `IClientInterceptor` has three hooks
that replace a value, each with a default implementation that returns it
unchanged:

```csharp
object? ModifyBeforeSerialization(SmithyContext context, object? input) => input;

ValueTask<SmithyHttpRequest> OnBeforeRetryLoopAsync(
    SmithyContext context, SmithyHttpRequest request, CancellationToken cancellationToken = default)
    => ValueTask.FromResult(request);

ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
    SmithyContext context, SmithyHttpClientResponse response, CancellationToken cancellationToken = default)
    => ValueTask.FromResult(response);
```

- `ModifyBeforeSerialization` runs once per call, after `OnBeforeExecution`, and
  may replace the input. Each hook's result is checked before the next hook runs:
  returning the value it was given is always allowed (including a null input),
  and a replacement must be an instance of the operation's input type. Anything
  else, including a null replacement, throws `InvalidOperationException` naming
  the hook.
  Changing the input is protocol-agnostic, where patching headers after
  serialization only works for header-bound members.
- `OnBeforeRetryLoopAsync` runs once per call, after serialization and before
  the first attempt. Every attempt starts from the request it returns, so a body
  checksum is computed once. The request is as serialized: the URI may still be
  relative, and endpoint headers and User-Agent are added per attempt. It runs
  before the runtime decides whether the body is replayable, so a hook may
  replace the body.
- `OnBeforeDeserializationAsync` runs per attempt, after `OnAfterTransmit` and
  before error classification, and may replace the response. Error
  classification, modeled error deserialization, the retry strategy, and output
  deserialization all see the replacement. A null result throws
  `InvalidOperationException`. A failure ends the call like a deserialization
  failure and is not retried.

The runtime owns a streamed response body until it hands the response to the
protocol. When `OnAfterTransmit`, `OnBeforeDeserializationAsync`,
`IsErrorResponse`, or `DeserializeErrorAsync` throws, or a response hook returns
null, the runtime disposes the streamed body of the latest response. A hook that
replaces a streamed body owns the original and wraps or disposes it.

All invocations go through `SmithyClientRuntime.InvokeAsync`. Streaming and
event-stream operations use the same path as unary ones, so the response hook
covers them; for an event-stream response it sees the raw stream. The runtime's
direct path is taken only when there are no interceptors.

### Interceptors on the operation binding

`SmithyOperationBinding<TInput, TOutput>` takes an optional trailing
`IReadOnlyList<IClientInterceptor>? interceptors` and exposes `Interceptors`
(empty when none). A null element throws. A second constructor, with the six
parameters before `interceptors` all required, keeps client libraries compiled
without interceptors binding to the same entry point.

The effective interceptors of a call are the client's followed by the
binding's. The binding merges them once per client array, in a
`ConditionalWeakTable` keyed by that array, so a call allocates nothing even when
one binding is shared by several runtimes, and the binding keeps no runtime's
interceptors alive.
An operation with no binding interceptors uses the client array as is, and keeps
the direct path when nothing else rules it out.

Binding interceptors also run when a generated client is built on an injected
`SmithyClientRuntime`, where `config.Interceptors` is not used, and users cannot
remove them by editing `config.Interceptors`.

### The operation schema in the context

Every call's `SmithyContext` carries the binding's operation schema under
`SmithyContextKeys.Operation` (`IOperationSchema`) when the binding has one, as
generated bindings do. A client interceptor filters on the operation's traits or
inspects its input members through it, without a schema lookup of its own.

### Order

With client interceptors C and binding interceptors B:

| Stage | Runs | Order |
| --- | --- | --- |
| `OnBeforeExecution` | once | C, B |
| `ModifyBeforeSerialization` | once | C, B |
| `OnBeforeSerialization` | once | C, B |
| serialize | once | |
| `OnBeforeRetryLoopAsync` | once | C, B |
| `OnBeforeSigningAsync` | per attempt | C, B |
| sign | per attempt | |
| `OnBeforeTransmitAsync` | per attempt | C, B |
| transmit | per attempt | |
| `OnAfterTransmit` | per attempt | B, C |
| `OnBeforeDeserializationAsync` | per attempt | B, C |
| classify error, deserialize | | |
| `OnAfterDeserialization` | once | B, C |
| `OnAfterExecution` | once | B, C |

Within a stage, an operation interceptor sees the request after client
interceptors have handled it in that stage, and sees the response before they do
in that stage. Stages run in lifecycle order, so:

- a client `OnBeforeSigningAsync` or `OnBeforeTransmitAsync` sees the request
  before the operation's hook of the same stage changes it. Only a client
  `OnBeforeTransmitAsync` sees signing's result, and no client hook sees the
  final request after an operation's `OnBeforeTransmitAsync`.
- `OnAfterTransmit` runs before any response replacement, so it sees the raw
  response (as `DebugInterceptor` does). A replacement is seen by client
  `OnBeforeDeserializationAsync` hooks, which run after the operation's, and by
  the protocol.

## Code generation

`CSharpIntegration` has two hooks for operation interceptors:

```java
default List<ClientOperationInterceptor> clientOperationInterceptors(
    GenerationContext context, ServiceShape service, OperationShape operation)

default List<ClientConfigProperty> clientConfigProperties(
    GenerationContext context, ServiceShape service)
```

A `ClientOperationInterceptor` describes how to construct one interceptor: its
type, whether it is generic over the operation's input and output types, and
its constructor arguments. An argument is one of:

- `Argument.config(property)`: a client config property, read at construction;
- `Argument.operationSchema()`: the operation's typed
  `OperationSchema<TInput, TOutput>`;
- `Argument.string`, `Argument.bool`, `Argument.integer`: literals.

`ClientGenerator` renders each as `new Type(args)` or
`new Type<TInput, TOutput>(args)`, collects them from all integrations in
integration order, and emits `interceptors: [ ... ]` as the last argument of the
operation's binding in every client constructor. Each is constructed once per
client instance. A binding without interceptors has no `interceptors:`
argument.

`clientConfigProperties` adds properties to `{Service}ClientConfig`, copied by
its copy constructor. A type carrying `SymbolProperties.IS_NULLABLE` is rendered
nullable; otherwise the integration sets a default in
`ClientConfigDefaultsSection`. A name starts with an uppercase letter, which
also rules out C# keywords and the copy constructor's `source` parameter. Code
generation fails when two integrations declare the same name, when a name
clashes with an endpoint parameter's property or a `SmithyClientConfig` member,
or when an interceptor reads a config property no integration declares for the
service.

### Why descriptors rather than C# expressions

An integration describes the construction; it does not write C#. A hook that
returned C# expressions would make the generated constructor's local names
(`config`, `serviceProtocol`, `this.runtime`) part of the integration contract,
and a wrong name, a missing import, or a wrong constructor call would surface
only when the generated C# compiled. Descriptors keep the generator's internals
private, check config references at generation time, and are language-neutral,
so the F# generator can accept the same descriptors.

The cost is a fixed set of argument kinds. An interceptor that needs anything
else reads it from the context or the operation schema at run time. There is
deliberately no raw-expression argument.

The F# generator builds its bindings itself and has its own
`FSharpIntegration`, without an operation interceptor hook. The runtime behavior
applies to F# clients.

## Why the binding scope

smithy-java registers interceptors per client and lets them filter on the
operation. NSmithy supports that through `SmithyContextKeys.Operation`, and has
the binding scope for interceptors an integration installs, because:

- generated code creates a typed instance per operation, configured with config
  values and the operation schema, with no per-call operation lookup;
- binding interceptors run on clients built on an injected runtime;
- users cannot drop them by editing `config.Interceptors`;
- operations without them keep the direct path. Signed AWS calls leave the
  direct path anyway, so this benefits non-AWS integrations.

The cost is a second scope with ordering rules, described above.

## AWS checksums

The AWS integration declares `RequestChecksumCalculation` and
`ResponseChecksumValidation` through `clientConfigProperties`, and returns, for
each operation with `@httpChecksum`:

```java
ClientOperationInterceptor.genericOf(
    AWS_HTTP_CHECKSUM_INTERCEPTOR,
    Argument.operationSchema(),
    Argument.config(REQUEST_CHECKSUM_CALCULATION),
    Argument.config(RESPONSE_CHECKSUM_VALIDATION),
    Argument.string(algorithmMemberName),
    Argument.string(validationModeMemberName))
```

The interceptor resolves the algorithm and validation-mode members from the
operation schema by name once, at construction.

- `ModifyBeforeSerialization` defaults the algorithm and validation-mode
  members on a copy of the input, and stores the per-call decision under a
  private `ContextKey`.
- `OnBeforeRetryLoopAsync` computes the checksum over a buffered body once and
  adds the header, before signing.
- `OnBeforeDeserializationAsync` reads the decision from the context, validates
  a buffered body, or wraps a streamed one in a validating stream.
- DynamoDB's `x-amz-crc32` uses only the response hook.

## Open questions

- **Retrying response-hook failures.** A checksum mismatch on a transient
  corruption could be retried: pass the exception to the retry session's
  `Classify` and let an `ISmithyRetryableError` opt in.
- **Typed hooks.** Hooks take `object?` input and output. A binding interceptor
  is generic in `TInput` and casts, which suffices for generated code. A typed
  `IClientInterceptor<TInput, TOutput>` is possible.
- **Member access.** Interceptors reach input members through the operation
  schema. If that is too slow or awkward, a member-accessor argument kind would
  give them typed accessors.
- **Input replacement and endpoint resolution.** Endpoint resolution, host
  prefix expansion, and auth scheme selection run before the hooks and use the
  original input, so `ModifyBeforeSerialization` must not change members those
  depend on. Running them after the hook would change what `OnBeforeExecution`
  observes.
- **Per-attempt body changes.** A user interceptor that changes the body in
  `OnBeforeSigningAsync` after `OnBeforeRetryLoopAsync` computed a checksum
  invalidates it. An operation interceptor could recompute in its own
  `OnBeforeSigningAsync`, which runs after the client's, at the cost of
  per-attempt work.
- **F#.** F# clients have no codegen hook for operation interceptors.
