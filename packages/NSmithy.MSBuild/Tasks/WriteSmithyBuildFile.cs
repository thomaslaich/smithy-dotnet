using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Build.Framework;
using MsBuildTask = Microsoft.Build.Utilities.Task;

namespace NSmithy.Contracts;

/// <summary>
/// Writes the effective smithy-build.json that the Smithy CLI runs: the project's own build file
/// (or an empty one), the contracts' sources, dependencies, repositories, and suppressions, and
/// the plugin settings that MSBuild properties set. See designs/build-configuration.md.
/// </summary>
public sealed class WriteSmithyBuildFile : MsBuildTask
{
    private const string MavenCentral = "https://repo.maven.apache.org/maven2/";
    private const string CSharpPlugin = "csharp-codegen";
    private const string FSharpPlugin = "fsharp-codegen";
    private const string ContractsJarPlugin = "contracts-jar";
    private const string NSmithyGroup = "io.github.thomaslaich.nsmithy";

    /// <summary>The project's own smithy-build.json. Empty or missing when it has none.</summary>
    public string ProjectBuildFile { get; set; } = "";

    /// <summary>Build files of the referenced contracts.</summary>
    public ITaskItem[] ContractsBuildFiles { get; set; } = [];

    /// <summary>Model files of the referenced contracts, added to the sources.</summary>
    public ITaskItem[] Sources { get; set; } = [];

    /// <summary>
    /// SmithyService. When empty, the C# generator still runs for the project's own model files
    /// (see <see cref="GenerateCode"/>), and contracts-jar gets its settings from properties.
    /// </summary>
    public string Service { get; set; } = "";

    /// <summary>
    /// SmithyGenerateCode: whether a project generates the shapes in its own model files, also
    /// without SmithyService. For the C# and F# generators.
    /// </summary>
    public bool GenerateCode { get; set; } = true;

    /// <summary>
    /// Shape manifests (nsmithy-shapes.json) of referenced projects. The shapes they list are not
    /// generated again.
    /// </summary>
    public ITaskItem[] ShapeManifests { get; set; } = [];

    /// <summary>SmithyGenerateClient; written as generateClient only when false.</summary>
    public bool GenerateClient { get; set; } = true;

    /// <summary>SmithyGenerateServer; written as generateServer only when false.</summary>
    public bool GenerateServer { get; set; } = true;

    /// <summary>
    /// SmithyGenerateMcp; written as generateMcp when true, the server is generated, and the
    /// project build file does not set it. With a service the build file names, only when the
    /// build file configures the generator in the selected projection alone.
    /// </summary>
    public bool GenerateMcp { get; set; }

    /// <summary>
    /// SmithyFormatGeneratedCode; written as formatGeneratedCode when true, wherever the code
    /// generator runs in the selected projection, unless the project build file sets it.
    /// </summary>
    public bool FormatGeneratedCode { get; set; }

    /// <summary>SmithyGenerateDocs: adds the docgen plugin.</summary>
    public bool GenerateDocs { get; set; }

    /// <summary>SmithyOpenApiProtocol: adds the openapi plugin with this protocol.</summary>
    public string OpenApiProtocol { get; set; } = "";

    /// <summary>SmithyGrpc: adds the Protobuf plugin.</summary>
    public bool Grpc { get; set; }

    /// <summary>
    /// SmithyPlugin: the code generator that gets the service. <c>fsharp-codegen</c> in an F#
    /// project, <c>csharp-codegen</c> otherwise.
    /// </summary>
    public string Plugin { get; set; } = CSharpPlugin;

    /// <summary>Name of the Protobuf plugin.</summary>
    public string ProtoPlugin { get; set; } = "proto-codegen";

    /// <summary>
    /// SmithyMavenGroupId of a contracts project: adds the contracts-jar plugin, which packages
    /// the model as a Maven JAR and POM. Empty when the project publishes no JAR.
    /// </summary>
    public string ContractsGroupId { get; set; } = "";

