using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed partial class Checker
{
    private Type? disposableType;
    private Type? asyncDisposableType;

    private ValueTask CheckDisposableInitializerAsync(VariableDeclarationNode node, CancellationToken cancellation)
    {
        var kind = (node.Flags | (node.Parent?.Flags ?? 0)) & NodeFlags.BlockScoped;
        if (kind is not (NodeFlags.Using or NodeFlags.AwaitUsing) || node.Initializer is not { } initializer
            || node.Name is BindingPatternNode || node.Parent?.Parent?.Kind == SyntaxKind.ForInStatement)
            return default;
        return CheckDisposableInitializerSlowAsync(node, kind, initializer, cancellation);
    }

    private async ValueTask CheckDisposableInitializerSlowAsync(VariableDeclarationNode node, NodeFlags kind,
        SyntaxNode initializer, CancellationToken cancellation)
    {
        if (program.Symbols.Declaration(node)?.ValueDeclaration != node)
            return;
        if (kind == NodeFlags.AwaitUsing)
            asyncDisposableType ??= await program.Globals.GetAsync(Utf8Literals.AsyncDisposable, 0, true, cancellation);
        disposableType ??= await program.Globals.GetAsync(Utf8Literals.Disposable, 0, true, cancellation);
        if (disposableType == context.EmptyObjectType || kind == NodeFlags.AwaitUsing && asyncDisposableType == context.EmptyObjectType)
            return;
        var target = await Algebra.UnionAsync(kind == NodeFlags.AwaitUsing
            ? [asyncDisposableType!, disposableType, context.NullType, context.UndefinedType]
            : [disposableType, context.NullType, context.UndefinedType], cancellation: cancellation);
        var source = await Variables.WidenAsync(await CachedExpressionAsync(initializer, 0, cancellation), node, false, cancellation);
        if (kind == NodeFlags.Using)
        {
            // Go 检查 using 初始化器时把关系诊断捕获到局部列表，若初始化器可赋予以
            // [Symbol.asyncDispose] 方法的类型，则在诊断消息链末尾追加 await using 提示。
            asyncDisposableType ??= await program.Globals.GetAsync(Utf8Literals.AsyncDisposable, 0, true, cancellation);
            var diagnostics = new List<(SyntaxNode Node, Diagnostic Diagnostic)>();
            var previousOutput = relationDiagnosticOutput;
            relationDiagnosticOutput = diagnostics;
            try
            {
                await RelationDiagnostics.CheckAsync(source, target, RelationKind.Assignable, initializer, initializer,
                    DiagnosticCode.TheInitializerOfAUsingDeclarationMustBeEitherAnObjectWithASymbolDisposeMethodOrBeNullOrUndefined,
                    cancellation);
            }
            finally
            {
                relationDiagnosticOutput = previousOutput;
            }
            foreach (var (diagnosticNode, value) in diagnostics)
            {
                var diagnostic = value;
                if (asyncDisposableType != context.EmptyObjectType)
                {
                    var asyncTarget = await Algebra.UnionAsync(
                        [asyncDisposableType, context.NullType, context.UndefinedType], cancellation: cancellation);
                    if (await Relations.RelatedAsync(source, asyncTarget, RelationKind.Assignable, cancellation))
                        diagnostic = diagnostic with
                        {
                            MessageChain =
                            [
                                .. diagnostic.MessageChain,
                                CheckerDiagnostic.Create(null,
                                    Messages.This_initializer_has_a_Symbol_asyncDispose_method_Did_you_mean_to_use_await_using)
                            ]
                        };
                }
                Error(diagnosticNode, diagnostic);
            }
            return;
        }
        await RelationDiagnostics.CheckAsync(source, target, RelationKind.Assignable, initializer, initializer,
            DiagnosticCode.TheInitializerOfAnAwaitUsingDeclarationMustBeEitherAnObjectWithASymbolAsyncDisposeOrSymbolDisposeMethodOrBeNullOrUndefined,
            cancellation);
    }

    private ValueTask CheckVariableListAsync(VariableDeclarationListNode node, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var kind = node.Flags & NodeFlags.BlockScoped;
        bool grammar = SemanticSyntax.Source(node)?.ParseDiagnostics.Count == 0;
        bool usingDeclaration = kind is NodeFlags.Using or NodeFlags.AwaitUsing;
        bool awaitUsing = kind == NodeFlags.AwaitUsing;
        bool modifierError = node.Parent is VariableStatementNode statement && (DeclarationModifiers(statement)
            || grammar && usingDeclaration && statement.Modifiers?.Any(
                m => m.Kind is SyntaxKind.ExportKeyword or SyntaxKind.DefaultKeyword or SyntaxKind.DeclareKeyword) == true);
        bool invalid = modifierError;
        if (!modifierError)
        {
            DiagnosticCode code = DiagnosticCode.None;
            if (node.Declarations!.HasTrailingComma)
                code = DiagnosticCode.TrailingCommaNotAllowed;
            else if (node.Declarations.Count == 0)
                code = DiagnosticCode.VariableDeclarationListCannotBeEmpty;
            else if (usingDeclaration)
            {
                if (node.Parent?.Kind == SyntaxKind.ForInStatement)
                    code = awaitUsing
                        ? DiagnosticCode.TheLeftHandSideOfAForInStatementCannotBeAnAwaitUsingDeclaration
                        : DiagnosticCode.TheLeftHandSideOfAForInStatementCannotBeAUsingDeclaration;
                else if ((node.Flags & NodeFlags.Ambient) != 0)
                    code = awaitUsing
                        ? DiagnosticCode.XAwaitUsingDeclarationsAreNotAllowedInAmbientContexts
                        : DiagnosticCode.XUsingDeclarationsAreNotAllowedInAmbientContexts;
                else if (node.Parent is VariableStatementNode { Parent.Kind: SyntaxKind.CaseClause or SyntaxKind.DefaultClause })
                    code = awaitUsing
                        ? DiagnosticCode.XAwaitUsingDeclarationsAreNotAllowedInCaseOrDefaultClausesUnlessContainedWithinABlock
                        : DiagnosticCode.XUsingDeclarationsAreNotAllowedInCaseOrDefaultClausesUnlessContainedWithinABlock;
            }
            if (grammar && code != DiagnosticCode.None)
            {
                if (code == DiagnosticCode.TrailingCommaNotAllowed)
                    TrailingCommaError(node, node.Declarations!);
                else if (code == DiagnosticCode.VariableDeclarationListCannotBeEmpty)
                    ListError(node, node.Declarations!, code);
                else
                    Error(node, code);
                invalid = true;
            }
            else if (awaitUsing)
                invalid = AwaitUsingGrammar(node);
            if (!invalid && kind != 0 && node.Parent is VariableStatementNode variable)
            {
                if (!AllowsBlockScopedDeclaration(variable.Parent))
                    Error(
                        variable,
                        DiagnosticCode.X0DeclarationsCanOnlyBeDeclaredInsideABlock,
                        kind == NodeFlags.Let ? Utf8Literals.Let : kind == NodeFlags.Const ? Utf8Literals.Const
                        : kind == NodeFlags.Using ? Utf8Literals.Using : Utf8Literals.AwaitUsing);
            }
        }
        return usingDeclaration && TargetYear < int.MaxValue
            ? ExternalHelpersAsync(node, [Utf8Literals.AddDisposableResource, Utf8Literals.DisposeResources], cancellation)
            : default;
    }

    private static bool AllowsBlockScopedDeclaration(SyntaxNode? parent)
    {
        while (parent is LabeledStatementNode)
            parent = parent.Parent;
        return parent is not (IfStatementNode or DoStatementNode or WhileStatementNode or WithStatementNode or ForStatementNode
            or ForInOrOfStatementNode);
    }

    private bool AwaitUsingGrammar(VariableDeclarationListNode node)
    {
        var container = DeclarationOrder.Ancestor(node.Parent, n => n is IFunctionSignature or ClassStaticBlockDeclarationNode);
        if (container is ClassStaticBlockDeclarationNode)
        {
            Error(node, DiagnosticCode.XAwaitUsingStatementsCannotBeUsedInsideAClassStaticBlock);
            return true;
        }
        if ((node.Flags & NodeFlags.AwaitContext) == 0 && SemanticSyntax.Source(node)?.ParseDiagnostics.Count == 0)
        {
            if (MissingNamePrefixes.ThisContainer(node, true, false) is SourceFileNode)
                return TopLevelAwait(
                    node,
                    DiagnosticCode.XAwaitUsingStatementsAreOnlyAllowedAtTheTopLevelOfAFileWhenThatFileIsAModuleButThisFileHasNoImportsOrExportsConsiderAddingAnEmptyExportToMakeThisFileAModule,
                    DiagnosticCode.TopLevelAwaitUsingStatementsAreOnlyAllowedWhenTheModuleOptionIsSetToEs2022EsnextSystemNode16Node18Node20NodenextOrPreserveAndTheTargetOptionIsSetToEs2017OrHigher);
            ExpressionError(node, DiagnosticCode.XAwaitUsingStatementsAreOnlyAllowedWithinAsyncFunctionsAndAtTheTopLevelsOfModules);
            return true;
        }
        return false;
    }
}
