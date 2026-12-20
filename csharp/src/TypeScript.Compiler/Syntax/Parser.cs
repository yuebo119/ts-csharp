using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Syntax;

public enum ScriptKind
{
    Unknown,
    JS,
    JSX,
    TS,
    TSX,
    External,
    JSON,
    Deferred
}

public readonly record struct ParseOptions(
    Utf8String FileName,
    ScriptKind ScriptKind = ScriptKind.Unknown,
    int TargetYear = int.MaxValue,
    bool ForceExternalModule = false,
    bool JsxExternalModule = false,
    bool CheckRegularExpressions = false);
public sealed partial class Parser
{
    private readonly Scanner scanner;
    private readonly NodeFactory factory = new();
    private readonly SourceText source;
    private readonly ParseOptions options;
    private readonly CancellationToken cancellation;
    private readonly List<Diagnostic> diagnostics = [];
    private NodeFlags context;
    private NodeFlags sourceFlags;
    private bool hasError;
    private int scannedDiagnostics;
    private int statementDepth;
    private int objectLiteralDepth;
    private int variableDeclarationDepth;
    private bool reparsingTopLevelAwait;
    private bool possibleTopLevelAwait;
    private List<(int Start, int End)>? topLevelAwaitSpans;
    private readonly List<(int Start, int End)> possibleAwaitSpans = [];
    private int speculationDepth;
    private readonly Dictionary<SyntaxNode, JSDocNode[]> documentation = new(ReferenceEqualityComparer.Instance);
    private readonly List<Diagnostic> documentationDiagnostics = [];
    private readonly List<SyntaxNode> reparsedClones = [];
    private List<SyntaxNode> reparsedStatements = [];
    private K Token => scanner.Kind;
    private int Pos => scanner.FullStart;
    private bool LineBreak => scanner.HasPrecedingLineBreak;

    private Parser(
        ParseOptions options,
        SourceText source,
        CancellationToken cancellation,
        int initialPosition = 0,
        int? endPosition = null,
        bool documentation = false)
    {
        ScriptKind kind = options.ScriptKind;
        if (kind == ScriptKind.Unknown)
            kind = CompilerPath.Extension(options.FileName).ToLowerInvariant() switch
            {
                var matchedText when matchedText == ".js"u8 || matchedText == ".mjs"u8 || matchedText == ".cjs"u8 => ScriptKind.JS,
                var matchedText2 when matchedText2 == ".jsx"u8 => ScriptKind.JSX,
                var matchedText3 when matchedText3 == ".tsx"u8 => ScriptKind.TSX,
                var matchedText4 when matchedText4 == ".json"u8 => ScriptKind.JSON,
                _ => ScriptKind.TS
            };
        this.options = options with
        {
            ScriptKind = kind
        };
        this.source = source;
        this.cancellation = cancellation;
        scanner = new(source, true, kind is ScriptKind.JS or ScriptKind.JSX or ScriptKind.TSX)
        {
            TargetYear = options.TargetYear
        };
        if (kind is ScriptKind.JS or ScriptKind.JSX or ScriptKind.JSON)
            context = NodeFlags.JavaScriptFile;
        if (kind == ScriptKind.JSON)
            context |= NodeFlags.JsonFile;
        if (CompilerPath.IsDeclarationFile(options.FileName))
            context |= NodeFlags.Ambient;
        scanner.SetTextRange(initialPosition, endPosition ?? source.Length);
        if (documentation)
        {
            context = NodeFlags.JSDoc | (kind is ScriptKind.JS or ScriptKind.JSX ? NodeFlags.JavaScriptFile : 0);
            scanner.SetSkipJSDocLeadingAsterisks(true);
        }

        Next();
    }

    public static SourceFileNode ParseSourceFile(ParseOptions options, SourceText source, CancellationToken cancellation = default) =>
        RunParse(ParseSourceFileAsync(options, source, cancellation));

    internal static SyntaxNode? ParseIsolatedEntityName(Utf8String text)
    {
        var parser = new Parser(new(Utf8String.Empty, ScriptKind.JS), new SourceText(text), default);
        var name = parser.EntityName();
        return parser.Token == K.EndOfFile && parser.diagnostics.Count == 0 ? name : null;
    }

