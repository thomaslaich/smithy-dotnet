using System.Net;
using System.Text;
using NSmithy.Client;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Tests.Client;

public sealed class SmithyOperationInterceptorTests
{
    private static readonly ContextKey<string> MarkerKey = new("test.marker");

    [Fact]
    public async Task ResponseHookReplacesBufferedResponse()
    {
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "original"));
        var interceptor = new DelegateInterceptor
        {
            BeforeDeserialization = (_, response) => response with { Body = Bytes("replaced") },
        };
        var runtime = new SmithyClientRuntime(transport, [interceptor]);

        var output = await runtime.InvokeAsync(Binding(new BodyProtocol()), "input");

        Assert.Equal("replaced", output);
    }

    [Fact]
    public async Task ResponseHookWrapsStreamedBody()
    {
        var original = new MemoryStream(Encoding.UTF8.GetBytes("streamed"));
        var transport = new SequenceTransport(Streamed(HttpStatusCode.OK, original));
        UppercaseStream? wrapper = null;
        var interceptor = new DelegateInterceptor
        {
            BeforeDeserialization = (_, response) =>
            {
                var streaming = Assert.IsType<SmithyHttpBody.Streaming>(response.Body);
                wrapper = new UppercaseStream(streaming.Content);
                return response with { Body = new SmithyHttpBody.Streaming(wrapper) };
            },
        };
        var runtime = new SmithyClientRuntime(transport);

        var output = await runtime.InvokeAsync(
            Binding(new BodyProtocol(streaming: true), [interceptor]),
            "input"
        );

        Assert.Equal("STREAMED", output);
        Assert.NotNull(wrapper);
    }

    [Fact]
    public async Task ResponseHookRunsPerAttemptAndRetryLoopHookOncePerCall()
    {
        var transport = new SequenceTransport(
            Buffered(HttpStatusCode.ServiceUnavailable, ""),
            Buffered(HttpStatusCode.OK, "ok")
        );
        var retryLoopCalls = 0;
        var responseCalls = 0;
        var interceptor = new DelegateInterceptor
        {
            BeforeRetryLoop = (_, request) =>
            {
                retryLoopCalls++;
                request.Headers["x-once"] = ["1"];
                return request;
            },
            BeforeDeserialization = (_, response) =>
            {
                responseCalls++;
                return response;
            },
        };
        var runtime = new SmithyClientRuntime(
            transport,
            retryStrategy: new SmithySimpleRetryStrategy(maxAttempts: 2)
        );

        var output = await runtime.InvokeAsync(Binding(new BodyProtocol(), [interceptor]), "input");

        Assert.Equal("ok", output);
        Assert.Equal(1, retryLoopCalls);
        Assert.Equal(2, responseCalls);
        Assert.Equal(2, transport.Requests.Count);
        Assert.All(transport.Requests, request => Assert.Equal(["1"], request.Headers["x-once"]));
    }

    [Fact]
    public async Task ResponseHookRunsBeforeErrorClassification()
    {
        var transport = new SequenceTransport(Buffered(HttpStatusCode.InternalServerError, ""));
        var interceptor = new DelegateInterceptor
        {
            BeforeDeserialization = (_, _) => Buffered(HttpStatusCode.OK, "recovered"),
        };
        var runtime = new SmithyClientRuntime(transport);

        var output = await runtime.InvokeAsync(Binding(new BodyProtocol(), [interceptor]), "input");

        Assert.Equal("recovered", output);
    }

    [Fact]
    public async Task ClientAndBindingInterceptorsRunInScopeOrder()
    {
        List<string> calls = [];
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var runtime = new SmithyClientRuntime(transport, [new OrderInterceptor("client", calls)]);

        await runtime.InvokeAsync(
            Binding(new BodyProtocol(), [new OrderInterceptor("binding", calls)]),
            "input"
        );

        Assert.Equal(
            [
                "client:before-execution",
                "binding:before-execution",
                "client:modify-input",
                "binding:modify-input",
                "client:before-serialization",
                "binding:before-serialization",
                "client:before-retry-loop",
                "binding:before-retry-loop",
                "client:before-signing",
                "binding:before-signing",
                "client:before-transmit",
                "binding:before-transmit",
                "binding:after-transmit",
                "client:after-transmit",
                "binding:before-deserialization",
                "client:before-deserialization",
                "binding:after-deserialization",
                "client:after-deserialization",
                "binding:after-execution",
                "client:after-execution",
            ],
            calls
        );
    }

    [Fact]
    public async Task BindingInterceptorRunsOnlyForItsOperation()
    {
        List<string> calls = [];
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var runtime = new SmithyClientRuntime(transport);
        var withInterceptor = Binding(new BodyProtocol(), [new OrderInterceptor("op", calls)]);
        var sibling = new SmithyOperationBinding<string, string>(
            ShapeId.Parse("example.weather#Weather"),
            ShapeId.Parse("example.weather#GetCity"),
            new BodyProtocol()
        );

        await runtime.InvokeAsync(sibling, "input");
        Assert.Empty(calls);

        await runtime.InvokeAsync(withInterceptor, "input");
        Assert.Contains("op:before-execution", calls);
    }

    [Fact]
    public async Task ContextValueFlowsFromRequestToResponseSide()
    {
        string? observed = null;
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var interceptor = new DelegateInterceptor
        {
            BeforeSerialization = (context, _) => context.Set(MarkerKey, "decided"),
            BeforeDeserialization = (context, response) =>
            {
                observed = context.TryGet(MarkerKey, out var value) ? value : null;
                return response;
            },
        };
        var runtime = new SmithyClientRuntime(transport);

        await runtime.InvokeAsync(Binding(new BodyProtocol(), [interceptor]), "input");

        Assert.Equal("decided", observed);
    }

    [Fact]
    public async Task StreamingBodyIsDisposedWhenResponseHookThrows()
    {
        var body = new TrackingStream();
        var transport = new SequenceTransport(Streamed(HttpStatusCode.OK, body));
        var interceptor = new DelegateInterceptor
        {
            BeforeDeserialization = (_, _) => throw new FormatException("checksum mismatch"),
        };
        var runtime = new SmithyClientRuntime(transport);

        await Assert.ThrowsAsync<FormatException>(() =>
            runtime.InvokeAsync(Binding(new BodyProtocol(streaming: true), [interceptor]), "input")
        );

        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task StreamingBodyIsDisposedWhenResponseHookReturnsNull()
    {
        var body = new TrackingStream();
        var transport = new SequenceTransport(Streamed(HttpStatusCode.OK, body));
        var interceptor = new DelegateInterceptor { BeforeDeserialization = (_, _) => null! };
        var runtime = new SmithyClientRuntime(transport);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.InvokeAsync(Binding(new BodyProtocol(streaming: true), [interceptor]), "input")
        );

        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task ModifyBeforeSerializationReplacesInput()
    {
        object? serialized = null;
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var interceptor = new DelegateInterceptor
        {
            ModifyInput = (_, input) => $"{input}-defaulted",
            BeforeSerialization = (_, input) => serialized = input,
        };
        var runtime = new SmithyClientRuntime(transport, [interceptor]);

        await runtime.InvokeAsync(Binding(new BodyProtocol()), "input");

        Assert.Equal("input-defaulted", serialized);
        Assert.Equal("/input-defaulted", Assert.Single(transport.Requests).RequestUri);
    }

    [Fact]
    public async Task ResponseHookFailureIsNotRetried()
    {
        var body = new TrackingStream();
        var transport = new SequenceTransport(
            Streamed(HttpStatusCode.OK, body),
            Buffered(HttpStatusCode.OK, "ok")
        );
        var interceptor = new DelegateInterceptor
        {
            BeforeDeserialization = (_, _) => throw new FormatException("checksum mismatch"),
        };
        var runtime = new SmithyClientRuntime(
            transport,
            retryStrategy: new SmithySimpleRetryStrategy(maxAttempts: 2)
        );

        await Assert.ThrowsAsync<FormatException>(() =>
            runtime.InvokeAsync(Binding(new BodyProtocol(streaming: true), [interceptor]), "input")
        );

        Assert.Single(transport.Requests);
        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task ReplacementStreamIsDisposedWhenErrorDecodingThrows()
    {
        var replacement = new TrackingStream();
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var interceptor = new DelegateInterceptor
        {
            BeforeDeserialization = (_, _) => Streamed(HttpStatusCode.BadRequest, replacement),
        };
        var runtime = new SmithyClientRuntime(transport);

        await Assert.ThrowsAsync<FormatException>(() =>
            runtime.InvokeAsync(
                Binding(new BodyProtocol(throwOnError: true), [interceptor]),
                "input"
            )
        );

        Assert.True(replacement.Disposed);
    }

    [Fact]
    public async Task ModifyBeforeSerializationIsCheckedBeforeTheNextInterceptor()
    {
        object? seenBySecond = null;
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var first = new DelegateInterceptor { ModifyInput = (_, _) => 42 };
        var second = new DelegateInterceptor
        {
            ModifyInput = (_, input) =>
            {
                seenBySecond = input;
                return "fixed";
            },
        };
        var runtime = new SmithyClientRuntime(transport, [first, second]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.InvokeAsync(Binding(new BodyProtocol()), "input")
        );

        Assert.StartsWith(nameof(DelegateInterceptor), error.Message, StringComparison.Ordinal);
        Assert.Null(seenBySecond);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ModifyBeforeSerializationRejectsNullReplacement()
    {
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var interceptor = new DelegateInterceptor { ModifyInput = (_, _) => null };
        var runtime = new SmithyClientRuntime(transport, [interceptor]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.InvokeAsync(Binding(new BodyProtocol()), "input")
        );
    }

    [Fact]
    public async Task ModifyBeforeSerializationKeepsAnUnchangedNullInput()
    {
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var interceptor = new DelegateInterceptor { ModifyInput = (_, input) => input };
        var runtime = new SmithyClientRuntime(transport, [interceptor]);

        await runtime.InvokeAsync(Binding(new BodyProtocol()), null!);

        Assert.Equal("/", Assert.Single(transport.Requests).RequestUri);
    }

    [Fact]
    public async Task ModifyBeforeSerializationRejectsWrongType()
    {
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var interceptor = new DelegateInterceptor { ModifyInput = (_, _) => 42 };
        var runtime = new SmithyClientRuntime(transport);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.InvokeAsync(Binding(new BodyProtocol(), [interceptor]), "input")
        );
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task RetryLoopHookReturningNullThrows()
    {
        var transport = new SequenceTransport(Buffered(HttpStatusCode.OK, "ok"));
        var interceptor = new DelegateInterceptor { BeforeRetryLoop = (_, _) => null! };
        var runtime = new SmithyClientRuntime(transport);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.InvokeAsync(Binding(new BodyProtocol(), [interceptor]), "input")
        );
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public void BindingInterceptorsDefaultToEmptyAndRejectNull()
    {
        Assert.Empty(Binding(new BodyProtocol()).Interceptors);
        Assert.Throws<ArgumentException>(() => Binding(new BodyProtocol(), [null!]));
    }

    [Fact]
    public void BindingMergesOncePerClientArray()
    {
        var binding = Binding(new BodyProtocol(), [new DelegateInterceptor()]);
        IClientInterceptor[] first = [new DelegateInterceptor()];
        IClientInterceptor[] second = [new DelegateInterceptor()];
        var effective = typeof(SmithyOperationBinding<string, string>).GetMethod(
            "EffectiveInterceptors",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
        )!;
        IClientInterceptor[] Effective(IClientInterceptor[] client) =>
            (IClientInterceptor[])effective.Invoke(binding, [client])!;

        var firstMerged = Effective(first);
        var secondMerged = Effective(second);

        Assert.Same(firstMerged, Effective(first));
        Assert.Same(secondMerged, Effective(second));
        Assert.Equal(2, firstMerged.Length);
        Assert.Same(first[0], firstMerged[0]);
    }

    [Fact]
    public void LegacyConstructorWithoutInterceptorsIsKept()
    {
        var constructor = typeof(SmithyOperationBinding<string, string>).GetConstructor([
            typeof(ShapeId),
            typeof(ShapeId),
            typeof(IClientOperationProtocol<string, string>),
            typeof(IReadOnlyList<string>),
            typeof(Func<string, string>),
            typeof(NSmithy.Core.Serde.OperationSchema<string, string>),
        ]);

        Assert.NotNull(constructor);
        var binding =
            (SmithyOperationBinding<string, string>)
                constructor.Invoke([
                    ShapeId.Parse("example.weather#Weather"),
                    ShapeId.Parse("example.weather#GetForecast"),
                    new BodyProtocol(),
                    null,
                    null,
                    null,
                ]);
        Assert.Empty(binding.Interceptors);
    }

    [Fact]
    public async Task BindingSharedByRuntimesRunsEachRuntimesClientInterceptors()
    {
        List<string> calls = [];
        var binding = Binding(new BodyProtocol(), [new OrderInterceptor("op", calls)]);
        var first = new SmithyClientRuntime(
            new SequenceTransport(Buffered(HttpStatusCode.OK, "ok")),
            [new OrderInterceptor("first", calls)]
        );
        var second = new SmithyClientRuntime(
            new SequenceTransport(Buffered(HttpStatusCode.OK, "ok")),
            [new OrderInterceptor("second", calls)]
        );

        await first.InvokeAsync(binding, "input");
        await second.InvokeAsync(binding, "input");
        await first.InvokeAsync(binding, "input");

        Assert.Equal(
            ["first", "op", "second", "op", "first", "op"],
            calls
                .Where(call => call.EndsWith(":before-execution", StringComparison.Ordinal))
                .Select(call => call[..call.IndexOf(':', StringComparison.Ordinal)])
        );
    }

    [Fact]
    public async Task ClientInterceptorReadsTheOperationSchemaFromTheContext()
    {
        var signed = ShapeId.Parse("acme#signedPayload");
        var schema = Schemas.Operation(
            ShapeId.Parse("example.weather#GetForecast"),
            Schemas.String,
            Schemas.String,
            [new Trait(signed)]
        );
        bool? hasTrait = null;
        var interceptor = new DelegateInterceptor
        {
            BeforeSerialization = (context, _) =>
                hasTrait = context.Get(SmithyContextKeys.Operation).HasTrait(signed),
        };
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(Buffered(HttpStatusCode.OK, "ok")),
            [interceptor]
        );
        var binding = new SmithyOperationBinding<string, string>(
            ShapeId.Parse("example.weather#Weather"),
            ShapeId.Parse("example.weather#GetForecast"),
            new BodyProtocol(),
            operation: schema
        );

        await runtime.InvokeAsync(binding, "input");

        Assert.True(hasTrait);
    }

    [Fact]
    public async Task ContextHasNoOperationSchemaWhenTheBindingHasNone()
    {
        bool? found = null;
        var interceptor = new DelegateInterceptor
        {
            BeforeSerialization = (context, _) =>
                found = context.TryGet(SmithyContextKeys.Operation, out IOperationSchema _),
        };
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(Buffered(HttpStatusCode.OK, "ok")),
            [interceptor]
        );

        await runtime.InvokeAsync(Binding(new BodyProtocol()), "input");

        Assert.False(found);
    }

    private static SmithyOperationBinding<string, string> Binding(
        IClientOperationProtocol<string, string> protocol,
        IReadOnlyList<IClientInterceptor>? interceptors = null
    ) =>
        new(
            ShapeId.Parse("example.weather#Weather"),
            ShapeId.Parse("example.weather#GetForecast"),
            protocol,
            interceptors: interceptors
        );

    private static SmithyHttpBody.Bytes Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static SmithyHttpClientResponse Buffered(HttpStatusCode status, string body) =>
        new(status, status.ToString(), Encoding.UTF8.GetBytes(body), EmptyHeaders, EmptyHeaders);

    private static SmithyHttpClientResponse Streamed(HttpStatusCode status, Stream body) =>
        new(
            status,
            status.ToString(),
            new SmithyHttpBody.Streaming(body),
            EmptyHeaders,
            EmptyHeaders
        );

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> EmptyHeaders { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    private sealed class SequenceTransport(params SmithyHttpClientResponse[] responses)
        : IHttpTransport
    {
        public List<SmithyHttpRequest> Requests { get; } = [];

        public Task<SmithyHttpClientResponse> SendAsync(
            SmithyHttpRequest request,
            SmithyHttpClientResponseMode responseMode,
            CancellationToken cancellationToken = default
        )
        {
            var index = Math.Min(Requests.Count, responses.Length - 1);
            Requests.Add(request);
            return Task.FromResult(responses[index]);
        }
    }

    private sealed class DelegateInterceptor : IClientInterceptor
    {
        public Func<SmithyContext, object?, object?>? ModifyInput { get; init; }

        public Action<SmithyContext, object?>? BeforeSerialization { get; init; }

        public Func<
            SmithyContext,
            SmithyHttpRequest,
            SmithyHttpRequest
        >? BeforeRetryLoop { get; init; }

        public Func<
            SmithyContext,
            SmithyHttpClientResponse,
            SmithyHttpClientResponse
        >? BeforeDeserialization { get; init; }

        public object? ModifyBeforeSerialization(SmithyContext context, object? input) =>
            ModifyInput is null ? input : ModifyInput(context, input);

        public void OnBeforeSerialization(SmithyContext context, object? input) =>
            BeforeSerialization?.Invoke(context, input);

        public ValueTask<SmithyHttpRequest> OnBeforeRetryLoopAsync(
            SmithyContext context,
            SmithyHttpRequest request,
            CancellationToken cancellationToken = default
        ) =>
            ValueTask.FromResult(
                BeforeRetryLoop is null ? request : BeforeRetryLoop(context, request)
            );

        public ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
            SmithyContext context,
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) =>
            ValueTask.FromResult(
                BeforeDeserialization is null ? response : BeforeDeserialization(context, response)
            );
    }

    private sealed class OrderInterceptor(string name, List<string> calls) : IClientInterceptor
    {
        public void OnBeforeExecution(SmithyContext context) =>
            calls.Add($"{name}:before-execution");

        public object? ModifyBeforeSerialization(SmithyContext context, object? input)
        {
            calls.Add($"{name}:modify-input");
            return input;
        }

        public void OnBeforeSerialization(SmithyContext context, object? input) =>
            calls.Add($"{name}:before-serialization");

        public ValueTask<SmithyHttpRequest> OnBeforeRetryLoopAsync(
            SmithyContext context,
            SmithyHttpRequest request,
            CancellationToken cancellationToken = default
        )
        {
            calls.Add($"{name}:before-retry-loop");
            return ValueTask.FromResult(request);
        }

        public ValueTask<SmithyHttpRequest> OnBeforeSigningAsync(
            SmithyContext context,
            SmithyHttpRequest request,
            CancellationToken cancellationToken = default
        )
        {
            calls.Add($"{name}:before-signing");
            return ValueTask.FromResult(request);
        }

        public ValueTask<SmithyHttpRequest> OnBeforeTransmitAsync(
            SmithyContext context,
            SmithyHttpRequest request,
            CancellationToken cancellationToken = default
        )
        {
            calls.Add($"{name}:before-transmit");
            return ValueTask.FromResult(request);
        }

        public void OnAfterTransmit(SmithyContext context, SmithyHttpClientResponse response) =>
            calls.Add($"{name}:after-transmit");

        public ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
            SmithyContext context,
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            calls.Add($"{name}:before-deserialization");
            return ValueTask.FromResult(response);
        }

        public void OnAfterDeserialization(SmithyContext context, object? output) =>
            calls.Add($"{name}:after-deserialization");

        public void OnAfterExecution(SmithyContext context, Exception? exception) =>
            calls.Add($"{name}:after-execution");
    }

    // Echoes the input into the request path and reads the body text as the output.
    private sealed class BodyProtocol(bool streaming = false, bool throwOnError = false)
        : IClientOperationProtocol<string, string>
    {
        public SmithyHttpRequest SerializeRequest(
            string input,
            CancellationToken cancellationToken = default
        ) => new(HttpMethod.Post, $"/{input}") { ExpectStreamingResponse = streaming };

        public async ValueTask<string> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            if (response.Body is SmithyHttpBody.Streaming body)
            {
                using var reader = new StreamReader(body.Content);
                return await reader.ReadToEndAsync(cancellationToken);
            }

            return response.ContentText;
        }

        public bool IsErrorResponse(SmithyHttpClientResponse response) =>
            (int)response.StatusCode >= 400;

        public ValueTask<Exception?> DeserializeErrorAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) =>
            throwOnError
                ? throw new FormatException("malformed error")
                : ValueTask.FromResult<Exception?>(null);
    }

    private sealed class UppercaseStream(Stream inner) : MemoryStream(ReadUpper(inner))
    {
        private static byte[] ReadUpper(Stream inner)
        {
            using var reader = new StreamReader(inner);
            return Encoding.UTF8.GetBytes(reader.ReadToEnd().ToUpperInvariant());
        }
    }

    private sealed class TrackingStream : MemoryStream
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
