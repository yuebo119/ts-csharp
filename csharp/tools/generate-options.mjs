import {
    mkdir,
    readFile,
    writeFile,
} from "node:fs/promises";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { referenceRoot, root } from "./common.mjs";

// v7.1.2 moved option declarations from hand-written Go files to a single model
// (tools/scripts/tsc/options.ts). Node 24 can import the TypeScript module directly.
const { options } = await import(pathToFileURL(path.join(referenceRoot, "tools/scripts/tsc/options.ts")).href);
const compilerOptionsGo = await readFile(path.join(referenceRoot, "tsc/internal/core/options_generated.go"), "utf8");
const utf8 = value => `${JSON.stringify(value)}u8`;
const kindOfType = type =>
    type === "Tristate" ? "Boolean"
        : type === "string" ? "String"
            : type === "*int" ? "Number"
                : type === "[]string" || type === "[]PluginImport" ? "List"
                    : type === "*collections.OrderedMap[string, []string]" ? "Object"
                        : "Enum";
const optionKind = option => option.kind ?? kindOfType(option.type);

const constants = Object.fromEntries(
    [...compilerOptionsGo.matchAll(/^\s*(\w+)\s+\w+\s*=\s*(\d+)\b/gm)].map(match => ["core." + match[1], match[2]]));

const enums = {};
const identities = {};
const deprecated = {};
for (const [name, map] of Object.entries(options.enumMaps)) {
    enums[name] = map.values.map(value => value.name);
    identities[name] = map.values.map(value => typeof value.value === "string" ? JSON.stringify(value.value) : value.value.go);
    if (map.deprecatedKeys?.length) deprecated[name] = map.deprecatedKeys;
}
const enumDefinitions = new Map(options.enums.map(definition => [definition.name, definition]));
const messageName = reference => {
    const prefix = "diagnostics.";
    if (!reference.startsWith(prefix)) throw new Error(`Expected diagnostics reference: ${reference}`);
    return `TypeScript.Compiler.Diagnostics.Messages.${reference.slice(prefix.length)}`;
};
const enumMemberNumber = (type, memberName, visited = new Set()) => {
    if (visited.has(memberName)) throw new Error(`Cyclic enum alias ${type}.${memberName}`);
    visited.add(memberName);
    const definition = enumDefinitions.get(type);
    const member = definition?.members.find(candidate => candidate.name === memberName);
    if (!member) return undefined;
    return typeof member.value === "string" ? enumMemberNumber(type, member.value, visited) : member.value;
};
const defaultEnumValue = (option, declaration) => {
    const candidate = declaration.defaultValueDescription;
    if (!candidate || typeof candidate !== "object" || !candidate.go) return { isEnum: false, value: undefined };
    if (!candidate.go.startsWith("core.")) return { isEnum: false, value: undefined };
    const type = option.type;
    const prefix = `core.${type}`;
    if (!candidate.go.startsWith(prefix)) return { isEnum: true, value: "undefined" };
    const memberName = candidate.go.slice(prefix.length);
    const numeric = enumMemberNumber(type, memberName);
    if (numeric === undefined) return { isEnum: true, value: "undefined" };
    const map = options.enumMaps[option.name];
    const names = map
        ? map.values
            .filter(value => typeof value.value === "object" && value.value.go.startsWith(prefix)
                && enumMemberNumber(type, value.value.go.slice(prefix.length)) === numeric)
            .map(value => value.name)
        : [];
    return { isEnum: true, value: names.join("/") || "undefined" };
};
const encodedDefaultValue = (declaration, option) => {
    const candidate = declaration.defaultValueDescription;
    if (candidate === undefined) return null;
    if (typeof candidate === "object") {
        if (candidate.go.startsWith("diagnostics.")) return { description: messageName(candidate.go) };
        if (candidate.go.startsWith("core.")) {
            const resolved = defaultEnumValue(option, declaration);
            return { enumDefault: true, value: resolved.value };
        }
        throw new Error(`Unsupported defaultValueDescription for ${option.name}`);
    }
    return { value: String(candidate) };
};