    /// <summary>SmithyMavenArtifactId of the contracts JAR.</summary>
    public string ContractsArtifactId { get; set; } = "";

    /// <summary>Maven version of the contracts JAR: the package version.</summary>
    public string ContractsVersion { get; set; } = "";

    /// <summary>The projection that receives the settings from properties.</summary>
    public string Projection { get; set; } = "source";

    /// <summary>Version of NSmithy's plugin artifacts.</summary>
    [Required]
    public string CSharpCodegenVersion { get; set; } = "";

    /// <summary>Version of the Smithy docgen and openapi artifacts.</summary>
    [Required]
    public string SmithyVersion { get; set; } = "";

    /// <summary>Where the effective build file is written.</summary>
    [Required]
    public string OutputFile { get; set; } = "";

    /// <summary>
    /// Whether the effective build file runs a code generator (<see cref="Plugin"/> or the
    /// Protobuf plugin) in any projection, so that the build expects generated files.
    /// </summary>
    [Output]
    public bool RunsCodeGenerator { get; private set; }

    public override bool Execute()
    {
        try
        {
            var root = ReadProjectBuildFile();
            // The project's own model files, before the referenced contracts' are added.
            _ownedSources = SmithyBuildFiles.OwnSources(root);
            _configuresPlugin = ConfiguresPlugin(root);
            _configuresService = ConfiguresService(root);
            var dependencies = new DependencySet();
            var repositories = new List<JsonObject>();

            CollectMaven(root, ProjectBuildFileName, dependencies, repositories);
            AddContracts(root, dependencies, repositories);
            if (!AddPropertySettings(root))
                return false;
            AddPluginArtifacts(root, dependencies);
            if (dependencies.Conflict is { } conflict)
            {
                LogError("NSMITHYDEPENDENCY", conflict);
                return false;
            }
            WriteMaven(root, dependencies, repositories);
            Write(root);
            return !Log.HasLoggedErrors;
        }
        catch (Exception exception)
            when (exception is IOException or JsonException or InvalidOperationException)
        {
            Log.LogError(
                $"NSmithy: could not write the effective smithy-build.json: {exception.Message}"
            );
            return false;
        }
    }

    private List<string> _ownedSources = [];

    // Where the project build file configures the code generator itself: "none", "projection"
    // (only in the projection that gets the properties' settings), or "elsewhere".
    private string _configuresPlugin = "none";

    // Whether the settings the code generator gets in the selected projection, from the project
    // build file, name a service and leave its server on.
    private bool _configuresService;

    private bool ConfiguresService(JsonObject root)
    {
        var settings =
            (root["projections"]?[Projection]?["plugins"]?[Plugin] ?? root["plugins"]?[Plugin])
            as JsonObject;
        return settings?["service"] is not null
            && settings["generateServer"]?.GetValueKind() != JsonValueKind.False;
    }

    private string ConfiguresPlugin(JsonObject root)
    {
        var projections = root["projections"] as JsonObject;
        var elsewhere = false;
        var inProjection = false;
        if (projections is not null)
            foreach (var (name, projection) in projections)
                if (projection?["plugins"]?[Plugin] is not null)
                {
                    if (name == Projection)
                        inProjection = true;
                    else
                        elsewhere = true;
                }
        // A top-level entry runs in every projection, including others the file defines.
        if (root["plugins"]?[Plugin] is not null)
        {
            if (projections?.Any(projection => projection.Key != Projection) == true)
                elsewhere = true;
            else
                inProjection = true;
        }
        return elsewhere ? "elsewhere"
            : inProjection ? "projection"
            : "none";
    }

    // Owned shapes apply when NSmithy's code generator, C# or F#, runs in one projection only: a
    // file that runs it in several projections generates them itself, and each would generate the
    // owned shapes.
    private bool GeneratesOwnedShapes =>
        (Plugin is CSharpPlugin or FSharpPlugin)
        && GenerateCode
        && _configuresPlugin != "elsewhere";

