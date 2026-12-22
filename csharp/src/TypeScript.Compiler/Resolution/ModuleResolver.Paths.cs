using TypeScript.Compiler.Text;
using System.Text;
using System.Text.Json;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Hosts;

namespace TypeScript.Compiler.Resolution;

public sealed partial class ModuleResolver
{
    private sealed partial class Request
    {
        private ResolvedModule? RelativeLoad(Extensions ext, Utf8String candidate, bool considerPackage = true)
        {
            Message(Messages.Loading_module_as_file_Slash_folder_candidate_module_location_0_target_file_types_Colon_1, candidate, ExtensionNames(ext));
            if (!CompilerPath.HasTrailingSeparator(candidate))
            {
                if (!DirectoryExists(CompilerPath.DirectoryName(candidate)))
                {
                    Message(Messages.Directory_0_does_not_exist_skipping_all_lookups_in_it, CompilerPath.DirectoryName(candidate));
                    return null;
                }
                if (LoadFile(ext, candidate) is { } file)
                    return considerPackage ? WithPackage(file, PackageForFile(file.FileName)) : file;
            }
            if (!DirectoryExists(candidate))
            {
                Message(Messages.Directory_0_does_not_exist_skipping_all_lookups_in_it, candidate);
                return null;
            }
            if (esm) return null;
            return LoadDirectory(ext, candidate, considerPackage ? Package(candidate) : null);
        }

        private ResolvedModule? LoadFile(Extensions ext, Utf8String candidate, bool implicitExtensions = true)
        {
            if (CompilerPath.BaseName(candidate).Contains((byte)'.'))
            {
                if ((ext & Extensions.TypeScript) != 0 && resolver.AllContentMapperExtensions.Length > resolver.extraExtensions.Length)
                {
                    var (allStem, allExtension) = SplitExtension(candidate, resolver.AllContentMapperExtensions);
                    if (!resolver.IsOwnExtension(allExtension) && resolver.IsProjectReferenceExtension(allExtension)
                        && TryMappedProjectReferenceSource(allStem, allExtension) is { } mapped)
                        return mapped;
                }
                var (stem, original) = SplitExtension(candidate, resolver.extraExtensions);
                Trace(Utf8Literals.Extension, candidate, original);
                Message(Messages.File_name_0_has_a_1_extension_stripping_it, candidate, original);
                if (AddExtensions(ext, stem, original) is { } file)
                    return file;
            }
            return !esm && implicitExtensions ? AddExtensions(ext, candidate, Utf8String.Empty) : null;
        }

        private (Utf8String Stem, Utf8String Extension) SplitExtension(Utf8String candidate, IReadOnlyList<Utf8String> extensions)
        {
            Utf8String extension = Extension(candidate);
            if (!IsTypeScript(extension) && !(extension == ".js"u8 || extension == ".jsx"u8 || extension == ".mjs"u8 || extension == ".cjs"u8 || extension == ".json"u8))
            {
                Utf8String longest = extensions.Count == 0 ? default
                    : ContentMapperMatcher.LongestExtension(candidate, extensions, caseSensitive: resolver.fs.CaseSensitive);
                if (!longest.IsEmpty)
                    extension = longest;
            }
            return (candidate[..^extension.Length], extension);
        }

        private ResolvedModule? AddExtensions(Extensions ext, Utf8String stem, Utf8String original)
        {
            if (!DirectoryExists(CompilerPath.DirectoryName(stem)))
                return null;
            Utf8String[] candidates = original switch
            {
                _ when original == ".mjs"u8 || original == ".mts"u8 || original == ".d.mts"u8 => [Utf8Literals.Mts, Utf8Literals.DMts, Utf8Literals.Mjs],
                _ when original == ".cjs"u8 || original == ".cts"u8 || original == ".d.cts"u8 => [Utf8Literals.Cts, Utf8Literals.DCts, Utf8Literals.Cjs],
                _ when original == ".json"u8 => [Utf8Literals.DJsonTs, Utf8Literals.Json],
                _ when original == ".tsx"u8 || original == ".jsx"u8 => [Utf8Literals.Tsx, Utf8Literals.Ts, Utf8Literals.DTs, Utf8Literals.Jsx, Utf8Literals.Js],
                _ when original == ".ts"u8 || original == ".d.ts"u8 || original == ".js"u8 || original == ""u8 => [Utf8Literals.Ts, Utf8Literals.Tsx, Utf8Literals.DTs, Utf8Literals.Js, Utf8Literals.Jsx],
                _ => []
            };
            if (configLookup && (original == ".ts"u8 || original == ".d.ts"u8 || original == ".js"u8 || original == ""u8))
                candidates = [Utf8Literals.Json];
            if (candidates.Length == 0)
            {
                if ((ext & Extensions.TypeScript) != 0 && resolver.IsOwnExtension(original)
                    && TryFile(stem + original, original) is { } extra)
                    return new(extra, original, UsingExtraExtension: true);
                if ((ext & Extensions.Declaration) != 0 && !CompilerPath.IsDeclarationFile(stem + original))
                {
                    // Overlapping registrations can emit declaration names using different extensions.
                    Utf8String fileName = stem + original;
                    for (Utf8String extension = original; extension.Length != 0;
                         extension = ContentMapperMatcher.LongestExtension(extension[1..], resolver.extraExtensions, caseSensitive: resolver.fs.CaseSensitive))
                    {
                        Utf8String declaration = ".d"u8 + extension + ".ts"u8;
                        if (TryFile(fileName[..^extension.Length] + declaration) is { } file)
                            return External(new(file, declaration));
                    }
                }
                return null;
            }
            foreach (Utf8String extension in candidates)
            {
                if ((ext & ExtensionKind(extension)) == 0)
                    continue;
                if (TryFile(stem + extension) is { } file)
                    return External(new(file, extension, UsingTsExtension: !fromConfig && IsTypeScript(original)
                        && ExtensionKind(extension) is Extensions.TypeScript or Extensions.Declaration));
            }
            return null;
        }

