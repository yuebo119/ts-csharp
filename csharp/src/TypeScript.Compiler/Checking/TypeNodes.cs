using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Checking;

internal interface ITypeNodeHost
{
    ValueTask<Type> ReferenceAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<Type> TypeFromNodeAsync(SyntaxNode node, CancellationToken cancellation);

    void InvalidThisType(SyntaxNode node);

    ValueTask<Type> LiteralExpressionAsync(SyntaxNode expression, CancellationToken cancellation);

    ValueTask<Type> TypeQueryAsync(TypeQueryNode node, CancellationToken cancellation);

    ValueTask<IReadOnlyDictionary<Utf8String, Symbol>> MembersAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<Type> IndexAsync(Type type, CancellationToken cancellation);

    ValueTask<Type> IndexedAccessAsync(Type objectType, Type indexType, SyntaxNode node, TypeAlias? alias, CancellationToken cancellation);

    ValueTask<bool> DeferredReferenceAsync(SyntaxNode node, bool hasDefaults, CancellationToken cancellation);

    Type ArrayTarget(bool isReadonly);

    ValueTask<Type> ConditionalAsync(ConditionalRoot root, CancellationToken cancellation);

    ValueTask<Type> ImportTypeAsync(ImportTypeNode node, CancellationToken cancellation);

    ValueTask<Type> DeclaredTypeFromNamedTypeNodeAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<bool> IsInDistributiveContextAsync(SyntaxNode node, Symbol? symbol, CancellationToken cancellation);
}

