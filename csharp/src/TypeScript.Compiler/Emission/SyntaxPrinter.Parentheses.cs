using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Syntax;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Emission;

public sealed partial class SyntaxPrinter
{
    private enum Precedence
    {
        Comma, Spread, Yield, Assignment, Conditional, LogicalOr, LogicalAnd, BitwiseOr, BitwiseXor,
        BitwiseAnd, Equality, Relational, Shift, Additive, Multiplicative, Exponentiation, Unary,
        Update, LeftHandSide, OptionalChain, Member, Primary, Parentheses
    }

    private static SyntaxNode SkipPartial(SyntaxNode node)
    {
        while (node.Kind == K.PartiallyEmittedExpression)
            node = ((PartiallyEmittedExpressionNode)node).Expression!;
        return node;
    }

    private static SyntaxNode Leftmost(SyntaxNode node)
    {
        while (true)
        {
            var left = node.Kind switch
            {
                K.PostfixUnaryExpression => ((PostfixUnaryExpressionNode)node).Operand,
                K.BinaryExpression => ((BinaryExpressionNode)node).Left,
                K.ConditionalExpression => ((ConditionalExpressionNode)node).Condition,
                K.TaggedTemplateExpression => ((TaggedTemplateExpressionNode)node).Tag,
                K.CallExpression => ((CallExpressionNode)node).Expression,
                K.AsExpression => ((AsExpressionNode)node).Expression,
                K.SatisfiesExpression => ((SatisfiesExpressionNode)node).Expression,
                K.PropertyAccessExpression => ((PropertyAccessExpressionNode)node).Expression,
                K.ElementAccessExpression => ((ElementAccessExpressionNode)node).Expression,
                K.NonNullExpression => ((NonNullExpressionNode)node).Expression,
                K.PartiallyEmittedExpression => ((PartiallyEmittedExpressionNode)node).Expression,
                _ => null
            };
            if (left is null)
                return node;
            node = left;
        }
    }

    private static Precedence BinaryPrecedence(K token) => token switch
    {
        K.CommaToken => Precedence.Comma,
        >= K.FirstAssignment and <= K.LastAssignment => Precedence.Assignment,
        K.QuestionQuestionToken or K.BarBarToken => Precedence.LogicalOr,
        K.AmpersandAmpersandToken => Precedence.LogicalAnd,
        K.BarToken => Precedence.BitwiseOr,
        K.CaretToken => Precedence.BitwiseXor,
        K.AmpersandToken => Precedence.BitwiseAnd,
        K.EqualsEqualsToken or K.ExclamationEqualsToken or K.EqualsEqualsEqualsToken or K.ExclamationEqualsEqualsToken => Precedence.Equality,
        K.LessThanToken or K.GreaterThanToken or K.LessThanEqualsToken or K.GreaterThanEqualsToken
            or K.InstanceOfKeyword or K.InKeyword or K.AsKeyword or K.SatisfiesKeyword => Precedence.Relational,
        K.LessThanLessThanToken or K.GreaterThanGreaterThanToken or K.GreaterThanGreaterThanGreaterThanToken => Precedence.Shift,
        K.PlusToken or K.MinusToken => Precedence.Additive,
        K.AsteriskToken or K.SlashToken or K.PercentToken => Precedence.Multiplicative,
        K.AsteriskAsteriskToken => Precedence.Exponentiation,
        _ => Precedence.Comma
    };

