using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Projects;

namespace TypeScript.Compiler.LanguageServer;

internal readonly record struct ContentMapperSelector(Utf8String Base, Utf8String Pattern, Utf8String Extension);

internal static class ContentMapperSelectors
{
    internal static Utf8String ExtensionPattern(Utf8String extension) => "**/*"u8 + extension;

    internal static int Compare(ContentMapperSelector a, ContentMapperSelector b)
    {
        int result = Utf8StringComparer.Ordinal.Compare(a.Base, b.Base);
        if (result != 0)
            return result;
        result = Utf8StringComparer.Ordinal.Compare(a.Pattern, b.Pattern);
        return result != 0 ? result : Utf8StringComparer.Ordinal.Compare(a.Extension, b.Extension);
    }

    private static bool IsImplicitGlob(Utf8String component) =>
        component.Span.IndexOfAny((byte)'.', (byte)'*', (byte)'?') < 0;

    private static Utf8String ReplaceGlobChars(Utf8String pattern)
    {
        var builder = new Utf8StringBuilder(pattern.Length);
        foreach (byte value in pattern.Span)
            builder.Append(value switch
            {
                (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' => (byte)'?',
                _ => value
            });
        return builder.ToUtf8String();
    }

    // Returns the selector pattern for a project-relative include glob and registered extension.
    internal static Utf8String? Pattern(Utf8String include, Utf8String extension)
    {
        Utf8String pattern = CompilerPath.NormalizeSlashes(include);
        if (IsImplicitGlob(CompilerPath.BaseName(pattern)))
            pattern = CompilerPath.Combine(pattern, "**/*"u8);
        pattern = ReplaceGlobChars(pattern);
        Utf8String lowerPattern = pattern.ToLowerInvariant();
        Utf8String lowerExtension = extension.ToLowerInvariant();
        if (lowerPattern.EndsWith(lowerExtension, StringComparison.Ordinal))
            return pattern;
        if (pattern.Span.IndexOfAny((byte)'*', (byte)'?') < 0)
            return null;
        if (pattern.EndsWith("*"u8, StringComparison.Ordinal))
        {
            Utf8String last = CompilerPath.BaseName(pattern);
            if (last[..^1].Span.IndexOfAny((byte)'.', (byte)'*', (byte)'?') < 0)
                return pattern + extension;
        }
        return pattern;
    }

    internal static ContentMapperSelector Create(Utf8String baseDirectory, Utf8String pattern, Utf8String extension)
    {
        Utf8String prefix = pattern;
        int wildcard = pattern.Span.IndexOfAny((byte)'*', (byte)'?');
        if (wildcard >= 0)
            prefix = pattern[..wildcard];
        int baseLength = Math.Max(CompilerPath.RootLength(pattern), prefix.LastIndexOf((byte)'/'));
        Utf8String selectorBase = baseDirectory;
        if (baseLength > 0)
        {
            selectorBase = CompilerPath.Resolve(baseDirectory, pattern[..baseLength]);
            Utf8String tail = pattern[baseLength..];
            pattern = tail.StartsWith("/"u8, StringComparison.Ordinal) ? tail[1..] : tail;
        }
        return new(selectorBase, pattern, extension);
    }

    internal static List<ContentMapperSelector> Collect(ProjectWorkspaceSnapshot snapshot)
    {
        var selectors = new List<ContentMapperSelector>();
        foreach (var config in snapshot.Configurations.Values)
        {
            Utf8String baseDirectory = config.BaseDirectory.IsEmpty
                ? config.FileName.IsEmpty ? Utf8String.Empty : CompilerPath.DirectoryName(config.FileName)
                : config.BaseDirectory;
            foreach (var mapper in config.ContentMappers)
            {
                if (mapper.Include is { } includes)
                {
                    foreach (var includeSpec in includes)
                    {
                        Utf8String include = CompilerPath.Resolve(baseDirectory, includeSpec);
                        foreach (var extension in mapper.Extensions)
                            if (Pattern(include, extension) is { } pattern)
                                selectors.Add(Create(baseDirectory, pattern, extension));
                    }
                }
                else
                {
                    foreach (var extension in mapper.Extensions)
                        selectors.Add(new(default, ExtensionPattern(extension), extension));
                }
            }
        }
        foreach (var mapper in snapshot.InferredContentMappers)
            foreach (var extension in mapper.Extensions)
                selectors.Add(new(default, ExtensionPattern(extension), extension));
        selectors.Sort(Compare);
        if (selectors.Count > 1)
        {
            int write = 1;
            for (int read = 1; read < selectors.Count; read++)
                if (selectors[read] != selectors[write - 1])
                    selectors[write++] = selectors[read];
            selectors.RemoveRange(write, selectors.Count - write);
        }
        return selectors;
    }
}
