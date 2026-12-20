using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Syntax;

public sealed partial class Parser
{
    private void ValidateJson(SyntaxNode root)
    {
        void NodeError(SyntaxNode node, DiagnosticMessage message)
        {
            var trivia = new Scanner(source);
            trivia.ResetPosition(node.Pos);
            trivia.Scan();
            int start = node.Pos == node.End ? node.Pos : trivia.TokenStart;
            diagnostics.Add(new(message, start, node.End - start, []));
        }
        // Mode 0: value; 1: property name; 2: object member.
        var work = new Stack<(SyntaxNode Node, byte Mode)>();
        work.Push((root, 0));
        while (work.TryPop(out var item))
        {
            var node = item.Node;
            if (item.Mode == 1)
            {
                if (node is not StringLiteralNode text || (text.TokenFlags & TokenFlags.SingleQuote) != 0)
                    NodeError(node, Messages.String_literal_with_double_quotes_expected);
                continue;
            }
            if (item.Mode == 2)
            {
                if (node is not PropertyAssignmentNode property)
                {
                    NodeError(node, Messages.Property_assignment_expected);
                    continue;
                }
                if (property.Initializer is not null)
                    work.Push((property.Initializer, 0));
                if (property.Name is not null)
                    work.Push((property.Name, 1));
                continue;
            }
            switch (node)
            {
                case KeywordExpressionNode { Kind: K.TrueKeyword or K.FalseKeyword or K.NullKeyword }:
                case NumericLiteralNode:
                    break;
                case StringLiteralNode literal:
                    if ((literal.TokenFlags & TokenFlags.SingleQuote) != 0)
                        NodeError(node, Messages.String_literal_with_double_quotes_expected);
                    break;
                case PrefixUnaryExpressionNode { Operator: K.MinusToken, Operand: NumericLiteralNode }:
                    break;
                case ObjectLiteralExpressionNode { Properties: { } properties }:
                    for (int i = properties.Count - 1; i >= 0; i--)
                        work.Push((properties[i], 2));
                    break;
                case ArrayLiteralExpressionNode { Elements: { } elements }:
                    for (int i = elements.Count - 1; i >= 0; i--)
                        work.Push((elements[i], 0));
                    break;
                default:
                    NodeError(
                        node,
                        Messages.Property_value_can_only_be_string_literal_numeric_literal_true_false_null_object_literal_or_array_literal);
                    break;
            }
        }
    }
}
