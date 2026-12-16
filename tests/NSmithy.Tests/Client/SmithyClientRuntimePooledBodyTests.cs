using System.Net;
using System.Text;
using NSmithy.Client;
using NSmithy.Core;
using NSmithy.Http;

namespace NSmithy.Tests.Client;

/// <summary>
/// A transport's pooled body is returned once the operation is done with it, after its last
/// interceptor hook, on every path.
/// </summary>
public sealed class SmithyClientRuntimePooledBodyTests
{
    public static TheoryData<bool> Paths => new() { false, true };

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task ReturnsTheBufferAfterDeserialization(bool interceptors)
    {
        var (response, buffer) = Pooled(HttpStatusCode.OK, "body");
        var runtime = Runtime(new SequenceTransport(response), interceptors);

        var output = await Operation(runtime, new BodyProtocol()).InvokeAsync("input");

        Assert.Equal("body", output);
        Assert.True(IsReturned(buffer));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task ReturnsTheBufferAfterReadingAModeledError(bool interceptors)
    {
        var (response, buffer) = Pooled(HttpStatusCode.BadRequest, "bad city");
        var runtime = Runtime(new SequenceTransport(response), interceptors);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Operation(runtime, new BodyProtocol()).InvokeAsync("input")
        );

        Assert.Equal("bad city", error.Message);
        Assert.True(IsReturned(buffer));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task ReturnsTheBufferOfAnUnmodeledError(bool interceptors)
    {
        var (response, buffer) = Pooled(HttpStatusCode.InternalServerError, "oops");
        var runtime = Runtime(new SequenceTransport(response), interceptors);

        await Assert.ThrowsAsync<SmithyClientException>(() =>
            Operation(runtime, new BodyProtocol(modelsErrors: false)).InvokeAsync("input")
        );

        Assert.True(IsReturned(buffer));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task ReturnsTheBufferWhenDeserializationFails(bool interceptors)
    {
        var (response, buffer) = Pooled(HttpStatusCode.OK, "body");
        var runtime = Runtime(new SequenceTransport(response), interceptors);

        await Assert.ThrowsAsync<FormatException>(() =>
            Operation(runtime, new BodyProtocol(failOutput: true)).InvokeAsync("input")
        );

        Assert.True(IsReturned(buffer));
    }

    [Fact]
    public async Task ReturnsEachAttemptsBufferOnceTheStrategyHasSeenIt()
    {
        var (failed, failedBuffer) = Pooled(HttpStatusCode.ServiceUnavailable, "busy");
        var (succeeded, succeededBuffer) = Pooled(HttpStatusCode.OK, "body");
        var seen = new List<string>();
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(failed, succeeded),
            retryStrategy: new SmithySimpleRetryStrategy(
                maxAttempts: 2,
                shouldRetry: outcome =>
                {
                    seen.Add(outcome.Response!.ContentText);
                    return true;
                }
            )
        );

        var output = await Operation(runtime, new BodyProtocol(modelsErrors: false))
            .InvokeAsync("input");

        Assert.Equal("body", output);
        Assert.Equal(["busy"], seen);
        Assert.True(IsReturned(failedBuffer));
        Assert.True(IsReturned(succeededBuffer));
    }

    [Fact]
    public async Task ReturnsBothBuffersWhenAnInterceptorReplacesTheBody()
    {
        var (response, original) = Pooled(HttpStatusCode.OK, "original");
        var replacement = Buffer("replacement");
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(response),
            [new ReplacingInterceptor(new SmithyHttpBody.Bytes(replacement))]
        );

        var output = await Operation(runtime, new BodyProtocol()).InvokeAsync("input");

        Assert.Equal("replacement", output);
        Assert.True(IsReturned(original));
        Assert.True(IsReturned(replacement));
    }

    [Fact]
    public async Task ReturnsEveryBufferWhenInterceptorsReplaceTheBodyInTurn()
    {
        var (response, original) = Pooled(HttpStatusCode.OK, "original");
        var middle = Buffer("middle");
        var last = Buffer("last");
        // Response hooks run in reverse order, so the second interceptor replaces first.
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(response),
            [
                new ReplacingInterceptor(new SmithyHttpBody.Bytes(last)),
                new ReplacingInterceptor(new SmithyHttpBody.Bytes(middle)),
            ]
        );

        var output = await Operation(runtime, new BodyProtocol()).InvokeAsync("input");

