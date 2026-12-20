using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Semantics;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Emission;

internal sealed partial class DeclarationTransformer
{
    private async ValueTask<SyntaxNode?> EnsureTypeAsync(SyntaxNode node, bool ignorePrivate = false)
    {
        if (!ignorePrivate && await PrivateAsync(node) || await LiteralInitializerAsync(node)) return null;
        if (node is not (ExportAssignmentNode or BindingElementNode) && node is ITypedNode { Type: { } annotation }
            && (node is not ParameterDeclarationNode || !await checker.RequiresImplicitUndefinedForEmitAsync(node, null, enclosing, Cancellation)))
        {
            if ((source.Flags & NodeFlags.JavaScriptFile) == 0) return await VisitAsync(annotation);
            if (await checker.CreateJsTypeForEmitAsync(annotation, enclosing, Context, CurrentBuilderFlags, tracker, InternalFlags, Cancellation) is { } jsType)
            { await FlushInferenceAsync(); return jsType; }
        }
        var saved = SaveContext();
        try
        {
            tracker.ErrorName = DeclarationDiagnostics.Name(node);
            SetDiagnosticContext(node);
            var type = node.HasFunctionSignature
                ? await checker.CreateReturnTypeForEmitAsync(node, enclosing, Context, CurrentBuilderFlags, tracker, InternalFlags, Cancellation)
                : await checker.CreateDeclarationTypeForEmitAsync(node, enclosing, Context, CurrentBuilderFlags, tracker, InternalFlags, Cancellation);
            await FlushInferenceAsync();
            return type ?? F.NewKeywordTypeNode(K.AnyKeyword);
        }
        finally { RestoreContext(saved); }
    }

    private async ValueTask<NodeList?> TypeParametersAsync(SyntaxNode node, NodeList? parameters)
    {
        if (await PrivateAsync(node)) return null;
        if (parameters is not null) return await VisitListAsync(parameters);
        if (node is not IFullSignatureNode { FullSignature: not null }) return null;
        var saved = SaveContext();
        try
        {
            tracker.ErrorName = SemanticSyntax.Name(node);
            SetDiagnosticContext(node);
            var result = await checker.CreateTypeParametersForEmitAsync(node, enclosing, Context, CurrentBuilderFlags, tracker, InternalFlags, Cancellation);
            await FlushInferenceAsync();
            return result;
        }
        finally { RestoreContext(saved); }
    }