    public static async ValueTask<SourceFileNode> ParseSourceFileAsync(
        ParseOptions options,
        SourceText source,
        CancellationToken cancellation = default)
    {
        using var captured = Diagnostics.CompilationCapture.Current?.Begin("parse"u8, "createSourceFile"u8, options.FileName);
        var parser = new Parser(options, source, cancellation);
        var file = await parser.ParseFileCore().ConfigureAwait(false);
        if (parser.possibleAwaitSpans.Count != 0
            && file.ExternalModuleIndicator is not null
            && !file.IsDeclarationFile
            && file.ScriptKind != ScriptKind.JSON)
        {
            parser = new Parser(options, source, cancellation) { topLevelAwaitSpans = parser.possibleAwaitSpans };
            file = await parser.ParseFileCore().ConfigureAwait(false);
        }
        return file;
    }

    private async ValueTask<SourceFileNode> ParseFileCore()
    {
        await ParseStack;
        int start = Pos;
        int awaitSpan = 0;
        // Top-level statements dominate statement-list growth; estimate from source size so a
        // typical file does not copy 8/16/32/... arrays before the first statement is parsed.
        var statements = RentNodeBuilder(Math.Clamp(source.Text.Length / 64, 8, 32768));
        try
        {
        if (options.ScriptKind == ScriptKind.JSON)
        {
            var expressions = RentNodeBuilder();
            try
            {
                while (Token != K.EndOfFile)
                {
                    int before = Pos;
                    var expression = Token switch
                    {
                        K.OpenBracketToken or K.TrueKeyword or K.FalseKeyword or K.NullKeyword => await PrimaryExpressionCore().ConfigureAwait(false),
                        K.MinusToken when Peek(static parser => parser.Next() == K.NumericLiteral && parser.Next() != K.ColonToken)
                            => await UnaryExpressionCore().ConfigureAwait(false),
                        K.NumericLiteral or K.StringLiteral when !NextIs(K.ColonToken) => Literal(),
                        _ => await ObjectLiteralCore().ConfigureAwait(false)
                    };
                    expressions.Add(expression);
                    if (Token != K.EndOfFile)
                        Error(Messages.Unexpected_token);
                    if (Pos == before)
                        Next();
                }

                if (expressions.Count != 0)
                {
                    SyntaxNode expression;
                    if (expressions.Count == 1)
                    {
                        var single = expressions.Detach(out _);
                        expression = single[0];
                    }
                    else
                    {
                        var arrayLiteral = expressions.ToNodeList(start, Pos);
                        expression = Finish(factory.NewArrayLiteralExpression(arrayLiteral, false), start);
                    }
                    statements.Add(Finish(factory.NewExpressionStatement(expression), expression.Pos, expression.End));
                    bool saved = hasError;
                    ValidateJson(expression);
                    hasError = saved;
                }
            }
            finally
            {
                ReturnNodeBuilder(expressions);
            }
        }
        else
            while (Token != K.EndOfFile)
            {
                if (!StartsStatement())
                {
                    if (Token == K.DefaultKeyword)
                        Error(Messages.X_0_expected, Utf8Literals.Export);
                    else
                        Error(Messages.Declaration_or_statement_expected);
                    Next();
                    continue;
                }
                int before = Pos;
                NodeFlags statementContext = context;
                bool reparseAwait = topLevelAwaitSpans is not null && awaitSpan < topLevelAwaitSpans.Count
                    && before >= topLevelAwaitSpans[awaitSpan].Start;
                if (reparseAwait)
                    context |= NodeFlags.AwaitContext;
                possibleTopLevelAwait = false;
                reparsingTopLevelAwait = reparseAwait;
                SyntaxNode statement = await ParseStatementCore().ConfigureAwait(false);
                reparsingTopLevelAwait = false;
                context = statementContext;
                if (topLevelAwaitSpans is null && possibleTopLevelAwait && (statement.Flags & NodeFlags.AwaitContext) == 0)
                {
                    if (possibleAwaitSpans.Count != 0 && possibleAwaitSpans[^1].End == before)
                        possibleAwaitSpans[^1] = (possibleAwaitSpans[^1].Start, Pos);
                    else
                        possibleAwaitSpans.Add((before, Pos));
                }
                if (reparseAwait)
                {
                    // A changed parse can consume the boundary; extend through the next
                    // marked span (or EOF) before returning to the original context.
                    while (awaitSpan < topLevelAwaitSpans!.Count && Pos > topLevelAwaitSpans[awaitSpan].End)
                    {
                        int spanStart = topLevelAwaitSpans[awaitSpan++].Start;
                        if (awaitSpan == topLevelAwaitSpans.Count)
                            topLevelAwaitSpans.Add((spanStart, source.Text.Length));
                        else
                            topLevelAwaitSpans[awaitSpan] = (spanStart, topLevelAwaitSpans[awaitSpan].End);
                    }
                    if (Pos == topLevelAwaitSpans[awaitSpan].End)
                        awaitSpan++;
                }
                statements.AddRange(reparsedStatements);
                reparsedStatements.Clear();
                statements.Add(statement);
                if (Pos == before)
                {
                    Error(Messages.Declaration_or_statement_expected);
                    Next();
                }
            }

        int end = Pos;
        TokenFlags endTrivia = scanner.Flags;
        var eof = await WithJSDocCore(ParseToken(), endTrivia).ConfigureAwait(false);
        statements.AddRange(reparsedStatements);
        reparsedStatements.Clear();
        SourceFileNode file = Finish(factory.NewSourceFile(statements.ToNodeList(start, end), eof), start);
        file.Flags |= sourceFlags;
        file.FileName = options.FileName;
        file.Source = source;
        file.ScriptKind = options.ScriptKind;
        file.JsxExternalModule = options.JsxExternalModule;
        file.ForceExternalModule = options.ForceExternalModule;
        file.IsDeclarationFile = CompilerPath.IsDeclarationFile(options.FileName);
        ProcessSourceMetadata(file);
        file.NodeCount = factory.NodeCount;
        file.SetDocumentation(documentation);
        file.JSDocDiagnostics = documentationDiagnostics.Select(
            d => d with
            {
                RelatedInformation = d.RelatedInformation.Select(r => r with
                {
                    FileName = options.FileName
                }).ToArray(),
                FileName = options.FileName
            }).ToArray();
        file.ReparsedClones = reparsedClones.OrderBy(n => n.Pos).ThenBy(n => n.End).ToArray();
        file.ParseDiagnostics = diagnostics.Select(
            d => d with
            {
                FileName = options.FileName
            }).ToArray();
        file.CommentDirectives = scanner.CommentDirectives.ToArray();
        CheckJavaScriptSyntax(file);
        return file;
        }
        finally
        {
            ReturnNodeBuilder(statements);
        }
    }

