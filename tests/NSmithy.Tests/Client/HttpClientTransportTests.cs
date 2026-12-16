using System.Net;
using NSmithy.Client;
using NSmithy.Http;

namespace NSmithy.Tests.Client;

public sealed class HttpClientTransportTests
{
    [Fact]
    public async Task SendAsyncSendsRequestUriAsProvided()
    {
        using var httpClient = new HttpClient(new Handler());
        var transport = new HttpClientTransport(httpClient);

        await transport.SendAsync(
            new SmithyHttpRequest(
                HttpMethod.Get,
                "https://example.test/base/forecast?units=metric"
            ),
            SmithyHttpClientResponseMode.Buffer
        );
    }

    [Fact]
    public async Task SendAsyncPreservesDotSegmentsInRequestPath()
    {
        using var httpClient = new HttpClient(new DotSegmentHandler());
        var transport = new HttpClientTransport(httpClient);

        await transport.SendAsync(
            new SmithyHttpRequest(HttpMethod.Get, "https://example.test/objects/foo/../key.txt"),
            SmithyHttpClientResponseMode.Buffer
        );
    }

    [Fact]
    public async Task SendAsyncExposesTrailingHeadersThroughTrailerAccessor()
    {
        using var httpClient = new HttpClient(new TrailerHandler());
        var transport = new HttpClientTransport(httpClient);

        var response = await transport.SendAsync(
            new SmithyHttpRequest(
                HttpMethod.Post,
                "https://example.test/example.greeter.Greeter/SayHello"
            ),
            SmithyHttpClientResponseMode.Buffer
        );

        // grpc-status arrives as an HTTP/2 trailer; the transport keeps it out of headers.
        Assert.False(response.Headers.ContainsKey("grpc-status"));
        Assert.Equal("0", response.Trailer?.Invoke("grpc-status"));
    }

    [Theory]
    [InlineData(5L)] // declared length matches the body
    [InlineData(3L)] // body longer than declared
    [InlineData(8L)] // body shorter than declared
    [InlineData(null)] // no declared length
    public async Task SendAsyncBuffersTheWholeBodyWhateverItsDeclaredLength(long? declared)
    {
        using var httpClient = new HttpClient(new BodyHandler("hello"u8.ToArray(), declared));
        var transport = new HttpClientTransport(httpClient);

        var response = await transport.SendAsync(
            new SmithyHttpRequest(HttpMethod.Get, "https://example.test/body"),
            SmithyHttpClientResponseMode.Buffer
        );

        Assert.Equal("hello"u8.ToArray(), response.Content);
    }

    [Fact]
    public async Task SendAsyncReadsTheBodyIntoAPooledBufferThatReturnBufferReturns()
    {
        using var httpClient = new HttpClient(new BodyHandler("hello"u8.ToArray(), 5));
        var transport = new HttpClientTransport(httpClient);

        var response = await transport.SendAsync(
            new SmithyHttpRequest(HttpMethod.Get, "https://example.test/body"),
            SmithyHttpClientResponseMode.Buffer
        );

        var owner = Assert.IsType<SmithyHttpBody.Bytes>(response.Body).Owner;
        Assert.NotNull(owner);
        response.Body.ReturnBuffer();
        Assert.Throws<ObjectDisposedException>(() => owner.WrittenMemory);
    }

    [Theory]
    [InlineData(500_000_000L)] // a HEAD response's length, with no body
    [InlineData(5_000_000_000L)] // longer than any array
    public async Task SendAsyncDoesNotSizeTheBufferFromALengthNoBytesBackUp(long declared)
    {
        using var httpClient = new HttpClient(new BodyHandler([], declared));
        var transport = new HttpClientTransport(httpClient);
        var before = GC.GetTotalAllocatedBytes(precise: true);

        var response = await transport.SendAsync(
            new SmithyHttpRequest(HttpMethod.Head, "https://example.test/body"),
            SmithyHttpClientResponseMode.Buffer
        );

        Assert.Same(SmithyHttpBody.Empty, response.Body);
        Assert.InRange(GC.GetTotalAllocatedBytes(precise: true) - before, 0, 64L * 1024 * 1024);
    }