    private static Precedence ExpressionPrecedence(SyntaxNode node)
    {
        node = SkipPartial(node);
        return node.Kind switch
        {
            K.SpreadElement => Precedence.Spread,
            K.YieldExpression => Precedence.Yield,
            K.ArrowFunction => Precedence.Assignment,
            K.ConditionalExpression => Precedence.Conditional,
            K.BinaryExpression => BinaryPrecedence(((BinaryExpressionNode)node).OperatorToken!.Kind),
            K.TypeAssertionExpression or K.NonNullExpression or K.PrefixUnaryExpression or K.TypeOfExpression
                or K.VoidExpression or K.DeleteExpression or K.AwaitExpression => Precedence.Unary,
            K.PostfixUnaryExpression => Precedence.Update,
            K.PropertyAccessExpression or K.ElementAccessExpression or K.CallExpression =>
                (node.Flags & NodeFlags.OptionalChain) != 0 ? Precedence.OptionalChain : Precedence.Member,
            K.NewExpression => ((NewExpressionNode)node).Arguments is null ? Precedence.LeftHandSide : Precedence.Member,
            K.TaggedTemplateExpression or K.MetaProperty or K.ExpressionWithTypeArguments => Precedence.Member,
            K.AsExpression or K.SatisfiesExpression => Precedence.Relational,
            K.ParenthesizedExpression => Precedence.Parentheses,
            _ => Precedence.Primary
        };
    }

