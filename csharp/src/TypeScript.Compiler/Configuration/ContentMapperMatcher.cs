using TypeScript.Compiler.Hosts;

namespace TypeScript.Compiler.Configuration;

internal sealed class ContentMapperMatcher
{
    private readonly ContentMapper[] mappers;
    private readonly FilePattern[]?[] includes;
    private readonly bool caseSensitive;
    private readonly StringComparison comparison;

    public ContentMapperMatcher(ContentMapper[] mappers, Utf8String baseDirectory, bool caseSensitive)
    {
        this.mappers = mappers;
        this.caseSensitive = caseSensitive;
        comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        includes = new FilePattern[]?[mappers.Length];
        for (int i = 0; i < mappers.Length; i++)
        {
            if (mappers[i].Include is not { } include)
                continue;
            if (include.Length == 0)
            {
                includes[i] = [];
                continue;
            }
            var patterns = new List<FilePattern>(include.Length);
            foreach (Utf8String spec in include)
            {
                Utf8String absolute = CompilerPath.IsAbsolute(spec) ? spec : CompilerPath.Resolve(baseDirectory, spec);
                var pattern = new FilePattern(absolute, caseSensitive, exclude: false, matchAllNames: true);
                if (pattern.Valid)
                    patterns.Add(pattern);
            }
            includes[i] = patterns.ToArray();
        }
    }

    public ContentMapper? GetMapperForFileName(Utf8String fileName) => Match(fileName).Mapper;

    public Utf8String ExtensionForFileName(Utf8String fileName) => Match(fileName).Extension;

    private (ContentMapper? Mapper, Utf8String Extension) Match(Utf8String fileName)
    {
        ContentMapper? fallback = null;
        Utf8String longestExtension = default;
        for (int i = 0; i < mappers.Length; i++)
        {
            var mapper = mappers[i];
            Utf8String extension = LongestExtension(fileName, mapper.Extensions, caseSensitive);
            if (extension.IsEmpty)
                continue;
            if (mapper.Include is not null)
            {
                var patterns = includes[i];
                if (patterns is null || patterns.Length == 0)
                    continue;
                if (!patterns.Any(pattern => pattern.Matches(fileName)))
                    continue;
                return (mapper, extension);
            }
            if (extension.Length > longestExtension.Length)
            {
                fallback = mapper;
                longestExtension = extension;
            }
        }
        return (fallback, longestExtension);
    }

    public bool HasRegisteredExtension(Utf8String fileName)
    {
        foreach (var mapper in mappers)
            if (!LongestExtension(fileName, mapper.Extensions, caseSensitive).IsEmpty)
                return true;
        return false;
    }

    public bool IsUnclaimed(Utf8String fileName) =>
        HasRegisteredExtension(fileName) && GetMapperForFileName(fileName) is null;

    internal static Utf8String LongestExtension(Utf8String path, IReadOnlyList<Utf8String> extensions, bool caseSensitive)
    {
        path = CompilerPath.RemoveTrailingSeparator(path);
        StringComparison comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        Utf8String longest = default;
        foreach (Utf8String extension in extensions)
        {
            if (extension.Length <= longest.Length)
                continue;
            if (path.Length >= extension.Length && path.Span[(path.Length - extension.Length)..].Equals(extension.Span, comparison))
                longest = path[(path.Length - extension.Length)..];
        }
        return longest;
    }
}