internal sealed class TypeNodes(TypeContext context, CheckerLinks links, CheckerSymbols symbols, TypeParameterScopes scopes,
    TypeAlgebra algebra, TupleTypes tuples, ObjectInstantiation objects, MappedTypes mapped, TypeNodeFlow flow, TypeOrder order, ITypeNodeHost host)
{
    internal ValueTask<Type> FromNodeAsync(SyntaxNode node, CancellationToken cancellation = default)
    {
        var pending = WorkerAsync(node, cancellation);
        if (!pending.IsCompletedSuccessfully)
            return FromNodeAwaitWorkerAsync(pending, node, cancellation);
        var applied = flow.ApplyAsync(pending.Result, node, cancellation);
        return applied.IsCompletedSuccessfully ? ValueTask.FromResult(applied.Result) : AwaitAppliedAsync(applied);
    }

    private async ValueTask<Type> FromNodeAwaitWorkerAsync(ValueTask<Type> pending, SyntaxNode node, CancellationToken cancellation)
    {
        var type = await pending.ConfigureAwait(false);
        return await flow.ApplyAsync(type, node, cancellation).ConfigureAwait(false);
    }

    private static async ValueTask<Type> AwaitAppliedAsync(ValueTask<Type> pending)
        => await pending.ConfigureAwait(false);

    private readonly Dictionary<long, List<(TypeLiteralNode Literal, Type Type)>> simpleLiteralTypes = [];

    internal ValueTask<Type> WorkerAsync(SyntaxNode node, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        switch (node.Kind)
        {
            case K.AnyKeyword:
            case K.JSDocAllType:
                return ValueTask.FromResult<Type>(context.AnyType);
            case K.UnknownKeyword:
                return ValueTask.FromResult<Type>(context.UnknownType);
            case K.StringKeyword:
                return ValueTask.FromResult<Type>(context.StringType);
            case K.NumberKeyword:
                return ValueTask.FromResult<Type>(context.NumberType);
            case K.BigIntKeyword:
                return ValueTask.FromResult<Type>(context.BigIntType);
            case K.BooleanKeyword:
                return ValueTask.FromResult<Type>(context.BooleanType);
            case K.SymbolKeyword:
                return ValueTask.FromResult<Type>(context.ESSymbolType);
            case K.VoidKeyword:
                return ValueTask.FromResult<Type>(context.VoidType);
            case K.UndefinedKeyword:
                return ValueTask.FromResult<Type>(context.UndefinedType);
            case K.NullKeyword:
                return ValueTask.FromResult<Type>(context.NullType);
            case K.NeverKeyword:
                return ValueTask.FromResult<Type>(context.NeverType);
            case K.ObjectKeyword:
                return ValueTask.FromResult<Type>(context.NonPrimitiveType);
            case K.IntrinsicKeyword:
                return ValueTask.FromResult<Type>(context.IntrinsicMarkerType);
            case K.TypePredicate:
                return ValueTask.FromResult<Type>(((TypePredicateNode)node).AssertsModifier is null ? context.BooleanType : context.VoidType);
            case K.LiteralType when ((LiteralTypeNode)node).Literal?.Kind == K.NullKeyword:
                return ValueTask.FromResult<Type>(context.NullType);
        }
        if (node is TypeLiteralNode literal && IsCacheableSimpleLiteral(literal))
        {
            if (TryGetCachedSimpleLiteral(literal, out var cached))
                return ValueTask.FromResult(cached);
            return CreateSimpleKeywordLiteralTypeAsync(literal, cancellation);
        }
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return WorkerForcedYieldAsync(node, cancellation);
        return WorkerSlowAsync(node, cancellation);
    }

    private async ValueTask<Type> WorkerForcedYieldAsync(SyntaxNode node, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await WorkerSlowAsync(node, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> WorkerSlowAsync(SyntaxNode node, CancellationToken cancellation)
    {
        switch (node.Kind)
        {
            case K.ParenthesizedType:
            case K.JSDocNonNullableType:
                return await FromNodeAsync(((ITypedNode)node).Type!, cancellation).ConfigureAwait(false);
            case K.JSDocNullableType:
                var nullable = await FromNodeAsync(((ITypedNode)node).Type!, cancellation).ConfigureAwait(false);
                return context.StrictNullChecks
                    ? await algebra.UnionAsync([nullable, context.NullType], cancellation: cancellation).ConfigureAwait(false)
                    : nullable;
            case K.JSDocVariadicType:
                return await tuples.ArrayAsync(
                    await FromNodeAsync(((ITypedNode)node).Type!, cancellation).ConfigureAwait(false),
                    cancellation: cancellation).ConfigureAwait(false);
            case K.JSDocOptionalType:
                return await OptionalAsync(
                    await FromNodeAsync(((ITypedNode)node).Type!, cancellation).ConfigureAwait(false),
                    false,
                    cancellation).ConfigureAwait(false);
            case K.OptionalType:
                return await OptionalAsync(
                    await FromNodeAsync(((ITypedNode)node).Type!, cancellation).ConfigureAwait(false),
                    true,
                    cancellation).ConfigureAwait(false);
            case K.RestType:
                return await RestAsync(node, cancellation).ConfigureAwait(false);
        }
        var data = links.TypeNodes.Get(node);
        if (data.ResolvedType is { } cached)
            return cached;
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            return await WorkerCoreAsync(node, data, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.TypeFromNode, allocMark);
        }
    }

    private bool IsCacheableSimpleLiteral(TypeLiteralNode node)
        => (node.Flags & (NodeFlags.JavaScriptFile | NodeFlags.Reparsed | NodeFlags.JSDoc)) == 0
            && AliasSymbol(node) is null
            && SemanticSyntax.IsSimpleKeywordTypeLiteral(node);

    private bool TryGetCachedSimpleLiteral(TypeLiteralNode node, out Type type)
    {
        type = null!;
        long hash = SimpleLiteralHash(node);
        if (!simpleLiteralTypes.TryGetValue(hash, out var bucket)) return false;
        for (int i = 0; i < bucket.Count; i++)
            if (SameSimpleLiteral(bucket[i].Literal, node))
            {
                type = bucket[i].Type;
                return true;
            }
        return false;
    }

    private async ValueTask<Type> CreateSimpleKeywordLiteralTypeAsync(TypeLiteralNode node, CancellationToken cancellation, TypeAlias? alias = null)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        var typeSymbol = new Symbol(SymbolFlags.TypeLiteral, Symbol.InternalType);
        typeSymbol.DeclarationList = typeSymbol.DeclarationList.Add(node);
        var members = node.Members!;
        var table = typeSymbol.MemberTable;
        for (int i = 0; i < members.Count; i++)
        {
            var property = (PropertySignatureDeclarationNode)members[i];
            var keyword = (KeywordTypeNode)property.Type!;
            var name = property.Name is IdentifierNode identifier ? identifier.Text : ((StringLiteralNode)property.Name!).Text;
            var symbol = new Symbol(SymbolFlags.Property, name)
            {
                Parent = typeSymbol,
                ValueDeclaration = property
            };
            symbol.DeclarationList = symbol.DeclarationList.Add(property);
            // Resolve each keyword through the host so observability hooks (cancellation probes)
            // still observe the member annotation exactly as the generic path did.
            links.Values.Get(symbol).ResolvedType = await host.TypeFromNodeAsync(keyword, cancellation).ConfigureAwait(false);
            table[name] = symbol;
        }
        var result = context.NewObjectType(ObjectFlags.Anonymous, typeSymbol);
        result.Alias = alias;
        if (alias is null) CacheSimpleLiteral(node, result);
        return result;
    }

    private void CacheSimpleLiteral(TypeLiteralNode node, Type type)
    {
        long hash = SimpleLiteralHash(node);
        if (!simpleLiteralTypes.TryGetValue(hash, out var bucket))
            simpleLiteralTypes[hash] = bucket = [];
        for (int i = 0; i < bucket.Count; i++)
            if (SameSimpleLiteral(bucket[i].Literal, node)) return;
        bucket.Add((node, type));
    }

    private static long SimpleLiteralHash(TypeLiteralNode node)
    {
        long hash = 17;
        var members = node.Members!;
        hash = hash * 31 + members.Count;
        for (int i = 0; i < members.Count; i++)
        {
            var property = (PropertySignatureDeclarationNode)members[i];
            Utf8String name;
            if (property.Name is IdentifierNode identifier)
            {
                hash = hash * 31 + 1;
                name = identifier.Text;
            }
            else
            {
                hash = hash * 31 + 2;
                name = ((StringLiteralNode)property.Name!).Text;
            }
            var span = name.Span;
            hash = hash * 31 + span.Length;
            for (int j = 0; j < span.Length; j++) hash = hash * 31 + span[j];
            hash = hash * 31 + (int)((KeywordTypeNode)property.Type!).Kind;
        }
        return hash;
    }

    private static bool SameSimpleLiteral(TypeLiteralNode left, TypeLiteralNode right)
    {
        var leftMembers = left.Members!;
        var rightMembers = right.Members!;
        if (leftMembers.Count != rightMembers.Count) return false;
        for (int i = 0; i < leftMembers.Count; i++)
        {
            var leftProperty = (PropertySignatureDeclarationNode)leftMembers[i];
            var rightProperty = (PropertySignatureDeclarationNode)rightMembers[i];
            if (leftProperty.Type is not KeywordTypeNode leftKind || rightProperty.Type is not KeywordTypeNode rightKind
                || leftKind.Kind != rightKind.Kind)
                return false;
            if (leftProperty.Name is IdentifierNode leftIdentifier)
            {
                if (rightProperty.Name is not IdentifierNode rightIdentifier || leftIdentifier.Text != rightIdentifier.Text)
                    return false;
            }
            else if (leftProperty.Name is StringLiteralNode leftLiteral)
            {
                if (rightProperty.Name is not StringLiteralNode rightLiteral || leftLiteral.Text != rightLiteral.Text)
                    return false;
            }
            else return false;
        }
        return true;
    }

    private async ValueTask<Type> WorkerCoreAsync(SyntaxNode node, TypeNodeLinks data, CancellationToken cancellation)
    {
        Type result;
        switch (node)
        {
            case { Kind: K.ThisType or K.ThisKeyword }:
                result = await ThisTypeAsync(node, cancellation).ConfigureAwait(false);
                break;
            case LiteralTypeNode literal:
                result = await algebra.RegularTypeAsync(
                    await host.LiteralExpressionAsync(literal.Literal!, cancellation).ConfigureAwait(false),
                    cancellation).ConfigureAwait(false);
                break;
            case TypeReferenceNode or ExpressionWithTypeArgumentsNode:
                result = await host.ReferenceAsync(node, cancellation).ConfigureAwait(false);
                break;
            case TypeQueryNode query:
                result = await host.TypeQueryAsync(query, cancellation).ConfigureAwait(false);
                break;
            case ArrayTypeNode or TupleTypeNode:
                result = await ArrayOrTupleAsync(node, cancellation).ConfigureAwait(false);
                break;
            case NamedTupleMemberNode member:
                result = member.DotDotDotToken is not null ? await RestAsync(member, cancellation).ConfigureAwait(false)
                    : await FromNodeAsync(member.Type!, cancellation).ConfigureAwait(false);
                if (member.DotDotDotToken is null && member.QuestionToken is not null)
                    result = await OptionalAsync(result, true, cancellation).ConfigureAwait(false);
                break;
            case UnionTypeNode union:
                result = await algebra.UnionAsync(await NodesAsync(union.Types!, cancellation).ConfigureAwait(false),
                    alias: Alias(node), cancellation: cancellation).ConfigureAwait(false);
                break;
            case IntersectionTypeNode intersection:
                var parts = await NodesAsync(intersection.Types!, cancellation).ConfigureAwait(false);
                bool preserve = false;
                if (parts.Length == 2)
                {
                    int index = Array.IndexOf(parts, context.EmptyTypeLiteralType);
                    if (index >= 0)
                    {
                        var part = parts[1 - index];
                        preserve = (part.Flags & (TypeFlags.String | TypeFlags.Number | TypeFlags.BigInt)) != 0
                            || part is TemplateLiteralType && TypeAlgebra.IsPatternLiteral(part);
                    }
                }
                result = await algebra.IntersectionAsync(parts, preserve ? IntersectionFlags.NoSupertypeReduction : 0,
                    Alias(node), cancellation).ConfigureAwait(false);
                break;
            case { Kind: K.TypeLiteral or K.FunctionType or K.ConstructorType }:
                Diagnostics.CompilationCapture.ProbeMark literalMark = Diagnostics.CompilationCapture.Mark();
                var alias = Alias(node);
                if (alias is not null && node is TypeLiteralNode simpleLiteral && SemanticSyntax.IsSimpleKeywordTypeLiteral(simpleLiteral))
                {
                    result = await CreateSimpleKeywordLiteralTypeAsync(simpleLiteral, cancellation, alias).ConfigureAwait(false);
                    Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.TypeLiteral, literalMark);
                    break;
                }
                var symbol = symbols.Binding(node)?.Get(node)?.Symbol;
                if (symbol is null || (await host.MembersAsync(symbol, cancellation).ConfigureAwait(false)).Count == 0 && alias is null)
                    result = context.EmptyTypeLiteralType;
                else
                {
                    result = context.NewObjectType(ObjectFlags.Anonymous, symbol);
                    result.Alias = alias;
                }
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.TypeLiteral, literalMark);
                break;
            case TypeOperatorNode operation:
                switch (operation.Operator)
                {
                    case K.KeyOfKeyword:
                        result = await host.IndexAsync(
                            await FromNodeAsync(operation.Type!, cancellation).ConfigureAwait(false),
                            cancellation).ConfigureAwait(false);
                        break;
                    case K.UniqueKeyword:
                        result = operation.Type?.Kind == K.SymbolKeyword ? UniqueSymbol(node.Parent) : context.ErrorType;
                        break;
                    case K.ReadonlyKeyword:
                        result = await FromNodeAsync(operation.Type!, cancellation).ConfigureAwait(false);
                        break;
                    default:
                        throw new InvalidOperationException("Unknown type operator");
                }
                break;
            case IndexedAccessTypeNode indexed:
                result = await host.IndexedAccessAsync(await FromNodeAsync(indexed.ObjectType!, cancellation).ConfigureAwait(false),
                    await FromNodeAsync(indexed.IndexType!, cancellation).ConfigureAwait(false),
                    node,
                    Alias(node),
                    cancellation).ConfigureAwait(false);
                break;
            case TemplateLiteralTypeNode template:
                var spans = template.TemplateSpans!;
                var texts = new Utf8String[spans.Count + 1];
                var types = new Type[spans.Count];
                texts[0] = ((TemplateHeadNode)template.Head!).Text;
                for (int i = 0; i < spans.Count; i++)
                {
                    var span = (TemplateLiteralTypeSpanNode)spans[i];
                    texts[i + 1] = span.Literal is TemplateMiddleNode middle ? middle.Text : ((TemplateTailNode)span.Literal!).Text;
                    types[i] = await FromNodeAsync(span.Type!, cancellation).ConfigureAwait(false);
                }
                result = await algebra.TemplateAsync(texts, types, cancellation).ConfigureAwait(false);
                break;
            case MappedTypeNode mappedNode:
                var mappedType = (MappedType)context.NewObjectType(ObjectFlags.Mapped, symbols.Binding(node)?.Get(node)?.Symbol);
                mappedType.Declaration = mappedNode;
                mappedType.Alias = Alias(node);
                data.ResolvedType = mappedType;
                try
                {
                    await mapped.ConstraintAsync(mappedType, cancellation).ConfigureAwait(false);
                    return mappedType;
                }
                catch
                {
                    if (data.ResolvedType == mappedType)
                        data.ResolvedType = null;
                    throw;
                }
            case InferTypeNode infer:
                result = scopes.Parameter(symbols.Declaration(infer.TypeParameter!)!);
                break;
            case ConditionalTypeNode conditional:
                var check = await FromNodeAsync(conditional.CheckType!, cancellation).ConfigureAwait(false);
                var conditionalAlias = Alias(node);
                var outer = await scopes.OuterAsync(node, cancellation: cancellation).ConfigureAwait(false);
                // The explicit cast matches Cast<TypeParameter>()'s failure behavior without its iterator.
                List<TypeParameter>? captured = null;
                foreach (var parameter in outer)
                    if (conditionalAlias is { TypeArguments.Count: > 0 }
                        || await objects.PossiblyReferencedAsync((TypeParameter)parameter, node, cancellation).ConfigureAwait(false))
                        (captured ??= []).Add((TypeParameter)parameter);
                var root = new ConditionalRoot(
                    conditional,
                    check,
                    await FromNodeAsync(conditional.ExtendsType!, cancellation).ConfigureAwait(false),
                    check is TypeParameter)
                {
                    OuterTypeParameters = captured?.ToArray(),
                    InferTypeParameters = InferTypeParameters(node),
                    Alias = conditionalAlias
                };
                if (root.InferTypeParameters?.Count == 0)
                    root.InferTypeParameters = null;
                result = await host.ConditionalAsync(root, cancellation).ConfigureAwait(false);
                if (captured is not null)
                {
                    root.Instantiations = new();
                    if (!await host.IsInDistributiveContextAsync(node, null, cancellation).ConfigureAwait(false))
                        root.Instantiations[TypeCacheKey.Instantiation(captured.ToArray(), null, false)] = result;
                }
                break;
            case ImportTypeNode import:
                result = await host.ImportTypeAsync(import, cancellation).ConfigureAwait(false);
                break;
            case { Kind: K.Identifier or K.QualifiedName or K.PropertyAccessExpression }:
                // These are not valid TypeNodes, but callers reach them when a name is part of a type node.
                result = await host.DeclaredTypeFromNamedTypeNodeAsync(node, cancellation).ConfigureAwait(false);
                break;
            default:
                result = context.ErrorType;
                break;
        }
        context.RequireOwned(result);
        cancellation.ThrowIfCancellationRequested();
        return data.ResolvedType = result;
    }

    internal Symbol? AliasSymbol(SyntaxNode node)
    {
        var parent = node.Parent;
        while (parent is ParenthesizedTypeNode or TypeOperatorNode { Operator: K.ReadonlyKeyword })
            parent = parent.Parent;
        return parent is TypeAliasDeclarationNode ? symbols.Declaration(parent) : null;
    }

    private async ValueTask<Type> ThisTypeAsync(SyntaxNode node, CancellationToken cancellation)
    {
        var container = node;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            container = container.Parent ?? throw new InvalidOperationException("This type has no containing source file");
            if (container is ComputedPropertyNameNode)
            {
                container = container.Parent!.Parent!;
                continue;
            }
            if (container is DecoratorNode)
            {
                if (container.Parent is ParameterDeclarationNode parameter
                    && parameter.Parent is { } member
                    && SemanticSyntax.ClassElement(member))
                    container = member;
                else if (container.Parent is { } memberNode && SemanticSyntax.ClassElement(memberNode))
                    container = memberNode;
                continue;
            }
            if (container.Kind is K.FunctionDeclaration or K.FunctionExpression or K.ModuleDeclaration or K.ClassStaticBlockDeclaration
                or K.PropertyDeclaration or K.PropertySignature or K.MethodDeclaration or K.MethodSignature or K.Constructor
                or K.GetAccessor or K.SetAccessor or K.CallSignature or K.ConstructSignature or K.IndexSignature or K.EnumDeclaration or K.SourceFile)
                break;
        }
        if (container.Parent is { } parent && (SemanticSyntax.ClassLike(parent) || parent is InterfaceDeclarationNode)
            && !SemanticSyntax.IsStatic(container))
        {
            bool inBody = container is not ConstructorDeclarationNode;
            if (!inBody && SemanticSyntax.Body(container) is { } body)
                for (var current = node; current is not null && current != container; current = current.Parent)
                    if (current == body)
                    {
                        inBody = true;
                        break;
                    }
            if (inBody)
                return (Type?)(await scopes.ClassOrInterfaceAsync(
                    symbols.Declaration(parent)!,
                    cancellation).ConfigureAwait(false)).ThisType ?? context.ErrorType;
        }
        host.InvalidThisType(node);
        return context.ErrorType;
    }

    internal TypeAlias? Alias(SyntaxNode node)
        => AliasSymbol(node) is { } symbol ? context.CreateAlias(symbol, scopes.Local(symbol)) : null;

    private IReadOnlyList<TypeParameter>? InferTypeParameters(SyntaxNode node)
    {
        if (symbols.Binding(node)?.Get(node) is not { } binding || binding.Locals.Count == 0)
            return null;
        List<TypeParameter>? result = null;
        foreach (var (_, symbol) in binding.Locals)
            if ((symbol.Flags & SymbolFlags.TypeParameter) != 0)
                (result ??= []).Add(scopes.Parameter(symbols.Merger.GetMergedSymbol(symbol)!));
        if (result is { Count: > 1 }) result.Sort((left, right) => order.Compare(left, right));
        return result;
    }

    internal async ValueTask<Type[]> NodesAsync(NodeList nodes, CancellationToken cancellation = default)
    {
        var result = new Type[nodes.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = await FromNodeAsync(nodes[i], cancellation).ConfigureAwait(false);
        return result;
    }

    private async ValueTask<Type> ArrayOrTupleAsync(SyntaxNode node, CancellationToken cancellation)
    {
        bool readOnly = node.Parent is TypeOperatorNode { Operator: K.ReadonlyKeyword };
        var arrayElement = ArrayElementNode(node);
        var infos = node is TupleTypeNode { Elements: { } elements } ? ElementInfos(elements) : [];
        var target = arrayElement is not null ? host.ArrayTarget(readOnly)
            : await tuples.TargetAsync(infos, readOnly, cancellation).ConfigureAwait(false);
        if (target == context.EmptyGenericType)
            return context.EmptyObjectType;
        if (!HasVariadic(infos)
            && await host.DeferredReferenceAsync(node, false, cancellation).ConfigureAwait(false))
            return node is TupleTypeNode { Elements.Count: 0 } ? target
                : await objects.DeferredReferenceAsync(target, node, null, cancellation: cancellation).ConfigureAwait(false);
        Type[] types = node is ArrayTypeNode array ? [await FromNodeAsync(array.ElementType!, cancellation).ConfigureAwait(false)]
            : await NodesAsync(((TupleTypeNode)node).Elements!, cancellation).ConfigureAwait(false);
        return target is TupleType tuple ? await tuples.NormalizeReferenceAsync(
            tuple,
            types,
            ObjectFlags.FromTypeNode,
            cancellation).ConfigureAwait(false)
            : context.CreateTypeReference((InterfaceType)target, types, ObjectFlags.FromTypeNode);
    }

    private static TupleElementInfo[] ElementInfos(NodeList elements)
    {
        var infos = new TupleElementInfo[elements.Count];
        for (int i = 0; i < infos.Length; i++)
            infos[i] = ElementInfo(elements[i]);
        return infos;
    }

    private static bool HasVariadic(TupleElementInfo[] infos)
    {
        foreach (var info in infos)
            if ((info.Flags & ElementFlags.Variadic) != 0)
                return true;
        return false;
    }

    private async ValueTask<Type> RestAsync(SyntaxNode node, CancellationToken cancellation)
    {
        var inner = ((ITypedNode)node).Type!;
        return await FromNodeAsync(ArrayElementNode(inner) ?? inner, cancellation).ConfigureAwait(false);
    }

    private ValueTask<Type> OptionalAsync(Type type, bool property, CancellationToken cancellation)
    {
        if (!context.StrictNullChecks)
            return ValueTask.FromResult(type);
        var missing = property ? context.UndefinedOrMissingType : context.UndefinedType;
        return type == missing || type is UnionType union && union.Types[0] == missing ? ValueTask.FromResult(type)
            : algebra.UnionAsync([type, missing], cancellation: cancellation);
    }

    internal Type UniqueSymbol(SyntaxNode? node)
    {
        while (node is ParenthesizedTypeNode)
            node = node.Parent;
        bool valid = node switch
        {
            VariableDeclarationNode { Name: IdentifierNode, Parent: VariableDeclarationListNode { Parent: VariableStatementNode } list }
                => (list.Flags & NodeFlags.Const) != 0,
            PropertyDeclarationNode property => SemanticSyntax.HasModifier(property, K.ReadonlyKeyword)
                && SemanticSyntax.IsStatic(property),
            PropertySignatureDeclarationNode property => SemanticSyntax.HasModifier(property, K.ReadonlyKeyword),
            _ => false
        };
        return valid && symbols.Declaration(node!) is { } symbol ? context.GetUniqueSymbolType(symbol) : context.ESSymbolType;
    }

    internal static SyntaxNode? ArrayElementNode(SyntaxNode node)
    {
        while (true)
        {
            if (node is ParenthesizedTypeNode parenthesized)
            {
                node = parenthesized.Type!;
                continue;
            }
            if (node is ArrayTypeNode array)
                return array.ElementType;
            if (node is TupleTypeNode { Elements.Count: 1 } tuple)
            {
                var element = tuple.Elements[0];
                if (element.Kind == K.RestType || element is NamedTupleMemberNode { DotDotDotToken: not null })
                {
                    node = ((ITypedNode)element).Type!;
                    continue;
                }
            }
            return null;
        }
    }

    internal static TupleElementInfo ElementInfo(SyntaxNode node)
    {
        var flags = node switch
        {
            OptionalTypeNode or NamedTupleMemberNode { QuestionToken: not null } => ElementFlags.Optional,
            RestTypeNode or NamedTupleMemberNode { DotDotDotToken: not null } => ArrayElementNode(((ITypedNode)node).Type!) is null
                ? ElementFlags.Variadic
                : ElementFlags.Rest,
            _ => ElementFlags.Required
        };
        return new(flags, node is NamedTupleMemberNode or ParameterDeclarationNode ? node : null);
    }
}