    private bool NeedsParentheses(SyntaxNode parent, SyntaxNode child)
    {
        var expression = SkipPartial(child);
        Precedence minimum = Precedence.Comma;
        switch (parent.Kind)
        {
            case K.PropertyAccessExpression:
                if (((PropertyAccessExpressionNode)parent).Expression != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = (parent.Flags & NodeFlags.OptionalChain) != 0 ? Precedence.OptionalChain : Precedence.Member;
                break;
            case K.ElementAccessExpression:
                if (((ElementAccessExpressionNode)parent).Expression != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = (parent.Flags & NodeFlags.OptionalChain) != 0 ? Precedence.OptionalChain : Precedence.Member;
                break;
            case K.CallExpression:
            {
                var n = (CallExpressionNode)parent;
                if (n.Expression == child)
                {
                    if (expression.Kind == K.NewExpression && ((NewExpressionNode)expression).Arguments is null)
                        return true;
                    if (expression.Kind is K.FunctionExpression or K.ArrowFunction && ParentState()?.Node.Kind == K.ExpressionStatement)
                        return true;
                    minimum = (n.Flags & NodeFlags.OptionalChain) != 0 ? Precedence.OptionalChain : Precedence.Member;
                    break;
                }
                if (n.Arguments is { } arguments && arguments.IndexOf(child) >= 0)
                {
                    minimum = Precedence.Spread;
                    break;
                }
                return TypeNeedsParentheses(parent, child);
            }
            case K.NewExpression:
            {
                var n = (NewExpressionNode)parent;
                if (n.Expression == child)
                {
                    if (HasUnparenthesizedCallAtStartOfMemberChain(child))
                        return true;
                    minimum = Precedence.Member;
                    break;
                }
                if (n.Arguments is { } arguments && arguments.IndexOf(child) >= 0)
                {
                    minimum = Precedence.Spread;
                    break;
                }
                return TypeNeedsParentheses(parent, child);
            }
            case K.TaggedTemplateExpression:
                if (((TaggedTemplateExpressionNode)parent).Tag != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = (parent.Flags & NodeFlags.OptionalChain) != 0 ? Precedence.OptionalChain : Precedence.Member;
                break;
            case K.BinaryExpression:
            {
                var n = (BinaryExpressionNode)parent;
                if (n.Left != child && n.Right != child)
                    return TypeNeedsParentheses(parent, child);
                var op = n.OperatorToken!.Kind;
                bool right = n.Right == child;
                minimum = BinaryPrecedence(op);
                if (expression.Kind == K.BinaryExpression
                    && (op == K.QuestionQuestionToken && ((BinaryExpressionNode)expression).OperatorToken?.Kind is K.BarBarToken or K.AmpersandAmpersandToken
                        || op is K.BarBarToken or K.AmpersandAmpersandToken && ((BinaryExpressionNode)expression).OperatorToken?.Kind == K.QuestionQuestionToken))
                    return true;
                if (minimum == Precedence.Assignment)
                    minimum = right ? Precedence.Yield : Precedence.Conditional;
                else if (minimum == Precedence.Exponentiation)
                    minimum = right ? Precedence.Exponentiation : Precedence.Update;
                else if (right && minimum != Precedence.Comma)
                    minimum++;
                break;
            }
            case K.ConditionalExpression:
            {
                var n = (ConditionalExpressionNode)parent;
                if (n.Condition == child)
                    minimum = Precedence.LogicalOr;
                else if (n.WhenTrue == child || n.WhenFalse == child)
                    minimum = Precedence.Yield;
                break;
            }
            case K.PrefixUnaryExpression:
            case K.DeleteExpression:
            case K.VoidExpression:
            case K.TypeOfExpression:
            case K.AwaitExpression:
                minimum = Precedence.Unary;
                break;
            case K.PostfixUnaryExpression:
                minimum = Precedence.LeftHandSide;
                break;
            case K.TypeAssertionExpression:
                if (((TypeAssertionNode)parent).Expression != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = Precedence.Update;
                break;
            case K.NonNullExpression:
                minimum = Precedence.Member;
                break;
            case K.ExpressionWithTypeArguments:
                if (((ExpressionWithTypeArgumentsNode)parent).Expression != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = Precedence.Member;
                break;
            case K.AsExpression:
                if (((AsExpressionNode)parent).Expression != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = Precedence.Relational;
                break;
            case K.SatisfiesExpression:
                if (((SatisfiesExpressionNode)parent).Expression != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = Precedence.Relational;
                break;
            case K.ComputedPropertyName:
            case K.SpreadElement:
            case K.SpreadAssignment:
            case K.JsxExpression:
                minimum = Precedence.Yield;
                break;
            case K.Decorator:
                minimum = Precedence.Member;
                break;
            case K.YieldExpression:
                if (((YieldExpressionNode)parent).Expression != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = Precedence.Yield;
                break;
            case K.ArrowFunction:
            {
                var n = (ArrowFunctionNode)parent;
                if (n.Body != child || child.Kind == K.Block)
                    return TypeNeedsParentheses(parent, child);
                if (Leftmost(expression).Kind == K.ObjectLiteralExpression)
                    return true;
                minimum = Precedence.Yield;
                break;
            }
            case K.ExpressionStatement:
                if (sourceFile?.ScriptKind == ScriptKind.JSON)
                    return TypeNeedsParentheses(parent, child);
                if (expression.Kind == K.CallExpression
                    && SkipPartial(((CallExpressionNode)expression).Expression!).Kind is K.FunctionExpression or K.ArrowFunction)
                    break;
                return Leftmost(expression).Kind is K.FunctionExpression or K.ObjectLiteralExpression;
            case K.ExportAssignment:
            {
                var n = (ExportAssignmentNode)parent;
                if (n.Expression != child)
                    return TypeNeedsParentheses(parent, child);
                if (!n.IsExportEquals && Leftmost(expression).Kind is K.ClassExpression or K.FunctionExpression)
                    return true;
                minimum = Precedence.Assignment;
                break;
            }
            case K.ArrayLiteralExpression:
                minimum = Precedence.Spread;
                break;
            case K.ForStatement:
                if (((ForStatementNode)parent).Initializer != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = Precedence.Comma;
                break;
            case K.ShorthandPropertyAssignment:
                if (((ShorthandPropertyAssignmentNode)parent).ObjectAssignmentInitializer != child)
                    return TypeNeedsParentheses(parent, child);
                minimum = Precedence.Yield;
                break;
            default:
                if (parent is IInitializedNode initialized && initialized.Initializer == child)
                {
                    minimum = Precedence.Yield;
                    break;
                }
                return TypeNeedsParentheses(parent, child);
        }
        return ExpressionPrecedence(expression) < minimum;
    }

    private static int TypePrecedence(SyntaxNode node) => node.Kind switch
    {
        K.ConditionalType => 0,
        K.JSDocOptionalType or K.JSDocVariadicType => 1,
        K.FunctionType or K.ConstructorType => 2,
        K.UnionType => 3,
        K.IntersectionType => 4,
        K.InferType when ((InferTypeNode)node).TypeParameter?.Constraint is not null => 2,
        K.TypeOperator or K.InferType or K.TypeQuery => 5,
        K.IndexedAccessType or K.ArrayType or K.OptionalType => 6,
        _ => 7
    };

    private static bool HasUnparenthesizedCallAtStartOfMemberChain(SyntaxNode node)
    {
        while (true)
        {
            node = SkipPartial(node);
            if (ExpressionPrecedence(node) < Precedence.Member)
                return false;
            switch (node.Kind)
            {
                case K.CallExpression:
                    return true;
                case K.PropertyAccessExpression:
                    node = ((PropertyAccessExpressionNode)node).Expression!;
                    break;
                case K.ElementAccessExpression:
                    node = ((ElementAccessExpressionNode)node).Expression!;
                    break;
                case K.ExpressionWithTypeArguments:
                    node = ((ExpressionWithTypeArgumentsNode)node).Expression!;
                    break;
                case K.TaggedTemplateExpression:
                    node = ((TaggedTemplateExpressionNode)node).Tag!;
                    break;
                default:
                    return false;
            }
        }
    }

    private bool TypeNeedsParentheses(SyntaxNode parent, SyntaxNode child)
    {
        // Every kind not listed here yields minimum 0 in the switch below and false from
        // InExtendsForChild, so only type-shaping parents can ever wrap a child type.
        if (parent.Kind is not (K.ArrayType or K.OptionalType or K.IndexedAccessType or K.UnionType or K.IntersectionType
            or K.TypeOperator or K.ConditionalType or K.TypeParameter or K.FunctionType or K.ConstructorType))
            return false;
        int minimum = parent.Kind switch
        {
            K.ArrayType or K.OptionalType => 6,
            K.IndexedAccessType when ((IndexedAccessTypeNode)parent).ObjectType == child => 6,
            K.UnionType or K.IntersectionType => 5,
            K.TypeOperator when ((TypeOperatorNode)parent).Type == child => ((TypeOperatorNode)parent).Operator == K.ReadonlyKeyword ? 6 : 5,
            K.ConditionalType when ((ConditionalTypeNode)parent).CheckType == child => 3,
            K.ConditionalType when ((ConditionalTypeNode)parent).ExtendsType == child => 2,
            K.TypeParameter when ((TypeParameterDeclarationNode)parent).Constraint == child && ParentState()?.Node.Kind == K.InferType => 2,
            _ => 0
        };
        if (minimum == 6 && parent.Kind is K.ArrayType or K.OptionalType or K.IndexedAccessType && child.Kind == K.TypeQuery
            && (context.MostOriginal(parent).Flags & NodeFlags.Synthesized) == 0)
            minimum = 5;
        if (InExtendsForChild(parent, child))
        {
            minimum = Math.Max(minimum, 2);
            if (parent.Kind is K.FunctionType or K.ConstructorType && child.Kind == K.InferType
                && ((InferTypeNode)child).TypeParameter?.Constraint is not null)
                minimum = 7;
        }
        return TypePrecedence(child) < minimum;
    }

    private bool InExtendsForChild(SyntaxNode parent, SyntaxNode child) => parent.Kind switch
    {
        K.ConditionalType => ((ConditionalTypeNode)parent).ExtendsType == child,
        K.TypeParameter => ((TypeParameterDeclarationNode)parent).Constraint == child && ParentState()?.Node.Kind == K.InferType,
        K.FunctionType => ((FunctionTypeNode)parent).Type == child && states.Peek().InExtends,
        K.ConstructorType => ((ConstructorTypeNode)parent).Type == child && states.Peek().InExtends,
        K.UnionType or K.IntersectionType or K.TypeOperator or K.ArrayType or K.OptionalType => states.Peek().InExtends,
        K.IndexedAccessType => ((IndexedAccessTypeNode)parent).ObjectType == child && states.Peek().InExtends,
        _ => false
    };
}
