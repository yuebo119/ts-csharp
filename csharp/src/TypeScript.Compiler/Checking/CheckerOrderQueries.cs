using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

// Mirrors the Go harness checkorder=typesfirst queryNodes: every node of a file is
// queried in reverse traversal order so checker caches are populated in that order.
internal static class CheckerOrderQueries
{
    internal static async ValueTask QueryNodesAsync(Checker checker, SourceFileNode file, CancellationToken cancellation)
    {
        var nodes = new List<SyntaxNode>();
        void Visit(SyntaxNode node)
        {
            if ((node.Flags & NodeFlags.Reparsed) == 0)
                nodes.Add(node);
            for (int i = 0; i < node.ChildCount; i++)
                Visit(node.GetChild(i));
        }
        for (int i = 0; i < file.ChildCount; i++)
            Visit(file.GetChild(i));
        for (int n = nodes.Count - 1; n >= 0; n--)
        {
            cancellation.ThrowIfCancellationRequested();
            var node = nodes[n];
            if (!ReferenceSyntax.IsExpression(node) && node is not IdentifierNode && !IsDeclarationName(node))
                continue;
            if (node is not OmittedExpressionNode)
            {
                var type = await checker.GetTypeAtLocationAsync(node, cancellation).ConfigureAwait(false);
                await checker.GetTypeDisplayAsync(type, cancellation: cancellation).ConfigureAwait(false);
                if (IsExpressionKind(node))
                {
                    var contextual = await checker.GetContextualTypeAsync(node, 0, cancellation).ConfigureAwait(false);
                    if (contextual is not null)
                        await checker.GetTypeDisplayAsync(contextual, cancellation: cancellation).ConfigureAwait(false);
                }
            }
            if (await checker.GetSymbolAtLocationAsync(node, cancellation).ConfigureAwait(false) is { } symbol)
                await checker.GetSymbolDisplayNameAsync(symbol, null, SymbolFlags.All, cancellation).ConfigureAwait(false);
            if (IsCallLikeExpression(node))
            {
                var signature = await checker.GetResolvedSignatureAsync(node, cancellation).ConfigureAwait(false);
                await checker.GetSignatureDisplayAsync(signature, null, TypeFormatFlags.None, cancellation).ConfigureAwait(false);
            }
        }
    }

    private static bool IsDeclarationName(SyntaxNode node) =>
        node is not SourceFileNode and not BindingPatternNode
        && node.Parent is { IsDeclarationNode: true } parent
        && parent.DeclarationName == node;

    private static bool IsCallLikeExpression(SyntaxNode node) => node switch
    {
        JsxOpeningElementNode or JsxSelfClosingElementNode or JsxOpeningFragmentNode or CallExpressionNode or NewExpressionNode
            or TaggedTemplateExpressionNode or DecoratorNode => true,
        BinaryExpressionNode binary => binary.OperatorToken?.Kind == SyntaxKind.InstanceOfKeyword,
        _ => false
    };

    private static bool IsExpressionKind(SyntaxNode node)
    {
        while (node is PartiallyEmittedExpressionNode emitted && emitted.Expression is { } inner)
            node = inner;
        return node.Kind switch
        {
            SyntaxKind.ConditionalExpression or SyntaxKind.YieldExpression or SyntaxKind.ArrowFunction
                or SyntaxKind.BinaryExpression or SyntaxKind.SpreadElement or SyntaxKind.AsExpression
                or SyntaxKind.OmittedExpression or SyntaxKind.PartiallyEmittedExpression or SyntaxKind.SatisfiesExpression => true,
            SyntaxKind.PrefixUnaryExpression or SyntaxKind.PostfixUnaryExpression or SyntaxKind.DeleteExpression
                or SyntaxKind.TypeOfExpression or SyntaxKind.VoidExpression or SyntaxKind.AwaitExpression
                or SyntaxKind.TypeAssertionExpression => true,
            SyntaxKind.PropertyAccessExpression or SyntaxKind.ElementAccessExpression or SyntaxKind.NewExpression
                or SyntaxKind.CallExpression or SyntaxKind.JsxElement or SyntaxKind.JsxSelfClosingElement
                or SyntaxKind.JsxFragment or SyntaxKind.TaggedTemplateExpression or SyntaxKind.ArrayLiteralExpression
                or SyntaxKind.ParenthesizedExpression or SyntaxKind.ObjectLiteralExpression or SyntaxKind.ClassExpression
                or SyntaxKind.FunctionExpression or SyntaxKind.Identifier or SyntaxKind.PrivateIdentifier
                or SyntaxKind.RegularExpressionLiteral or SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral
                or SyntaxKind.StringLiteral or SyntaxKind.NoSubstitutionTemplateLiteral or SyntaxKind.TemplateExpression
                or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword or SyntaxKind.ThisKeyword or SyntaxKind.TrueKeyword
                or SyntaxKind.SuperKeyword or SyntaxKind.NonNullExpression or SyntaxKind.ExpressionWithTypeArguments
                or SyntaxKind.MetaProperty or SyntaxKind.ImportKeyword => true,
            _ => false
        };
    }
}
