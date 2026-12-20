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
}
