using TypeScript.Compiler.Hosts;
using System.Text.Unicode;

namespace TypeScript.Compiler.LanguageServices;

public static class DocumentUris
{
    public static Utf8String ToFileName(Utf8String uri)
    {
        if (LibraryFileSystem.IsBundled(uri)) return uri;
        uri = Normalize(uri);
        if (uri.StartsWith("file://"u8))
        {
            Utf8String rest = uri[7..];
            int fileSuffix = rest.Span.IndexOfAny((byte)'?', (byte)'#');
            if (fileSuffix >= 0) rest = rest[..fileSuffix];
            int slash = rest.IndexOf((byte)'/');
            Utf8String fileAuthority = slash < 0 ? rest : rest[..slash];
            Utf8String path = slash < 0 ? Utf8String.Empty : Unescape(rest[slash..]);
            if (!fileAuthority.IsEmpty) return Utf8String.Concat("//"u8, Unescape(fileAuthority).Span, path.Span);
            if (path.Length >= 3 && path.Span[0] == '/' && Volume(path.Span[1]) && path.Span[2] == ':')
                return path[1..];
            return path;
        }
        int colon = uri.IndexOf((byte)':');
        if (colon <= 0) throw new ArgumentException("Invalid document URI", nameof(uri));
        Utf8String scheme = uri[..colon], value = uri[(colon + 1)..], suffix = default;
        int suffixStart = value.Span.IndexOfAny((byte)'?', (byte)'#');
        if (suffixStart >= 0) { suffix = value[suffixStart..]; value = value[..suffixStart]; }
        Utf8String authority = "ts-nul-authority"u8;
        bool hasAuthority = false, hasPath = true;
        if (value.StartsWith("//"u8))
        {
            hasAuthority = true;
            Utf8String rest = value[2..];
            int slash = rest.IndexOf((byte)'/');
            if (slash < 0) { authority = rest; value = default; hasPath = false; }
            else { authority = rest[..slash]; value = rest[(slash + 1)..]; }
        }
        Utf8String encodedAuthority = authority;
        if (hasAuthority)
            encodedAuthority = authority == "ts-nul-authority"u8
                ? ForceEncodeDynamicURIPathSegment(authority, false)
                : EncodeDynamicURIPath(authority);
        Utf8String encodedPath = hasPath ? EncodeDynamicURIPathWithSuffix(value, suffix) : EncodeDynamicURINoPath(suffix);
        return Utf8String.ConcatMany("^/~ts-uri~/"u8, scheme, "/"u8, encodedAuthority, "/"u8, encodedPath);
    }