    private K Next(bool checkEscapes = true)
    {
        cancellation.ThrowIfCancellationRequested();
        if (checkEscapes
            && Token is >= K.FirstKeyword and <= K.LastKeyword
            && (scanner.Flags & (TokenFlags.UnicodeEscape | TokenFlags.ExtendedUnicodeEscape)) != 0)
            Error(Messages.Keywords_cannot_contain_escape_characters);
        scanner.Scan();
        for (; scannedDiagnostics < scanner.Diagnostics.Count; scannedDiagnostics++)
        {
            Diagnostic d = scanner.Diagnostics[scannedDiagnostics];
            ErrorAt(d.Message, d.Start, d.Length, d.Arguments);
        }

        return Token;
    }

    private void Error(DiagnosticMessage message, params Utf8String[] args) =>
        ErrorAt(message, scanner.TokenStart, scanner.Position - scanner.TokenStart, args);

    private void ErrorAt(DiagnosticMessage message, int start, int length, params Utf8String[] args)
    {
        if (diagnostics.Count == 0 || diagnostics[^1].Start != start)
            diagnostics.Add(new(message, start, length, args));
        hasError = true;
    }

    private T Finish<T>(T node, int start, int? end = null)
        where T : SyntaxNode
    {
        node.Pos = start;
        node.End = end ?? Pos;
        node.Flags |= context;
        if (hasError)
        {
            node.Flags |= NodeFlags.ThisNodeHasError;
            hasError = false;
        }

        node.SetChildParents();
        return node;
    }

    private bool Take(K kind)
    {
        if (Token != kind)
            return false;
        Next();
        return true;
    }

    private bool Expected(K kind)
    {
        if (Take(kind))
            return true;
        Error(Messages.X_0_expected, TokenFacts.Text(kind));
        return false;
    }

    private TokenNode ParseToken()
    {
        int start = Pos;
        var node = factory.NewToken(Token);
        Next();
        return Finish(node, start);
    }

    private TokenNode? OptionalToken(K kind) => Token == kind ? ParseToken() : null;

    private TokenNode ExpectedToken(K kind)
    {
        if (Token == kind)
            return ParseToken();
        Error(Messages.X_0_expected, TokenFacts.Text(kind));
        return Finish(factory.NewToken(kind), Pos, Pos);
    }

    private bool IsBindingIdentifier => Token == K.Identifier || Token > K.LastReservedWord;
    private bool IsIdentifier =>
        IsBindingIdentifier
            && !(Token == K.YieldKeyword && (context & NodeFlags.YieldContext) != 0)
            && !(Token == K.AwaitKeyword && (context & NodeFlags.AwaitContext) != 0);

