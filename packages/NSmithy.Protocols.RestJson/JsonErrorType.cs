using System.Text.Json;
using NSmithy.Http;

namespace NSmithy.Protocols.RestJson;

/// <summary>Reads the modeled-error discriminator the REST JSON protocols share.</summary>
internal static class JsonErrorType
{
    /// <summary>
    /// The error type from <paramref name="headerName"/>, else from the body's <c>__type</c>
    /// member, else (when <paramref name="readCode"/>) from its <c>code</c> member.
    /// </summary>
    public static string? Read(SmithyHttpClientResponse response, string headerName, bool readCode)
    {
        ArgumentNullException.ThrowIfNull(response);

        var headerValue =
            ModeledErrorDeserializer.TryGetFirstHeaderValue(response.Headers, headerName)
            ?? ModeledErrorDeserializer.TryGetFirstHeaderValue(response.ContentHeaders, headerName);
        if (!string.IsNullOrWhiteSpace(headerValue))
        {
            return ModeledErrorDeserializer.NormalizeErrorType(headerValue);
        }

        if (response.Content.Length == 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(response.Content);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (
                document.RootElement.TryGetProperty("__type", out var dunderType)
                && dunderType.ValueKind == JsonValueKind.String
            )
            {
                return ModeledErrorDeserializer.NormalizeErrorType(dunderType.GetString());
            }

            if (
                readCode
                && document.RootElement.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String
            )
            {
                return ModeledErrorDeserializer.NormalizeErrorType(code.GetString());
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }
}
