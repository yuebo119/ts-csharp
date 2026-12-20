using System.Globalization;
using System.IO.Hashing;
using System.Text.Json;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Api;

internal readonly record struct ApiSourceFileDescriptor(
    Utf8String FileName,
    Utf8String Path,
    UInt128 Hash,
    int ParseOptionsKey,
    ScriptKind ScriptKind,
    ulong NodeId)
{
    internal string ContentHash => Hash.ToString("x32", CultureInfo.InvariantCulture);

    internal static bool IsValidScriptKind(ScriptKind kind) => kind is
        ScriptKind.JS or ScriptKind.JSX or ScriptKind.TS or ScriptKind.TSX or ScriptKind.JSON;
}

internal readonly record struct ApiSourceFileKey(
    Utf8String FileName,
    Utf8String Path,
    UInt128 Hash,
    int ParseOptionsKey,
    ScriptKind ScriptKind);

internal sealed class ApiSourceFileEntry
{
    internal readonly ApiSourceFileDescriptor Descriptor;
    internal readonly WeakReference<SourceFileNode> Weak;
    internal SourceFileNode? Strong;
    internal int LeaseCount;
    internal string NodeIdText;

    internal ApiSourceFileEntry(ApiSourceFileDescriptor descriptor, SourceFileNode source, string nodeIdText)
    {
        Descriptor = descriptor;
        Weak = new(source);
        NodeIdText = nodeIdText;
    }

    internal SourceFileNode? Target => Strong ?? (Weak.TryGetTarget(out var source) ? source : null);
}

internal sealed class ApiSourceFileLease(ApiSourceFileEntry entry, Func<ApiSourceFileEntry, ValueTask> release) : IAsyncDisposable
{
    private int released;
    internal ApiSourceFileEntry Entry { get; } = entry;
    internal SourceFileNode Source => Entry.Target ?? throw new InvalidOperationException("Source file lease has no source");
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref released, 1) != 0)
            return default;
        return release(Entry);
    }
}

public sealed partial class ApiSession
{
    private readonly object sourceCacheSync = new();
    private readonly Dictionary<ApiSourceFileKey, ApiSourceFileEntry> sourceCache = [];
    private readonly Dictionary<ulong, ApiSourceFileEntry> sourceLeases = [];
    private ulong nextSourceLeaseId;

    internal ApiSourceFileDescriptor CreateDescriptor(SourceFileNode source) => new(
        CompilerPath.NormalizeSlashes(source.FileName),
        host.Path(CompilerPath.NormalizeSlashes(source.FileName)),
        XxHash128.HashToUInt128(source.Source.Bytes.Span),
        (source.JsxExternalModule ? 1 : 0) | (source.ForceExternalModule ? 2 : 0),
        source.ScriptKind,
        source.NodeId);

    private static ApiSourceFileKey Key(ApiSourceFileDescriptor descriptor) =>
        new(descriptor.FileName, descriptor.Path, descriptor.Hash, descriptor.ParseOptionsKey, descriptor.ScriptKind);

    internal ApiSourceFileEntry RegisterSourceFile(SourceFileNode source)
    {
        var descriptor = CreateDescriptor(source);
        var key = Key(descriptor);
        lock (sourceCacheSync)
        {
            if (!sourceCache.TryGetValue(key, out var entry))
                sourceCache.Add(key, entry = new(descriptor, source, descriptor.NodeId.ToString(CultureInfo.InvariantCulture)));
            else if (entry.Target is { } existing && !ReferenceEquals(existing, source) && entry.LeaseCount == 0)
                sourceCache[key] = entry = new(descriptor, source, descriptor.NodeId.ToString(CultureInfo.InvariantCulture));
            return entry;
        }
    }

    private ApiSourceFileKey ParseSourceFileKey(ApiSourceFileDescriptor descriptor)
    {
        if (descriptor.ParseOptionsKey is < 0 or > 3)
            throw new ApiException($"invalid source file descriptor: invalid parse options key \"{descriptor.ParseOptionsKey}\"");
        if (!ApiSourceFileDescriptor.IsValidScriptKind(descriptor.ScriptKind))
            throw new ApiException($"invalid source file descriptor: invalid script kind {(int)descriptor.ScriptKind}");
        return Key(descriptor);
    }

