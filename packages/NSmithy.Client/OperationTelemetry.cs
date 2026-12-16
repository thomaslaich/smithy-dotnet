using System.Diagnostics;

namespace NSmithy.Client;

/// <summary>One operation's span, metric tags and duration.</summary>
internal readonly struct OperationTelemetry : IDisposable
{
    private readonly Activity? activity;
    private readonly long startTimestamp;
    private readonly TagList tags;

    // Both strings are constant per operation and materialized with it, so no listener costs a
    // string interpolation or a ShapeId.ToString() per call.
    public OperationTelemetry(string activityName, string service, string method)
    {
        tags = new TagList
        {
            { "rpc.system", "smithy" },
            { "rpc.service", service },
            { "rpc.method", method },
        };
        activity = SmithyClientTelemetry.ActivitySource.StartActivity(
            activityName,
            ActivityKind.Client
        );
        if (activity is not null)
        {
            foreach (var tag in tags)
            {
                activity.SetTag(tag.Key, tag.Value);
            }
        }

        startTimestamp = Stopwatch.GetTimestamp();
    }

    /// <summary>Starts an attempt's span, a child of the operation's, and counts the attempt.</summary>
    public Activity? StartAttempt(int attempt)
    {
        var attemptActivity = SmithyClientTelemetry.ActivitySource.StartActivity(
            "attempt",
            ActivityKind.Internal
        );
        attemptActivity?.SetTag("smithy.attempt", attempt);
        if (SmithyClientTelemetry.Attempts.Enabled)
        {
            SmithyClientTelemetry.Attempts.Add(1, tags);
        }

        return attemptActivity;
    }

    public static void AttemptFailed(Activity? attemptActivity, Exception error)
    {
        attemptActivity?.SetStatus(ActivityStatusCode.Error, error.Message);
        attemptActivity?.SetTag("error.type", error.GetType().FullName);
    }

    /// <summary>Records the outcome and duration; <paramref name="error"/> is null on success.</summary>
    public void Complete(Exception? error)
    {
        if (error is not null)
        {
            activity?.SetStatus(ActivityStatusCode.Error, error.Message);
            activity?.SetTag("error.type", error.GetType().FullName);
            if (SmithyClientTelemetry.Errors.Enabled)
            {
                var errorTags = tags;
                errorTags.Add("error.type", error.GetType().FullName);
                SmithyClientTelemetry.Errors.Add(1, errorTags);
            }
        }

        // Guarded rather than always recorded: with no meter subscribed the instrument discards
        // the measurement anyway, and the guard keeps the elapsed-time computation off the
        // unsubscribed path.
        if (SmithyClientTelemetry.OperationDuration.Enabled)
        {
            SmithyClientTelemetry.OperationDuration.Record(
                Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds,
                tags
            );
        }
    }

    public void Dispose() => activity?.Dispose();
}