        private static Extensions ExtensionKind(Utf8String extension) => CompilerPath.IsDeclarationFile(Utf8Literals.F + extension) ? Extensions.Declaration
            : (extension == ".ts"u8 || extension == ".tsx"u8 || extension == ".mts"u8 || extension == ".cts"u8) ? Extensions.TypeScript
            : extension == Utf8Literals.Json ? Extensions.Json : Extensions.JavaScript;

        // Go TryGetExtensionFromPath: only a known TS/JS/JSON extension counts as an explicit
        // extension in a paths substitution; foreign extensions (content-mapper registrations)
        // resolve through the extra-extension lookup instead.
        private static Utf8String KnownExtension(Utf8String path)
        {
            foreach (Utf8String ext in new Utf8String[] { Utf8Literals.DTs, Utf8Literals.DMts, Utf8Literals.DCts, Utf8Literals.Mjs, Utf8Literals.Mts, Utf8Literals.Cjs, Utf8Literals.Cts, Utf8Literals.Ts, Utf8Literals.Js, Utf8Literals.Tsx, Utf8Literals.Jsx, Utf8Literals.Json })
                if (path.Length > ext.Length && path.EndsWith(ext, StringComparison.Ordinal))
                    return ext;
            return Utf8String.Empty;
        }

        private Utf8String? TryFile(Utf8String candidate, Utf8String extension = default)
        {
            // Go tryFile: an explicitly supplied extension only survives when it is a content
            // mapper registration; otherwise the known extension of the candidate path is used.
            Utf8String ext = extension;
            if (ext.IsEmpty || !resolver.IsContentMapperExtension(ext))
                ext = KnownExtension(candidate);
            Utf8String[]? suffixes = options.ModuleSuffixes;
            foreach (Utf8String suffix in suffixes is { Length: > 0 } ? suffixes : [Utf8String.Empty])
            {
                cancellation.ThrowIfCancellationRequested();
                Utf8String path = candidate[..^ext.Length] + suffix + ext;
                locations.Add(path);
                bool exists = resolver.FileExists(path);
                if (exists && UnclaimedContentMapperFile(path) is { IsEmpty: false } unclaimed)
                {
                    if (resolver.ContentMapperFileMatcher?.HasRegisteredExtension(unclaimed) == true)
                    {
                        Message(Messages.File_0_has_a_registered_content_mapper_extension_but_does_not_match_any_content_mapper_s_include, unclaimed);
                        if (unclaimedCandidate.IsEmpty)
                            unclaimedCandidate = unclaimed;
                    }
                    exists = false;
                }
                Trace(Utf8Literals.File, path, exists ? Utf8Literals.Exists : Utf8Literals.Missing);
                Message(exists ? Messages.File_0_exists_use_it_as_a_name_resolution_result : Messages.File_0_does_not_exist, path);
                if (exists)
                    return path;
            }
            return null;
        }

        private Utf8String LoadedPath(Utf8String fileName)
        {
            bool resolveSymlink = options.PreserveSymlinks != true
                && fileName.Contains("/node_modules/"u8, StringComparison.OrdinalIgnoreCase)
                && !Relative(name);
            return CompilerPath.Normalize(resolveSymlink ? resolver.RealPathCached(fileName) : fileName);
        }

