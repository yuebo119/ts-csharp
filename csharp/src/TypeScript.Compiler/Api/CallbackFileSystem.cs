using System.Globalization;
using System.Text.Json;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Api;

/// <summary>Routes selected filesystem operations to an API client.</summary>
public sealed class CallbackFileSystem : IFileSystem, ICompilerSourceProvider
{
    private readonly IFileSystem host;
    private readonly HashSet<Utf8String> callbacks;
    private readonly HashSet<Utf8String> errorCallbacks;
    private readonly bool realpathIdentity, fakeStat, writeFileNoop, removeFileNoop;
    private readonly Func<Utf8String, ReadOnlyMemory<byte>, CancellationToken, ValueTask<ReadOnlyMemory<byte>>> call;

    private static readonly Utf8String[] CallbackNames =
        ["readFile"u8, "fileExists"u8, "directoryExists"u8, "getAccessibleEntries"u8,
         "realpath"u8, "stat"u8, "writeFile"u8, "removeFile"u8];

    private static bool IsCallbackName(Utf8String name) => Array.IndexOf(CallbackNames, name) >= 0;

    public CallbackFileSystem(IFileSystem host, IEnumerable<Utf8String> callbacks,
        Func<Utf8String, ReadOnlyMemory<byte>, CancellationToken, ValueTask<ReadOnlyMemory<byte>>> call)
    {
        this.host = host; this.call = call;
        this.callbacks = []; errorCallbacks = [];
        bool realpathIdentity = false, fakeStat = false, writeFileNoop = false, removeFileNoop = false;
        foreach (var option in callbacks)
        {
            if (option.EndsWith(":error"u8, StringComparison.Ordinal))
            {
                var name = option[..^":error".Length];
                if (!IsCallbackName(name)) throw new ArgumentException($"unknown callback name: {name}", nameof(callbacks));
                errorCallbacks.Add(name);
                continue;
            }
            if (option == "realpath:identity"u8) { realpathIdentity = true; continue; }
            if (option == "stat:fakeStat"u8) { fakeStat = true; continue; }
            if (option == "writeFile:noop"u8) { writeFileNoop = true; continue; }
            if (option == "removeFile:noop"u8) { removeFileNoop = true; continue; }
            if (!IsCallbackName(option)) throw new ArgumentException($"unknown callback name: {option}", nameof(callbacks));
            this.callbacks.Add(option);
        }
        this.realpathIdentity = realpathIdentity; this.fakeStat = fakeStat;
        this.writeFileNoop = writeFileNoop; this.removeFileNoop = removeFileNoop;
    }

    public bool CaseSensitive => host.CaseSensitive;

    private ReadOnlyMemory<byte> Call(Utf8String name, RpcResponse parameters) =>
        call(name, parameters.Data, RpcConnection.RequestCancellation).AsTask().GetAwaiter().GetResult();

    private sealed class CallbackResponse : IDisposable
    {
        internal string Kind { get; }
        internal JsonElement Value { get; }
        private readonly JsonDocument? document;
        internal CallbackResponse(string kind, JsonElement value, JsonDocument? document)
        { Kind = kind; Value = value; this.document = document; }
        public void Dispose() => document?.Dispose();
    }