    private async ValueTask<ApiSourceFileLease> AcquireCachedSourceFileAsync(ApiSourceFileDescriptor descriptor)
    {
        var key = ParseSourceFileKey(descriptor);
        SourceFileNode? source = null;
        ApiSourceFileEntry? entry = null;
        lock (sourceCacheSync)
        {
            if (sourceCache.TryGetValue(key, out entry) && entry.Target is { } target)
                source = target;
            else if (entry is not null)
            {
                sourceCache.Remove(key);
                entry = null;
            }
        }
        if (source is null || entry is null)
            throw new ApiException("source file is not available");
        if (!DescriptorEquals(CreateDescriptor(source), descriptor))
            throw new ApiException("source file descriptor no longer identifies the cached source file");
        lock (sourceCacheSync)
        {
            entry.LeaseCount++;
            entry.Strong = source;
        }
        return new ApiSourceFileLease(entry, ReleaseEntryAsync);
    }

    private ulong RetainCachedSourceFile(ApiSourceFileDescriptor descriptor)
    {
        var key = ParseSourceFileKey(descriptor);
        lock (sourceCacheSync)
        {
            if (!sourceCache.TryGetValue(key, out var entry) || entry.Target is not { } source)
                throw new ApiException("source file is not available");
            if (!DescriptorEquals(CreateDescriptor(source), descriptor))
                throw new ApiException("source file descriptor no longer identifies the cached source file");
            entry.LeaseCount++;
            entry.Strong = source;
            ulong id = ++nextSourceLeaseId;
            sourceLeases.Add(id, entry);
            return id;
        }
    }

    private bool IsSourceInSnapshot(SourceFileNode source)
    {
        ApiSnapshotData[] active;
        lock (sync) active = snapshots.Values.ToArray();
        foreach (var data in active)
            foreach (var project in data.Snapshot.Projects)
                if (project.Program is { } program && program.SourceFiles.Any(file => ReferenceEquals(file.Syntax, source)))
                    return true;
        return false;
    }

    private ulong RegisterSourceFileLease(ApiSourceFileEntry entry)
    {
        lock (sourceCacheSync)
        {
            entry.LeaseCount++;
            entry.Strong = entry.Target ?? throw new ApiException("source file is not available");
            ulong id = ++nextSourceLeaseId;
            sourceLeases.Add(id, entry);
            return id;
        }
    }

    private (ulong Id, ApiSourceFileEntry Entry) AcquireSourceFileForApi(SourceFileNode source)
    {
        ApiSourceFileEntry entry;
        lock (sourceCacheSync)
        {
            var descriptor = CreateDescriptor(source);
            var key = Key(descriptor);
            if (!sourceCache.TryGetValue(key, out entry!) || entry.Target is not { } target || !ReferenceEquals(target, source))
                sourceCache[key] = entry = new(descriptor, source, descriptor.NodeId.ToString(CultureInfo.InvariantCulture));
            entry.LeaseCount++;
            entry.Strong = source;
            ulong id = ++nextSourceLeaseId;
            sourceLeases.Add(id, entry);
            return (id, entry);
        }
    }

    private async ValueTask ReleaseEntryAsync(ApiSourceFileEntry entry)
    {
        SourceFileNode? source = null;
        lock (sourceCacheSync)
        {
            entry.LeaseCount--;
            if (entry.LeaseCount <= 0)
            {
                entry.LeaseCount = 0;
                source = entry.Target;
                entry.Strong = null;
            }
        }
        if (entry.LeaseCount == 0 && (source is null || !IsSourceInSnapshot(source)))
        {
            lock (sourceCacheSync) sourceCache.Remove(Key(entry.Descriptor));
            if (source is not null) host.ForgetParsedSource(source);
        }
        await Task.CompletedTask;
    }

    private async ValueTask ReleaseSourceFileLeaseAsync(ulong id)
    {
        ApiSourceFileEntry? entry;
        SourceFileNode? source = null;
        lock (sourceCacheSync)
        {
            if (!sourceLeases.Remove(id, out entry))
                throw new ApiException($"source file lease {id} not found");
            entry.LeaseCount--;
            if (entry.LeaseCount <= 0)
            {
                entry.LeaseCount = 0;
                source = entry.Target;
                entry.Strong = null;
            }
        }
        if (entry.LeaseCount == 0 && (source is null || !IsSourceInSnapshot(source)))
        {
            lock (sourceCacheSync) sourceCache.Remove(Key(entry.Descriptor));
            if (source is not null) host.ForgetParsedSource(source);
        }
        await Task.CompletedTask;
    }

