using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Syntax;

public sealed partial class Parser
{
    private int classMemberBodyDepth;

    private ValueTask<SyntaxNode> ParseStatementCore()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return ParseStatementCoreYieldedAsync();
        TokenFlags trivia = scanner.Flags;
        bool parenthesized = Token == K.OpenParenToken;
        NodeFlags saved = context;
        var pending = ParseStatementWorkerCore();
        if (pending.IsCompletedSuccessfully)
        {
            try
            {
                var node = pending.Result;
                var document = WithJSDocCore(node, parenthesized && node is ExpressionStatementNode ? 0 : trivia);
                if (document.IsCompletedSuccessfully)
                {
                    var result = document.Result;
                    context = saved;
                    return ValueTask.FromResult(result);
                }
                return AwaitStatementDocumentAsync(document, saved);
            }
            catch
            {
                context = saved;
                throw;
            }
        }
        return AwaitStatementCoreAsync(pending, parenthesized, trivia, saved);
    }

    private async ValueTask<SyntaxNode> ParseStatementCoreYieldedAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await ParseStatementCore().ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> AwaitStatementDocumentAsync(ValueTask<SyntaxNode> pending, NodeFlags saved)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            context = saved;
        }
    }

    private async ValueTask<SyntaxNode> AwaitStatementCoreAsync(ValueTask<SyntaxNode> pending, bool parenthesized,
        TokenFlags trivia, NodeFlags saved)
    {
        try
        {
            var node = await pending.ConfigureAwait(false);
            return await WithJSDocCore(node, parenthesized && node is ExpressionStatementNode ? 0 : trivia).ConfigureAwait(false);
        }
        finally
        {
            context = saved;
        }
    }

    private ValueTask<T> WithJSDocCore<T>(T node, TokenFlags trivia)
        where T : SyntaxNode
    {
        if ((trivia & (TokenFlags.PrecedingJSDocComment | TokenFlags.PrecedingJSDocWithDeprecated)) == 0)
            return ValueTask.FromResult(node);
        return WithJSDocSlowAsync(node, trivia);
    }

    private async ValueTask<T> WithJSDocSlowAsync<T>(T node, TokenFlags trivia)
        where T : SyntaxNode
    {
        await ParseStack;
        if ((trivia & TokenFlags.PrecedingJSDocComment) != 0)
            node.Flags |= NodeFlags.HasJSDoc;
        if ((trivia & TokenFlags.PrecedingJSDocWithDeprecated) != 0)
            node.Flags |= NodeFlags.PossiblyContainsDeprecatedTag;
        if (speculationDepth == 0
            && (trivia & TokenFlags.PrecedingJSDocComment) != 0
            && (options.ScriptKind is ScriptKind.JS or ScriptKind.JSX || (trivia & TokenFlags.PrecedingJSDocWithSeeOrLink) != 0))
        {
            var reader = new DocumentationParser(source, options.ScriptKind, context, cancellation);
            JSDocNode[] comments = await reader.LeadingAsync(node.Pos, node.End, node.Kind).ConfigureAwait(false);
            documentation[node] = comments;
            foreach (JSDocNode comment in comments)
                comment.Parent = node;
            sourceFlags |= reader.SourceFlags;
            if (options.ScriptKind is ScriptKind.JS or ScriptKind.JSX)
            {
                documentationDiagnostics.AddRange(reader.Diagnostics);
                foreach (JSDocNode comment in comments)
                    ReparseUnhostedDocumentation(node, comment);
                if (comments.Length != 0)
                    ReparseDocumentation(node, comments[^1]);
            }
        }

        return node;
    }

    private void AmbientModifiers(NodeList? modifiers)
    {
        if (modifiers is null)
            return;
        int index = 0;
        while (index < modifiers.Count && modifiers[index].Kind != K.DeclareKeyword)
            index++;
        if (index == modifiers.Count)
            return;
        context |= NodeFlags.Ambient;
        for (int i = 0; i < modifiers.Count; i++)
            modifiers[i].Flags |= NodeFlags.Ambient;
    }

    private ValueTask<SyntaxNode> ParseStatementWorkerCore(NodeList? preparsedModifiers = null, int? originalStart = null)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return ParseStatementWorkerCoreYieldedAsync(preparsedModifiers, originalStart);
        if (preparsedModifiers is not null && Token is K.VarKeyword or K.ConstKeyword or K.LetKeyword)
        {
            int start = originalStart ?? Pos;
            AmbientModifiers(preparsedModifiers);
            var pending = VariableDeclarationsCore();
            if (!pending.IsCompletedSuccessfully)
                return FinishVariableStatementAsync(pending, preparsedModifiers, start);
            var declarations = pending.Result;
            Semicolon();
            return ValueTask.FromResult<SyntaxNode>(
                Finish(factory.NewVariableStatement(preparsedModifiers, declarations), start));
        }
        if (preparsedModifiers is null && Token == K.ExportKeyword)
            return ExportCore();
        return ParseStatementWorkerCoreSlow(preparsedModifiers, originalStart);
    }

    private async ValueTask<SyntaxNode> ParseStatementWorkerCoreYieldedAsync(NodeList? preparsedModifiers, int? originalStart)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await ParseStatementWorkerCore(preparsedModifiers, originalStart).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> FinishVariableStatementAsync(ValueTask<VariableDeclarationListNode> pending,
        NodeList modifiers, int start)
    {
        var declarations = await pending.ConfigureAwait(false);
        Semicolon();
        return Finish(factory.NewVariableStatement(modifiers, declarations), start);
    }

    private async ValueTask<SyntaxNode> ParseStatementWorkerCoreSlow(NodeList? preparsedModifiers = null, int? originalStart = null)
    {
        await ParseStack;
        int start = originalStart ?? Pos;
        if (preparsedModifiers is null)
        {
            switch (Token)
            {
                case K.SemicolonToken:
                    Next();
                    return Finish(factory.NewEmptyStatement(), start);
                case K.OpenBraceToken:
                    return await BlockCore().ConfigureAwait(false);
                case K.IfKeyword:
                    Next();
                    var test = await ParenthesizedConditionCore().ConfigureAwait(false);
                    var then = await ParseStatementCore().ConfigureAwait(false);
                    return Finish(
                        factory.NewIfStatement(test, then, Take(K.ElseKeyword) ? (await ParseStatementCore().ConfigureAwait(false)) : null),
                        start);
                case K.DoKeyword:
                    Next();
                    var body = await ParseStatementCore().ConfigureAwait(false);
                    Expected(K.WhileKeyword);
                    var condition = await ParenthesizedConditionCore().ConfigureAwait(false);
                    Take(K.SemicolonToken);
                    return Finish(factory.NewDoStatement(body, condition), start);
                case K.WhileKeyword:
                    Next();
                    return Finish(
                        factory.NewWhileStatement(
                            await ParenthesizedConditionCore().ConfigureAwait(false),
                            await ParseStatementCore().ConfigureAwait(false)),
                        start);
                case K.WithKeyword:
                    Next();
                    var withExpression = await ParenthesizedConditionCore().ConfigureAwait(false);
                    NodeFlags old = context;
                    context |= NodeFlags.InWithStatement;
                    var withBody = await ParseStatementCore().ConfigureAwait(false);
                    context = old;
                    return Finish(factory.NewWithStatement(withExpression, withBody), start);
                case K.ForKeyword:
                    return await ForCore().ConfigureAwait(false);
                case K.ReturnKeyword:
                    Next();
                    var value = IsSemicolon() ? null : (await ExpressionCore().ConfigureAwait(false));
                    Semicolon();
                    return Finish(factory.NewReturnStatement(value), start);
                case K.ThrowKeyword:
                    Next();
                    var thrown = LineBreak ? Finish(factory.NewIdentifier(Utf8String.Empty), Pos, Pos) : (await ExpressionCore().ConfigureAwait(false));
                    if (!TrySemicolon()) await MissingSemicolonAfterCore(thrown).ConfigureAwait(false);
                    return Finish(factory.NewThrowStatement(thrown), start);
                case K.BreakKeyword:
                case K.ContinueKeyword:
                    K jump = Token;
                    Next();
                    var label = !IsSemicolon() && IsIdentifier ? Identifier() : null;
                    Semicolon();
                    return jump == K.BreakKeyword
                        ? Finish(factory.NewBreakStatement(label), start)
                        : Finish(factory.NewContinueStatement(label), start);
                case K.DebuggerKeyword:
                    Next();
                    Semicolon();
                    return Finish(factory.NewDebuggerStatement(), start);
                case K.SwitchKeyword:
                    return await SwitchCore().ConfigureAwait(false);
                case K.TryKeyword:
                case K.CatchKeyword:
                case K.FinallyKeyword:
                    return await TryCore().ConfigureAwait(false);
                case K.ExportKeyword:
                    return await ExportCore().ConfigureAwait(false);
                case K.ImportKeyword:
                    if (!Peek(static parser => parser.Next() is K.OpenParenToken or K.DotToken or K.LessThanToken))
                        return await ImportCore(null, start).ConfigureAwait(false);
                    break;
            }
        }

        bool startsDeclaration = preparsedModifiers is not null || Token == K.AtToken || Peek(static parser => parser.StartsDeclaration());
        NodeList? modifiers = preparsedModifiers ?? (startsDeclaration ? await ModifiersCore().ConfigureAwait(false) : null);
        AmbientModifiers(modifiers);
        switch (Token)
        {
            case K.VarKeyword:
            case K.ConstKeyword:
            case K.LetKeyword when modifiers is not null || Peek(static parser =>
            {
                parser.Next();
                return parser.IsBindingIdentifier || parser.Token is K.OpenBraceToken or K.OpenBracketToken;
            }):
                var declarations = await VariableDeclarationsCore().ConfigureAwait(false);
                Semicolon();
                return Finish(factory.NewVariableStatement(modifiers, declarations), start);
            case K.UsingKeyword:
                if (modifiers is not null || IsUsingDeclaration())
                {
                    var usingDeclarations = await VariableDeclarationsCore().ConfigureAwait(false);
                    Semicolon();
                    return Finish(factory.NewVariableStatement(modifiers, usingDeclarations), start);
                }

                break;
            case K.AwaitKeyword:
                if (IsAwaitUsingDeclaration())
                {
                    var usingDeclarations = await VariableDeclarationsCore().ConfigureAwait(false);
                    Semicolon();
                    return Finish(factory.NewVariableStatement(modifiers, usingDeclarations), start);
                }

                break;
            case K.FunctionKeyword:
                return await FunctionCore(false, modifiers, start).ConfigureAwait(false);
            case K.ClassKeyword:
                return await ClassCore(false, modifiers, start).ConfigureAwait(false);
            case K.InterfaceKeyword:
                if (startsDeclaration)
                    return await InterfaceCore(modifiers, start).ConfigureAwait(false);
                break;
            case K.TypeKeyword:
                if (modifiers is not null || startsDeclaration)
                {
                    Next();
                    if (LineBreak) Error(Messages.Line_break_not_permitted_here);
                    var name = Identifier();
                    var parameters = await TypeParametersCore().ConfigureAwait(false);
                    Expected(K.EqualsToken);
                    SyntaxNode type;
                    if (Token == K.IntrinsicKeyword && !NextIs(K.DotToken))
                    {
                        int intrinsicStart = Pos;
                        Next();
                        type = Finish(factory.NewKeywordTypeNode(K.IntrinsicKeyword), intrinsicStart);
                    }
                    else
                        type = await TypeCore().ConfigureAwait(false);
                    Semicolon();
                    return Finish(factory.NewTypeAliasDeclaration(K.TypeAliasDeclaration, modifiers, name, parameters, type), start);
                }

                break;
            case K.EnumKeyword:
                Next();
                var enumName = Identifier();
                if (!Expected(K.OpenBraceToken))
                    return Finish(factory.NewEnumDeclaration(modifiers, enumName, new([], Pos, Pos, true)), start);
                var enumContext = context;
                context &= ~(NodeFlags.YieldContext | NodeFlags.AwaitContext);
                NodeList members;
                try
                {
                    members = (await DelimitedCore(
                        this,
                        K.CloseBraceToken,
                        static parser => parser.EnumMemberCore(),
                        startsElement: static parser => parser.Token is K.OpenBracketToken or K.StringLiteral
                            or K.NumericLiteral or K.BigIntLiteral || parser.Token >= K.Identifier,
                        elementExpected: Messages.Enum_member_expected).ConfigureAwait(false));
                }
                finally
                {
                    context = enumContext;
                }
                Expected(K.CloseBraceToken);
                return Finish(factory.NewEnumDeclaration(modifiers, enumName, members), start);
            case K.NamespaceKeyword:
            case K.ModuleKeyword:
            case K.GlobalKeyword:
                if (Peek(static parser =>
                {
                    bool globalModule = parser.Token == K.GlobalKeyword;
                    parser.Next();
                    return !parser.LineBreak && (parser.IsIdentifier || parser.Token == K.StringLiteral || globalModule && parser.Token == K.OpenBraceToken);
                }))
                    return await ModuleCore(modifiers, start).ConfigureAwait(false);
                break;
            case K.ImportKeyword:
                if (!Peek(static parser => parser.Next() is K.OpenParenToken or K.LessThanToken or K.DotToken))
                    return await ImportCore(modifiers, start).ConfigureAwait(false);
                break;
            case K.ExportKeyword when modifiers is not null:
                return await ExportCore(modifiers, start).ConfigureAwait(false);
        }

        if (modifiers is not null)
        {
            Error(Messages.Declaration_expected);
            return Finish(factory.NewMissingDeclaration(modifiers), start);
        }

        SyntaxNode expression = await ExpressionCore().ConfigureAwait(false);
        if (expression is IdentifierNode id && Take(K.ColonToken))
            return Finish(factory.NewLabeledStatement(id, await ParseStatementCore().ConfigureAwait(false)), start);
        if (!TrySemicolon()) await MissingSemicolonAfterCore(expression).ConfigureAwait(false);
        return Finish(factory.NewExpressionStatement(expression), start);
    }

    private bool IsUsingDeclaration(bool disallowOf = false) => Peek((Parser: this, DisallowOf: disallowOf), static state =>
    {
        var parser = state.Parser;
        parser.Next();
        if (parser.LineBreak)
            return false;
        if (state.DisallowOf && parser.Token == K.OfKeyword)
            return parser.Next() is K.EqualsToken or K.ColonToken or K.SemicolonToken;
        return parser.IsBindingIdentifier || parser.Token == K.OpenBraceToken;
    });

    private bool IsAwaitUsingDeclaration() => Peek(static parser => parser.Next() == K.UsingKeyword && parser.IsUsingDeclaration());

    private bool StartsDeclaration()
    {
        while (true)
        {
            switch (Token)
            {
                case K.VarKeyword or K.LetKeyword or K.ConstKeyword or K.FunctionKeyword or K.ClassKeyword or K.EnumKeyword:
                    return true;
                case K.InterfaceKeyword or K.TypeKeyword or K.DeferKeyword or K.SourceKeyword:
                    Next();
                    return IsIdentifier && !LineBreak;
                case K.ModuleKeyword or K.NamespaceKeyword:
                    Next();
                    return !LineBreak && (IsIdentifier || Token == K.StringLiteral);
                case K.AbstractKeyword or K.AccessorKeyword or K.AsyncKeyword or K.DeclareKeyword or K.PrivateKeyword
                    or K.ProtectedKeyword or K.PublicKeyword or K.ReadonlyKeyword:
                    K modifier = Token;
                    Next();
                    if (LineBreak)
                        return false;
                    if (modifier == K.DeclareKeyword && Token == K.TypeKeyword)
                        return true;
                    continue;
                case K.StaticKeyword:
                    Next();
                    continue;
                case K.ExportKeyword:
                    Next();
                    if (Token is K.EqualsToken or K.AsteriskToken or K.OpenBraceToken or K.DefaultKeyword or K.AsKeyword or K.AtToken)
                        return true;
                    if (Token == K.TypeKeyword)
                    {
                        Next();
                        return Token is K.AsteriskToken or K.OpenBraceToken || IsIdentifier && !LineBreak;
                    }
                    continue;
                case K.ImportKeyword:
                    Next();
                    return Token >= K.Identifier || Token is K.StringLiteral or K.AsteriskToken or K.OpenBraceToken;
                case K.GlobalKeyword:
                    Next();
                    return Token is K.OpenBraceToken or K.Identifier or K.ExportKeyword;
                case K.UsingKeyword:
                    Next();
                    return IsBindingIdentifier && !LineBreak;
                case K.AwaitKeyword:
                    Next();
                    return Token == K.UsingKeyword && !LineBreak;
                default:
                    return false;
            }
        }
    }

    private bool StartsStatement() => Token switch
    {
        K.AtToken or K.SemicolonToken or K.OpenBraceToken or K.VarKeyword or K.LetKeyword or K.UsingKeyword
            or K.FunctionKeyword or K.ClassKeyword or K.EnumKeyword or K.IfKeyword or K.DoKeyword or K.WhileKeyword
            or K.ForKeyword or K.ContinueKeyword or K.BreakKeyword or K.ReturnKeyword or K.WithKeyword or K.SwitchKeyword
            or K.ThrowKeyword or K.TryKeyword or K.DebuggerKeyword or K.CatchKeyword or K.FinallyKeyword
            or K.AsyncKeyword or K.DeclareKeyword or K.InterfaceKeyword or K.ModuleKeyword or K.NamespaceKeyword
            or K.TypeKeyword or K.GlobalKeyword or K.DeferKeyword or K.SourceKeyword => true,
        K.ImportKeyword => Peek(static parser => parser.StartsDeclaration()) || Peek(static parser => parser.Next() is K.OpenParenToken or K.LessThanToken or K.DotToken),
        K.ConstKeyword or K.ExportKeyword => Peek(static parser => parser.StartsDeclaration()),
        K.AccessorKeyword or K.PublicKeyword or K.PrivateKeyword or K.ProtectedKeyword or K.StaticKeyword or K.ReadonlyKeyword =>
            Peek(static parser => parser.StartsDeclaration()) || !Peek(static parser =>
            {
                parser.Next();
                return !parser.LineBreak && (parser.IsIdentifier || parser.Token is >= K.FirstKeyword and <= K.LastKeyword);
            }),
        _ => StartsExpression()
    };

    private bool IsSemicolon() => Token is K.SemicolonToken or K.CloseBraceToken or K.EndOfFile || LineBreak;

    private async ValueTask<SyntaxNode> ParenthesizedConditionCore()
    {
        await ParseStack;
        Expected(K.OpenParenToken);
        SyntaxNode expression = await ExpressionCore().ConfigureAwait(false);
        Expected(K.CloseParenToken);
        return expression;
    }

    private async ValueTask<BlockNode> BlockCore(bool ignoreMissingOpenBrace = false)
    {
        await ParseStack;
        int start = Pos;
        if (!Expected(K.OpenBraceToken) && !ignoreMissingOpenBrace)
            return Finish(factory.NewBlock(new NodeList([], Pos, Pos, true), false), start, start);
        bool multiline = LineBreak;
        statementDepth++;
        NodeList statements;
        try
        {
            statements = await ListCore(
                this,
                K.CloseBraceToken,
                static parser => parser.ParseStatementCore(),
                true,
                stop: static parser => parser.classMemberBodyDepth != 0
                    && parser.Token is K.PublicKeyword or K.PrivateKeyword or K.ProtectedKeyword
                    && parser.Peek(static inner =>
                    {
                        inner.Next();
                        return !inner.LineBreak && (inner.Token >= K.Identifier || inner.Token is K.PrivateIdentifier or K.OpenBracketToken);
                    })).ConfigureAwait(false);
        }
        finally
        {
            statementDepth--;
        }

        Expected(K.CloseBraceToken);
        return Finish(factory.NewBlock(statements, multiline), start);
    }

    private async ValueTask<BlockNode?> FunctionBodyCore(NodeFlags signatureFlags = 0, bool classMember = false, bool allowSemicolon = true)
    {
        await ParseStack;
        NodeFlags saved = context;
        context = context & ~(NodeFlags.YieldContext | NodeFlags.AwaitContext | NodeFlags.DecoratorContext) | signatureFlags;
        if (classMember)
            classMemberBodyDepth++;
        try
        {
            if (Token == K.OpenBraceToken || !allowSemicolon || !IsSemicolon())
                return await BlockCore().ConfigureAwait(false);
            Semicolon();
            return null;
        }
        finally
        {
            if (classMember)
                classMemberBodyDepth--;
            context = saved;
        }
    }

    private async ValueTask<SyntaxNode> ForCore()
    {
        await ParseStack;
        int start = Pos;
        Next();
        var awaitToken = OptionalToken(K.AwaitKeyword);
        Expected(K.OpenParenToken);
        NodeFlags old = context;
        context |= NodeFlags.DisallowInContext;
        bool variable = Token is K.VarKeyword or K.LetKeyword or K.ConstKeyword
            || Token == K.UsingKeyword && IsUsingDeclaration(true)
            || Token == K.AwaitKeyword && IsAwaitUsingDeclaration();
        SyntaxNode? initializer = Token == K.SemicolonToken
            ? null
            : variable ? (await VariableDeclarationsCore().ConfigureAwait(false)) : (await ExpressionCore().ConfigureAwait(false));
        context = old;
        if (Token is K.InKeyword or K.OfKeyword)
        {
            if (awaitToken is not null && Token == K.InKeyword)
                Error(Messages.X_0_expected, Utf8Literals.OfKeyword);
            K kind = Token == K.InKeyword ? K.ForInStatement : K.ForOfStatement;
            Next();
            var expression = await ExpressionCore(kind == K.ForOfStatement ? 2 : 0).ConfigureAwait(false);
            Expected(K.CloseParenToken);
            return Finish(
                factory.NewForInOrOfStatement(
                    kind,
                    awaitToken,
                    initializer,
                    expression,
                    await ParseStatementCore().ConfigureAwait(false)),
                start);
        }

        Expected(K.SemicolonToken);
        SyntaxNode? condition = Token == K.SemicolonToken ? null : (await ExpressionCore().ConfigureAwait(false));
        Expected(K.SemicolonToken);
        SyntaxNode? incrementor = Token == K.CloseParenToken ? null : (await ExpressionCore().ConfigureAwait(false));
        Expected(K.CloseParenToken);
        return Finish(
            factory.NewForStatement(initializer, condition, incrementor, await ParseStatementCore().ConfigureAwait(false)),
            start);
    }

    private async ValueTask<SyntaxNode> SwitchCore()
    {
        await ParseStack;
        int start = Pos;
        Next();
        SyntaxNode expression = await ParenthesizedConditionCore().ConfigureAwait(false);
        int blockStart = Pos;
        Expected(K.OpenBraceToken);
        int clausesStart = Pos;
        var clauses = RentNodeBuilder();
        try
        {
            while (Token is K.CaseKeyword or K.DefaultKeyword)
            {
                int clauseStart = Pos;
                var clauseTrivia = scanner.Flags;
                bool isCase = Token == K.CaseKeyword;
                Next();
                SyntaxNode? value = isCase ? (await ExpressionCore().ConfigureAwait(false)) : null;
                Expected(K.ColonToken);
                int statementsStart = Pos;
                var statements = RentNodeBuilder();
                try
                {
                    while (Token is not (K.CaseKeyword or K.DefaultKeyword or K.CloseBraceToken or K.EndOfFile))
                    {
                        int before = Pos;
                        statements.Add(await ParseStatementCore().ConfigureAwait(false));
                        if (Pos == before)
                            Next();
                    }
                    NodeList statementList = statements.ToNodeList(statementsStart, Pos);
                    SyntaxNode clause = isCase
                        ? factory.NewCaseClause(value!, statementList)
                        : factory.NewDefaultClause(statementList);
                    clauses.Add(await WithJSDocCore(
                        Finish(clause, clauseStart), clauseTrivia).ConfigureAwait(false));
                }
                finally
                {
                    ReturnNodeBuilder(statements);
                }
            }

            NodeList clauseList = clauses.ToNodeList(clausesStart, Pos);
            Expected(K.CloseBraceToken);
            return Finish(factory.NewSwitchStatement(expression, Finish(factory.NewCaseBlock(clauseList), blockStart)), start);
        }
        finally
        {
            ReturnNodeBuilder(clauses);
        }
    }

    private async ValueTask<SyntaxNode> TryCore()
    {
        await ParseStack;
        int start = Pos;
        Expected(K.TryKeyword);
        BlockNode block = await BlockCore().ConfigureAwait(false);
        CatchClauseNode? catchClause = null;
        BlockNode? finallyBlock = null;
        if (Token == K.CatchKeyword)
        {
            int catchStart = Pos;
            Next();
            VariableDeclarationNode? variable = null;
            if (Take(K.OpenParenToken))
            {
                variable = (await VariableDeclarationCore().ConfigureAwait(false));
                Expected(K.CloseParenToken);
            }

            catchClause = Finish(factory.NewCatchClause(variable, await BlockCore().ConfigureAwait(false)), catchStart);
        }

        if (catchClause is null || Token == K.FinallyKeyword)
        {
            if (!Take(K.FinallyKeyword))
                Error(Messages.X_catch_or_finally_expected);
            finallyBlock = (await BlockCore().ConfigureAwait(false));
        }
        return Finish(factory.NewTryStatement(block, catchClause, finallyBlock), start);
    }

    private ValueTask<VariableDeclarationListNode> VariableDeclarationsCore()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return VariableDeclarationsCoreYieldedAsync();
        variableDeclarationDepth++;
        try
        {
            var pending = VariableDeclarationsWorkerCore();
            if (pending.IsCompletedSuccessfully)
            {
                var result = pending.Result;
                variableDeclarationDepth--;
                return ValueTask.FromResult(result);
            }
            return FinishVariableDeclarationsCoreAsync(pending);
        }
        catch
        {
            variableDeclarationDepth--;
            throw;
        }
    }

    private async ValueTask<VariableDeclarationListNode> VariableDeclarationsCoreYieldedAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await VariableDeclarationsCore().ConfigureAwait(false);
    }

    private async ValueTask<VariableDeclarationListNode> FinishVariableDeclarationsCoreAsync(ValueTask<VariableDeclarationListNode> pending)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            variableDeclarationDepth--;
        }
    }

    private async ValueTask<VariableDeclarationListNode> VariableDeclarationsWorkerCore()
    {
        await ParseStack;
        int start = Pos;
        NodeFlags flags = Token switch
        {
            K.LetKeyword => NodeFlags.Let,
            K.ConstKeyword => NodeFlags.Const,
            K.UsingKeyword => NodeFlags.Using,
            K.AwaitKeyword => NodeFlags.AwaitUsing,
            _ => 0
        };
        if (Token == K.AwaitKeyword)
            Next();
        Next();
        int listStart = Pos;
        var declarations = RentNodeBuilder();
        bool emptyOf = Token == K.OfKeyword && Peek(static parser =>
        {
            parser.Next();
            return parser.IsIdentifier && parser.Next() == K.CloseParenToken;
        });
        if (!emptyOf && Token is not (K.EndOfFile or K.SemicolonToken or K.CloseParenToken or K.InKeyword)
            && (IsBindingIdentifier || Token is K.PrivateIdentifier or K.OpenBraceToken or K.OpenBracketToken))
            declarations.Add(await VariableDeclarationCore().ConfigureAwait(false));
        while (true)
        {
            if (declarations.Count == 0 && !emptyOf && !IsSemicolon()
                && Token is not (K.CloseParenToken or K.InKeyword or K.OfKeyword or K.EqualsGreaterThanToken or K.CloseBracketToken))
            {
                if (IsBindingIdentifier || Token is K.PrivateIdentifier or K.OpenBraceToken or K.OpenBracketToken)
                {
                    declarations.Add(await VariableDeclarationCore().ConfigureAwait(false));
                    continue;
                }
                if (Token >= K.FirstKeyword && Token <= K.LastKeyword)
                    Error(Messages.X_0_is_not_allowed_as_a_variable_declaration_name, TokenFacts.Text(Token));
                else Error(Messages.Variable_declaration_expected);
                if (StartsStatement()) break;
                Next(); continue;
            }
            if (Take(K.CommaToken))
            {
                if (!IsBindingIdentifier && Token is not (K.OpenBraceToken or K.OpenBracketToken))
                    break;
                declarations.Add(await VariableDeclarationCore().ConfigureAwait(false));
                continue;
            }

            if (!LineBreak && (IsIdentifier && Token is not (K.InKeyword or K.OfKeyword)
                || Token is K.PrivateIdentifier or K.OpenBraceToken or K.OpenBracketToken))
            {
                Error(Messages.X_0_expected, Utf8Literals.Comma);
                declarations.Add(await VariableDeclarationCore().ConfigureAwait(false));
                continue;
            }

            if (!IsSemicolon() && Token is not (K.InKeyword or K.OfKeyword or K.EqualsGreaterThanToken or K.CloseBracketToken))
            {
                if (declarations.Count != 0) Error(Messages.X_0_expected, Utf8Literals.Comma);
                if (!StartsStatement())
                {
                    Error(Messages.Variable_declaration_expected);
                    Next();
                    continue;
                }
            }

            break;
        }

        NodeFlags saved = context;
        context &= ~NodeFlags.DisallowInContext;
        var result = Finish(factory.NewVariableDeclarationList(declarations.ToNodeList(listStart, Pos), flags), start);
        context = saved;
        ReturnNodeBuilder(declarations);
        return result;
    }

    private ValueTask<VariableDeclarationNode> VariableDeclarationCore()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return VariableDeclarationCoreYieldedAsync();
        int start = Pos;
        TokenFlags trivia = scanner.Flags;
        var namePending = BindingNameCore();
        if (!namePending.IsCompletedSuccessfully)
            return VariableDeclarationAwaitNameAsync(start, trivia, namePending);
        SyntaxNode? exclamation = OptionalToken(K.ExclamationToken);
        var annotationPending = AnnotationCore();
        if (!annotationPending.IsCompletedSuccessfully)
            return VariableDeclarationAwaitAnnotationAsync(start, trivia, namePending.Result, exclamation, annotationPending);
        SyntaxNode? annotation = annotationPending.Result;
        var initializerPending = InitializerCore();
        if (!initializerPending.IsCompletedSuccessfully)
            return VariableDeclarationAwaitInitializerAsync(start, trivia, namePending.Result, exclamation, annotation, initializerPending);
        var node = Finish(
            factory.NewVariableDeclaration(namePending.Result, exclamation, annotation, initializerPending.Result), start);
        var doc = WithJSDocCore(node, trivia);
        return doc.IsCompletedSuccessfully ? ValueTask.FromResult(doc.Result) : AwaitVariableDeclarationDocAsync(doc);
    }

    private async ValueTask<VariableDeclarationNode> VariableDeclarationCoreYieldedAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await VariableDeclarationCore().ConfigureAwait(false);
    }

    private async ValueTask<VariableDeclarationNode> VariableDeclarationAwaitNameAsync(int start, TokenFlags trivia,
        ValueTask<SyntaxNode> namePending)
    {
        var name = await namePending.ConfigureAwait(false);
        var exclamation = OptionalToken(K.ExclamationToken);
        var annotation = await AnnotationCore().ConfigureAwait(false);
        var initializer = await InitializerCore().ConfigureAwait(false);
        return await WithJSDocCore(Finish(factory.NewVariableDeclaration(name, exclamation, annotation, initializer), start), trivia)
            .ConfigureAwait(false);
    }

    private async ValueTask<VariableDeclarationNode> VariableDeclarationAwaitAnnotationAsync(int start, TokenFlags trivia,
        SyntaxNode name, SyntaxNode? exclamation, ValueTask<SyntaxNode?> annotationPending)
    {
        var annotation = await annotationPending.ConfigureAwait(false);
        var initializer = await InitializerCore().ConfigureAwait(false);
        return await WithJSDocCore(Finish(factory.NewVariableDeclaration(name, exclamation, annotation, initializer), start), trivia)
            .ConfigureAwait(false);
    }

    private async ValueTask<VariableDeclarationNode> VariableDeclarationAwaitInitializerAsync(int start, TokenFlags trivia,
        SyntaxNode name, SyntaxNode? exclamation, SyntaxNode? annotation, ValueTask<SyntaxNode?> initializerPending)
    {
        var initializer = await initializerPending.ConfigureAwait(false);
        return await WithJSDocCore(Finish(factory.NewVariableDeclaration(name, exclamation, annotation, initializer), start), trivia)
            .ConfigureAwait(false);
    }

    private static async ValueTask<VariableDeclarationNode> AwaitVariableDeclarationDocAsync(ValueTask<VariableDeclarationNode> pending)
        => await pending.ConfigureAwait(false);

    private ValueTask<SyntaxNode> BindingNameCore(DiagnosticMessage? privateIdentifierDiagnostic = null)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return BindingNameCoreYieldedAsync(privateIdentifierDiagnostic);
        if (Token is not (K.OpenBraceToken or K.OpenBracketToken))
            return new ValueTask<SyntaxNode>(Identifier(binding: true, privateIdentifierDiagnostic: privateIdentifierDiagnostic));
        return BindingNameCoreSlow(privateIdentifierDiagnostic);
    }

    private async ValueTask<SyntaxNode> BindingNameCoreYieldedAsync(DiagnosticMessage? privateIdentifierDiagnostic)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await BindingNameCore(privateIdentifierDiagnostic).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> BindingNameCoreSlow(DiagnosticMessage? privateIdentifierDiagnostic = null)
    {
        await ParseStack;
        if (Token is not (K.OpenBraceToken or K.OpenBracketToken))
            return Identifier(binding: true, privateIdentifierDiagnostic: privateIdentifierDiagnostic);
        int start = Pos;
        bool objectPattern = Token == K.OpenBraceToken;
        K end = objectPattern ? K.CloseBraceToken : K.CloseBracketToken;
        Next();
        NodeFlags saved = context;
        context &= ~NodeFlags.DisallowInContext;
        NodeList elements = await DelimitedCore(
            (Parser: this, ObjectPattern: objectPattern),
            end,
            static state => state.Parser.BindingElementCore(state.ObjectPattern),
            startsElement: static state => state.ObjectPattern
                ? state.Parser.Token >= K.Identifier
                    || state.Parser.Token is K.OpenBracketToken or K.DotDotDotToken or K.StringLiteral or K.NumericLiteral or K.BigIntLiteral
                : state.Parser.Token is K.CommaToken or K.DotDotDotToken or K.OpenBraceToken or K.OpenBracketToken or K.PrivateIdentifier
                    || state.Parser.IsBindingIdentifier,
            elementExpected: objectPattern
                ? Messages.Property_destructuring_pattern_expected
                : Messages.Array_element_destructuring_pattern_expected).ConfigureAwait(false);
        context = saved;
        Expected(end);
        return Finish(factory.NewBindingPattern(objectPattern ? K.ObjectBindingPattern : K.ArrayBindingPattern, elements), start);
    }

    private async ValueTask<SyntaxNode> EnumMemberCore()
    {
        int memberStart = Pos;
        TokenFlags memberTrivia = scanner.Flags;
        return await WithJSDocCore(
            Finish(
                factory.NewEnumMember(
                    await NameCore().ConfigureAwait(false),
                    await InitializerCore().ConfigureAwait(false)),
                memberStart),
            memberTrivia).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> BindingElementCore(bool objectPattern)
    {
        int elementStart = Pos;
        if (!objectPattern && Token == K.CommaToken)
            return Finish(factory.NewBindingElement(null, null, null, null), elementStart, elementStart);
        var rest = OptionalToken(K.DotDotDotToken);
        SyntaxNode? property = null;
        SyntaxNode name;
        if (objectPattern)
        {
            bool binding = IsBindingIdentifier;
            name = (await NameCore().ConfigureAwait(false));
            if (!binding || Token == K.ColonToken)
            {
                Expected(K.ColonToken);
                property = name;
                name = (await BindingNameCore().ConfigureAwait(false));
            }
        }
        else
            name = (await BindingNameCore().ConfigureAwait(false));
        return Finish(factory.NewBindingElement(rest, property, name, await InitializerCore().ConfigureAwait(false)), elementStart);
    }

    private async ValueTask<SyntaxNode> FunctionCore(bool expression, NodeList? modifiers, int start)
    {
        await ParseStack;
        NodeFlags old = context;
        if (expression)
            context &= ~NodeFlags.DecoratorContext;
        Expected(K.FunctionKeyword);
        var star = OptionalToken(K.AsteriskToken);
        NodeFlags signatureFlags = (star is not null
            ? NodeFlags.YieldContext
            : 0) | (modifiers?.Any(m => m.Kind == K.AsyncKeyword) == true ? NodeFlags.AwaitContext : 0);
        NodeFlags nameContext = context;
        if (expression)
            context |= signatureFlags;
        IdentifierNode? name = IsBindingIdentifier
            ? Identifier(binding: true)
            : expression || modifiers?.Any(m => m.Kind == K.DefaultKeyword) == true ? null : Identifier();
        context = nameContext;
        var typeParameters = await TypeParametersCore().ConfigureAwait(false);
        if (!expression && modifiers?.Any(m => m.Kind == K.ExportKeyword) == true)
            context |= NodeFlags.AwaitContext;
        var parameters = await ParametersCore(signatureFlags).ConfigureAwait(false);
        var type = await ReturnAnnotationCore().ConfigureAwait(false);
        var body = await FunctionBodyCore(signatureFlags, allowSemicolon: !expression).ConfigureAwait(false);
        context = old;
        return expression
            ? Finish(factory.NewFunctionExpression(modifiers, star, name, typeParameters, parameters, type, null, body), start)
            : Finish(factory.NewFunctionDeclaration(modifiers, star, name, typeParameters, parameters, type, null, body), start);
    }

    private async ValueTask<SyntaxNode> ClassCore(bool expression, NodeList? modifiers, int start)
    {
        await ParseStack;
        Expected(K.ClassKeyword);
        var name = IsBindingIdentifier && !(Token == K.ImplementsKeyword && Peek(static parser => parser.Next() >= K.Identifier))
            ? Identifier(binding: true)
            : null;
        var parameters = await TypeParametersCore().ConfigureAwait(false);
        NodeFlags saved = context;
        if (statementDepth == 0 && modifiers?.Any(m => m.Kind == K.ExportKeyword) == true)
            context |= NodeFlags.AwaitContext;
        var heritage = await HeritageCore().ConfigureAwait(false);
        NodeList members;
        if (Expected(K.OpenBraceToken))
        {
            members = await ListCore(
                this,
                K.CloseBraceToken,
                static parser => parser.TypeMemberCore(true),
                stop: static parser => parser.ClassMemberBoundary()).ConfigureAwait(false);
            Expected(K.CloseBraceToken);
        }
        else
            members = new NodeList([], Pos, Pos, true);
        context = saved;
        return expression
            ? Finish(factory.NewClassExpression(modifiers, name, parameters, heritage, members), start)
            : Finish(factory.NewClassDeclaration(modifiers, name, parameters, heritage, members), start);
    }

    private bool ClassMemberBoundary()
    {
        while (Token is not (K.CloseBraceToken or K.EndOfFile) && !Peek(static parser => parser.StartsClassMember()))
        {
            if (StartsStatement())
                return true;
            Error(Messages.Unexpected_token_A_constructor_method_accessor_or_property_was_expected);
            Next();
        }
        return Token is K.CloseBraceToken or K.EndOfFile;
    }

    private bool StartsClassMember()
    {
        if (Token is K.AtToken or K.SemicolonToken)
            return true;
        K nameKind = K.Unknown;
        while (IsModifierKind(Token))
        {
            nameKind = Token;
            if (Token is K.PublicKeyword or K.PrivateKeyword or K.ProtectedKeyword or K.ReadonlyKeyword or K.StaticKeyword
                or K.OverrideKeyword or K.AccessorKeyword)
                return true;
            Next();
        }
        if (Token == K.AsteriskToken)
            return true;
        if (Token >= K.Identifier || Token is K.PrivateIdentifier or K.StringLiteral or K.NumericLiteral or K.BigIntLiteral)
        {
            nameKind = Token;
            Next();
        }
        if (Token == K.OpenBracketToken)
            return true;
        if (nameKind == K.Unknown)
            return false;
        if (nameKind is not (>= K.FirstKeyword and <= K.LastKeyword) || nameKind is K.GetKeyword or K.SetKeyword)
            return true;
        return Token is K.OpenParenToken or K.LessThanToken or K.ExclamationToken or K.ColonToken or K.EqualsToken or K.QuestionToken
            || IsSemicolon();
    }

    private async ValueTask<SyntaxNode> InterfaceCore(NodeList? modifiers, int start)
    {
        await ParseStack;
        Next();
        var name = Identifier();
        var parameters = await TypeParametersCore().ConfigureAwait(false);
        var heritage = await HeritageCore(true).ConfigureAwait(false);
        NodeList members;
        if (Expected(K.OpenBraceToken))
        {
            members = await ListCore(
                this,
                K.CloseBraceToken,
                static parser => parser.TypeMemberCore(false),
                typeMembers: true).ConfigureAwait(false);
            Expected(K.CloseBraceToken);
        }
        else members = new([], Pos, Pos, true);
        return Finish(factory.NewInterfaceDeclaration(modifiers, name, parameters, heritage, members), start);
    }

    private async ValueTask<NodeList?> HeritageCore(bool isInterface = false)
    {
        await ParseStack;
        int start = Pos;
        var clauses = RentNodeBuilder();
        try
        {
            while (Token is K.ExtendsKeyword or K.ImplementsKeyword)
            {
                int clauseStart = Pos;
                K keyword = Token;
                Next();
                int typesStart = Pos;
                var types = RentNodeBuilder();
                try
                {
                    while (Token is not (K.ExtendsKeyword or K.ImplementsKeyword or K.EndOfFile) &&
                        (Token != K.OpenBraceToken
                            || Peek(
                                () => Next() != K.CloseBraceToken
                                    || Next() is K.OpenBraceToken or K.CommaToken or K.ExtendsKeyword or K.ImplementsKeyword)))
                    {
                        if (!StartsHeritageExpression())
                        {
                            Error(Messages.Expression_expected);
                            if (!reparsingTopLevelAwait && StartsStatement())
                                break;
                            Next();
                            continue;
                        }
                        types.Add(
                            await HeritageTypeCore(
                                isInterface && keyword == K.ExtendsKeyword
                                    || !isInterface && keyword == K.ImplementsKeyword).ConfigureAwait(false));
                        if (!Take(K.CommaToken))
                        {
                            if (Token is K.OpenBraceToken or K.CloseBraceToken or K.ExtendsKeyword or K.ImplementsKeyword or K.EndOfFile)
                                break;
                            Error(Messages.X_0_expected, Utf8Literals.Comma);
                        }
                    }
                    NodeList typeList = types.ToNodeList(typesStart, Pos);
                    clauses.Add(Finish(factory.NewHeritageClause(keyword, typeList), clauseStart));
                }
                finally
                {
                    ReturnNodeBuilder(types);
                }
            }

            if (clauses.Count == 0)
                return null;
            return clauses.ToNodeList(start, Pos);
        }
        finally
        {
            ReturnNodeBuilder(clauses);
        }
    }

    private bool StartsHeritageExpression() => IsIdentifier || Token is K.ThisKeyword or K.SuperKeyword or K.NullKeyword
        or K.TrueKeyword or K.FalseKeyword or K.NumericLiteral or K.BigIntLiteral or K.StringLiteral
        or K.NoSubstitutionTemplateLiteral or K.TemplateHead or K.OpenParenToken or K.OpenBracketToken or K.OpenBraceToken
        or K.FunctionKeyword or K.ClassKeyword or K.NewKeyword or K.SlashToken or K.SlashEqualsToken
        || Token == K.ImportKeyword && Peek(static parser => parser.Next() is K.OpenParenToken or K.LessThanToken or K.DotToken);

    private ValueTask<SyntaxNode> TypeMemberCore(bool inClass)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return TypeMemberCoreYieldedAsync(inClass);
        TokenFlags trivia = scanner.Flags;
        if (!inClass && (trivia & (TokenFlags.PrecedingJSDocComment | TokenFlags.PrecedingJSDocWithDeprecated)) == 0
            && Token == K.Identifier && NextSignificantByte() == (byte)':')
        {
            NodeFlags saved = context;
            var state = SaveState();
            int start = Pos;
            SyntaxNode name = Identifier();
            if (Token == K.ColonToken)
            {
                Next();
                if (TryKeywordTypeCore(out var type))
                {
                    if (Token is K.SemicolonToken or K.CommaToken or K.CloseBraceToken or K.EndOfFile || LineBreak)
                    {
                        if (Token is K.SemicolonToken or K.CommaToken)
                            Next();
                        var member = Finish(factory.NewPropertySignatureDeclaration(null, name, null, type, null), start);
                        context = saved;
                        return new ValueTask<SyntaxNode>(member);
                    }
                }
            }
            RestoreState(state);
        }
        return TypeMemberCoreSlow(inClass);
    }

    private async ValueTask<SyntaxNode> TypeMemberCoreYieldedAsync(bool inClass)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await TypeMemberCore(inClass).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> TypeMemberCoreSlow(bool inClass)
    {
        await ParseStack;
        NodeFlags saved = context;
        TokenFlags trivia = scanner.Flags;
        try
        {
            return await WithJSDocCore(await TypeMemberWorkerCore(inClass).ConfigureAwait(false), trivia).ConfigureAwait(false);
        }
        finally
        {
            context = saved;
        }
    }

    private bool ScanTypeMemberStart()
    {
        if (Token is K.OpenParenToken or K.LessThanToken or K.GetKeyword or K.SetKeyword)
            return true;
        bool identifier = false;
        while (IsModifierKind(Token))
        {
            identifier = true;
            Next();
        }
        if (Token == K.OpenBracketToken)
            return true;
        if (IsIdentifier || Token is >= K.FirstKeyword and <= K.LastKeyword
            or K.PrivateIdentifier or K.StringLiteral or K.NumericLiteral or K.BigIntLiteral)
        {
            identifier = true;
            Next();
        }
        return identifier && (Token is K.OpenParenToken or K.LessThanToken or K.QuestionToken or K.ColonToken or K.CommaToken
            || IsSemicolon());
    }

    private async ValueTask<SyntaxNode> TypeMemberWorkerCore(bool inClass)
    {
        await ParseStack;
        int start = Pos;
        if (Take(K.SemicolonToken))
            return Finish(factory.NewSemicolonClassElement(), start);
        var modifiers = await ModifiersCore(inClass, inClass).ConfigureAwait(false);
        if (inClass && Token == K.StaticKeyword && NextIs(K.OpenBraceToken))
        {
            Next();
            NodeFlags saved = context;
            context = context & ~NodeFlags.YieldContext | NodeFlags.AwaitContext;
            var body = await BlockCore().ConfigureAwait(false);
            context = saved;
            return Finish(factory.NewClassStaticBlockDeclaration(modifiers, body), start);
        }

        if (!inClass && Token is K.OpenParenToken or K.LessThanToken)
        {
            var types = await TypeParametersCore().ConfigureAwait(false);
            var parameters = await ParametersCore().ConfigureAwait(false);
            var type = await ReturnAnnotationCore(true).ConfigureAwait(false);
            MemberSemicolon();
            return Finish(factory.NewCallSignatureDeclaration(types, parameters, type), start);
        }

        if (!inClass && Token == K.NewKeyword && Peek(static parser => parser.Next() is K.OpenParenToken or K.LessThanToken))
        {
            Next();
            var types = await TypeParametersCore().ConfigureAwait(false);
            var parameters = await ParametersCore().ConfigureAwait(false);
            var type = await ReturnAnnotationCore(true).ConfigureAwait(false);
            MemberSemicolon();
            return Finish(factory.NewConstructSignatureDeclaration(types, parameters, type), start);
        }

        if (IsIndexSignature())
            return await IndexSignatureCore(modifiers, start).ConfigureAwait(false);

        K accessor = K.Unknown;
        if (Token is K.GetKeyword or K.SetKeyword && Peek(static parser =>
        {
            parser.Next();
            return parser.Token is K.Identifier or K.PrivateIdentifier or K.StringLiteral or K.NumericLiteral or K.BigIntLiteral
                or K.OpenBracketToken or >= K.FirstKeyword and <= K.LastKeyword;
        }))
        {
            accessor = Token;
            Next();
        }

        var star = OptionalToken(K.AsteriskToken);
        bool constructor = inClass
            && star is null
            && accessor == K.Unknown
            && (Token == K.ConstructorKeyword || Token == K.StringLiteral && scanner.Value == Utf8Literals.Constructor && NextIs(K.OpenParenToken));
        if (accessor == K.Unknown && !constructor)
            AmbientModifiers(modifiers);
        SyntaxNode memberName = await NameCore().ConfigureAwait(false);
        var postfix = Token is K.QuestionToken or K.ExclamationToken ? ParseToken() : null;
        if (Token is K.OpenParenToken or K.LessThanToken || accessor != K.Unknown || constructor || star is not null)
        {
            NodeFlags signatureFlags = (accessor == K.Unknown && star is not null
                ? NodeFlags.YieldContext
                : 0) | (accessor == K.Unknown && modifiers?.Any(m => m.Kind == K.AsyncKeyword) == true ? NodeFlags.AwaitContext : 0);
            var types = await TypeParametersCore().ConfigureAwait(false);
            var parameters = await ParametersCore(signatureFlags).ConfigureAwait(false);
            var type = await ReturnAnnotationCore(!inClass && accessor == K.Unknown).ConfigureAwait(false);
            BlockNode? body = inClass || accessor != K.Unknown && Token == K.OpenBraceToken
                ? (await FunctionBodyCore(signatureFlags, inClass).ConfigureAwait(false))
                : null;
            if (!inClass && body is null)
                MemberSemicolon();
            if (accessor == K.GetKeyword)
                return Finish(factory.NewGetAccessorDeclaration(modifiers, memberName, types, parameters, type, null, body), start);
            if (accessor == K.SetKeyword)
                return Finish(factory.NewSetAccessorDeclaration(modifiers, memberName, types, parameters, type, null, body), start);
            if (constructor)
                return Finish(factory.NewConstructorDeclaration(modifiers, types, parameters, type, null, body), start);
            return inClass
                ? Finish(factory.NewMethodDeclaration(modifiers, star, memberName, postfix, types, parameters, type, null, body), start)
                : Finish(factory.NewMethodSignatureDeclaration(modifiers, memberName, postfix, types, parameters, type), start);
        }

        var propertyType = await AnnotationCore().ConfigureAwait(false);
        NodeFlags savedPropertyContext = context;
        context &= ~(NodeFlags.AwaitContext | NodeFlags.YieldContext | NodeFlags.DisallowInContext);
        var initializer = await InitializerCore().ConfigureAwait(false);
        context = savedPropertyContext;
        if (inClass) await PropertySemicolonCore(memberName, propertyType, initializer).ConfigureAwait(false);
        else MemberSemicolon();
        return inClass
            ? Finish(factory.NewPropertyDeclaration(modifiers, memberName, postfix, propertyType, initializer), start)
            : Finish(factory.NewPropertySignatureDeclaration(modifiers, memberName, postfix, propertyType, initializer), start);
    }

    private void MemberSemicolon()
    {
        if (!Take(K.CommaToken))
            Semicolon();
    }

    private async ValueTask<SyntaxNode> ModuleCore(NodeList? modifiers, int start)
    {
        await ParseStack;
        K keyword = Token;
        int nameStart = Pos;
        Next();
        SyntaxNode name = keyword == K.GlobalKeyword
            ? Finish(factory.NewIdentifier(Utf8Literals.Global), nameStart, Pos)
            : (await NameCore().ConfigureAwait(false));
        return await ModuleRestCore(modifiers, start, keyword, name).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> ModuleRestCore(NodeList? modifiers, int start, K keyword, SyntaxNode name)
    {
        await ParseStack;
        TypeLiteralNode? attributes = name is StringLiteralNode && Take(K.WithKeyword)
            ? (TypeLiteralNode)(await TypeCore().ConfigureAwait(false))
            : null;
        SyntaxNode? body;
        if (Take(K.DotToken))
        {
            int nested = Pos;
            var implicitExport = factory.NewToken(K.ExportKeyword);
            implicitExport.Pos = implicitExport.End = nested;
            implicitExport.Flags = NodeFlags.Reparsed;
            body = (await ModuleRestCore(new([implicitExport], nested, nested), nested, keyword, Identifier(true)).ConfigureAwait(false));
        }
        else if (Token == K.OpenBraceToken || keyword != K.GlobalKeyword && name is not StringLiteralNode)
        {
            int blockStart = Pos;
            NodeList statements;
            if (Expected(K.OpenBraceToken))
            {
                statementDepth++;
                try { statements = await ListCore(this, K.CloseBraceToken,
                        static parser => parser.ParseStatementCore(), true).ConfigureAwait(false); }
                finally { statementDepth--; }
                Expected(K.CloseBraceToken);
            }
            else statements = new([], Pos, Pos, true);
            body = Finish(factory.NewModuleBlock(statements), blockStart);
        }
        else
        {
            Semicolon();
            body = null;
        }

        return Finish(factory.NewModuleDeclaration(modifiers, keyword, name, attributes, body), start);
    }

    private async ValueTask<SyntaxNode> ImportCore(NodeList? modifiers, int start)
    {
        await ParseStack;
        Expected(K.ImportKeyword);
        bool savedPossibleAwait = possibleTopLevelAwait;
        int clauseStart = Pos;
        IdentifierNode? name = IsBindingIdentifier ? Identifier(binding: true) : null;
        K phase = K.Unknown;
        if (name?.Text == Utf8Literals.Type
            && (Token != K.FromKeyword || IsIdentifier && Peek(static parser => parser.Next() is K.FromKeyword or K.EqualsToken))
            && (IsIdentifier || Token is K.AsteriskToken or K.OpenBraceToken))
        {
            phase = K.TypeKeyword;
            name = IsIdentifier ? Identifier() : null;
        }
        else if (name is not null && phase == K.Unknown
            && (name.Text == Utf8Literals.Defer || name.Text.Span.SequenceEqual("source"u8))
            && (Token == K.FromKeyword ? !NextIs(K.StringLiteral) : Token is not (K.CommaToken or K.EqualsToken)))
        {
            phase = name.Text == Utf8Literals.Defer ? K.DeferKeyword : K.SourceKeyword;
            name = IsIdentifier ? Identifier() : null;
        }

        if (name is not null && Token is not (K.CommaToken or K.FromKeyword) && phase is not (K.DeferKeyword or K.SourceKeyword))
        {
            Expected(K.EqualsToken);
            SyntaxNode reference;
            if (Token == K.RequireKeyword && NextIs(K.OpenParenToken))
            {
                int referenceStart = Pos;
                Next();
                Expected(K.OpenParenToken);
                var expr = Token == K.StringLiteral ? Literal() : await ExpressionCore().ConfigureAwait(false);
                Expected(K.CloseParenToken);
                reference = Finish(factory.NewExternalModuleReference(expr), referenceStart);
            }
            else
                reference = EntityName(allowReserved: false);
            Semicolon();
            possibleTopLevelAwait = savedPossibleAwait;
            return Finish(factory.NewImportEqualsDeclaration(modifiers, phase == K.TypeKeyword, name, reference), start);
        }

        ImportClauseNode? clause = null;
        if (name is not null || Token is K.AsteriskToken or K.OpenBraceToken)
        {
            SyntaxNode? bindings = null;
            if (name is null || Take(K.CommaToken))
            {
                int bindingsStart = Pos;
                if (Take(K.AsteriskToken))
                {
                    Expected(K.AsKeyword);
                    bindings = Finish(factory.NewNamespaceImport(Identifier()), bindingsStart);
                }
                else
                {
                    bool opened = Expected(K.OpenBraceToken);
                    var elements = opened
                        ? await DelimitedCore(
                            this,
                            K.CloseBraceToken,
                            static parser => parser.ImportExportSpecifierCore(false),
                            stop: static parser => parser.Token == K.FromKeyword && parser.NextIs(K.StringLiteral),
                            startsElement: static parser => parser.Token >= K.Identifier || parser.Token == K.StringLiteral,
                            elementExpected: Messages.Identifier_expected).ConfigureAwait(false)
                        : new NodeList([], Pos, Pos, true);
                    if (opened)
                        Expected(K.CloseBraceToken);
                    bindings = Finish(factory.NewNamedImports(elements), bindingsStart);
                }
            }

            clause = Finish(factory.NewImportClause(phase, name, bindings), clauseStart);
            Expected(K.FromKeyword);
        }
        else if (phase is K.DeferKeyword or K.SourceKeyword)
        {
            clause = Finish(factory.NewImportClause(phase, null, null), clauseStart);
        }

        possibleTopLevelAwait = savedPossibleAwait;
        SyntaxNode specifier = Token == K.StringLiteral ? Literal() : await ExpressionCore().ConfigureAwait(false);
        ImportAttributesNode? attributes = null;
        if (Token == K.WithKeyword || !LineBreak && Token == K.AssertKeyword)
        {
            K token = Token;
            int attributesStart = Pos;
            if (token == K.AssertKeyword)
                Error(Messages.Import_assertions_have_been_replaced_by_import_attributes_Use_with_instead_of_assert);
            Next();
            attributes = (await ImportAttributesCore(token, attributesStart).ConfigureAwait(false));
        }

        Semicolon();
        return Finish(factory.NewImportDeclaration(K.ImportDeclaration, modifiers, clause, specifier, attributes), start);
    }

    private async ValueTask<SyntaxNode> ImportExportSpecifierCore(bool export)
    {
        await ParseStack;
        int start = Pos;
        TokenFlags trivia = scanner.Flags;
        bool typeOnly = false, canParseAs = true;
        SyntaxNode ModuleName(out bool valid, out int tokenStart)
        {
            tokenStart = scanner.TokenStart;
            valid = export || Token == K.StringLiteral || IsBindingIdentifier;
            return Token == K.StringLiteral ? Literal() : Identifier(true);
        }
        bool CanModuleName() => Token == K.Identifier || Token is >= K.FirstKeyword and <= K.LastKeyword || Token == K.StringLiteral;
        SyntaxNode? property = null;
        SyntaxNode name = ModuleName(out bool nameOk, out int nameStart);
        if (name is IdentifierNode { Text.Span: var matchedText } && matchedText.SequenceEqual("type"u8))
        {
            if (Token == K.AsKeyword)
            {
                int firstAsStart = scanner.TokenStart;
                SyntaxNode firstAs = Identifier(true);
                if (Token == K.AsKeyword)
                {
                    int secondAsStart = scanner.TokenStart;
                    SyntaxNode secondAs = Identifier(true);
                    if (CanModuleName())
                    {
                        typeOnly = true;
                        property = firstAs;
                        name = ModuleName(out nameOk, out nameStart);
                    }
                    else
                    {
                        property = name;
                        name = secondAs;
                        nameStart = secondAsStart;
                    }
                    canParseAs = false;
                }
                else if (CanModuleName())
                {
                    property = name;
                    name = ModuleName(out nameOk, out nameStart);
                    canParseAs = false;
                }
                else
                {
                    typeOnly = true;
                    name = firstAs;
                    nameStart = firstAsStart;
                }
            }
            else if (CanModuleName())
            {
                typeOnly = true;
                name = ModuleName(out nameOk, out nameStart);
            }
        }
        if (canParseAs && Take(K.AsKeyword))
        {
            property = name;
            name = ModuleName(out nameOk, out nameStart);
        }
        if (!nameOk)
            ErrorAt(Messages.Identifier_expected, nameStart, name.End - nameStart);
        if (!export && name is not IdentifierNode)
        {
            ErrorAt(Messages.Identifier_expected, nameStart, name.End - nameStart);
            name = Finish(factory.NewIdentifier(Utf8String.Empty), name.Pos, name.End);
        }
        return export
            ? await WithJSDocCore(Finish(factory.NewExportSpecifier(typeOnly, property, name), start), trivia).ConfigureAwait(false)
            : Finish(factory.NewImportSpecifier(typeOnly, property, (IdentifierNode)name), start);
    }

    private async ValueTask<ImportAttributesNode> ImportAttributesCore(K token, int? originalStart = null)
    {
        await ParseStack;
        int start = originalStart ?? Pos;
        if (!Expected(K.OpenBraceToken))
            return Finish(factory.NewImportAttributes(token, new NodeList([], Pos, Pos), false), start);
        bool multiline = LineBreak;
        var attributes = await DelimitedCore(
            this,
            K.CloseBraceToken,
            static parser => parser.ImportAttributeCore(),
            startsElement: static parser => parser.Token >= K.Identifier || parser.Token == K.StringLiteral,
            elementExpected: Messages.Identifier_or_string_literal_expected).ConfigureAwait(false);
        Expected(K.CloseBraceToken);
        return Finish(factory.NewImportAttributes(token, attributes, multiline), start);
    }

    private async ValueTask<SyntaxNode> ImportAttributeCore()
    {
        int at = Pos;
        SyntaxNode? name = Token == K.StringLiteral ? Literal()
            : Token >= K.Identifier ? Identifier(true) : null;
        if (name is not null)
            Expected(K.ColonToken);
        else
            Error(Messages.Identifier_or_string_literal_expected);
        return Finish(factory.NewImportAttribute(name, await ExpressionCore(2).ConfigureAwait(false)), at);
    }

    private ValueTask<SyntaxNode> ExportCore(NodeList? leadingModifiers = null, int? originalStart = null)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return ExportCoreYieldedAsync(leadingModifiers, originalStart);
        int start = originalStart ?? Pos;
        int exportStart = Pos;
        Expected(K.ExportKeyword);
        int exportEnd = Pos;
        if (Token is not (K.AsKeyword or K.EqualsToken or K.DefaultKeyword or K.TypeKeyword or K.OpenBraceToken or K.AsteriskToken))
            return DeclarationWithExportCore(leadingModifiers, start, exportStart, exportEnd);
        return ExportCoreSlow(leadingModifiers, start, exportStart, exportEnd);
    }

    private async ValueTask<SyntaxNode> ExportCoreYieldedAsync(NodeList? leadingModifiers, int? originalStart)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await ExportCore(leadingModifiers, originalStart).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> ExportCoreSlow(NodeList? leadingModifiers, int start, int exportStart, int exportEnd)
    {
        if (Take(K.AsKeyword))
        {
            Expected(K.NamespaceKeyword);
            var name = Identifier();
            Semicolon();
            return Finish(factory.NewNamespaceExportDeclaration(leadingModifiers, name), start);
        }

        if (Token == K.EqualsToken)
        {
            NodeFlags saved = context;
            context |= NodeFlags.AwaitContext;
            Next();
            var value = await ExpressionCore(2).ConfigureAwait(false);
            Semicolon();
            context = saved;
            return Finish(factory.NewExportAssignment(leadingModifiers, true, null, value), start);
        }

        if (Token == K.DefaultKeyword)
        {
            if (Peek(static parser =>
            {
                parser.Next();
                return parser.Token is K.FunctionKeyword or K.ClassKeyword or K.InterfaceKeyword or K.AtToken
                    || parser.Token == K.AbstractKeyword && parser.NextIs(K.ClassKeyword)
                    || parser.Token == K.AsyncKeyword && parser.Peek(static inner => inner.Next() == K.FunctionKeyword && !inner.LineBreak);
            }))
                return await DeclarationWithExportCore(leadingModifiers, start, exportStart, exportEnd).ConfigureAwait(false);

            Next();
            NodeFlags saved = context;
            context |= NodeFlags.AwaitContext;
            var expression = await ExpressionCore(2).ConfigureAwait(false);
            Semicolon();
            context = saved;
            return Finish(factory.NewExportAssignment(leadingModifiers, false, null, expression), start);
        }

        bool typeOnly = Token == K.TypeKeyword && Peek(static parser => parser.Next() is K.OpenBraceToken or K.AsteriskToken);
        if (typeOnly)
            Next();
        if (Token is K.OpenBraceToken or K.AsteriskToken)
        {
            NodeFlags saved = context;
            context |= NodeFlags.AwaitContext;
            SyntaxNode? clause = null;
            SyntaxNode? specifier = null;
            int clauseStart = Pos;
            if (Take(K.AsteriskToken))
            {
                if (Take(K.AsKeyword))
                    clause = Finish(factory.NewNamespaceExport(Token == K.StringLiteral ? Literal() : Identifier(true)), clauseStart);
                Expected(K.FromKeyword);
                specifier = Token == K.StringLiteral ? Literal() : await ExpressionCore().ConfigureAwait(false);
            }
            else
            {
                Next();
                NodeList elements = await DelimitedCore(
                    this,
                    K.CloseBraceToken,
                    static parser => parser.ImportExportSpecifierCore(true),
                    stop: static parser => parser.Token == K.FromKeyword && parser.NextIs(K.StringLiteral),
                    startsElement: static parser => parser.Token >= K.Identifier || parser.Token == K.StringLiteral,
                    elementExpected: Messages.Identifier_expected).ConfigureAwait(false);
                Expected(K.CloseBraceToken);
                clause = Finish(factory.NewNamedExports(elements), clauseStart);
                if (Token == K.FromKeyword || Token == K.StringLiteral && !LineBreak)
                {
                    Expected(K.FromKeyword);
                    specifier = Token == K.StringLiteral ? Literal() : await ExpressionCore().ConfigureAwait(false);
                }
            }
            ImportAttributesNode? attributes = null;
            if (specifier is not null && !LineBreak && Token is K.WithKeyword or K.AssertKeyword)
            {
                K token = Token;
                int attributesStart = Pos;
                if (token == K.AssertKeyword)
                    Error(Messages.Import_assertions_have_been_replaced_by_import_attributes_Use_with_instead_of_assert);
                Next();
                attributes = (await ImportAttributesCore(token, attributesStart).ConfigureAwait(false));
            }

            Semicolon();
            context = saved;
            return Finish(factory.NewExportDeclaration(leadingModifiers, typeOnly, clause, specifier, attributes), start);
        }

        return await DeclarationWithExportCore(leadingModifiers, start, exportStart, exportEnd).ConfigureAwait(false);
    }

    private ValueTask<SyntaxNode> DeclarationWithExportCore(NodeList? leadingModifiers, int start, int exportStart, int exportEnd)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return DeclarationWithExportCoreYieldedAsync(leadingModifiers, start, exportStart, exportEnd);
        // Continue through the same declaration parser with the export token already consumed.
        var exportToken = Finish(factory.NewToken(K.ExportKeyword), exportStart, exportEnd);
        var pending = ModifiersCore();
        if (!pending.IsCompletedSuccessfully)
            return ContinueDeclarationWithExportAsync(pending, exportToken, leadingModifiers, start);
        return ContinueDeclarationWithExport(exportToken, leadingModifiers, pending.Result, start);
    }

    private async ValueTask<SyntaxNode> DeclarationWithExportCoreYieldedAsync(NodeList? leadingModifiers, int start, int exportStart, int exportEnd)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await DeclarationWithExportCore(leadingModifiers, start, exportStart, exportEnd).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> ContinueDeclarationWithExportAsync(ValueTask<NodeList?> pending,
        SyntaxNode exportToken, NodeList? leadingModifiers, int start)
    {
        var trailingModifiers = await pending.ConfigureAwait(false);
        return await ContinueDeclarationWithExport(exportToken, leadingModifiers, trailingModifiers, start).ConfigureAwait(false);
    }

    private ValueTask<SyntaxNode> ContinueDeclarationWithExport(SyntaxNode exportToken, NodeList? leadingModifiers,
        NodeList? trailingModifiers, int start)
    {
        var nodes = new SyntaxNode[(leadingModifiers?.Count ?? 0) + 1 + (trailingModifiers?.Count ?? 0)];
        int index = 0;
        if (leadingModifiers is not null)
            foreach (var modifier in leadingModifiers)
                nodes[index++] = modifier;
        nodes[index++] = exportToken;
        if (trailingModifiers is not null)
            foreach (var modifier in trailingModifiers)
                nodes[index++] = modifier;
        return ParseStatementWorkerCore(new(nodes, start, Pos), start);
    }
}