    private bool HasProjectBuildFile =>
        !string.IsNullOrEmpty(ProjectBuildFile) && File.Exists(ProjectBuildFile);

    private string ProjectBuildFileName =>
        HasProjectBuildFile ? ProjectBuildFile : "smithy-build.json";

    private JsonObject ReadProjectBuildFile()
    {
        if (!HasProjectBuildFile)
            return new JsonObject { ["version"] = "1.0" };

        var root = SmithyBuildFiles.Parse(ProjectBuildFile);
        var directory = Path.GetDirectoryName(Path.GetFullPath(ProjectBuildFile))!;
        ResolvePaths(root, "sources", directory);
        ResolvePaths(root, "imports", directory);
        if (root["projections"] is JsonObject projections)
            foreach (var (_, projection) in projections)
                if (projection is JsonObject projectionObject)
                    ResolvePaths(projectionObject, "imports", directory);
        return root;
    }

    private static void ResolvePaths(JsonObject owner, string key, string directory)
    {
        if (owner[key] is not JsonArray paths)
            return;
        for (var i = 0; i < paths.Count; i++)
            if (paths[i]?.GetValue<string>() is { } path)
                paths[i] = Path.GetFullPath(path, directory);
    }

    private static void CollectMaven(
        JsonObject buildFile,
        string origin,
        DependencySet dependencies,
        List<JsonObject> repositories
    )
    {
        if (buildFile["maven"] is not JsonObject maven)
            return;
        if (maven["dependencies"] is JsonArray deps)
            foreach (var dep in deps)
                if (dep?.GetValue<string>() is { } coordinate)
                    dependencies.Add(coordinate, origin);
        // Whole repository objects, so id, httpCredentials, proxyHost, and proxyCredentials
        // survive; the first entry for a URL wins.
        if (maven["repositories"] is JsonArray repos)
            foreach (var repo in repos)
                if (
                    repo is JsonObject repository
                    && repository["url"]?.GetValue<string>() is { } url
                    && !repositories.Exists(known => known["url"]?.GetValue<string>() == url)
                )
                    repositories.Add(repository.DeepClone().AsObject());
    }

    private void AddContracts(
        JsonObject root,
        DependencySet dependencies,
        List<JsonObject> repositories
    )
    {
        foreach (var item in ContractsBuildFiles)
        {
            var path = item.GetMetadata("FullPath");
            var contract = SmithyBuildFiles.Parse(path);
            CollectMaven(contract, path, dependencies, repositories);
            if (contract["suppressions"] is JsonArray suppressions)
            {
                var target = root["suppressions"] as JsonArray ?? [];
                root["suppressions"] = target;
                foreach (var suppression in suppressions)
                    target.Add(suppression?.DeepClone());
            }
        }

        if (Sources.Length == 0)
            return;
        var sources = root["sources"] as JsonArray ?? [];
        root["sources"] = sources;
        foreach (var source in Sources)
            sources.Add(source.GetMetadata("FullPath"));
    }

    private sealed record PropertySettings(
        string Plugin,
        string Property,
        JsonObject Owned,
        JsonObject Defaults
    );

