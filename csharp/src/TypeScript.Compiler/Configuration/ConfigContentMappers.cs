using TypeScript.Compiler.Text;
using System.Text.Json;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Resolution;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Configuration;

public sealed record ContentMapper(Utf8String Package, Utf8String[] Extensions, JsonElement? Options, Utf8String PackageDirectory,
    Utf8String Name, Utf8String Version, Utf8String[] Exec, JsonElement? CompilerOptions, bool DynamicConfig)
{
    public Utf8String[]? Include { get; init; }
    internal Dictionary<Utf8String, Utf8String>? OutputExtensions { get; init; }
    internal bool HasOwnOutputExtensions { get; init; }
    public SourceFileNode? SourceFile { get; init; }
    public SyntaxNode? OptionsSyntax { get; init; }
    public SyntaxNode? MapperSyntax { get; init; }
    public Utf8String ContributionId { get; init; }

    internal bool TryGetOutputExtension(Utf8String source, bool ignoreCase, out Utf8String output)
    {
        output = default;
        if (OutputExtensions is null)
            return false;
        if (OutputExtensions.TryGetValue(source, out output))
            return true;
        if (ignoreCase)
            foreach (var pair in OutputExtensions)
                if (pair.Key.Equals(source, StringComparison.OrdinalIgnoreCase))
                {
                    output = pair.Value;
                    return true;
                }
        output = default;
        return false;
    }

    internal Utf8String OutputExtensionFor(Utf8String source, bool ignoreCase) =>
        TryGetOutputExtension(source, ignoreCase, out var output) ? output : source;

    internal IEnumerable<KeyValuePair<Utf8String, Utf8String>> SortedOutputExtensions =>
        (OutputExtensions ?? []).OrderBy(pair => pair.Key, Utf8StringComparer.Ordinal);

    internal bool ConfigEquals(ContentMapper? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Package == other.Package
            && (Extensions is null) == (other.Extensions is null)
            && (Extensions is null || Extensions.SequenceEqual(other.Extensions))
            && (Include is null) == (other.Include is null)
            && (Include is null || Include.SequenceEqual(other.Include))
            && (OutputExtensions is null) == (other.OutputExtensions is null)
            && (OutputExtensions is null || OutputExtensions.Count == other.OutputExtensions!.Count
                && OutputExtensions.All(pair => other.OutputExtensions.TryGetValue(pair.Key, out var value) && value == pair.Value))
            && Options?.GetRawText() == other.Options?.GetRawText()
            && PackageDirectory == other.PackageDirectory
            && Name == other.Name && Version == other.Version
            && Exec.SequenceEqual(other.Exec)
            && CompilerOptions?.GetRawText() == other.CompilerOptions?.GetRawText()
            && DynamicConfig == other.DynamicConfig
            && ContributionId == other.ContributionId;
    }
}

public sealed partial class ConfigParser
{
    private static readonly Utf8String[] BuiltInMapperExtensions =
    [
        Utf8Literals.Ts, Utf8Literals.Tsx, Utf8Literals.DTs, Utf8Literals.Mts, Utf8Literals.Cts,
        Utf8Literals.DMts, Utf8Literals.DCts, Utf8Literals.Js, Utf8Literals.Jsx, Utf8Literals.Mjs,
        Utf8Literals.Cjs, Utf8Literals.Json
    ];

    private sealed record MapperDefinition(
        Utf8String Package,
        Utf8String[]? Extensions,
        Utf8String[]? Include,
        Dictionary<Utf8String, Utf8String>? OutputExtensions,
        bool OutputExtensionsDeclared,
        JsonElement? Options,
        SyntaxNode? Syntax,
        int Index);

    private sealed record MapperResolution(
        MapperDefinition Definition,
        Utf8String PackageDirectory,
        Utf8String Name,
        Utf8String Version,
        Utf8String[] Exec,
        JsonElement? CompilerOptions,
        bool DynamicConfig,
        Utf8String[]? ManifestExtensions,
        Dictionary<Utf8String, Utf8String>? ManifestOutputExtensions);