    private static bool IsModifierKind(K kind) =>
        kind is K.AbstractKeyword or K.AccessorKeyword or K.AsyncKeyword or K.ConstKeyword or K.DeclareKeyword or K.DefaultKeyword
            or K.ExportKeyword or K.InKeyword or K.OutKeyword or K.PrivateKeyword or K.ProtectedKeyword or K.PublicKeyword
            or K.ReadonlyKeyword or K.OverrideKeyword or K.StaticKeyword;

    private IdentifierNode Identifier(
        bool allowKeywords = false,
        bool binding = false,
        DiagnosticMessage? privateIdentifierDiagnostic = null,
        DiagnosticMessage? missingDiagnostic = null)
    {
        int start = Pos;
        if (IsIdentifier || binding && IsBindingIdentifier || allowKeywords && Token is >= K.FirstKeyword and <= K.LastKeyword)
        {
            if ((scanner.Flags & TokenFlags.PrecedingJSDocLeadingAsterisks) != 0)
                start = scanner.TokenStart;
            var node = factory.NewIdentifier(scanner.Value);
            if (!binding && Token == K.AwaitKeyword && statementDepth == 0 && (context & NodeFlags.AwaitContext) == 0)
                possibleTopLevelAwait = true;
            Next(false);
            return Finish(node, start);
        }

        if (Token == K.PrivateIdentifier)
        {
            Error(privateIdentifierDiagnostic ?? Messages.Private_identifiers_are_not_allowed_outside_class_bodies);
            var node = factory.NewIdentifier(scanner.Value);
            Next(false);
            return Finish(node, start);
        }
        if (Token == K.EndOfFile && (context & NodeFlags.JSDoc) == 0)
            ErrorAt(missingDiagnostic ?? Messages.Identifier_expected, Pos, 0);
        else if (binding && Token is >= K.FirstReservedWord and <= K.LastReservedWord)
            Error(Messages.Identifier_expected_0_is_a_reserved_word_that_cannot_be_used_here, TokenFacts.Text(Token));
        else
            Error(missingDiagnostic ?? Messages.Identifier_expected);
        return Finish(factory.NewIdentifier(Utf8String.Empty), start, start);
    }

    private bool Peek(Func<bool> action) => Peek(action, static callback => callback());

    private bool Peek(Func<Parser, bool> action) => Peek(this, action);

    // A successful contextual parse can keep the scanned token; failed lookahead restores all parser state.
    private bool Peek<TState>(TState state, Func<TState, bool> action, bool commitOnSuccess = false)
    {
        var marker = scanner.Mark();
        int count = diagnostics.Count, scanned = scannedDiagnostics;
        bool error = hasError;
        NodeFlags flags = context, fileFlags = sourceFlags;
        bool possibleAwait = possibleTopLevelAwait;
        speculationDepth++;
        bool succeeded = false;
        try
        {
            return succeeded = action(state);
        }
        finally
        {
            if (!commitOnSuccess || !succeeded)
            {
                scanner.Rewind(marker);
                diagnostics.RemoveRange(count, diagnostics.Count - count);
                scannedDiagnostics = scanned;
                hasError = error;
                context = flags;
                sourceFlags = fileFlags;
                possibleTopLevelAwait = possibleAwait;
            }
            speculationDepth--;
        }
    }

    private bool NextIs(K kind) => Peek((Parser: this, Kind: kind), static state => state.Parser.Next() == state.Kind);

    private void Semicolon()
    {
        if (!TrySemicolon())
            Error(Messages.X_0_expected, Utf8Literals.Semicolon);
    }

    private SyntaxNode Literal()
    {
        int start = Pos;
        Utf8String value = scanner.Value;
        TokenFlags flags = scanner.Flags;
        SyntaxNode node = Token switch
        {
            K.StringLiteral => factory.NewStringLiteral(value, flags & TokenFlags.StringLiteralFlags),
            K.NumericLiteral => factory.NewNumericLiteral(value, flags & TokenFlags.NumericLiteralFlags),
            K.BigIntLiteral => factory.NewBigIntLiteral(value, flags & TokenFlags.NumericLiteralFlags),
            K.RegularExpressionLiteral => factory.NewRegularExpressionLiteral(value, flags & TokenFlags.RegularExpressionLiteralFlags),
            K.NoSubstitutionTemplateLiteral => factory.NewNoSubstitutionTemplateLiteral(value, flags & TokenFlags.TemplateLiteralLikeFlags),
            _ => throw new InvalidOperationException($"Expected literal, got {Token}"),
        };
        Next();
        return Finish(node, start);
    }

