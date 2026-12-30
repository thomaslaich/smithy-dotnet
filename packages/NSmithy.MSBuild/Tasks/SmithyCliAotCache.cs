using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NSmithy.Contracts;

/// <summary>
/// The Java ahead-of-time class cache of the packaged Smithy CLI, which makes its JVM start faster.
/// <para>
/// The JVM silently ignores a cache recorded with other JARs (it compares sizes and modification
/// times) and a truncated one, but crashes on one that is damaged inside. So the file name,
/// <c>{fingerprint}-{hash}.aot</c>, says which JARs the cache belongs to and what it contains, and a
/// cache that does not match both is not used but replaced.
/// </para>
/// </summary>
internal sealed class SmithyCliAotCache
{
    private const string MainClass = "software.amazon.smithy.cli.SmithyCli";
    private static readonly TimeSpan RecordingTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromDays(1);

    private readonly string _directory;
    private readonly string _java;
    private readonly string _lib;
    private readonly string _fingerprint;

    /// <param name="cliPath">The launcher, <c>bin/smithy</c> or <c>bin/smithy.bat</c>.</param>
    /// <param name="directory">Holds the caches of one CLI version and platform.</param>
    public SmithyCliAotCache(string cliPath, string directory)
    {
        _directory = Path.GetFullPath(directory);
        var bin = Path.GetDirectoryName(Path.GetFullPath(cliPath))!;
        _java = Path.Combine(bin, OperatingSystem.IsWindows() ? "java.exe" : "java");
        _lib = Path.Combine(Path.GetDirectoryName(bin)!, "lib");
        _fingerprint = Fingerprint(_lib, bin);
    }

    private string FailureMarker => Path.Combine(_directory, $"{_fingerprint}.failed");

    /// <summary>The usable cache, or null.</summary>
    public string? Find()
    {
        // The JVM rejects path lists before it can fall back to starting without the cache.
        if (
            _directory.Contains(Path.PathSeparator, StringComparison.Ordinal)
            || !Directory.Exists(_directory)
        )
            return null;
        foreach (var file in Directory.EnumerateFiles(_directory, $"{_fingerprint}-*.aot"))
        {
            try
            {
                if (Path.GetFileName(file) == FileName(file))
                    return file;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // An unreadable cache must not block its replacement under the recording lock.
            }
        }
        return null;
    }

