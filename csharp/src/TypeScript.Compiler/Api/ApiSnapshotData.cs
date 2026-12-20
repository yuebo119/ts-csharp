using System.Buffers.Text;
using System.Globalization;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.LanguageServices;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Projects;
using TypeScript.Compiler.Protocol;
using Type = TypeScript.Compiler.Checking.Type;

namespace TypeScript.Compiler.Api;

internal sealed class ApiOpenState(Utf8StringComparer comparer)
{
    internal HashSet<Utf8String> Projects { get; } = new(comparer);
    internal HashSet<Utf8String> Files { get; } = new(comparer);
    internal ApiOpenState Clone()
    {
        var result = new ApiOpenState(comparer); result.Projects.UnionWith(Projects); result.Files.UnionWith(Files); return result;
    }
}

/// <summary>Registry scopes follow snapshots for symbols and projects for checker-local identities.</summary>
internal sealed partial class ApiSnapshotData(ProjectWorkspaceSnapshot snapshot, IAsyncDisposable ownership,
    ApiOpenState opens, IFileSystem? fileSystem, ApiSession owner)
{
    private readonly object sync = new();
    private readonly Dictionary<ulong, (Symbol Symbol, ulong Project)> symbols = [];
    private readonly Dictionary<ulong, ProjectRegistry> projects = [];
    private readonly Dictionary<SourceFileNode, AstNodeIndexTable> nodeTables = [];
    private readonly HashSet<(Utf8String Project, Utf8String File, string Preferences)> preparedAutoImports = [];
    internal ProjectWorkspaceSnapshot Snapshot { get; } = snapshot;
    internal IAsyncDisposable Ownership { get; } = ownership;
    internal ApiOpenState Opens { get; } = opens;
    internal IFileSystem? FileSystem { get; } = fileSystem;
    internal ApiSession Owner { get; } = owner;
    internal int References = 1;

    private sealed class ProjectRegistry
    {
        internal readonly Dictionary<uint, Type> Types = [];
        internal readonly Dictionary<ulong, Signature> Signatures = [];
    }

    private static string AutoImportPreferenceKey(UserPreferences preferences) => string.Join('\0',
        preferences.AutoImportEntrypointDirectorySearch?.ToString() ?? "", string.Join('\0', preferences.AutoImportFileExcludePatterns),
        string.Join('\0', preferences.AutoImportSpecifierExcludeRegexes));
    internal void MarkAutoImportsPrepared(ProjectSnapshot project, Utf8String file, UserPreferences preferences)
    {
        lock (sync) preparedAutoImports.Add((project.Id, Snapshot.Host.Path(file), AutoImportPreferenceKey(preferences)));
    }
    internal bool IsAutoImportsPrepared(ProjectSnapshot project, Utf8String file, UserPreferences preferences)
    {
        lock (sync) return preparedAutoImports.Contains((project.Id, Snapshot.Host.Path(file), AutoImportPreferenceKey(preferences)));
    }
    internal void InheritPreparedAutoImports(ApiSnapshotData? previous)
    {
        if (previous is null) return;
        (Utf8String Project, Utf8String File, string Preferences)[] entries;
        lock (previous.sync) entries = previous.preparedAutoImports.ToArray();
        string key = AutoImportPreferenceKey(Snapshot.UserPreferences);
        lock (sync)
            foreach (var entry in entries)
            {
                if (entry.Preferences != key) continue;
                var before = previous.Snapshot.GetProject(entry.Project);
                var after = Snapshot.GetProject(entry.Project);
                if (before?.Program is null || after?.Program is null || !ReferenceEquals(before.Program, after.Program)) continue;
                if (!after.Program.SourceFiles.Any(file => Snapshot.Host.Comparer.Equals(Snapshot.Host.Path(file.Syntax.FileName), entry.File))) continue;
                preparedAutoImports.Add(entry);
            }
    }

    internal ProjectSnapshot Project(ulong handle)
    {
        foreach (var project in Snapshot.Projects)
            if (project.ApiHandle == handle)
                return project;
        throw new ApiException($"project {handle} not found");
    }
    internal CompilerProgram Program(ulong handle) => Project(handle).Program ?? throw new ApiException("project has no program");
    internal (ulong Id, ulong Project) Register(Symbol symbol, ulong project)
    {
        if (project == 0) throw new ArgumentException("A symbol requires a canonical project", nameof(project));
        lock (sync)
        {
            ulong id = (ulong)symbol.Id;
            if (!symbols.TryGetValue(id, out var existing)) symbols.Add(id, existing = (symbol, project));
            else if (!ReferenceEquals(existing.Symbol, symbol)) throw new InvalidOperationException("Duplicate symbol identity");
            return (id, existing.Project);
        }
    }
    private ProjectRegistry Registry(ulong id)
    {
        if (id == 0) throw new ApiException("empty project ID");
        if (!projects.TryGetValue(id, out var registry)) projects.Add(id, registry = new());
        return registry;
    }
    internal uint Register(Type type, ulong project)
    {
        lock (sync)
        {
            var types = Registry(project).Types;
            if (types.TryGetValue(type.Id, out var existing) && !ReferenceEquals(type, existing))
                throw new InvalidOperationException("Duplicate type identity");
            types[type.Id] = type; return type.Id;
        }
    }
    internal uint Register(Signature signature, ulong project)
    {
        lock (sync)
        {
            var signatures = Registry(project).Signatures;
            if (signatures.TryGetValue(signature.Id, out var existing) && !ReferenceEquals(signature, existing))
                throw new InvalidOperationException("Duplicate signature identity");
            signatures[signature.Id] = signature; return signature.Id;
        }
    }
    internal (Symbol Symbol, ulong Project) Symbol(ulong id)
    {
        if (id == 0) throw new ApiException("empty symbol handle");
        lock (sync) return symbols.TryGetValue(id, out var symbol) ? symbol : throw new ApiException($"symbol handle {id} not found in snapshot registry");
    }
    internal Type Type(ulong project, uint id)
    {
        if (id == 0) throw new ApiException("empty type handle");
        if (project == 0) throw new ApiException($"empty project ID for type handle {id}");
        lock (sync)
        {
            if (!projects.TryGetValue(project, out var registry))
                throw new ApiException($"type handle {id} not found (no registry for project {project})");
            return registry.Types.TryGetValue(id, out var type) ? type
                : throw new ApiException($"type handle {id} not found in project registry");
        }
    }
    internal Signature Signature(ulong project, ulong id)
    {
        if (id == 0) throw new ApiException("empty signature handle");
        if (project == 0) throw new ApiException($"empty project ID for signature handle {id}");
        lock (sync)
        {
            if (!projects.TryGetValue(project, out var registry))
                throw new ApiException($"signature handle {id} not found (no registry for project {project})");
            return registry.Signatures.TryGetValue(id, out var signature) ? signature
                : throw new ApiException($"signature handle {id} not found in project registry");
        }
    }
    internal async ValueTask<AstNodeIndexTable> NodeTableAsync(SourceFileNode source, CancellationToken cancellation)
    {
        lock (sync) if (nodeTables.TryGetValue(source, out var existing)) return existing;
        var table = await AstEncoder.GetNodeIndexTableAsync(source, cancellation).ConfigureAwait(false);
        lock (sync) nodeTables[source] = table;
        return table;
    }
    internal static SourceFileNode? SourceFileOf(SyntaxNode node)
    {
        SyntaxNode? current = node;
        while (current.Parent is { } parent) current = parent;
        return current as SourceFileNode;
    }
    internal static SourceFileNode? SymbolOwnerFile(Symbol symbol)
    {
        if ((symbol.Flags & SymbolFlags.Transient) != 0) return null;
        var current = symbol;
        if (current.Declarations.Count == 0)
        {
            if ((current.Flags & SymbolFlags.Prototype) == 0 || current.Parent is null) return null;
            current = current.Parent;
            if ((current.Flags & SymbolFlags.Transient) != 0 || current.Declarations.Count == 0) return null;
        }
        if (current.Declarations[0] is not { } declaration) return null;
        return SourceFileOf(declaration);
    }
    internal async ValueTask<Utf8String> NodeHandleAsync(SyntaxNode node, CancellationToken cancellation)
    {
        var file = SourceFileOf(node) ?? throw new ApiException("node has no source file");
        uint index = (await NodeTableAsync(file, cancellation).ConfigureAwait(false)).GetIndex(node);
        if (index == 0) throw new ApiException("node is not in the source file index");
        return Utf8String.Format(index) + "."u8 + Utf8String.Format((uint)node.Kind) + ".#"u8
            + Utf8String.Format(file.NodeId) + "."u8 + Snapshot.Host.Path(file.FileName);
    }
    internal async ValueTask<SyntaxNode> ResolveNodeAsync(CompilerProgram program, Utf8String handle, CancellationToken cancellation)
    {
        int first = handle.IndexOf((byte)'.');
        if (first < 0) throw new ApiException($"invalid node handle \"{handle}\"");
        if (!Utf8Parser.TryParse(handle.Span[..first], out uint index, out int consumed) || consumed != first)
            throw new ApiException($"invalid node handle \"{handle}\"");
        var fileText = handle[(first + 1)..];
        if (fileText.Length < 2 || fileText[0] != '#'
            || !Utf8Parser.TryParse(fileText[1..], out ulong nodeId, out int fileConsumed) || fileConsumed != fileText.Length - 1 || nodeId == 0)
            throw new ApiException($"invalid node handle \"{handle}\"");
        var file = program.GetFileByNodeId(nodeId)?.Syntax;
        if (file is null)
            throw new ApiException($"node handle \"{handle}\" could not be resolved (file may not be loaded or handle may be stale)");
        var node = (await NodeTableAsync(file, cancellation).ConfigureAwait(false)).GetNode(index);
        return node ?? throw new ApiException($"node handle \"{handle}\" could not be resolved (file may not be loaded or handle may be stale)");
    }
}
