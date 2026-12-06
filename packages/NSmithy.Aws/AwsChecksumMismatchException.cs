namespace NSmithy.Aws;

/// <summary>
/// A response body does not match the checksum the service sent with it: it was corrupted on the
/// way. Thrown by the call for a buffered body, and by the read that reaches the end of a streamed
/// one.
/// </summary>
public sealed class AwsChecksumMismatchException : IOException
{
    public AwsChecksumMismatchException() { }

    public AwsChecksumMismatchException(string message)
        : base(message) { }

    public AwsChecksumMismatchException(string message, Exception innerException)
        : base(message, innerException) { }

    public AwsChecksumMismatchException(string header, string expected, string actual)
        : base(
            $"The response body does not match its checksum: {header} is '{expected}', but the body's is '{actual}'."
        )
    {
        Header = header;
        Expected = expected;
        Actual = actual;
    }

    /// <summary>The header that carried the checksum, such as <c>x-amz-checksum-crc32</c>.</summary>
    public string? Header { get; }

    /// <summary>The checksum the service sent.</summary>
    public string? Expected { get; }

    /// <summary>The checksum of the body that arrived.</summary>
    public string? Actual { get; }
}
