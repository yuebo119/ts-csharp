using System.Globalization;
using System.Text.Json;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Resolution;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Api;

internal sealed class ApiStaticResolutions(bool fallback, Dictionary<ApiStaticResolutionKey, ResolvedModule?> entries)
{
    internal bool Fallback { get; } = fallback;
    internal Dictionary<ApiStaticResolutionKey, ResolvedModule?> Entries { get; } = entries;

    internal (bool Found, ResolvedModule? Result) Lookup(Utf8String moduleName, Utf8String directoryKey, ReferenceResolutionMode mode)
    {
        ReadOnlySpan<ApiStaticResolutionKey> keys =
        [
            new(moduleName, directoryKey, mode, true, true),
            new(moduleName, directoryKey, 0, true, false),
            new(moduleName, default, mode, false, true),
            new(moduleName, default, 0, false, false)
        ];
        foreach (var key in keys)
            if (Entries.TryGetValue(key, out var result)) return (true, result);
        return (false, null);
    }
}

internal readonly record struct ApiStaticResolutionKey(
    Utf8String ModuleName, Utf8String Directory, ReferenceResolutionMode Mode, bool HasDirectory, bool HasMode);

internal sealed class ApiModuleResolverRegistration(ulong id, CompilerOptions compilerOptions, ApiStaticResolutions? resolutions, Utf8String callback)
{
    internal ulong Id { get; } = id;
    internal CompilerOptions CompilerOptions { get; } = compilerOptions;
    internal ApiStaticResolutions? Resolutions { get; } = resolutions;
    internal Utf8String Callback { get; } = callback;
}

internal sealed class ApiProgramResolutionContext(ulong id, ModuleResolverFactoryContext factoryContext, ulong registrationId, ModuleResolver baseResolver)
{
    internal ulong Id { get; } = id;
    internal ModuleResolverFactoryContext FactoryContext { get; } = factoryContext;
    internal Dictionary<ulong, ModuleResolver> Resolvers { get; } = new() { [registrationId] = baseResolver };
}

public sealed partial class ApiSession
{
    private readonly object moduleResolverSync = new();
    private readonly Dictionary<ulong, ApiModuleResolverRegistration> moduleResolvers = [];
    private readonly object programResolutionContextsSync = new();
    private readonly Dictionary<ulong, ApiProgramResolutionContext> programResolutionContexts = [];
    private ulong nextModuleResolverId;
    private ulong nextProgramResolutionContextId;

