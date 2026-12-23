using TypeScript.Compiler.Text;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed partial class FlowNarrowing
{
    private async ValueTask<SyntaxNode?> DiscriminantAccessAsync(
        FlowState state,
        Type type,
        SyntaxNode expression,
        CancellationToken cancellation)
    {
        if (state.Declared is not UnionType && type is not UnionType)
            return null;
        var access = await CandidateAccessAsync(state, expression, cancellation).ConfigureAwait(false);
        if (access is null || await host.AccessNameAsync(access, cancellation).ConfigureAwait(false) is not { } name)
            return null;
        if (state.Declared is UnionType && await flows.SubsetAsync(type, state.Declared, cancellation).ConfigureAwait(false))
            type = state.Declared;
        return type is UnionType union && await discriminants.PropertyAsync(union, name, cancellation).ConfigureAwait(false)
            ? access
            : null;
    }

    private async ValueTask<SyntaxNode?> CandidateAccessAsync(FlowState state, SyntaxNode expression, CancellationToken cancellation)
    {
        if (state.Reference is BindingPatternNode or FunctionExpressionNode or ArrowFunctionNode
            or MethodDeclarationNode { Parent: ObjectLiteralExpressionNode })
        {
            if (expression is IdentifierNode)
            {
                var declaration = symbols.ExportedValue(host.ResolveReference(expression, cancellation))?.ValueDeclaration;
                if (declaration is BindingElementNode or ParameterDeclarationNode && state.Reference == declaration.Parent
                    && ((IInitializedNode)declaration).Initializer is null && (declaration switch
                    { BindingElementNode b => b.DotDotDotToken, ParameterDeclarationNode p => p.DotDotDotToken, _ => null }) is null)
                    return declaration;
            }
        }
        else if (expression is PropertyAccessExpressionNode or ElementAccessExpressionNode)
        {
            if (await references.MatchesAsync(state.Reference, FlowReferences.Receiver(expression)!, cancellation).ConfigureAwait(false))
                return expression;
        }
        else if (expression is IdentifierNode)
        {
            var symbol = host.ResolveReference(expression, cancellation);
            if (AssignmentMarks.Constant(symbol))
            {
                var declaration = symbol.ValueDeclaration!;
                var initializer = CandidateInitializer(declaration);
                if (initializer is PropertyAccessExpressionNode or ElementAccessExpressionNode
                    && await references.MatchesAsync(
                        state.Reference,
                        FlowReferences.Receiver(initializer)!,
                        cancellation).ConfigureAwait(false))
                    return initializer;
                if (declaration is BindingElementNode { Initializer: null })
                {
                    initializer = CandidateInitializer(declaration.Parent!.Parent!);
                    if (initializer is IdentifierNode or PropertyAccessExpressionNode or ElementAccessExpressionNode
                        && await references.MatchesAsync(state.Reference, initializer, cancellation).ConfigureAwait(false))
                        return declaration;
                }
            }
        }
        return null;
    }

    private static SyntaxNode? CandidateInitializer(SyntaxNode declaration)
    {
        var initializer = declaration is VariableDeclarationNode { Type: null } variable ? variable.Initializer : null;
        while (initializer is ParenthesizedExpressionNode parentheses)
            initializer = parentheses.Expression;
        return initializer;
    }

    private readonly struct DiscriminantProperty
    {
        internal readonly Utf8String Name;
        internal readonly Type Property;
        internal readonly bool Valid;

        internal DiscriminantProperty(Utf8String name, Type property)
        {
            Name = name;
            Property = property;
            Valid = true;
        }
    }

    private async ValueTask<DiscriminantProperty> ResolvePropertyAsync(Type type, SyntaxNode access, CancellationToken cancellation)
    {
        if (await host.AccessNameAsync(access, cancellation).ConfigureAwait(false) is not { } name)
            return default;
        bool optional = (access.Flags & NodeFlags.OptionalChain) != 0;
        bool removeNullable = context.StrictNullChecks && (optional || access is PropertyAccessExpressionNode or ElementAccessExpressionNode
            && FlowReferences.Receiver(access) is NonNullExpressionNode) && predicates.Maybe(type, TypeFlags.Nullable, cancellation);
        var nonNull = removeNullable
            ? await facts.FilterAsync(type, TypeFacts.NEUndefinedOrNull, cancellation).ConfigureAwait(false)
            : type;
        var property = await host.FlowPropertyTypeAsync(nonNull, name, false, cancellation).ConfigureAwait(false);
        if (property is null)
            return default;
        if (removeNullable && optional)
            property = await algebra.UnionAsync(property, context.UndefinedType, cancellation: cancellation).ConfigureAwait(false);
        return new(name, property);
    }

    private async ValueTask<Type> FilterDiscriminantsAsync(Type type, Utf8String name, Type narrowed, CancellationToken cancellation)
    {
        context.RequireOwned(type);
        if (type is not UnionType union)
        {
            if ((type.Flags & TypeFlags.Never) != 0)
                return type;
            var single = await host.FlowPropertyTypeAsync(type, name, true, cancellation).ConfigureAwait(false) ?? context.UnknownType;
            return (single.Flags & TypeFlags.Never) == 0 && (narrowed.Flags & TypeFlags.Never) == 0
                && await ComparableAsync(narrowed, single, cancellation).ConfigureAwait(false) ? type : context.NeverType;
        }
        var unionTypes = union.TypesSpan;
        var filtered = new List<Type>(unionTypes.Length);
        for (int i = 0; i < unionTypes.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var part = unionTypes[i];
            var discriminant = await host.FlowPropertyTypeAsync(part, name, true, cancellation).ConfigureAwait(false) ?? context.UnknownType;
            if ((discriminant.Flags & TypeFlags.Never) == 0 && (narrowed.Flags & TypeFlags.Never) == 0
                && await ComparableAsync(narrowed, discriminant, cancellation).ConfigureAwait(false))
                filtered.Add(part);
        }
        if (filtered.Count == unionTypes.Length)
            return type;
        Type? origin = null;
        if (union.Origin is UnionType oldOrigin)
        {
            var originTypes = new List<Type>(oldOrigin.TypesSpan.Length);
            var oldTypes = oldOrigin.TypesSpan;
            for (int i = 0; i < oldTypes.Length; i++)
            {
                var part = oldTypes[i];
                if (part is UnionType)
                {
                    originTypes.Add(part);
                    continue;
                }
                var discriminant = await host.FlowPropertyTypeAsync(part, name, true, cancellation).ConfigureAwait(false) ?? context.UnknownType;
                if ((discriminant.Flags & TypeFlags.Never) == 0 && (narrowed.Flags & TypeFlags.Never) == 0
                    && await ComparableAsync(narrowed, discriminant, cancellation).ConfigureAwait(false))
                    originTypes.Add(part);
            }
            if (oldOrigin.Types.Count - originTypes.Count == union.Types.Count - filtered.Count)
            {
                if (originTypes.Count == 1)
                    return originTypes[0];
                origin = context.NewUnionTypeOwned(originTypes);
            }
        }
        return context.GetUnionFromSortedTypesOwned(
            filtered,
            union.ObjectFlags & (ObjectFlags.PrimitiveUnion | ObjectFlags.ContainsIntersections),
            origin: origin);
    }

    private async ValueTask<Type> DiscriminantFactsAsync(FlowState state, Type type, SyntaxNode expression,
        TypeFacts include, CancellationToken cancellation)
        => await DiscriminantAccessAsync(state, type, expression, cancellation).ConfigureAwait(false) is { } access
            ? await PropertyFactsAsync(type, access, include, cancellation).ConfigureAwait(false) : type;

    private async ValueTask<Type> DiscriminantTypeNameAsync(FlowState state, Type type, SyntaxNode expression,
        Utf8String literal, bool assumeTrue, CancellationToken cancellation)
    {
        if (await DiscriminantAccessAsync(state, type, expression, cancellation).ConfigureAwait(false) is not { } access)
            return type;
        var resolved = await ResolvePropertyAsync(type, access, cancellation).ConfigureAwait(false);
        if (!resolved.Valid)
            return type;
        var narrowed = await TypeNameAsync(resolved.Property, literal, assumeTrue, cancellation).ConfigureAwait(false);
        return await FilterDiscriminantsAsync(type, resolved.Name, narrowed, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> DiscriminantNarrowedAsync(FlowState state, Type type, SyntaxNode expression,
        Type asserted, bool assumeTrue, CancellationToken cancellation)
    {
        if (await DiscriminantAccessAsync(state, type, expression, cancellation).ConfigureAwait(false) is not { } access)
            return type;
        var resolved = await ResolvePropertyAsync(type, access, cancellation).ConfigureAwait(false);
        if (!resolved.Valid)
            return type;
        var narrowed = await NarrowedAsync(resolved.Property, asserted, assumeTrue, cancellation: cancellation).ConfigureAwait(false);
        return await FilterDiscriminantsAsync(type, resolved.Name, narrowed, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> PropertySwitchAsync(Type type, SyntaxNode access, FlowNode flow, CancellationToken cancellation)
    {
        var resolved = await ResolvePropertyAsync(type, access, cancellation).ConfigureAwait(false);
        if (!resolved.Valid)
            return type;
        var narrowed = await SwitchDiscriminantAsync(resolved.Property, flow, cancellation).ConfigureAwait(false);
        return await FilterDiscriminantsAsync(type, resolved.Name, narrowed, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> PropertyFactsAsync(Type type, SyntaxNode access, TypeFacts include,
        CancellationToken cancellation)
    {
        var resolved = await ResolvePropertyAsync(type, access, cancellation).ConfigureAwait(false);
        if (!resolved.Valid)
            return type;
        var narrowed = await facts.FilterAsync(resolved.Property, include, cancellation).ConfigureAwait(false);
        return await FilterDiscriminantsAsync(type, resolved.Name, narrowed, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> UnmatchedEqualityAsync(FlowState state, Type type, SyntaxNode left, SyntaxNode right,
        SyntaxKind op, bool assumeTrue, CancellationToken cancellation)
    {
        if (context.StrictNullChecks)
        {
            if (await references.ContainsAsync(left, state.Reference, true, cancellation).ConfigureAwait(false))
                type = await OptionalContainmentAsync(type, op, right, assumeTrue, cancellation).ConfigureAwait(false);
            else if (await references.ContainsAsync(right, state.Reference, true, cancellation).ConfigureAwait(false))
                type = await OptionalContainmentAsync(type, op, left, assumeTrue, cancellation).ConfigureAwait(false);
        }
        if (await DiscriminantAccessAsync(state, type, left, cancellation).ConfigureAwait(false) is { } leftAccess)
            return await PropertyEqualityAsync(type, leftAccess, op, right, assumeTrue, cancellation).ConfigureAwait(false);
        if (await DiscriminantAccessAsync(state, type, right, cancellation).ConfigureAwait(false) is { } rightAccess)
            return await PropertyEqualityAsync(type, rightAccess, op, left, assumeTrue, cancellation).ConfigureAwait(false);
        if (await ConstructorReferenceAsync(state, left, cancellation).ConfigureAwait(false))
            return await host.ConstructorNarrowAsync(type, op, right, assumeTrue, cancellation).ConfigureAwait(false);
        if (await ConstructorReferenceAsync(state, right, cancellation).ConfigureAwait(false))
            return await host.ConstructorNarrowAsync(type, op, left, assumeTrue, cancellation).ConfigureAwait(false);
        if (right.Kind is SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword
            && left is not (PropertyAccessExpressionNode or ElementAccessExpressionNode))
            return await NarrowAsync(
                state,
                type,
                left,
                (right.Kind == SyntaxKind.TrueKeyword) == op is SyntaxKind.EqualsEqualsToken or SyntaxKind.EqualsEqualsEqualsToken == assumeTrue,
                cancellation).ConfigureAwait(false);
        if (left.Kind is SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword
            && right is not (PropertyAccessExpressionNode or ElementAccessExpressionNode))
            return await NarrowAsync(
                state,
                type,
                right,
                (left.Kind == SyntaxKind.TrueKeyword) == op is SyntaxKind.EqualsEqualsToken or SyntaxKind.EqualsEqualsEqualsToken == assumeTrue,
                cancellation).ConfigureAwait(false);
        return type;
    }

    private async ValueTask<bool> ConstructorReferenceAsync(FlowState state, SyntaxNode expression, CancellationToken cancellation)
    {
        Utf8String? name = expression switch
        {
            PropertyAccessExpressionNode property => SyntaxNameText.Get(property.Name),
            ElementAccessExpressionNode element => StringLike(element.ArgumentExpression!),
            _ => null
        };
        return name == Utf8Literals.Constructor
            && await references.MatchesAsync(state.Reference, FlowReferences.Receiver(expression)!, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> OptionalContainmentAsync(
        Type type,
        SyntaxKind op,
        SyntaxNode value,
        bool assumeTrue,
        CancellationToken cancellation)
    {
        bool equals = op is SyntaxKind.EqualsEqualsToken or SyntaxKind.EqualsEqualsEqualsToken;
        var nullable = op is SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken ? TypeFlags.Nullable : TypeFlags.Undefined;
        var valueType = await host.ExpressionAsync(value, cancellation).ConfigureAwait(false);
        var types = valueType is UnionType union ? union.Types : (IReadOnlyList<Type>)[valueType];
        bool remove = equals != assumeTrue && types.All(t => (t.Flags & nullable) != 0)
            || equals == assumeTrue && types.All(t => (t.Flags & (TypeFlags.AnyOrUnknown | nullable)) == 0);
        return remove ? await facts.AdjustAsync(type, TypeFacts.NEUndefinedOrNull, cancellation).ConfigureAwait(false) : type;
    }

    private async ValueTask<Type> PropertyEqualityAsync(
        Type type,
        SyntaxNode access,
        SyntaxKind op,
        SyntaxNode value,
        bool assumeTrue,
        CancellationToken cancellation)
    {
        if (op is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken && type is UnionType union)
        {
            Utf8String key = await discriminants.KeyAsync(union, cancellation).ConfigureAwait(false);
            if (key.Length != 0 && await host.AccessNameAsync(access, cancellation).ConfigureAwait(false) == key)
            {
                var candidateKey = await algebra.RegularTypeAsync(
                    await host.ExpressionAsync(value, cancellation).ConfigureAwait(false),
                    cancellation).ConfigureAwait(false);
                var candidate = union.ConstituentMap!.GetValueOrDefault(candidateKey);
                if (candidate is not null && candidate != context.UnknownType)
                {
                    if (assumeTrue == (op == SyntaxKind.EqualsEqualsEqualsToken))
                        return candidate;
                    return await host.FlowPropertyTypeAsync(candidate, key, false, cancellation).ConfigureAwait(false) is { IsUnit: true }
                        ? Remove(type, candidate) : type;
                }
            }
        }
        var resolved = await ResolvePropertyAsync(type, access, cancellation).ConfigureAwait(false);
        if (!resolved.Valid)
            return type;
        var narrowed = await EqualityAsync(resolved.Property, op, value, assumeTrue, cancellation).ConfigureAwait(false);
        return await FilterDiscriminantsAsync(type, resolved.Name, narrowed, cancellation).ConfigureAwait(false);
    }
}
