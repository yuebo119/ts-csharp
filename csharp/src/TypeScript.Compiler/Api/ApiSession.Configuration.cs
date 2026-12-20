using System.Text.Json;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Api;

public sealed partial class ApiSession
{
    private RpcResponse? ConfigurationRequest(Utf8String method, JsonElement parameters, CancellationToken cancellation)
    {
        if (method == "getDefaultFormatCodeSettings"u8)
            return RpcResponse.Json(WriteDefaultFormatCodeSettings);
        if (method == "getEffectiveTypeRoots"u8)
        {
            var options = ApiJson.CompilerOptions(ApiJson.Get(parameters, "compilerOptions"u8));
            Utf8String[] roots;
            if (options.TypeRoots is { } configured)
                roots = configured.Select(path => NormalizePath(path)).ToArray();
            else
            {
                Utf8String baseDirectory = options.ConfigFilePath is { Length: > 0 } config
                    ? CompilerPath.DirectoryName(NormalizePath(config)) : NormalizePath(CurrentDirectory);
                List<Utf8String> result = [];
                Utf8String directory = CompilerPath.RemoveTrailingSeparator(NormalizePath(baseDirectory));
                while (true)
                {
                    result.Add(CompilerPath.Combine(directory, "node_modules"u8, "@types"u8));
                    var parent = CompilerPath.DirectoryName(directory);
                    if (parent == directory) break;
                    directory = parent;
                }
                roots = result.ToArray();
            }
            return RpcResponse.Json(writer => ApiJson.Strings(writer, roots));
        }
        if (method == "getTsBuildInfoEmitOutputFilePath"u8)
        {
            var options = ApiJson.CompilerOptions(ApiJson.Get(parameters, "compilerOptions"u8));
            if (options.Incremental != true && options.Composite != true && options.Build != true)
                return RpcResponse.Null;
            if (options.TsBuildInfoFile is { Length: > 0 } configured)
                return RpcResponse.String(NormalizePath(configured));
            if (options.ConfigFilePath is not { Length: > 0 } configPath)
                return RpcResponse.Null;
            Utf8String configFileName = NormalizePath(configPath);
            Utf8String buildInfoFileName;
            if (options.OutDir is { Length: > 0 } outDirValue)
            {
                Utf8String outDir = NormalizePath(outDirValue);
                if (options.RootDir is { Length: > 0 } rootDirValue)
                {
                    Utf8String rootDir = CompilerPath.RemoveTrailingSeparator(NormalizePath(rootDirValue));
                    if (CompilerPath.Contains(rootDir, configFileName, CaseSensitive))
                    {
                        Utf8String relative = CompilerPath.Relative(rootDir, configFileName, CaseSensitive);
                        buildInfoFileName = CompilerPath.Combine(outDir, relative);
                    }
                    else buildInfoFileName = configFileName;
                }
                else buildInfoFileName = CompilerPath.Combine(outDir, CompilerPath.BaseName(configFileName));
            }
            else buildInfoFileName = configFileName;
            Utf8String name = CompilerPath.BaseName(buildInfoFileName);
            int dot = name.LastIndexOf((byte)'.');
            Utf8String stem = dot < 0 ? name : name[..dot];
            Utf8String directory = CompilerPath.DirectoryName(buildInfoFileName);
            buildInfoFileName = directory == buildInfoFileName ? stem + ".tsbuildinfo"u8
                : CompilerPath.Combine(directory, stem + ".tsbuildinfo"u8);
            return RpcResponse.String(buildInfoFileName);
        }
        if (method == "parseConfigFileTextToJson"u8)
        {
            var jsonFileName = host.FileName(ApiJson.String(parameters, "fileName"u8));
            var jsonText = ApiJson.String(parameters, "jsonText"u8);
            var jsonSource = new SourceText(jsonText);
            var jsonSyntax = new ConfigSyntax(jsonFileName, jsonSource, cancellation);
            Diagnostic? parseError = jsonSyntax.ParseDiagnostics.Count != 0 ? jsonSyntax.ParseDiagnostics[0]
                : jsonSyntax.ConversionDiagnostics.Count != 0 ? jsonSyntax.ConversionDiagnostics[0] : null;
            return RpcResponse.Json(writer =>
            {
                writer.WriteStartObject();
                writer.WritePropertyName("config"u8); ApiJson.Write(writer, jsonSyntax.Root);
                if (parseError is not null)
                {
                    writer.WritePropertyName("error"u8);
                    WriteDiagnostic(writer, parseError, name => name == jsonFileName ? jsonSource : null);
                }
                writer.WriteEndObject();
            });
        }
        if (method == "parseCommandLine"u8)
        {
            var parsed = new CommandLineParser(fileSystem, CurrentDirectory).Parse(ApiJson.Strings(parameters, "commandLine"u8), resolvePaths: false);
            var options = new CompilerOptions();
            foreach (var (name, value) in parsed.Options.Values)
            {
                var definition = OptionDefinitions.Find(name);
                options.Set(name, value.ValueKind == JsonValueKind.String && definition?.IsFilePath == true
                    ? OptionValues.String(CompilerPath.Resolve(CurrentDirectory, ApiJson.String(value)))
                    : value.ValueKind == JsonValueKind.Array && definition?.ElementIsFilePath == true
                        ? OptionValues.Array(value.EnumerateArray().Select(element => element.ValueKind == JsonValueKind.String
                            ? OptionValues.String(CompilerPath.Resolve(CurrentDirectory, ApiJson.String(element))) : element)) : value);
            }
            JsonElement raw = default;
            if (parsed.Options.Values.Count != 0)
            {
                var response = RpcResponse.Json(writer => WriteOptions(writer, parsed.Options, includeNull: true));
                using var document = JsonDocument.Parse(response.Data); raw = document.RootElement.Clone();
            }
            return RpcResponse.Json(writer => WriteConfiguration(writer,
                new(default, options, parsed.FileNames, [], parsed.Diagnostics, []) { Raw = raw }, commandLine: true));
        }
        if (method == "parseJsonConfigFileContent"u8)
        {
            var directoryValue = ApiJson.Get(parameters, "configDirectory"u8);
            var fileValue = ApiJson.Get(parameters, "configFileName"u8);
            bool hasDirectory = directoryValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
            bool hasFile = fileValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
            if (hasDirectory == hasFile) throw new ApiException("exactly one of configDirectory or configFileName is required");
            var name = hasFile ? Document(fileValue) : default;
            var directory = hasDirectory ? host.FileName(ApiJson.String(directoryValue)) : CompilerPath.DirectoryName(name);
            var parsed = new ConfigParser(fileSystem, CurrentDirectory).ParseJson(ApiJson.Get(parameters, "json"u8), directory, name, cancellation);
            return RpcResponse.Json(writer => WriteConfiguration(writer, parsed, jsonContent: true));
        }
        if (method != "readConfigFile"u8 && method != "parseConfigFile"u8) return null;
        var fileName = Document(ApiJson.Get(parameters, "file"u8));
        var text = ReadText(fileName);
        if (method == "parseConfigFile"u8)
        {
            if (text is null) throw new ApiException($"could not read file \"{fileName}\"");
            var config = new ConfigParser(fileSystem, CurrentDirectory).ParseForApi(fileName, cancellation);
            return RpcResponse.Json(writer => WriteConfiguration(writer, config));
        }
        ConfigSyntax? syntax = null;
        Diagnostic? error = null;
        if (text is { } source)
        {
            syntax = new(fileName, new SourceText(source), cancellation);
            error = syntax.ParseDiagnostics.Count != 0 ? syntax.ParseDiagnostics[0]
                : syntax.ConversionDiagnostics.Count != 0 ? syntax.ConversionDiagnostics[0] : null;
        }
        else error = new(Messages.Cannot_read_file_0, -1, 0, [fileName]);
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject(); writer.WritePropertyName("config"u8);
            if (syntax is null) { writer.WriteStartObject(); writer.WriteEndObject(); }
            else ApiJson.Write(writer, syntax.Root);
            if (error is not null)
            {
                writer.WritePropertyName("error"u8); WriteDiagnostic(writer, error,
                    name => syntax?.Source.FileName == name ? syntax.Source.Source : null);
            }
            writer.WriteEndObject();
        });
    }

    private static void WriteDefaultFormatCodeSettings(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("baseIndentSize"u8, 0);
        writer.WriteBoolean("convertTabsToSpaces"u8, true);
        writer.WriteNumber("indentSize"u8, 4);
        ApiJson.String(writer, "indentStyle"u8, "smart"u8);
        ApiJson.String(writer, "newLineCharacter"u8, "\n"u8);
        writer.WriteNumber("tabSize"u8, 4);
        writer.WriteBoolean("trimTrailingWhitespace"u8, true);
        writer.WriteBoolean("indentSwitchCase"u8, true);
        writer.WriteBoolean("insertSpaceAfterCommaDelimiter"u8, true);
        writer.WriteBoolean("insertSpaceAfterConstructor"u8, false);
        writer.WriteBoolean("insertSpaceAfterFunctionKeywordForAnonymousFunctions"u8, false);
        writer.WriteBoolean("insertSpaceAfterKeywordsInControlFlowStatements"u8, true);
        writer.WriteBoolean("insertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces"u8, false);
        writer.WriteBoolean("insertSpaceAfterOpeningAndBeforeClosingNonemptyBraces"u8, true);
        writer.WriteBoolean("insertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets"u8, false);
        writer.WriteBoolean("insertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis"u8, false);
        writer.WriteBoolean("insertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces"u8, false);
        writer.WriteBoolean("insertSpaceAfterSemicolonInForStatements"u8, true);
        writer.WriteBoolean("insertSpaceBeforeAndAfterBinaryOperators"u8, true);
        writer.WriteBoolean("insertSpaceBeforeFunctionParenthesis"u8, false);
        writer.WriteBoolean("placeOpenBraceOnNewLineForControlBlocks"u8, false);
        writer.WriteBoolean("placeOpenBraceOnNewLineForFunctions"u8, false);
        ApiJson.String(writer, "semicolons"u8, "ignore"u8);
        writer.WriteEndObject();
    }
}
