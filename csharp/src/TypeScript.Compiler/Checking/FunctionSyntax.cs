using System.Buffers;
using System.Collections;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal static class FunctionSyntax
{
    internal static bool Contextual(SyntaxNode node) => node is FunctionExpressionNode or ArrowFunctionNode
        or MethodDeclarationNode { Parent: ObjectLiteralExpressionNode };

    private static bool IsReturnContainer(SyntaxNode node) => node.Kind is SyntaxKind.CaseBlock or SyntaxKind.Block
        or SyntaxKind.IfStatement or SyntaxKind.DoStatement or SyntaxKind.WhileStatement or SyntaxKind.ForStatement
        or SyntaxKind.ForInStatement or SyntaxKind.ForOfStatement or SyntaxKind.WithStatement or SyntaxKind.SwitchStatement
        or SyntaxKind.CaseClause or SyntaxKind.DefaultClause or SyntaxKind.LabeledStatement or SyntaxKind.TryStatement
        or SyntaxKind.CatchClause;

    internal static ReturnEnumerator Returns(SyntaxNode? body) => new(body);

    internal struct ReturnEnumerator : IDisposable, IEnumerable<ReturnStatementNode>
    {
        private SyntaxNode[]? stack;
        private int count;
        private ReturnStatementNode? current;

        internal ReturnEnumerator(SyntaxNode? body)
        {
            stack = null;
            count = 0;
            current = null;
            if (body is not null)
            {
                stack = ArrayPool<SyntaxNode>.Shared.Rent(16);
                stack[0] = body;
                count = 1;
            }
        }

        public ReturnStatementNode Current => current!;
        public ReturnEnumerator GetEnumerator() => this;

        IEnumerator<ReturnStatementNode> IEnumerable<ReturnStatementNode>.GetEnumerator()
        {
            var copy = this;
            if (copy.stack is not null)
            {
                var array = ArrayPool<SyntaxNode>.Shared.Rent(Math.Max(copy.count, 16));
                if (copy.count != 0)
                    Array.Copy(copy.stack, array, copy.count);
                copy.stack = array;
            }
            return new BoxedEnumerator(copy);
        }

        IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<ReturnStatementNode>)this).GetEnumerator();

        private sealed class BoxedEnumerator(ReturnEnumerator inner) : IEnumerator<ReturnStatementNode>
        {
            public ReturnStatementNode Current => inner.Current;
            object IEnumerator.Current => inner.Current;
            public bool MoveNext() => inner.MoveNext();
            public void Reset() => throw new NotSupportedException();
            public void Dispose() => inner.Dispose();
        }

        public bool MoveNext()
        {
            while (count > 0)
            {
                var node = stack![--count];
                stack[count] = null!;
                if (node is ReturnStatementNode statement)
                {
                    current = statement;
                    return true;
                }
                if (IsReturnContainer(node))
                {
                    int children = node.ChildCount;
                    EnsureCapacity(count + children);
                    for (int i = children - 1; i >= 0; i--)
                        stack![count++] = node.GetChild(i);
                }
            }
            current = null;
            return false;
        }

        private void EnsureCapacity(int size)
        {
            if (stack is null)
            {
                stack = ArrayPool<SyntaxNode>.Shared.Rent(Math.Max(size, 16));
                return;
            }
            if (size <= stack.Length)
                return;
            var grown = ArrayPool<SyntaxNode>.Shared.Rent(Math.Max(size, stack.Length * 2));
            Array.Copy(stack, grown, count);
            var old = stack;
            stack = grown;
            ArrayPool<SyntaxNode>.Shared.Return(old, clearArray: true);
        }

        public void Dispose()
        {
            if (stack is not null)
            {
                var old = stack;
                stack = null;
                ArrayPool<SyntaxNode>.Shared.Return(old, clearArray: true);
            }
        }
    }

    internal static bool SensitiveParameters(SyntaxNode node, CheckerSymbols? symbols = null) => node is IFunctionSignature { TypeParameters: null, Parameters: { } parameters }
        && (parameters.OfType<ParameterDeclarationNode>().Any(p => p.Type is null)
            || node is not ArrowFunctionNode
                && ((node.Flags | (symbols?.Binding(node)?.Get(node)?.Flags ?? 0)) & NodeFlags.ContainsThis) != 0
                && !(parameters.FirstOrDefault() is ParameterDeclarationNode { Name: IdentifierNode { Text.Span: var matchedText } } && matchedText.SequenceEqual("this"u8)));

    [ThreadStatic]
    private static Stack<SyntaxNode>? sensitivePending;

    internal static bool Sensitive(SyntaxNode node, CheckerSymbols? symbols = null)
    {
        var pending = sensitivePending ??= new Stack<SyntaxNode>();
        pending.Clear();
        try
        {
            pending.Push(node);
            return SensitiveCore(pending, symbols);
        }
        finally
        {
            pending.Clear();
        }
    }

    private static bool SensitiveCore(Stack<SyntaxNode> pending, CheckerSymbols? symbols)
    {
        while (pending.TryPop(out var current))
        {
            switch (current)
            {
                case FunctionExpressionNode or ArrowFunctionNode or MethodDeclarationNode or FunctionDeclarationNode:
                    if (SensitiveParameters(current, symbols))
                        return true;
                    if (current is IFunctionSignature { TypeParameters: null, Type: null } && SemanticSyntax.Body(current) is { } body)
                    {
                        if (IsReturnContainer(body))
                            pending.Push(body);
                        else
                            pending.Push(body);
                    }
                    if (SemanticSyntax.Generator(current) && SemanticSyntax.Body(current) is { } generatorBody)
                        foreach (var expression in Yields(generatorBody))
                            pending.Push(expression);
                    break;
                case ObjectLiteralExpressionNode literal:
                    foreach (var property in literal.Properties!)
                        pending.Push(property);
                    break;
                case ArrayLiteralExpressionNode array:
                    foreach (var element in array.Elements!)
                        pending.Push(element);
                    break;
                case ConditionalExpressionNode conditional:
                    pending.Push(conditional.WhenFalse!);
                    pending.Push(conditional.WhenTrue!);
                    break;
                case BinaryExpressionNode binary when binary.OperatorToken!.Kind is SyntaxKind.BarBarToken
                    or SyntaxKind.QuestionQuestionToken:
                    pending.Push(binary.Right!);
                    pending.Push(binary.Left!);
                    break;
                case PropertyAssignmentNode property:
                    pending.Push(property.Initializer!);
                    break;
                case ParenthesizedExpressionNode parentheses:
                    pending.Push(parentheses.Expression!);
                    break;
                case JsxAttributesNode attributes:
                    foreach (var property in attributes.Properties!)
                        pending.Push(property);
                    if (attributes.Parent is JsxOpeningElementNode && attributes.Parent.Parent is JsxElementNode jsx)
                        foreach (var child in jsx.Children!)
                            pending.Push(child);
                    break;
                case JsxAttributeNode { Initializer: { } initializer }:
                    pending.Push(initializer);
                    break;
                case JsxExpressionNode { Expression: { } expression }:
                    pending.Push(expression);
                    break;
                case YieldExpressionNode { Expression: { } expression }:
                    pending.Push(expression);
                    break;
                case ReturnStatementNode statement:
                    if (statement.Expression is { } returnExpression)
                        pending.Push(returnExpression);
                    break;
                case SyntaxNode container when IsReturnContainer(container):
                    for (int i = container.ChildCount - 1; i >= 0; i--)
                    {
                        var child = container.GetChild(i);
                        if (child is ReturnStatementNode || IsReturnContainer(child))
                            pending.Push(child);
                    }
                    break;
            }
        }
        return false;
    }

    internal static IEnumerable<YieldExpressionNode> Yields(SyntaxNode body)
    {
        var pending = new Stack<SyntaxNode>();
        pending.Push(body);
        while (pending.TryPop(out var node))
        {
            if (node is YieldExpressionNode expression)
                yield return expression;
            if (node.Kind is SyntaxKind.EnumDeclaration or SyntaxKind.InterfaceDeclaration or SyntaxKind.ModuleDeclaration
                or SyntaxKind.TypeAliasDeclaration
                || SemanticSyntax.TypeNode(node))
                continue;
            if (node is IFunctionSignature)
            {
                if (node is INamedNode { Name: ComputedPropertyNameNode { Expression: { } name } })
                    pending.Push(name);
                continue;
            }
            for (int i = node.ChildCount - 1; i >= 0; i--)
                pending.Push(node.GetChild(i));
        }
    }
}
