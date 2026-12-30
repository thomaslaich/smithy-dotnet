using NSmithy.Contracts;

namespace NSmithy.Tests.MSBuild;

/// <summary>
/// Generates code with a stand-in for the packaged Smithy CLI, whose launcher logs the SMITHY_OPTS
/// it gets and whose java logs and "records" caches. Both are shell scripts, so on Windows the
/// tests do nothing.
/// </summary>
public sealed class SmithyCliAotCacheTests : IDisposable
{
    private const UnixFileMode Executable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"nsmithy-aot-{Guid.NewGuid():N}"
    );

    public SmithyCliAotCacheTests()
    {
        WriteFile("project/smithy-build.json", """{ "version": "1.0", "sources": ["model"] }""");
        WriteFile("project/model/orders.smithy");
        WriteFile(
            "project/project.proj",
            $"""
            <Project>
              <PropertyGroup>
                <Configuration>{DotnetProcess.Configuration}</Configuration>
                <IntermediateOutputPath>obj/</IntermediateOutputPath>
                <NSmithySmithyCliDirectory>{_directory}/cli</NSmithySmithyCliDirectory>
                <NSmithySmithyCliVersion>1.75.0</NSmithySmithyCliVersion>
                <SmithyUseBundledMavenRepo>false</SmithyUseBundledMavenRepo>
              </PropertyGroup>
              <Import Project="{DotnetProcess.FindRepoRoot()}/packages/NSmithy.MSBuild/Targets/NSmithy.MSBuild.targets" />
            </Project>
            """
        );
        foreach (
            var platform in new[]
            {
                "darwin-aarch64",
                "darwin-x86_64",
                "linux-aarch64",
                "linux-x86_64",
            }
        )
        {
            WriteFile($"cli/{platform}/lib/smithy.jar", "jar");
            WriteFile($"cli/{platform}/lib/server/libjvm.so", "jvm");
            WriteScript(
                $"cli/{platform}/bin/smithy",
                $"""
                eval set -- $SMITHY_OPTS
                printf '<%s>' "$@" >> '{Log("cli")}'
                echo >> '{Log("cli")}'
                """
            );
            WriteScript($"cli/{platform}/bin/java", FakeJava("exit 0"));
        }
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task FirstGenerationRecordsTheCacheAndLaterOnesUseIt()
    {
        if (OperatingSystem.IsWindows())
            return;

        await GenerateAsync("-p:SMITHY_OPTS=-Dmine=1");
        var cache = Assert.Single(Caches());
        await GenerateAsync("-p:SMITHY_OPTS=-Dmine=1");

        const string always = "<-Dmine=1><-Dstdout.encoding=UTF-8><-Dstderr.encoding=UTF-8>";
        Assert.Equal([always, $"<-XX:AOTCache={cache}>{always}"], ReadLog("cli"));
        Assert.Equal(1, Recordings());
        // Neither the recording's output nor its files are left behind.
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(cache)!));
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("unreadable")]
    [InlineData("other JVM")]
    [InlineData("other JARs")]
    public async Task CacheThatNoLongerMatchesIsNotUsedButReplaced(string reason)
    {
        if (OperatingSystem.IsWindows())
            return;

        await GenerateAsync();
        var old = Assert.Single(Caches());
        if (reason == "damaged")
        {
            File.WriteAllText(old, "damaged");
        }
        else if (reason == "unreadable")
        {
            // A dangling symlink also fails to open when the tests run as root.
            File.Delete(old);
            File.CreateSymbolicLink(old, old + ".missing");
        }
        else
        {
            foreach (
                var input in Directory.EnumerateFiles(
                    Path.Combine(_directory, "cli"),
                    reason == "other JVM" ? "libjvm.so" : "smithy.jar",
                    SearchOption.AllDirectories
                )
            )
                File.SetLastWriteTimeUtc(input, DateTime.UtcNow.AddDays(-2));
        }

        await GenerateAsync();
        var replaced = Assert.Single(Caches());
        Assert.NotEqual("damaged", File.ReadAllText(replaced));
        await GenerateAsync();

        Assert.Equal(2, Recordings());
        Assert.DoesNotContain("AOTCache", ReadLog("cli")[1], StringComparison.Ordinal);
        Assert.Contains($"<-XX:AOTCache={replaced}>", ReadLog("cli")[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("echo 'recording broke' >&2; exit 1")]
    [InlineData("rm \"$recorded\"")]
    [InlineData("echo rejected > \"$recorded\"")]
    public async Task FailedRecordingIsSilentAndNotRepeated(string failure)
    {
        if (OperatingSystem.IsWindows())
            return;

        foreach (
            var java in Directory.EnumerateFiles(_directory, "java", SearchOption.AllDirectories)
        )
            File.WriteAllText(java, "#!/bin/sh\n" + FakeJava(failure));

        await GenerateAsync();
        await GenerateAsync();

        Assert.Empty(Caches());
        Assert.Equal(1, Recordings());
    }

    [Fact]
    public async Task UnusableDirectoryIsIgnored()
    {
        if (OperatingSystem.IsWindows())
            return;

        WriteFile("user's  data/NSmithy", "a file, not a directory");

        await GenerateAsync();

        Assert.Equal(0, Recordings());
    }

    [Theory]
    [InlineData("-p:SmithyCliAotCache=false")]
    [InlineData("-p:_SmithyUserDataPath=")]
    [InlineData("-p:_SmithyUserDataPath=bad:path")]
    [InlineData("-p:SmithyGenerateCode=false")]
    [InlineData("external CLI")]
    public async Task NothingIsRecordedWithoutACacheOrAGenerator(string property)
    {
        if (OperatingSystem.IsWindows())
            return;

        if (property == "external CLI")
        {
            WriteScript("external/smithy", "[ \"$1\" != --version ] || echo 1.75.0");
            property = $"-p:SmithyCliPath={_directory}/external/smithy";
        }

        await GenerateAsync(property);
        await GenerateAsync(property);

        Assert.Equal(0, Recordings());
        Assert.All(
            ReadLog("cli"),
            line => Assert.DoesNotContain("AOTCache", line, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task OnlyOneOfSeveralParallelBuildsRecords()
    {
        if (OperatingSystem.IsWindows())
            return;

        var cli = Path.Combine(_directory, "cli", "linux-x86_64", "bin", "smithy");
        var directory = Path.Combine(_directory, "parallel");
        await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(_ =>
                    Task.Run(() =>
                        new SmithyCliAotCache(cli, directory).Record(
                            "smithy-build.json",
                            _directory,
                            [],
                            CancellationToken.None
                        )
                    )
                )
        );

        Assert.Equal(1, Recordings());
        Assert.NotNull(new SmithyCliAotCache(cli, directory).Find());
    }

    // Generates again even when nothing changed, and checks that the cache adds no output.
    private async Task GenerateAsync(params string[] properties)
    {
        var output = Directory.CreateDirectory(Path.Combine(_directory, "project/obj/Smithy"));
        File.Delete(Path.Combine(output.FullName, "NSmithy.Generated.stamp"));
        var result = await DotnetProcess.RunAsync(
            _directory,
            [
                "msbuild",
                Path.Combine(_directory, "project", "project.proj"),
                "-t:GenerateSmithyCode",
                // Quoting: the launcher evaluates SMITHY_OPTS as shell code.
                $"-p:_SmithyUserDataPath={_directory}/user's  data",
                .. properties,
                "-nologo",
                "-v:m",
            ]
        );
        Assert.True(result.ExitCode == 0, result.Output);
        Assert.DoesNotContain("java output", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("AOT", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("warning", result.Output, StringComparison.Ordinal);
    }

    // Logs a recording, writes the cache, and then runs `afterwards`.
    private string FakeJava(string afterwards) =>
        $$"""
            echo "java output"
            for option do
              case $option in
                -XX:AOTCacheOutput=*)
                  recorded=${option#*=}
                  echo recording >> '{{Log("java")}}'
                  echo cache > "$recorded"
                  {{afterwards}}
                  ;;
                -XX:AOTCache=*) cache=${option#*=} ;;
                -XX:AOTMode=on) [ "$(cat "$cache")" = cache ] || exit 1 ;;
              esac
            done
            """;

    private string[] Caches()
    {
        var root = Path.Combine(_directory, "user's  data", "NSmithy", "aot-cache", "1.75.0");
        return Directory.Exists(root)
            ? Directory.GetFiles(root, "*.aot", SearchOption.AllDirectories)
            : [];
    }

    private int Recordings() => ReadLog("java").Length;

    private string Log(string name) => Path.Combine(_directory, $"{name}.log");

    private string[] ReadLog(string name) =>
        File.Exists(Log(name)) ? File.ReadAllLines(Log(name)) : [];

    private void WriteScript(string relativePath, string content)
    {
        WriteFile(relativePath, "#!/bin/sh\n" + content + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(_directory, relativePath), Executable);
    }

    private void WriteFile(string relativePath, string content = "")
    {
        var path = Path.Combine(_directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
