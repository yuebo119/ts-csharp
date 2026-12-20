using System.Text;

namespace TypeScript.Compiler.Hosts;

/// <summary>Compiler glob semantics: component wildcards, hidden/package exclusions and explicit minified files.</summary>
internal sealed class FilePattern
{
    private readonly Utf8String[] parts;
    private readonly bool[] wildcards;
    private readonly bool exclude;
    private readonly bool matchAllNames;
    private readonly StringComparison comparison;
    public bool Valid { get; }
    public Utf8String SearchRoot { get; }

    public FilePattern(Utf8String pattern, bool caseSensitive, bool exclude = false, bool matchAllNames = false)
    {
        pattern = CompilerPath.RemoveTrailingSeparator(CompilerPath.Normalize(pattern));
        this.exclude = exclude;
        this.matchAllNames = matchAllNames;
        comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int wildcard = pattern.AsSpan().IndexOfAny((byte)'*', (byte)'?');
        Utf8String last = CompilerPath.BaseName(pattern);
        bool implicitDirectory = !last.AsSpan().ContainsAny((byte)'.', (byte)'*', (byte)'?');
        SearchRoot = wildcard >= 0
            ? pattern[..Math.Max(CompilerPath.RootLength(pattern), pattern[..wildcard].LastIndexOf((byte)'/'))]
            : implicitDirectory ? pattern : CompilerPath.DirectoryName(pattern);
        if (implicitDirectory)
            pattern = CompilerPath.Combine(pattern, Utf8Literals.RecursiveGlob);
        parts = Components(pattern);
        wildcards = new bool[parts.Length];
        Valid = exclude || parts[^1] != Utf8Literals.DoubleAsterisk;
        for (int i = 0; i < parts.Length; i++)
            wildcards[i] = parts[i] != Utf8Literals.DoubleAsterisk && parts[i].AsSpan().ContainsAny((byte)'*', (byte)'?');
    }

    private static Utf8String[] Components(Utf8String path)
    {
        int root = CompilerPath.RootLength(path);
        return new[] { path[..root].TrimEnd((byte)'/') }.Concat(path[root..].Split((byte)'/', StringSplitOptions.RemoveEmptyEntries)).ToArray();
    }

    private static bool Package(Utf8String part) => Package(part.Span);

    private static bool Package(ReadOnlySpan<byte> part) =>
        part.Equals("node_modules"u8, StringComparison.OrdinalIgnoreCase)
        || part.Equals("bower_components"u8, StringComparison.OrdinalIgnoreCase)
        || part.Equals("jspm_packages"u8, StringComparison.OrdinalIgnoreCase);

    public bool Matches(Utf8String path, bool directory = false)
    {
        if (!Valid)
            return false;
        Utf8String normalized = path.Contains((byte)'\\') ? CompilerPath.NormalizeSlashes(path) : path;
        int root = CompilerPath.RootLength(normalized);
        bool pooled = parts.Length + 1 > 1024;
        bool[]? buffers = pooled ? new bool[2 * (parts.Length + 1)] : null;
        Span<bool> active = buffers is null ? stackalloc bool[parts.Length + 1] : buffers.AsSpan(0, parts.Length + 1);
        Span<bool> next = buffers is null ? stackalloc bool[parts.Length + 1] : buffers.AsSpan(parts.Length + 1);
        active.Fill(false);
        active[0] = true;
        PathComponents components = new(normalized.Span, root);
        while (components.MoveNext())
        {
            ReadOnlySpan<byte> part = components.Current;
            for (int i = 0; i < parts.Length; i++)
                if (active[i] && parts[i] == Utf8Literals.DoubleAsterisk)
                    active[i + 1] = true;
            if (exclude && active[^1])
                return true;
            next.Fill(false);
            for (int i = 0; i < parts.Length; i++)
            {
                if (!active[i])
                    continue;
                if (parts[i] == Utf8Literals.DoubleAsterisk)
                {
                    if (exclude || matchAllNames || !(part.Length > 0 && part[0] == (byte)'.') && !Package(part))
                        next[i] = true;
                }
                else if (wildcards[i])
                {
                    if (!exclude && !matchAllNames && (Package(part) || parts[i][0] is (byte)'*' or (byte)'?' && !part.IsEmpty && part[0] == (byte)'.'))
                        continue;
                    if (!exclude && !matchAllNames && !directory && part.EndsWith(".min.js"u8, comparison) && !parts[i].AsSpan().Contains(".min."u8, comparison))
                        continue;
                    if (MatchComponent(parts[i], part))
                        next[i + 1] = true;
                }
                else if (parts[i].AsSpan().Equals(part, comparison))
                    next[i + 1] = true;
            }
            Span<bool> previous = active;
            active = next;
            next = previous;
        }
        for (int i = 0; i < parts.Length; i++)
            if (active[i] && parts[i] == Utf8Literals.DoubleAsterisk)
                active[i + 1] = true;
        return directory && !exclude ? active.Contains(true) : active[^1];
    }

    /// <summary>Splits a normalized path into components without allocating: the root slice (possibly empty, trailing separators trimmed)
    /// followed by the non-empty separator-delimited remainder, mirroring what Components() produced for the pattern and path.</summary>
    private ref struct PathComponents(ReadOnlySpan<byte> source, int root)
    {
        private ReadOnlySpan<byte> rest = root >= source.Length ? default : source[root..];
        private ReadOnlySpan<byte> current = source[..Math.Min(root, source.Length)];
        private bool rootPending = true;

        public ReadOnlySpan<byte> Current { get; private set; }

        public bool MoveNext()
        {
            if (rootPending)
            {
                rootPending = false;
                Current = current;
                int end = Current.Length;
                while (end > 0 && Current[end - 1] == (byte)'/')
                    end--;
                Current = Current[..end];
                return true;
            }
            while (!rest.IsEmpty)
            {
                int slash = rest.IndexOf((byte)'/');
                if (slash < 0)
                {
                    Current = rest;
                    rest = default;
                }
                else
                {
                    Current = rest[..slash];
                    rest = rest[(slash + 1)..];
                }
                if (!Current.IsEmpty)
                    return true;
            }
            return false;
        }
    }

    private bool MatchComponent(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> value)
    {
        int p = 0, v = 0, star = -1, retry = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = ++p;
                retry = v;
                continue;
            }
            int point = Wtf8.Decode(value[v..], out int width);
            if (p < pattern.Length)
            {
                int expected = Wtf8.Decode(pattern[p..], out int patternWidth);
                if (expected == '?' || expected == point || comparison == StringComparison.OrdinalIgnoreCase
                    && Utf8StringComparer.Fold(expected) == Utf8StringComparer.Fold(point))
                {
                    p += patternWidth;
                    v += width;
                    continue;
                }
            }
            if (star < 0)
                return false;
            _ = Wtf8.Decode(value[retry..], out int retryWidth);
            v = retry += retryWidth;
            p = star;
        }
        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }
}
