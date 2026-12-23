using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Syntax;

public sealed partial class Parser
{
    private ValueTask<SyntaxNode> TypeCore()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return TypeCoreYieldedAsync();
        if (TryKeywordTypeCore(out var keywordNode))
            return ValueTask.FromResult(keywordNode);
        if (Token == K.OpenBraceToken && LooksLikeSimpleTypeLiteral() && TryParseSimpleTypeLiteral(out var typeLiteral))
            return ValueTask.FromResult(typeLiteral);
        return TypeCoreSlowAsync();
    }

    private bool TryParseSimpleTypeLiteral(out SyntaxNode node)
    {
        node = null!;
        var state = SaveState();
        NodeFlags savedContext = context;
        context &= ~NodeFlags.TypeExcludesFlags;
        if (Token is not (K.KeyOfKeyword or K.ReadonlyKeyword or K.UniqueKeyword or K.InferKeyword))
            context &= ~NodeFlags.DisallowConditionalTypesContext;
        int start = Pos;
        Next();
        int membersStart = Pos;
        var builder = RentNodeBuilder();
        try
        {
            while (Token == K.Identifier)
            {
                if ((scanner.Flags & (TokenFlags.PrecedingJSDocComment | TokenFlags.PrecedingJSDocWithDeprecated)) != 0)
                {
                    RestoreState(state);
                    return false;
                }
                int memberStart = Pos;
                SyntaxNode name = Identifier();
                if (Token != K.ColonToken)
                {
                    RestoreState(state);
                    return false;
                }
                Next();
                if (!TryKeywordTypeCore(out var type))
                {
                    RestoreState(state);
                    return false;
                }
                if (!(Token is K.SemicolonToken or K.CommaToken or K.CloseBraceToken or K.EndOfFile) && !LineBreak)
                {
                    RestoreState(state);
                    return false;
                }
                bool consume = Token is K.SemicolonToken or K.CommaToken;
                if (consume)
                    Next();
                builder.Add(Finish(factory.NewPropertySignatureDeclaration(null, name, null, type, null), memberStart));
            }
            if (Token != K.CloseBraceToken || builder.Count == 0)
            {
                RestoreState(state);
                return false;
            }
            int membersEnd = Pos;
            var members = builder.ToNodeList(membersStart, membersEnd);
            Next();
            bool safeSuffix = Token is K.SemicolonToken or K.CommaToken or K.CloseBraceToken or K.CloseParenToken
                or K.CloseBracketToken or K.GreaterThanToken or K.EqualsToken or K.EqualsGreaterThanToken
                or K.ColonToken or K.QuestionToken or K.EndOfFile
                || LineBreak && Token is not (K.BarToken or K.AmpersandToken);
            if (!safeSuffix)
            {
                RestoreState(state);
                return false;
            }
            node = Finish(factory.NewTypeLiteralNode(members), start);
            context = savedContext;
            return true;
        }
        finally
        {
            ReturnNodeBuilder(builder);
        }
    }

    private bool TryKeywordTypeCore(out SyntaxNode node)
    {
        node = null!;
        if (Token is not (K.AnyKeyword or K.UnknownKeyword or K.StringKeyword or K.NumberKeyword or K.BigIntKeyword
            or K.BooleanKeyword or K.SymbolKeyword or K.UndefinedKeyword or K.NeverKeyword or K.ObjectKeyword or K.VoidKeyword))
            return false;
        NodeFlags saved = context;
        context &= ~NodeFlags.TypeExcludesFlags;
        K keywordKind = Token;
        int keywordStart = Pos;
        var marker = scanner.Mark();
        int diagCount = diagnostics.Count, scannedCount = scannedDiagnostics;
        bool savedError = hasError;
        NodeFlags savedFlags = context, savedFileFlags = sourceFlags;
        bool savedPossibleAwait = possibleTopLevelAwait;
        bool consumed;
        if (keywordKind == K.VoidKeyword)
        {
            Next();
            consumed = true;
        }
        else
            consumed = Peek(this, static parser => parser.Next() != K.DotToken, commitOnSuccess: true);
        if (consumed && Token is K.SemicolonToken or K.CommaToken or K.CloseBraceToken or K.CloseParenToken
            or K.CloseBracketToken or K.OpenBraceToken or K.EqualsToken or K.EqualsGreaterThanToken
            or K.GreaterThanToken or K.ColonToken or K.EndOfFile)
        {
            context &= ~NodeFlags.DisallowConditionalTypesContext;
            node = Finish(factory.NewKeywordTypeNode(keywordKind), keywordStart);
            context = saved;
            return true;
        }
        if (consumed)
        {
            scanner.Rewind(marker);
            diagnostics.RemoveRange(diagCount, diagnostics.Count - diagCount);
            scannedDiagnostics = scannedCount;
            hasError = savedError;
            context = savedFlags;
            sourceFlags = savedFileFlags;
            possibleTopLevelAwait = savedPossibleAwait;
        }
        context = saved;
        return false;
    }

    private async ValueTask<SyntaxNode> TypeCoreYieldedAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await TypeCore().ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> TypeCoreSlowAsync()
    {
        NodeFlags saved = context;
        context &= ~NodeFlags.TypeExcludesFlags;
        try
        {
            if (StartsFunctionType())
                return await PrimaryTypeCore().ConfigureAwait(false);
            int start = Pos;
            SyntaxNode left = await UnionTypeCore(false).ConfigureAwait(false);
            if (!LineBreak && (context & NodeFlags.DisallowConditionalTypesContext) == 0 && Take(K.ExtendsKeyword))
            {
                context |= NodeFlags.DisallowConditionalTypesContext;
                SyntaxNode extends = await TypeCore().ConfigureAwait(false);
                context &= ~NodeFlags.DisallowConditionalTypesContext;
                Expected(K.QuestionToken);
                SyntaxNode whenTrue = await TypeCore().ConfigureAwait(false);
                Expected(K.ColonToken);
                SyntaxNode whenFalse = await TypeCore().ConfigureAwait(false);
                return Finish(factory.NewConditionalTypeNode(left, extends, whenTrue, whenFalse), start);
            }
            return left;
        }
        finally
        {
            context = saved;
        }
    }

    private async ValueTask<SyntaxNode> TypeOrPredicateCore()
    {
        await ParseStack;
        if (IsIdentifier && Peek(static parser =>
        {
            parser.Next();
            return !parser.LineBreak && parser.Token == K.IsKeyword;
        }))
        {
            int start = Pos;
            var name = Identifier();
            Next();
            return Finish(factory.NewTypePredicateNode(null, name, await TypeCore().ConfigureAwait(false)), start);
        }
        return await TypeCore().ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> UnionTypeCore(bool intersection)
    {
        await ParseStack;
        int start = Pos;
        K separator = intersection ? K.AmpersandToken : K.BarToken;
        bool leading = Take(separator);
        SyntaxNode first = await UnionConstituentCore(intersection, leading).ConfigureAwait(false);
        if (!leading && Token != separator)
            return first;
        var types = RentNodeBuilder();
        try
        {
            types.Add(first);
            while (Take(separator))
                types.Add(await UnionConstituentCore(intersection, true).ConfigureAwait(false));
            NodeList list = types.ToNodeList(start, Pos);
            return intersection ? Finish(factory.NewIntersectionTypeNode(list), start) : Finish(factory.NewUnionTypeNode(list), start);
        }
        finally
        {
            ReturnNodeBuilder(types);
        }
    }

    private async ValueTask<SyntaxNode> UnionConstituentCore(bool intersection, bool reportFunction)
    {
        await ParseStack;
        if (reportFunction && StartsFunctionType())
        {
            SyntaxNode type = await PrimaryTypeCore().ConfigureAwait(false);
            DiagnosticMessage diagnostic = (type.Kind == K.FunctionType, intersection) switch
            {
                (true, false) => Messages.Function_type_notation_must_be_parenthesized_when_used_in_a_union_type,
                (true, true) => Messages.Function_type_notation_must_be_parenthesized_when_used_in_an_intersection_type,
                (false, false) => Messages.Constructor_type_notation_must_be_parenthesized_when_used_in_a_union_type,
                _ => Messages.Constructor_type_notation_must_be_parenthesized_when_used_in_an_intersection_type,
            };
            ErrorAt(diagnostic, type.Pos, type.End - type.Pos);
            return type;
        }
        if (intersection)
            return await PostfixTypeCore().ConfigureAwait(false);
        // Inline the single-constituent intersection parse (previously UnionTypeCore(true) ->
        // UnionConstituentCore(true, ...)): ordinary types skip two async frames and a stack guard.
        int start = Pos;
        bool leading = Take(K.AmpersandToken);
        SyntaxNode first;
        if (leading && StartsFunctionType())
            first = await FunctionTypeInIntersectionAsync().ConfigureAwait(false);
        else
            first = await PostfixTypeCore().ConfigureAwait(false);
        if (!leading && Token != K.AmpersandToken)
            return first;
        var types = RentNodeBuilder();
        try
        {
            types.Add(first);
            while (Take(K.AmpersandToken))
                types.Add(StartsFunctionType()
                    ? await FunctionTypeInIntersectionAsync().ConfigureAwait(false)
                    : await PostfixTypeCore().ConfigureAwait(false));
            NodeList list = types.ToNodeList(start, Pos);
            return Finish(factory.NewIntersectionTypeNode(list), start);
        }
        finally
        {
            ReturnNodeBuilder(types);
        }
    }

    private async ValueTask<SyntaxNode> FunctionTypeInIntersectionAsync()
    {
        SyntaxNode type = await PrimaryTypeCore().ConfigureAwait(false);
        ErrorAt(
            type.Kind == K.FunctionType
                ? Messages.Function_type_notation_must_be_parenthesized_when_used_in_an_intersection_type
                : Messages.Constructor_type_notation_must_be_parenthesized_when_used_in_an_intersection_type,
            type.Pos,
            type.End - type.Pos);
        return type;
    }

    private async ValueTask<SyntaxNode> PostfixTypeCore()
    {
        await ParseStack;
        NodeFlags saved = context;
        if (Token is not (K.KeyOfKeyword or K.ReadonlyKeyword or K.UniqueKeyword or K.InferKeyword))
            context &= ~NodeFlags.DisallowConditionalTypesContext;
        try
        {
            int start = Pos;
            SyntaxNode type = await PrimaryTypeCore().ConfigureAwait(false);
            while (!LineBreak)
            {
                if (Token == K.ExclamationToken)
                {
                    Next();
                    type = Finish(factory.NewJSDocNonNullableType(type), start);
                    continue;
                }
                if (Token == K.QuestionToken)
                {
                    if (Peek(static parser =>
                    {
                        parser.Next();
                        return parser.StartsType();
                    }))
                        break;
                    Next();
                    type = Finish(factory.NewJSDocNullableType(type), start);
                    continue;
                }
                if (!Take(K.OpenBracketToken))
                    break;
                if (StartsType())
                {
                    SyntaxNode index = await TypeCore().ConfigureAwait(false);
                    Expected(K.CloseBracketToken);
                    type = Finish(factory.NewIndexedAccessTypeNode(type, index), start);
                }
                else
                {
                    Expected(K.CloseBracketToken);
                    type = Finish(factory.NewArrayTypeNode(type), start);
                }
            }
            return type;
        }
        finally
        {
            context = saved;
        }
    }

    private async ValueTask<SyntaxNode> PrimaryTypeCore()
    {
        await ParseStack;
        int start = Pos;
        if (Token == K.AsteriskEqualsToken)
        {
            scanner.RescanAsteriskEqualsToken();
            Next();
            return Finish(factory.NewJSDocAllType(), start);
        }
        if (Token == K.QuestionQuestionToken)
            scanner.RescanQuestionToken();
        switch (Token)
        {
            case K.AnyKeyword:
            case K.UnknownKeyword:
            case K.StringKeyword:
            case K.NumberKeyword:
            case K.BigIntKeyword:
            case K.BooleanKeyword:
            case K.SymbolKeyword:
            case K.UndefinedKeyword:
            case K.NeverKeyword:
            case K.ObjectKeyword:
                K keywordKind = Token;
                if (!Peek(this, static parser => parser.Next() != K.DotToken, commitOnSuccess: true))
                    break;
                return Finish(factory.NewKeywordTypeNode(keywordKind), start);
            case K.VoidKeyword:
                Next();
                return Finish(factory.NewKeywordTypeNode(K.VoidKeyword), start);
            case K.ThisKeyword:
                Next();
                var thisType = Finish(factory.NewThisTypeNode(), start);
                if (!LineBreak && Take(K.IsKeyword))
                    return Finish(factory.NewTypePredicateNode(null, thisType, await TypeCore().ConfigureAwait(false)), start);
                return thisType;
            case K.AssertsKeyword:
                if (!Peek(static parser =>
                {
                    parser.Next();
                    return !parser.LineBreak && (parser.IsIdentifier || parser.Token == K.ThisKeyword);
                }))
                    break;
                var asserts = ParseToken();
                SyntaxNode parameter = Token == K.ThisKeyword ? Finish(factory.NewThisTypeNode(), Pos, scanner.Position) : Identifier();
                if (Token == K.ThisKeyword)
                    Next();
                return Finish(
                    factory.NewTypePredicateNode(asserts, parameter, Take(K.IsKeyword) ? await TypeCore().ConfigureAwait(false) : null),
                    start);
            case K.KeyOfKeyword or K.ReadonlyKeyword or K.UniqueKeyword when Peek(static parser =>
            {
                parser.Next();
                return parser.Token == K.DotToken;
            }):
            case K.InferKeyword when Peek(static parser =>
            {
                parser.Next();
                return parser.Token == K.DotToken;
            }):
                break;
            case K.KeyOfKeyword:
            case K.ReadonlyKeyword:
            case K.UniqueKeyword:
                K op = Token;
                Next();
                return Finish(factory.NewTypeOperatorNode(op, await PostfixTypeCore().ConfigureAwait(false)), start);
            case K.InferKeyword:
                Next();
                int paramStart = Pos;
                var id = Identifier();
                SyntaxNode? constraint = null;
                if (Token == K.ExtendsKeyword)
                {
                    var state = scanner.Mark();
                    int count = diagnostics.Count, scanned = scannedDiagnostics;
                    bool error = hasError;
                    NodeFlags flags = context, fileFlags = sourceFlags;
                    Next();
                    context |= NodeFlags.DisallowConditionalTypesContext;
                    constraint = await TypeCore().ConfigureAwait(false);
                    context = flags;
                    if ((context & NodeFlags.DisallowConditionalTypesContext) == 0 && Token == K.QuestionToken)
                    {
                        scanner.Rewind(state);
                        diagnostics.RemoveRange(count, diagnostics.Count - count);
                        scannedDiagnostics = scanned;
                        hasError = error;
                        context = flags;
                        sourceFlags = fileFlags;
                        constraint = null;
                    }
                }
                var inferParameter = Finish(factory.NewTypeParameterDeclaration(null, id, constraint, null, null), paramStart);
                return Finish(factory.NewInferTypeNode(inferParameter), start);
            case K.TypeOfKeyword:
                Next();
                if (Token == K.ImportKeyword)
                    return await ImportTypeCore(start, true).ConfigureAwait(false);
                return Finish(factory.NewTypeQueryNode(EntityName(true), await TypeArgumentsCore(false).ConfigureAwait(false)), start);
            case K.ImportKeyword:
                return await ImportTypeCore(start, false).ConfigureAwait(false);
            case K.StringLiteral:
            case K.NumericLiteral:
            case K.BigIntLiteral:
            case K.NoSubstitutionTemplateLiteral:
                return Finish(factory.NewLiteralTypeNode(Literal()), start);
            case K.TrueKeyword:
            case K.FalseKeyword:
            case K.NullKeyword:
                var literal = factory.NewKeywordExpression(Token);
                Next();
                return Finish(factory.NewLiteralTypeNode(Finish(literal, start)), start);
            case K.MinusToken:
                if (!Peek(static parser => parser.Next() is K.NumericLiteral or K.BigIntLiteral))
                    break;
                Next();
                return Finish(factory.NewLiteralTypeNode(Finish(factory.NewPrefixUnaryExpression(K.MinusToken, Literal()), start)), start);
            case K.TemplateHead:
                return await TemplateCore(true, false).ConfigureAwait(false);
            case K.LessThanToken:
                return await FunctionTypeCore(false, null, start).ConfigureAwait(false);
            case K.AbstractKeyword:
                if (!NextIs(K.NewKeyword))
                    break;
                var modifier = ParseToken();
                Expected(K.NewKeyword);
                return await FunctionTypeCore(true, new([modifier], start, modifier.End), start).ConfigureAwait(false);
            case K.NewKeyword:
                Next();
                return await FunctionTypeCore(true, null, start).ConfigureAwait(false);
            case K.OpenParenToken:
                if (IsFunctionType())
                    return await FunctionTypeCore(false, null, start).ConfigureAwait(false);
                Next();
                SyntaxNode inner = await TypeCore().ConfigureAwait(false);
                Expected(K.CloseParenToken);
                return Finish(factory.NewParenthesizedTypeNode(inner), start);
            case K.OpenBracketToken:
                Next();
                NodeList elements = await DelimitedCore(this, K.CloseBracketToken,
                    static parser => parser.TupleElementCore()).ConfigureAwait(false);
                Expected(K.CloseBracketToken);
                return Finish(factory.NewTupleTypeNode(elements), start);
            case K.OpenBraceToken:
                if (IsMappedType())
                    return await MappedTypeCore().ConfigureAwait(false);
                Next();
                NodeList members = await ListCore(
                    this,
                    K.CloseBraceToken,
                    static parser => parser.TypeMemberCore(false),
                    typeMembers: true).ConfigureAwait(false);
                Expected(K.CloseBraceToken);
                return Finish(factory.NewTypeLiteralNode(members), start);
            case K.AsteriskToken:
                Next();
                return Finish(factory.NewJSDocAllType(), start);
            case K.QuestionToken:
                Next();
                return Finish(factory.NewJSDocNullableType(await PostfixTypeCore().ConfigureAwait(false)), start);
            case K.ExclamationToken:
                Next();
                return Finish(factory.NewJSDocNonNullableType(await PostfixTypeCore().ConfigureAwait(false)), start);
            case K.DotDotDotToken when (context & NodeFlags.JSDoc) != 0:
                Next();
                return Finish(factory.NewJSDocVariadicType(await TypeCore().ConfigureAwait(false)), start);
        }
        if (Token != K.Identifier && Token is not (>= K.FirstKeyword and <= K.LastKeyword))
        {
            Error(Messages.Type_expected);
            SyntaxNode missing = Finish(factory.NewIdentifier(Utf8String.Empty), Pos, Pos);
            while (Take(K.DotToken))
            {
                if (Token == K.LessThanToken)
                    break;
                missing = Finish(factory.NewQualifiedName(missing, RightOfDot(false)), start);
            }
            return Finish(factory.NewTypeReferenceNode(missing, await TypeArgumentsCore().ConfigureAwait(false)), start);
        }
        SyntaxNode name = EntityName();
        return Finish(factory.NewTypeReferenceNode(name, await TypeArgumentsCore().ConfigureAwait(false)), start);
    }

    private bool StartsType() =>
        IsIdentifier
        || Token is K.AnyKeyword or K.UnknownKeyword or K.StringKeyword or K.NumberKeyword or K.BigIntKeyword
            or K.BooleanKeyword or K.VoidKeyword or K.UndefinedKeyword or K.NeverKeyword or K.ObjectKeyword
            or K.TypeOfKeyword or K.ThisKeyword
            or K.OpenBraceToken or K.OpenBracketToken or K.OpenParenToken or K.LessThanToken or K.BarToken or K.AmpersandToken
            or K.NewKeyword or K.ImportKeyword or K.StringLiteral or K.NumericLiteral or K.BigIntLiteral
            or K.TrueKeyword or K.FalseKeyword or K.NullKeyword
            or K.QuestionToken or K.ExclamationToken or K.AsteriskToken or K.DotDotDotToken
            or K.TemplateHead or K.NoSubstitutionTemplateLiteral
        || Token == K.MinusToken && Peek(static parser => parser.Next() is K.NumericLiteral or K.BigIntLiteral);

    private bool IsFunctionType() => Peek(static parser =>
        {
            if (!parser.Take(K.OpenParenToken))
                return false;
            if (parser.Token is K.CloseParenToken or K.DotDotDotToken)
                return true;
            // A parenthesized type beginning with another '(' is not a parameter.
            // Inspect just the parameter start, rather than rescanning each enclosing
            // parenthesis to its matching close on deeply nested type expressions.
            while (IsModifierKind(parser.Token) && parser.Peek(static inner =>
            {
                inner.Next();
                return !inner.LineBreak && (inner.IsIdentifier || inner.Token is K.ThisKeyword or K.OpenBracketToken or K.OpenBraceToken or K.DotDotDotToken);
            }))
                parser.Next();
            if (parser.Take(K.DotDotDotToken))
                return true;
            if (parser.IsIdentifier || parser.Token == K.ThisKeyword)
                parser.Next();
            else if (parser.Token is K.OpenBracketToken or K.OpenBraceToken)
            {
                var close = new Stack<K>();
                do
                {
                    if (parser.Token == K.OpenBracketToken)
                        close.Push(K.CloseBracketToken);
                    else if (parser.Token == K.OpenBraceToken)
                        close.Push(K.CloseBraceToken);
                    else if (parser.Token is K.CloseBracketToken or K.CloseBraceToken)
                    {
                        if (!close.TryPop(out K expected) || parser.Token != expected)
                            return false;
                    }
                    parser.Next();
                } while (close.Count != 0 && parser.Token != K.EndOfFile);
                if (close.Count != 0)
                    return false;
            }
            else
                return false;
            return parser.Token is K.ColonToken or K.CommaToken or K.QuestionToken or K.EqualsToken
                || parser.Token == K.CloseParenToken && parser.Next() == K.EqualsGreaterThanToken;
        });

    private bool StartsFunctionType() => Token is K.LessThanToken or K.NewKeyword
            || Token == K.AbstractKeyword && NextIs(K.NewKeyword) || Token == K.OpenParenToken && IsFunctionType();

    private async ValueTask<NodeList?> TypeArgumentsCore(bool rescan = true, bool requireClose = false, bool allowLineBreak = false)
    {
        await ParseStack;
        if (!allowLineBreak && LineBreak || (rescan ? scanner.RescanLessThanToken() : Token) != K.LessThanToken)
            return null;
        Next();
        NodeList args = await DelimitedCore(
            this,
            K.GreaterThanToken,
            static parser => parser.TypeCore(),
            stop: static parser => parser.Token != K.CommaToken && !parser.StartsType()).ConfigureAwait(false);
        bool closed = Expected(K.GreaterThanToken);
        return requireClose && !closed ? null : args;
    }

    private bool IsIndexSignature() => Token == K.OpenBracketToken && Peek(static parser =>
        {
            parser.Next();
            if (parser.Token is K.DotDotDotToken or K.CloseBracketToken)
                return true;
            if (IsModifierKind(parser.Token))
            {
                parser.Next();
                if (parser.IsIdentifier)
                    return true;
            }
            else if (!parser.IsIdentifier)
                return false;
            else
                parser.Next();
            if (parser.Token is K.ColonToken or K.CommaToken)
                return true;
            if (!parser.Take(K.QuestionToken))
                return false;
            return parser.Token is K.ColonToken or K.CommaToken or K.CloseBracketToken;
        });

    private async ValueTask<SyntaxNode> IndexSignatureCore(NodeList? modifiers, int start)
    {
        await ParseStack;
        Expected(K.OpenBracketToken);
        NodeList parameters = await DelimitedCore(
            this,
            K.CloseBracketToken,
            static parser => parser.ParameterCore(),
            startsElement: static parser => parser.StartsParameter(),
            reportInvalidElement: static parser => parser.ParameterExpected()).ConfigureAwait(false);
        Expected(K.CloseBracketToken);
        SyntaxNode? type = await AnnotationCore().ConfigureAwait(false);
        MemberSemicolon();
        return Finish(factory.NewIndexSignatureDeclaration(modifiers, parameters, type), start);
    }

    private async ValueTask<SyntaxNode> HeritageTypeCore(bool typeReference)
    {
        await ParseStack;
        int start = Pos;
        SyntaxNode expression = await LeftHandSideExpressionCore().ConfigureAwait(false);
        var heritage = expression as ExpressionWithTypeArgumentsNode
            ?? Finish(factory.NewExpressionWithTypeArguments(expression, await TypeArgumentsCore(false).ConfigureAwait(false)), start);
        if (!typeReference || heritage.Expression is null)
            return heritage;
        var accesses = new Stack<PropertyAccessExpressionNode>();
        SyntaxNode name = heritage.Expression;
        while (name is PropertyAccessExpressionNode { Expression: { } left, Name: IdentifierNode right } access
            && (access.Flags & NodeFlags.OptionalChain) == 0 && right.End > right.Pos)
        {
            accesses.Push(access);
            name = left;
        }
        if (name is not IdentifierNode || name.End == name.Pos)
            return heritage;
        while (accesses.TryPop(out PropertyAccessExpressionNode? access))
            name = Finish(factory.NewQualifiedName(name, (IdentifierNode)access.Name!), access.Pos, access.End);
        return Finish(factory.NewTypeReferenceNode(name, heritage.TypeArguments), start);
    }

    private async ValueTask<NodeList?> TypeParametersCore()
    {
        await ParseStack;
        if (!Take(K.LessThanToken))
            return null;
        NodeList parameters = await DelimitedCore(
            this,
            K.GreaterThanToken,
            static parser => parser.TypeParameterCore(),
            stop: static parser => parser.Token is K.OpenParenToken or K.OpenBraceToken or K.ExtendsKeyword,
            startsElement: static parser => parser.IsIdentifier || parser.Token is K.InKeyword or K.ConstKeyword,
            elementExpected: Messages.Type_parameter_declaration_expected).ConfigureAwait(false);
        Expected(K.GreaterThanToken);
        return parameters;
    }

    private async ValueTask<SyntaxNode> TypeParameterCore()
    {
        await ParseStack;
        int start = Pos;
        var modifiers = await ModifiersCore(true).ConfigureAwait(false);
        var name = Identifier();
        SyntaxNode? constraint = null, expression = null;
        if (Take(K.ExtendsKeyword))
        {
            if (StartsType() || !StartsExpression()) constraint = await TypeCore().ConfigureAwait(false);
            else expression = await UnaryExpressionCore().ConfigureAwait(false);
        }
        SyntaxNode? defaultType = Take(K.EqualsToken) ? await TypeCore().ConfigureAwait(false) : null;
        return Finish(factory.NewTypeParameterDeclaration(modifiers, name, constraint, expression, defaultType), start);
    }

    private async ValueTask<NodeList> ParametersCore(NodeFlags signatureFlags = 0, bool requireComplete = false)
    {
        await ParseStack;
        NodeFlags saved = context;
        context = context & ~(NodeFlags.YieldContext | NodeFlags.AwaitContext) | signatureFlags;
        try
        {
            if (!Expected(K.OpenParenToken))
                return new([], Pos, Pos, true);
            NodeList list = await DelimitedCore(
                (Parser: this, Saved: saved & NodeFlags.AwaitContext),
                K.CloseParenToken,
                static state => state.Parser.ParameterCore(state.Saved),
                stop: static state => state.Parser.Token == K.CloseBracketToken,
                startsElement: static state => state.Parser.StartsParameter(),
                reportInvalidElement: static state => state.Parser.ParameterExpected()).ConfigureAwait(false);
            if (!Expected(K.CloseParenToken) && requireComplete)
                return new([], list.Pos, list.End, true);
            return list;
        }
        finally
        {
            context = saved;
        }
    }

    private bool StartsParameter() => Token is K.DotDotDotToken or K.OpenBraceToken or K.OpenBracketToken or K.PrivateIdentifier
        or K.AtToken
        || IsBindingIdentifier || IsModifierKind(Token)
        || Token is not (K.FunctionKeyword or K.MinusToken or K.OpenParenToken) && StartsType();

    private void ParameterExpected()
    {
        if (Token is >= K.FirstKeyword and <= K.LastKeyword)
            Error(Messages.X_0_is_not_allowed_as_a_parameter_name, TokenFacts.Text(Token));
        else
            Error(Messages.Parameter_declaration_expected);
    }

    private async ValueTask<SyntaxNode> ParameterCore(NodeFlags outerAwait = 0)
    {
        await ParseStack;
        int start = Pos;
        TokenFlags trivia = scanner.Flags;
        NodeFlags saved = context;
        context = context & ~NodeFlags.AwaitContext | outerAwait;
        var modifiers = await ModifiersCore().ConfigureAwait(false);
        context = saved;
        if (Token == K.ThisKeyword)
        {
            var thisName = Identifier(true);
            SyntaxNode? type = await AnnotationCore().ConfigureAwait(false);
            if (modifiers is { Count: > 0 })
                ErrorAt(
                    Messages.Neither_decorators_nor_modifiers_may_be_applied_to_this_parameters,
                    modifiers[0].Pos,
                    modifiers[0].End - modifiers[0].Pos);
            return await WithJSDocCore(
                Finish(factory.NewParameterDeclaration(modifiers, null, thisName, null, type, null), start),
                trivia).ConfigureAwait(false);
        }
        var rest = OptionalToken(K.DotDotDotToken);
        SyntaxNode name = await BindingNameCore(Messages.Private_identifiers_cannot_be_used_as_parameters).ConfigureAwait(false);
        if (name.Pos == name.End && modifiers is null && IsModifierKind(Token))
            Next();
        return await WithJSDocCore(
            Finish(
                factory.NewParameterDeclaration(
                    modifiers,
                    rest,
                    name,
                    OptionalToken(K.QuestionToken),
                    await AnnotationCore().ConfigureAwait(false),
                    await InitializerCore().ConfigureAwait(false)),
                start),
            trivia).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> FunctionTypeCore(bool constructor, NodeList? modifiers, int start)
    {
        await ParseStack;
        TokenFlags trivia = scanner.Flags;
        NodeList? types = await TypeParametersCore().ConfigureAwait(false);
        NodeList parameters = await ParametersCore().ConfigureAwait(false);
        Expected(K.EqualsGreaterThanToken);
        NodeFlags saved = context;
        context &= ~NodeFlags.DisallowConditionalTypesContext;
        SyntaxNode result = await TypeOrPredicateCore().ConfigureAwait(false);
        context = saved;
        SyntaxNode node = constructor
            ? Finish(factory.NewConstructorTypeNode(modifiers, types, parameters, result), start)
            : Finish(factory.NewFunctionTypeNode(types, parameters, result), start);
        return await WithJSDocCore(node, trivia).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> TupleElementCore()
    {
        await ParseStack;
        int start = Pos;
        TokenFlags trivia = scanner.Flags;
        var rest = OptionalToken(K.DotDotDotToken);
        if ((IsIdentifier || Token is >= K.FirstKeyword and <= K.LastKeyword) && Peek(static parser =>
        {
            parser.Next();
            parser.Take(K.QuestionToken);
            return parser.Token == K.ColonToken;
        }))
        {
            var name = Identifier(true);
            var optional = OptionalToken(K.QuestionToken);
            Expected(K.ColonToken);
            int typeStart = Pos;
            bool typeRest = Take(K.DotDotDotToken);
            var memberType = await TypeCore().ConfigureAwait(false);
            memberType = typeRest ? Finish(factory.NewRestTypeNode(memberType), typeStart) : TupleElementType(memberType);
            return await WithJSDocCore(
                Finish(factory.NewNamedTupleMember(rest, name, optional, memberType), start),
                trivia).ConfigureAwait(false);
        }
        SyntaxNode type = await TypeCore().ConfigureAwait(false);
        if (rest is not null)
            return Finish(factory.NewRestTypeNode(type), start);
        return TupleElementType(type);
    }

    private SyntaxNode TupleElementType(SyntaxNode type)
    {
        if (type is JSDocVariadicTypeNode { Type: { } restElement } variadic)
        {
            var rest = factory.NewRestTypeNode(restElement);
            rest.Flags = variadic.Flags;
            rest.Pos = variadic.Pos;
            rest.End = variadic.End;
            restElement.Parent = rest;
            return rest;
        }
        if (type is JSDocNullableTypeNode { Type: { } element } nullable && nullable.Pos == element.Pos)
        {
            var optional = factory.NewOptionalTypeNode(element);
            optional.Flags = nullable.Flags;
            optional.Pos = nullable.Pos;
            optional.End = nullable.End;
            element.Parent = optional;
            return optional;
        }
        return type;
    }

    private bool IsMappedType()
    {
        int next = NextSignificantByte();
        if (next >= 0 && next is not (byte)'[' and not (byte)'+' and not (byte)'-' and not (byte)'r')
            return false;
        return Peek(static parser =>
        {
            parser.Next();
            if (parser.Token is K.PlusToken or K.MinusToken)
                parser.Next();
            parser.Take(K.ReadonlyKeyword);
            if (!parser.Take(K.OpenBracketToken) || !parser.IsIdentifier)
                return false;
            parser.Next();
            return parser.Token == K.InKeyword;
        });
    }

    private async ValueTask<SyntaxNode> MappedTypeCore()
    {
        await ParseStack;
        int start = Pos;
        Next();
        TokenNode? readOnly = null;
        if (Token is K.PlusToken or K.MinusToken)
        {
            readOnly = ParseToken();
            Expected(K.ReadonlyKeyword);
        }
        else
            readOnly = OptionalToken(K.ReadonlyKeyword);
        Expected(K.OpenBracketToken);
        int parameterStart = Pos;
        var name = Identifier();
        Expected(K.InKeyword);
        var parameter = Finish(
            factory.NewTypeParameterDeclaration(null, name, await TypeCore().ConfigureAwait(false), null, null),
            parameterStart);
        SyntaxNode? nameType = Take(K.AsKeyword) ? await TypeCore().ConfigureAwait(false) : null;
        Expected(K.CloseBracketToken);
        TokenNode? question = null;
        if (Token is K.PlusToken or K.MinusToken)
        {
            question = ParseToken();
            Expected(K.QuestionToken);
        }
        else
            question = OptionalToken(K.QuestionToken);
        SyntaxNode? type = await AnnotationCore().ConfigureAwait(false);
        Semicolon();
        NodeList members = await ListCore(
            this,
            K.CloseBraceToken,
            static parser => parser.TypeMemberCore(false),
            typeMembers: true).ConfigureAwait(false);
        Expected(K.CloseBraceToken);
        return Finish(factory.NewMappedTypeNode(readOnly, parameter, nameType, question, type, members), start);
    }

    private async ValueTask<SyntaxNode> ImportTypeCore(int start, bool query)
    {
        await ParseStack;
        sourceFlags |= NodeFlags.PossiblyContainsDynamicImport;
        Expected(K.ImportKeyword);
        Expected(K.OpenParenToken);
        SyntaxNode argument = await TypeCore().ConfigureAwait(false);
        ImportAttributesNode? attributes = null;
        if (Take(K.CommaToken))
        {
            Expected(K.OpenBraceToken);
            K token = Token;
            if (token == K.AssertKeyword)
                Error(Messages.Import_assertions_have_been_replaced_by_import_attributes_Use_with_instead_of_assert);
            if (token is K.WithKeyword or K.AssertKeyword)
                Next();
            else
                Error(Messages.X_0_expected, Utf8Literals.With);
            Expected(K.ColonToken);
            attributes = await ImportAttributesCore(token).ConfigureAwait(false);
            Take(K.CommaToken);
            Expected(K.CloseBraceToken);
        }
        Expected(K.CloseParenToken);
        SyntaxNode? qualifier = Take(K.DotToken) ? EntityName() : null;
        return Finish(
            factory.NewImportTypeNode(query, argument, attributes, qualifier, await TypeArgumentsCore().ConfigureAwait(false)),
            start);
    }
}