    // The settings that properties set, per plugin. Owned keys fail the build when a build file
    // sets them too; defaults apply only when it does not.
    private bool AddPropertySettings(JsonObject root)
    {
        if (!GenerateCode && !string.IsNullOrEmpty(Service))
            LogError(
                "NSMITHYCODE",
                "NSmithy: SmithyGenerateCode=false turns off code generation for a project without SmithyService, but SmithyService is set. Remove one of them."
            );
        if (string.IsNullOrEmpty(Service))
        {
            foreach (
                var (enabled, property) in new[]
                {
                    (GenerateDocs, "SmithyGenerateDocs"),
                    (!string.IsNullOrEmpty(OpenApiProtocol), "SmithyOpenApiProtocol"),
                    (Grpc, "SmithyGrpc"),
                }
            )
                if (enabled)
                    LogError(
                        "NSMITHYSERVICE",
                        $"NSmithy: {property} requires SmithyService, which names the service its plugin generates for."
                    );
        }
        if (!string.IsNullOrEmpty(ContractsGroupId))
        {
            if (string.IsNullOrEmpty(ContractsArtifactId))
                LogError(
                    "NSMITHYMAVEN",
                    "NSmithy: SmithyMavenArtifactId must be set when SmithyMavenGroupId is set."
                );
            if (string.IsNullOrEmpty(ContractsVersion))
                LogError(
                    "NSMITHYMAVEN",
                    "NSmithy: the contracts JAR needs a version. Set Version (or VersionPrefix)."
                );
        }
        if (Log.HasLoggedErrors)
            return false;

        var plugins = EnabledPlugins().ToList();
        if (plugins.Count == 0)
            return AddFormatting(root);

        var projectionPlugins = ProjectionPlugins(root);
        if (projectionPlugins is null)
            return false;
        var topLevel = root["plugins"] as JsonObject;

        foreach (var plugin in plugins)
        {
            // The settings Smithy would use for the projection: its own when it defines the
            // plugin, which replace the top-level ones entirely, or else the top-level ones. The
            // top-level entry stays for the other projections that inherit it.
            var settings = (projectionPlugins[plugin.Plugin] ?? topLevel?[plugin.Plugin])
                is JsonObject inherited
                ? inherited.DeepClone().AsObject()
                : new JsonObject();

            foreach (var (key, value) in plugin.Owned)
            {
                if (settings.ContainsKey(key))
                {
                    LogError(
                        "NSMITHYPLUGIN",
                        $"NSmithy: {ProjectBuildFileName} sets \"{key}\" for the {plugin.Plugin} plugin, "
                            + $"which {PropertyFor(plugin, key)} also sets. Remove one of them."
                    );
                    continue;
                }
                settings[key] = value?.DeepClone();
            }
            foreach (var (key, value) in plugin.Defaults)
                if (!settings.ContainsKey(key))
                    settings[key] = value?.DeepClone();
            if (
                plugin.Plugin == ProtoPlugin
                && !settings.ContainsKey("baseNamespace")
                && projectionPlugins[Plugin]?["baseNamespace"]?.GetValue<string>()
                    is { } baseNamespace
            )
                settings["baseNamespace"] = baseNamespace;

            projectionPlugins[plugin.Plugin] = settings;
        }
        return !Log.HasLoggedErrors && AddFormatting(root);
    }

    // Applies to the code generator's final settings in the selected projection, whether they come
    // from properties or from the project build file.
    private bool AddFormatting(JsonObject root)
    {
        if (
            !FormatGeneratedCode
            || (root["projections"]?[Projection]?["plugins"]?[Plugin] ?? root["plugins"]?[Plugin])
                is not JsonObject settings
            || settings.ContainsKey("formatGeneratedCode")
        )
            return true;
        if (ProjectionPlugins(root) is not { } projectionPlugins)
            return false;
        var formatted = settings.DeepClone().AsObject();
        formatted["formatGeneratedCode"] = true;
        projectionPlugins[Plugin] = formatted;
        return true;
    }

