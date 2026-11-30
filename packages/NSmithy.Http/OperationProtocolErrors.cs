using NSmithy.Core;

namespace NSmithy.Http;

/// <summary>
/// The shared modeled-error resolver protocols compose into their
/// <c>DeserializeErrorAsync</c>. Discrimination rules are explicit parameters — each protocol
/// passes its own discriminator and fallback behavior instead of exposing them as public
/// interface members.
/// </summary>
public static class OperationProtocolErrors
{
    /// <param name="errors">The operation's compiled error deserializers.</param>
    /// <param name="response">The error response.</param>
    /// <param name="errorDiscriminator">Extracts the error type discriminator, or null.</param>
    /// <param name="requiresErrorDiscriminator">
    /// True for rpc-style protocols (rpcv2Cbor, gRPC) whose errors always carry an explicit
    /// discriminator: a response without one carries no modeled error.
    /// </param>
    /// <param name="supportsHttpStatusErrorFallback">
    /// True for REST protocols, which can still resolve an error from the HTTP status code when
    /// the discriminator did not resolve; false for rpc-style protocols where the HTTP status
    /// does not map to an error shape (gRPC always returns HTTP 200).
    /// </param>
    public static Exception? DeserializeModeledError(
        IReadOnlyList<HttpOperationError> errors,
        SmithyHttpClientResponse response,
        Func<SmithyHttpClientResponse, string?> errorDiscriminator,
        bool requiresErrorDiscriminator,
        bool supportsHttpStatusErrorFallback
    )
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(errorDiscriminator);

        if (errors.Count == 0)
        {
            return null;
        }

        var errorType = errorDiscriminator(response);
        if (errorType is null && requiresErrorDiscriminator)
        {
            return null;
        }

        if (errorType is not null)
        {
            var matched = errors.FirstOrDefault(error =>
                string.Equals(errorType, error.Id.Name, StringComparison.Ordinal)
                || string.Equals(errorType, error.Id.ToString(), StringComparison.Ordinal)
            );
            // A response that names an error the operation does not model is not one of its
            // modeled errors, whatever its status code.
            return matched?.Deserialize(response);
        }

        if (supportsHttpStatusErrorFallback)
        {
            var statusMatched = errors.FirstOrDefault(error =>
                error.HttpStatusCode == (int)response.StatusCode
            );
            if (statusMatched is not null)
            {
                return statusMatched.Deserialize(response);
            }
        }

        var fallback = errors[0];
        return supportsHttpStatusErrorFallback && response.Content.Length == 0
            ? null
            : fallback.Deserialize(response);
    }

    /// <summary>
    /// The error name <paramref name="errorDiscriminator"/> reads from <paramref name="response"/>,
    /// without a namespace (<c>ns#Name</c>) or a trailing <c>:</c> suffix. Null when the response
    /// names no error or its body cannot be read.
    /// </summary>
    public static string? ReadErrorName(
        SmithyHttpClientResponse response,
        Func<SmithyHttpClientResponse, string?> errorDiscriminator
    )
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(errorDiscriminator);

        string? errorType;
        try
        {
            errorType = errorDiscriminator(response);
        }
        catch (Exception exception)
            when (exception
                    is FormatException
                        or InvalidOperationException
                        or System.Xml.XmlException
                        or System.Text.Json.JsonException
            )
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(errorType))
        {
            return null;
        }

        var colon = errorType.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            errorType = errorType[..colon];
        }

        var hash = errorType.LastIndexOf('#');
        return hash >= 0 ? errorType[(hash + 1)..] : errorType;
    }

    /// <summary>
    /// The code and fault in an <c>x-amzn-query-error</c> header, such as <c>Customized;Sender</c>,
    /// through which an <c>@awsQueryCompatible</c> service tells a client the code its awsQuery
    /// form used for an error. Null when the response carries no such header.
    /// </summary>
    public static (string Code, SmithyErrorFault? Fault)? ReadQueryError(
        SmithyHttpClientResponse response
    )
    {
        ArgumentNullException.ThrowIfNull(response);
        foreach (var header in response.Headers)
        {
            if (
                !string.Equals(header.Key, "x-amzn-query-error", StringComparison.OrdinalIgnoreCase)
                || header.Value.Count == 0
            )
            {
                continue;
            }

            var value = header.Value[0];
            var semicolon = value.IndexOf(';', StringComparison.Ordinal);
            var code = (semicolon >= 0 ? value[..semicolon] : value).Trim();
            if (code.Length == 0)
            {
                return null;
            }

            return (code, semicolon >= 0 ? QueryFault(value[(semicolon + 1)..].Trim()) : null);
        }

        return null;
    }

    /// <summary>The fault an awsQuery error type names: <c>Sender</c> or <c>Receiver</c>.</summary>
    public static SmithyErrorFault? QueryFault(string? type) =>
        type switch
        {
            "Sender" => SmithyErrorFault.Client,
            "Receiver" => SmithyErrorFault.Server,
            _ => null,
        };
}
