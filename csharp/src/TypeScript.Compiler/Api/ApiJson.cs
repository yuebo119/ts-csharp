using TypeScript.Compiler.Protocol;
using System.Text.Json;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Hosts;

namespace TypeScript.Compiler.Api;

public sealed class ApiException(string message, bool invalidRequest = false, Exception? inner = null)
    : RpcException(-32603, Utf8String.FromString((invalidRequest ? "api: invalid request: " : "api: client error: ") + message), inner)
{
    public bool InvalidRequest { get; } = invalidRequest;
}

internal static class ApiJson
{
    internal static JsonElement Get(JsonElement value, ReadOnlySpan<byte> name) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property) ? property : default;
    internal static Utf8String String(JsonElement value) => value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        ? default : value.ValueKind == JsonValueKind.String ? JsonStrings.GetString(value) : throw new ApiException("Expected a string", true);
    internal static Utf8String String(JsonElement value, ReadOnlySpan<byte> name) => String(Get(value, name));
    internal static bool Boolean(JsonElement value, ReadOnlySpan<byte> name) => Get(value, name).ValueKind switch
    { JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false, JsonValueKind.True => true, _ => throw new ApiException("Expected a boolean", true) };
    internal static ulong UInt64(JsonElement value, ReadOnlySpan<byte> name) => UInt64(Get(value, name));
    internal static ulong UInt64(JsonElement number)
    {
        return number.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? 0 : number.ValueKind == JsonValueKind.Number && number.TryGetUInt64(out var result)
            ? result : throw new ApiException("Expected an unsigned integer", true);
    }
    internal static uint UInt32(JsonElement value, ReadOnlySpan<byte> name) => UInt32(Get(value, name));
    internal static uint UInt32(JsonElement value)
    {
        ulong result = UInt64(value);
        return result <= uint.MaxValue ? (uint)result : throw new ApiException("Expected an unsigned 32-bit integer", true);
    }
    internal static int Int32(JsonElement value, ReadOnlySpan<byte> name)
    {
        var number = Get(value, name);
        return number.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? 0 : number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var result)
            ? result : throw new ApiException("Expected an integer", true);
    }
    internal static JsonElement[] Array(JsonElement value) => value.ValueKind switch
    { JsonValueKind.Null or JsonValueKind.Undefined => [], JsonValueKind.Array => value.EnumerateArray().ToArray(), _ => throw new ApiException("Expected an array", true) };
    internal static JsonElement[] Array(JsonElement value, ReadOnlySpan<byte> name) => Array(Get(value, name));
    internal static Utf8String[] Strings(JsonElement value, ReadOnlySpan<byte> name) => Array(value, name).Select(String).ToArray();
    internal static void String(Utf8JsonWriter writer, ReadOnlySpan<byte> name, Utf8String value)
    { writer.WritePropertyName(name); JsonStrings.WriteString(writer, value.Span); }
    internal static void Strings(Utf8JsonWriter writer, IEnumerable<Utf8String> values)
    { writer.WriteStartArray(); foreach (var value in values) JsonStrings.WriteString(writer, value.Span); writer.WriteEndArray(); }
    internal static void Strings(Utf8JsonWriter writer, ReadOnlySpan<byte> name, IEnumerable<Utf8String> values)
    { writer.WritePropertyName(name); Strings(writer, values); }
    internal static void Write(Utf8JsonWriter writer, JsonElement value)
    { if (value.ValueKind == JsonValueKind.Undefined) writer.WriteNullValue(); else JsonStrings.WriteValue(writer, value); }
    internal static CompilerOptions CompilerOptions(JsonElement value)
    {
        var result = new CompilerOptions();
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return result;
        if (value.ValueKind != JsonValueKind.Object) throw new ApiException("Expected compiler options", true);
        foreach (var property in value.EnumerateObject())
        {
            var name = JsonStrings.GetName(property);
            ValidateCompilerOptionValue(name, OptionDefinitions.Find(name, OptionGroup.Compiler), property.Value);
            result.Set(name, property.Value);
        }
        return result;
    }

    internal static void ValidateCompilerOptionValue(Utf8String name, OptionDefinition? definition, JsonElement value)
    {
        if (definition?.Kind != OptionKind.Enum || value.ValueKind != JsonValueKind.String) return;
        string? goType = name == "target"u8 ? "core.ScriptTarget"
            : name == "module"u8 ? "core.ModuleKind"
            : name == "jsx"u8 ? "core.JsxEmit"
            : name == "moduleResolution"u8 ? "core.ModuleResolutionKind"
            : name == "newLine"u8 ? "core.NewLineKind"
            : name == "moduleDetection"u8 ? "core.ModuleDetectionKind" : null;
        if (goType is not null)
            throw new ApiException($"failed to unmarshal compiler options: unmarshal JSON string into Go {goType}", true);
    }

    internal static CompilerOptions RawCompilerOptions(JsonElement value, Utf8String basePath)
    {
        var result = new CompilerOptions();
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return result;
        if (value.ValueKind != JsonValueKind.Object) throw new ApiException("Expected compiler options", true);
        Utf8String ResolvePath(Utf8String path, bool directory)
        {
            if (path.IsEmpty) return path;
            if (OptionValues.IsTemplate(path))
            {
                string text = path.ToString();
                const string template = "${configDir}";
                if (text.StartsWith(template, StringComparison.Ordinal))
                    path = Utf8String.FromString("./" + text[template.Length..]);
            }
            Utf8String resolved = CompilerPath.Resolve(basePath, path);
            return !directory && resolved.Length > CompilerPath.RootLength(resolved)
                ? CompilerPath.RemoveTrailingSeparator(resolved) : resolved;
        }
        foreach (var property in value.EnumerateObject())
        {
            var name = JsonStrings.GetName(property);
            var definition = OptionDefinitions.Find(name, OptionGroup.Compiler);
            if (definition is not null)
            {
                if (name != definition.Name) continue;
            }
            else if (name != "allowNonTsExtensions"u8 && name != "suppressOutputPathCheck"u8) continue;
            var item = property.Value;
            ValidateCompilerOptionValue(name, definition, item);
            bool filePath = definition?.IsFilePath == true || name == "configFilePath"u8;
            bool directoryPath = name == "pathsBasePath"u8;
            if (filePath || directoryPath)
            {
                if (item.ValueKind == JsonValueKind.String && JsonStrings.GetString(item) is { IsEmpty: false } path)
                    item = OptionValues.String(ResolvePath(path, directoryPath));
            }
            else if (definition?.ElementIsFilePath == true && item.ValueKind == JsonValueKind.Array)
            {
                item = OptionValues.Array(item.EnumerateArray().Select(element =>
                    element.ValueKind == JsonValueKind.String && JsonStrings.GetString(element) is { IsEmpty: false } path
                        ? OptionValues.String(ResolvePath(path, false)) : element));
            }
            result.Set(name, item);
        }
        return result;
    }
}