        private ResolvedModule? TryMappedProjectReferenceSource(Utf8String extensionless, Utf8String extension)
        {
            Utf8String[] suffixes = options.ModuleSuffixes is { Length: > 0 } value ? value : [Utf8String.Empty];
            foreach (Utf8String suffix in suffixes)
            {
                Utf8String path = extensionless + suffix + extension;
                if (!resolver.FileExists(path))
                {
                    Message(Messages.File_0_does_not_exist, path);
                    continue;
                }
                if (!resolver.IsProjectReferenceSource(LoadedPath(path)))
                    continue;
                Message(Messages.File_0_exists_use_it_as_a_name_resolution_result, path);
                return new(path, extension, UsingExtraExtension: true);
            }
            return null;
        }

        private Utf8String UnclaimedContentMapperFile(Utf8String fileName)
        {
            var matcher = resolver.ContentMapperFileMatcher;
            if (ContentMapperMatcher.LongestExtension(fileName, resolver.AllContentMapperExtensions, caseSensitive: resolver.fs.CaseSensitive).IsEmpty)
                return default;
            fileName = LoadedPath(fileName);
            if (matcher is null && !ContentMapperMatcher.LongestExtension(fileName, resolver.extraExtensions, caseSensitive: resolver.fs.CaseSensitive).IsEmpty
                || matcher?.GetMapperForFileName(fileName) is not null
                || resolver.IsProjectReferenceSource(fileName))
                return default;
            return fileName;
        }