    /// <summary>
    /// Records a cache while running <c>smithy validate</c>, which loads nearly the same classes as
    /// <c>smithy build</c> but runs no plugins. Not done in the build's own CLI run: the launcher
    /// always passes -XX:AOTCache, which the JVM does not accept together with -XX:AOTCacheOutput,
    /// and recording writes to the output. Returns what happened, for the build log.
    /// </summary>
    public string Record(
        string buildFile,
        string workingDirectory,
        IReadOnlyCollection<string> environment,
        CancellationToken cancellationToken
    )
    {
        if (_directory.Contains(Path.PathSeparator, StringComparison.Ordinal))
            return "the JVM cannot use a cache path containing a path separator";
        Directory.CreateDirectory(_directory);
        FileStream recording;
        try
        {
            // The operating system releases the lock when the process ends, however it ends.
            recording = new FileStream(
                Path.Combine(_directory, "recording.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
        }
        catch (IOException)
        {
            return "another build is recording it";
        }

        using (recording)
        {
            if (Find() is not null)
                return "another build recorded it";
            if (
                File.Exists(FailureMarker)
                && DateTime.UtcNow - File.GetLastWriteTimeUtc(FailureMarker) < RetryAfter
            )
                return "recording it failed less than a day ago";

            // Only a recording that was killed leaves its directory behind.
            foreach (var leftover in Directory.EnumerateDirectories(_directory, "tmp-*"))
                Directory.Delete(leftover, recursive: true);

            // In the same directory, so that the finished file can be moved into place.
            var temporary = Path.Combine(_directory, $"tmp-{Guid.NewGuid():N}");
            Directory.CreateDirectory(temporary);
            try
            {
                var file = Path.Combine(temporary, "smithy.aot");
                var (exitCode, output) = RunJava(
                    [$"-XX:AOTCacheOutput={file}"],
                    // SmithyExtraArgs is left out: `validate` does not know all options of `build`.
                    [
                        "validate",
                        "--allow-unknown-traits",
                        "--config",
                        buildFile,
                        "--output",
                        Path.Combine(temporary, "output"),
                    ],
                    workingDirectory,
                    environment,
                    cancellationToken
                );
                if (exitCode == 0 && File.Exists(file))
                {
                    // The JVM starts without a cache it rejects, but logs an error.
                    (exitCode, output) = RunJava(
                        [$"-XX:AOTCache={file}"],
                        ["--version"],
                        workingDirectory,
                        environment,
                        cancellationToken
                    );
                    if (exitCode == 0 && !output.Contains("[error", StringComparison.Ordinal))
                    {
                        Publish(file);
                        return "recorded it";
                    }
                }
                File.WriteAllText(FailureMarker, output);
                return $"recording it failed, see {FailureMarker}";
            }
            finally
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
    }

    private void Publish(string file)
    {
        var name = FileName(file);
        File.Move(file, Path.Combine(_directory, name), overwrite: true);
        foreach (
            var old in Directory
                .EnumerateFiles(_directory)
                .Where(old => Path.GetExtension(old) is ".aot" or ".failed")
                .Where(old => Path.GetFileName(old) != name)
        )
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Windows does not delete a file that a running CLI has mapped.
            }
        }
    }

    private (int ExitCode, string Output) RunJava(
        string[] options,
        string[] arguments,
        string workingDirectory,
        IEnumerable<string> environment,
        CancellationToken cancellationToken
    )
    {
        var start = new ProcessStartInfo(_java)
        {
            ArgumentList = { "-XX:-UsePerfData" },
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var option in options)
            start.ArgumentList.Add(option);
        start.ArgumentList.Add("-classpath");
        start.ArgumentList.Add(Path.Combine(_lib, "*"));
        start.ArgumentList.Add(MainClass);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        foreach (var variable in environment)
        {
            var separator = variable.IndexOf('=', StringComparison.Ordinal);
            if (separator > 0)
                start.Environment[variable[..separator]] = variable[(separator + 1)..];
        }
        // JVM options meant for the CLI's real runs could conflict with recording.
        start.Environment.Remove("JAVA_TOOL_OPTIONS");
        start.Environment.Remove("JDK_JAVA_OPTIONS");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RecordingTimeout);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            cancellationToken.ThrowIfCancellationRequested();
            return (-1, $"Timed out after {RecordingTimeout.TotalSeconds} seconds.");
        }
        return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
    }

    private string FileName(string file)
    {
        using var stream = File.OpenRead(file);
        return $"{_fingerprint}-{Shorten(SHA256.HashData(stream))}.aot";
    }

    // In the order the directory lists the files, which is also the order of the JVM's classpath.
    private static string Fingerprint(string lib, string bin)
    {
        var files = new StringBuilder();
        var server = new DirectoryInfo(
            Path.Combine(OperatingSystem.IsWindows() ? bin : lib, "server")
        );
        var inputs = new DirectoryInfo(lib).EnumerateFiles();
        if (server.Exists)
            inputs = inputs.Concat(server.EnumerateFiles("*jvm.*"));
        foreach (var file in inputs)
        {
            var modified = new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds();
            files.Append(CultureInfo.InvariantCulture, $"{file.Name}|{file.Length}|{modified}\n");
        }
        return Shorten(SHA256.HashData(Encoding.UTF8.GetBytes(files.ToString())));
    }

    private static string Shorten(byte[] hash) => Convert.ToHexStringLower(hash.AsSpan(0, 8));
}
