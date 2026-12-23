using TypeScript.Compiler.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal interface IExpressionContextHost
{
    ValueTask<Type> TypeFromNodeAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<Type> CheckExpressionAsync(SyntaxNode node, CheckMode mode, CancellationToken cancellation);

    ValueTask<Type> CheckExpressionRegularLiteralAsync(SyntaxNode node, CheckMode mode, CancellationToken cancellation);

    ValueTask<Type> DeclarationInitializerAsync(SyntaxNode declaration, CheckMode mode, CancellationToken cancellation);

    ValueTask<Type?> ContextualParameterAsync(ParameterDeclarationNode node, CancellationToken cancellation);

    ValueTask<Type?> OtherContextAsync(SyntaxNode node, ContextFlags flags, CancellationToken cancellation);

    ValueTask<Type> DiscriminateJsxContextAsync(JsxAttributesNode node, UnionType type, CancellationToken cancellation);

    ValueTask<Type?> StaticPropertyContextAsync(PropertyDeclarationNode node, ContextFlags flags, CancellationToken cancellation);

    ValueTask<Type?> ContextualPropertyAsync(Type type, Utf8String name, CancellationToken cancellation);

    ValueTask<Type?> ObjectElementContextAsync(SyntaxNode node, ContextFlags flags, CancellationToken cancellation);

    ValueTask<Type> DiscriminateObjectContextAsync(ObjectLiteralExpressionNode node, UnionType type, CancellationToken cancellation);

    ValueTask<Type?> IteratedContextAsync(Type type, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Type>> TypeArgumentsAsync(TypeReference type, CancellationToken cancellation);

    ValueTask<Type> LiteralNameTypeAsync(SyntaxNode name, CancellationToken cancellation);

    ValueTask<bool> ConstArgumentAsync(SyntaxNode node, CancellationToken cancellation);

    bool InlineImportAttributes(SyntaxNode node);
}

internal sealed class ExpressionContexts(TypeContext context, TypeAlgebra algebra, TypeViews views, TypeWidening widening,
    TypeConstraints constraints, TypeInstantiation instantiation, TypePredicates predicates, TypeInference inference,
    TypeProperties properties, SymbolTypes values, TupleTypes tuples, BindingPatterns bindingPatterns,
    Dictionary<Type, SyntaxNode> patterns, IExpressionContextHost host)
{
    // A hand-rolled array stack instead of List<(SyntaxNode, Type?, bool)>: every push/pop and
    // every linear scan of the active context chain copies 24-byte tuples through the write
    // barrier, and this chain is scanned for every contextual type query.
    private struct ContextEntry
    {
        internal SyntaxNode Node;
        internal Type? Type;
        internal bool Cache;
    }

    private ContextEntry[] contexts = new ContextEntry[16];
    private int contextCount;
    private readonly List<(SyntaxNode Node, InferenceContext? Context)> inferences = [];
    private readonly Dictionary<SyntaxNode, Type> contextFree = new(IdentityKeyComparer<SyntaxNode>.Instance);
    internal int ContextDepth => contextCount;
    internal int InferenceDepth => inferences.Count;

    private void PushContext(SyntaxNode node, Type? type, bool cache)
    {
        if (contextCount == contexts.Length)
            Array.Resize(ref contexts, contexts.Length * 2);
        ref var entry = ref contexts[contextCount++];
        entry.Node = node;
        entry.Type = type;
        entry.Cache = cache;
    }

    private void PopContext()
    {
        ref var entry = ref contexts[--contextCount];
        entry.Node = null!;
        entry.Type = null;
        entry.Cache = false;
    }

    internal Type? AppliedContext(SyntaxNode node, ContextFlags flags)
    {
        for (int i = contextCount - 1; i >= 0; i--)
        {
            ref readonly var entry = ref contexts[i];
            if (entry.Node == node && (flags == 0 || !entry.Cache))
                return entry.Type;
        }
        return null;
    }

    internal async ValueTask<T> WithAsync<T>(
        SyntaxNode node,
        Type type,
        Func<ValueTask<T>> action,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        PushContext(node, type, false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            PopContext();
        }
    }

    internal Type? CachedContextFree(SyntaxNode node) => contextFree.GetValueOrDefault(node);

    internal void SetContextFree(SyntaxNode node, Type type)
    {
        context.RequireOwned(type);
        contextFree[node] = type;
    }

    internal async ValueTask<Type> ContextFreeAsync(SyntaxNode node, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (contextFree.TryGetValue(node, out var cached))
            return cached;
        PushContext(node, context.AnyType, false);
        try
        {
            var type = await host.CheckExpressionAsync(node, CheckMode.SkipContextSensitive, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return contextFree[node] = type;
        }
        finally
        {
            PopContext();
        }
    }

    internal async ValueTask<T> CachedAsync<T>(SyntaxNode node, Func<ValueTask<T>> action, CancellationToken cancellation = default)
    {
        var type = await GetAsync(node, cancellation: cancellation).ConfigureAwait(false);
        PushContext(node, type, true);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            PopContext();
        }
    }

    // Non-delegate form of CachedAsync: the caller's own method body plays the action role between
    // the frame's push and its disposal, so hot callers (object literals) avoid the per-call
    // closure display class and delegate. Reentrancy keeps the same LIFO stack discipline.
    internal ValueTask<CachedFrame> EnterCachedAsync(SyntaxNode node, CancellationToken cancellation = default)
    {
        var pending = GetAsync(node, cancellation: cancellation);
        if (pending.IsCompletedSuccessfully)
        {
            PushContext(node, pending.Result, true);
            return ValueTask.FromResult(new CachedFrame(this));
        }
        return EnterCachedSlowAsync(node, pending);
    }

    private async ValueTask<CachedFrame> EnterCachedSlowAsync(SyntaxNode node, ValueTask<Type?> pending)
    {
        var type = await pending.ConfigureAwait(false);
        PushContext(node, type, true);
        return new(this);
    }

    internal readonly struct CachedFrame : IDisposable
    {
        private readonly ExpressionContexts owner;
        internal CachedFrame(ExpressionContexts owner) => this.owner = owner;
        public void Dispose() => owner.PopContext();
    }

    internal InferenceContext? InferenceFor(SyntaxNode node)
    {
        for (int i = inferences.Count - 1; i >= 0; i--)
            if (DeclarationOrder.Ancestor(node, n => n == inferences[i].Node) is not null)
                return inferences[i].Context;
        return null;
    }

    internal ValueTask<Type> CheckWithAsync(SyntaxNode node, Type type, InferenceContext? inferenceContext = null,
        CheckMode mode = 0, CancellationToken cancellation = default)
        => inferenceContext is null ? CheckWithCoreAsync(node, type, null, mode, cancellation)
            : inferenceContext.RunAsync(
                (Self: this, Node: node, Type: type, Inference: inferenceContext, Mode: mode, Cancellation: cancellation),
                static state => state.Self.CheckWithCoreAsync(
                    state.Node, state.Type, state.Inference, state.Mode, state.Cancellation),
                cancellation);

    private async ValueTask<Type> CheckWithCoreAsync(SyntaxNode node, Type type, InferenceContext? inferenceContext,
        CheckMode mode, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        var contextNode = node.Kind == SyntaxKind.JsxAttributes && node.Parent is not JsxSelfClosingElementNode
            ? node.Parent!.Parent!
            : node;
        PushContext(contextNode, type, false);
        inferences.Add((contextNode, inferenceContext));
        try
        {
            var result = await host.CheckExpressionAsync(node,
                mode | CheckMode.Contextual | (inferenceContext is null ? 0 : CheckMode.Inferential), cancellation).ConfigureAwait(false);
            if (predicates.Maybe(result, TypeFlags.Literal, cancellation)
                && await LiteralAsync(
                    result,
                    await InstantiateAsync(type, node, 0, cancellation).ConfigureAwait(false),
                    cancellation).ConfigureAwait(false))
                result = await algebra.RegularTypeAsync(result, cancellation).ConfigureAwait(false);
            return result;
        }
        finally
        {
            inferenceContext?.IntraExpressionSites.Clear();
            inferences.RemoveAt(inferences.Count - 1);
            PopContext();
        }
    }

    internal ValueTask<Type?> GetAsync(SyntaxNode node, ContextFlags flags = 0, CancellationToken cancellation = default)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return GetYieldedAsync(node, flags, cancellation);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if ((node.Flags & NodeFlags.InWithStatement) != 0)
                return ValueTask.FromResult<Type?>(null);
            for (int i = contextCount - 1; i >= 0; i--)
            {
                ref readonly var entry = ref contexts[i];
                if (entry.Node == node && (flags == 0 || !entry.Cache))
                    return ValueTask.FromResult(entry.Type);
            }
            switch (node.Parent)
            {
                case ParenthesizedExpressionNode or NonNullExpressionNode:
                    node = node.Parent;
                    continue;
                case PropertyAssignmentNode or ShorthandPropertyAssignmentNode:
                    return host.ObjectElementContextAsync(node.Parent, flags, cancellation);
                case VariableDeclarationNode or ParameterDeclarationNode or PropertyDeclarationNode or PropertySignatureDeclarationNode
                    when node.Parent is ITypedNode { Type: { } typedAnnotation }
                        && node.Parent is IInitializedNode { Initializer: { } initialized } && initialized == node:
                    return TypeFromNodeNullableAsync(typedAnnotation, cancellation);
                default:
                    return GetSlowAsync(node, flags, cancellation);
            }
        }
    }

    private async ValueTask<Type?> GetYieldedAsync(SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await GetAsync(node, flags, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type?> GetSlowAsync(SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if ((node.Flags & NodeFlags.InWithStatement) != 0)
                return null;
            for (int i = contextCount - 1; i >= 0; i--)
            {
                ref readonly var entry = ref contexts[i];
                if (entry.Node == node && (flags == 0 || !entry.Cache))
                    return entry.Type;
            }
            switch (node.Parent)
            {
                case VariableDeclarationNode or ParameterDeclarationNode or PropertyDeclarationNode or PropertySignatureDeclarationNode
                    or BindingElementNode:
                    if (node.Parent is not IInitializedNode { Initializer: { } initializer } || initializer != node)
                        return null;
                    var declared = await DeclarationAsync(node.Parent, flags, cancellation).ConfigureAwait(false);
                    if (declared is not null)
                        return declared;
                    return (flags & ContextFlags.SkipBindingPatterns) == 0
                        && node.Parent is INamedNode { Name: BindingPatternNode { Elements.Count: > 0 } pattern }
                        ? await bindingPatterns.GetAsync(pattern, true, false, cancellation).ConfigureAwait(false) : null;
                case AsExpressionNode or TypeAssertionNode:
                    if (!SemanticSyntax.ConstAssertion(node.Parent))
                        return await host.TypeFromNodeAsync(((ITypedNode)node.Parent).Type!, cancellation).ConfigureAwait(false);
                    node = node.Parent;
                    continue;
                case SatisfiesExpressionNode satisfies:
                    return await host.TypeFromNodeAsync(satisfies.Type!, cancellation).ConfigureAwait(false);
                case ParenthesizedExpressionNode or NonNullExpressionNode:
                    node = node.Parent;
                    continue;
                case PropertyAssignmentNode or ShorthandPropertyAssignmentNode:
                    return await host.ObjectElementContextAsync(node.Parent, flags, cancellation).ConfigureAwait(false);
                case SpreadAssignmentNode:
                    node = node.Parent.Parent!;
                    continue;
                case ArrayLiteralExpressionNode array:
                    int position = array.Elements!.IndexOf(node);
                    if (position < 0)
                        return null;
                    var arrayContext = await ApparentAsync(array, flags, cancellation).ConfigureAwait(false);
                    // The spread bounds are two integers; the LINQ chain that produced them allocated
                    // four iterators and two arrays on every element contextual query, and almost every
                    // array has no spread at all.
                    var elements = array.Elements!;
                    int firstSpread = -1, lastSpread = -1;
                    for (int i = 0; i < elements.Count; i++)
                        if (elements[i] is SpreadElementNode)
                        {
                            if (firstSpread < 0)
                                firstSpread = i;
                            lastSpread = i;
                        }
                    return await ElementAsync(arrayContext, position, elements.Count, firstSpread, lastSpread,
                        cancellation).ConfigureAwait(false);
                case ConditionalExpressionNode conditional:
                    if (node == conditional.Condition)
                        return null;
                    node = conditional;
                    continue;
                case BinaryExpressionNode binary when binary.Type is null
                    && binary.OperatorToken!.Kind is SyntaxKind.BarBarToken or SyntaxKind.QuestionQuestionToken:
                    var logical = await GetAsync(binary, flags, cancellation).ConfigureAwait(false);
                    return node == binary.Right && (logical is null || patterns.ContainsKey(logical))
                        ? await host.CheckExpressionAsync(binary.Left!, CheckMode.TypeOnly, cancellation).ConfigureAwait(false) : logical;
                case BinaryExpressionNode binary when binary.Type is null
                    && binary.OperatorToken!.Kind is SyntaxKind.AmpersandAmpersandToken or SyntaxKind.CommaToken:
                    if (node != binary.Right)
                        return null;
                    node = binary;
                    continue;
                case BinaryExpressionNode { Type: { } annotation }:
                    return await host.TypeFromNodeAsync(annotation, cancellation).ConfigureAwait(false);
                case ExportAssignmentNode export:
                    return export.Type is null ? null : await host.TypeFromNodeAsync(export.Type, cancellation).ConfigureAwait(false);
                case ArrowFunctionNode or ReturnStatementNode or YieldExpressionNode or AwaitExpressionNode or CallExpressionNode
                    or NewExpressionNode or DecoratorNode or BinaryExpressionNode or TemplateSpanNode or JsxExpressionNode
                    or JsxAttributeNode or JsxSpreadAttributeNode or JsxOpeningElementNode or JsxSelfClosingElementNode or JsxElementNode or ImportAttributeNode:
                    return await host.OtherContextAsync(node, flags, cancellation).ConfigureAwait(false);
                default:
                    return null;
            }
        }
    }

    internal ValueTask<Type?> DeclarationAsync(
        SyntaxNode declaration,
        ContextFlags flags = 0,
        CancellationToken cancellation = default)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return DeclarationYieldedAsync(declaration, flags, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (declaration is ITypedNode { Type: { } annotation })
            return TypeFromNodeNullableAsync(annotation, cancellation);
        return DeclarationSlowAsync(declaration, flags, cancellation);
    }

    private async ValueTask<Type?> DeclarationYieldedAsync(SyntaxNode declaration, ContextFlags flags, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await DeclarationAsync(declaration, flags, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type?> DeclarationSlowAsync(
        SyntaxNode declaration,
        ContextFlags flags,
        CancellationToken cancellation)
    {
        if (declaration is ParameterDeclarationNode parameter)
            return await host.ContextualParameterAsync(parameter, cancellation).ConfigureAwait(false);
        if (declaration is PropertyDeclarationNode property && SemanticSyntax.IsStatic(property))
            return await host.StaticPropertyContextAsync(property, flags, cancellation).ConfigureAwait(false);
        if (declaration is not BindingElementNode element)
            return null;
        var name = element.PropertyName ?? element.Name!;
        if (name is BindingPatternNode || name is ComputedPropertyNameNode computed
            && computed.Expression is not StringLiteralNode and not NumericLiteralNode)
            return null;
        var parent = element.Parent!.Parent!;
        var parentType = await DeclarationAsync(parent, flags, cancellation).ConfigureAwait(false);
        if (parentType is null && parent is not BindingElementNode && parent is IInitializedNode { Initializer: not null })
            parentType = await host.DeclarationInitializerAsync(parent,
                element.DotDotDotToken is null ? CheckMode.Normal : CheckMode.RestBindingElement, cancellation).ConfigureAwait(false);
        if (parentType is null)
            return null;
        if (element.Parent!.Kind == SyntaxKind.ArrayBindingPattern)
            return await ElementAsync(
                parentType,
                ((BindingPatternNode)element.Parent).Elements!.IndexOf(element),
                cancellation: cancellation).ConfigureAwait(false);
        var key = await host.LiteralNameTypeAsync(name, cancellation).ConfigureAwait(false);
        if ((key.Flags & TypeFlags.StringOrNumberLiteralOrUnique) != 0
            && await properties.PropertyAsync(
                parentType,
                MappedMembers.PropertyName(key),
                cancellation: cancellation).ConfigureAwait(false) is { } symbol)
            return await values.GetAsync(symbol, cancellation).ConfigureAwait(false);
        return null;
    }

    private ValueTask<Type?> TypeFromNodeNullableAsync(SyntaxNode node, CancellationToken cancellation)
    {
        var pending = host.TypeFromNodeAsync(node, cancellation);
        if (pending.IsCompletedSuccessfully)
            return ValueTask.FromResult<Type?>(pending.Result);
        return AwaitTypeFromNodeAsync(pending);
    }

    private static async ValueTask<Type?> AwaitTypeFromNodeAsync(ValueTask<Type> pending)
        => await pending.ConfigureAwait(false);

    internal ValueTask<Type?> ApparentAsync(SyntaxNode node, ContextFlags flags = 0, CancellationToken cancellation = default)
    {
        var pending = node is MethodDeclarationNode { Parent: ObjectLiteralExpressionNode }
            ? host.ObjectElementContextAsync(node, flags, cancellation)
            : GetAsync(node, flags, cancellation);
        if (!pending.IsCompletedSuccessfully)
            return ApparentAwaitContextualAsync(pending, node, flags, cancellation);
        return ApparentFromContextualAsync(pending.Result, node, flags, cancellation);
    }

    private ValueTask<Type?> ApparentFromContextualAsync(Type? contextual, SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        var pending = InstantiateAsync(contextual, node, flags, cancellation);
        if (!pending.IsCompletedSuccessfully)
            return ApparentAwaitInstantiatedAsync(pending, node, flags, cancellation);
        return ApparentResultAsync(pending.Result, node, flags, cancellation);
    }

    private async ValueTask<Type?> ApparentAwaitContextualAsync(ValueTask<Type?> pending, SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        var contextual = await pending.ConfigureAwait(false);
        var instantiated = await InstantiateAsync(contextual, node, flags, cancellation).ConfigureAwait(false);
        return await ApparentResultAsync(instantiated, node, flags, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type?> ApparentAwaitInstantiatedAsync(ValueTask<Type?> pending, SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        return await ApparentResultAsync(await pending.ConfigureAwait(false), node, flags, cancellation).ConfigureAwait(false);
    }

    private ValueTask<Type?> ApparentResultAsync(Type? instantiated, SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        if (instantiated is null || (flags & ContextFlags.NoConstraints) != 0 && (instantiated.Flags & TypeFlags.TypeVariable) != 0)
            return ValueTask.FromResult<Type?>(null);
        // Plain object types (interface/class/type-literal contextual types) are already their own
        // apparent type; skip MapAsync's closure/state machine for them.
        if (instantiated is not (UnionType or IntersectionType or MappedType)
            && (instantiated.Flags & (TypeFlags.Instantiable | TypeFlags.StringLike | TypeFlags.NumberLike | TypeFlags.BigIntLike
                | TypeFlags.BooleanLike | TypeFlags.ESSymbolLike | TypeFlags.NonPrimitive | TypeFlags.Unknown | TypeFlags.Index)) == 0)
            return ValueTask.FromResult<Type?>(instantiated);
        return ApparentSlowAsync(instantiated, node, cancellation);
    }

    private async ValueTask<Type?> ApparentSlowAsync(Type instantiated, SyntaxNode node, CancellationToken cancellation)
    {
        var apparent = await algebra.MapAsync(instantiated, views, static async (viewState, part, token) => part is MappedType
            ? part : await viewState.ApparentAsync(part, token).ConfigureAwait(false), true, cancellation).ConfigureAwait(false);
        if (apparent is UnionType union)
        {
            if (node is ObjectLiteralExpressionNode literal)
                return await host.DiscriminateObjectContextAsync(literal, union, cancellation).ConfigureAwait(false);
            if (node is JsxAttributesNode attributes)
                return await host.DiscriminateJsxContextAsync(attributes, union, cancellation).ConfigureAwait(false);
        }
        return apparent;
    }

    internal async ValueTask<Type?> ElementAsync(Type? type, int index, int length = -1, int firstSpread = -1, int lastSpread = -1,
        CancellationToken cancellation = default)
    {
        if (type is null)
            return null;
        return await algebra.MapAsync(type, (Host: host, Values: values, Tuples: tuples, Index: index, Length: length, FirstSpread: firstSpread, LastSpread: lastSpread), static async (state, part, token) =>
        {
            if (part is TypeReference { Target: TupleType tuple } reference)
            {
                var arguments = await state.Host.TypeArgumentsAsync(reference, token).ConfigureAwait(false);
                if ((state.FirstSpread < 0 || state.Index < state.FirstSpread) && state.Index < tuple.FixedLength)
                    return state.Values.NonMissing(arguments[state.Index], (tuple.ElementInfos[state.Index].Flags & ElementFlags.Optional) != 0);
                int offset = state.Length >= 0 && (state.LastSpread < 0 || state.Index > state.LastSpread) ? state.Length - state.Index : 0;
                // Trailing fixed-element count: a reverse scan instead of the Reverse/TakeWhile
                // LINQ chain, which allocated two iterators on every spread-past-element query.
                int endFixed = 0;
                if (offset > 0 && (tuple.CombinedFlags & ElementFlags.Variable) != 0)
                    for (int fixedIndex = tuple.ElementInfos.Count - 1;
                        fixedIndex >= 0 && (tuple.ElementInfos[fixedIndex].Flags & ElementFlags.Fixed) != 0;
                        fixedIndex--)
                        endFixed++;
                if (offset > 0 && offset <= endFixed)
                    return arguments[arguments.Count - offset];
                return await state.Tuples.SliceElementAsync(
                    reference,
                    state.FirstSpread < 0 ? tuple.FixedLength : Math.Min(tuple.FixedLength, state.FirstSpread),
                    state.Length >= 0 && state.LastSpread >= 0 ? Math.Min(endFixed, state.Length - state.LastSpread) : endFixed,
                    noReductions: true, cancellation: token).ConfigureAwait(false);
            }
            if ((state.FirstSpread < 0 || state.Index < state.FirstSpread)
                && await state.Host.ContextualPropertyAsync(
                    part,
                    Utf8String.Format(state.Index),
                    token).ConfigureAwait(false) is { } property)
                return property;
            return await state.Host.IteratedContextAsync(part, token).ConfigureAwait(false);
        }, true, cancellation).ConfigureAwait(false);
    }

    internal ValueTask<Type?> InstantiateAsync(
        Type? type,
        SyntaxNode node,
        ContextFlags flags,
        CancellationToken cancellation = default)
    {
        if (type is null || !predicates.Maybe(type, TypeFlags.Instantiable, cancellation))
            return ValueTask.FromResult<Type?>(type);
        if (InferenceFor(node) is not { } inferenceContext)
            return ValueTask.FromResult<Type?>(type);
        return InstantiateSlowAsync(type, node, flags, inferenceContext, cancellation);
    }

    private async ValueTask<Type?> InstantiateSlowAsync(
        Type type,
        SyntaxNode node,
        ContextFlags flags,
        InferenceContext inferenceContext,
        CancellationToken cancellation)
    {
        if ((flags & ContextFlags.Signature) != 0)
        {
            foreach (var info in inferenceContext.Inferences)
                if (info.HasCandidates || info.Parameter is TypeParameter parameter
                    && await constraints.DefaultAsync(parameter, cancellation).ConfigureAwait(false) is not null)
                {
                    var result = await InstantiableAsync(type, inferenceContext.NonFixingMapper, cancellation).ConfigureAwait(false);
                    if ((result.Flags & (TypeFlags.AnyOrUnknown | TypeFlags.Never)) == 0)
                        return result;
                    break;
                }
        }
        if (inferenceContext.ReturnMapper is { } mapper)
        {
            var result = await InstantiableAsync(type, mapper, cancellation).ConfigureAwait(false);
            if ((result.Flags & (TypeFlags.AnyOrUnknown | TypeFlags.Never)) == 0)
                return result is UnionType union
                    && union.Types.Contains(context.RegularFalseType)
                    && union.Types.Contains(context.RegularTrueType)
                    ? algebra.Filter(result, t => t != context.RegularFalseType && t != context.RegularTrueType) : result;
        }
        return type;
    }

    private async ValueTask<Type> InstantiableAsync(Type type, TypeMapper mapper, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        if ((type.Flags & TypeFlags.Instantiable) != 0)
            return (await instantiation.InstantiateAsync(type, mapper, cancellation: cancellation).ConfigureAwait(false))!;
        if (type is UnionOrIntersectionType composite)
        {
            var types = new List<Type>();
            var parts = composite.TypesSpan;
            for (int i = 0; i < parts.Length; i++)
                types.Add(await InstantiableAsync(parts[i], mapper, cancellation).ConfigureAwait(false));
            return type is UnionType ? await algebra.UnionAsync(
                types,
                UnionReduction.None,
                cancellation: cancellation).ConfigureAwait(false)
                : await algebra.IntersectionAsync(types, cancellation: cancellation).ConfigureAwait(false);
        }
        return type;
    }

    internal async ValueTask<bool> LiteralAsync(Type candidate, Type? contextual, CancellationToken cancellation = default)
    {
        if (contextual is null)
            return false;
        // The work stack only earns its allocation once the walk can actually branch: a single
        // non-composite, non-instantiable contextual type is decided by one flag test.
        if (contextual is not UnionOrIntersectionType && (contextual.Flags & TypeFlags.InstantiableNonPrimitive) == 0)
            return LiteralMatches(candidate, contextual, false, cancellation);
        return await LiteralWorkerAsync(candidate, contextual, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<bool> LiteralWorkerAsync(Type candidate, Type type, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (type is UnionOrIntersectionType composite)
        {
            var parts = composite.TypesSpan;
            for (int i = parts.Length - 1; i >= 0; i--)
                if (await LiteralWorkerAsync(candidate, parts[i], cancellation).ConfigureAwait(false))
                    return true;
            return false;
        }
        if ((type.Flags & TypeFlags.InstantiableNonPrimitive) != 0)
        {
            var constraint = await constraints.BaseConstraintAsync(type, cancellation).ConfigureAwait(false) ?? context.UnknownType;
            return LiteralMatches(candidate, constraint, true, cancellation)
                || await LiteralWorkerAsync(candidate, constraint, cancellation).ConfigureAwait(false);
        }
        return LiteralMatches(candidate, type, false, cancellation);
    }

    private bool LiteralMatches(Type candidate, Type type, bool constraint, CancellationToken cancellation)
        => (constraint ? predicates.Maybe(type, TypeFlags.String, cancellation)
            : (type.Flags & (TypeFlags.StringLiteral | TypeFlags.Index | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0)
            && predicates.Maybe(candidate, TypeFlags.StringLiteral, cancellation)
        || (constraint ? predicates.Maybe(type, TypeFlags.Number, cancellation) : (type.Flags & TypeFlags.NumberLiteral) != 0)
            && predicates.Maybe(candidate, TypeFlags.NumberLiteral, cancellation)
        || (constraint ? predicates.Maybe(type, TypeFlags.BigInt, cancellation) : (type.Flags & TypeFlags.BigIntLiteral) != 0)
            && predicates.Maybe(candidate, TypeFlags.BigIntLiteral, cancellation)
        || !constraint
            && (type.Flags & TypeFlags.BooleanLiteral) != 0
            && predicates.Maybe(candidate, TypeFlags.BooleanLiteral, cancellation)
        || (constraint ? predicates.Maybe(type, TypeFlags.ESSymbol, cancellation) : (type.Flags & TypeFlags.UniqueESSymbol) != 0)
            && predicates.Maybe(candidate, TypeFlags.UniqueESSymbol, cancellation);

    internal ValueTask<bool> ConstAsync(SyntaxNode node, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!TypeParameterQueryPossible(node))
            return ValueTask.FromResult(ConstAssertionChain(node, cancellation));
        return ConstAsyncSlow(node, cancellation);
    }

    internal bool TryConstNonGeneric(SyntaxNode node, CancellationToken cancellation, out bool result)
    {
        cancellation.ThrowIfCancellationRequested();
        if (TypeParameterQueryPossible(node))
        {
            result = false;
            return false;
        }
        result = ConstAssertionChain(node, cancellation);
        return true;
    }

    private bool ConstAssertionChain(SyntaxNode node, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var parent = node.Parent;
            if (parent is not null && SemanticSyntax.ConstAssertion(parent)
                || node is ObjectLiteralExpressionNode && host.InlineImportAttributes(node))
                return true;
            if (parent is ParenthesizedExpressionNode or ArrayLiteralExpressionNode or SpreadElementNode)
                node = parent;
            else if (parent is PropertyAssignmentNode or ShorthandPropertyAssignmentNode or TemplateSpanNode)
                node = parent.Parent!;
            else
                return false;
        }
    }

    private async ValueTask<bool> ConstAsyncSlow(SyntaxNode node, CancellationToken cancellation)
    {
        // The middle branch below resolves the contextual type and then runs const-parameter
        // inference on it; the caller only takes this path once TypeParameterQueryPossible proved it
        // can find a const type parameter.
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var parent = node.Parent;
            if (parent is not null && SemanticSyntax.ConstAssertion(parent)
                || node is ObjectLiteralExpressionNode && host.InlineImportAttributes(node))
                return true;
            if (await host.ConstArgumentAsync(node, cancellation).ConfigureAwait(false)
                && await GetAsync(node, cancellation: cancellation).ConfigureAwait(false) is { } type
                && await inference.ConstVariableAsync(type, cancellation).ConfigureAwait(false))
                return true;
            if (parent is ParenthesizedExpressionNode or ArrayLiteralExpressionNode or SpreadElementNode)
                node = parent;
            else if (parent is PropertyAssignmentNode or ShorthandPropertyAssignmentNode or TemplateSpanNode)
                node = parent.Parent!;
            else
                return false;
        }
    }

    /// <summary>
    /// True when resolving the contextual type of <paramref name="node"/> can plausibly yield a type
    /// that is or contains a const type parameter, which is the only case the const-variable branch
    /// of <see cref="ConstAsync"/> can act on. Two ways in: a type parameter declared by an enclosing
    /// signature, class, interface, alias, mapped type, conditional type or infer clause, or a
    /// contextual type supplied by a callee signature, which is reachable from argument, decorator,
    /// tagged-template and JSX positions. Both walks are pure type tests over the ancestors; anything
    /// not covered here keeps the query, so the shortcut only removes work it can prove irrelevant.
    /// </summary>
    private static bool HasConstTypeParameter(NodeList? parameters)
    {
        if (parameters is null)
            return false;
        for (int i = 0; i < parameters.Count; i++)
            if (parameters[i] is TypeParameterDeclarationNode { Modifiers: { } modifiers })
                for (int j = 0; j < modifiers.Count; j++)
                    if (modifiers[j].Kind == SyntaxKind.ConstKeyword)
                        return true;
        return false;
    }

    private static bool TypeParameterQueryPossible(SyntaxNode node)
    {
        for (var current = node; current is not null; current = current.Parent)
            switch (current.Kind)
            {
                case SyntaxKind.FunctionDeclaration:
                case SyntaxKind.FunctionExpression:
                case SyntaxKind.ArrowFunction:
                case SyntaxKind.MethodDeclaration:
                case SyntaxKind.MethodSignature:
                case SyntaxKind.Constructor:
                case SyntaxKind.GetAccessor:
                case SyntaxKind.SetAccessor:
                case SyntaxKind.CallSignature:
                case SyntaxKind.ConstructSignature:
                case SyntaxKind.FunctionType:
                case SyntaxKind.ConstructorType:
                case SyntaxKind.JSDocSignature:
                    if (HasConstTypeParameter(((IFunctionSignature)current).TypeParameters)) return true;
                    break;
                case SyntaxKind.ClassDeclaration:
                    if (HasConstTypeParameter(((ClassDeclarationNode)current).TypeParameters)) return true;
                    break;
                case SyntaxKind.ClassExpression:
                    if (HasConstTypeParameter(((ClassExpressionNode)current).TypeParameters)) return true;
                    break;
                case SyntaxKind.InterfaceDeclaration:
                    if (HasConstTypeParameter(((InterfaceDeclarationNode)current).TypeParameters)) return true;
                    break;
                case SyntaxKind.TypeAliasDeclaration:
                case SyntaxKind.JSTypeAliasDeclaration:
                    if (HasConstTypeParameter(((TypeAliasDeclarationNode)current).TypeParameters)) return true;
                    break;
                case SyntaxKind.MappedType:
                case SyntaxKind.ConditionalType:
                case SyntaxKind.InferType:
                case SyntaxKind.CallExpression:
                case SyntaxKind.NewExpression:
                case SyntaxKind.TaggedTemplateExpression:
                case SyntaxKind.Decorator:
                case SyntaxKind.JsxOpeningElement:
                case SyntaxKind.JsxSelfClosingElement:
                case SyntaxKind.JsxAttribute:
                case SyntaxKind.JsxSpreadAttribute:
                    return true;
            }
        return false;
    }

    internal async ValueTask<Type> MutableAsync(SyntaxNode node, CheckMode mode, CancellationToken cancellation = default)
    {
        Diagnostics.CompilationCapture.ProbeMark mutableMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            Diagnostics.CompilationCapture.ProbeMark checkMark = Diagnostics.CompilationCapture.Mark();
            bool regularLiteral = context.TraceRecorder is null && node.Kind is SyntaxKind.NumericLiteral or SyntaxKind.StringLiteral
                or SyntaxKind.NoSubstitutionTemplateLiteral or SyntaxKind.BigIntLiteral
                or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword;
            Type type = await (regularLiteral
                ? host.CheckExpressionRegularLiteralAsync(node, mode, cancellation)
                : host.CheckExpressionAsync(node, mode, cancellation)).ConfigureAwait(false);
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectCheckExpr, checkMark);
            Diagnostics.CompilationCapture.ProbeMark constMark = Diagnostics.CompilationCapture.Mark();
            bool constant = await ConstAsync(node, cancellation).ConfigureAwait(false);
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.MutableConst, constMark);
            if (constant)
                return await algebra.RegularTypeAsync(type, cancellation).ConfigureAwait(false);
            if (node is AsExpressionNode or TypeAssertionNode)
                return type;
            Diagnostics.CompilationCapture.ProbeMark contextualMark = Diagnostics.CompilationCapture.Mark();
            Type? contextual = await InstantiateAsync(
                await GetAsync(node, cancellation: cancellation).ConfigureAwait(false),
                node,
                0,
                cancellation).ConfigureAwait(false);
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.MutableContextual, contextualMark);
            Diagnostics.CompilationCapture.ProbeMark widenMark = Diagnostics.CompilationCapture.Mark();
            try
            {
                return await WidenLiteralAsync(type, contextual, cancellation, regularLiteral).ConfigureAwait(false);
            }
            finally
            {
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.MutableWiden, widenMark);
            }
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectMutable, mutableMark);
        }
    }

    internal async ValueTask<Type> WidenLiteralAsync(Type type, Type? contextual, CancellationToken cancellation = default, bool regularLiteral = false)
    {
        // The common primitive-context case (an object-literal property typed `number`/`string`
        // whose initializer is a literal) widens straight to the primitive: LiteralAsync fails
        // whenever the contextual type is not itself literal-shaped, and the widening + regular
        // type steps then collapse to one of the primitive singletons.
        if (type is LiteralType literal && contextual is not null
            && (literal.IsFreshLiteral || regularLiteral)
            && (type.Flags & TypeFlags.EnumLike) == 0
            && contextual is not UnionOrIntersectionType
            && (contextual.Flags & (TypeFlags.InstantiableNonPrimitive | TypeFlags.EnumLike
                | TypeFlags.StringLiteral | TypeFlags.NumberLiteral | TypeFlags.BigIntLiteral
                | TypeFlags.BooleanLiteral | TypeFlags.UniqueESSymbol | TypeFlags.Index
                | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) == 0)
        {
            if ((type.Flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0)
                return context.StringType;
            if ((type.Flags & TypeFlags.NumberLiteral) != 0)
                return context.NumberType;
            if ((type.Flags & TypeFlags.BigIntLiteral) != 0)
                return context.BigIntType;
            if ((type.Flags & TypeFlags.BooleanLiteral) != 0)
                return context.BooleanType;
        }
        if (!await LiteralAsync(type, contextual, cancellation).ConfigureAwait(false))
        {
            type = await widening.LiteralAsync(type, cancellation, regularLiteral).ConfigureAwait(false);
            // The unique-symbol widening is a per-part flag test; routing the common non-union case
            // through MapAsync would allocate a closure per widened literal.
            if (type is UnionType)
                type = (await algebra.MapAsync(type, context, static (ctx, part, _) => ValueTask.FromResult<Type?>(
                    (part.Flags & TypeFlags.UniqueESSymbol) != 0 ? ctx.ESSymbolType : part), cancellation: cancellation).ConfigureAwait(false))!;
            else if ((type.Flags & TypeFlags.UniqueESSymbol) != 0)
                type = context.ESSymbolType;
        }
        return await algebra.RegularTypeAsync(type, cancellation).ConfigureAwait(false);
    }
}