const rows = [];
function makeRow(option, declaration, group, shortName, includeHelp) {
    const name = option.name;
    const kind = optionKind(option);
    const isFilePath = declaration.isFilePath === true;
    const isConfigOnly = declaration.isTSConfigOnly === true;
    const isCommandLineOnly = declaration.isCommandLineOnly === true;
    const effects = [
        ["affectsDeclarationPath", "DeclarationPath"],
        ["affectsSemanticDiagnostics", "SemanticDiagnostics"],
        ["affectsBuildInfo", "BuildInfo"],
        ["affectsEmit", "Emit"],
    ].filter(([key]) => declaration[key] === true).map(([, effect]) => `OptionEffects.${effect}`);
    const canVary = ["Boolean", "Enum"].includes(kind) && !isCommandLineOnly
        && (effects.length > 0 || ["noEmit", "isolatedModules"].includes(name));
    const element = options.elements[name];
    const elementKind = element?.kind ?? "String";
    const validation = (declaration.extraValidation ?? element?.extraValidation) === "locale" ? "Locale" : "None";
    const allowConfigDir = declaration.allowConfigDirTemplateSubstitution ?? isFilePath;
    const fields = [
        `ElementKind = OptionKind.${elementKind}`,
        `ElementIsFilePath = ${element?.isFilePath === true}`,
        `Minimum = ${declaration.minValue ?? 0}`,
        `AllowConfigDir = ${allowConfigDir}`,
        `PreserveFalsy = ${declaration.listPreserveFalsyValues === true}`,
        `Validation = OptionValidation.${validation}`,
        ...(deprecated[name]?.length ? [`DeprecatedValues = [${deprecated[name].map(utf8).join(", ")}]`] : []),
        ...(effects.length ? [`Effects = ${effects.join(" | ")}`] : []),
        ...(declaration.strictFlag === true ? ["StrictFlag = true"] : []),
        ...(name === "allowJs" && kind === "Boolean" ? ["AllowJsFlag = true"] : []),
        ...(includeHelp && declaration.description ? [`Description = ${messageName(declaration.description.go)}`] : []),
        ...(declaration.category ? [`Category = ${messageName(declaration.category.go)}`] : []),
        ...(() => {
            const encoded = encodedDefaultValue(declaration, option);
            if (!encoded) return [];
            if (encoded.description) return [`DefaultDescription = ${encoded.description}`];
            return [
                ...(encoded.enumDefault ? ["EnumDefaultValue = true"] : []),
                `DefaultValue = ${utf8(encoded.value)}`,
            ];
        })(),
        ...(includeHelp && declaration.showInSimplifiedHelpView === true ? ["SimplifiedHelp = true"] : []),
    ];
    const values = enums[name] ?? [];
    const valueIdentities = identities[name] ?? [];
    return `        new(${utf8(name)}, ${utf8(shortName)}, OptionGroup.${group}, OptionKind.${kind}, ${isFilePath}, ${isConfigOnly}, ${isCommandLineOnly}, [${values.map(utf8).join(", ")}], [${valueIdentities.map(utf8).join(", ")}], ${canVary}) { ${fields.join(", ")} },`;
}
function addDeclaration(option, declaration, group) {
    const primary = makeRow(option, declaration, group, declaration.shortName ?? "", true);
    rows.push(primary);
    if (group === "Compiler" && declaration.group === "commonOptionsWithBuild") {
        rows.push(makeRow(option, declaration, "Build", declaration.shortName ?? "", true));
    }
    for (const shortName of declaration.extraShortNames ?? []) {
        const alias = makeRow(option, declaration, group, shortName, false);
        rows.push(alias);
        if (group === "Compiler" && declaration.group === "commonOptionsWithBuild") {
            rows.push(makeRow(option, declaration, "Build", shortName, false));
        }
    }
}
const byName = new Map(options.compilerOptions.map(option => [option.name, option]));
for (const name of [...options.declarationOrder.commonOptionsWithBuild, ...options.declarationOrder.optionsForCompiler]) {
    const option = byName.get(name);
    if (!option?.declaration) throw new Error(`Missing compiler option declaration: ${name}`);
    addDeclaration(option, option.declaration, "Compiler");
}
for (const option of options.buildOptions) {
    rows.push(makeRow(option, option, "Build", option.shortName ?? "", true));
    for (const shortName of option.extraShortNames ?? []) rows.push(makeRow(option, option, "Build", shortName, false));
}
for (const option of options.typeAcquisition) {
    rows.push(makeRow(option, option, "TypeAcquisition", option.shortName ?? "", true));
}