    private ContentMapper[] ReadContentMappers(
        JsonElement? raw,
        ConfigSyntax source,
        CompilerOptions options,
        Utf8String directory,
        Utf8String mapperFile,
        List<Diagnostic> errors)
    {
        if (raw is null || raw.Value.ValueKind == JsonValueKind.Null)
            return [];
        SyntaxNode? ContentMappersSyntax() => source.Value(Utf8Literals.ContentMappers);
        SyntaxNode? MapperSyntax(int index) =>
            ContentMappersSyntax() is ArrayLiteralExpressionNode array && index < (array.Elements?.Count ?? 0)
                ? array.Elements![index]
                : ContentMappersSyntax();
        SyntaxNode? MapperProperty(int index, Utf8String name) =>
            MapperPropertyInitializer(MapperSyntax(index), name) ?? MapperSyntax(index) ?? ContentMappersSyntax();
        void ErrorAt(SyntaxNode? node, DiagnosticMessage message, params Utf8String[] args) =>
            errors.Add(source.Diagnostic(message, node, args));
        void Error(DiagnosticMessage message, params Utf8String[] args) =>
            ErrorAt(ContentMappersSyntax(), message, args);
        if (raw.Value.ValueKind != JsonValueKind.Array)
        {
            Error(Messages.Compiler_option_0_requires_a_value_of_type_1, Utf8Literals.ContentMappers, Utf8Literals.Array);
            return [];
        }
        var definitions = new List<MapperDefinition>();
        int index = 0;
        foreach (var mapper in raw.Value.EnumerateArray())
        {
            int currentIndex = index++;
            if (mapper.ValueKind != JsonValueKind.Object)
            {
                if (mapper.ValueKind != JsonValueKind.Null)
                    ErrorAt(MapperSyntax(currentIndex), Messages.Compiler_option_0_requires_a_value_of_type_1, Utf8Literals.ContentMappers, Utf8Literals.Object);
                continue;
            }
            bool valid = true;
            Utf8String package = default;
            if (!mapper.TryGetProperty("package"u8, out var packageValue)
                || packageValue.ValueKind != JsonValueKind.String
                || JsonStrings.GetString(packageValue) == Utf8String.Empty)
            {
                ErrorAt(MapperProperty(currentIndex, "package"u8), Messages.Compiler_option_0_requires_a_value_of_type_1,
                    Utf8Literals.ContentMapperPackage, Utf8Literals.StringKeyword);
                valid = false;
            }
            else
                package = JsonStrings.GetString(packageValue);
            Utf8String[]? extensions = null;
            if (mapper.TryGetProperty("extensions"u8, out var extensionsValue))
            {
                if (!TryStringArray(extensionsValue, out extensions))
                {
                    ErrorAt(MapperProperty(currentIndex, "extensions"u8), Messages.Compiler_option_0_requires_a_value_of_type_1,
                        Utf8Literals.ContentMapperExtensions, Utf8Literals.StringArray);
                    valid = false;
                }
            }
            Utf8String[]? include = null;
            if (mapper.TryGetProperty("include"u8, out var includeValue))
            {
                if (!TryStringArray(includeValue, out include))
                {
                    ErrorAt(MapperProperty(currentIndex, "include"u8), Messages.Compiler_option_0_requires_a_value_of_type_1,
                        "contentMapper.include"u8, Utf8Literals.StringArray);
                    valid = false;
                }
            }
            Dictionary<Utf8String, Utf8String>? outputExtensions = null;
            bool outputExtensionsDeclared = false;
            if (mapper.TryGetProperty("outputExtensions"u8, out var outputExtensionsValue))
            {
                outputExtensionsDeclared = true;
                if (outputExtensionsValue.ValueKind != JsonValueKind.Null
                    && !TryStringMap(outputExtensionsValue, out outputExtensions))
                {
                    ErrorAt(MapperProperty(currentIndex, "outputExtensions"u8), Messages.Compiler_option_0_requires_a_value_of_type_1,
                        "contentMapper.outputExtensions"u8, "object or null"u8);
                    valid = false;
                }
            }
            JsonElement? mapperOptions = null;
            if (mapper.TryGetProperty("options"u8, out var value))
            {
                if (value.ValueKind != JsonValueKind.Object)
                {
                    ErrorAt(MapperProperty(currentIndex, "options"u8), Messages.Compiler_option_0_requires_a_value_of_type_1,
                        Utf8Literals.ContentMapperOptions, Utf8Literals.Object);
                    valid = false;
                }
                else
                    mapperOptions = value;
            }
            if (!valid)
                continue;
            definitions.Add(new(
                package,
                extensions,
                include,
                outputExtensions,
                outputExtensionsDeclared,
                mapperOptions,
                MapperSyntax(currentIndex),
                currentIndex));
        }

        var resolved = new List<MapperResolution>();
        // Definitions whose package manifest failed still participate in extension validation,
        // matching v7.1.2: their Name stays empty and they are dropped after validation.
        var unresolved = new List<MapperDefinition>();
        foreach (var definition in definitions)
        {
            SyntaxNode? packageSyntaxNode = MapperProperty(definition.Index, "package"u8);
            var resolver = new ModuleResolver(fileSystem, new CompilerOptions(), CompilerPath.DirectoryName(mapperFile));
            var packageResolution = resolver.ResolvePackageDirectoryInfo(definition.Package, mapperFile);
            if (packageResolution is null || packageResolution.FileName.IsEmpty)
            {
                ErrorAt(packageSyntaxNode, Messages.The_content_mapper_package_0_could_not_be_resolved, definition.Package);
                unresolved.Add(definition);
                continue;
            }
            Utf8String logicalPackageDirectory = packageResolution.OriginalPath.IsEmpty
                ? packageResolution.FileName : packageResolution.OriginalPath;
            if (contentMapperPackageAllowed is not null && !contentMapperPackageAllowed(logicalPackageDirectory))
            {
                ErrorAt(packageSyntaxNode, Messages.The_content_mapper_package_0_is_outside_the_open_workspace_and_will_not_be_loaded,
                    definition.Package);
                unresolved.Add(definition);
                continue;
            }
            Utf8String packageDirectory = packageResolution.FileName;
            byte[]? packageBytes = fileSystem.ReadFile(CompilerPath.Combine(packageDirectory, Utf8Literals.PackageJson));
            if (packageBytes is null)
            {
                ErrorAt(packageSyntaxNode, Messages.The_content_mapper_package_0_could_not_be_resolved, definition.Package);
                unresolved.Add(definition);
                continue;
            }
            JsonElement package;
            try
            {
                using var document = JsonDocument.Parse(
                    SourceEncoding.DecodeBytes(packageBytes),
                    new JsonDocumentOptions { MaxDepth = int.MaxValue });
                package = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                ErrorAt(packageSyntaxNode, Messages.The_package_json_of_the_content_mapper_package_0_could_not_be_parsed, definition.Package);
                unresolved.Add(definition);
                continue;
            }
            if (package.ValueKind != JsonValueKind.Object
                || !package.TryGetProperty("name"u8, out var name)
                || name.ValueKind != JsonValueKind.String
                || JsonStrings.GetString(name) == Utf8String.Empty)
            {
                ErrorAt(packageSyntaxNode, Messages.The_package_json_of_the_content_mapper_package_0_does_not_specify_a_name, definition.Package);
                unresolved.Add(definition);
                continue;
            }
            if (!package.TryGetProperty("typescript"u8, out var typescript)
                || typescript.ValueKind != JsonValueKind.Object
                || !typescript.TryGetProperty("contentMapper"u8, out var mapper)
                || mapper.ValueKind != JsonValueKind.Object)
            {
                ErrorAt(packageSyntaxNode,
                    Messages.The_package_json_of_the_content_mapper_package_0_does_not_declare_a_typescript_contentMapper_object,
                    definition.Package);
                unresolved.Add(definition);
                continue;
            }
            if (!mapper.TryGetProperty("exec"u8, out var exec)
                || exec.ValueKind != JsonValueKind.Array
                || exec.GetArrayLength() == 0
                || exec.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String))
            {
                ErrorAt(packageSyntaxNode,
                    Messages.The_typescript_contentMapper_exec_of_the_content_mapper_package_0_must_be_a_non_empty_array_of_strings,
                    definition.Package);
                unresolved.Add(definition);
                continue;
            }
            Utf8String version = package.TryGetProperty("version"u8, out var versionValue) && versionValue.ValueKind == JsonValueKind.String
                ? JsonStrings.GetString(versionValue)
                : Utf8String.Empty;
            JsonElement? compiler = mapper.TryGetProperty("compilerOptions"u8, out var compilerValue) ? compilerValue : null;
            bool dynamic = mapper.TryGetProperty("dynamicConfig"u8, out var dynamicValue) && dynamicValue.ValueKind == JsonValueKind.True;
            Utf8String[]? manifestExtensions = null;
            if (mapper.TryGetProperty("extensions"u8, out var manifestExtensionsValue))
            {
                if (!TryStringArray(manifestExtensionsValue, out manifestExtensions))
                {
                    ErrorAt(packageSyntaxNode, Messages.Compiler_option_0_requires_a_value_of_type_1,
                        "typescript.contentMapper.extensions"u8, Utf8Literals.StringArray);
                    unresolved.Add(definition);
                    continue;
                }
            }
            Dictionary<Utf8String, Utf8String>? manifestOutputExtensions = null;
            if (mapper.TryGetProperty("outputExtensions"u8, out var manifestOutputValue))
            {
                if (!TryStringMap(manifestOutputValue, out manifestOutputExtensions))
                {
                    ErrorAt(packageSyntaxNode,
                        Messages.The_typescript_contentMapper_outputExtensions_of_the_content_mapper_package_0_must_be_an_object_with_string_values,
                        definition.Package);
                    unresolved.Add(definition);
                    continue;
                }
                bool invalid = false;
                foreach (var sourceExtension in manifestOutputExtensions!.Keys.OrderBy(key => key, Utf8StringComparer.Ordinal).ToArray())
                {
                    Utf8String outputExtension = manifestOutputExtensions[sourceExtension];
                    foreach (Utf8String extension in new[] { sourceExtension, outputExtension })
                    {
                        if (extension.AsSpan().IndexOfAny((byte)'/', (byte)'\\') >= 0)
                        {
                            ErrorAt(packageSyntaxNode, Messages.Content_mapper_extension_0_must_not_contain_path_separators, extension);
                            invalid = true;
                            break;
                        }
                    }
                    if (invalid)
                        break;
                    if (!IsValidContentMapperExtension(sourceExtension) || !IsValidContentMapperExtension(outputExtension))
                    {
                        ErrorAt(packageSyntaxNode,
                            Messages.The_typescript_contentMapper_outputExtensions_of_the_content_mapper_package_0_contains_an_invalid_mapping_from_1_to_2_Extensions_must_be_non_empty_and_begin_with_a,
                            definition.Package, sourceExtension, outputExtension);
                        invalid = true;
                        break;
                    }
                }
                if (invalid)
                {
                    unresolved.Add(definition);
                    continue;
                }
            }
            resolved.Add(new(
                definition,
                packageDirectory,
                JsonStrings.GetString(name),
                version,
                exec.EnumerateArray().Select(v => JsonStrings.GetString(v)).ToArray(),
                compiler,
                dynamic,
                manifestExtensions,
                manifestOutputExtensions));
        }
        foreach (var definition in unresolved)
            resolved.Add(new(definition, Utf8String.Empty, Utf8String.Empty, Utf8String.Empty, [], null, false, null, null));