    private IEnumerable<PropertySettings> EnabledPlugins()
    {
        if (!string.IsNullOrEmpty(ContractsGroupId))
            yield return new PropertySettings(
                ContractsJarPlugin,
                "SmithyMavenGroupId",
                new JsonObject
                {
                    ["groupId"] = ContractsGroupId,
                    ["artifactId"] = ContractsArtifactId,
                    ["version"] = ContractsVersion,
                },
                []
            );
        if (string.IsNullOrEmpty(Service))
        {
            // Without a service, the C# generator runs for the project's own shapes, unless the
            // project build file configures it itself.
            if (GeneratesOwnedShapes && _configuresPlugin == "none" && _ownedSources.Count > 0)
            {
                var shapes = new JsonObject();
                AddShapeSettings(shapes);
                if (!GenerateServer)
                    shapes["generateServer"] = false;
                yield return new PropertySettings(Plugin, "SmithyGenerateCode", shapes, []);
            }
            // A service the project build file names gets the MCP opt-in too, unless the file
            // sets it itself.
            if (GenerateMcp && _configuresPlugin == "projection" && _configuresService)
                yield return new PropertySettings(
                    Plugin,
                    "SmithyGenerateMcp",
                    [],
                    new JsonObject { ["generateMcp"] = true }
                );
            yield break;
        }

        var codegen = new JsonObject { ["service"] = Service };
        if (!GenerateClient)
            codegen["generateClient"] = false;
        if (!GenerateServer)
            codegen["generateServer"] = false;
        if (GeneratesOwnedShapes)
            AddShapeSettings(codegen);
        // A default: the MCP package turns the property on, and the project build file decides.
        yield return new PropertySettings(
            Plugin,
            "SmithyService",
            codegen,
            GenerateServer && GenerateMcp ? new JsonObject { ["generateMcp"] = true } : []
        );

        if (GenerateDocs)
            yield return new PropertySettings(
                "docgen",
                "SmithyGenerateDocs",
                new JsonObject { ["service"] = Service },
                []
            );
        if (!string.IsNullOrEmpty(OpenApiProtocol))
            yield return new PropertySettings(
                "openapi",
                "SmithyOpenApiProtocol",
                new JsonObject { ["service"] = Service, ["protocol"] = OpenApiProtocol },
                new JsonObject { ["useIntegerType"] = true }
            );
        if (Grpc)
            yield return new PropertySettings(
                ProtoPlugin,
                "SmithyGrpc",
                new JsonObject { ["service"] = Service },
                new JsonObject
                {
                    ["fileOptions"] = new JsonObject
                    {
                        ["csharp_namespace"] = new JsonObject
                        {
                            ["suffix"] = "Grpc",
                            ["case"] = "pascal",
                        },
                    },
                }
            );
    }

    // The project's own model files, and the manifests of the shapes its references generated.
    private void AddShapeSettings(JsonObject settings)
    {
        if (_ownedSources.Count > 0)
            settings["ownedSources"] = new JsonArray(
                _ownedSources.Select(path => (JsonNode)JsonValue.Create(path)!).ToArray()
            );
        var manifests = ShapeManifests
            .Select(item => item.GetMetadata("FullPath"))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (manifests.Count > 0)
            settings["providedShapes"] = new JsonArray(
                manifests.Select(path => (JsonNode)JsonValue.Create(path)!).ToArray()
            );
    }

    private static string PropertyFor(PropertySettings plugin, string key) =>
        (plugin.Plugin, key) switch
        {
            (_, "ownedSources") => "SmithyGenerateCode",
            (_, "providedShapes") => "the shape manifests of the project's references",
            (_, "generateClient") => "SmithyGenerateClient",
            (_, "generateServer") => "SmithyGenerateServer",
            ("openapi", "protocol") => "SmithyOpenApiProtocol",
            (ContractsJarPlugin, "artifactId") => "SmithyMavenArtifactId",
            (ContractsJarPlugin, "version") => "Version",
            (_, "service") => "SmithyService",
            _ => plugin.Property,
        };

    private JsonObject? ProjectionPlugins(JsonObject root)
    {
        var projections = root["projections"] as JsonObject;
        if (projections?[Projection] is not JsonObject projection)
        {
            if (Projection != "source")
            {
                LogError(
                    "NSMITHYPROJECTION",
                    $"NSmithy: SmithyProjection is '{Projection}', but {ProjectBuildFileName} defines no such projection."
                );
                return null;
            }
            projections ??= [];
            root["projections"] = projections;
            projection = [];
            projections[Projection] = projection;
        }
        var plugins = projection["plugins"] as JsonObject ?? [];
        projection["plugins"] = plugins;
        return plugins;
    }

    private void AddPluginArtifacts(JsonObject root, DependencySet dependencies)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (root["plugins"] is JsonObject topLevel)
            foreach (var (name, _) in topLevel)
                names.Add(name);
        if (root["projections"] is JsonObject projections)
            foreach (var (_, projection) in projections)
                if (projection?["plugins"] is JsonObject plugins)
                    foreach (var (name, _) in plugins)
                        names.Add(name);

