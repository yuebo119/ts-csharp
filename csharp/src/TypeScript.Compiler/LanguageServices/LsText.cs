using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.LanguageServices;

internal static class LsText
{
    internal static Utf8String EscapeString(Utf8String text, byte quote)
    {
        var quoted = Checker.QuoteSymbolText(text, quote, ascii: false);
        var escaped = quoted[1..^1];
        if (escaped.Span.IndexOf("*/"u8) < 0) return escaped;
        var builder = new Utf8StringBuilder();
        for (int i = 0; i < escaped.Length; i++)
        {
            byte value = escaped[i];
            builder.Append(value);
            if (value == (byte)'*' && i + 1 < escaped.Length && escaped[i + 1] == (byte)'/')
                builder.Append((byte)'\\');
        }
        return Utf8String.FromBuilder(builder);
    }

    internal static Utf8String QuoteString(Utf8String text, byte quote)
    {
        var escaped = EscapeString(text, quote);
        var builder = new Utf8StringBuilder();
        builder.Append(quote);
        builder.Append(escaped.Span);
        builder.Append(quote);
        return Utf8String.FromBuilder(builder);
    }

    internal static byte QuoteCharOfLiteral(SyntaxNode literal) => literal switch
    {
        NoSubstitutionTemplateLiteralNode => (byte)'`',
        StringLiteralNode { TokenFlags: var flags } when (flags & TokenFlags.SingleQuote) != 0 => (byte)'\'',
        _ => (byte)'"'
    };

    internal static byte QuotePreferenceChar(SourceFileNode file, UserPreferences preferences)
    {
        if (!preferences.QuotePreference.IsEmpty && preferences.QuotePreference != "auto"u8)
            return preferences.QuotePreference == "single"u8 ? (byte)'\'' : (byte)'"';
        var specifier = file.Imports.OfType<StringLiteralNode>().FirstOrDefault(node => node.Parent?.Pos >= 0);
        return specifier is not null && (specifier.TokenFlags & TokenFlags.SingleQuote) != 0 ? (byte)'\'' : (byte)'"';
    }

    internal static bool IsSafeInJSDocTag(Utf8String text) =>
        text.Span.IndexOf("*/"u8) < 0 && !text.Span.ContainsLineBreak();

    // JSX attribute strings have no escape sequences and their character references
    // are decoded only during emit, so values containing the quote character, a
    // possible character reference, or a lone surrogate must be written as an
    // expression instead.
    internal static bool JsxAttributeStringCanContain(Utf8String value, byte quoteChar)
    {
        if (value.Span.IndexOf(quoteChar) >= 0) return false;
        int amp = value.Span.IndexOf((byte)'&');
        if (amp >= 0 && value.Span[amp..].IndexOf((byte)';') >= 0) return false;
        for (int i = 0; i < value.Length;)
        {
            int point = Wtf8.Decode(value.Span[i..], out int width);
            if (point is >= 0xD800 and <= 0xDFFF || point == 0xFFFD && width == 1) return false;
            i += width;
        }
        return true;
    }

    internal static Utf8String JsxExpressionContainerText(SourceFileNode file, UserPreferences preferences, Utf8String value) =>
        "{"u8 + QuoteString(value, QuotePreferenceChar(file, preferences)) + "}"u8;

    internal static Utf8String JsxAttributeInitializerText(SourceFileNode file, UserPreferences preferences, Utf8String value)
    {
        byte quoteChar = QuotePreferenceChar(file, preferences);
        byte otherQuoteChar = quoteChar == (byte)'"' ? (byte)'\'' : (byte)'"';
        foreach (byte quote in new[] { quoteChar, otherQuoteChar })
            if (JsxAttributeStringCanContain(value, quote))
                return Utf8String.Concat(new[] { quote }, value.Span, new[] { quote });
        return JsxExpressionContainerText(file, preferences, value);
    }

    internal static Utf8String EscapeSnippet(Utf8String text)
    {
        bool needed = false;
        for (int i = 0; i < text.Length; i++)
            if (text[i] is (byte)'\\' or (byte)'$') { needed = true; break; }
        if (!needed) return text;
        var builder = new Utf8StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            byte value = text[i];
            if (value is (byte)'\\' or (byte)'$') builder.Append((byte)'\\');
            builder.Append(value);
        }
        return Utf8String.FromBuilder(builder);
    }

    // escapeJSONString escapes text for a string literal delimited by quote using only
    // escapes that both JSON and JavaScript accept, for JSON files such as tsconfig.json.
    internal static Utf8String EscapeJSONString(Utf8String text, byte quote)
    {
        var builder = new Utf8StringBuilder();
        void AppendSegment(ReadOnlySpan<byte> segment)
        {
            for (int i = 0; i < segment.Length;)
            {
                int point = Wtf8.Decode(segment[i..], out int width);
                int start = i;
                i += width;
                switch (point)
                {
                    case '"': builder.Append("\\\""u8); break;
                    case '\\': builder.Append("\\\\"u8); break;
                    case '\b': builder.Append("\\b"u8); break;
                    case '\f': builder.Append("\\f"u8); break;
                    case '\n': builder.Append("\\n"u8); break;
                    case '\r': builder.Append("\\r"u8); break;
                    case '\t': builder.Append("\\t"u8); break;
                    case < 0x20: builder.Append("\\u"u8).Append(Utf8String.Format(point, "x4").Span); break;
                    case '<': builder.Append("\\u003c"u8); break;
                    case '>': builder.Append("\\u003e"u8); break;
                    case '&': builder.Append("\\u0026"u8); break;
                    case 0x2028: builder.Append("\\u2028"u8); break;
                    case 0x2029: builder.Append("\\u2029"u8); break;
                    case 0xFFFD when width == 1: builder.Append("\\ufffd"u8); break;
                    default: builder.Append(segment[start..i]); break;
                }
            }
        }
        int segmentStart = 0;
        for (int i = 0; i < text.Length;)
        {
            int point = Wtf8.Decode(text.Span[i..], out int width);
            if (point is >= 0xD800 and <= 0xDFFF)
            {
                AppendSegment(text.Span[segmentStart..i]);
                builder.Append("\\u"u8).Append(Utf8String.Format(point, "x4").Span);
                segmentStart = i + width;
            }
            i += width;
        }
        AppendSegment(text.Span[segmentStart..]);
        if (quote != (byte)'\'')
            return Utf8String.FromBuilder(builder);
        var result = new Utf8StringBuilder(builder.Length);
        for (int i = 0; i < builder.Length; i++)
        {
            byte value = builder[i];
            if (value == (byte)'\\' && i + 1 < builder.Length && builder[i + 1] == (byte)'"')
            {
                result.Append((byte)'"');
                i++;
            }
            else if (value == (byte)'\'')
                result.Append("\\'"u8);
            else
                result.Append(value);
        }
        return Utf8String.FromBuilder(result);
    }
}
