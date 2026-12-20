using System.Runtime.CompilerServices;
using System.Text.Json;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Projects;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Api;

internal readonly record struct ApiSymbolReference(int Kind, ApiSourceFileDescriptor? File, ulong Snapshot, ulong Project, ulong Id)
{
    internal static ApiSymbolReference Read(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new ApiException("symbol reference: expected object", true);
        int kind = ApiJson.Int32(value, "kind"u8);
        ApiSourceFileDescriptor? file = null;
        if (ApiJson.Get(value, "file"u8) is { ValueKind: JsonValueKind.Object } fileValue)
            file = ApiSession.ReadSourceFileDescriptor(fileValue);
        ulong snapshot = ApiJson.UInt64(value, "snapshot"u8);
        ulong project = ApiJson.UInt64(value, "project"u8);
        ulong id = ApiJson.UInt64(value, "id"u8);
        return new(kind, file, snapshot, project, id);
    }
}

internal sealed class ApiResolvedSymbol : IAsyncDisposable
{
    private readonly ApiSession.SnapshotPin? pin;
    private readonly ApiSourceFileLease? lease;
    internal Symbol Symbol { get; }
    internal ApiSnapshotData? Data { get; }
    internal ulong Project { get; }
    internal ApiResolvedSymbol(Symbol symbol, ApiSnapshotData? data, ulong project, ApiSession.SnapshotPin? pin, ApiSourceFileLease? lease)
    {
        Symbol = symbol; Data = data; Project = project; this.pin = pin; this.lease = lease;
    }
    public async ValueTask DisposeAsync()
    {
        if (lease is not null) await lease.DisposeAsync().ConfigureAwait(false);
        if (pin is not null) await pin.DisposeAsync().ConfigureAwait(false);
    }
}

public sealed partial class ApiSession
{
    private static readonly ConditionalWeakTable<SourceFileNode, Dictionary<ulong, Symbol>> fileSymbolIndexes = new();

    internal static Dictionary<ulong, Symbol> SourceFileSymbolIndex(SourceFileNode source)
    {
        if (fileSymbolIndexes.TryGetValue(source, out var existing))
            return existing;
        var index = new Dictionary<ulong, Symbol>();
        void Add(Symbol? symbol)
        {
            if (symbol is null || (symbol.Flags & SymbolFlags.Transient) != 0) return;
            ulong id = (ulong)symbol.Id;
            if (!index.TryAdd(id, symbol)) return;
            Add(symbol.Parent);
            Add(symbol.ExportSymbol);
            foreach (var child in symbol.Members.Values) Add(child);
            foreach (var child in symbol.Exports.Values) Add(child);
        }
        var nodes = AstEncoder.GetNodeIndexTableAsync(source).AsTask().GetAwaiter().GetResult().Nodes;
        foreach (var node in nodes)
        {
            if (node is null) continue;
            Add(node.BindingSymbol);
            Add(node.BindingLocalSymbol);
            if (node.BindingLocals is { } locals)
                foreach (var symbol in locals.Values)
                    Add(symbol);
        }
        Add(source.BindingSymbol);
        foreach (var symbol in source.BindingSymbol?.Exports.Values ?? []) Add(symbol);
        return fileSymbolIndexes.GetValue(source, _ => index);
    }

    private async ValueTask<ApiResolvedSymbol> ResolveStoredSymbolReferenceAsync(ApiSymbolReference reference, CancellationToken cancellation)
    {
        switch (reference.Kind)
        {
            case 0:
                if (reference.File is not { } descriptor || reference.Snapshot != 0 || reference.Project != 0)
                    throw new ApiException("invalid file symbol reference");
                var lease = await AcquireCachedSourceFileAsync(descriptor).ConfigureAwait(false);
                try
                {
                    if (!SourceFileSymbolIndex(lease.Source).TryGetValue(reference.Id, out var fileSymbol))
                        throw new ApiException($"symbol {reference.Id} not found in source file");
                    return new(fileSymbol, null, 0, null, lease);
                }
                catch
                {
                    await lease.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            case 1:
                if (reference.File is not null || reference.Snapshot == 0 || reference.Project == 0)
                    throw new ApiException("invalid snapshot symbol reference");
                var pin = Pin(reference.Snapshot);
                try
                {
                    var (symbol, project) = pin.Data.Symbol(reference.Id);
                    return new(symbol, pin.Data, reference.Project, pin, null);
                }
                catch
                {
                    await pin.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            default:
                throw new ApiException($"invalid symbol reference kind {reference.Kind}");
        }
    }

    private static async ValueTask<Symbol> ResolveCheckerSymbolAsync(ApiSymbolReference reference, ApiSnapshotData data,
        ulong requestSnapshot, ulong requestProject, CompilerProgram program, CancellationToken cancellation)
    {
        switch (reference.Kind)
        {
            case 1:
                if (reference.Snapshot != requestSnapshot || reference.File is not null)
                    throw new ApiException("snapshot symbol reference does not match the requested checker");
                return data.Symbol(reference.Id).Symbol;
            case 0:
                if (reference.File is not { } descriptor || reference.Snapshot != 0 || reference.Project != 0)
                    throw new ApiException("invalid file symbol reference");
                var file = program.GetFileByPath(descriptor.Path)?.Syntax;
                if (file is null || !SourceFileDescriptorEquals(data.Owner.CreateDescriptor(file), descriptor))
                    throw new ApiException("source file is not part of the requested program");
                if (!SourceFileSymbolIndex(file).TryGetValue(reference.Id, out var symbol))
                    throw new ApiException($"symbol handle {reference.Id} not found in source file");
                return symbol;
            default:
                throw new ApiException($"invalid symbol reference kind {reference.Kind}");
        }
    }

    private static bool SourceFileDescriptorEquals(ApiSourceFileDescriptor left, ApiSourceFileDescriptor right) =>
        left.FileName == right.FileName && left.Path == right.Path && left.Hash == right.Hash
        && left.ParseOptionsKey == right.ParseOptionsKey && left.ScriptKind == right.ScriptKind && left.NodeId == right.NodeId;
}