    public static Utf8String FromFileName(Utf8String fileName)
    {
        if (LibraryFileSystem.IsBundled(fileName)) return fileName;
        if (fileName.StartsWith("^/~ts-uri~/"u8))
        {
            Utf8String encoded = fileName[11..];
            int schemeEnd = encoded.IndexOf((byte)'/');
            if (schemeEnd < 0) throw new ArgumentException("Invalid dynamic file name", nameof(fileName));
            Utf8String scheme = encoded[..schemeEnd], rest = encoded[(schemeEnd + 1)..];
            int authorityEnd = rest.IndexOf((byte)'/');
            if (authorityEnd < 0) throw new ArgumentException("Invalid dynamic file name", nameof(fileName));
            Utf8String authority = DecodeDynamicURIPathSegment(rest[..authorityEnd]), uriPath = rest[(authorityEnd + 1)..];
            bool hasAuthority = authority != "ts-nul-authority"u8;
            if (hasAuthority && DecodeDynamicURINoPath(uriPath, out Utf8String suffix))
                return Utf8String.ConcatMany(scheme, "://"u8, authority, suffix);
            uriPath = DecodeDynamicURIPath(uriPath);
            return hasAuthority ? Utf8String.ConcatMany(scheme, "://"u8, authority, "/"u8, uriPath)
                : Utf8String.ConcatMany(scheme, ":"u8, uriPath);
        }
        if (fileName.StartsWith("^/"u8))
        {
            int schemeEnd = fileName.Span[2..].IndexOf((byte)'/');
            if (schemeEnd < 0) throw new ArgumentException("Invalid dynamic file name", nameof(fileName));
            Utf8String scheme = fileName[2..(schemeEnd + 2)], rest = fileName[(schemeEnd + 3)..];
            int hostEnd = rest.IndexOf((byte)'/');
            if (hostEnd < 0) throw new ArgumentException("Invalid dynamic file name", nameof(fileName));
            Utf8String host = rest[..hostEnd], path = rest[(hostEnd + 1)..];
            return host == "ts-nul-authority"u8 ? Utf8String.ConcatMany(scheme, ":"u8, path)
                : Utf8String.ConcatMany(scheme, "://"u8, host, "/"u8, path);
        }
        var output = new Utf8StringBuilder("file://"u8);
        if (fileName.Length >= 2 && Volume(fileName.Span[0]) && fileName.Span[1] == ':')
        {
            output.Append('/').Append(fileName.Span[0]).Append("%3A"u8);
            fileName = fileName[2..];
        }
        if (fileName.StartsWith("//"u8)) fileName = fileName[2..];
        foreach (byte value in fileName.Span)
        {
            if (value is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z'
                or >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~' or (byte)'/')
                output.Append(value);
            else output.Append('%').Append("0123456789ABCDEF"u8[value >> 4]).Append("0123456789ABCDEF"u8[value & 15]);
        }
        return output.ToUtf8String();
    }

    private static bool DynamicURIPathNeedsEncoding(Utf8String path)
    {
        int start = 0;
        while (true)
        {
            int slash = path.Span[start..].IndexOf((byte)'/');
            var segment = slash < 0 ? path[start..] : path[start..(start + slash)];
            if (DynamicURIPathSegmentNeedsEncoding(segment)) return true;
            if (slash < 0) return false;
            start += slash + 1;
        }
    }

    private static bool DynamicURIPathSegmentNeedsEncoding(Utf8String segment) =>
        segment.IsEmpty || segment == "."u8 || segment == ".."u8
        || segment.StartsWith("~ts-uri-escape~"u8) || segment.StartsWith("~ts-uri-spec~"u8)
        || segment.StartsWith("~ts-uri-no-path~"u8) || segment.Contains((byte)'\\');

    private static Utf8String EncodeDynamicURIPath(Utf8String path) => EncodeDynamicURIPath(path, true);

    private static Utf8String EncodeDynamicURIPath(Utf8String path, bool preserveFinalExtension)
    {
        if (!DynamicURIPathNeedsEncoding(path)) return path;
        var builder = new Utf8StringBuilder(path.Length + 32);
        int start = 0;
        while (true)
        {
            int slash = path.Span[start..].IndexOf((byte)'/');
            bool last = slash < 0;
            var segment = last ? path[start..] : path[start..(start + slash)];
            builder.Append(EncodeDynamicURIPathSegment(segment, preserveFinalExtension && last));
            if (last) return builder.ToUtf8String();
            builder.Append((byte)'/');
            start += slash + 1;
        }
    }

    private static Utf8String EncodeDynamicURIPathWithSuffix(Utf8String path, Utf8String suffix)
    {
        if (suffix.IsEmpty) return EncodeDynamicURIPath(path);
        int slash = path.LastIndexOf((byte)'/');
        if (slash < 0) return ForceEncodeDynamicURIPathSegmentWithSuffix(path, suffix);
        return Utf8String.ConcatMany(EncodeDynamicURIPath(path[..slash], false), "/"u8,
            ForceEncodeDynamicURIPathSegmentWithSuffix(path[(slash + 1)..], suffix));
    }

    private static Utf8String EncodeDynamicURIPathSegment(Utf8String segment, bool preserveExtension) =>
        DynamicURIPathSegmentNeedsEncoding(segment) ? ForceEncodeDynamicURIPathSegment(segment, preserveExtension) : segment;

    private static Utf8String ForceEncodeDynamicURIPathSegment(Utf8String segment, bool preserveExtension)
    {
        Utf8String extension = default;
        if (preserveExtension && segment != "."u8 && segment != ".."u8)
            (segment, extension) = SplitDynamicURIFileExtension(segment);
        var builder = new Utf8StringBuilder(segment.Length * 2 + extension.Length + 16);
        builder.Append("~ts-uri-escape~"u8);
        AppendHex(builder, segment.Span);
        builder.Append((byte)'~').Append(extension);
        return builder.ToUtf8String();
    }

    private static Utf8String ForceEncodeDynamicURIPathSegmentWithSuffix(Utf8String segment, Utf8String suffix)
    {
        var (baseSegment, extension) = SplitDynamicURIFileExtension(segment);
        var payload = new Utf8StringBuilder(baseSegment.Length + suffix.Length + 1)
            .Append(baseSegment).Append((byte)0).Append(suffix);
        var builder = new Utf8StringBuilder(payload.Length * 2 + extension.Length + 16);
        builder.Append("~ts-uri-escape~"u8);
        AppendHex(builder, payload.WrittenSpan);
        builder.Append((byte)'~').Append(extension);
        return builder.ToUtf8String();
    }

    private static (Utf8String Base, Utf8String Extension) SplitDynamicURIFileExtension(Utf8String segment)
    {
        int lastBackslash = segment.LastIndexOf((byte)'\\');
        Utf8String baseName = segment[(lastBackslash + 1)..];
        Utf8String extension = DeclarationFileExtension(baseName);
        if (extension.IsEmpty) extension = CompilerPath.Extension(baseName);
        return extension.IsEmpty ? (segment, default) : (segment[..(segment.Length - extension.Length)], extension);
    }

    private static Utf8String DeclarationFileExtension(Utf8String baseName)
    {
        foreach (Utf8String extension in new Utf8String[] { ".d.ts"u8, ".d.mts"u8, ".d.cts"u8 })
            if (baseName.EndsWith(extension.Span, StringComparison.Ordinal)) return extension;
        if (baseName.EndsWith(".ts"u8, StringComparison.Ordinal))
        {
            int index = baseName.IndexOf(".d."u8);
            if (index >= 0) return baseName[index..];
        }
        return default;
    }

    private static Utf8String EncodeDynamicURINoPath(Utf8String suffix)
    {
        var builder = new Utf8StringBuilder(suffix.Length * 2 + 20);
        builder.Append("~ts-uri-no-path~"u8);
        AppendHex(builder, suffix.Span);
        builder.Append((byte)'~');
        return builder.ToUtf8String();
    }

    private static bool DecodeDynamicURINoPath(Utf8String path, out Utf8String suffix)
    {
        suffix = default;
        if (!path.StartsWith("~ts-uri-no-path~"u8)) return false;
        Utf8String rest = path[16..];
        if (rest.IsEmpty || !rest.EndsWith((byte)'~')) return false;
        Utf8String encoded = rest[..^1];
        if (encoded.Contains((byte)'~') || !TryHexDecode(encoded, out byte[] decoded) || !Utf8.IsValid(decoded)) return false;
        suffix = Utf8String.Copy(decoded);
        return true;
    }

    private static Utf8String DecodeDynamicURIPath(Utf8String path)
    {
        if (!path.Contains("~ts-uri-escape~"u8)) return path;
        var builder = new Utf8StringBuilder(path.Length);
        bool first = true;
        foreach (Range range in path.Span.Split((byte)'/'))
        {
            if (!first) builder.Append((byte)'/');
            first = false;
            builder.Append(DecodeDynamicURIPathSegment(Utf8String.Copy(path.Span[range])));
        }
        return builder.ToUtf8String();
    }

    private static Utf8String DecodeDynamicURIPathSegment(Utf8String segment)
    {
        if (!segment.StartsWith("~ts-uri-escape~"u8)) return segment;
        Utf8String rest = segment[15..];
        int tilde = rest.IndexOf((byte)'~');
        if (tilde < 0) return segment;
        Utf8String encoded = rest[..tilde], extension = rest[(tilde + 1)..];
        if (!TryHexDecode(encoded, out byte[] decoded) || !Utf8.IsValid(decoded)) return segment;
        int nul = Array.IndexOf(decoded, (byte)0);
        var builder = new Utf8StringBuilder(decoded.Length + extension.Length);
        if (nul >= 0) builder.Append(decoded.AsSpan(0, nul)).Append(extension).Append(decoded.AsSpan(nul + 1));
        else builder.Append(decoded).Append(extension);
        return builder.ToUtf8String();
    }

    private static void AppendHex(Utf8StringBuilder builder, ReadOnlySpan<byte> value)
    {
        ReadOnlySpan<byte> digits = "0123456789abcdef"u8;
        foreach (byte current in value)
            builder.Append(digits[current >> 4]).Append(digits[current & 15]);
    }

    private static bool TryHexDecode(Utf8String text, out byte[] decoded)
    {
        if ((text.Length & 1) != 0) { decoded = []; return false; }
        decoded = new byte[text.Length / 2];
        for (int i = 0; i < decoded.Length; i++)
        {
            int high = Hex(text[2 * i]), low = Hex(text[2 * i + 1]);
            if (high < 0 || low < 0) { decoded = []; return false; }
            decoded[i] = (byte)(high << 4 | low);
        }
        return true;
    }

    // Mirrors vscode-uri compatible normalization used by DocumentUri and DocumentIdentifier decoding:
    // schemeless values use the file scheme, and file URIs resolve to a leading slash with an authority.
    public static Utf8String Normalize(Utf8String value)
    {
        ReadOnlySpan<byte> span = value.Span;
        int colon = SchemeEnd(span);
        bool hasScheme = colon > 0;
        if (hasScheme && !IsFileScheme(span[..colon]))
        {
            ValidateNonFile(span[(colon + 1)..]);
            return value;
        }
        ReadOnlySpan<byte> rest = hasScheme ? span[(colon + 1)..] : span;
        int cut = rest.IndexOfAny((byte)'?', (byte)'#');
        ReadOnlySpan<byte> head = cut < 0 ? rest : rest[..cut];
        ReadOnlySpan<byte> suffix = cut < 0 ? default : rest[cut..];
        ReadOnlySpan<byte> host = default, pathRaw = default, opaque = default;
        bool opaquePath = false;
        if (head.StartsWith("//"u8))
        {
            int slash = head[2..].IndexOf((byte)'/');
            host = slash < 0 ? head[2..] : head[2..(slash + 2)];
            pathRaw = slash < 0 ? default : head[(slash + 2)..];
            ValidateHost(host);
        }
        else if (hasScheme && !head.IsEmpty && head[0] != '/')
        {
            opaquePath = true;
            opaque = head;
        }
        else
        {
            pathRaw = head;
        }
        var source = opaquePath ? opaque : pathRaw;
        ValidatePathEscapes(source);
        ValidateFragmentEscapes(suffix);
        byte[] decoded = DecodePercent(source);
        bool prefixSlash = decoded.Length == 0 || decoded[0] != '/';
        byte[] fullPath;
        if (prefixSlash)
        {
            fullPath = new byte[decoded.Length + 1];
            fullPath[0] = (byte)'/';
            decoded.CopyTo(fullPath, 1);
        }
        else
        {
            fullPath = decoded;
        }
        if (host.IsEmpty && fullPath.Length >= 2 && fullPath[0] == '/' && fullPath[1] == '/')
            throw new ArgumentException("invalid URI: path cannot start with // without an authority", nameof(value));
        Utf8String path = !opaquePath && !prefixSlash && pathRaw.StartsWith("/"u8) && ValidEncodedPath(pathRaw)
            ? Utf8String.Copy(pathRaw)
            : EscapePath(fullPath);
        var result = new Utf8StringBuilder("file://"u8);
        result.Append(host).Append(path);
        if (!suffix.IsEmpty) result.Append(suffix);
        return result.ToUtf8String();
    }

    private static int SchemeEnd(ReadOnlySpan<byte> span)
    {
        if (span.IsEmpty || !Volume(span[0])) return -1;
        for (int i = 1; i < span.Length; i++)
        {
            byte c = span[i];
            if (c == ':') return i;
            if (!(Volume(c) || c is >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'-' or (byte)'.')) return -1;
        }
        return -1;
    }

    private static bool IsFileScheme(ReadOnlySpan<byte> scheme)
    {
        if (scheme.Length != 4) return false;
        return (scheme[0] | 0x20) == 'f' && (scheme[1] | 0x20) == 'i' && (scheme[2] | 0x20) == 'l' && (scheme[3] | 0x20) == 'e';
    }

    private static void ValidateNonFile(ReadOnlySpan<byte> rest)
    {
        int cut = rest.IndexOfAny((byte)'?', (byte)'#');
        ReadOnlySpan<byte> head = cut < 0 ? rest : rest[..cut];
        ReadOnlySpan<byte> suffix = cut < 0 ? default : rest[cut..];
        if (head.StartsWith("//"u8))
        {
            int slash = head[2..].IndexOf((byte)'/');
            ValidateHost(slash < 0 ? head[2..] : head[2..(slash + 2)]);
            if (slash >= 0) ValidatePathEscapes(head[(slash + 2)..]);
        }
        else
        {
            ValidatePathEscapes(head);
        }
        ValidateFragmentEscapes(suffix);
    }

    private static void ValidateFragmentEscapes(ReadOnlySpan<byte> suffix)
    {
        int hash = suffix.IndexOf((byte)'#');
        if (hash >= 0) ValidatePercentEscapes(suffix[hash..]);
    }

    private static void ValidatePathEscapes(ReadOnlySpan<byte> path)
    {
        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] != '%') continue;
            if (i + 2 >= path.Length || Hex(path[i + 1]) < 0 || Hex(path[i + 2]) < 0)
                throw new ArgumentException("invalid URI escape", nameof(path));
            i += 2;
        }
    }

    private static void ValidatePercentEscapes(ReadOnlySpan<byte> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '%') continue;
            if (i + 2 >= text.Length || Hex(text[i + 1]) < 0 || Hex(text[i + 2]) < 0)
                throw new ArgumentException("invalid URI escape", nameof(text));
            i += 2;
        }
    }

    private static void ValidateHost(ReadOnlySpan<byte> host)
    {
        for (int i = 0; i < host.Length; i++)
        {
            byte c = host[i];
            if (c == '%')
            {
                if (i + 2 >= host.Length || Hex(host[i + 1]) < 0 || Hex(host[i + 2]) < 0)
                    throw new ArgumentException("invalid URI escape", nameof(host));
                int decoded = Hex(host[i + 1]) << 4 | Hex(host[i + 2]);
                if (decoded <= 0x20 || decoded == 0x7f
                    || decoded is (byte)'#' or (byte)'/' or (byte)':' or (byte)'<' or (byte)'>'
                        or (byte)'?' or (byte)'@' or (byte)'[' or (byte)'\\' or (byte)']' or (byte)'^' or (byte)'|')
                    throw new ArgumentException("invalid URI escape", nameof(host));
                i += 2;
                continue;
            }
            if (c <= 0x20 || c is (byte)'"' or (byte)'<' or (byte)'>' or (byte)'\\' or (byte)'^' or (byte)'`' or (byte)'{' or (byte)'|' or (byte)'}' or 0x7f)
                throw new ArgumentException("invalid character in host name", nameof(host));
        }
    }

    private static byte[] DecodePercent(ReadOnlySpan<byte> source)
    {
        byte[] result = new byte[source.Length];
        int length = 0;
        for (int i = 0; i < source.Length; i++)
        {
            byte c = source[i];
            if (c == '%')
            {
                result[length++] = (byte)(Hex(source[i + 1]) << 4 | Hex(source[i + 2]));
                i += 2;
            }
            else result[length++] = c;
        }
        return length == result.Length ? result : result[..length];
    }

    private static bool ValidEncodedPath(ReadOnlySpan<byte> path)
    {
        foreach (byte c in path)
        {
            if (Volume(c) || c is >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~'
                or (byte)'!' or (byte)'$' or (byte)'&' or (byte)'\'' or (byte)'(' or (byte)')' or (byte)'*' or (byte)'+' or (byte)','
                or (byte)';' or (byte)'=' or (byte)':' or (byte)'@' or (byte)'[' or (byte)']' or (byte)'%')
                continue;
            return false;
        }
        return true;
    }

    private static Utf8String EscapePath(byte[] path)
    {
        var output = new Utf8StringBuilder(path.Length);
        foreach (byte c in path)
        {
            if (Volume(c) || c is >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~'
                or (byte)'$' or (byte)'&' or (byte)'+' or (byte)',' or (byte)'/' or (byte)':' or (byte)';' or (byte)'=' or (byte)'@')
                output.Append(c);
            else output.Append('%').Append("0123456789ABCDEF"u8[c >> 4]).Append("0123456789ABCDEF"u8[c & 15]);
        }
        return output.ToUtf8String();
    }

    private static bool Volume(byte value) => value is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z';

    private static int Hex(byte value) => value is >= (byte)'0' and <= (byte)'9' ? value - '0'
        : (value | 0x20) is >= 'a' and <= 'f' ? (value | 0x20) - 'a' + 10 : -1;

    // System.Uri normalizes host spelling and converts through UTF-16. The wire path must retain WTF-8 bytes.
    private static Utf8String Unescape(Utf8String value)
    {
        var output = new Utf8StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            byte current = value.Span[i];
            if (current != '%') { output.Append(current); continue; }
            if (i + 2 >= value.Length || Hex(value.Span[i + 1]) < 0 || Hex(value.Span[i + 2]) < 0)
                throw new ArgumentException("Invalid URI escape", nameof(value));
            output.Append((byte)(Hex(value.Span[i + 1]) << 4 | Hex(value.Span[i + 2])));
            i += 2;
        }
        return output.ToUtf8String();
        static int Hex(byte value) => value is >= (byte)'0' and <= (byte)'9' ? value - '0'
            : (value | 0x20) is >= 'a' and <= 'f' ? (value | 0x20) - 'a' + 10 : -1;
    }
}