const wireIdentities = [...new Set([...identities.target, ...identities.module, ...identities.moduleResolution, ...identities.moduleDetection, ...identities.jsx, ...identities.newLine].filter(value => value.startsWith("core.")))].sort();
const wire = wireIdentities.map(identity => {
    if (!(identity in constants)) throw new Error(`Unmapped option wire value ${identity}`);
    return `        _ when identity == ${utf8(identity)} => ${utf8(constants[identity])},`;
});
const text = ["// <auto-generated />", "namespace TypeScript.Compiler.Configuration;", "public static partial class OptionDefinitions", "{", "    public static IReadOnlyList<OptionDefinition> All { get; } = Array.AsReadOnly<OptionDefinition>([", ...rows, "    ]);", "    public static Utf8String EnumValueJson(Utf8String identity) => identity switch", "    {", ...wire, "        _ => identity,", "    };", "}", ""].join("\n");
const target = path.join(root, "csharp/src/TypeScript.Compiler/Configuration/Options.generated.cs");
await mkdir(path.dirname(target), { recursive: true });
if (process.argv.includes("--check")) {
    if ((await readFile(target, "utf8")).replaceAll("\r\n", "\n") !== text) throw new Error("Stale options schema");
}
else await writeFile(target, text);
console.log(`Generated ${rows.length} option declarations`);

