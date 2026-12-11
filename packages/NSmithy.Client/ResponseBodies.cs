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
/// hook replaces a pooled body. It must not be copied. One field holds either the current body or,
/// once a pooled body is replaced, a list whose last element is the current body; the direct path
/// keeps one field in its state machine. Bodies are told apart by reference and by the pooled
/// buffer they own, so two bodies over one buffer return it once.
/// </remarks>
internal struct ResponseBodies
{
    private object? owned;

    /// <summary>
    /// Records the body the operation reads next: an attempt's response body, or a hook's or the
    /// runtime's replacement for the current one.
    /// </summary>
    public void Receive(SmithyHttpBody body)
    {
        switch (owned)
        {
            case null:
                owned = body;
                return;
            case SmithyHttpBody current:
                if (SameBody(current, body))
                {
                    owned = body;
                    return;
                }

                // A replaced stream belongs to the hook that replaced it, or buffering disposed it.
                owned =
                    current is SmithyHttpBody.Bytes
                        ? new List<SmithyHttpBody> { current, body }
                        : body;
                return;
            case List<SmithyHttpBody> bodies:
                var last = bodies.Count - 1;
                if (bodies[last] is not SmithyHttpBody.Bytes)
                {
                    bodies.RemoveAt(last);
                }

                // A hook may hand back a body it replaced earlier.
                for (var i = bodies.Count - 1; i >= 0; i--)
                {
                    if (SameBody(bodies[i], body))
                    {
                        bodies.RemoveAt(i);
                    }
                }

                bodies.Add(body);
                return;
        }
    }

    /// <summary>Gives up the current body, which the runtime is about to buffer and dispose.</summary>
    public void Disown()
    {
        if (owned is List<SmithyHttpBody> bodies)
        {
            bodies.RemoveAt(bodies.Count - 1);
        }
        else
        {
            owned = null;
        }
    }

    /// <summary>
    /// Hands every body to a streaming output, which reads the current one, and so possibly the
    /// ones it replaced, after the operation returns.
    /// </summary>
    public void HandOver() => owned = null;

    /// <summary>Releases every body and forgets them.</summary>
    public ValueTask ReleaseAsync()
    {
        var released = owned;
        owned = null;
        SmithyHttpBody? last;
        if (released is List<SmithyHttpBody> bodies)
        {
            if (bodies.Count == 0)
            {
                return ValueTask.CompletedTask;
            }

            for (var i = 0; i < bodies.Count - 1; i++)
            {
                bodies[i].ReturnBuffer();
            }

            last = bodies[^1];
        }
        else
        {
            last = (SmithyHttpBody?)released;
        }

        if (last is SmithyHttpBody.Streaming streaming)
        {
            return streaming.Content.DisposeAsync();
        }

        last?.ReturnBuffer();
        return ValueTask.CompletedTask;
    }

    private static bool SameBody(SmithyHttpBody left, SmithyHttpBody right) =>
        ReferenceEquals(left, right)
        || (
            left is SmithyHttpBody.Bytes { Owner: { } owner }
            && right is SmithyHttpBody.Bytes { Owner: var other }
            && ReferenceEquals(owner, other)
        );
}