    private async ValueTask<NodeList> ParametersAsync(SyntaxNode node, NodeList? parameters)
    {
        if (parameters is null || parameters.Count == 0 || await PrivateAsync(node)) return new([]);
        var result = new SyntaxNode[parameters.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = await ParameterAsync((ParameterDeclarationNode)parameters[i]);
        return new(result);
    }

    private async ValueTask<ParameterDeclarationNode> ParameterAsync(ParameterDeclarationNode node)
    {
        var saved = SaveContext();
        try
        {
            SetDiagnosticContext(node);
            var result = Context.Clone(node);
            result.Modifiers = null;
            result.Name = await BindingNameAsync(node.Name);
            result.QuestionToken = await checker.IsOptionalParameterForEmitAsync(node, Cancellation) ? node.QuestionToken ?? F.NewToken(K.QuestionToken) : null;
            result.Type = await EnsureTypeAsync(node, ignorePrivate: true);
            result.Initializer = await InitializerAsync(node);
            return result;
        }
        finally { RestoreContext(saved); }
    }

    private async ValueTask<bool> LiteralInitializerAsync(SyntaxNode node) => node is IInitializedNode { Initializer: not null }
        && (node is VariableDeclarationNode or ParameterDeclarationNode || node is PropertyDeclarationNode or PropertySignatureDeclarationNode && !await PrivateAsync(node))
        && await checker.IsLiteralConstDeclarationAsync(Context.MostOriginal(node), Cancellation);

    private async ValueTask<SyntaxNode?> InitializerAsync(SyntaxNode node)
    {
        if (!await LiteralInitializerAsync(node)) return null;
        if (!Primitive(Unwrap(((IInitializedNode)node).Initializer!))) tracker.ReportInferenceFallback(node);
        var result = await checker.CreateLiteralConstForEmitAsync(Context.MostOriginal(node), Context, Cancellation);
        if (result is not null && ConstantEvaluator.EntityName(result)
            && node is IInitializedNode { Initializer: { } initializer } && ConstantEvaluator.EntityName(Unwrap(initializer)))
            await CheckEntityAsync(Unwrap(initializer));
        await FlushInferenceAsync();
        return result;
    }

    private async ValueTask<bool> PrivateAsync(SyntaxNode node)
    {
        // The checker query only returns the Private bit contributed by the declaration's own
        // syntactic modifiers (the root variable statement chain for variable declarations).
        // Almost no emitted node carries a source private modifier, so skip the gated query for
        // all of them and only ask the checker when the source can actually be private.
        var original = Context.MostOriginal(node);
        if (!HasPrivateModifier(original)) return false;
        return await checker.GetEffectiveDeclarationFlagsForEmitAsync(original, ModifierFlags.Private, Cancellation).ConfigureAwait(false) != 0;
    }

    private static bool HasPrivateModifier(SyntaxNode node)
    {
        var root = SemanticSyntax.RootDeclaration(node);
        if (HasPrivate(root)) return true;
        if (root is VariableDeclarationNode)
        {
            root = root.Parent!;
            if (HasPrivate(root)) return true;
            if (root is VariableDeclarationListNode)
                return HasPrivate(root.Parent!);
        }
        return false;
    }

    private static bool HasPrivate(SyntaxNode node)
    {
        if (node is IModifiedNode { Modifiers: { } modifiers })
            for (int i = 0; i < modifiers.Count; i++)
                if (modifiers[i].Kind == K.PrivateKeyword) return true;
        return false;
    }

    private static SyntaxNode Unwrap(SyntaxNode node)
    {
        while (node is ParenthesizedExpressionNode { Expression: { } expression }) node = expression;
        return node;
    }
    private static bool Primitive(SyntaxNode node) => node.Kind is K.TrueKeyword or K.FalseKeyword or K.NumericLiteral or K.StringLiteral
        or K.NoSubstitutionTemplateLiteral or K.BigIntLiteral || node is PrefixUnaryExpressionNode { Operator: K.MinusToken, Operand: NumericLiteralNode or BigIntLiteralNode }
        or PrefixUnaryExpressionNode { Operator: K.PlusToken, Operand: NumericLiteralNode };

    private async ValueTask<SyntaxNode?> BindingNameAsync(SyntaxNode? node)
    {
        if (node is null) return null;
        if (node is IdentifierNode) return node;
        return await new BindingNameRewriter(this).VisitAsync(node);
    }

    private sealed class BindingNameRewriter(DeclarationTransformer owner) : SyntaxRewriter(owner.Context, owner.Cancellation)
    {
        protected override async ValueTask<SyntaxNode?> VisitNodeAsync(SyntaxNode node)
        {
            if (node is BindingPatternNode) return await VisitEachChildAsync(node);
            if (node is not BindingElementNode binding) return node;
            if (binding.PropertyName is ComputedPropertyNameNode { Expression: { } expression } && ConstantEvaluator.EntityName(expression))
                await owner.CheckEntityAsync(expression);
            var result = Context.Clone(binding);
            result.Name = await VisitAsync(binding.Name);
            result.Initializer = null;
            return result;
        }
    }

    private async ValueTask<SyntaxNode?> SubtreeWorkerAsync(SyntaxNode node)
    {
        switch (node)
        {
            case ParameterDeclarationNode parameter: return await ParameterAsync(parameter);
            case VariableDeclarationNode variable: return await VariableAsync(variable);
            case PropertyDeclarationNode or PropertySignatureDeclarationNode: return await PropertyAsync(node);
            case IndexSignatureDeclarationNode index:
                var updatedIndex = Context.Clone(index);
                updatedIndex.Modifiers = Modifiers(index);
                updatedIndex.Parameters = await ParametersAsync(index, index.Parameters);
                updatedIndex.Type = await VisitAsync(index.Type) ?? F.NewKeywordTypeNode(K.AnyKeyword);
                return updatedIndex;
            case IFunctionSignature: return await SignatureAsync(node);
            case TypeParameterDeclarationNode parameter:
                if (parameter.Parent is MethodDeclarationNode method && await PrivateAsync(method))
                {
                    var result = Context.Clone(parameter); result.Constraint = result.DefaultType = null; return result;
                }
                return await VisitEachChildAsync(parameter);
            case MappedTypeNode mapped:
                var updatedMapped = Context.Clone(mapped);
                updatedMapped.TypeParameter = (TypeParameterDeclarationNode?)await VisitAsync(mapped.TypeParameter);
                updatedMapped.NameType = await VisitAsync(mapped.NameType);
                updatedMapped.Type = await VisitAsync(mapped.Type) ?? F.NewKeywordTypeNode(K.AnyKeyword);
                updatedMapped.Members = null;
                return updatedMapped;
            case HeritageClauseNode heritage:
            {
                if (heritage.Types is not { } sourceTypes) return null;
                int retainedCount = 0;
                for (int i = 0; i < sourceTypes.Count; i++)
                {
                    var type = sourceTypes[i];
                    var heritageName = type is ExpressionWithTypeArgumentsNode element ? element.Expression : type is TypeReferenceNode referenceType ? referenceType.TypeName : type;
                    if (heritageName is not null && (heritageName.Pos != heritageName.End || heritageName.Pos < 0)
                        && (heritageName is QualifiedNameNode || ConstantEvaluator.EntityName(heritageName) || heritage.Token == K.ExtendsKeyword && heritageName.Kind == K.NullKeyword))
                        retainedCount++;
                }
                if (retainedCount == 0) return null;
                var retained = new SyntaxNode[retainedCount];
                int retainedIndex = 0;
                for (int i = 0; i < sourceTypes.Count; i++)
                {
                    var type = sourceTypes[i];
                    var heritageName = type is ExpressionWithTypeArgumentsNode element ? element.Expression : type is TypeReferenceNode referenceType ? referenceType.TypeName : type;
                    if (heritageName is not null && (heritageName.Pos != heritageName.End || heritageName.Pos < 0)
                        && (heritageName is QualifiedNameNode || ConstantEvaluator.EntityName(heritageName) || heritage.Token == K.ExtendsKeyword && heritageName.Kind == K.NullKeyword))
                        retained[retainedIndex++] = type;
                }
                var updatedHeritage = Context.Clone(heritage);
                updatedHeritage.Types = await VisitListAsync(new(retained, sourceTypes.Pos, sourceTypes.End));
                return updatedHeritage;
            }
            case TypeReferenceNode reference:
                if (reference.TypeName is not null) await CheckEntityAsync(reference.TypeName);
                return await VisitEachChildAsync(node);
            case ExpressionWithTypeArgumentsNode expression:
                if (expression.Expression is { } entity && ConstantEvaluator.EntityName(entity)) await CheckEntityAsync(entity);
                return await VisitEachChildAsync(node);
            case TypeQueryNode query:
                if (query.ExprName is not null) await CheckEntityAsync(query.ExprName);
                return await VisitEachChildAsync(node);
            case QualifiedNameNode { Right: PrivateIdentifierNode privateName }:
                Report(node, Messages.Declaration_emit_elides_private_members_but_0_refers_to_a_private_member_Write_an_explicit_type_here, privateName.Text);
                return await VisitEachChildAsync(node);
            case ConditionalTypeNode conditional:
                var updatedConditional = Context.Clone(conditional);
                updatedConditional.CheckType = await VisitAsync(conditional.CheckType);
                updatedConditional.ExtendsType = await VisitAsync(conditional.ExtendsType);
                var saved = enclosing;
                try { enclosing = conditional.TrueType!; updatedConditional.TrueType = await VisitAsync(conditional.TrueType); }
                finally { enclosing = saved; }
                updatedConditional.FalseType = await VisitAsync(conditional.FalseType);
                return updatedConditional;
            case ImportTypeNode import:
                if (import.Argument is not LiteralTypeNode { Literal: StringLiteralNode importLiteral } literalType) return import;
                var updatedImport = Context.Clone(import);
                var updatedSpecifier = RewriteModuleSpecifier(importLiteral);
                if (!ReferenceEquals(updatedSpecifier, importLiteral))
                {
                    var updatedLiteralType = Context.Clone(literalType);
                    updatedLiteralType.Literal = updatedSpecifier;
                    updatedImport.Argument = updatedLiteralType;
                }
                updatedImport.TypeArguments = await VisitListAsync(import.TypeArguments);
                return updatedImport;
            case TupleTypeNode tuple:
                var updatedTuple = (await VisitEachChildAsync(tuple))!;
                if (tuple.Pos >= 0 && tuple.End <= source.Source.Text.Length && source.Source.Text.Span[tuple.Pos..tuple.End].IndexOfAny((byte)'\r', (byte)'\n') < 0)
                    Context.AddFlags(updatedTuple, EmitFlags.SingleLine);
                return updatedTuple;
            case JSDocTypeExpressionNode or JSDocNonNullableTypeNode:
                return await VisitAsync(((ITypedNode)node).Type);
            case JSDocTypeLiteralNode literal:
                return Replaced(F.NewTypeLiteralNode(new(await VisitArrayAsync(literal.JSDocPropertyTags))), node);
            case JSDocParameterOrPropertyTagNode { Kind: K.JSDocPropertyTag } property:
                return Replaced(F.NewPropertySignatureDeclaration(null, await VisitAsync(property.TagName), null, await VisitAsync(property.TypeExpression), null), node);
            case JSDocAllTypeNode:
                return Replaced(F.NewKeywordTypeNode(K.AnyKeyword), node);
            case JSDocNullableTypeNode nullable:
                return Replaced(F.NewUnionTypeNode(new([(await VisitAsync(nullable.Type))!, F.NewLiteralTypeNode(F.NewKeywordExpression(K.NullKeyword))])), node);
            case JSDocOptionalTypeNode optional:
                return Replaced(F.NewUnionTypeNode(new([(await VisitAsync(optional.Type))!, F.NewKeywordTypeNode(K.UndefinedKeyword)])), node);
            case JSDocVariadicTypeNode variadic:
                return Replaced(F.NewArrayTypeNode(await VisitAsync(variadic.Type)), node);
            default: return await VisitEachChildAsync(node);
        }
    }

    private async ValueTask<SyntaxNode?> PropertyAsync(SyntaxNode node)
    {
        if (SemanticSyntax.Name(node) is PrivateIdentifierNode) return null;
        // An unmodified property signature with a keyword type and no initializer is invariant
        // under declaration emit; the generic path must not run the checker-gated modifiers and
        // type queries for the common type-literal member.
        if (node is PropertySignatureDeclarationNode signature && signature.Type is KeywordTypeNode
            && signature.Initializer is null && signature.ModifierList is null
            && (node.Flags & NodeFlags.Reparsed) == 0 && options.StripInternal != true
            && (source.Flags & NodeFlags.JavaScriptFile) == 0)
            return signature;
        var modifiers = Modifiers(node);
        var type = await EnsureTypeAsync(node);
        var initializer = await InitializerAsync(node);
        // A property signature whose modifiers, type and initializer all came back as the same
        // nodes needs no rewritten tree: returning the original avoids cloning every member of
        // every type literal / interface annotation.
        if (ReferenceEquals(modifiers, ((IModifiedNode)node).Modifiers)
            && ReferenceEquals(type, ((ITypedNode)node).Type)
            && ReferenceEquals(initializer, ((IInitializedNode)node).Initializer)
            && (node.Flags & NodeFlags.Reparsed) == 0
            && node is not PropertyDeclarationNode { PostfixToken.Kind: K.ExclamationToken })
            return node;
        var result = Context.Clone(node);
        ((IModifiedNode)result).Modifiers = modifiers;
        ((ITypedNode)result).Type = type;
        ((IInitializedNode)result).Initializer = initializer;
        if (result is PropertyDeclarationNode { PostfixToken.Kind: K.ExclamationToken } property) property.PostfixToken = null;
        if (node is PropertySignatureDeclarationNode && (node.Flags & NodeFlags.Reparsed) != 0)
            await PreservePropertyDocumentationAsync(result, node);
        return result;
    }

    private async ValueTask<SyntaxNode?> SignatureAsync(SyntaxNode node)
    {
        if (SemanticSyntax.Name(node) is PrivateIdentifierNode) return null;
        var isPrivate = await PrivateAsync(node);
        if (isPrivate && node is MethodDeclarationNode or MethodSignatureDeclarationNode)
        {
            if (checker.Symbols.Declaration(node)?.Declarations.FirstOrDefault() is { } first && first != node) return null;
            var property = node is MethodSignatureDeclarationNode
                ? (SyntaxNode)F.NewPropertySignatureDeclaration(Modifiers(node), SemanticSyntax.Name(node), null, null, null)
                : F.NewPropertyDeclaration(Modifiers(node), SemanticSyntax.Name(node), null, null, null);
            return Located(property, node);
        }
        var result = Context.Clone(node);
        var signature = (IFunctionSignature)result;
        var original = (IFunctionSignature)node;
        if (result is IModifiedNode modified) modified.Modifiers = Modifiers(node);
        if (result is IFullSignatureNode full) full.FullSignature = null;
        signature.TypeParameters = node is ConstructorDeclarationNode or GetAccessorDeclarationNode or SetAccessorDeclarationNode ? null
            : node is FunctionTypeNode or ConstructorTypeNode ? await VisitListAsync(original.TypeParameters)
            : await TypeParametersAsync(node, original.TypeParameters);
        signature.Parameters = node is GetAccessorDeclarationNode or SetAccessorDeclarationNode
            ? await AccessorParametersAsync(node, isPrivate) : await ParametersAsync(node, original.Parameters);
        signature.Type = node is ConstructorDeclarationNode or SetAccessorDeclarationNode ? null
            : node is FunctionTypeNode or ConstructorTypeNode ? await VisitAsync(original.Type) : await EnsureTypeAsync(node);
        switch (result)
        {
            case FunctionDeclarationNode function: function.AsteriskToken = null; function.Body = null; break;
            case MethodDeclarationNode method: method.AsteriskToken = null; method.Body = null; break;
            case ConstructorDeclarationNode constructor: constructor.Body = null; break;
            case GetAccessorDeclarationNode getter: getter.Body = null; break;
            case SetAccessorDeclarationNode setter: setter.Body = null; break;
        }
        return result;
    }

    private async ValueTask<NodeList> AccessorParametersAsync(SyntaxNode node, bool isPrivate)
    {
        var originals = ((IFunctionSignature)node).Parameters;
        bool hasThis = !isPrivate && originals is { Count: > 0 } && SemanticSyntax.Name(originals[0]) is IdentifierNode { Text: var name } && name == "this"u8;
        bool isSetAccessor = node is SetAccessorDeclarationNode;
        var parameters = new SyntaxNode[(hasThis ? 1 : 0) + (isSetAccessor ? 1 : 0)];
        int index = 0;
        if (hasThis) parameters[index++] = await ParameterAsync((ParameterDeclarationNode)originals![0]);
        if (isSetAccessor)
        {
            SyntaxNode? value = null;
            if (!isPrivate && originals is not null && originals.Count > index) value = await ParameterAsync((ParameterDeclarationNode)originals[index]);
            parameters[index++] = value ?? F.NewParameterDeclaration(null, null, F.NewIdentifier("value"u8), null, isPrivate ? null : F.NewKeywordTypeNode(K.AnyKeyword), null);
        }
        return new(parameters);
    }

    private T Located<T>(T node, SyntaxNode original) where T : SyntaxNode
    {
        Context.SetCommentRange(node, new(original.Pos, original.End));
        return node;
    }
    private T Replaced<T>(T node, SyntaxNode original) where T : SyntaxNode
    {
        Context.SetOriginal(node, original);
        return node;
    }

    private static readonly (ModifierFlags Flag, K Kind)[] ModifierOrder =
    [
        (ModifierFlags.Export, K.ExportKeyword), (ModifierFlags.Ambient, K.DeclareKeyword), (ModifierFlags.Default, K.DefaultKeyword),
        (ModifierFlags.Const, K.ConstKeyword), (ModifierFlags.Public, K.PublicKeyword), (ModifierFlags.Private, K.PrivateKeyword),
        (ModifierFlags.Protected, K.ProtectedKeyword), (ModifierFlags.Abstract, K.AbstractKeyword), (ModifierFlags.Static, K.StaticKeyword),
        (ModifierFlags.Override, K.OverrideKeyword), (ModifierFlags.Readonly, K.ReadonlyKeyword), (ModifierFlags.Accessor, K.AccessorKeyword),
        (ModifierFlags.Async, K.AsyncKeyword), (ModifierFlags.In, K.InKeyword), (ModifierFlags.Out, K.OutKeyword)
    ];
    private static ModifierFlags CombinedFlags(SyntaxNode node)
    {
        var root = SemanticSyntax.RootDeclaration(node);
        if (root is VariableDeclarationNode) root = root.Parent!;
        if (root is VariableDeclarationListNode) root = root.Parent!;
        var modifiers = root.ModifierList;
        if (modifiers is null || modifiers.Count == 0) return 0;
        ModifierFlags result = 0;
        for (int i = 0; i < modifiers.Count; i++)
            result |= modifiers[i].Kind switch
            {
                K.ExportKeyword => ModifierFlags.Export,
                K.DeclareKeyword => ModifierFlags.Ambient,
                K.DefaultKeyword => ModifierFlags.Default,
                K.ConstKeyword => ModifierFlags.Const,
                K.PublicKeyword => ModifierFlags.Public,
                K.PrivateKeyword => ModifierFlags.Private,
                K.ProtectedKeyword => ModifierFlags.Protected,
                K.AbstractKeyword => ModifierFlags.Abstract,
                K.StaticKeyword => ModifierFlags.Static,
                K.OverrideKeyword => ModifierFlags.Override,
                K.ReadonlyKeyword => ModifierFlags.Readonly,
                K.AccessorKeyword => ModifierFlags.Accessor,
                K.AsyncKeyword => ModifierFlags.Async,
                K.InKeyword => ModifierFlags.In,
                K.OutKeyword => ModifierFlags.Out,
                K.Decorator => ModifierFlags.Decorator,
                _ => 0
            };
        return result;
    }
    private NodeList? Modifiers(SyntaxNode node)
    {
        var current = CombinedFlags(node);
        var flags = current & ~(ModifierFlags.Public | ModifierFlags.Async | ModifierFlags.Override);
        if (node.Parent is not SourceFileNode) flags &= ~ModifierFlags.Ambient;
        else if (needsDeclare && node is not InterfaceDeclarationNode) flags |= ModifierFlags.Ambient;
        if (node.Parent is SourceFileNode file && (file.ExternalModuleIndicator is not null || checker.Symbols.Binding(file)?.CommonJSModuleIndicator is not null)
            && (node.Kind == K.JSTypeAliasDeclaration || node is ModuleDeclarationNode && (node.Flags & NodeFlags.Reparsed) != 0)) flags |= ModifierFlags.Export;
        if ((flags & ModifierFlags.Default) != 0) flags = (flags | ModifierFlags.Export) & ~ModifierFlags.Ambient;
        if (flags == current && !HasReparsedModifier(node.ModifierList))
            return WithoutDecorators(node.ModifierList);
        return FromModifierFlags(flags);
    }
    private static bool HasReparsedModifier(NodeList? modifiers)
    {
        if (modifiers is null) return false;
        for (int i = 0; i < modifiers.Count; i++)
            if ((modifiers[i].Flags & NodeFlags.Reparsed) != 0) return true;
        return false;
    }
    private static NodeList? WithoutDecorators(NodeList? modifiers)
    {
        if (modifiers is null) return null;
        int count = 0;
        for (int i = 0; i < modifiers.Count; i++)
            if (modifiers[i].Kind != K.Decorator) count++;
        if (count == modifiers.Count && count > 0) return modifiers;
        if (count == 0) return new([]);
        var result = new SyntaxNode[count];
        int index = 0;
        for (int i = 0; i < modifiers.Count; i++)
            if (modifiers[i].Kind != K.Decorator) result[index++] = modifiers[i];
        return new(result);
    }
    private NodeList? FromModifierFlags(ModifierFlags flags)
    {
        if (flags == 0) return null;
        int count = 0;
        foreach (var (flag, _) in ModifierOrder)
            if ((flags & flag) != 0) count++;
        if (count == 0) return null;
        var nodes = new SyntaxNode[count];
        int index = 0;
        foreach (var (flag, kind) in ModifierOrder)
            if ((flags & flag) != 0) nodes[index++] = F.NewToken(kind);
        return new(nodes);
    }
}
