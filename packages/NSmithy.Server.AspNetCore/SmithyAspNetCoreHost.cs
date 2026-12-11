using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NSmithy.Http;
using NSmithy.Server;

namespace NSmithy.Server.AspNetCore;

/// <summary>
/// Binds ASP.NET Core to the shared <see cref="SmithyServerRuntime"/>. Generated endpoints call one
/// of the <c>Dispatch…</c> methods; this adapter owns the only two host-specific conversions —
/// building a neutral <see cref="SmithyHttpRequest"/> from an <see cref="HttpContext"/> and writing
/// a <see cref="SmithyHttpServerResponse"/> back — and holds the framework dependency. It carries no
/// wire knowledge of any protocol: trailer values come from the response, and the adapter only
/// decides whether the connection can carry trailers.
/// </summary>
public static class SmithyAspNetCoreHost
{
    private const string BufferedRequestBodyItemKey =
        "NSmithy.Server.AspNetCore.BufferedRequestBody";

    /// <summary>Dispatch. Set <paramref name="streamRequestBody"/> for streaming request bodies.</summary>
    public static async Task DispatchAsync<TInput, TOutput>(
        SmithyServerRuntime runtime,
        HttpContext httpContext,
        IServerOperationProtocol<TInput, TOutput> protocol,
        Func<TInput, CancellationToken, Task<TOutput>> handler,
        bool streamRequestBody = false,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(httpContext);
        if (streamRequestBody)
        {
            RelaxRequestBodyRate(httpContext);
        }

        var request = await ToSmithyRequestAsync(httpContext, streamRequestBody, cancellationToken)
            .ConfigureAwait(false);
        var response = await runtime
            .DispatchAsync(protocol, request, handler, cancellationToken)
            .ConfigureAwait(false);
        using (response)
        {
            await WriteAsync(httpContext, response, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Dispatches a request to an operation bound to a protocol. The runtime is the one the
    /// request's services provide, or a default runtime when none is registered; the handler comes
    /// from the request's services.
    /// </summary>
    public static async Task DispatchAsync(
        HttpContext httpContext,
        IServerOperationBinding operation,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(operation);
        var startTimestamp = Stopwatch.GetTimestamp();
        if (operation.StreamsRequestBody)
        {
            RelaxRequestBodyRate(httpContext);
        }

        SmithyHttpRequest request;
        try
        {
            request = await ToSmithyRequestAsync(
                    httpContext,
                    operation.StreamsRequestBody,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            SmithyServerTelemetry.Complete(
                operation.Identity,
                Describe(httpContext, operation),
                startTimestamp,
                exception
            );
            throw;
        }

        await DispatchBuiltRequestAsync(
                httpContext,
                operation,
                request,
                startTimestamp,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    // For callers that already built the request, such as dispatch routing, which reads the
    // request to resolve the operation before it can dispatch. The call is measured from
    // startTimestamp, taken before the request was read, to the response's last byte.
    internal static async Task DispatchBuiltRequestAsync(
        HttpContext httpContext,
        IServerOperationBinding operation,
        SmithyHttpRequest request,
        long startTimestamp,
        CancellationToken cancellationToken
    )
    {
        var activity = Describe(httpContext, operation);
        Exception? error = null;
        try
        {
            var services = httpContext.RequestServices;
            var response = await operation
                .DispatchAsync(
                    services.GetService<SmithyServerRuntime>() ?? SmithyServerRuntime.Default,
                    request,
                    services,
                    cancellationToken
                )
                .ConfigureAwait(false);
            using (response)
            {
                await WriteAsync(httpContext, response, cancellationToken).ConfigureAwait(false);
                error = response.Error;
            }
        }
        catch (Exception exception)
        {
            error = exception;
            throw;
        }
        finally
        {
            SmithyServerTelemetry.Complete(operation.Identity, activity, startTimestamp, error);
        }
    }

    // The request's own span, the one ASP.NET Core records, whatever middleware started inside it.
    private static Activity? Describe(HttpContext httpContext, IServerOperationBinding operation)
    {
        if (
            httpContext.Features.Get<IHttpActivityFeature>()?.Activity
            is not { IsAllDataRequested: true } activity
        )
        {
            return null;
        }

        SmithyServerTelemetry.Describe(activity, operation.Identity);
        return activity;
    }

    internal static Task WriteResponseAsync(
        HttpContext httpContext,
        SmithyHttpServerResponse response,
        CancellationToken cancellationToken
    ) => WriteAsync(httpContext, response, cancellationToken);

    public static bool HasExpectedQueryLiteral(
        HttpContext httpContext,
        string name,
        string? expectedValue
    )
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (!httpContext.Request.Query.TryGetValue(name, out var values))
        {
            return false;
        }

        if (expectedValue is null)
        {
            return true;
        }

        return values.Any(value => string.Equals(value, expectedValue, StringComparison.Ordinal));
    }

    // ---------------- host <-> neutral conversion ----------------

    /// <summary>
    /// Builds a neutral <see cref="SmithyHttpRequest"/> from the host request. Public so custom
    /// endpoints can reuse the adapter's conversion; the generated endpoints call it internally via
    /// the <c>Dispatch…</c> methods. Set <paramref name="streamBody"/> to expose the request body as
    /// a live stream (streaming blob or event-stream input) instead of buffering it. A buffered
    /// body is a pooled buffer that is returned when the request completes.
    /// </summary>
    public static async Task<SmithyHttpRequest> ToSmithyRequestAsync(
        HttpContext httpContext,
        bool streamBody = false,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        // Prefer the raw (still percent-encoded) request target so HTTP-label binding sees the wire
        // form — e.g. a greedy `{label+}` carrying an escaped `%2F` must not be pre-decoded into
        // extra path segments. Fall back to the (decoded) PathBase/Path when RawTarget is absent.
        var rawTarget = httpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        var requestTarget = string.IsNullOrEmpty(rawTarget)
            ? httpContext.Request.PathBase.ToString()
                + httpContext.Request.Path.ToString()
                + httpContext.Request.QueryString.ToString()
            : rawTarget;
        var request = new SmithyHttpRequest(
            HttpMethod.Parse(httpContext.Request.Method),
            requestTarget
        );
        foreach (var (name, values) in httpContext.Request.Headers)
        {
            request.Headers[name] =
                values.Count == 1 ? [values[0] ?? string.Empty] : ToList(values);
        }

        request.ContentType = httpContext.Request.ContentType;
        if (streamBody)
        {
            request.Body = new SmithyHttpBody.Streaming(
                httpContext.Request.Body,
                httpContext.Request.ContentLength
            );
        }
        else
        {
            request.Body = await ReadRequestBodyAsync(httpContext, cancellationToken)
                .ConfigureAwait(false);
        }

        return request;
    }

    private static string[] ToList(StringValues values)
    {
        var list = new string[values.Count];
        for (var index = 0; index < list.Length; index++)
        {
            list[index] = values[index] ?? string.Empty;
        }

        return list;
    }

    private static StringValues ToStringValues(IReadOnlyList<string> values) =>
        values switch
        {
            [var value] => new StringValues(value),
            string[] array => new StringValues(array),
            _ => new StringValues([.. values]),
        };

    private static Task WriteAsync(
        HttpContext httpContext,
        SmithyHttpServerResponse response,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(response);

        httpContext.Response.StatusCode = response.StatusCode;
        // Through the concrete type when it is one: the interface would box its enumerator.
        if (response.Headers is Dictionary<string, IReadOnlyList<string>> headers)
        {
            foreach (var (name, values) in headers)
            {
                httpContext.Response.Headers[name] = ToStringValues(values);
            }
        }
        else
        {
            foreach (var (name, values) in response.Headers)
            {
                httpContext.Response.Headers[name] = ToStringValues(values);
            }
        }

        if (response.ContentLength is { } contentLength)
        {
            httpContext.Response.ContentLength = contentLength;
        }

        // A unary response is one buffered chunk with nothing to follow it: written in one call,
        // and the framework starts and completes the response around it.
        if (response.Trailers is null && response.TryGetSingleChunk(out var content))
        {
            return content.IsEmpty
                ? Task.CompletedTask
                : WriteContentAsync(httpContext, content, cancellationToken);
        }

        return WriteChunksAsync(httpContext, response, cancellationToken);
    }

    private static async Task WriteContentAsync(
        HttpContext httpContext,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await httpContext
                .Response.BodyWriter.WriteAsync(content, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private static async Task WriteChunksAsync(
        HttpContext httpContext,
        SmithyHttpServerResponse response,
        CancellationToken cancellationToken
    )
    {
        var supportsTrailers =
            response.Trailers is not null && httpContext.Response.SupportsTrailers();
        if (response.Trailers is { } upfront && !supportsTrailers)
        {
            // The connection cannot carry trailers (e.g. HTTP/1.1 in tests). Fold the clean-completion
            // trailer set into leading headers so header-dictionary peers still observe them; these
            // must be set before the body is flushed, so a mid-stream failure instead aborts the body.
            foreach (var trailer in upfront(null))
            {
                httpContext.Response.Headers[trailer.Key] = new[] { trailer.Value };
            }
        }

        await httpContext.Response.StartAsync(cancellationToken).ConfigureAwait(false);

        Exception? streamError = null;
        try
        {
            await foreach (
                var chunk in response.Body.WithCancellation(cancellationToken).ConfigureAwait(false)
            )
            {
                await httpContext
                    .Response.Body.WriteAsync(chunk, cancellationToken)
                    .ConfigureAwait(false);
                await httpContext.Response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (supportsTrailers)
        {
            // Reflected into the trailers below; without trailer support the exception propagates
            // and aborts the response so the peer sees a broken stream, not a clean completion.
            streamError = ex;
            response.Error = ex;
        }

        if (supportsTrailers)
        {
            foreach (var trailer in response.Trailers!(streamError))
            {
                httpContext.Response.AppendTrailer(trailer.Key, trailer.Value);
            }
        }

        await httpContext.Response.CompleteAsync().ConfigureAwait(false);
    }

    private static void RelaxRequestBodyRate(HttpContext httpContext)
    {
        var feature = httpContext.Features.Get<IHttpMinRequestBodyDataRateFeature>();
        feature?.MinDataRate = null;
    }

    // The body is read once per request, into a pooled buffer that is returned when the request
    // completes, and cached so a second conversion of the same request sees it too.
    private static async ValueTask<SmithyHttpBody> ReadRequestBodyAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (
            httpContext.Request.ContentLength == 0
            || (
                httpContext.Request.ContentLength is null
                && httpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody
                    == false
            )
        )
        {
            return SmithyHttpBody.Empty;
        }

        if (httpContext.Items.TryGetValue(BufferedRequestBodyItemKey, out var cached))
        {
            return cached as SmithyHttpBody ?? SmithyHttpBody.Empty;
        }

        var buffer = await ReadToEndAsync(
                httpContext.Request.Body,
                httpContext.Request.ContentLength,
                cancellationToken
            )
            .ConfigureAwait(false);
        SmithyHttpBody body;
        if (buffer.WrittenCount == 0)
        {
            buffer.Dispose();
            body = SmithyHttpBody.Empty;
        }
        else
        {
            httpContext.Response.RegisterForDispose(buffer);
            body = new SmithyHttpBody.Bytes(buffer);
        }

        httpContext.Items[BufferedRequestBodyItemKey] = body;
        return body;
    }

    // Reads into a pooled buffer that grows only as bytes arrive. A declared Content-Length only
    // sizes the first buffer, up to a cap: it is the client's claim, and must not make the server
    // allocate before the bytes exist.
    private static async Task<SmithyPooledBuffer> ReadToEndAsync(
        Stream body,
        long? declaredLength,
        CancellationToken cancellationToken
    )
    {
        const int FirstBufferCap = 64 * 1024;
        var buffer = new SmithyPooledBuffer(
            declaredLength is { } length ? (int)Math.Min(length + 1, FirstBufferCap) : 4096
        );
        try
        {
            int read;
            while (
                (
                    read = await body.ReadAsync(buffer.GetMemory(), cancellationToken)
                        .ConfigureAwait(false)
                ) > 0
            )
            {
                buffer.Advance(read);
            }

            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }
}