    private static bool DescriptorEquals(ApiSourceFileDescriptor left, ApiSourceFileDescriptor right) =>
        left.FileName == right.FileName && left.Path == right.Path && left.Hash == right.Hash
        && left.ParseOptionsKey == right.ParseOptionsKey && left.ScriptKind == right.ScriptKind && left.NodeId == right.NodeId;

    internal static ApiSourceFileDescriptor ReadSourceFileDescriptor(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new ApiException("source file descriptor: expected object", true);
        Utf8String fileName = ApiJson.String(value, "fileName"u8);
        Utf8String path = ApiJson.String(value, "path"u8);
        Utf8String hashText = ApiJson.String(value, "contentHash"u8);
        Utf8String parseOptionsKeyText = ApiJson.String(value, "parseOptionsKey"u8);
        if (hashText.Length != 32)
            throw new ApiException("invalid source file descriptor: content hash must contain 32 hexadecimal digits");
        if (!UInt128.TryParse(hashText.Span, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hash))
            throw new ApiException("invalid source file descriptor: invalid content hash");
        if (!int.TryParse(parseOptionsKeyText.Span, NumberStyles.None, CultureInfo.InvariantCulture, out int parseOptionsKey)
            || parseOptionsKey < 0 || parseOptionsKey > 3)
            throw new ApiException($"invalid source file descriptor: invalid parse options key \"{parseOptionsKeyText}\"");
        if (!ApiJson.Get(value, "scriptKind"u8).TryGetInt32(out int scriptKindValue))
            throw new ApiException("source file descriptor: expected scriptKind", true);
        var scriptKind = (ScriptKind)scriptKindValue;
        if (!ApiSourceFileDescriptor.IsValidScriptKind(scriptKind))
            throw new ApiException($"invalid source file descriptor: invalid script kind {(int)scriptKind}");
        Utf8String nodeIdText = ApiJson.String(value, "nodeId"u8);
        if (!ulong.TryParse(nodeIdText.Span, NumberStyles.None, CultureInfo.InvariantCulture, out ulong nodeId) || nodeId == 0)
            throw new ApiException("invalid source file descriptor: invalid node ID");
        return new(fileName, path, hash, parseOptionsKey, scriptKind, nodeId);
    }

    internal static void WriteSourceFileDescriptor(Utf8JsonWriter writer, ApiSourceFileDescriptor descriptor)
    {
        writer.WriteStartObject();
        ApiJson.String(writer, "fileName"u8, descriptor.FileName);
        ApiJson.String(writer, "path"u8, descriptor.Path);
        ApiJson.String(writer, "contentHash"u8, Utf8String.FromString(descriptor.ContentHash));
        ApiJson.String(writer, "parseOptionsKey"u8, Utf8String.FromString(descriptor.ParseOptionsKey.ToString(CultureInfo.InvariantCulture)));
        writer.WriteNumber("scriptKind"u8, (int)descriptor.ScriptKind);
        ApiJson.String(writer, "nodeId"u8, Utf8String.FromString(descriptor.NodeId.ToString(CultureInfo.InvariantCulture)));
        writer.WriteEndObject();
    }

    private async ValueTask<Utf8String> ApiNodeHandleAsync(SyntaxNode node, CancellationToken cancellation)
    {
        var file = ApiSnapshotData.SourceFileOf(node) ?? throw new ApiException("node has no source file");
        uint index = (await AstEncoder.GetNodeIndexTableAsync(file, cancellation).ConfigureAwait(false)).GetIndex(node);
        if (index == 0) throw new ApiException("node is not in the source file index");
        return Utf8String.Format(index) + "."u8 + Utf8String.Format((uint)node.Kind) + ".#"u8
            + Utf8String.Format(file.NodeId) + "."u8 + host.Path(file.FileName);
    }