    private CallbackResponse Decode(Utf8String name, ReadOnlyMemory<byte> result)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(result, new() { MaxDepth = int.MaxValue }); }
        catch (JsonException error) { throw new InvalidOperationException($"invalid {name} callback response: {error.Message}", error); }
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("kind"u8, out var kindValue) || kindValue.ValueKind != JsonValueKind.String)
        {
            document.Dispose();
            throw new InvalidOperationException("filesystem callback response is missing a kind");
        }
        var kind = ApiJson.String(kindValue);
        if (kind == "error"u8)
        {
            document.Dispose();
            throw new InvalidOperationException($"filesystem callback returned serverFS.error: {name}");
        }
        return new(kind.ToString(), root.TryGetProperty("value"u8, out var value) ? value.Clone() : default, document);
    }

    private void PanicIfError(Utf8String name)
    {
        if (errorCallbacks.Contains(name))
            throw new InvalidOperationException($"filesystem operation configured with serverFS.error: {name}");
    }

    private CallbackResponse? Request(Utf8String name, Utf8String path)
    {
        PanicIfError(name);
        if (!callbacks.Contains(name)) return null;
        return Decode(name, Call(name, RpcResponse.String(path)));
    }

    private static InvalidOperationException InvalidKind(Utf8String name, string kind) =>
        new($"invalid {name} callback response kind: {kind}");

    private bool BoolValue(CallbackResponse response, Utf8String name) =>
        response.Value.ValueKind == JsonValueKind.True ? true
        : response.Value.ValueKind == JsonValueKind.False ? false
        : throw new InvalidOperationException($"invalid {name} callback response value");

    private static Utf8String StringValue(CallbackResponse response, Utf8String name) =>
        response.Value.ValueKind == JsonValueKind.String ? ApiJson.String(response.Value)
        : throw new InvalidOperationException($"invalid {name} callback response value");

    public byte[]? ReadFile(Utf8String path)
    {
        using var response = Request("readFile"u8, path);
        if (response is null) return host.ReadFile(path);
        return response.Kind switch
        {
            "value" => StringValue(response, "readFile"u8).Span.ToArray(),
            "missing" => null,
            "useOS" => host.ReadFile(path),
            _ => throw InvalidKind("readFile"u8, response.Kind),
        };
    }

    public CompilerSource? ReadSource(Utf8String path)
    {
        using var response = Request("readFile"u8, path);
        if (response is null)
            return host is ICompilerSourceProvider source ? source.ReadSource(path)
                : host.ReadFile(path) is { } bytes ? new(new(SourceEncoding.DecodeBytes(bytes)), ScriptKind.Unknown) : null;
        return response.Kind switch
        {
            "value" => new(new(StringValue(response, "readFile"u8)), ScriptKind.Unknown),
            "missing" => null,
            "useOS" => host is ICompilerSourceProvider source ? source.ReadSource(path)
                : host.ReadFile(path) is { } bytes ? new(new(SourceEncoding.DecodeBytes(bytes)), ScriptKind.Unknown) : null,
            _ => throw InvalidKind("readFile"u8, response.Kind),
        };
    }

    public bool FileExists(Utf8String path)
    {
        using var response = Request("fileExists"u8, path);
        if (response is null) return host.FileExists(path);
        return response.Kind switch
        {
            "value" => BoolValue(response, "fileExists"u8),
            "useOS" => host.FileExists(path),
            _ => throw InvalidKind("fileExists"u8, response.Kind),
        };
    }

    public bool DirectoryExists(Utf8String path)
    {
        using var response = Request("directoryExists"u8, path);
        if (response is null) return host.DirectoryExists(path);
        return response.Kind switch
        {
            "value" => BoolValue(response, "directoryExists"u8),
            "useOS" => host.DirectoryExists(path),
            _ => throw InvalidKind("directoryExists"u8, response.Kind),
        };
    }

    public DirectoryEntries GetAccessibleEntries(Utf8String path)
    {
        using var response = Request("getAccessibleEntries"u8, path);
        if (response is null) return host.GetAccessibleEntries(path);
        if (response.Kind == "useOS") return host.GetAccessibleEntries(path);
        if (response.Kind != "value" || response.Value.ValueKind != JsonValueKind.Object) throw InvalidKind("getAccessibleEntries"u8, response.Kind);
        var files = ApiJson.Strings(response.Value, "files"u8);
        var directories = ApiJson.Strings(response.Value, "directories"u8);
        var symlinksElement = ApiJson.Get(response.Value, "symlinks"u8);
        IReadOnlySet<Utf8String>? symlinks = symlinksElement.ValueKind == JsonValueKind.Array
            ? ApiJson.Array(symlinksElement).Select(ApiJson.String).ToHashSet() : null;
        return new(files, directories, symlinks);
    }

    public Utf8String RealPath(Utf8String path)
    {
        using var response = Request("realpath"u8, path);
        if (response is not null)
        {
            return response.Kind switch
            {
                "value" => CompilerPath.Resolve(CompilerPath.DirectoryName(path), StringValue(response, "realpath"u8)),
                "identity" => path,
                "useOS" => host.RealPath(path),
                _ => throw InvalidKind("realpath"u8, response.Kind),
            };
        }
        return realpathIdentity ? path : host.RealPath(path);
    }

    public FileEntry? Stat(Utf8String path)
    {
        using var response = Request("stat"u8, path);
        if (response is not null)
        {
            return response.Kind switch
            {
                "value" => ParseStat(path, response),
                "missing" => null,
                "fakeStat" => FakeStatForPath(path),
                "useOS" => host.Stat(path),
                _ => throw InvalidKind("stat"u8, response.Kind),
            };
        }
        return fakeStat ? FakeStatForPath(path) : host.Stat(path);
    }

    private FileEntry? FakeStatForPath(Utf8String path)
    {
        var name = CompilerPath.BaseName(path);
        if (DirectoryExists(path)) return new(name, true, 0, default);
        if (FileExists(path)) return new(name, false, 0, default);
        return null;
    }

    private static FileEntry ParseStat(Utf8String path, CallbackResponse response)
    {
        var value = response.Value;
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("mode"u8, out var modeElement) || !modeElement.TryGetUInt32(out uint mode)
            || !value.TryGetProperty("size"u8, out var sizeElement) || !sizeElement.TryGetInt64(out long size)
            || !value.TryGetProperty("mtime"u8, out var mtimeElement) || mtimeElement.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("invalid stat callback response value");
        var text = ApiJson.String(mtimeElement).ToString();
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var mtime))
            throw new InvalidOperationException("invalid stat callback response mtime");
        uint fileType = mode & 0xF000;
        bool directory = fileType == 0x4000, symlink = fileType == 0xA000;
        return new(CompilerPath.BaseName(path), directory, size, mtime.UtcDateTime, symlink);
    }

    public void WriteFile(Utf8String path, ReadOnlySpan<byte> contents)
    {
        PanicIfError("writeFile"u8);
        if (!callbacks.Contains("writeFile"u8))
        {
            if (!writeFileNoop) host.WriteFile(path, contents);
            return;
        }
        var data = new Utf8String(contents.ToArray());
        using var response = Decode("writeFile"u8, Call("writeFile"u8, RpcResponse.Json(writer =>
        {
            writer.WriteStartObject(); ApiJson.String(writer, "path"u8, path); ApiJson.String(writer, "data"u8, data); writer.WriteEndObject();
        })));
        switch (response.Kind)
        {
            case "value":
            case "noop":
                return;
            case "useOS":
                host.WriteFile(path, contents); return;
            default:
                throw InvalidKind("writeFile"u8, response.Kind);
        }
    }

    public void AppendFile(Utf8String path, ReadOnlySpan<byte> contents) => host.AppendFile(path, contents);

    public void Remove(Utf8String path)
    {
        PanicIfError("removeFile"u8);
        if (!callbacks.Contains("removeFile"u8))
        {
            if (!removeFileNoop) host.Remove(path);
            return;
        }
        using var response = Decode("removeFile"u8, Call("removeFile"u8, RpcResponse.String(path)));
        switch (response.Kind)
        {
            case "value":
            case "noop":
                return;
            case "useOS":
                host.Remove(path); return;
            default:
                throw InvalidKind("removeFile"u8, response.Kind);
        }
    }

    public void SetTimes(Utf8String path, DateTime accessTimeUtc, DateTime writeTimeUtc) => host.SetTimes(path, accessTimeUtc, writeTimeUtc);
}