    private sealed class BodyHandler(byte[] body, long? declaredLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var content = new StreamContent(new MemoryStream(body));
            content.Headers.ContentLength = declaredLength;
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = content }
            );
        }
    }

    [Fact]
    public async Task SendAsyncLeavesTheCallersRequestStreamOpen()
    {
        var handler = new CapturingHandler();
        using var httpClient = new HttpClient(handler);
        var transport = new HttpClientTransport(httpClient);
        using var payload = new MemoryStream("upload"u8.ToArray());

        await transport.SendAsync(
            new SmithyHttpRequest(HttpMethod.Put, "https://example.test/objects/key")
            {
                Body = new SmithyHttpBody.Streaming(payload),
            },
            SmithyHttpClientResponseMode.Buffer
        );

        Assert.Equal("upload"u8.ToArray(), handler.Content);
        Assert.Equal(6, handler.ContentLength);
        Assert.True(payload.CanRead);
        payload.Position = 0;
        Assert.Equal((byte)'u', payload.ReadByte());
    }

    [Fact]
    public async Task SendAsyncResendsTheSameBytesFromTheStartPosition()
    {
        var handler = new ResendingHandler();
        using var httpClient = new HttpClient(handler);
        var transport = new HttpClientTransport(httpClient);
        using var payload = new MemoryStream("--upload"u8.ToArray()) { Position = 2 };

        await transport.SendAsync(
            new SmithyHttpRequest(HttpMethod.Put, "https://example.test/objects/key")
            {
                Body = new SmithyHttpBody.Streaming(payload),
            },
            SmithyHttpClientResponseMode.Buffer
        );

        Assert.Equal(6, handler.ContentLength);
        Assert.Equal("upload"u8.ToArray(), handler.First);
        Assert.Equal("upload"u8.ToArray(), handler.Second);
    }

    // Serializes the request body twice, as a retrying handler does when it resends a request.
    private sealed class ResendingHandler : HttpMessageHandler
    {
        public long? ContentLength { get; private set; }

        public byte[]? First { get; private set; }

        public byte[]? Second { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            ContentLength = request.Content!.Headers.ContentLength;
            First = await SerializeAsync(request.Content, cancellationToken);
            Second = await SerializeAsync(request.Content, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        private static async Task<byte[]> SerializeAsync(
            HttpContent content,
            CancellationToken cancellationToken
        )
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            return buffer.ToArray();
        }
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public byte[]? Content { get; private set; }

        public long? ContentLength { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            ContentLength = request.Content?.Headers.ContentLength;
            Content = request.Content is null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Assert.Equal(
                "https://example.test/base/forecast?units=metric",
                request.RequestUri?.ToString()
            );
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class DotSegmentHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Assert.Equal("/objects/foo/../key.txt", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    [Fact]
    public async Task BufferedTrailerSurvivesResponseDisposal()
    {
        // The transport disposes the underlying HttpResponseMessage before returning a buffered
        // response, so the Trailer accessor must read from an eagerly captured copy — not the live
        // (disposed) message. The handler clears its trailing headers on dispose to make a
        // read-from-disposed-message regression observable: without the eager capture this returns
        // null instead of the trailer value.
        var handler = new DisposeClearingTrailerHandler();
        using var httpClient = new HttpClient(handler);
        var transport = new HttpClientTransport(httpClient);

        var response = await transport.SendAsync(
            new SmithyHttpRequest(
                HttpMethod.Post,
                "https://example.test/example.greeter.Greeter/SayHello"
            ),
            SmithyHttpClientResponseMode.Buffer
        );

        // The transport must have disposed the underlying message (otherwise this test proves
        // nothing), yet the trailer must still read from the eager capture.
        Assert.True(handler.ResponseDisposed);
        Assert.Equal("13", response.Trailer?.Invoke("grpc-status"));
    }

    private sealed class TrailerHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([]),
            };
            response.TrailingHeaders.TryAddWithoutValidation("grpc-status", "0");
            return Task.FromResult(response);
        }
    }

    private sealed class DisposeClearingTrailerHandler : HttpMessageHandler
    {
        public bool ResponseDisposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var response = new DisposeClearingResponse(() => ResponseDisposed = true)
            {
                Content = new ByteArrayContent([]),
            };
            response.TrailingHeaders.TryAddWithoutValidation("grpc-status", "13");
            return Task.FromResult<HttpResponseMessage>(response);
        }

        // Drops its trailing headers on dispose, standing in for an HTTP stack that does not keep
        // trailers readable after the message is disposed.
        private sealed class DisposeClearingResponse(Action onDispose) : HttpResponseMessage
        {
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    TrailingHeaders.Clear();
                    onDispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