const structStart = compilerOptionsGo.indexOf("type CompilerOptions struct {");
const structText = compilerOptionsGo.slice(structStart, compilerOptionsGo.indexOf("\n}", structStart));
const goFields = [...structText.matchAll(/^[ \t]*(\w+)[ \t]+(.+?)[ \t]+`json:"([^,\n]+),omitzero"/gm)]
    .map(([, property, type, name]) => ({ property, type: type.trim(), name }));
if (goFields.length < 125 || goFields.some(field => field.property === "Name")) throw new Error("Incomplete Go CompilerOptions fields");
const fieldOrder = ["// <auto-generated />", "namespace TypeScript.Compiler.Configuration;", "public static partial class OptionDefinitions", "{",
    `    internal static readonly string[] CompilerFieldOrder = [${goFields.map(field => JSON.stringify(field.name)).join(", ")}];`, "}", ""].join("\n");
const fieldOrderPath = path.join(root, "csharp/src/TypeScript.Compiler/Configuration/Options.FieldOrder.generated.cs");
if (process.argv.includes("--check")) {
    if ((await readFile(fieldOrderPath, "utf8")).replaceAll("\r\n", "\n") !== fieldOrder) throw new Error("Stale option field order");
} else await writeFile(fieldOrderPath, fieldOrder);

const enumTypes = new Set(options.enums.map(definition => definition.name));
const pathScalarTypes = new Set(["tspath.RootedDirectoryPath", "tspath.RootedFilePath", "tspath.RootedPath", "tspath.SourceMapLocation"]);
const pathArrayTypes = new Set(["[]tspath.RootedDirectoryPath"]);
const csType = type => type === "Tristate" ? "bool?" : type === "string" || pathScalarTypes.has(type) ? "Utf8String?"
    : type === "[]string" || pathArrayTypes.has(type) ? "Utf8String[]?" : type === "*int" ? "int?"
        : type === "*collections.OrderedMap[string, []string]" ? "IReadOnlyList<KeyValuePair<Utf8String, Utf8String[]>>?"
            : type === "[]PluginImport" || type === "[]JsonElement" ? "JsonElement[]?"
                : enumTypes.has(type) ? type : (() => { throw new Error(`Unsupported CompilerOptions type ${type}`); })();
const typed = ["// <auto-generated />", "#nullable enable", "using System.Text.Json;", "using TypeScript.Compiler.Text;",
    "namespace TypeScript.Compiler.Configuration;", ""];
for (const definition of options.enums) {
    const members = definition.members.filter(member => typeof member.value === "number");
    if (members.length < 2) throw new Error(`Incomplete ${definition.name} enum`);
    typed.push(`public enum ${definition.name}`, "{");
    for (const member of members) typed.push(`    ${member.name} = ${member.value},`);
    typed.push("}", "");
}
typed.push("public sealed partial class CompilerOptions", "{");
for (const field of goFields)
    typed.push(`    public ${csType(field.type)} ${field.property} { get; private set; }`);
typed.push("", "    private void AssignTyped(Utf8String name, JsonElement value, Utf8String? text)", "    {", "        switch (name)", "        {");
for (const field of goFields) {
    let expression;
    if (field.type === "Tristate") expression = "ToBoolean(value)";
    else if (field.type === "string" || pathScalarTypes.has(field.type)) expression = "text";
    else if (field.type === "[]string" || pathArrayTypes.has(field.type)) expression = "ToStrings(value)";
    else if (field.type === "*int") expression = `value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number${field.property}) ? number${field.property} : null`;
    else if (field.type === "*collections.OrderedMap[string, []string]") expression = "ParsePaths(value)";
    else if (field.type === "[]PluginImport" || field.type === "[]JsonElement") expression = "ToObjects(value)";
    else if (enumTypes.has(field.type)) {
        const names = enums[field.name] ?? [];
        const values = identities[field.name] ?? [];
        if (names.length === 0 || names.length !== values.length) throw new Error(`Missing enum map ${field.name}`);
        const alternatives = names.map((name, index) => {
            const value = constants[values[index]];
            if (value === undefined) throw new Error(`Missing enum identity ${values[index]}`);
            return `{ } option when option == ${utf8(name)} => (${field.type})${value}`;
        });
        expression = `value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number${field.property}) ? (${field.type})number${field.property} : text switch { ${alternatives.join(", ")}, _ => default }`;
    }
    typed.push(`            case var _ when name == ${utf8(field.name)}: ${field.property} = ${expression}; break;`);
}
typed.push("        }", "    }", "",
    "    private static bool? ToBoolean(JsonElement value) => value.ValueKind switch",
    "    {",
    "        JsonValueKind.True => true,",
    "        JsonValueKind.False => false,",
    "        _ => null",
    "    };",
    "",
    "    private static Utf8String[]? ToStrings(JsonElement value) => value.ValueKind == JsonValueKind.Array",
    "        ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(JsonStrings.GetString).ToArray() : null;",
    "",
    "    private static JsonElement[]? ToObjects(JsonElement value) => value.ValueKind == JsonValueKind.Array",
    "        ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToArray() : null;",
    "",
    "    internal static IReadOnlyList<KeyValuePair<Utf8String, Utf8String[]>>? ParsePaths(JsonElement value)",
    "    {",
    "        if (value.ValueKind != JsonValueKind.Object) return null;",
    "        var paths = new List<KeyValuePair<Utf8String, Utf8String[]>>();",
    "        foreach (var property in value.EnumerateObject())",
    "        {",
    "            Utf8String name = JsonStrings.GetName(property);",
    "            int index = paths.FindIndex(entry => entry.Key == name);",
    "            var entry = new KeyValuePair<Utf8String, Utf8String[]>(name, ToStrings(property.Value) ?? []);",
    "            if (index >= 0) paths[index] = entry; else paths.Add(entry);",
    "        }",
    "        return paths;",
    "    }",
    "}", "");
const typedText = typed.join("\n");
const typedTarget = path.join(root, "csharp/src/TypeScript.Compiler/Configuration/CompilerOptions.Typed.generated.cs");
if (process.argv.includes("--check")) {
    if ((await readFile(typedTarget, "utf8")).replaceAll("\r\n", "\n") !== typedText)
        throw new Error("Stale typed compiler options");
}
else await writeFile(typedTarget, typedText);
