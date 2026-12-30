using Microsoft.Build.Framework;
using MsBuildTask = Microsoft.Build.Utilities.Task;

namespace NSmithy.Contracts;

/// <summary>
/// Finds the AOT cache of the packaged Smithy CLI. Never fails the build: without a usable cache,
/// <see cref="JvmOption"/> is empty.
/// </summary>
public sealed class FindSmithyCliAotCache : MsBuildTask
{
    /// <summary>The launcher of the packaged CLI.</summary>
    [Required]
    public string CliPath { get; set; } = "";

    /// <summary>Holds the caches of this CLI version and platform.</summary>
    [Required]
    public string CacheDirectory { get; set; } = "";

    /// <summary>The option that makes the CLI use the cache, quoted for SMITHY_OPTS.</summary>
    [Output]
    public string JvmOption { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            if (new SmithyCliAotCache(CliPath, CacheDirectory).Find() is { } cache)
                JvmOption = Quote($"-XX:AOTCache={cache}");
        }
#pragma warning disable CA1031 // The cache only saves time, so no problem with it may fail a build.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Log.LogMessage(MessageImportance.Low, "NSmithy: no Smithy CLI AOT cache: " + e.Message);
        }
        return true;
    }

    // The Unix launcher evaluates SMITHY_OPTS as shell code; the batch file passes it on as it is.
    // No backslash to escape a quote: on Unix, MSBuild turns it into a slash.
    private static string Quote(string option) =>
        OperatingSystem.IsWindows()
            ? $"\"{option}\""
            : $"'{option.Replace("'", "'\"'\"'", StringComparison.Ordinal)}'";
}