    private async ValueTask<RpcResponse?> ModuleResolverRequestAsync(Utf8String method, JsonElement parameters, CancellationToken cancellation)
    {
        if (method == "createModuleResolver"u8)
        {
            var options = ApiJson.CompilerOptions(ApiJson.Get(parameters, "compilerOptions"u8));
            var specValue = ApiJson.Get(parameters, "moduleResolutions"u8);
            ApiStaticResolutions? resolutions = null;
            if (specValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                resolutions = ReadStaticResolutions(specValue);
            var callback = ApiJson.String(parameters, "resolveModuleNameCallback"u8);
            ulong id;
            lock (moduleResolverSync)
            {
                id = ++nextModuleResolverId;
                moduleResolvers.Add(id, new ApiModuleResolverRegistration(id, options, resolutions, callback));
            }
            ulong responseId = id;
            return RpcResponse.Json(writer => writer.WriteNumberValue(responseId));
        }
        if (method == "releaseModuleResolver"u8)
        {
            ulong id = ApiJson.UInt64(parameters, "resolver"u8);
            lock (moduleResolverSync)
                if (!moduleResolvers.Remove(id)) throw new ApiException($"module resolver {id} not found");
            return RpcResponse.Null;
        }
        if (method == "resolveModuleName"u8)
        {
            var moduleName = ApiJson.String(parameters, "moduleName"u8);
            if (moduleName.IsEmpty) throw new ApiException("moduleName is empty");
            var mode = ReadResolutionMode(ApiJson.Get(parameters, "resolutionMode"u8));
            ulong snapshot = ApiJson.UInt64(parameters, "snapshot"u8);
            ulong inProgress = ApiJson.UInt64(parameters, "inProgressSnapshot"u8);
            if (snapshot != 0 && inProgress != 0) throw new ApiException("snapshot and inProgressSnapshot are mutually exclusive");
            ApiProgramResolutionContext? inProgressContext = null;
            if (inProgress != 0) inProgressContext = GetProgramResolutionContext(inProgress);
            var registration = LookupModuleResolver(ApiJson.UInt64(parameters, "resolver"u8));
            var directoryValue = ApiJson.Get(parameters, "containingDirectory"u8);
            var directory = CompilerPath.RemoveTrailingSeparator(NormalizePath(Document(directoryValue)));
            ApiSession.SnapshotPin? pin = null;
            try
            {
                if (snapshot != 0) pin = Pin(snapshot);
                ResolvedModule? resolved;
                IReadOnlyList<Utf8String>? trace;
                if (inProgressContext is not null)
                {
                    var resolver = ProgramResolutionResolver(inProgressContext, registration);
                    var result = await resolver.ResolveFromDirectoryAsync(moduleName, directory, mode, cancellation).ConfigureAwait(false);
                    resolved = result.IsResolved ? result : null;
                    trace = TraceStrings(result);
                }
                else
                {
                    (resolved, trace) = await ResolveModuleAsync(registration, moduleName, directory, mode, snapshot, 0,
                        snapshot == 0 ? null : pin?.Data, cancellation).ConfigureAwait(false);
                }
                return RpcResponse.Json(writer =>
                {
                    writer.WriteStartObject();
                    if (resolved is { IsResolved: true })
                    {
                        writer.WritePropertyName("resolvedModule"u8);
                        WriteResolvedModule(writer, resolved);
                    }
                    if (trace is { Count: > 0 }) WriteTrace(writer, trace);
                    writer.WriteEndObject();
                });
            }
            finally { if (pin is not null) await pin.DisposeAsync().ConfigureAwait(false); }
        }
        if (method == "resolveTypeReferenceDirective"u8)
        {
            var name = ApiJson.String(parameters, "typeReferenceDirectiveName"u8);
            if (name.IsEmpty) throw new ApiException("typeReferenceDirectiveName is empty");
            var containingValue = ApiJson.Get(parameters, "containingFile"u8);
            if (IsEmptyDocument(containingValue)) throw new ApiException("containingFile is empty");
            var mode = ReadResolutionMode(ApiJson.Get(parameters, "resolutionMode"u8));
            ulong snapshot = ApiJson.UInt64(parameters, "snapshot"u8);
            ulong inProgress = ApiJson.UInt64(parameters, "inProgressSnapshot"u8);
            if (snapshot != 0 && inProgress != 0) throw new ApiException("snapshot and inProgressSnapshot are mutually exclusive");
            ApiProgramResolutionContext? inProgressContext = null;
            if (inProgress != 0) inProgressContext = GetProgramResolutionContext(inProgress);
            var registration = LookupModuleResolver(ApiJson.UInt64(parameters, "resolver"u8));
            var containingFile = Document(containingValue);
            ApiSession.SnapshotPin? pin = null;
            try
            {
                if (snapshot != 0) pin = Pin(snapshot);
                var resolver = inProgressContext is not null ? ProgramResolutionResolver(inProgressContext, registration)
                    : CreateBaseResolver(registration.CompilerOptions, snapshot == 0 ? null : pin!.Data);
                var resolved = await resolver.ResolveAsync(name, containingFile, mode, typeReference: true, cancellation).ConfigureAwait(false);
                return RpcResponse.Json(writer =>
                {
                    writer.WriteStartObject();
                    if (resolved.IsResolved)
                    {
                        writer.WritePropertyName("resolvedTypeReferenceDirective"u8);
                        WriteResolvedModule(writer, resolved, typeReference: true);
                    }
                    var trace = TraceStrings(resolved);
                    if (trace is { Count: > 0 }) WriteTrace(writer, trace);
                    writer.WriteEndObject();
                });
            }
            finally { if (pin is not null) await pin.DisposeAsync().ConfigureAwait(false); }
        }
        return null;
    }

    private ApiProgramResolutionContext GetProgramResolutionContext(ulong id)
    {
        lock (programResolutionContextsSync)
            return programResolutionContexts.GetValueOrDefault(id) ?? throw new ApiException($"in-progress snapshot {id} not found");
    }

    private ModuleResolver ProgramResolutionResolver(ApiProgramResolutionContext context, ApiModuleResolverRegistration registration)
    {
        lock (context.Resolvers)
        {
            if (context.Resolvers.TryGetValue(registration.Id, out var existing)) return existing;
            var resolver = CreateProgramBaseResolver(context.FactoryContext, registration.CompilerOptions);
            context.Resolvers[registration.Id] = resolver;
            return resolver;
        }
    }

    private ProgramResolverFactory CreateProgramResolverFactory(ulong id)
    {
        var registration = LookupModuleResolver(id);
        if (!registration.Callback.IsEmpty && ClientCall is null) throw new ApiException("API connection is not initialized");
        return new ProgramResolverFactory(context =>
        {
            var baseResolver = CreateProgramBaseResolver(context, registration.CompilerOptions);
            ModuleResolver wrapper;
            Action? release = null;
            if (!registration.Callback.IsEmpty)
            {
                ulong contextId;
                lock (programResolutionContextsSync)
                {
                    contextId = ++nextProgramResolutionContextId;
                    programResolutionContexts.Add(contextId, new(contextId, context, registration.Id, baseResolver));
                }
                release = () => { lock (programResolutionContextsSync) programResolutionContexts.Remove(contextId); };
                wrapper = CreateProgramBaseResolver(context, registration.CompilerOptions,
                    staticLookup: registration.Resolutions,
                    callback: async (moduleName, directory, mode, ct) =>
                    {
                        if (ClientCall is null) throw new ApiException("API connection is not initialized");
                        var callbackParams = ApiCallbackParams(moduleName, directory, mode, 0, contextId);
                        ReadOnlyMemory<byte> response;
                        try { response = await ClientCall(registration.Callback, callbackParams, ct).ConfigureAwait(false); }
                        catch (Exception error) when (error is not OperationCanceledException)
                        { throw new ApiException($"resolveModuleName callback failed: {error.Message}", inner: error); }
                        if (response.IsEmpty) return null;
                        using var document = JsonDocument.Parse(response, new() { MaxDepth = int.MaxValue });
                        var root = document.RootElement;
                        if (root.ValueKind == JsonValueKind.Null) return null;
                        try { return ReadStaticResolution(root); }
                        catch (Exception error) when (error is ApiException or JsonException or InvalidOperationException or ArgumentException)
                        { throw new ApiException($"invalid resolveModuleName callback result: {error.Message}", inner: error); }
                    });
            }
            else if (registration.Resolutions is { } resolutions)
                wrapper = CreateProgramBaseResolver(context, registration.CompilerOptions, staticLookup: resolutions);
            else
                wrapper = baseResolver;
            return (wrapper, release);
        });
    }

    private ModuleResolver CreateProgramBaseResolver(ModuleResolverFactoryContext context, CompilerOptions compilerOptions,
        ApiStaticResolutions? staticLookup = null,
        Func<Utf8String, Utf8String, ReferenceResolutionMode, CancellationToken, ValueTask<ResolvedModule?>>? callback = null)
    {
        return new ModuleResolver(
            context.FileSystem,
            compilerOptions,
            context.CurrentDirectory,
            context.ConfigFile,
            context.TypingsLocation,
            context.ExtraExtensions)
        {
            Packages = context.Packages,
            RedirectConfig = context.RedirectConfig,
            TraceOverride = context.TraceOverride,
            StaticModuleLookup = staticLookup is null ? null : (name, directory, mode) =>
                staticLookup.Lookup(name, host.Path(directory), mode),
            StaticModuleFallback = staticLookup?.Fallback ?? true,
            CustomModuleResolution = callback
        };
    }

    private ApiModuleResolverRegistration LookupModuleResolver(ulong id)
    {
        lock (moduleResolverSync)
            return moduleResolvers.GetValueOrDefault(id) ?? throw new ApiException($"module resolver {id} not found");
    }

    private static bool IsEmptyDocument(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => true,
        JsonValueKind.String => ApiJson.String(value).IsEmpty,
        JsonValueKind.Object => !value.TryGetProperty("uri"u8, out var uri) || uri.ValueKind != JsonValueKind.String || JsonStrings.GetString(uri).IsEmpty,
        _ => false
    };

    private static ReferenceResolutionMode ReadResolutionMode(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return ReferenceResolutionMode.Unspecified;
        if (!value.TryGetInt32(out int raw)) throw new ApiException("invalid resolutionMode");
        var mode = (ReferenceResolutionMode)raw;
        if (mode is not (ReferenceResolutionMode.Unspecified or ReferenceResolutionMode.Require or ReferenceResolutionMode.Import))
            throw new ApiException($"invalid resolutionMode ModuleKind({raw})");
        return mode;
    }

    private ApiStaticResolutions ReadStaticResolutions(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ApiException("moduleResolutions must be an object", true);
        var fallbackText = ApiJson.String(value, "fallback"u8);
        bool fallback = fallbackText == "resolve"u8 ? true : fallbackText == "unresolved"u8 ? false
            : throw new ApiException($"invalid module resolution fallback \"{fallbackText}\"");
        var entries = new Dictionary<ApiStaticResolutionKey, ResolvedModule?>();
        int index = 0;
        foreach (var element in ApiJson.Array(value, "entries"u8))
        {
            if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                throw new ApiException($"module resolution entry {index} is null");
            var moduleName = ApiJson.String(element, "moduleName"u8);
            if (moduleName.IsEmpty) throw new ApiException($"module resolution entry {index} has an empty moduleName");
            var resultValue = ApiJson.Get(element, "result"u8);
            if (resultValue.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                throw new ApiException($"module resolution entry {index} has no result");
            Utf8String directory = default;
            bool hasDirectory = false;
            var directoryValue = ApiJson.Get(element, "containingDirectory"u8);
            if (directoryValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                hasDirectory = true;
                directory = host.Path(CompilerPath.RemoveTrailingSeparator(Document(directoryValue)));
            }
            var modeValue = ApiJson.Get(element, "resolutionMode"u8);
            ReferenceResolutionMode mode = 0;
            bool hasMode = false;
            if (modeValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                hasMode = true;
                if (!modeValue.TryGetInt32(out int rawMode))
                    throw new ApiException($"module resolution entry {index} has invalid resolutionMode");
                mode = (ReferenceResolutionMode)rawMode;
                if (mode is not (ReferenceResolutionMode.Unspecified or ReferenceResolutionMode.Require or ReferenceResolutionMode.Import))
                    throw new ApiException($"module resolution entry {index} has invalid resolutionMode ModuleKind({rawMode})");
            }
            var key = new ApiStaticResolutionKey(moduleName, directory, mode, hasDirectory, hasMode);
            if (entries.ContainsKey(key)) throw new ApiException($"duplicate static module resolution for \"{moduleName}\"");
            entries.Add(key, ReadStaticResolution(resultValue));
            index++;
        }
        return new(fallback, entries);
    }

    private ResolvedModule? ReadStaticResolution(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (value.ValueKind != JsonValueKind.Object) throw new ApiException("invalid static module resolution", true);
        var resolvedValue = ApiJson.Get(value, "resolvedFileName"u8);
        if (resolvedValue.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        var resolvedFileName = NormalizePath(Document(resolvedValue));
        var originalPath = ApiJson.Get(value, "originalPath"u8);
        Utf8String original = originalPath.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? default : NormalizePath(Document(originalPath));
        PackageId? package = null;
        var packageValue = ApiJson.Get(value, "packageId"u8);
        if (packageValue.ValueKind == JsonValueKind.Object)
            package = new PackageId(ApiJson.String(packageValue, "name"u8), ApiJson.String(packageValue, "subModuleName"u8),
                ApiJson.String(packageValue, "version"u8), ApiJson.String(packageValue, "peerDependencies"u8));
        Utf8String checkPath = original.IsEmpty ? resolvedFileName : original;
        return new ResolvedModule(resolvedFileName, StaticExtension(resolvedFileName), package, original,
            checkPath.Contains("/node_modules/"u8, StringComparison.Ordinal));
    }

    private static Utf8String StaticExtension(Utf8String path)
    {
        ReadOnlySpan<Utf8String> extensions = [".d.ts"u8, ".d.mts"u8, ".d.cts"u8, ".mjs"u8, ".mts"u8, ".cjs"u8, ".cts"u8, ".ts"u8, ".js"u8, ".tsx"u8, ".jsx"u8, ".json"u8];
        foreach (var extension in extensions)
            if (path.EndsWith(extension.Span, StringComparison.OrdinalIgnoreCase)) return extension;
        return Utf8String.Empty;
    }

    private ModuleResolver CreateBaseResolver(CompilerOptions options, ApiSnapshotData? data)
    {
        Utf8String configFile = options.ConfigFilePath is { Length: > 0 } config ? NormalizePath(config) : default;
        Utf8String[] extraExtensions = [];
        ContentMapperMatcher? contentMapperFileMatcher = null;
        if (data is not null && !configFile.IsEmpty && data.Snapshot.Configurations.TryGetValue(host.Path(configFile), out var parsed))
        {
            extraExtensions = parsed.ContentMappers.SelectMany(mapper => mapper.Extensions).ToArray();
            if (parsed.ContentMappers.Length != 0)
            {
                Utf8String baseDirectory = parsed.BaseDirectory.IsEmpty
                    ? parsed.FileName.IsEmpty ? CurrentDirectory : CompilerPath.DirectoryName(parsed.FileName)
                    : parsed.BaseDirectory;
                contentMapperFileMatcher = parsed.MapperMatcher ?? new ContentMapperMatcher(parsed.ContentMappers, baseDirectory,
                    (data.Snapshot.FileSystem ?? fileSystem).CaseSensitive);
            }
        }
        return new ModuleResolver(
            data?.Snapshot.FileSystem ?? fileSystem,
            options,
            CurrentDirectory,
            configFile,
            default,
            extraExtensions)
        {
            ContentMapperFileMatcher = contentMapperFileMatcher
        };
    }

    private async ValueTask<(ResolvedModule? Result, IReadOnlyList<Utf8String>? Trace)> ResolveModuleAsync(
        ApiModuleResolverRegistration registration, Utf8String moduleName, Utf8String directory,
        ReferenceResolutionMode mode, ulong snapshot, ulong inProgress, ApiSnapshotData? data, CancellationToken cancellation)
    {
        if (registration.Resolutions is { } staticResolutions)
        {
            var lookup = staticResolutions.Lookup(moduleName, host.Path(directory), mode);
            if (lookup.Found) return (lookup.Result, null);
            if (!staticResolutions.Fallback) return (null, null);
        }
        if (!registration.Callback.IsEmpty)
        {
            if (ClientCall is null) throw new ApiException("API connection is not initialized");
            var callbackParams = ApiCallbackParams(moduleName, directory, mode, snapshot, inProgress);
            ReadOnlyMemory<byte> response;
            try { response = await ClientCall(registration.Callback, callbackParams, cancellation).ConfigureAwait(false); }
            catch (Exception error) when (error is not OperationCanceledException)
            { throw new ApiException($"resolveModuleName callback failed: {error.Message}", inner: error); }
            if (response.IsEmpty) return (null, null);
            using var document = JsonDocument.Parse(response, new() { MaxDepth = int.MaxValue });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Null) return (null, null);
            try { return (ReadStaticResolution(root), null); }
            catch (Exception error) when (error is ApiException or JsonException or InvalidOperationException or ArgumentException)
            { throw new ApiException($"invalid resolveModuleName callback result: {error.Message}", inner: error); }
        }
        var resolver = CreateBaseResolver(registration.CompilerOptions, data);
        var result = await resolver.ResolveFromDirectoryAsync(moduleName, directory, mode, cancellation).ConfigureAwait(false);
        return (result.IsResolved ? result : null, TraceStrings(result));
    }

    private static byte[] ApiCallbackParams(Utf8String moduleName, Utf8String containingDirectory, ReferenceResolutionMode mode,
        ulong snapshot, ulong inProgress)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            ApiJson.String(writer, "moduleName"u8, moduleName);
            ApiJson.String(writer, "containingDirectory"u8, containingDirectory);
            writer.WriteNumber("resolutionMode"u8, (int)mode);
            if (snapshot != 0) writer.WriteNumber("snapshot"u8, snapshot);
            if (inProgress != 0) writer.WriteNumber("inProgressSnapshot"u8, inProgress);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static IReadOnlyList<Utf8String>? TraceStrings(ResolvedModule resolved)
    {
        if (resolved.TraceMessages.Count == 0) return null;
        var result = new List<Utf8String>(resolved.TraceMessages.Count);
        foreach (var message in resolved.TraceMessages)
            result.Add(message.Message.Format(arguments: message.Arguments));
        return result;
    }

    private static void WriteTrace(Utf8JsonWriter writer, IReadOnlyList<Utf8String> trace)
    {
        writer.WritePropertyName("trace"u8); ApiJson.Strings(writer, trace);
    }

    internal static void WriteResolvedModule(Utf8JsonWriter writer, ResolvedModule resolution, bool typeReference = false)
    {
        writer.WriteStartObject();
        if (typeReference)
        {
            writer.WriteBoolean("primary"u8, resolution.Primary);
            ApiJson.String(writer, "resolvedFileName"u8, resolution.FileName);
            if (!resolution.OriginalPath.IsEmpty) ApiJson.String(writer, "originalPath"u8, resolution.OriginalPath);
            WritePackageId(writer, resolution);
            writer.WriteBoolean("isExternalLibraryImport"u8, resolution.External);
        }
        else
        {
            ApiJson.String(writer, "resolvedFileName"u8, resolution.FileName);
            if (!resolution.OriginalPath.IsEmpty) ApiJson.String(writer, "originalPath"u8, resolution.OriginalPath);
            if (!resolution.Extension.IsEmpty) ApiJson.String(writer, "extension"u8, resolution.Extension);
            writer.WriteBoolean("resolvedUsingTsExtension"u8, resolution.UsingTsExtension);
            writer.WriteBoolean("resolvedUsingExtraExtensions"u8, resolution.UsingExtraExtension);
            WritePackageId(writer, resolution);
            writer.WriteBoolean("isExternalLibraryImport"u8, resolution.External);
            if (!resolution.AlternateResult.IsEmpty) ApiJson.String(writer, "alternateResult"u8, resolution.AlternateResult);
        }
        writer.WriteEndObject();
    }

    private static void WritePackageId(Utf8JsonWriter writer, ResolvedModule resolution)
    {
        if (resolution.PackageId is not { Name.IsEmpty: false } package) return;
        writer.WritePropertyName("packageId"u8); writer.WriteStartObject();
        ApiJson.String(writer, "name"u8, package.Name);
        ApiJson.String(writer, "subModuleName"u8, package.SubModuleName);
        ApiJson.String(writer, "version"u8, package.Version);
        ApiJson.String(writer, "peerDependencies"u8, package.PeerDependencies);
        writer.WriteEndObject();
    }
}
