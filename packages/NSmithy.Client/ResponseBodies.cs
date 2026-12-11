using NSmithy.Http;

namespace NSmithy.Client;

/// <summary>
/// Owns the response bodies one operation receives and releases them in one place, after the
/// operation's last interceptor hook: the current body is disposed if it streams or has its pooled
/// buffer returned, and every pooled body an
/// <see cref="IClientInterceptor.OnBeforeDeserializationAsync"/> hook replaced is returned with
/// it, since the current body may read from them. A replaced stream belongs to the hook that
/// replaced it.
/// </summary>
/// <remarks>
/// A mutable struct kept in the operation's async state machine, so it allocates nothing until a
/// hook replaces a pooled body. It must not be copied.
/// </remarks>
internal struct ResponseBodies
{
    private SmithyHttpBody? current;
    private List<SmithyHttpBody>? replaced;

    /// <summary>
    /// Records the body the operation reads next: an attempt's response body, or a hook's or the
    /// runtime's replacement for the current one.
    /// </summary>
    public void Receive(SmithyHttpBody body)
    {
        if (ReferenceEquals(body, current))
        {
            return;
        }

        if (current is SmithyHttpBody.Bytes)
        {
            (replaced ??= []).Add(current);
        }

        // A hook may hand back a body it replaced earlier.
        if (replaced is not null)
        {
            for (var i = replaced.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(replaced[i], body))
                {
                    replaced.RemoveAt(i);
                }
            }
        }

        current = body;
    }

    /// <summary>Gives up the current body, which the runtime is about to buffer and dispose.</summary>
    public void Disown() => current = null;

    /// <summary>
    /// Hands every body to a streaming output, which reads the current one, and so possibly the
    /// ones it replaced, after the operation returns.
    /// </summary>
    public void HandOver()
    {
        current = null;
        replaced = null;
    }

    /// <summary>Releases every body and forgets them.</summary>
    public ValueTask ReleaseAsync()
    {
        if (replaced is not null)
        {
            foreach (var body in replaced)
            {
                body.ReturnBuffer();
            }

            replaced = null;
        }

        var last = current;
        current = null;
        if (last is SmithyHttpBody.Streaming streaming)
        {
            return streaming.Content.DisposeAsync();
        }

        last?.ReturnBuffer();
        return ValueTask.CompletedTask;
    }
}