        Assert.Equal("last", output);
        Assert.True(IsReturned(original));
        Assert.True(IsReturned(middle));
        Assert.True(IsReturned(last));
    }

    [Fact]
    public async Task ReturnsTheBufferWhenAnInterceptorReturnsItFirst()
    {
        var (response, buffer) = Pooled(HttpStatusCode.OK, "body");
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(response),
            [new ReturningInterceptor()]
        );

        await Operation(runtime, new SilentProtocol()).InvokeAsync("input");

        Assert.True(IsReturned(buffer));
    }

    [Fact]
    public async Task ReturnsTheBufferWhenAnInterceptorThrows()
    {
        var (response, buffer) = Pooled(HttpStatusCode.OK, "body");
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(response),
            [new ThrowingInterceptor()]
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Operation(runtime, new BodyProtocol()).InvokeAsync("input")
        );

        Assert.True(IsReturned(buffer));
    }

    [Fact]
    public async Task AnInterceptorReadsTheBodyAfterDeserializationAndExecution()
    {
        var (response, buffer) = Pooled(HttpStatusCode.OK, "body");
        var reader = new ReadingInterceptor(() => IsReturned(buffer));
        var runtime = new SmithyClientRuntime(new SequenceTransport(response), [reader]);

        await Operation(runtime, new BodyProtocol()).InvokeAsync("input");

        Assert.Equal(["after deserialization: body", "after execution: body"], reader.Reads);
        Assert.True(IsReturned(buffer));
    }

    [Fact]
    public async Task AnInterceptorReadsAnErrorBodyAfterExecution()
    {
        var (response, buffer) = Pooled(HttpStatusCode.BadRequest, "bad city");
        var reader = new ReadingInterceptor(() => IsReturned(buffer));
        var runtime = new SmithyClientRuntime(new SequenceTransport(response), [reader]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Operation(runtime, new BodyProtocol()).InvokeAsync("input")
        );

        Assert.Equal(["after execution: bad city"], reader.Reads);
        Assert.True(IsReturned(buffer));
    }

    [Fact]
    public async Task AnInterceptorReadsAReplacedBodyAfterExecution()
    {
        var (response, original) = Pooled(HttpStatusCode.OK, "original");
        var replacement = Buffer("replacement");
        var reader = new ReadingInterceptor(() => IsReturned(original) || IsReturned(replacement));
        // Response hooks run in reverse order: the reader sees the original, then the replacing
        // interceptor replaces it.
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(response),
            [new ReplacingInterceptor(new SmithyHttpBody.Bytes(replacement)), reader]
        );

        var output = await Operation(runtime, new BodyProtocol()).InvokeAsync("input");

        Assert.Equal("replacement", output);
        Assert.Equal(
            ["after deserialization: original", "after execution: original"],
            reader.Reads
        );
        Assert.True(IsReturned(original));
        Assert.True(IsReturned(replacement));
    }

    [Fact]
    public async Task ReturnsARetriedAttemptsBufferBeforeTheNextAttempt()
    {
        var (failed, failedBuffer) = Pooled(HttpStatusCode.ServiceUnavailable, "busy");
        var (succeeded, succeededBuffer) = Pooled(HttpStatusCode.OK, "body");
        var returnedBeforeRetry = false;
        var reader = new ReadingInterceptor(() => IsReturned(succeededBuffer));
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(failed, succeeded)
            {
                OnSend = attempt => returnedBeforeRetry |= attempt == 2 && IsReturned(failedBuffer),
            },
            [reader],
            new SmithySimpleRetryStrategy(maxAttempts: 2, shouldRetry: _ => true)
        );

        var output = await Operation(runtime, new BodyProtocol(modelsErrors: false))
            .InvokeAsync("input");

        Assert.Equal("body", output);
        Assert.True(returnedBeforeRetry);
        Assert.Equal(["after deserialization: body", "after execution: body"], reader.Reads);
        Assert.True(IsReturned(succeededBuffer));
    }

    [Fact]
    public async Task KeepsTheBufferOfTheAttemptTheStrategyGivesUpOn()
    {
        var (first, firstBuffer) = Pooled(HttpStatusCode.ServiceUnavailable, "busy");
        var (last, lastBuffer) = Pooled(HttpStatusCode.ServiceUnavailable, "still busy");
        var reader = new ReadingInterceptor(() => IsReturned(lastBuffer));
        var runtime = new SmithyClientRuntime(
            new SequenceTransport(first, last),
            [reader],
            new SmithySimpleRetryStrategy(maxAttempts: 2, shouldRetry: _ => true)
        );

        await Assert.ThrowsAsync<SmithyClientException>(() =>
            Operation(runtime, new BodyProtocol(modelsErrors: false)).InvokeAsync("input")
        );

        Assert.True(IsReturned(firstBuffer));
        Assert.Equal(["after execution: still busy"], reader.Reads);
        Assert.True(IsReturned(lastBuffer));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task LeavesTheBufferOfAStreamingOutputToTheOutput(bool interceptors)
    {
        var (response, buffer) = Pooled(HttpStatusCode.OK, "body");
        var runtime = Runtime(new SequenceTransport(response), interceptors);

        await Operation(runtime, new BodyProtocol(streamingOutput: true)).InvokeAsync("input");

        Assert.False(IsReturned(buffer));
    }

    private static SmithyClientRuntime Runtime(IHttpTransport transport, bool interceptors) =>
        interceptors
            ? new SmithyClientRuntime(transport, [new PassThroughInterceptor()])
            : new SmithyClientRuntime(transport);

    private static SmithyPooledBuffer Buffer(string text)
    {
        var buffer = new SmithyPooledBuffer();
        var written = Encoding.UTF8.GetBytes(text, buffer.GetSpan(text.Length));
        buffer.Advance(written);
        return buffer;
    }

    private static (SmithyHttpClientResponse, SmithyPooledBuffer) Pooled(
        HttpStatusCode statusCode,
        string body
    )
    {
        var buffer = Buffer(body);
        return (
            new SmithyHttpClientResponse(
                statusCode,
                statusCode.ToString(),
                new SmithyHttpBody.Bytes(buffer),
                EmptyHeaders,
                EmptyHeaders
            ),
            buffer
        );
    }

    private static bool IsReturned(SmithyPooledBuffer buffer)
    {
        try
        {
            _ = buffer.WrittenMemory;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> EmptyHeaders { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    private static ClientOperation<string, string> Operation(
        SmithyClientRuntime runtime,
        IClientOperationProtocol<string, string> protocol
    ) =>
        new(
            runtime,
            ShapeId.Parse("example.weather#Weather"),
            ShapeId.Parse("example.weather#GetForecast"),
            protocol
        );

    private sealed class SequenceTransport(params SmithyHttpClientResponse[] responses)
        : IHttpTransport
    {
        private int attempts;

        // Called with the 1-based attempt number before the response is returned.
        public Action<int>? OnSend { get; init; }

        public Task<SmithyHttpClientResponse> SendAsync(
            SmithyHttpRequest request,
            SmithyHttpClientResponseMode responseMode,
            CancellationToken cancellationToken = default
        )
        {
            OnSend?.Invoke(attempts + 1);
            return Task.FromResult(responses[Math.Min(attempts++, responses.Length - 1)]);
        }
    }

    // Reads the body as text, so a returned buffer shows up as a failed read.
    private sealed class BodyProtocol(
        bool modelsErrors = true,
        bool failOutput = false,
        bool streamingOutput = false
    ) : IClientOperationProtocol<string, string>
    {
        public SmithyHttpRequest SerializeRequest(
            string input,
            CancellationToken cancellationToken = default
        ) => new(HttpMethod.Post, $"/{input}") { ExpectStreamingResponse = streamingOutput };

        public ValueTask<string> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) =>
            failOutput
                ? throw new FormatException("malformed body")
                : ValueTask.FromResult(response.ContentText);

        public ValueTask<ResponseError?> ReadErrorAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) =>
            ValueTask.FromResult(
                ModeledErrorDeserializer.IsHttpError(response)
                    ? new ResponseError(
                        modelsErrors ? new InvalidOperationException(response.ContentText) : null,
                        null
                    )
                    : null
            );
    }

    // Does not read the body, which an interceptor has already returned.
    private sealed class SilentProtocol : IClientOperationProtocol<string, string>
    {
        public SmithyHttpRequest SerializeRequest(
            string input,
            CancellationToken cancellationToken = default
        ) => new(HttpMethod.Post, $"/{input}");

        public ValueTask<string> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult("output");

        public ValueTask<ResponseError?> ReadErrorAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult<ResponseError?>(null);
    }

    private sealed class PassThroughInterceptor : IClientInterceptor;

    private sealed class ReplacingInterceptor(SmithyHttpBody body) : IClientInterceptor
    {
        public ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
            SmithyContext context,
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult(response with { Body = body });
    }

    private sealed class ReturningInterceptor : IClientInterceptor
    {
        public ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
            SmithyContext context,
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            response.Body.ReturnBuffer();
            return ValueTask.FromResult(response);
        }
    }

    // Keeps the response it is given and reads its body in the completion hooks.
    private sealed class ReadingInterceptor(Func<bool> isReturned) : IClientInterceptor
    {
        private SmithyHttpClientResponse? response;

        public List<string> Reads { get; } = [];

        public void OnAfterTransmit(SmithyContext context, SmithyHttpClientResponse response) =>
            this.response = response;

        public void OnAfterDeserialization(SmithyContext context, object? output) =>
            Read("after deserialization");

        public void OnAfterExecution(SmithyContext context, Exception? exception) =>
            Read("after execution");

        private void Read(string stage)
        {
            Assert.False(isReturned(), $"The buffer was returned before {stage}.");
            Reads.Add($"{stage}: {response!.ContentText}");
        }
    }

    private sealed class ThrowingInterceptor : IClientInterceptor
    {
        public ValueTask<SmithyHttpClientResponse> OnBeforeDeserializationAsync(
            SmithyContext context,
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        ) => throw new InvalidOperationException("interceptor failed");
    }
}
