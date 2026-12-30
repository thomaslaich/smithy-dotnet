using Microsoft.Build.Framework;
using MsBuildTask = Microsoft.Build.Utilities.Task;

namespace NSmithy.Contracts;

/// <summary>
/// Records the AOT cache of the packaged Smithy CLI, unless another build is doing so. Never fails
/// the build, and only writes to the log at low importance.
/// </summary>
public sealed class RecordSmithyCliAotCache : MsBuildTask, ICancelableTask, IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();

    /// <summary>The launcher of the packaged CLI.</summary>
    [Required]
    public string CliPath { get; set; } = "";

    /// <summary>Holds the caches of this CLI version and platform.</summary>
    [Required]
    public string CacheDirectory { get; set; } = "";

    /// <summary>The build file <c>smithy validate</c> runs with while recording.</summary>
    [Required]
    public string BuildFile { get; set; } = "";

    /// <summary>Directory the CLI runs in.</summary>
    [Required]
    public string WorkingDirectory { get; set; } = "";

    /// <summary>The CLI's environment, as NAME=value.</summary>
    public string[] EnvironmentVariables { get; set; } = [];

    public override bool Execute()
    {
        try
        {
            var result = new SmithyCliAotCache(CliPath, CacheDirectory).Record(
                BuildFile,
                WorkingDirectory,
                EnvironmentVariables,
                _cancellation.Token
            );
            Log.LogMessage(MessageImportance.Low, "NSmithy: Smithy CLI AOT cache: " + result);
        }
#pragma warning disable CA1031 // The cache only saves time, so no problem with it may fail a build.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Log.LogMessage(MessageImportance.Low, "NSmithy: no Smithy CLI AOT cache: " + e.Message);
        }
        return true;
    }

    public void Cancel() => _cancellation.Cancel();

    public void Dispose() => _cancellation.Dispose();
}