    private async ValueTask<SyntaxNode> NameCore()
    {
        await ParseStack;
        if (Token is K.StringLiteral or K.NumericLiteral or K.BigIntLiteral)
            return Literal();
        int start = Pos;
        if (Token == K.PrivateIdentifier)
        {
            var name = factory.NewPrivateIdentifier(scanner.Value);
            Next();
            return Finish(name, start);
        }

        if (Take(K.OpenBracketToken))
        {
            var expression = await ExpressionCore().ConfigureAwait(false);
            Expected(K.CloseBracketToken);
            return Finish(factory.NewComputedPropertyName(expression), start);
        }

        return Identifier(true);
    }

    private SyntaxNode EntityName(bool allowPrivate = false, bool allowReserved = true)
    {
        int start = Pos;
        SyntaxNode name = Identifier(allowReserved);
        while (Take(K.DotToken))
        {
            if (Token == K.LessThanToken)
                break;
            SyntaxNode right = RightOfDot(allowPrivate);
            name = Finish(factory.NewQualifiedName(name, right), start);
        }

        return name;
    }

    private SyntaxNode RightOfDot(bool allowPrivate, bool allowUnicodeEscape = true)
    {
        if (LineBreak && Token >= K.Identifier && Peek(static parser =>
        {
            parser.Next();
            return !parser.LineBreak && parser.Token >= K.Identifier;
        }))
        {
            ErrorAt(Messages.Identifier_expected, Pos, 0);
            return Finish(factory.NewIdentifier(Utf8String.Empty), Pos, Pos);
        }
        if (Token == K.PrivateIdentifier)
        {
            int at = Pos;
            var name = factory.NewPrivateIdentifier(scanner.Value);
            Next();
            if (allowPrivate)
                return Finish(name, at);
            ErrorAt(Messages.Identifier_expected, Pos, 0);
            return Finish(factory.NewIdentifier(Utf8String.Empty), Pos, Pos);
        }
        if (!allowUnicodeEscape && (scanner.Flags & (TokenFlags.UnicodeEscape | TokenFlags.ExtendedUnicodeEscape)) != 0)
            Error(Messages.Unicode_escape_sequence_cannot_appear_here);
        return Identifier(true);
    }