        RunsCodeGenerator = names.Contains(Plugin) || names.Contains(ProtoPlugin);
        if (names.Contains(CSharpPlugin))
        {
            dependencies.Add(
                $"{NSmithyGroup}:smithy-csharp-codegen:{CSharpCodegenVersion}",
                "NSmithy"
            );
            dependencies.Add(
                $"{NSmithyGroup}:smithy-csharp-aws-codegen:{CSharpCodegenVersion}",
                "NSmithy"
            );
        }
        if (names.Contains(FSharpPlugin))
            dependencies.Add(
                $"{NSmithyGroup}:smithy-fsharp-codegen:{CSharpCodegenVersion}",
                "NSmithy"
            );
        if (names.Contains(ProtoPlugin))
            dependencies.Add(
                $"{NSmithyGroup}:smithy-proto-codegen:{CSharpCodegenVersion}",
                "NSmithy"
            );
        if (names.Contains(ContractsJarPlugin))
            dependencies.Add(
                $"{NSmithyGroup}:smithy-contracts-jar:{CSharpCodegenVersion}",
                "NSmithy"
            );
        if (names.Contains("docgen"))
            dependencies.Add($"software.amazon.smithy:smithy-docgen:{SmithyVersion}", "NSmithy");
        if (names.Contains("openapi"))
            dependencies.Add($"software.amazon.smithy:smithy-openapi:{SmithyVersion}", "NSmithy");
    }

    private static void WriteMaven(
        JsonObject root,
        DependencySet dependencies,
        List<JsonObject> repositories
    )
    {
        var maven = root["maven"] as JsonObject ?? [];
        root["maven"] = maven;
        if (repositories.Count == 0)
            repositories.Add(new JsonObject { ["url"] = MavenCentral });
        var repos = new JsonArray();
        foreach (var repository in repositories)
            repos.Add(repository);
        maven["repositories"] = repos;
        var deps = new JsonArray();
        foreach (var coordinate in dependencies.Coordinates)
            deps.Add(coordinate);
        maven["dependencies"] = deps;
    }

    private void Write(JsonObject root)
    {
        var result = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var directory = Path.GetDirectoryName(OutputFile);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        // Only write when the content changes, so an unchanged project skips generation.
        if (!File.Exists(OutputFile) || File.ReadAllText(OutputFile) != result)
            File.WriteAllText(
                OutputFile,
                result,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            );
    }

    private void LogError(string code, string message) =>
        Log.LogError(
            subcategory: null,
            errorCode: code,
            helpKeyword: null,
            file: null,
            lineNumber: 0,
            columnNumber: 0,
            endLineNumber: 0,
            endColumnNumber: 0,
            message: message
        );

    /// <summary>Maven coordinates combined by group and artifact, in first-seen order.</summary>
    private sealed class DependencySet
    {
        private readonly Dictionary<string, (string Coordinate, string Origin)> _byArtifact = new(
            StringComparer.Ordinal
        );
        private readonly List<string> _order = [];

        public string? Conflict { get; private set; }

        public IEnumerable<string> Coordinates =>
            _order.Select(artifact => _byArtifact[artifact].Coordinate);

        public void Add(string coordinate, string origin)
        {
            var lastColon = coordinate.LastIndexOf(':');
            var artifact = lastColon > 0 ? coordinate[..lastColon] : coordinate;
            if (_byArtifact.TryGetValue(artifact, out var existing))
            {
                if (existing.Coordinate != coordinate && Conflict is null)
                    Conflict =
                        $"NSmithy: {existing.Origin} depends on {existing.Coordinate} and {origin} on "
                        + $"{coordinate}. Use one version of {artifact}.";
                return;
            }
            _byArtifact[artifact] = (coordinate, origin);
            _order.Add(artifact);
        }
    }
}