        private ResolvedModule? LoadDirectory(Extensions ext, Utf8String candidate, PackageJson? package)
        {
            Utf8String? packageFile = null;
            JsonElement versionPaths = package is null ? default : VersionPaths(package);
            if (package is not null && candidate.TrimEnd((byte)'/').Equals(package.Directory,
                fs.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            {
                if (configLookup)
                    packageFile = PathField(package, Utf8Literals.Tsconfig);
                else if ((ext & Extensions.Declaration) != 0)
                    packageFile = PathField(package, Utf8Literals.Typings) ?? PathField(package, Utf8Literals.Types);
                if (!configLookup)
                    packageFile ??= PathField(package, Utf8Literals.Main);
            }
            ResolvedModule? Load(Utf8String path)
            {
                if (PackageFile(ext, path, packageFile ?? Utf8String.Empty) is { } file)
                    return file;
                bool savedEsm = esm, savedConfig = fromConfig;
                fromConfig = true;
                if (package is not null && package.Type != Utf8Literals.Module)
                    esm = false;
                try
                {
                    return RelativeLoad(ext == Extensions.Declaration ? ext | Extensions.TypeScript : ext, path, false);
                }
                finally
                {
                    esm = savedEsm;
                    fromConfig = savedConfig;
                }
            }
            Utf8String index = CompilerPath.Combine(candidate, configLookup ? Utf8Literals.Tsconfig : Utf8Literals.Index);
            if (versionPaths is { ValueKind: JsonValueKind.Object } paths
                && (packageFile is null || CompilerPath.Contains(candidate, packageFile.Value, true))
                && CompilerOptions.ParsePaths(paths) is { } mappings)
            {
                Utf8String module = CompilerPath.Relative(candidate, packageFile ?? index, true);
                if (Paths(module, candidate, mappings, Load) is { } mapped)
                    return mapped;
            }
            if (packageFile is not null && Load(packageFile.Value) is { } result)
                return result;
            return !esm && DirectoryExists(candidate) ? LoadFile(ext, index) : null;
        }

        private Utf8String? PathField(PackageJson package, Utf8String name)
        {
            if (package.String(name) is not { Length: > 0 } value)
            {
                Trace(Utf8Literals.FieldUnavailable, package.Directory, name + Utf8Literals.Colon + Utf8String.EnumName(package.Get(name).ValueKind));
                Message(package.Get(name).ValueKind == JsonValueKind.String ? Messages.X_package_json_had_a_falsy_0_field
                    : Messages.X_package_json_does_not_have_a_0_field, name);
                return null;
            }
            Utf8String result = CompilerPath.Resolve(package.Directory, value);
            Trace(Utf8Literals.Field, result, name + Utf8Literals.Colon + value);
            Message(Messages.X_package_json_has_0_field_1_that_references_2, name, value, result);
            return result;
        }

        private ResolvedModule? PackageFile(Extensions ext, Utf8String candidate, Utf8String pattern)
        {
            Utf8String extension = Extension(candidate);
            Extensions kind = ExtensionKind(extension);
            if (kind is Extensions.TypeScript or Extensions.Declaration && (ext & kind) != 0)
                return TryFile(candidate) is { } file ? External(new(file, extension, UsingTsExtension: pattern.EndsWith((byte)'*'))) : null;
            bool saved = fromConfig;
            fromConfig = true;
            try
            {
                return LoadFile(ext, candidate, false);
            }
            finally
            {
                fromConfig = saved;
            }
        }

        private ResolvedModule? Paths(
            Utf8String module,
            Utf8String directory,
            IReadOnlyList<KeyValuePair<Utf8String, Utf8String[]>> paths,
            Func<Utf8String, ResolvedModule?> load)
        {
            KeyValuePair<Utf8String, Utf8String[]>? best = null;
            Utf8String star = default;
            int bestPrefix = -1;
            foreach (var entry in paths)
            {
                if (entry.Key == module)
                {
                    best = entry;
                    star = Utf8String.Empty;
                    break;
                }
                int index = entry.Key.IndexOf((byte)'*');
                if (index < 0 || entry.Key.IndexOf((byte)'*', index + 1) >= 0 || index <= bestPrefix)
                    continue;
                if (module.Length < entry.Key.Length - 1 || !module.StartsWith(entry.Key[..index], StringComparison.Ordinal)
                    || !module.EndsWith(entry.Key[(index + 1)..], StringComparison.Ordinal))
                    continue;
                best = entry;
                bestPrefix = index;
                star = module.Substring(index, module.Length - entry.Key.Length + 1);
            }
            if (best is not { } matched)
                return null;
            Trace(Utf8Literals.Paths, module, matched.Key);
            Message(Messages.Module_name_0_matched_pattern_1, module, matched.Key);
            foreach (Utf8String substitution in matched.Value)
            {
                int index = substitution.IndexOf((byte)'*');
                Utf8String candidate = CompilerPath.Resolve(
                    directory,
                    index < 0 ? substitution : substitution[..index] + star + substitution[(index + 1)..]);
                Utf8String extension = KnownExtension(substitution);
                Trace(Utf8Literals.Substitution, candidate, substitution);
                Message(Messages.Trying_substitution_0_candidate_module_location_Colon_1, substitution,
                    index < 0 ? substitution : substitution[..index] + star + substitution[(index + 1)..]);
                if (extension.Length != 0 && TryFile(candidate) is { } direct)
                    return External(new(direct, extension));
                bool saved = fromConfig;
                fromConfig |= extension.Length != 0;
                try
                {
                    if (load(candidate) is { } result)
                        return result;
                }
                finally
                {
                    fromConfig = saved;
                }
            }
            return null;
        }

        private PackageJson? PackageForFile(Utf8String file)
        {
            int index = file.LastIndexOf("/node_modules/"u8, StringComparison.Ordinal);
            if (index < 0)
                return null;
            (Utf8String package, _) = PackageName(file[(index + 14)..]);
            return Package(file[..(index + 14)] + package);
        }

        private ResolvedModule WithPackage(ResolvedModule file, PackageJson? package)
        {
            file = External(file);
            if (!file.IsResolved || package?.Name is not { } name || package.Version is not { } version)
                return file;
            if (file.PackageId is not null) return file;
            Utf8String path = CompilerPath.Normalize(resolver.RealPathCached(package.Directory));
            int index = path.LastIndexOf("/node_modules"u8, StringComparison.Ordinal);
            var peers = new Utf8StringBuilder();
            if (package.Get(Utf8Literals.PeerDependencies).ValueKind == JsonValueKind.Undefined)
                Message(Messages.X_package_json_does_not_have_a_0_field, Utf8Literals.PeerDependencies);
            else if (package.Dependencies().Any(d => d.Field == Utf8Literals.PeerDependencies))
            {
                Message(Messages.X_package_json_has_a_peerDependencies_field);
                Message(Messages.Resolving_real_path_for_0_result_1, package.Directory, path);
            }
            if (index >= 0)
                foreach (var peer in package.Dependencies().Where(d => d.Field == Utf8Literals.PeerDependencies).OrderBy(
                    d => d.Name,
                    Utf8StringComparer.Ordinal))
                    if (Package(path[..(index + 13)] + Utf8Literals.Slash + peer.Name) is { } peerPackage)
                    {
                        peers.Append((byte)'+').Append(peer.Name).Append((byte)'@').Append(peerPackage.Version ?? ""u8);
                        Message(Messages.Found_peerDependency_0_with_1_version, peer.Name, peerPackage.Version ?? ""u8);
                    }
                    else Message(Messages.Failed_to_find_peerDependency_0, peer.Name);
            Utf8String submodule = file.FileName.Length > package.Directory.Length ? file.FileName[(package.Directory.Length + 1)..] : Utf8String.Empty;
            return file with { PackageId = new(name, submodule, version, peers.ToUtf8String()) };
        }

        private JsonElement VersionPaths(PackageJson package)
        {
            if (package.Get(Utf8Literals.TypesVersions).ValueKind == JsonValueKind.Undefined)
                Message(Messages.X_package_json_does_not_have_a_0_field, Utf8Literals.TypesVersions);
            return package.VersionPaths(resolver.CompilerVersion);
        }
    }
}
