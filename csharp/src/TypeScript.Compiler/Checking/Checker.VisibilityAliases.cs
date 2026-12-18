using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed partial class Checker
{
    internal async ValueTask PrecalculateDeclarationEmitVisibilityAsync(SourceFileNode file, CancellationToken cancellation = default)
    {
        await VisibilityQueryAsync(file, async () =>
        {
            if (!visibilityFiles.Add(file))
                return false;
            (visibilityChanges!.Files ??= []).Add(file);
            // Only statement-level module exports can introduce a visibility alias (a top-level
            // CommonJS exports assignment, an export assignment, or a named export specifier inside
            // a top-level/namespace module block). The previous full descendant walk visited every
            // expression, type and identifier in the file just to find those few forms.
            var pending = new Stack<SyntaxNode>();
            void PushStatements(NodeList? statements)
            {
                if (statements is null) return;
                for (int i = statements.Count - 1; i >= 0; i--)
                    pending.Push(statements[i]);
            }
            PushStatements(file.Statements);
            while (pending.TryPop(out var node))
            {
                cancellation.ThrowIfCancellationRequested();
                BeforeVisibilityNode?.Invoke(node);
                switch (node)
                {
                    case ExpressionStatementNode
                    {
                        Expression: BinaryExpressionNode { Right: IdentifierNode identifier } binary
                    } when CommonJsVisibilityExport(binary):
                        BeforeVisibilityNode?.Invoke(binary);
                        BeforeVisibilityNode?.Invoke(identifier);
                        await MarkVisibilityAliasesAsync(identifier, cancellation);
                        break;
                    case ExportAssignmentNode { Expression: IdentifierNode identifier }:
                        BeforeVisibilityNode?.Invoke(identifier);
                        await MarkVisibilityAliasesAsync(identifier, cancellation);
                        break;
                    case ExportDeclarationNode { ExportClause: NamedExportsNode { Elements: { } elements } }:
                        for (int i = 0; i < elements.Count; i++)
                            if (elements[i] is ExportSpecifierNode export)
                            {
                                BeforeVisibilityNode?.Invoke(export);
                                if (export.PropertyName is { } propertyName) BeforeVisibilityNode?.Invoke(propertyName);
                                if (export.Name is { } name) BeforeVisibilityNode?.Invoke(name);
                                await MarkVisibilityAliasesAsync(export.PropertyName ?? export.Name!, cancellation);
                            }
                        break;
                    case ModuleDeclarationNode module:
                        if (module.Body is ModuleBlockNode block)
                            PushStatements(block.Statements);
                        else if (module.Body is ModuleDeclarationNode inner)
                            pending.Push(inner);
                        break;
                }
            }
            return true;
        }, cancellation);
    }

    private async ValueTask MarkVisibilityAliasesAsync(SyntaxNode node, CancellationToken cancellation)
    {
        Symbol? symbol = null;
        const SymbolFlags meaning = SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias;
        if (node is IdentifierNode identifier && (node.Parent is ExportAssignmentNode || CommonJsVisibilityExport(node.Parent)))
            symbol = program.Symbols.NameResolver(cancellation).Resolve(node, identifier.Text, meaning);
        else if (node.Parent is ExportSpecifierNode export)
            symbol = await program.AliasTargets.ExportSpecifierAsync(export, meaning, false, cancellation);
        var visited = new HashSet<Symbol>();
        while (symbol is not null && visited.Add(symbol))
        {
            cancellation.ThrowIfCancellationRequested();
            Symbol? next = null;
            foreach (var declaration in symbol.Declarations)
            {
                SetDeclarationVisible(declaration, true);
                if (declaration is ImportEqualsDeclarationNode { ModuleReference: not ExternalModuleReferenceNode } import)
                {
                    var first = import.ModuleReference!;
                    while (first is QualifiedNameNode qualified)
                        first = qualified.Left!;
                    next = program.Symbols.NameResolver(cancellation).Resolve(import, ((IdentifierNode)first).Text, meaning);
                }
            }
            symbol = next;
        }
    }

    private bool CommonJsVisibilityExport(SyntaxNode? node) => node is BinaryExpressionNode { OperatorToken.Kind: SyntaxKind.EqualsToken } binary
        && binary.Parent is ExpressionStatementNode { Parent: SourceFileNode file }
        && program.Symbols.Binding(file)?.CommonJSModuleIndicator is not null
        && (ModuleExportsAccess(binary.Left) || ExportsPropertyAssignment(binary.Left!));
}
