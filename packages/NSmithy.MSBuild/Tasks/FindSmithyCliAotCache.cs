using Microsoft.Build.Framework;
using MsBuildTask = Microsoft.Build.Utilities.Task;

namespace NSmithy.Contracts;

/// <summary>
/// Finds the AOT cache of the packaged Smithy CLI. Never fails the build: without a usable cache,
/// <see cref="CacheFile"/> is empty.
/// </summary>
public sealed class FindSmithyCliAotCache : MsBuildTask
{
    /// <summary>The launcher of the packaged CLI.</summary>
    [Required]
    public string CliPath { get; set; } = "";

    /// <summary>Holds the caches of this CLI version and platform.</summary>
    [Required]
    public string CacheDirectory { get; set; } = "";

    /// <summary>The verified cache file, if any.</summary>
    [Output]
    public string CacheFile { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            if (new SmithyCliAotCache(CliPath, CacheDirectory).Find() is { } cache)
                CacheFile = cache;
        }
#pragma warning disable CA1031 // The cache only saves time, so no problem with it may fail a build.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Log.LogMessage(MessageImportance.Low, "NSmithy: no Smithy CLI AOT cache: " + e.Message);
        }
        return true;
    }
}
