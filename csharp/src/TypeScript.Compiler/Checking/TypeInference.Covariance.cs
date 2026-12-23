namespace TypeScript.Compiler.Checking;

internal sealed partial class TypeInference
{
    private readonly ReusableStack<Type> covarianceStack = new();
    private readonly ReusableStack<Type> commonSupertypeStack = new();
    private readonly ReusableStack<Type> topLevelStack = new();
    private readonly ReusableStack<(Type Type, int Remaining, int Depth)> depthStack = new();
    internal async ValueTask<Type> CovariantAsync(InferenceInfo info, Signature signature, CancellationToken cancellation = default)
    {
        IReadOnlyList<Type> candidates = info.CandidatesView;
        if (candidates.Count > 1)
        {
            static bool LiteralObject(Type type) => (type.ObjectFlags & (ObjectFlags.ObjectLiteral | ObjectFlags.ArrayLiteral)) != 0;
            int literalCount = 0;
            for (int i = 0; i < candidates.Count; i++)
                if (LiteralObject(candidates[i]))
                    literalCount++;
            if (literalCount != 0)
            {
                var literals = new Type[literalCount];
                var rest = new List<Type>(candidates.Count - literalCount + 1);
                int literalIndex = 0;
                for (int i = 0; i < candidates.Count; i++)
                {
                    var candidate = candidates[i];
                    if (LiteralObject(candidate))
                        literals[literalIndex++] = candidate;
                    else
                        rest.Add(candidate);
                }
                rest.Add(await algebra.UnionAsync(literals, UnionReduction.Subtype, cancellation: cancellation).ConfigureAwait(false));
                candidates = rest;
            }
        }
        bool primitive = await PrimitiveConstraintAsync((TypeParameter)info.Parameter, cancellation).ConfigureAwait(false)
            || await ConstVariableAsync(info.Parameter, cancellation).ConfigureAwait(false);
        bool widenLiterals = !primitive
            && info.TopLevel
            && (info.IsFixed || !await ReturnTopLevelAsync(signature, info.Parameter, cancellation).ConfigureAwait(false));
        if (primitive || widenLiterals)
        {
            var result = new Type[candidates.Count];
            for (int i = 0; i < result.Length; i++)
                result[i] = primitive ? await algebra.RegularTypeAsync(candidates[i], cancellation).ConfigureAwait(false)
                    : await widening.LiteralAsync(candidates[i], cancellation).ConfigureAwait(false);
            candidates = result;
        }
        var inferred = (info.Priority & InferencePriority.PriorityImpliesCombination) != 0
            ? await algebra.UnionAsync(candidates, UnionReduction.Subtype, cancellation: cancellation).ConfigureAwait(false)
            : await CommonSupertypeAsync(candidates, cancellation).ConfigureAwait(false);
        return await widening.GetAsync(inferred, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<bool> PrimitiveConstraintAsync(TypeParameter parameter, CancellationToken cancellation)
    {
        var bound = await constraints.ParameterConstraintAsync(parameter, cancellation).ConfigureAwait(false);
        if (bound is null)
            return false;
        if (bound is ConditionalType conditional)
            bound = await constraints.DefaultConditionalConstraintAsync(conditional, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        const TypeFlags primitiveFlags = TypeFlags.Primitive | TypeFlags.Index | TypeFlags.TemplateLiteral | TypeFlags.StringMapping;
        if (bound is not UnionOrIntersectionType)
            return (bound.Flags & primitiveFlags) != 0;
        using var pendingLease = covarianceStack.Rent(out var pending);
        pending.Push(bound);
        while (pending.TryPop(out var type))
        {
            cancellation.ThrowIfCancellationRequested();
            if ((type.Flags & (TypeFlags.Primitive | TypeFlags.Index | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0)
                return true;
            if (type is UnionOrIntersectionType composite)
                foreach (var part in composite.TypesSpan)
                    pending.Push(part);
        }
        return false;
    }

    private async ValueTask<bool> ReturnTopLevelAsync(Signature signature, Type parameter, CancellationToken cancellation)
    {
        if (await signatures.PredicateAsync(signature, cancellation).ConfigureAwait(false) is { } predicate)
            return predicate.Type is { } type && await TopLevelAsync(type, parameter, cancellation).ConfigureAwait(false);
        return await TopLevelAsync(
            await signatures.ReturnAsync(signature, cancellation).ConfigureAwait(false),
            parameter,
            cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Type> CommonSupertypeAsync(IReadOnlyList<Type> types, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (types.Count == 1)
            return types[0];
        var primary = new Type[types.Count];
        for (int i = 0; i < primary.Length; i++)
        {
            var type = types[i];
            primary[i] = context.StrictNullChecks
                ? algebra.FilterFlag(type, TypeFlags.Nullable)
                : type;
        }
        Type? baseType = null;
        bool literals = true;
        foreach (var type in primary)
        {
            if ((type.Flags & TypeFlags.Never) != 0)
                continue;
            var next = await widening.LiteralBaseAsync(type, cancellation).ConfigureAwait(false);
            baseType ??= next;
            if (next == type || next != baseType)
            {
                literals = false;
                break;
            }
        }
        Type candidate;
        if (literals)
            candidate = await algebra.UnionAsync(primary, cancellation: cancellation).ConfigureAwait(false);
        else
        {
            candidate = await LeftmostAsync(primary, RelationKind.StrictSubtype, cancellation).ConfigureAwait(false);
            bool strict = true;
            foreach (var type in primary)
                if (type != candidate
                    && !await relations.RelatedAsync(type, candidate, RelationKind.StrictSubtype, cancellation).ConfigureAwait(false))
                {
                    strict = false;
                    break;
                }
            if (!strict)
                candidate = await LeftmostAsync(primary, RelationKind.Subtype, cancellation).ConfigureAwait(false);
        }
        bool same = primary.Length == types.Count;
        if (same)
            for (int i = 0; i < primary.Length; i++)
                if (!ReferenceEquals(primary[i], types[i]))
                {
                    same = false;
                    break;
                }
        if (same)
            return candidate;
        var nullable = TypeFlags.None;
        using var pendingLease = commonSupertypeStack.Rent(out var pending);
        for (int i = 0; i < types.Count; i++)
            pending.Push(types[i]);
        while (pending.TryPop(out var type))
            if (type is UnionType union)
                foreach (var part in union.TypesSpan)
                    pending.Push(part);
            else
                nullable |= type.Flags & TypeFlags.Nullable;
        var results = new List<Type> { candidate };
        if ((nullable & TypeFlags.Undefined) != 0)
            results.Add(context.UndefinedType);
        if ((nullable & TypeFlags.Null) != 0)
            results.Add(context.NullType);
        return await algebra.UnionAsync(results, cancellation: cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> LeftmostAsync(IReadOnlyList<Type> types, RelationKind relation, CancellationToken cancellation)
    {
        var candidate = types[0];
        for (int i = 1; i < types.Count; i++)
            if (await relations.RelatedAsync(candidate, types[i], relation, cancellation).ConfigureAwait(false))
                candidate = types[i];
        return candidate;
    }
}