        bool ignoreCase = !fileSystem.CaseSensitive;
        Utf8String CanonicalExtension(Utf8String extension) => ignoreCase ? extension.ToLowerInvariant() : extension;

        var entries = new List<(MapperResolution Resolution, Utf8String[] Extensions, Utf8String[]? Include,
            Dictionary<Utf8String, Utf8String>? OutputExtensions, bool HasOwnOutputExtensions)>();
        foreach (var resolution in resolved)
        {
            var definition = resolution.Definition;
            Utf8String[]? extensions = definition.Extensions ?? resolution.ManifestExtensions;
            if (extensions is null)
            {
                if (!resolution.Name.IsEmpty)
                    ErrorAt(MapperProperty(definition.Index, "package"u8),
                        Messages.Content_mapper_0_must_specify_extensions_in_tsconfig_or_its_package_manifest, definition.Package);
                continue;
            }
            var outputExtensions = definition.OutputExtensionsDeclared
                ? definition.OutputExtensions
                : resolution.ManifestOutputExtensions is { } defaults ? new(defaults) : null;
            Utf8String[]? include = definition.Include;
            if (include is not null)
            {
                var substituted = new Utf8String[include.Length];
                for (int i = 0; i < include.Length; i++)
                {
                    Utf8String spec = include[i];
                    if (ContentMapperSpecError(spec, true, directory, out var message) is { } error)
                    {
                        ErrorAt(MapperProperty(definition.Index, "include"u8), error, spec);
                        substituted[i] = spec;
                    }
                    else
                        substituted[i] = SubstituteConfigDir(spec, directory);
                }
                include = substituted;
            }
            entries.Add((resolution, extensions, include, outputExtensions, definition.OutputExtensionsDeclared));
        }

