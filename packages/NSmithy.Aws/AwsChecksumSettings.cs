namespace NSmithy.Aws;

/// <summary>When a client sends request checksums.</summary>
public enum AwsRequestChecksumCalculation
{
    /// <summary>For every operation that supports a request checksum. The AWS SDKs' default.</summary>
    WhenSupported,

    /// <summary>
    /// Only for operations that require one, or whose input selects a checksum algorithm.
    /// </summary>
    WhenRequired,
}

/// <summary>When a client asks for, and validates, response checksums.</summary>
public enum AwsResponseChecksumValidation
{
    /// <summary>
    /// For every operation that supports response checksums: the client enables the operation's
    /// checksum mode and validates the checksum the response carries. The AWS SDKs' default.
    /// </summary>
    WhenSupported,

    /// <summary>
    /// Only when the input enables the operation's checksum mode. A checksum a response carries
    /// anyway is still validated.
    /// </summary>
    WhenRequired,
}

/// <summary>Resolves the checksum settings the way the AWS SDKs do.</summary>
public static class AwsChecksumSettings
{
    /// <summary>
    /// <c>AWS_REQUEST_CHECKSUM_CALCULATION</c>, else the selected profile's
    /// <c>request_checksum_calculation</c>, else <see cref="AwsRequestChecksumCalculation.WhenSupported"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The setting is neither when_supported nor when_required.</exception>
    public static AwsRequestChecksumCalculation ResolveRequestChecksumCalculation(
        Func<string, string?>? getEnvironmentVariable = null,
        string? configPath = null
    ) =>
        Resolve(
            "AWS_REQUEST_CHECKSUM_CALCULATION",
            "request_checksum_calculation",
            getEnvironmentVariable,
            configPath
        )
            ? AwsRequestChecksumCalculation.WhenSupported
            : AwsRequestChecksumCalculation.WhenRequired;

    /// <summary>
    /// <c>AWS_RESPONSE_CHECKSUM_VALIDATION</c>, else the selected profile's
    /// <c>response_checksum_validation</c>, else <see cref="AwsResponseChecksumValidation.WhenSupported"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The setting is neither when_supported nor when_required.</exception>
    public static AwsResponseChecksumValidation ResolveResponseChecksumValidation(
        Func<string, string?>? getEnvironmentVariable = null,
        string? configPath = null
    ) =>
        Resolve(
            "AWS_RESPONSE_CHECKSUM_VALIDATION",
            "response_checksum_validation",
            getEnvironmentVariable,
            configPath
        )
            ? AwsResponseChecksumValidation.WhenSupported
            : AwsResponseChecksumValidation.WhenRequired;

    /// <summary>Whether the setting is when_supported (true) or when_required (false).</summary>
    private static bool Resolve(
        string variable,
        string key,
        Func<string, string?>? getEnvironmentVariable,
        string? configPath
    )
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
        var source = variable;
        var value = NonEmpty(getEnvironmentVariable(variable));
        if (value is null)
        {
            source = key;
            value = ProfileValue(key, getEnvironmentVariable, configPath);
        }

        if (value is null || value.Equals("when_supported", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.Equals("when_required", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new InvalidOperationException(
            $"{source} is '{value}'; expected when_supported or when_required."
        );
    }

    private static string? ProfileValue(
        string key,
        Func<string, string?> getEnvironmentVariable,
        string? configPath
    )
    {
        try
        {
            var config = AwsSharedConfig.Load(getEnvironmentVariable, configPath: configPath);
            return config.Profile(config.SelectedProfile).TryGetValue(key, out var value)
                ? NonEmpty(value)
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