    private async ValueTask<RpcResponse?> SourceFileRequestAsync(Utf8String method, JsonElement parameters, CancellationToken cancellation)
    {
        if (method == "releaseSourceFile"u8)
        {
            ulong id = ApiJson.UInt64(parameters, "lease"u8);
            if (id == 0) throw new ApiException("empty source file lease");
            await ReleaseSourceFileLeaseAsync(id).ConfigureAwait(false);
            return RpcResponse.Boolean(true);
        }
        if (method == "retainSourceFile"u8)
        {
            var descriptor = ReadSourceFileDescriptor(ApiJson.Get(parameters, "file"u8));
            ulong id = RetainCachedSourceFile(descriptor);
            return RpcResponse.Json(writer => { writer.WriteStartObject(); writer.WriteNumber("lease"u8, id); writer.WriteEndObject(); });
        }
        if (method == "getCachedSourceFile"u8)
        {
            var descriptor = ReadSourceFileDescriptor(ApiJson.Get(parameters, "file"u8));
            await using var lease = await AcquireCachedSourceFileAsync(descriptor).ConfigureAwait(false);
            var source = lease.Source;
            return await EncodeAsync(source, new AstEncodingOptions
            {
                Path = host.Path(source.FileName),
                ParseOptions = new(source.FileName, source.ScriptKind)
            }, cancellation).ConfigureAwait(false);
        }
        if (method == "getSymbolOfDeclaration"u8)
        {
            var descriptor = ReadSourceFileDescriptor(ApiJson.Get(parameters, "file"u8));
            await using var lease = await AcquireCachedSourceFileAsync(descriptor).ConfigureAwait(false);
            uint index = ApiJson.UInt32(parameters, "index"u8);
            var table = await AstEncoder.GetNodeIndexTableAsync(lease.Source, cancellation).ConfigureAwait(false);
            if (index == 0 || index >= table.Nodes.Count)
                throw new ApiException($"declaration node index {index} is out of range");
            var node = table.GetNode(index) ?? throw new ApiException($"node index {index} is not a node");
            var symbol = node.BindingSymbol;
            if (symbol is null) return RpcResponse.Null;
            return await FileSymbolResponseAsync(symbol, cancellation).ConfigureAwait(false);
        }
        return null;
    }

    private async ValueTask<RpcResponse> FileSymbolResponseAsync(Symbol symbol, CancellationToken cancellation)
    {
        var ownerFile = ApiSnapshotData.SymbolOwnerFile(symbol)
            ?? throw new ApiException($"{symbol.Name} is not a file-owned symbol");
        var descriptor = CreateDescriptor(ownerFile);
        RegisterSourceFile(ownerFile);
        var declarations = new List<Utf8String>(symbol.Declarations.Count);
        foreach (var declaration in symbol.Declarations)
            declarations.Add(await ApiNodeHandleAsync(declaration, cancellation).ConfigureAwait(false));
        var value = symbol.ValueDeclaration is { } node ? await ApiNodeHandleAsync(node, cancellation).ConfigureAwait(false) : default;
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("reference"u8);
            writer.WriteStartObject();
            writer.WriteNumber("kind"u8, 0);
            writer.WritePropertyName("file"u8);
            WriteSourceFileDescriptor(writer, descriptor);
            writer.WriteNumber("id"u8, symbol.Id);
            writer.WriteEndObject();
            ApiJson.String(writer, "name"u8, Symbol.EscapeName(symbol.Name));
            writer.WriteNumber("flags"u8, (uint)symbol.Flags);
            if (symbol.CheckFlags != 0) writer.WriteNumber("checkFlags"u8, (uint)symbol.CheckFlags);
            if (declarations.Count > 0) ApiJson.Strings(writer, "declarations"u8, declarations);
            if (!value.IsEmpty) ApiJson.String(writer, "valueDeclaration"u8, value);
            if (symbol.Parent is { } parent)
            {
                writer.WritePropertyName("parent"u8);
                ApiSnapshotData.WriteCompactSymbolReference(writer, parent);
            }
            if (symbol.ExportSymbol is { } export)
            {
                writer.WritePropertyName("exportSymbol"u8);
                ApiSnapshotData.WriteCompactSymbolReference(writer, export);
            }
            writer.WriteEndObject();
        });
    }
}