        var seenContentMapperExtensions = new HashSet<Utf8String>(ignoreCase ? Utf8StringComparer.OrdinalIgnoreCase : Utf8StringComparer.Ordinal);
        var validExtensionsByEntry = new List<Utf8String[]>();
        foreach (var entry in entries)
        {
            var definition = entry.Resolution.Definition;
            var validExtensions = new List<Utf8String>();
            var seenMapperExtensions = new HashSet<Utf8String>(ignoreCase ? Utf8StringComparer.OrdinalIgnoreCase : Utf8StringComparer.Ordinal);
            foreach (Utf8String extension in entry.Extensions)
            {
                SyntaxNode? extensionNode = definition.Extensions is not null
                    ? MapperProperty(definition.Index, "extensions"u8)
                    : MapperProperty(definition.Index, "package"u8);
                if (!extension.StartsWith((byte)'.'))
                    ErrorAt(extensionNode, Messages.Content_mapper_file_extension_0_must_begin_with_a, extension);
                else if (extension.AsSpan().IndexOfAny((byte)'/', (byte)'\\') >= 0)
                    ErrorAt(extensionNode, Messages.Content_mapper_extension_0_must_not_contain_path_separators, extension);
                else if (HasReservedSourceExtension(extension))
                    ErrorAt(extensionNode,
                        Messages.Content_mapper_file_extension_0_cannot_be_registered_because_it_ends_in_a_built_in_extension,
                        extension);
                else
                {
                    Utf8String canonical = CanonicalExtension(extension);
                    bool seenByMapper = !seenMapperExtensions.Add(canonical);
                    bool seenByFallback = seenContentMapperExtensions.Contains(canonical);
                    if (seenByMapper || seenByFallback && entry.Include is null)
                        ErrorAt(extensionNode,
                            Messages.Content_mapper_file_extension_0_is_registered_by_more_than_one_content_mapper,
                            extension);
                    else
                    {
                        if (entry.Include is null)
                            seenContentMapperExtensions.Add(canonical);
                        validExtensions.Add(extension);
                    }
                }
            }
            validExtensionsByEntry.Add(validExtensions.ToArray());
            if (entry.OutputExtensions is { } outputExtensions)
            {
                foreach (var pair in outputExtensions.OrderBy(pair => pair.Key, Utf8StringComparer.Ordinal))
                {
                    Utf8String sourceExtension = pair.Key, outputExtension = pair.Value;
                    SyntaxNode? outputNode = MapperProperty(definition.Index, "outputExtensions"u8);
                    if (sourceExtension.AsSpan().IndexOfAny((byte)'/', (byte)'\\') >= 0)
                        ErrorAt(outputNode, Messages.Content_mapper_extension_0_must_not_contain_path_separators, sourceExtension);
                    else if (!IsValidContentMapperExtension(sourceExtension))
                        ErrorAt(outputNode, Messages.Content_mapper_output_extension_0_must_be_non_empty_and_begin_with_a, sourceExtension);
                    if (outputExtension.AsSpan().IndexOfAny((byte)'/', (byte)'\\') >= 0)
                        ErrorAt(outputNode, Messages.Content_mapper_extension_0_must_not_contain_path_separators, outputExtension);
                    else if (!IsValidContentMapperExtension(outputExtension))
                        ErrorAt(outputNode, Messages.Content_mapper_output_extension_0_must_be_non_empty_and_begin_with_a, outputExtension);
                    if (entry.HasOwnOutputExtensions
                        && !validExtensions.Any(extension => CanonicalExtension(extension) == CanonicalExtension(sourceExtension)))
                        ErrorAt(outputNode,
                            Messages.Content_mapper_output_extension_mapping_source_0_is_not_registered_by_this_content_mapper,
                            sourceExtension);
                }
            }
        }

