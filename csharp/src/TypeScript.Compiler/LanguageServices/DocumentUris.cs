using TypeScript.Compiler.Hosts;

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
            int suffix = rest.Span.IndexOfAny((byte)'?', (byte)'#');
            if (suffix >= 0) rest = rest[..suffix];
            int slash = rest.IndexOf((byte)'/');
            Utf8String authority = slash < 0 ? rest : rest[..slash];
            Utf8String path = slash < 0 ? Utf8String.Empty : Unescape(rest[slash..]);
            if (!authority.IsEmpty) return Utf8String.Concat("//"u8, Unescape(authority).Span, path.Span);
            if (path.Length >= 3 && path.Span[0] == '/' && Volume(path.Span[1]) && path.Span[2] == ':')
                return new Utf8StringBuilder(path.Length - 1).Append((byte)(path.Span[1] | 0x20)).Append(path.Span[2..]).ToUtf8String();
            return path;
        }
        int colon = uri.IndexOf((byte)':');
        if (colon <= 0) throw new ArgumentException("Invalid document URI", nameof(uri));
        Utf8String scheme = uri[..colon], value = uri[(colon + 1)..], host = "ts-nul-authority"u8;
        if (value.StartsWith("//"u8))
        {
            int separator = value.Span[2..].IndexOf((byte)'/');
            if (separator < 0) throw new ArgumentException("A document URI with an authority requires a path", nameof(uri));
            host = value[2..(separator + 2)];
            value = value[(separator + 3)..];
        }
        return Utf8String.ConcatMany("^/"u8, scheme, "/"u8, host, "/"u8, value);
    }

    public static Utf8String FromFileName(Utf8String fileName)
    {
        if (LibraryFileSystem.IsBundled(fileName)) return fileName;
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
            output.Append('/').Append((byte)(fileName.Span[0] | 0x20)).Append("%3A"u8);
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
                bool allowed = decoded >= 0x80 || (host[i + 1] == '2' && (host[i + 2] | 0x20) == '5');
                if (!allowed) throw new ArgumentException("invalid URI escape", nameof(host));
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