    private ValueTask<SyntaxNode?> AnnotationCore()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return AnnotationCoreYieldedAsync();
        if (!Take(K.ColonToken))
            return ValueTask.FromResult<SyntaxNode?>(null);
        var pending = TypeCore();
        return pending.IsCompletedSuccessfully
            ? ValueTask.FromResult<SyntaxNode?>(pending.Result)
            : AwaitAnnotationAsync(pending);
    }

    private async ValueTask<SyntaxNode?> AnnotationCoreYieldedAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await AnnotationCore().ConfigureAwait(false);
    }

    private static async ValueTask<SyntaxNode?> AwaitAnnotationAsync(ValueTask<SyntaxNode> pending)
        => await pending.ConfigureAwait(false);

    private ValueTask<SyntaxNode?> InitializerCore()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return InitializerCoreYieldedAsync();
        if (!Take(K.EqualsToken))
            return ValueTask.FromResult<SyntaxNode?>(null);
        var pending = ExpressionCore(2);
        return pending.IsCompletedSuccessfully
            ? ValueTask.FromResult<SyntaxNode?>(pending.Result)
            : AwaitInitializerAsync(pending);
    }

    private async ValueTask<SyntaxNode?> InitializerCoreYieldedAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await InitializerCore().ConfigureAwait(false);
    }

    private static async ValueTask<SyntaxNode?> AwaitInitializerAsync(ValueTask<SyntaxNode> pending)
        => await pending.ConfigureAwait(false);

    private readonly record struct ParserState(ScannerState Scanner, int Diagnostics, int ScannedDiagnostics,
        bool HasError, NodeFlags Context, NodeFlags SourceFlags, bool PossibleTopLevelAwait);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void SkipSimpleTrivia(byte[] bytes, ref int at)
    {
        while (at < bytes.Length && bytes[at] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            at++;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiIdentifierStart(byte b) =>
        (uint)(b - (byte)'a') <= 25 || (uint)(b - (byte)'A') <= 25 || b is (byte)'_' or (byte)'$';

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiIdentifierPart(byte b) =>
        (uint)(b - (byte)'a') <= 25 || (uint)(b - (byte)'A') <= 25 || (uint)(b - (byte)'0') <= 9
        || b is (byte)'_' or (byte)'$';

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool IsSimpleLiteralKeyword(ReadOnlySpan<byte> word) =>
        word.Length == 4 && word[0] == (byte)'t' && word.SequenceEqual("true"u8)
        || word.Length == 5 && word[0] == (byte)'f' && word.SequenceEqual("false"u8)
        || word.Length == 4 && word[0] == (byte)'n' && word.SequenceEqual("null"u8);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool IsSimpleTypeKeyword(ReadOnlySpan<byte> word)
    {
        if (word.IsEmpty)
            return false;
        return word[0] switch
        {
            (byte)'a' => word.SequenceEqual("any"u8),
            (byte)'u' => word.SequenceEqual("unknown"u8) || word.SequenceEqual("undefined"u8),
            (byte)'s' => word.SequenceEqual("string"u8) || word.SequenceEqual("symbol"u8),
            (byte)'n' => word.SequenceEqual("number"u8) || word.SequenceEqual("never"u8),
            (byte)'b' => word.SequenceEqual("bigint"u8) || word.SequenceEqual("boolean"u8),
            (byte)'o' => word.SequenceEqual("object"u8),
            (byte)'v' => word.SequenceEqual("void"u8),
            _ => false,
        };
    }

    private bool LooksLikeSimpleObjectLiteral(int minimum)
    {
        byte[] bytes = source.Buffer;
        int at = scanner.Position;
        SkipSimpleTrivia(bytes, ref at);
        int count = 0;
        while (true)
        {
            if (at >= bytes.Length || !IsAsciiIdentifierStart(bytes[at]))
                return false;
            at++;
            while (at < bytes.Length && IsAsciiIdentifierPart(bytes[at]))
                at++;
            SkipSimpleTrivia(bytes, ref at);
            if (at >= bytes.Length || bytes[at] != (byte)':')
                return false;
            at++;
            SkipSimpleTrivia(bytes, ref at);
            if (at >= bytes.Length)
                return false;
            byte c = bytes[at];
            if (c is (byte)'\'' or (byte)'"')
            {
                byte quote = c;
                at++;
                while (at < bytes.Length && bytes[at] != quote)
                {
                    if (bytes[at] is (byte)'\\' or (byte)'\r' or (byte)'\n')
                        return false;
                    at++;
                }
                if (at >= bytes.Length)
                    return false;
                at++;
            }
            else if (c is >= (byte)'0' and <= (byte)'9')
            {
                at++;
                while (at < bytes.Length && bytes[at] is >= (byte)'0' and <= (byte)'9')
                    at++;
            }
            else if (IsAsciiIdentifierStart(c))
            {
                int wordStart = at;
                at++;
                while (at < bytes.Length && IsAsciiIdentifierPart(bytes[at]))
                    at++;
                ReadOnlySpan<byte> word = bytes.AsSpan(wordStart, at - wordStart);
                if (!IsSimpleLiteralKeyword(word))
                    return false;
            }
            else
                return false;
            count++;
            SkipSimpleTrivia(bytes, ref at);
            if (at >= bytes.Length)
                return false;
            c = bytes[at];
            if (c == (byte)',')
            {
                at++;
                SkipSimpleTrivia(bytes, ref at);
                if (at < bytes.Length && bytes[at] == (byte)'}')
                {
                    at++;
                    break;
                }
                continue;
            }
            if (c == (byte)'}')
            {
                at++;
                break;
            }
            return false;
        }
        if (count == 0)
            return false;
        int beforeTrivia = at;
        SkipSimpleTrivia(bytes, ref at);
        if (at >= bytes.Length)
            return true;
        byte next = bytes[at];
        if (at != beforeTrivia)
            return next is (byte)';' or (byte)')' or (byte)']' or (byte)'}' or (byte)':'
                || minimum > 1 && next == (byte)',';
        return next is (byte)';' or (byte)')' or (byte)']' or (byte)'}' or (byte)':'
            || minimum > 1 && next == (byte)',';
    }

    private bool LooksLikeSimpleTypeLiteral()
    {
        byte[] bytes = source.Buffer;
        int at = scanner.Position;
        SkipSimpleTrivia(bytes, ref at);
        int count = 0;
        while (true)
        {
            if (at >= bytes.Length || !IsAsciiIdentifierStart(bytes[at]))
                return false;
            at++;
            while (at < bytes.Length && IsAsciiIdentifierPart(bytes[at]))
                at++;
            SkipSimpleTrivia(bytes, ref at);
            if (at >= bytes.Length || bytes[at] != (byte)':')
                return false;
            at++;
            SkipSimpleTrivia(bytes, ref at);
            if (at >= bytes.Length || !IsAsciiIdentifierStart(bytes[at]))
                return false;
            int wordStart = at;
            at++;
            while (at < bytes.Length && IsAsciiIdentifierPart(bytes[at]))
                at++;
            ReadOnlySpan<byte> word = bytes.AsSpan(wordStart, at - wordStart);
            if (!IsSimpleTypeKeyword(word))
                return false;
            count++;
            SkipSimpleTrivia(bytes, ref at);
            if (at >= bytes.Length)
                return false;
            byte c = bytes[at];
            if (c is (byte)';' or (byte)',')
            {
                at++;
                SkipSimpleTrivia(bytes, ref at);
                if (at < bytes.Length && bytes[at] == (byte)'}')
                {
                    at++;
                    break;
                }
                continue;
            }
            if (c == (byte)'}')
            {
                at++;
                break;
            }
            return false;
        }
        if (count == 0)
            return false;
        int beforeTrivia = at;
        SkipSimpleTrivia(bytes, ref at);
        if (at >= bytes.Length)
            return true;
        byte next = bytes[at];
        if (at != beforeTrivia)
            return next is (byte)';' or (byte)',' or (byte)'}' or (byte)')' or (byte)']' or (byte)'>' or (byte)'=' or (byte)':';
        return next is (byte)';' or (byte)',' or (byte)'}' or (byte)')' or (byte)']' or (byte)'>' or (byte)'=' or (byte)':';
    }

    private int NextSignificantByte()
    {
        byte[] bytes = source.Buffer;
        for (int at = scanner.Position; at < bytes.Length; at++)
        {
            byte b = bytes[at];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                continue;
            if (b >= 128 || b is (byte)'/' or (byte)'*')
                return -1;
            return b;
        }
        return -1;
    }

    private ParserState SaveState() =>
        new(scanner.Mark(), diagnostics.Count, scannedDiagnostics, hasError, context, sourceFlags, possibleTopLevelAwait);

    private void RestoreState(in ParserState state)
    {
        scanner.Rewind(state.Scanner);
        diagnostics.RemoveRange(state.Diagnostics, diagnostics.Count - state.Diagnostics);
        scannedDiagnostics = state.ScannedDiagnostics;
        hasError = state.HasError;
        context = state.Context;
        sourceFlags = state.SourceFlags;
        possibleTopLevelAwait = state.PossibleTopLevelAwait;
    }

    private static bool HasNonPrefixModifier(NodeBuilder? nodes, SyntaxNode first)
    {
        if (nodes is null)
            return first.Kind is not (K.Decorator or K.ExportKeyword or K.DefaultKeyword);
        for (int i = 0; i < nodes.Count; i++)
            if (nodes.Items[i].Kind is not (K.Decorator or K.ExportKeyword or K.DefaultKeyword))
                return true;
        return false;
    }

    private static bool HasStaticModifier(NodeBuilder? nodes, SyntaxNode? first)
    {
        if (nodes is null)
            return first?.Kind == K.StaticKeyword;
        for (int i = 0; i < nodes.Count; i++)
            if (nodes.Items[i].Kind == K.StaticKeyword)
                return true;
        return false;
    }

    private ValueTask<NodeList?> ModifiersCore(bool allowConst = false, bool stopOnStaticBlock = false)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return ModifiersCoreYieldedAsync(allowConst, stopOnStaticBlock);
        int next = -1;
        bool couldModifier = Token is K.AtToken or K.ExportKeyword or K.DefaultKeyword or K.DeclareKeyword or K.AbstractKeyword
            or K.AsyncKeyword or K.PublicKeyword or K.PrivateKeyword or K.ProtectedKeyword or K.ReadonlyKeyword
            or K.OverrideKeyword or K.StaticKeyword or K.AccessorKeyword
            || allowConst && Token is K.ConstKeyword or K.InKeyword or K.OutKeyword
            || Token == K.ConstKeyword
                && (((next = NextSignificantByte()) >= 0 ? next == (byte)'e' : true) && NextIs(K.EnumKeyword));
        if (!couldModifier)
            return ValueTask.FromResult<NodeList?>(null);
        return ModifiersCoreSlow(allowConst, stopOnStaticBlock);
    }

    private async ValueTask<NodeList?> ModifiersCoreYieldedAsync(bool allowConst, bool stopOnStaticBlock)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await ModifiersCore(allowConst, stopOnStaticBlock).ConfigureAwait(false);
    }

    private async ValueTask<NodeList?> ModifiersCoreSlow(bool allowConst = false, bool stopOnStaticBlock = false)
    {
        await ParseStack;
        int start = Pos;
        SyntaxNode? first = null;
        NodeBuilder? nodes = null;
        try
        {
            while (true)
            {
                if (Token == K.AtToken)
                {
                    if (first is not null && HasNonPrefixModifier(nodes, first))
                        Error(Messages.Decorators_must_precede_the_name_and_all_keywords_of_property_declarations);
                    int at = Pos;
                    Next();
                    NodeFlags saved = context;
                    context |= NodeFlags.DecoratorContext;
                    SyntaxNode expression;
                    if ((context & NodeFlags.AwaitContext) != 0 && Token == K.AwaitKeyword)
                    {
                        Error(Messages.Expression_expected);
                        var missing = Finish(factory.NewIdentifier(Utf8String.Empty), Pos, Pos);
                        Next();
                        expression = await MemberExpressionCore(missing, true).ConfigureAwait(false);
                    }
                    else
                        expression = await MemberExpressionCore(
                            await PrimaryExpressionCore().ConfigureAwait(false),
                            true).ConfigureAwait(false);
                    context = saved;
                    var decorator = Finish(factory.NewDecorator(expression), at);
                    if (first is null)
                        first = decorator;
                    else
                    {
                        nodes ??= RentNodeBuilder();
                        if (nodes.Count == 0) nodes.Add(first);
                        nodes.Add(decorator);
                    }
                    continue;
                }

                bool modifier = Token is K.ExportKeyword or K.DefaultKeyword or K.DeclareKeyword or K.AbstractKeyword or K.AsyncKeyword
                    or K.PublicKeyword or K.PrivateKeyword or K.ProtectedKeyword or K.ReadonlyKeyword or K.OverrideKeyword or K.StaticKeyword
                    or K.AccessorKeyword
                    || allowConst && Token is K.ConstKeyword or K.InKeyword or K.OutKeyword
                    || Token == K.ConstKeyword && NextIs(K.EnumKeyword);
                if (stopOnStaticBlock && Token == K.StaticKeyword && NextIs(K.OpenBraceToken))
                    break;
                if (Token == K.StaticKeyword && HasStaticModifier(nodes, first))
                    break;
                K modifierKind = Token;
                int modifierStart = Pos;
                if (!modifier || !Peek((Parser: this, Kind: modifierKind), static state =>
                {
                    var parser = state.Parser;
                    parser.Next();
                    if (state.Kind == K.DefaultKeyword)
                        return parser.CanFollowDefaultModifier();
                    if (state.Kind == K.ExportKeyword)
                    {
                        if (parser.Token is K.OpenBraceToken or K.AsteriskToken or K.EqualsToken or K.AsKeyword
                            || parser.Token == K.TypeKeyword && parser.Peek(static p => p.Next() is K.OpenBraceToken or K.AsteriskToken)
                            || parser.Token == K.DefaultKeyword && !parser.Peek(static p => { p.Next(); return p.CanFollowDefaultModifier(); }))
                            return false;
                    }
                    return (!parser.LineBreak || state.Kind is K.ExportKeyword or K.DefaultKeyword or K.StaticKeyword)
                        && (parser.Token >= K.Identifier
                            || parser.Token is K.PrivateIdentifier or K.StringLiteral or K.NumericLiteral or K.BigIntLiteral or K.OpenBracketToken
                                or K.OpenBraceToken or K.DotDotDotToken or K.AsteriskToken or K.AtToken);
                }, commitOnSuccess: true))
                    break;
                var token = Finish(factory.NewToken(modifierKind), modifierStart);
                if (first is null)
                    first = token;
                else
                {
                    nodes ??= RentNodeBuilder();
                    if (nodes.Count == 0) nodes.Add(first);
                    nodes.Add(token);
                }
            }

            if (first is null)
                return null;
            if (nodes is null)
                return new NodeList(first, start, Pos);
            return nodes.ToNodeList(start, Pos);
        }
        finally
        {
            if (nodes is not null)
                ReturnNodeBuilder(nodes);
        }
    }

    private bool CanFollowDefaultModifier() => Token switch
    {
        K.ClassKeyword or K.FunctionKeyword or K.InterfaceKeyword or K.AtToken => true,
        K.AbstractKeyword => Peek(static p => p.Next() == K.ClassKeyword && !p.LineBreak),
        K.AsyncKeyword => Peek(static p => p.Next() == K.FunctionKeyword && !p.LineBreak),
        _ => false,
    };
}