        var result = new List<ContentMapper>();
        var extensionOutputs = new List<(Utf8String Extension, Utf8String Output, ContentMapper Mapper, bool Mapped)>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Resolution.Name.IsEmpty)
                continue;
            var definition = entry.Resolution.Definition;
            var extensions = validExtensionsByEntry[i];
            foreach (Utf8String sourceExtension in extensions)
            {
                if (entry.OutputExtensions is not null
                    && TryLookupOutputExtension(entry.OutputExtensions, sourceExtension, ignoreCase, out Utf8String output)
                    && !(sourceExtension == output || ignoreCase && sourceExtension.Equals(output, StringComparison.OrdinalIgnoreCase))
                    && options.RewriteRelativeImportExtensions != true)
                    ErrorAt(definition.Syntax,
                        Messages.Content_mapper_output_extension_mapping_from_0_to_1_requires_rewriteRelativeImportExtensions_to_be_enabled,
                        sourceExtension, output);
            }
            var mapper = new ContentMapper(
                definition.Package,
                extensions,
                definition.Options,
                entry.Resolution.PackageDirectory,
                entry.Resolution.Name,
                entry.Resolution.Version,
                entry.Resolution.Exec,
                entry.Resolution.CompilerOptions,
                entry.Resolution.DynamicConfig)
            {
                Include = entry.Include,
                OutputExtensions = entry.OutputExtensions,
                HasOwnOutputExtensions = entry.HasOwnOutputExtensions,
                SourceFile = source.Source,
                OptionsSyntax = MapperProperty(definition.Index, "options"u8),
                MapperSyntax = definition.Syntax
            };
            result.Add(mapper);
            foreach (Utf8String extension in extensions)
            {
                bool mapped = mapper.TryGetOutputExtension(extension, ignoreCase, out Utf8String output);
                extensionOutputs.Add((
                    CanonicalExtension(extension),
                    CanonicalExtension(mapped ? output : extension),
                    mapper,
                    mapped));
            }
        }

        for (int i = 0; i < extensionOutputs.Count; i++)
        {
            var extension = extensionOutputs[i];
            for (int j = i + 1; j < extensionOutputs.Count; j++)
            {
                var other = extensionOutputs[j];
                if (ReferenceEquals(extension.Mapper, other.Mapper))
                    continue;
                var longer = extension;
                var shorter = other;
                if (longer.Extension.Length < shorter.Extension.Length)
                    (longer, shorter) = (shorter, longer);
                if (!longer.Extension.EndsWith(shorter.Extension, StringComparison.Ordinal)
                    || longer.Mapper.Include is null && shorter.Mapper.Include is null)
                    continue;
                Utf8String expectedOutput = Utf8String.Concat(
                    longer.Extension[..(longer.Extension.Length - shorter.Extension.Length)],
                    shorter.Output);
                if (longer.Output == expectedOutput)
                    continue;
                var message = extension.Mapped
                    ? Messages.Content_mapper_0_is_also_registered_for_the_extension_1_but_has_a_conflicting_outputExtensions_mapping_Each_registration_for_this_extension_must_produce_the_same_output_file_name
                    : Messages.Content_mapper_0_is_also_registered_for_the_extension_1_but_has_no_outputExtensions_mapping_Each_registration_for_this_extension_must_produce_the_same_output_file_name;
                var relatedMessage = extension.Mapped && !extension.Mapper.HasOwnOutputExtensions
                    ? Messages.The_conflicting_mapper_registration_is_declared_here_Its_outputExtensions_setting_is_inherited_from_the_mapper_s_package_json
                    : Messages.The_conflicting_mapper_registration_is_declared_here;
                SyntaxNode? otherSyntax = other.Mapper.MapperSyntax;
                SyntaxNode? extensionSyntax = extension.Mapper.MapperSyntax;
                Diagnostic related = extensionSyntax is not null
                    ? source.Diagnostic(relatedMessage, extensionSyntax)
                    : new(relatedMessage, 0, 0, []) { FileName = source.Source.FileName };
                var diagnostic = otherSyntax is not null
                    ? source.Diagnostic(message, otherSyntax, extension.Mapper.Package, extension.Extension)
                    : new(message, 0, 0, [extension.Mapper.Package, extension.Extension]) { FileName = source.Source.FileName };
                errors.Add(diagnostic with { RelatedInformation = [related] });
            }
        }
        return result.ToArray();
    }

    private static SyntaxNode? MapperPropertyInitializer(SyntaxNode? syntax, Utf8String name)
    {
        if (syntax is not ObjectLiteralExpressionNode obj || obj.Properties is null)
            return null;
        foreach (var property in obj.Properties.OfType<PropertyAssignmentNode>())
        {
            bool matches = property.Name switch
            {
                StringLiteralNode text => text.Text == name,
                IdentifierNode identifier => identifier.Text == name,
                _ => false
            };
            if (matches)
                return property.Initializer;
        }
        return null;
    }

    private static bool TryStringArray(JsonElement value, out Utf8String[]? result)
    {
        result = null;
        if (value.ValueKind != JsonValueKind.Array)
            return false;
        var values = new List<Utf8String>();
        foreach (var element in value.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
                return false;
            values.Add(JsonStrings.GetString(element));
        }
        result = values.ToArray();
        return true;
    }

    private static bool TryStringMap(JsonElement value, out Dictionary<Utf8String, Utf8String>? result)
    {
        result = null;
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        var values = new Dictionary<Utf8String, Utf8String>(Utf8StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                return false;
            values[JsonStrings.GetName(property)] = JsonStrings.GetString(property.Value);
        }
        result = values;
        return true;
    }

    private static bool TryLookupOutputExtension(Dictionary<Utf8String, Utf8String>? extensions, Utf8String source,
        bool ignoreCase, out Utf8String output)
    {
        output = default;
        if (extensions is null)
            return false;
        if (extensions.TryGetValue(source, out output))
            return true;
        if (ignoreCase)
            foreach (var pair in extensions)
                if (pair.Key.Equals(source, StringComparison.OrdinalIgnoreCase))
                {
                    output = pair.Value;
                    return true;
                }
        output = default;
        return false;
    }

    // GetContentMapperDiagnosticLocation returns the location of the contentMappers key in the
    // config's own tsconfig, or no location when the config does not declare mapper.
    internal static (SourceFileNode? File, int Start, int Length) ContentMapperDiagnosticLocation(ParsedConfig config, ContentMapper mapper)
    {
        if (config.SourceFile is not { } file || Array.IndexOf(config.ContentMappers, mapper) < 0)
            return (null, 0, 0);
        SyntaxNode? node = null;
        var root = (file.Statements?.FirstOrDefault() as ExpressionStatementNode)?.Expression;
        if (root is ObjectLiteralExpressionNode { Properties: { } properties })
            foreach (var property in properties.OfType<PropertyAssignmentNode>())
            {
                bool matches = property.Name switch
                {
                    StringLiteralNode text => text.Text == Utf8Literals.ContentMappers,
                    IdentifierNode identifier => identifier.Text == Utf8Literals.ContentMappers,
                    _ => false
                };
                if (matches)
                {
                    node = property.Name;
                    break;
                }
            }
        if (node is null)
            return (null, 0, 0);
        var scanner = new Scanner(file.Source);
        scanner.ResetPosition(Math.Max(0, node.Pos));
        scanner.Scan();
        int start = scanner.TokenStart;
        return (file, start, node.End - start);
    }

    internal static bool IsContentMapperPackageAllowed(IFileSystem fs, Utf8String[] workspaceRoots, Utf8String packageDirectory)
    {
        Utf8String normalized = CompilerPath.NormalizeSlashes(packageDirectory).TrimEnd((byte)'/');
        Utf8String needle = "/node_modules"u8;
        int searchEnd = normalized.Length;
        while (searchEnd > 0)
        {
            int found = normalized[..searchEnd].LastIndexOf(needle);
            if (found < 0)
                return false;
            int componentEnd = found + needle.Length;
            if (componentEnd == normalized.Length || normalized.Span[componentEnd] == (byte)'/')
            {
                Utf8String nodeModulesPath = normalized[..componentEnd];
                foreach (Utf8String root in workspaceRoots)
                    if (CompilerPath.Contains(root, nodeModulesPath, fs.CaseSensitive))
                        return true;
                return false;
            }
            searchEnd = found;
        }
        return false;
    }

    internal static bool IsValidContentMapperExtension(Utf8String extension) =>
        extension.Length > 1 && extension.Span[0] == '.' && extension.AsSpan().IndexOfAny((byte)'/', (byte)'\\') < 0;

    internal static bool HasReservedSourceExtension(Utf8String extension)
    {
        foreach (var group in new Utf8String[][]
        {
            [Utf8Literals.Ts, Utf8Literals.Tsx, Utf8Literals.DTs, Utf8Literals.Js, Utf8Literals.Jsx],
            [Utf8Literals.Cts, Utf8Literals.DCts, Utf8Literals.Cjs],
            [Utf8Literals.Mts, Utf8Literals.DMts, Utf8Literals.Mjs],
            [Utf8Literals.Json]
        })
            foreach (Utf8String native in group)
                if (extension.Length >= native.Length
                    && extension.AsSpan(extension.Length - native.Length).Equals(native.Span, StringComparison.OrdinalIgnoreCase))
                    return true;
        return false;
    }

    private static Utf8String SubstituteConfigDir(Utf8String value, Utf8String directory)
    {
        Utf8String template = "${configDir}"u8;
        if (!value.StartsWith(template.Span, StringComparison.Ordinal))
            return value;
        return CompilerPath.Resolve(directory, Utf8String.Concat("./"u8, value[template.Length..]));
    }

    private static bool IsNetworkPath(Utf8String path)
    {
        if (path.Length < 2 || path.Span[0] is not ((byte)'/' or (byte)'\\'))
            return false;
        if (path.Span[1] is (byte)'/' or (byte)'\\')
            return true;
        return path.Length >= 3 && path.Span[1] == '?' && path.Span[2] == '?'
            && (path.Length == 3 || path.Span[3] is (byte)'/' or (byte)'\\');
    }

    private static DiagnosticMessage? ContentMapperSpecError(Utf8String spec, bool disallowTrailingRecursion,
        Utf8String basePath, out DiagnosticMessage error)
    {
        error = null!;
        Utf8String absolute = CompilerPath.Resolve(basePath, spec);
        if (IsNetworkPath(absolute))
        {
            error = Messages.Network_path_0_is_not_supported;
            return error;
        }
        if (disallowTrailingRecursion)
        {
            Utf8String trimmed = CompilerPath.NormalizeSlashes(spec).TrimEnd((byte)'/');
            if (trimmed == Utf8Literals.DoubleAsterisk || trimmed.EndsWith("/**"u8, StringComparison.Ordinal))
            {
                error = Messages.File_specification_cannot_end_in_a_recursive_directory_wildcard_Asterisk_Asterisk_Colon_0;
                return error;
            }
        }
        Utf8String normalized = CompilerPath.NormalizeSlashes(spec);
        int wildcardIndex = normalized.StartsWith("**/"u8, StringComparison.Ordinal)
            ? 0 : normalized.IndexOf("/**/"u8, StringComparison.Ordinal);
        if (wildcardIndex >= 0)
        {
            int lastDotIndex = normalized.EndsWith("/.."u8, StringComparison.Ordinal)
                ? normalized.Length : normalized.LastIndexOf("/../"u8, StringComparison.Ordinal);
            if (lastDotIndex > wildcardIndex)
            {
                error = Messages.File_specification_cannot_contain_a_parent_directory_that_appears_after_a_recursive_directory_wildcard_Asterisk_Asterisk_Colon_0;
                return error;
            }
        }
        return null;
    }
}
