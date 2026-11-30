namespace NSmithy.Core;

/// <summary>
/// The base of every generated error type: an error the service's model declares. A client fills
/// in what the response said about it beyond its members.
/// </summary>
public abstract class SmithyModeledException : Exception
{
    protected SmithyModeledException(string? message)
        : base(message) { }

    /// <summary>
    /// The error code the response carried, such as <c>InvalidGreeting</c>, or the custom code an
    /// <c>@awsQueryCompatible</c> service sends for it. Usually the error's name, but not always.
    /// Null on an error that was not read from a response.
    /// </summary>
    public string? ErrorCode { get; set; }

    /// <summary>
    /// Whose fault the response said the error was, when it said so, as the awsQuery
    /// <c>Sender</c> or <c>Receiver</c> types do. Null when the response did not say.
    /// </summary>
    public SmithyErrorFault? ErrorFault { get; set; }
}

/// <summary>Whose fault an error is: the caller's or the service's.</summary>
public enum SmithyErrorFault
{
    /// <summary>The request was at fault (<c>@error("client")</c>, awsQuery's <c>Sender</c>).</summary>
    Client,

    /// <summary>The service was at fault (<c>@error("server")</c>, awsQuery's <c>Receiver</c>).</summary>
    Server,
}
