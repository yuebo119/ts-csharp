using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Configuration;

internal readonly record struct ExtensionRewrite(Utf8String Source, Utf8String Target, bool Runtime);

internal static class ContentMapperRewrites
{
    internal static ExtensionRewrite[] Compute(ContentMapper[] mappers, bool ignoreCase)
    {
        var result = new List<ExtensionRewrite>();
        bool hasNonIdentity = false;
        foreach (var mapper in mappers)
        {
            foreach (Utf8String source in mapper.Extensions)
            {
                Utf8String target = mapper.TryGetOutputExtension(source, ignoreCase, out var output) ? output : source;
                bool identity = source == target || ignoreCase && source.Equals(target, StringComparison.OrdinalIgnoreCase);
                if (identity)
                    target = source;
                else
                    hasNonIdentity = true;
                result.Add(new(source, target, mapper.Include is null));
            }
        }
        if (!hasNonIdentity)
            return [];
        // Longest extensions first so the runtime helper's first-match lookup selects the most specific mapping.
        return result.OrderByDescending(rewrite => rewrite.Source.Length).ToArray();
    }

    internal static bool TryFind(IReadOnlyList<ExtensionRewrite> rewrites, Utf8String path, bool caseSensitive,
        out ExtensionRewrite best)
    {
        best = default;
        StringComparison comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var rewrite in rewrites)
        {
            if (rewrite.Source.Length <= best.Source.Length || path.Length <= rewrite.Source.Length)
                continue;
            if (path.AsSpan(path.Length - rewrite.Source.Length).Equals(rewrite.Source.Span, comparison))
                best = rewrite;
        }
        return !best.Source.IsEmpty;
    }

    internal static bool IsIdentity(ExtensionRewrite rewrite, bool caseSensitive) =>
        rewrite.Source == rewrite.Target
        || !caseSensitive && rewrite.Source.Equals(rewrite.Target, StringComparison.OrdinalIgnoreCase);

    internal static Utf8String RewriteFileName(Utf8String path, IReadOnlyList<ExtensionRewrite> rewrites, bool caseSensitive,
        out bool rewritten)
    {
        rewritten = false;
        if (!TryFind(rewrites, path, caseSensitive, out var rewrite) || IsIdentity(rewrite, caseSensitive))
            return path;
        rewritten = true;
        return Utf8String.Concat(path[..(path.Length - rewrite.Source.Length)], rewrite.Target);
    }

    internal static Utf8String RewriteSpecifier(Utf8String specifier, IReadOnlyList<ExtensionRewrite> rewrites, bool caseSensitive,
        out bool rewritten)
    {
        rewritten = false;
        if (!TryFind(rewrites, specifier, caseSensitive, out var rewrite) || IsIdentity(rewrite, caseSensitive))
            return specifier;
        rewritten = true;
        return Utf8String.Concat(specifier[..(specifier.Length - rewrite.Source.Length)], rewrite.Target);
    }

    internal static bool IsRelative(Utf8String specifier) =>
        specifier.Span.SequenceEqual("."u8) || specifier.Span.SequenceEqual(".."u8)
        || specifier.StartsWith("./"u8, StringComparison.Ordinal) || specifier.StartsWith("../"u8, StringComparison.Ordinal)
        || specifier.StartsWith(".\\"u8, StringComparison.Ordinal) || specifier.StartsWith("..\\"u8, StringComparison.Ordinal);

    private static bool IsDeclarationFileName(Utf8String path) =>
        path.EndsWith(".d.ts"u8, StringComparison.Ordinal) || path.EndsWith(".d.mts"u8, StringComparison.Ordinal)
        || path.EndsWith(".d.cts"u8, StringComparison.Ordinal);

    private static bool HasTsFileExtension(Utf8String path) =>
        path.EndsWith(".ts"u8, StringComparison.Ordinal) || path.EndsWith(".tsx"u8, StringComparison.Ordinal)
        || path.EndsWith(".mts"u8, StringComparison.Ordinal) || path.EndsWith(".cts"u8, StringComparison.Ordinal);

    internal static bool ShouldRewriteExtension(Utf8String specifier, IReadOnlyList<ExtensionRewrite> rewrites, bool caseSensitive)
    {
        if (!IsRelative(specifier) || IsDeclarationFileName(specifier))
            return false;
        if (TryFind(rewrites, specifier, caseSensitive, out var rewrite))
            return !IsIdentity(rewrite, caseSensitive);
        return HasTsFileExtension(specifier);
    }

    internal static ExtensionRewrite[] ForImport(IReadOnlyList<ExtensionRewrite> rewrites, Utf8String importingFile,
        Utf8String specifier, Func<Utf8String, Utf8String>? extensionForFileName, bool caseSensitive)
    {
        if (!importingFile.IsEmpty && extensionForFileName is not null && IsRelative(specifier))
        {
            Utf8String path = CompilerPath.Resolve(CompilerPath.DirectoryName(importingFile), specifier);
            return FilterForExtension(rewrites, extensionForFileName(path), caseSensitive);
        }
        return rewrites as ExtensionRewrite[] ?? rewrites.ToArray();
    }

    internal static ExtensionRewrite[] FilterForExtension(IReadOnlyList<ExtensionRewrite> rewrites, Utf8String extension,
        bool caseSensitive)
    {
        if (extension.IsEmpty)
            return [];
        StringComparison comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int i = 0; i < rewrites.Count; i++)
            if (rewrites[i].Source.AsSpan().Equals(extension.Span, comparison))
                return [rewrites[i]];
        return [];
    }

    internal static bool HasRuntimeRewrites(IReadOnlyList<ExtensionRewrite> rewrites)
    {
        foreach (var rewrite in rewrites)
            if (rewrite.Runtime && rewrite.Source != rewrite.Target)
                return true;
        return false;
    }
}
