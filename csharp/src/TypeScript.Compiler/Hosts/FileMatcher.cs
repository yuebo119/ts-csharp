namespace TypeScript.Compiler.Hosts;

public static class FileMatcher
{
    /// <summary>Enumerates matching files in include order and deterministic directory order. A negative depth is unlimited.</summary>
    public static Utf8String[] ReadDirectory(IFileSystem fileSystem, Utf8String directory, Utf8String currentDirectory,
        IReadOnlyList<Utf8String>? extensions = null, IReadOnlyList<Utf8String>? excludes = null, IReadOnlyList<Utf8String>? includes = null,
        int depth = -1, CancellationToken cancellation = default)
    {
        directory = CompilerPath.Normalize(directory);
        Utf8String absolute = CompilerPath.Resolve(currentDirectory, directory);
        var includePatterns = (includes ?? []).Select(
            p => new FilePattern(CompilerPath.Resolve(absolute, p), fileSystem.CaseSensitive)).ToArray();
        var excludePatterns = (excludes ?? []).Select(
            p => new FilePattern(CompilerPath.Resolve(absolute, p), fileSystem.CaseSensitive, true)).ToArray();
        var roots = new List<Utf8String> { absolute };
        foreach (Utf8String candidate in includePatterns.Select(p => p.SearchRoot).Order(Utf8StringComparer.Ordinal))
            if (!roots.Any(root => CompilerPath.Contains(root, candidate, fileSystem.CaseSensitive)))
                roots.Add(candidate);
        var results = Enumerable.Range(0, Math.Max(1, includePatterns.Length)).Select(_ => new List<Utf8String>()).ToArray();
        var pending = new Stack<(Utf8String Path, int Depth, bool Link)>();
        foreach (Utf8String root in roots.AsEnumerable().Reverse())
            pending.Push((root, depth, true));
        var visited = new HashSet<Utf8String>(fileSystem.CaseSensitive ? Utf8StringComparer.Ordinal : Utf8StringComparer.OrdinalIgnoreCase);
        while (pending.TryPop(out var item))
        {
            cancellation.ThrowIfCancellationRequested();
            // visited 承担去重与链接环检测，只有符号链接/junction 需要 RealPath 归一；
            // 普通目录的名字来自父目录枚举、拼写与磁盘一致，直接登记。根目录按链接处理
            // （用户拼写可能是链接或大小写变体）。不回填 SymbolicLinks 的实现按未知处理，
            // 对全部子目录退回 RealPath 的旧行为。
            if (!visited.Add(item.Link ? fileSystem.RealPath(item.Path) : item.Path))
                continue;
            // Missing include roots (a common shape before the directory exists) would otherwise
            // throw and catch a DirectoryNotFoundException from the enumerator on every build.
            if (!fileSystem.DirectoryExists(item.Path))
                continue;
            DirectoryEntries entries = fileSystem.GetAccessibleEntries(item.Path);
            int extensionCount = extensions?.Count ?? 0;
            bool includeAbsolute = CompilerPath.IsAbsolute(directory);
            for (int fileIndex = 0; fileIndex < entries.Files.Length; fileIndex++)
            {
                Utf8String file = entries.Files[fileIndex];
                if (extensionCount > 0)
                {
                    bool extensionMatch = false;
                    for (int e = 0; e < extensionCount; e++)
                        if (file.EndsWith(extensions![e], StringComparison.Ordinal)) { extensionMatch = true; break; }
                    if (!extensionMatch) continue;
                }
                Utf8String path = CompilerPath.Combine(item.Path, file);
                bool excluded = false;
                for (int p = 0; p < excludePatterns.Length; p++)
                    if (excludePatterns[p].Matches(path)) { excluded = true; break; }
                if (excluded) continue;
                int index = includePatterns.Length == 0 ? 0 : -1;
                for (int p = 0; p < includePatterns.Length; p++)
                    if (includePatterns[p].Matches(path)) { index = p; break; }
                if (index >= 0)
                    results[index].Add(includeAbsolute
                        ? path
                        : CompilerPath.Relative(currentDirectory, path, fileSystem.CaseSensitive));
            }
            if (item.Depth == 1)
                continue;
            for (int childIndex = entries.Directories.Length - 1; childIndex >= 0; childIndex--)
            {
                Utf8String child = entries.Directories[childIndex];
                Utf8String path = CompilerPath.Combine(item.Path, child);
                bool excluded = false;
                for (int p = 0; p < excludePatterns.Length; p++)
                    if (excludePatterns[p].Matches(path, true)) { excluded = true; break; }
                if (excluded) continue;
                if (includePatterns.Length != 0)
                {
                    bool included = false;
                    for (int p = 0; p < includePatterns.Length; p++)
                        if (includePatterns[p].Matches(path, true)) { included = true; break; }
                    if (!included) continue;
                }
                pending.Push((path, item.Depth > 1 ? item.Depth - 1 : -1, entries.SymbolicLinks?.Contains(child) ?? true));
            }
        }
        if (results.Length == 1) return results[0].ToArray();
        int totalCount = 0;
        foreach (var list in results) totalCount += list.Count;
        var merged = new Utf8String[totalCount];
        int offset = 0;
        foreach (var list in results)
        {
            list.CopyTo(merged, offset);
            offset += list.Count;
        }
        return merged;
    }

    /// <summary>Directories that must be watched for new root files; true requests recursive watching.</summary>
    public static IReadOnlyDictionary<Utf8String, bool> WildcardDirectories(
        IEnumerable<Utf8String> includes,
        IEnumerable<Utf8String> excludes,
        Utf8String directory,
        bool caseSensitive)
    {
        var result = new Dictionary<Utf8String, bool>(caseSensitive ? Utf8StringComparer.Ordinal : Utf8StringComparer.OrdinalIgnoreCase);
        var excludePatterns = excludes.Select(p => new FilePattern(CompilerPath.Resolve(directory, p), caseSensitive, true)).ToArray();
        foreach (Utf8String include in includes)
        {
            Utf8String pattern = CompilerPath.Resolve(directory, include);
            if (excludePatterns.Any(p => p.Matches(pattern)))
                continue;
            int wildcard = pattern.AsSpan().IndexOfAny((byte)'*', (byte)'?');
            Utf8String path;
            bool recursive;
            if (wildcard >= 0)
            {
                int separator = pattern.LastIndexOf((byte)'/', wildcard);
                if (separator < 0)
                    continue;
                path = pattern[..separator];
                recursive = wildcard < pattern.LastIndexOf((byte)'/');
            }
            else
            {
                if (CompilerPath.BaseName(pattern).AsSpan().ContainsAny((byte)'.', (byte)'*', (byte)'?'))
                    continue;
                path = CompilerPath.RemoveTrailingSeparator(pattern);
                recursive = true;
            }
            result[path] = recursive || result.GetValueOrDefault(path);
        }
        foreach (Utf8String path in result.Keys.ToArray())
            if (result.Any(
                pair => pair.Value && !result.Comparer.Equals(pair.Key, path) && CompilerPath.Contains(pair.Key, path, caseSensitive)))
                result.Remove(path);
        return result;
    }
}
