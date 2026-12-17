using System.Text.Json.Nodes;

namespace Conformance.Shared;

/// <summary>
/// The <c>scopedConfig</c> of a case whose <c>vendorParams</c> are an
/// <c>aws.protocoltests.config#AwsConfig</c>, as settings of a generated client's configuration.
/// A setting the runner cannot apply fails the case rather than being ignored.
/// </summary>
internal sealed record AwsScopedConfig(
    string? Region,
    bool? ForcePathStyle,
    bool? UseDualStack,
    bool? Accelerate
)
{
    private const string Shape = "aws.protocoltests.config#AwsConfig";

    /// <summary>The settings of a case, or null when it has no AWS vendor params.</summary>
    public static AwsScopedConfig? From(string? vendorParamsShape, JsonObject? vendorParams)
    {
        if (vendorParamsShape != Shape || vendorParams is null)
            return null;

        var config = new AwsScopedConfig(null, null, null, null);
        foreach (var (name, value) in vendorParams)
        {
            if (name != "scopedConfig")
                throw Unsupported(name);
            foreach (var (scope, settings) in Members(value, name))
            {
                if (scope != "client")
                    throw Unsupported($"{name}.{scope}");
                config = config.WithClient(settings, $"{name}.{scope}");
            }
        }
        return config;
    }

    /// <summary>Sets the configuration properties the endpoint rules built-ins generate.</summary>
    public void Apply(object clientConfig)
    {
        Set(clientConfig, nameof(Region), Region);
        Set(clientConfig, nameof(ForcePathStyle), ForcePathStyle);
        Set(clientConfig, nameof(UseDualStack), UseDualStack);
        Set(clientConfig, nameof(Accelerate), Accelerate);
    }

    private AwsScopedConfig WithClient(JsonNode? client, string path)
    {
        var config = this;
        foreach (var (name, value) in Members(client, path))
        {
            config = name switch
            {
                "region" => config with { Region = (string?)value },
                "s3" => config.WithS3(value, $"{path}.s3"),
                _ => throw Unsupported($"{path}.{name}"),
            };
        }
        return config;
    }

    private AwsScopedConfig WithS3(JsonNode? s3, string path)
    {
        var config = this;
        foreach (var (name, value) in Members(s3, path))
        {
            config = name switch
            {
                "addressing_style" => config with
                {
                    ForcePathStyle = (string?)value switch
                    {
                        "path" => true,
                        "virtual" => false,
                        "auto" => null,
                        var style => throw Unsupported($"{path}.{name}: {style}"),
                    },
                },
                "use_dualstack_endpoint" => config with { UseDualStack = (bool?)value },
                "use_accelerate_endpoint" => config with { Accelerate = (bool?)value },
                _ => throw Unsupported($"{path}.{name}"),
            };
        }
        return config;
    }

    private static JsonObject Members(JsonNode? node, string path) =>
        node as JsonObject ?? throw Unsupported(path);

    private static void Set(object clientConfig, string property, object? value)
    {
        if (value is null)
            return;
        var info =
            clientConfig.GetType().GetProperty(property)
            ?? throw new NotSupportedException(
                $"{clientConfig.GetType().Name} has no {property} to apply the case's scopedConfig to."
            );
        info.SetValue(clientConfig, value);
    }

    private static NotSupportedException Unsupported(string setting) =>
        new($"The runner cannot apply the vendorParams setting {setting}.");
}
