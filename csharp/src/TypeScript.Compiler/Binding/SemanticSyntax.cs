using TypeScript.Compiler.Text;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Syntax;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Binding;

internal static class SemanticSyntax
{
    internal static SyntaxNode? Name(SyntaxNode? node) => node?.DeclarationName;

    internal static bool HasModifier(SyntaxNode node, K kind)
    {
        if (node.ModifierList is { } list)
            for (int i = 0; i < list.Count; i++)
                if (list[i].Kind == kind)
                    return true;
        return false;
    }

    internal static bool IsSimpleKeywordKind(K kind) => kind is
        K.NumberKeyword or K.StringKeyword or K.BooleanKeyword or K.AnyKeyword or K.UnknownKeyword or K.NeverKeyword
        or K.VoidKeyword or K.UndefinedKeyword or K.ObjectKeyword or K.SymbolKeyword or K.BigIntKeyword;

    // A type literal with only unmodified primitive-keyword properties and distinct identifier/string
    // names cannot produce member diagnostics or late-bound members. Binding can skip it entirely
    // and the checker can share one canonical ObjectType per shape across identical annotations.
    internal static bool IsSimpleKeywordTypeLiteral(TypeLiteralNode node)
    {
        // JSDoc/Reparsed type literals come from reparsed documentation types; binding must keep
        // their members so JSDoc parameter/property types resolve like the Go reference.
        const NodeFlags excluded = NodeFlags.ThisNodeHasError | NodeFlags.HasJSDoc | NodeFlags.PossiblyContainsDeprecatedTag
            | NodeFlags.JSDoc | NodeFlags.Reparsed;
        if ((node.Flags & excluded) != 0
            || node.Members is not { Count: > 0 } members)
            return false;
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i] is not PropertySignatureDeclarationNode property
                || (property.Flags & excluded) != 0
                || property.Modifiers is { Count: > 0 }
                || property.Initializer is not null
                || property.PostfixToken is not null
                || property.Type is not KeywordTypeNode keyword
                || (keyword.Flags & excluded) != 0
                || !IsSimpleKeywordKind(keyword.Kind))
                return false;
            var name = property.Name;
            if (name is not IdentifierNode and not StringLiteralNode)
                return false;
            if ((name.Flags & excluded) != 0)
                return false;
            var text = name is IdentifierNode identifier ? identifier.Text : ((StringLiteralNode)name).Text;
            for (int j = 0; j < i; j++)
            {
                var prior = (PropertySignatureDeclarationNode)members[j];
                var priorText = prior.Name is IdentifierNode priorIdentifier ? priorIdentifier.Text : ((StringLiteralNode)prior.Name!).Text;
                if (priorText == text)
                    return false;
            }
        }
        return true;
    }

    internal static bool ClassLike(SyntaxNode? node) => node?.Kind is K.ClassDeclaration or K.ClassExpression;

    internal static bool FunctionDeclarationLike(SyntaxNode? node) => node?.Kind is K.FunctionDeclaration or K.MethodDeclaration
            or K.Constructor or K.GetAccessor or K.SetAccessor or K.FunctionExpression or K.ArrowFunction;

    internal static bool ClassElement(SyntaxNode? node) => node?.Kind is K.Constructor or K.PropertyDeclaration or K.MethodDeclaration
            or K.GetAccessor or K.SetAccessor or K.IndexSignature or K.ClassStaticBlockDeclaration or K.SemicolonClassElement;

    internal static bool IsStatic(SyntaxNode node) =>
        ClassElement(node) && HasModifier(node, K.StaticKeyword) || node is ClassStaticBlockDeclarationNode;

    internal static bool TypeNode(SyntaxNode node) => node.Kind is >= K.FirstTypeNode and <= K.LastTypeNode
            or K.AnyKeyword or K.UnknownKeyword or K.NumberKeyword or K.BigIntKeyword or K.ObjectKeyword or K.BooleanKeyword
            or K.StringKeyword or K.SymbolKeyword or K.VoidKeyword or K.UndefinedKeyword or K.NeverKeyword or K.IntrinsicKeyword
            or K.JSDocAllType or K.JSDocNullableType or K.JSDocNonNullableType
            or K.JSDocOptionalType or K.JSDocVariadicType;

    internal static SyntaxNode? Body(SyntaxNode node) => node switch
    {
        FunctionDeclarationNode n => n.Body,
        FunctionExpressionNode n => n.Body,
        ArrowFunctionNode n => n.Body,
        MethodDeclarationNode n => n.Body,
        ConstructorDeclarationNode n => n.Body,
        GetAccessorDeclarationNode n => n.Body,
        SetAccessorDeclarationNode n => n.Body,
        ClassStaticBlockDeclarationNode n => n.Body,
        ModuleDeclarationNode n => n.Body,
        _ => null
    };

    internal static SourceFileNode? Source(SyntaxNode? node)
    {
        while (node is not null && node is not SourceFileNode)
            node = node.Parent;
        return node as SourceFileNode;
    }

    internal static SyntaxNode RootDeclaration(SyntaxNode node)
    {
        while (node is BindingElementNode)
            node = node.Parent?.Parent ?? throw new InvalidOperationException("Binding element has no declaration");
        return node;
    }

    internal static SyntaxNode? DeclarationContainer(SyntaxNode node)
    {
        node = RootDeclaration(node);
        while (node.Kind is K.VariableDeclaration or K.VariableDeclarationList or K.ImportSpecifier or K.NamedImports
            or K.NamespaceImport or K.ImportClause)
            node = node.Parent ?? throw new InvalidOperationException("Declaration has no container");
        return node.Parent;
    }

    internal static bool ConstAssertion(SyntaxNode node) => node.Kind is K.AsExpression or K.TypeAssertionExpression
        && node is ITypedNode { Type: TypeReferenceNode { TypeName: IdentifierNode { Text.Span: var matchedText }, TypeArguments: null or { Count: 0 } } } && matchedText.SequenceEqual("const"u8);

    internal static bool RequireCall(SyntaxNode? node) => node is CallExpressionNode { Expression: IdentifierNode { Text.Span: var matchedText2 }, Arguments.Count: 1 } && matchedText2.SequenceEqual("require"u8);

    internal static bool ImmediatelyInvoked(SyntaxNode node)
    {
        if (node.Kind is not (K.FunctionExpression or K.ArrowFunction))
            return false;
        while (node.Parent is ParenthesizedExpressionNode parent)
            node = parent;
        return node.Parent is CallExpressionNode call && call.Expression == node;
    }

    internal static bool Generator(SyntaxNode node) => node is FunctionExpressionNode { AsteriskToken: not null }
        or FunctionDeclarationNode { AsteriskToken: not null } or MethodDeclarationNode { AsteriskToken: not null };

    internal static bool ImportDeferMetaProperty(SyntaxNode? node) =>
        node is MetaPropertyNode { KeywordToken: K.ImportKeyword, Name: IdentifierNode name } && name.Text.Span.SequenceEqual("defer"u8);

    internal static bool ImportSourceMetaProperty(SyntaxNode? node) =>
        node is MetaPropertyNode { KeywordToken: K.ImportKeyword, Name: IdentifierNode name } && name.Text.Span.SequenceEqual("source"u8);

    internal static bool ImportPhaseMetaProperty(SyntaxNode? node) =>
        ImportDeferMetaProperty(node) || ImportSourceMetaProperty(node);

    internal static bool SourcePhaseImport(SyntaxNode? node) => node switch
    {
        ImportDeclarationNode { ImportClause: { PhaseModifier: K.SourceKeyword } } => true,
        CallExpressionNode call => ImportSourceMetaProperty(call.Expression),
        _ => false
    };

    internal static bool TypeOnly(SyntaxNode node) => node switch
    {
        ImportClauseNode n => n.PhaseModifier == K.TypeKeyword,
        ImportEqualsDeclarationNode n => n.IsTypeOnly,
        ImportSpecifierNode n => n.IsTypeOnly,
        ExportSpecifierNode n => n.IsTypeOnly,
        ExportDeclarationNode n => n.IsTypeOnly,
        _ => false
    };
}
