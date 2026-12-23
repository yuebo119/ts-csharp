using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed partial class FlowNarrowing
{
    private readonly Dictionary<(Type Type, Type Candidate, bool True, bool Derived), Type> narrowedTypes = [];

    internal async ValueTask<Type> NarrowedAsync(
        Type type,
        Type candidate,
        bool assumeTrue,
        bool checkDerived = false,
        CancellationToken cancellation = default)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        context.RequireOwned(candidate);
        var key = (type, candidate, assumeTrue, checkDerived);
        if (type is UnionType && narrowedTypes.TryGetValue(key, out var cached))
            return cached;
        var result = await WorkerAsync(type, candidate, assumeTrue, checkDerived, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (type is UnionType)
            narrowedTypes[key] = result;
        return result;
    }

    private async ValueTask<Type> WorkerAsync(Type type, Type candidate, bool assumeTrue, bool derived, CancellationToken cancellation)
    {
        if (!assumeTrue)
        {
            if (type == candidate)
                return context.NeverType;
            if (derived)
                return await algebra.FilterAsync(
                    type,
                    (Self: this, Candidate: candidate),
                    static async (state, t, token) => !await state.Self.host.DerivedAsync(t, state.Candidate, token).ConfigureAwait(false),
                    cancellation).ConfigureAwait(false);
            if ((type.Flags & TypeFlags.Unknown) != 0)
                type = context.UnknownUnionType;
            var trueType = await NarrowedAsync(type, candidate, true, false, cancellation).ConfigureAwait(false);
            var filtered = await algebra.FilterAsync(
                type,
                (Self: this, TrueType: trueType),
                static async (state, t, token) => !await state.Self.flows.SubsetAsync(t, state.TrueType, token).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);
            return filtered == context.UnknownUnionType ? context.UnknownType : filtered;
        }
        if ((type.Flags & TypeFlags.AnyOrUnknown) != 0 || type == candidate)
            return candidate;
        Utf8String key = type is UnionType union ? await discriminants.KeyAsync(union, cancellation).ConfigureAwait(false) : Utf8String.Empty;
        var narrowed = await algebra.MapAsync(candidate, (Self: this, Target: type, Key: key, Derived: derived),
            static async (state, next, token) =>
            {
                var matching = state.Key.Length != 0
                    ? await state.Self.discriminants.MatchAsync((UnionType)state.Target, next, token).ConfigureAwait(false) ?? state.Target
                    : state.Target;
                var direct = await state.Self.algebra.MapAsync(matching, (Self: state.Self, Next: next, Derived: state.Derived),
                    static async (inner, part, partToken) =>
                    {
                        if (inner.Derived)
                        {
                            if (await inner.Self.host.DerivedAsync(part, inner.Next, partToken).ConfigureAwait(false))
                                return part;
                            if (await inner.Self.host.DerivedAsync(inner.Next, part, partToken).ConfigureAwait(false))
                                return inner.Next;
                        }
                        else
                        {
                            if (await inner.Self.relations.RelatedAsync(part, inner.Next, RelationKind.StrictSubtype, partToken).ConfigureAwait(false))
                                return part;
                            if (await inner.Self.relations.RelatedAsync(inner.Next, part, RelationKind.StrictSubtype, partToken).ConfigureAwait(false))
                                return inner.Next;
                            if (await inner.Self.relations.RelatedAsync(part, inner.Next, RelationKind.Subtype, partToken).ConfigureAwait(false))
                                return part;
                            if (await inner.Self.relations.RelatedAsync(inner.Next, part, RelationKind.Subtype, partToken).ConfigureAwait(false))
                                return inner.Next;
                        }
                        return inner.Self.context.NeverType;
                    }, cancellation: token).ConfigureAwait(false) ?? state.Self.context.NeverType;
                if ((direct.Flags & TypeFlags.Never) == 0)
                    return direct;
                return await state.Self.algebra.MapAsync(state.Target, (Self: state.Self, Next: next, Derived: state.Derived),
                    static async (inner, part, partToken) =>
                {
                    if (inner.Self.predicates.Maybe(part, TypeFlags.Instantiable, partToken))
                    {
                        var constraint = await inner.Self.constraints.BaseConstraintAsync(part, partToken).ConfigureAwait(false)
                            ?? inner.Self.context.UnknownType;
                        bool matches = inner.Derived
                            ? await inner.Self.host.DerivedAsync(inner.Next, constraint, partToken).ConfigureAwait(false)
                            : await inner.Self.relations.RelatedAsync(inner.Next, constraint, RelationKind.Subtype, partToken).ConfigureAwait(false);
                        if (matches)
                            return await inner.Self.algebra.IntersectionAsync(part, inner.Next, cancellation: partToken).ConfigureAwait(false);
                    }
                    return inner.Self.context.NeverType;
                }, cancellation: token).ConfigureAwait(false) ?? state.Self.context.NeverType;
            }, cancellation: cancellation).ConfigureAwait(false) ?? context.NeverType;
        if ((narrowed.Flags & TypeFlags.Never) == 0)
            return narrowed;
        if (await relations.RelatedAsync(candidate, type, RelationKind.Subtype, cancellation).ConfigureAwait(false))
            return candidate;
        if (await relations.RelatedAsync(type, candidate, RelationKind.Assignable, cancellation).ConfigureAwait(false))
            return type;
        if (await relations.RelatedAsync(candidate, type, RelationKind.Assignable, cancellation).ConfigureAwait(false))
            return candidate;
        return await algebra.IntersectionAsync(type, candidate, cancellation: cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Type> PredicateNarrowAsync(FlowState state, Type type, TypePredicate predicate, SyntaxNode call,
        bool assumeTrue, CancellationToken cancellation = default)
    {
        if (predicate.Type is not { } asserted
            || (type.Flags & TypeFlags.Any) != 0 && (asserted == host.GlobalObject || asserted == host.GlobalFunction))
            return type;
        var argument = PredicateArgument(predicate, call);
        if (argument is null)
            return type;
        if (await references.MatchesAsync(state.Reference, argument, cancellation).ConfigureAwait(false))
            return await NarrowedAsync(type, asserted, assumeTrue, cancellation: cancellation).ConfigureAwait(false);
        if (context.StrictNullChecks && await references.ContainsAsync(argument, state.Reference, true, cancellation).ConfigureAwait(false))
        {
            bool removeNullable;
            if (assumeTrue)
                removeNullable = await facts.GetAsync(asserted, TypeFacts.EQUndefined, cancellation).ConfigureAwait(false) == 0;
            else
            {
                removeNullable = true;
                foreach (var part in asserted is UnionType union ? union.Types : (IReadOnlyList<Type>)[asserted])
                    if (await facts.GetAsync(part, TypeFacts.IsUndefinedOrNull, cancellation).ConfigureAwait(false) == 0)
                    {
                        removeNullable = false;
                        break;
                    }
            }
            if (removeNullable)
                type = await facts.AdjustAsync(type, TypeFacts.NEUndefinedOrNull, cancellation).ConfigureAwait(false);
        }
        return await DiscriminantNarrowedAsync(state, type, argument, asserted, assumeTrue, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> CallAsync(
        FlowState state,
        Type type,
        CallExpressionNode call,
        bool assumeTrue,
        CancellationToken cancellation)
    {
        bool matching = false;
        foreach (var argument in call.Arguments!)
            if (await references.MatchesAsync(state.Reference, argument, cancellation).ConfigureAwait(false)
                || await references.ContainsAsync(state.Reference, argument, false, cancellation).ConfigureAwait(false)
                || await references.ContainsAsync(argument, state.Reference, true, cancellation).ConfigureAwait(false))
            {
                matching = true;
                break;
            }
        if (!matching && call.Expression is PropertyAccessExpressionNode access)
            matching = await references.MatchesAsync(state.Reference, access.Expression!, cancellation).ConfigureAwait(false)
                || await references.ContainsAsync(state.Reference, access.Expression!, false, cancellation).ConfigureAwait(false);
        if (matching && (assumeTrue || (call.Flags & NodeFlags.OptionalChain) == 0)
            && await host.EffectsAsync(call, cancellation).ConfigureAwait(false) is { } signature
            && await host.PredicateAsync(
                signature,
                cancellation).ConfigureAwait(false) is { Kind: TypePredicateKind.This or TypePredicateKind.Identifier } predicate)
            return await PredicateNarrowAsync(state, type, predicate, call, assumeTrue, cancellation).ConfigureAwait(false);
        if ((type == context.MissingType || type is UnionType union && union.Types.Contains(context.MissingType))
            && state.Reference is PropertyAccessExpressionNode or ElementAccessExpressionNode
            && call.Expression is PropertyAccessExpressionNode property
            && await references.MatchesAsync(
                FlowReferences.Receiver(state.Reference)!,
                FlowReferences.Candidate(property.Expression!),
                cancellation).ConfigureAwait(false)
            && property.Name is IdentifierNode { Text.Span: var matchedText } && matchedText.SequenceEqual("hasOwnProperty"u8) && call.Arguments!.Count == 1 && await host.AccessNameAsync(
                state.Reference,
                cancellation).ConfigureAwait(false) is { } name
            && StringLike(call.Arguments[0]) == name)
            return await facts.FilterAsync(
                type,
                assumeTrue ? TypeFacts.NEUndefined : TypeFacts.EQUndefined,
                cancellation).ConfigureAwait(false);
        return type;
    }

    private static SyntaxNode? PredicateArgument(TypePredicate predicate, SyntaxNode call)
    {
        if (predicate.Kind is TypePredicateKind.Identifier or TypePredicateKind.AssertsIdentifier)
            return call is CallExpressionNode { Arguments: var arguments }
                && predicate.ParameterIndex >= 0
                && predicate.ParameterIndex < arguments!.Count
                ? arguments[predicate.ParameterIndex] : null;
        var expression = FlowReferences.Receiver(call);
        while (expression is ParenthesizedExpressionNode parent)
            expression = parent.Expression;
        if (expression is not (PropertyAccessExpressionNode or ElementAccessExpressionNode))
            return null;
        expression = FlowReferences.Receiver(expression);
        while (expression is ParenthesizedExpressionNode parent)
            expression = parent.Expression;
        return expression;
    }
}
