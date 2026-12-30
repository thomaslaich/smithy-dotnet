namespace NSmithy.Tests.MSBuild;

/// <summary>
/// Runs the NSmithy.MSBuild targets on small projects that import them directly, the way NuGet
/// imports the buildTransitive targets: what a project collects from its references, and what a
/// contracts project packs.
/// </summary>
public sealed class SmithyReferenceTargetsTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"nsmithy-references-{Guid.NewGuid():N}"
    );

    private readonly string _targets = Path.Combine(
        DotnetProcess.FindRepoRoot(),
        "packages",
        "NSmithy.MSBuild",
        "Targets",
        "NSmithy.MSBuild.targets"
    );

    public SmithyReferenceTargetsTests()
    {
        Directory.CreateDirectory(_directory);
        // A contracts project whose smithy-build.json names model/ and one file of shared/. It does
        // not set SmithyPublish: a project offers its model to its references either way.
        WriteProject("contracts");
        WriteFile(
            "contracts/smithy-build.json",
            """{ "version": "1.0", "sources": ["model"], "imports": ["shared/money.smithy"] }"""
        );
        WriteFile("contracts/model/orders.smithy");
        WriteFile("contracts/model/nested/ast.json");
        WriteFile("contracts/shared/money.smithy");
        WriteFile("contracts/shared/unlisted.smithy");
        // A project that gets the targets without any of the properties a direct reference to
        // NSmithy.MSBuild sets, as through NSmithy.Client.
        WriteProject("plain");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private const string ItemsProbe = """
        <Message Importance="high" Text="SOURCE %(SmithySource.Identity)" Condition="'@(SmithySource)' != ''" />
        <Message Importance="high" Text="BUILDFILE %(SmithyContractsBuildFile.Identity)" Condition="'@(SmithyContractsBuildFile)' != ''" />
        <Message Importance="high" Text="EFFECTIVE $(_SmithyEffectiveBuildFile)" Condition="'$(_SmithyEffectiveBuildFile)' != ''" />
        """;

    private static readonly string[] ContractsItems =
    [
        "BUILDFILE contracts/smithy-build.json",
        "SOURCE contracts/model/nested/ast.json",
        "SOURCE contracts/model/orders.smithy",
        "SOURCE contracts/shared/money.smithy",
    ];

    [Fact]
    public async Task ServiceProjectGetsTheModelItsReferenceNames()
    {
        WriteProject(
            "server",
            "<SmithyService>acme#Shop</SmithyService>",
            references: ["contracts", "plain"],
            probe: ItemsProbe
        );

        var result = await ProbeAsync("server");

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("MSB5029", result.Output);
        Assert.Equal(
            [ContractsItems[0], "EFFECTIVE server/obj/smithy-build.json", .. ContractsItems[1..]],
            Lines(result, "SOURCE", "BUILDFILE", "EFFECTIVE")
        );
    }

    [Theory]
    [InlineData("csharp-codegen", "true", true)]
    [InlineData("csharp-codegen", "false", false)]
    [InlineData("csharp-codegen", "", false)]
    [InlineData("fsharp-codegen", "true", true)]
    [InlineData("fsharp-codegen", "false", false)]
    [InlineData("fsharp-codegen", "", false)]
    public async Task FormattingIsPassedToThePluginOnlyWhenOn(
        string plugin,
        string property,
        bool expected
    )
    {
        WriteProject(
            "server",
            $"""
            <SmithyService>acme#Shop</SmithyService>
            <SmithyPlugin>{plugin}</SmithyPlugin>
            <SmithyFormatGeneratedCode>{property}</SmithyFormatGeneratedCode>
            """,
            references: ["contracts"],
            probe: ""
        );

        var result = await ProbeAsync("server");

        Assert.True(result.ExitCode == 0, result.Output);
        var file = File.ReadAllText(Path.Combine(_directory, "server", "obj", "smithy-build.json"));
        Assert.Contains($"\"{plugin}\"", file, StringComparison.Ordinal);
        Assert.Equal(
            expected,
            file.Contains("\"formatGeneratedCode\": true", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ServiceProjectGetsTheModelsItsReferencesReach()
    {
        WriteProject("server", references: ["contracts"]);
        WriteProject(
            "client",
            "<SmithyService>acme#Shop</SmithyService>",
            references: ["server"],
            probe: ItemsProbe
        );

        var result = await ProbeAsync("client");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            [ContractsItems[0], "EFFECTIVE client/obj/smithy-build.json", .. ContractsItems[1..]],
            Lines(result, "SOURCE", "BUILDFILE", "EFFECTIVE")
        );
    }

    [Fact]
    public async Task ProjectWithoutModelOrServiceGeneratesNothingFromItsReferences()
    {
        // An implementation or test project: it uses the shapes the contracts project generated.
        WriteProject("server", references: ["contracts"]);
        WriteProject("tests", references: ["contracts", "server"], probe: ItemsProbe);

        var result = await ProbeAsync("tests");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(Lines(result, "SOURCE", "BUILDFILE", "EFFECTIVE"));
        Assert.False(File.Exists(Path.Combine(_directory, "tests", "obj", "smithy-build.json")));
    }

    [Fact]
    public async Task ReferenceWithSmithyModelFalseContributesNothing()
    {
        WriteProject(
            "server",
            "<SmithyService>acme#Shop</SmithyService>",
            references: ["contracts SmithyModel=\"false\""],
            probe: ItemsProbe
        );

        var result = await ProbeAsync("server");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(Lines(result, "SOURCE", "BUILDFILE", "EFFECTIVE"));
    }

    [Fact]
    public async Task SmithyModelFalseAlsoDropsWhatTheReferenceReaches()
    {
        // The client of another service: its contracts are not part of this project's model.
        WriteProject("otherclient", references: ["contracts SmithyModel=\"false\""]);
        WriteProject(
            "server",
            "<SmithyService>acme#Shop</SmithyService>",
            references: ["otherclient"],
            probe: ItemsProbe
        );

        var result = await ProbeAsync("server");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(Lines(result, "SOURCE", "BUILDFILE", "EFFECTIVE"));
    }

    [Fact]
    public async Task PackingAModelBuiltOnAnUnpackedReferenceFails()
    {
        // Orders' model uses contracts' shapes, but contracts does not pack its model, so no
        // package would carry them to a consumer of the Orders package.
        WriteProject("orders", "<SmithyPublish>true</SmithyPublish>", references: ["contracts"]);
        WriteFile("orders/smithy-build.json", """{ "version": "1.0", "sources": ["model"] }""");
        WriteFile("orders/model/orders.smithy");

        var result = await PackContractsAsync("orders");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("error NSMITHYPUBLISH", result.Output);
        Assert.Contains("model of contracts", result.Output);
    }

    [Fact]
    public async Task PackingNextToAnOptedOutReferencePasses()
    {
        WriteProject(
            "orders",
            "<SmithyPublish>true</SmithyPublish>",
            references: ["contracts SmithyModel=\"false\""]
        );
        WriteFile("orders/smithy-build.json", """{ "version": "1.0", "sources": ["model"] }""");
        WriteFile("orders/model/orders.smithy");

        var result = await PackContractsAsync("orders");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("\"PackagePath\": \"build/smithy/model/orders.smithy\"", result.Output);
    }

    [Fact]
    public async Task ContractsPackageCarriesTheModelItsBuildFileNames()
    {
        var result = await PackContractsAsync("contracts", "-p:SmithyPublish=true");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("\"PackagePath\": \"build/smithy/model/orders.smithy\"", result.Output);
        Assert.Contains("\"PackagePath\": \"build/smithy/model/nested/ast.json\"", result.Output);
        Assert.Contains("\"PackagePath\": \"build/smithy/shared/money.smithy\"", result.Output);
        Assert.Contains("\"PackagePath\": \"buildTransitive/Acme.Contracts.props\"", result.Output);
        Assert.DoesNotContain("unlisted.smithy", result.Output);
    }

    [Fact]
    public async Task ProjectThatNoLongerGeneratesRemovesItsShapeManifest()
    {
        // Left over from a build that generated code: the project has since lost its model.
        WriteFile("plain/obj/Smithy/source/csharp-codegen/nsmithy-shapes.json", "{}");

        var result = await DotnetProcess.RunAsync(
            _directory,
            [
                "msbuild",
                Path.Combine(_directory, "plain", "plain.proj"),
                "-t:_PrepareSmithyBuildFile",
                "-nologo",
                "-v:m",
            ]
        );

        Assert.Equal(0, result.ExitCode);
        Assert.False(
            File.Exists(
                Path.Combine(
                    _directory,
                    "plain",
                    "obj",
                    "Smithy",
                    "source",
                    "csharp-codegen",
                    "nsmithy-shapes.json"
                )
            )
        );
    }

    [Fact]
    public async Task OnlyABundledJarChangeDropsTheMavenCache()
    {
        const string jar = "maven-repo/acme/plugin/1.0/plugin-1.0.jar";
        const string cached = "contracts/obj/Smithy/maven-cache/plugin-1.0.jar";
        WriteFile(jar);
        await RefreshMavenCacheAsync();
        WriteFile(cached);

        MarkChanged("contracts/model/orders.smithy");
        MarkChanged("contracts/smithy-build.json");
        await RefreshMavenCacheAsync();
        Assert.True(File.Exists(Path.Combine(_directory, cached)));

        MarkChanged(jar);
        await RefreshMavenCacheAsync();
        Assert.False(File.Exists(Path.Combine(_directory, cached)));
    }

    [Theory]
    [InlineData]
    [InlineData("-p:SmithyMavenCachePath=")]
    public async Task ReleasedVersionSharesTheMavenCacheOfTheUser(params string[] properties)
    {
        StageCodegenPlugin();
        var userData = Path.Combine(_directory, "user data");

        var environment = await CliEnvironmentAsync([
            ReleasedTargets(),
            $"-p:_SmithyUserDataPath={userData}",
            .. properties,
        ]);

        var expected = Path.Combine(userData, "NSmithy", "maven-cache", ReleasedVersion);
        Assert.EndsWith($";SMITHY_MAVEN_CACHE={expected}", environment);
    }

    [Fact]
    public async Task ReleasedVersionWithoutUserDirectoryKeepsTheMavenCacheInTheProject()
    {
        StageCodegenPlugin();

        var environment = await CliEnvironmentAsync(ReleasedTargets(), "-p:_SmithyUserDataPath=");

        Assert.EndsWith(ProjectMavenCache, environment);
    }

    [Theory]
    [InlineData]
    [InlineData("-p:SmithyMavenCachePath=")]
    public async Task SnapshotVersionKeepsTheMavenCacheInTheProject(params string[] properties)
    {
        StageCodegenPlugin();

        Assert.EndsWith(ProjectMavenCache, await CliEnvironmentAsync(properties));
    }

    [Fact]
    public async Task MavenCachePathSetAfterTheTargetsIsNeverDropped()
    {
        const string jar = "maven-repo/acme/plugin/1.0/plugin-1.0.jar";
        const string external = "external/keep.txt";
        const string cached = "contracts/obj/Smithy/maven-cache/plugin-1.0.jar";
        // Imports the targets and then sets the property, as a Directory.Build.targets does.
        WriteFile(
            "late.targets",
            $"""
            <Project>
              <Import Project="{_targets}" />
              <PropertyGroup><SmithyMavenCachePath>{_directory}/external</SmithyMavenCachePath></PropertyGroup>
            </Project>
            """
        );
        var property = $"-p:NSmithyTargets={Path.Combine(_directory, "late.targets")}";
        StageCodegenPlugin();
        WriteFile(jar);
        WriteFile(external);
        WriteFile(cached);

        Assert.EndsWith(ProjectMavenCache, await CliEnvironmentAsync(property));
        await RefreshMavenCacheAsync(property);

        Assert.True(File.Exists(Path.Combine(_directory, external)));
        Assert.False(File.Exists(Path.Combine(_directory, cached)));
    }

    [Fact]
    public async Task ConfiguredMavenCacheIsUsedAndNeverDropped()
    {
        const string jar = "maven-repo/acme/plugin/1.0/plugin-1.0.jar";
        const string cached = "my cache/plugin-1.0.jar";
        const string property = "-p:SmithyMavenCachePath=../my cache";
        StageCodegenPlugin();
        WriteFile(jar);
        WriteFile(cached);

        Assert.EndsWith(
            Path.Combine(Path.GetFileName(_directory), "my cache"),
            await CliEnvironmentAsync(property)
        );

        await RefreshMavenCacheAsync(property);
        MarkChanged(jar);
        await RefreshMavenCacheAsync(property);
        Assert.True(File.Exists(Path.Combine(_directory, cached)));
    }

    [Fact]
    public async Task PublishingWithoutBuildFileFails()
    {
        WriteProject("nobuildfile", "<SmithyPublish>true</SmithyPublish>");
        WriteProject("server", references: ["nobuildfile"], probe: "");

        var result = await ProbeAsync("server");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("error NSMITHYPUBLISH", result.Output);
    }

    private const string ReleasedVersion = "1.2.3-preview.1";

    private static readonly string ProjectMavenCache = Path.Combine(
        "contracts",
        "obj",
        "Smithy",
        "maven-cache"
    );

    // The targets with the substitution that packing makes, as the property that imports them.
    private string ReleasedTargets()
    {
        const string path = "package/buildTransitive/released.targets";
        WriteFile(
            path,
            File.ReadAllText(_targets)
                .Replace("0.0.0-SNAPSHOT", ReleasedVersion, StringComparison.Ordinal)
        );
        return $"-p:NSmithyTargets={Path.Combine(_directory, path)}";
    }

    // The targets set the CLI's environment only when the bundled repo has the codegen plugin.
    private void StageCodegenPlugin() =>
        WriteFile("maven-repo/io/github/thomaslaich/nsmithy/smithy-csharp-codegen/plugin.jar");

    private async Task<string> CliEnvironmentAsync(params string[] properties)
    {
        var result = await DotnetProcess.RunAsync(
            _directory,
            [
                "msbuild",
                Path.Combine(_directory, "contracts", "contracts.proj"),
                "-getProperty:NSmithySmithyCliEnvironment",
                $"-p:_SmithyBundledMavenRepo={Path.Combine(_directory, "maven-repo")}",
                .. properties,
                "-nologo",
            ]
        );
        Assert.True(result.ExitCode == 0, result.Output);
        return result.Output.Trim();
    }

    private async Task RefreshMavenCacheAsync(params string[] properties)
    {
        var result = await DotnetProcess.RunAsync(
            _directory,
            [
                "msbuild",
                Path.Combine(_directory, "contracts", "contracts.proj"),
                "-t:_PrepareSmithyBuildFile;_SmithyRefreshMavenCache",
                $"-p:_SmithyBundledMavenRepo={Path.Combine(_directory, "maven-repo")}",
                .. properties,
                "-nologo",
                "-v:m",
            ]
        );
        Assert.True(result.ExitCode == 0, result.Output);
    }

    // Newer than any stamp the build has written, whatever the file system's time resolution.
    private void MarkChanged(string relativePath) =>
        File.SetLastWriteTimeUtc(
            Path.Combine(_directory, relativePath),
            DateTime.UtcNow.AddMinutes(1)
        );

    private Task<DotnetResult> PackContractsAsync(string project, params string[] properties) =>
        DotnetProcess.RunAsync(
            _directory,
            [
                "msbuild",
                Path.Combine(_directory, project, $"{project}.proj"),
                "-t:_SmithyPackContracts",
                "-p:PackageId=Acme.Contracts",
                .. properties,
                "-getItem:TfmSpecificPackageFile",
                "-nologo",
            ]
        );

    private Task<DotnetResult> ProbeAsync(string project) =>
        DotnetProcess.RunAsync(
            _directory,
            [
                "msbuild",
                Path.Combine(_directory, project, $"{project}.proj"),
                "-t:Probe",
                "-nologo",
                "-v:m",
            ]
        );

    private List<string> Lines(DotnetResult result, params string[] prefixes) =>
        result
            .Output.Split('\n')
            .Select(line => line.Trim())
            .Where(line =>
                prefixes.Any(prefix => line.StartsWith(prefix + " ", StringComparison.Ordinal))
            )
            .Select(line =>
                line.Replace(_directory + Path.DirectorySeparatorChar, "", StringComparison.Ordinal)
                    .Replace('\\', '/')
            )
            .Order(StringComparer.Ordinal)
            .ToList();

    private void WriteProject(
        string name,
        string properties = "",
        string[]? references = null,
        string? probe = null
    )
    {
        // A reference is a project name, optionally followed by item metadata as attributes.
        var referenceItems = string.Join(
            "",
            (references ?? []).Select(reference =>
            {
                var parts = reference.Split(' ', 2);
                var metadata = parts.Length > 1 ? " " + parts[1] : "";
                return $"""<ProjectReference Include="../{parts[0]}/{parts[0]}.proj"{metadata} />""";
            })
        );
        var probeTarget = probe is null
            ? ""
            : $"""
                <Target Name="Probe" DependsOnTargets="_PrepareSmithyBuildFile">
                  {probe}
                </Target>
                """;
        WriteFile(
            $"{name}/{name}.proj",
            $"""
            <Project>
              <PropertyGroup>
                <Configuration>{DotnetProcess.Configuration}</Configuration>
                <IntermediateOutputPath>obj/</IntermediateOutputPath>
                <NSmithyTargets>{_targets}</NSmithyTargets>
                {properties}
              </PropertyGroup>
              <ItemGroup>{referenceItems}</ItemGroup>
              <Import Project="$(NSmithyTargets)" />
              {probeTarget}
            </Project>
            """
        );
    }

    private void WriteFile(string relativePath, string content = "")
    {
        var path = Path.Combine(_directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
