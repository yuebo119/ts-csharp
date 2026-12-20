using System.Globalization;
using System.Text.Json;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Execution;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Api;

internal sealed class ApiBuildOrchestrator(ProjectBuilder builder, BuildOptions options, Utf8String cwd,
    CompilerOptions compilerOptions, Utf8String[] rootNames) : IAsyncDisposable
{
    internal ProjectBuilder Builder { get; } = builder;
    internal BuildOptions Options { get; } = options;
    internal Utf8String Cwd { get; } = cwd;
    internal CompilerOptions CompilerOptions { get; } = compilerOptions;
    internal Utf8String[] RootNames { get; } = rootNames;
    internal HashSet<Utf8String> LastCleanedFiles { get; } = new(Utf8StringComparer.Ordinal);
    public ValueTask DisposeAsync() => Builder.DisposeAsync();
}

public sealed partial class ApiSession
{
    private readonly object buildSync = new();
    private readonly Dictionary<ulong, ApiBuildOrchestrator> buildOrchestrators = [];
    private readonly SemaphoreSlim buildGate = new(1, 1);
    private ulong nextBuildOrchestratorId;

    private async ValueTask<RpcResponse?> BuildOrchestratorRequestAsync(Utf8String method, JsonElement parameters, CancellationToken cancellation)
    {
        if (method == "createBuildOrchestrator"u8)
        {
            var buildOptions = ApiJson.Get(parameters, "buildOptions"u8);
            var buildSource = buildOptions.ValueKind == JsonValueKind.Object ? buildOptions : default;
            var options = new BuildOptions
            {
                Dry = ApiJson.Boolean(buildSource, "dry"u8),
                Force = ApiJson.Boolean(buildSource, "force"u8),
                Verbose = ApiJson.Boolean(buildSource, "verbose"u8),
                StopBuildOnErrors = ApiJson.Boolean(buildSource, "stopBuildOnErrors"u8),
                Clean = ApiJson.Boolean(buildSource, "clean"u8),
                Builders = ReadBuilders(buildSource)
            };
            var compilerOptions = new CompilerOptions();
            if (ApiJson.Get(parameters, "compilerOptions"u8) is { ValueKind: JsonValueKind.Object } compilerSource)
                compilerOptions.Merge(ApiJson.CompilerOptions(compilerSource));
            compilerOptions.SetRaw("runExternalCode"u8, host.Options.RunExternalCode ? "true"u8 : "false"u8);
            var cwdValue = ApiJson.String(parameters, "cwd"u8);
            Utf8String cwd = cwdValue.IsEmpty ? NormalizePath(CurrentDirectory) : NormalizePath(host.FileName(cwdValue));
            var rootNames = ApiJson.Array(parameters, "rootNames"u8).Select(ApiJson.String).ToArray();
            var builder = new ProjectBuilder(fileSystem, cwd, compilerOptions, host.Options.DefaultLibraryDirectory);
            var orchestrator = new ApiBuildOrchestrator(builder, options, cwd, compilerOptions, rootNames);
            ulong id;
            lock (buildSync) { id = ++nextBuildOrchestratorId; buildOrchestrators.Add(id, orchestrator); }
            return RpcResponse.Json(writer => { writer.WriteStartObject(); writer.WriteNumber("buildOrchestratorID"u8, id); writer.WriteEndObject(); });
        }
        if (method == "disposeBuildOrchestrator"u8)
        {
            ulong id = ApiJson.UInt64(parameters, "buildOrchestratorID"u8);
            ApiBuildOrchestrator? orchestrator;
            lock (buildSync)
            {
                if (!buildOrchestrators.Remove(id, out orchestrator))
                    throw new ApiException("build orchestrator not found while disposing");
            }
            await orchestrator.DisposeAsync().ConfigureAwait(false);
            return RpcResponse.Boolean(true);
        }
        if (method != "build"u8 && method != "buildReferences"u8 && method != "cleanBuild"u8 && method != "cleanReferences"u8)
            return null;
        ulong orchestratorId = ApiJson.UInt64(parameters, "buildOrchestratorID"u8);
        var project = ApiJson.String(parameters, "project"u8);
        ApiBuildOrchestrator selected;
        lock (buildSync)
        {
            if (!buildOrchestrators.TryGetValue(orchestratorId, out selected!))
            {
                var message = method == "build"u8 ? $"build orchestrator not found while building {project}"
                    : method == "buildReferences"u8 ? $"build orchestrator not found for building references for {project}"
                    : method == "cleanBuild"u8 ? $"build orchestrator not found while cleaning {project}"
                    : $"build orchestrator not found while cleaning references for {project}";
                throw new ApiException(message);
            }
        }
        bool clean = method == "cleanBuild"u8 || method == "cleanReferences"u8;
        bool referencesOnly = method == "buildReferences"u8 || method == "cleanReferences"u8;
        await buildGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var graphOrder = GraphOrder(selected, cancellation);
            var graphSet = new HashSet<Utf8String>(graphOrder, host.Comparer);
            Utf8String[] roots;
            if (referencesOnly && project.IsEmpty)
            {
                if (!clean)
                {
                    selected.LastCleanedFiles.Clear();
                    return WriteBuildResponse(new BuildResult(CompilerExitStatus.InvalidProject, [], [], []), false, selected, cancellation);
                }
                roots = graphOrder.Length > 0 ? graphOrder[..^1] : [];
                if (roots.Length == 0)
                    return WriteBuildResponse(new BuildResult(CompilerExitStatus.Success, [], [], []), clean, selected, cancellation);
            }
            else if (referencesOnly)
            {
                var root = ResolveProjectPath(selected, project);
                if (!graphSet.Contains(root))
                    return WriteBuildResponse(new BuildResult(CompilerExitStatus.InvalidProject, [], [], []), clean, selected, cancellation);
                roots = await ReferenceRootsAsync(selected, root, cancellation).ConfigureAwait(false);
                if (roots.Length == 0)
                {
                    if (!clean) selected.LastCleanedFiles.Clear();
                    return WriteBuildResponse(new BuildResult(CompilerExitStatus.Success, [], [], []), clean, selected, cancellation);
                }
            }
            else if (project.IsEmpty)
            {
                roots = selected.RootNames;
            }
            else
            {
                var root = ResolveProjectPath(selected, project);
                if (!graphSet.Contains(root))
                    return WriteBuildResponse(new BuildResult(CompilerExitStatus.InvalidProject, [], [], []), clean, selected, cancellation);
                roots = [root];
            }
            if (!clean) selected.LastCleanedFiles.Clear();
            var buildOptions = clean ? selected.Options with { Clean = true } : selected.Options;
            BuildResult result;
            if (clean)
            {
                var cached = await selected.Builder.TryCleanCachedAsync(roots, buildOptions, cancellation).ConfigureAwait(false);
                result = cached ?? await selected.Builder.BuildAsync(roots, buildOptions, cancellation).ConfigureAwait(false);
            }
            else result = await selected.Builder.BuildAsync(roots, buildOptions, cancellation).ConfigureAwait(false);
            IReadOnlyList<Utf8String>? deletedOverride = null;
            if (clean)
            {
                var current = result.Projects.SelectMany(project => project.DeletedFiles).Distinct(Utf8StringComparer.Ordinal).ToArray();
                if (selected.LastCleanedFiles.Count != 0)
                {
                    var combined = selected.LastCleanedFiles.Concat(current).Distinct(Utf8StringComparer.Ordinal).ToArray();
                    selected.LastCleanedFiles.Clear();
                    foreach (var file in combined) selected.LastCleanedFiles.Add(file);
                    deletedOverride = combined;
                }
                else
                {
                    foreach (var file in current) selected.LastCleanedFiles.Add(file);
                    deletedOverride = current;
                }
            }
            return WriteBuildResponse(result, clean, selected, cancellation, deletedOverride);
        }
        finally { buildGate.Release(); }
    }

    private Utf8String[] GraphOrder(ApiBuildOrchestrator orchestrator, CancellationToken cancellation)
    {
        var order = new List<Utf8String>();
        var visited = new HashSet<Utf8String>(host.Comparer);
        void Visit(Utf8String path)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!visited.Add(path)) return;
            if (fileSystem.FileExists(path))
            {
                var config = new ConfigParser(fileSystem, orchestrator.Cwd).Parse(path, orchestrator.CompilerOptions, cancellation);
                foreach (var reference in config.References)
                {
                    Utf8String child = reference.Path;
                    if (!CompilerPath.IsAbsolute(child))
                        child = CompilerPath.Resolve(CompilerPath.DirectoryName(path), child);
                    Visit(ConfigPath(orchestrator, child));
                }
            }
            order.Add(path);
        }
        foreach (var root in orchestrator.RootNames)
            Visit(ConfigPath(orchestrator, root));
        return order.ToArray();
    }

    private static Utf8String ConfigPath(ApiBuildOrchestrator orchestrator, Utf8String value)
    {
        Utf8String path = CompilerPath.Normalize(value);
        if (!CompilerPath.IsAbsolute(path)) path = CompilerPath.Resolve(orchestrator.Cwd, path);
        return path.EndsWith(".json"u8, StringComparison.OrdinalIgnoreCase) ? path
            : CompilerPath.Combine(path, "tsconfig.json"u8);
    }

    private static int ReadBuilders(JsonElement parameters)
    {
        var value = ApiJson.Get(parameters, "builders"u8);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int builders) ? builders : 4;
    }

    private static readonly HashSet<Utf8String> buildRequestKeys =
    [
        "rootNames"u8, "cwd"u8, "dry"u8, "force"u8, "verbose"u8, "builders"u8, "stopBuildOnErrors"u8, "clean"u8
    ];

    private static void CollectCompilerOptions(JsonElement parameters, CompilerOptions options)
    {
        if (parameters.ValueKind != JsonValueKind.Object) return;
        foreach (var property in parameters.EnumerateObject())
        {
            var name = JsonStrings.GetName(property);
            if (buildRequestKeys.Contains(name)) continue;
            if (name is var _ && (name == "compilerOptions"u8 || name == "overrideCompilerOptions"u8))
            {
                if (property.Value.ValueKind == JsonValueKind.Object)
                    foreach (var nested in property.Value.EnumerateObject())
                        if (OptionDefinitions.Find(JsonStrings.GetName(nested)) is not null)
                            options.Set(JsonStrings.GetName(nested), nested.Value);
                continue;
            }
            if (OptionDefinitions.Find(name) is not null)
                options.Set(name, property.Value);
        }
    }

    private Utf8String ResolveProjectPath(ApiBuildOrchestrator orchestrator, Utf8String project) =>
        ConfigPath(orchestrator, project);

    private async ValueTask<Utf8String[]> ReferenceRootsAsync(ApiBuildOrchestrator orchestrator, Utf8String projectPath,
        CancellationToken cancellation)
    {
        await Task.CompletedTask;
        Utf8String configPath = projectPath;
        if (!fileSystem.FileExists(configPath)) return [];
        var parsed = new ConfigParser(fileSystem, orchestrator.Cwd).Parse(configPath, orchestrator.CompilerOptions, cancellation);
        var roots = new List<Utf8String>();
        foreach (var reference in parsed.References)
        {
            Utf8String path = reference.Path;
            if (!CompilerPath.IsAbsolute(path))
                path = CompilerPath.Resolve(CompilerPath.DirectoryName(configPath), path);
            path = ConfigPath(orchestrator, path);
            if (!roots.Contains(path)) roots.Add(path);
        }
        return roots.ToArray();
    }

    private RpcResponse WriteBuildResponse(BuildResult result, bool clean, ApiBuildOrchestrator orchestrator, CancellationToken cancellation,
        IReadOnlyList<Utf8String>? deletedOverride = null)
    {
        int projectsBuilt = clean || orchestrator.Options.Dry ? 0 : result.Projects.Count(project => project.Status is not
            (ProjectBuildStatus.UpToDate or ProjectBuildStatus.UpToDateWithInputFileText or ProjectBuildStatus.UpToDateWithUpstreamTypes
                or ProjectBuildStatus.ConfigFileNotFound or ProjectBuildStatus.UpstreamErrors or ProjectBuildStatus.Solution));
        int timestampUpdates = clean || orchestrator.Options.Dry ? 0 : result.Projects.Count(project =>
            project.Status is ProjectBuildStatus.UpToDateWithInputFileText or ProjectBuildStatus.UpToDateWithUpstreamTypes);
        IReadOnlyList<Utf8String> deleted = clean
            ? deletedOverride ?? result.Projects.SelectMany(project => project.DeletedFiles).Distinct(Utf8StringComparer.Ordinal).ToArray()
            : [];
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("status"u8, (int)result.ExitStatus);
            if (result.Diagnostics.Count > 0)
            {
                writer.WritePropertyName("diagnostics"u8); writer.WriteStartArray();
                foreach (var diagnostic in result.Diagnostics)
                    WriteDiagnostic(writer, diagnostic, name => ReadText(name) is { } text ? new SourceText(text) : null);
                writer.WriteEndArray();
            }
            writer.WritePropertyName("statistics"u8); writer.WriteStartObject();
            writer.WriteNumber("Projects"u8, result.Projects.Count);
            writer.WriteNumber("ProjectsBuilt"u8, projectsBuilt);
            writer.WriteNumber("TimestampUpdates"u8, timestampUpdates);
            writer.WriteEndObject();
            if (clean && deleted.Count > 0)
                ApiJson.Strings(writer, "filesDeleted"u8, deleted.Select(NormalizePath));
            writer.WriteEndObject();
        });
    }
}
