using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using F = TypeScript.Compiler.Checking.TypeFlags;
using O = TypeScript.Compiler.Checking.ObjectFlags;

namespace TypeScript.Compiler.Checking;

internal sealed partial class TypeAlgebra
{
    private Stack<Type>? intersectionPending;
    private HashSet<Type>? intersectionSeen;

    internal ValueTask<Type> IntersectionAsync(Type first, Type second, IntersectionFlags flags = 0,
        TypeAlias? alias = null, CancellationToken cancellation = default)
    {
        var list = pairInputPool.Count != 0 ? pairInputPool.Pop() : new List<Type>(3);
        list.Add(first);
        list.Add(second);
        var pending = IntersectionAsync(list, flags, alias, cancellation);
        if (pending.IsCompletedSuccessfully)
        {
            var result = pending.Result;
            ReturnPairInput(list);
            return ValueTask.FromResult(result);
        }
        return AwaitPairInputAsync(pending, list);
    }

    internal ValueTask<Type> IntersectionAsync(IReadOnlyList<Type> types, IntersectionFlags flags = 0,
        TypeAlias? alias = null, CancellationToken cancellation = default)
    {
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return IntersectionYieldedAsync(types, flags, alias, cancellation);
        return IntersectionCoreAsync(types, flags, alias, cancellation);
    }

    private async ValueTask<Type> IntersectionYieldedAsync(IReadOnlyList<Type> types, IntersectionFlags flags,
        TypeAlias? alias, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await IntersectionCoreAsync(types, flags, alias, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> IntersectionCoreAsync(IReadOnlyList<Type> types, IntersectionFlags flags,
        TypeAlias? alias, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        RequireOwned(types, alias);
        var (set, includes) = await AddIntersectionTypes(types, cancellation).ConfigureAwait(false);
        if ((includes & F.Never) != 0)
            return set.Contains(context.SilentNeverType) ? context.SilentNeverType : context.NeverType;
        if (context.StrictNullChecks
            && (includes & F.Nullable) != 0
            && (includes & (F.Object | F.NonPrimitive | F.IncludesEmptyObject)) != 0
            || Disjoint(includes, F.NonPrimitive) || Disjoint(includes, F.StringLike) || Disjoint(includes, F.NumberLike)
            || Disjoint(includes, F.BigIntLike) || Disjoint(includes, F.ESSymbolLike) || Disjoint(includes, F.VoidLike))
            return context.NeverType;
        if ((includes & (F.TemplateLiteral | F.StringMapping)) != 0 && (includes & F.StringLiteral) != 0)
        {
            int literalCount = 0;
            for (int i = 0; i < set.Count; i++)
                if ((set[i].Flags & F.StringLiteral) != 0)
                    literalCount++;
            var literals = new Type[literalCount];
            int literalIndex = 0;
            for (int i = 0; i < set.Count; i++)
                if ((set[i].Flags & F.StringLiteral) != 0)
                    literals[literalIndex++] = set[i];
            for (int i = set.Count - 1; i >= 0; i--)
            {
                var pattern = set[i];
                if ((pattern.Flags & (F.TemplateLiteral | F.StringMapping)) == 0)
                    continue;
                foreach (var literal in literals)
                {
                    if (await host.IsSubtypeAsync(literal, pattern, false, cancellation).ConfigureAwait(false))
                    {
                        set.RemoveAt(i);
                        break;
                    }
                    if (IsPatternLiteral(pattern))
                        return context.NeverType;
                }
            }
        }
        if ((includes & F.Any) != 0)
            return IncludedAny(includes);
        if (!context.StrictNullChecks && (includes & F.Nullable) != 0)
            return (includes & F.IncludesEmptyObject) != 0 ? context.NeverType
                : (includes & F.Undefined) != 0 ? context.UndefinedType : context.NullType;
        bool removeSupertypes = (includes & F.String) != 0 && (includes & (F.StringLiteral | F.TemplateLiteral | F.StringMapping)) != 0
            || (includes & (F.Number | F.NumberLiteral)) == (F.Number | F.NumberLiteral)
            || (includes & (F.BigInt | F.BigIntLiteral)) == (F.BigInt | F.BigIntLiteral)
            || (includes & (F.ESSymbol | F.UniqueESSymbol)) == (F.ESSymbol | F.UniqueESSymbol)
            || (includes & (F.Void | F.Undefined)) == (F.Void | F.Undefined)
            || (includes & F.IncludesEmptyObject) != 0 && (includes & F.DefinitelyNonNullable) != 0;
        if (removeSupertypes && (flags & IntersectionFlags.NoSupertypeReduction) == 0)
            for (int i = set.Count - 1; i >= 0; i--)
            {
                var type = set[i];
                if ((type.Flags & F.String) != 0 && (includes & (F.StringLiteral | F.TemplateLiteral | F.StringMapping)) != 0
                    || (type.Flags & F.Number) != 0 && (includes & F.NumberLiteral) != 0
                    || (type.Flags & F.BigInt) != 0 && (includes & F.BigIntLiteral) != 0
                    || (type.Flags & F.ESSymbol) != 0 && (includes & F.UniqueESSymbol) != 0
                    || (type.Flags & F.Void) != 0 && (includes & F.Undefined) != 0
                    || (includes & F.DefinitelyNonNullable) != 0 && await EmptyAnonymous(type, cancellation).ConfigureAwait(false))
                    set.RemoveAt(i);
            }
        if ((includes & F.IncludesMissingType) != 0)
            set[set.IndexOf(context.UndefinedType)] = context.MissingType;
        if (set.Count == 0)
            return context.UnknownType;
        if (set.Count == 1)
            return set[0];
        O objectFlags = 0;
        if (set.Count == 2 && (flags & IntersectionFlags.NoConstraintReduction) == 0)
        {
            int variableIndex = (set[0].Flags & F.TypeVariable) != 0 ? 0 : 1;
            var variable = set[variableIndex];
            var primitive = set[1 - variableIndex];
            if ((variable.Flags & F.TypeVariable) != 0 && ((primitive.Flags & (F.Primitive | F.NonPrimitive)) != 0
                && !IsGenericStringLike(primitive)
                || (includes & F.IncludesEmptyObject) != 0))
            {
                var constraint = await host.GetBaseConstraintAsync(variable, cancellation).ConfigureAwait(false);
                if (constraint is not null && await PrimitiveOrEmptyConstraint(constraint, cancellation).ConfigureAwait(false))
                {
                    if (await host.IsSubtypeAsync(constraint, primitive, true, cancellation).ConfigureAwait(false))
                        return variable;
                    // Identity proves this constituent is a subtype without
                    // comparing every preceding member of a large union.
                    bool someSubtype = constraint is UnionType knownUnion && knownUnion.TypesSpan.BinarySearch(primitive, order) >= 0;
                    if (!someSubtype && constraint is UnionType union)
                        foreach (var constituent in union.TypesSpan)
                            if (await host.IsSubtypeAsync(constituent, primitive, true, cancellation).ConfigureAwait(false))
                            {
                                someSubtype = true;
                                break;
                            }
                    if (!someSubtype && !await host.IsSubtypeAsync(primitive, constraint, true, cancellation).ConfigureAwait(false))
                        return context.NeverType;
                    objectFlags = O.IsConstrainedTypeVariable;
                }
            }
        }
        // NoSupertypeReduction has already affected the constituent set. Only
        // NoConstraintReduction distinguishes cache entries, and suppresses the alias key.
        var cacheFlags = flags & IntersectionFlags.NoConstraintReduction;
        var key = TypeCacheKey.Union(CollectionsMarshal.AsSpan(set), null, cacheFlags == 0 ? alias : null);
        if (intersections.TryGetValue(key, cacheFlags, out var existing))
            return existing;
        Type result;
        if ((includes & F.Union) == 0)
        {
            O propagated = 0;
            for (int i = 0; i < types.Count; i++)
                if ((types[i].Flags & F.Nullable) == 0)
                    propagated |= types[i].ObjectFlags;
            result = context.NewIntersectionTypeOwned(set, objectFlags | propagated & O.PropagatingFlags);
            result.Alias = alias;
        }
        else if (IntersectPrimitiveUnions(set))
            result = await IntersectionAsync(set, flags, alias, cancellation).ConfigureAwait(false);
        else if (AllUndefinedUnions(set))
        {
            bool missing = false;
            for (int i = 0; i < set.Count; i++)
                if (ContainsMissing(set[i]))
                {
                    missing = true;
                    break;
                }
            var undefined = missing ? context.MissingType : context.UndefinedType;
            var filtered = new Type[set.Count];
            for (int i = 0; i < set.Count; i++)
                filtered[i] = FilterFlag(set[i], F.Undefined);
            var intersection = await IntersectionAsync(filtered, flags, cancellation: cancellation).ConfigureAwait(false);
            result = await UnionAsync(intersection, undefined, alias: alias, cancellation: cancellation).ConfigureAwait(false);
        }
        else if (AllNullUnions(set))
        {
            var filtered = new Type[set.Count];
            for (int i = 0; i < set.Count; i++)
                filtered[i] = FilterFlag(set[i], F.Null);
            var intersection = await IntersectionAsync(filtered, flags, cancellation: cancellation).ConfigureAwait(false);
            result = await UnionAsync(intersection, context.NullType, alias: alias, cancellation: cancellation).ConfigureAwait(false);
        }
        else if (set.Count >= 3 && types.Count > 2)
        {
            int middle = set.Count / 2;
            var left = await IntersectionAsync(set.GetRange(0, middle), flags, cancellation: cancellation).ConfigureAwait(false);
            var right = await IntersectionAsync(
                set.GetRange(middle, set.Count - middle),
                flags,
                cancellation: cancellation).ConfigureAwait(false);
            result = await IntersectionAsync(left, right, flags, alias, cancellation).ConfigureAwait(false);
        }
        else
        {
            if (!CheckCrossProduct(set))
                return context.ErrorType;
            var constituents = await CrossProductIntersections(set, flags, cancellation).ConfigureAwait(false);
            bool hasIntersection = false;
            for (int i = 0; i < constituents.Count; i++)
                if (constituents[i] is IntersectionType)
                {
                    hasIntersection = true;
                    break;
                }
            Type? origin = hasIntersection && ConstituentCount(constituents) > ConstituentCount(set)
                ? context.NewIntersectionTypeOwned(set) : null;
            result = await UnionAsync(constituents, alias: alias, origin: origin, cancellation: cancellation).ConfigureAwait(false);
        }
        intersections.Set(key, cacheFlags, result);
        return result;
    }

    private static bool Disjoint(F includes, F domain) => (includes & domain) != 0 && (includes & (F.DisjointDomains & ~domain)) != 0;

    private static bool AllUndefinedUnions(List<Type> set)
    {
        for (int i = 0; i < set.Count; i++)
            if (set[i] is not UnionType union || (union.Types[0].Flags & F.Undefined) == 0)
                return false;
        return true;
    }

    private static bool AllNullUnions(List<Type> set)
    {
        for (int i = 0; i < set.Count; i++)
            if (set[i] is not UnionType union || ((union.Types[0].Flags & F.Null) == 0 && (union.Types[1].Flags & F.Null) == 0))
                return false;
        return true;
    }

    private bool ContainsMissing(Type type) =>
        type == context.MissingType || type is UnionType union && union.Types[0] == context.MissingType;

    private ValueTask<bool> PrimitiveOrEmptyConstraint(Type type, CancellationToken cancellation)
    {
        if (type is not UnionType union)
            return (type.Flags & (F.Primitive | F.NonPrimitive)) != 0 ? ValueTask.FromResult(true) : EmptyAnonymous(type, cancellation);
        // Normalization has already classified every constituent of this union.
        return (union.ObjectFlags & O.PrimitiveUnion) != 0 ? ValueTask.FromResult(true)
            : PrimitiveOrEmptyUnion(union, cancellation);
    }

    private async ValueTask<bool> PrimitiveOrEmptyUnion(UnionType union, CancellationToken cancellation)
    {
        foreach (var constituent in union.TypesSpan)
            if ((constituent.Flags & (F.Primitive | F.NonPrimitive)) == 0
                && !await EmptyAnonymous(constituent, cancellation).ConfigureAwait(false))
                return false;
        return true;
    }

    private async ValueTask<(List<Type> Types, F Includes)> AddIntersectionTypes(IReadOnlyList<Type> source, CancellationToken cancellation)
    {
        var types = new List<Type>(source.Count);
        var seen = Interlocked.Exchange(ref intersectionSeen, null) ?? new();
        var pending = Interlocked.Exchange(ref intersectionPending, null) ?? new();
        try
        {
            for (int i = source.Count - 1; i >= 0; i--)
                pending.Push(source[i]);
            F includes = 0;
            while (pending.TryPop(out var original))
            {
                cancellation.ThrowIfCancellationRequested();
                var type = await RegularTypeAsync(original, cancellation).ConfigureAwait(false);
                var flags = type.Flags;
                if (type is IntersectionType intersection)
                {
                    for (int i = intersection.Types.Count - 1; i >= 0; i--)
                        pending.Push(intersection.Types[i]);
                    continue;
                }
                if (await EmptyAnonymous(type, cancellation).ConfigureAwait(false))
                {
                    if ((includes & F.IncludesEmptyObject) == 0)
                    {
                        includes |= F.IncludesEmptyObject;
                        seen.Add(type);
                        types.Add(type);
                    }
                    continue;
                }
                if ((flags & F.AnyOrUnknown) != 0)
                {
                    if (type == context.WildcardType)
                        includes |= F.IncludesWildcard;
                    if (IsError(type))
                        includes |= F.IncludesError;
                }
                else if (context.StrictNullChecks || (flags & F.Nullable) == 0)
                {
                    if (type == context.MissingType)
                    {
                        includes |= F.IncludesMissingType;
                        type = context.UndefinedType;
                    }
                    if (seen.Add(type))
                    {
                        bool skip = false;
                        if (type.IsUnit && (includes & F.Unit) != 0)
                        {
                            // An enum member is a subtype of the plain literal with the same value.
                            if ((flags & F.EnumLiteral) != 0)
                            {
                                if (MatchingNonEnumLiteral(type) is { } literal)
                                {
                                    int index = types.IndexOf(literal);
                                    if (index >= 0)
                                    {
                                        types[index] = type;
                                        seen.Remove(literal);
                                        seen.Add(type);
                                        includes |= flags & F.IncludesMask;
                                        goto NextType;
                                    }
                                }
                            }
                            else if ((flags & F.StringOrNumberLiteral) != 0 && (includes & F.EnumLiteral) != 0)
                            {
                                foreach (var existing in types)
                                    if (MatchingNonEnumLiteral(existing) == type)
                                    {
                                        skip = true;
                                        break;
                                    }
                            }
                            if (!skip)
                                includes |= F.NonPrimitive;
                        }
                        if (!skip)
                            types.Add(type);
                    }
                }
                includes |= flags & F.IncludesMask;
            NextType:
                ;
            }
            return (types, includes);
        }
        finally
        {
            seen.Clear();
            pending.Clear();
            Interlocked.CompareExchange(ref intersectionSeen, seen, null);
            Interlocked.CompareExchange(ref intersectionPending, pending, null);
        }
    }

    private bool IntersectPrimitiveUnions(List<Type> types)
    {
        int index = types.FindIndex(t => (t.ObjectFlags & O.PrimitiveUnion) != 0);
        if (index < 0)
            return false;
        var unions = new List<UnionType> { (UnionType)types[index] };
        for (int i = index + 1; i < types.Count;)
        {
            if ((types[i].ObjectFlags & O.PrimitiveUnion) != 0)
            {
                unions.Add((UnionType)types[i]);
                types.RemoveAt(i);
            }
            else
                i++;
        }
        if (unions.Count == 1)
            return false;
        List<Type>? legacy = VerifyUnionMask ? IntersectPrimitiveUnionsLegacy(unions) : null;
        List<Type> result;
        if (!UseUnionMask || HasEnumLiteral(unions) || !TryIntersectPrimitiveUnionsByMembership(unions, out var masked))
            result = legacy ?? IntersectPrimitiveUnionsLegacy(unions);
        else
            result = masked;
        if (legacy is not null)
        {
            bool equal = legacy.Count == result.Count;
            for (int i = 0; equal && i < legacy.Count; i++)
                equal = ReferenceEquals(legacy[i], result[i]);
            if (!equal)
                throw new InvalidOperationException($"Primitive union membership mask differs from legacy result: unions={unions.Count}, legacy=[{string.Join(",", legacy.Select(t => $"{t.Id}:{t.Flags}"))}], mask=[{string.Join(",", result.Select(t => $"{t.Id}:{t.Flags}"))}]");
        }
        types[index] = context.GetUnionFromSortedTypesOwned(result, O.PrimitiveUnion);
        return true;
    }

    private List<Type> IntersectPrimitiveUnionsLegacy(List<UnionType> unions)
    {
        var seen = new HashSet<Type>();
        var result = new List<Type>();
        foreach (var union in unions)
            foreach (var type in union.TypesSpan)
                if (seen.Add(type) && EachUnionContains(unions, type))
                {
                    if (type == context.UndefinedType && result.Count != 0 && result[0] == context.MissingType)
                        continue;
                    if (type == context.MissingType && result.Count != 0 && result[0] == context.UndefinedType)
                        result[0] = context.MissingType;
                    else
                        Insert(result, type);
                }
        return result;
    }

    private bool EachUnionContains(List<UnionType> unions, Type type)
    {
        Type? literal = MatchingNonEnumLiteral(type);
        foreach (var union in unions)
            if (!UnionContains(union, type, true) && (literal is null || !union.Types.Contains(literal)))
                return false;
        return true;
    }

    private Type? MatchingNonEnumLiteral(Type type)
    {
        if ((type.Flags & F.EnumLiteral) == 0)
            return null;
        if ((type.Flags & F.StringLiteral) != 0 && type is LiteralType { Value: Utf8String text })
            return context.FindStringLiteralType(text);
        if ((type.Flags & F.NumberLiteral) != 0 && type is LiteralType { Value: double number })
            return context.FindNumberLiteralType(number);
        return null;
    }

    private static bool HasEnumLiteral(List<UnionType> unions)
    {
        foreach (var union in unions)
            foreach (var type in union.TypesSpan)
                if ((type.Flags & F.EnumLiteral) != 0)
                    return true;
        return false;
    }

    private bool TryIntersectPrimitiveUnionsByMembership(List<UnionType> unions, out List<Type> result)
    {
        result = [];
        if (unions.Count > 64)
            return false;
        var masks = new Dictionary<Type, ulong>();
        for (int i = 0; i < unions.Count; i++)
            foreach (var type in unions[i].TypesSpan)
            {
                if ((type.Flags & (F.AnyOrUnknown | F.Undefined)) != 0
                    && type != context.UndefinedType && type != context.MissingType)
                    return false;
                masks[type] = masks.GetValueOrDefault(type) | (1UL << i);
            }
        ulong all = ulong.MaxValue >> (64 - unions.Count);
        var runStarts = new List<int>();
        for (int i = 0; i < unions.Count; i++)
        {
            int start = result.Count;
            ulong earlier = (1UL << i) - 1;
            foreach (var type in unions[i].TypesSpan)
            {
                ulong mask = masks[type];
                if ((mask & earlier) != 0)
                    continue;
                ulong also = type == context.MissingType ? masks.GetValueOrDefault(context.UndefinedType)
                    : type == context.UndefinedType ? masks.GetValueOrDefault(context.MissingType)
                    : PrimitiveContainingLiteral(type, true) is { } primitive ? masks.GetValueOrDefault(primitive) : 0;
                if ((mask | also) == all)
                    result.Add(type);
            }
            if (start > 0 && result.Count > start)
                runStarts.Add(start);
        }
        if (runStarts.Count != 0)
            MergeAscendingRuns(result, runStarts);
        if (context.MissingType != context.UndefinedType)
        {
            int missing = result.IndexOf(context.MissingType), undefined = result.IndexOf(context.UndefinedType);
            if (missing >= 0 && undefined >= 0)
            {
                if (result[0] == context.MissingType)
                    result.RemoveAt(undefined);
                else if (result[0] == context.UndefinedType)
                {
                    result[0] = context.MissingType;
                    result.RemoveAt(missing);
                }
            }
        }
        return true;
    }

    private Type? PrimitiveContainingLiteral(Type type, bool matchSymbol)
    {
        if ((type.Flags & F.StringLiteral) != 0)
            return context.StringType;
        if ((type.Flags & (F.Enum | F.NumberLiteral)) != 0)
            return context.NumberType;
        if ((type.Flags & F.BigIntLiteral) != 0)
            return context.BigIntType;
        if (matchSymbol && (type.Flags & F.UniqueESSymbol) != 0)
            return context.ESSymbolType;
        return null;
    }

    internal bool UnionContains(UnionType union, Type type, bool matchSymbol)
    {
        if (union.Types.Contains(type))
            return true;
        if (type == context.MissingType)
            return union.Types.Contains(context.UndefinedType);
        if (type == context.UndefinedType)
            return union.Types.Contains(context.MissingType);
        return PrimitiveContainingLiteral(type, matchSymbol) is { } primitive && union.Types.Contains(primitive);
    }

    private async ValueTask<List<Type>> CrossProductIntersections(
        IReadOnlyList<Type> types,
        IntersectionFlags flags,
        CancellationToken cancellation)
    {
        long count = CrossProductSize(types);
        var result = new List<Type>();
        for (long i = 0; i < count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var constituents = types.ToArray();
            long n = i;
            for (int j = types.Count - 1; j >= 0; j--)
                if (types[j] is UnionType union)
                {
                    constituents[j] = union.Types[(int)(n % union.Types.Count)];
                    n /= union.Types.Count;
                }
            var intersection = await IntersectionAsync(constituents, flags, cancellation: cancellation).ConfigureAwait(false);
            if ((intersection.Flags & F.Never) == 0)
                result.Add(intersection);
        }
        return result;
    }

    private static long ConstituentCount(IReadOnlyList<Type> types)
    {
        long count = 0;
        var pending = new Stack<Type>(types.Count);
        for (int i = 0; i < types.Count; i++)
            pending.Push(types[i]);
        while (pending.TryPop(out var type))
        {
            if (type is not UnionOrIntersectionType composite || type.Alias is not null)
                count++;
            else if (type is UnionType { Origin: { } origin })
                pending.Push(origin);
            else
                foreach (var part in composite.TypesSpan)
                    pending.Push(part);
        }
        return count;
    }

    internal static bool IsPatternLiteral(Type type) => Pattern(type, false);

    internal static bool IsPatternPlaceholder(Type type) => Pattern(type, true);

    private static bool IsGenericStringLike(Type type) =>
        (type.Flags & (F.TemplateLiteral | F.StringMapping)) != 0 && !IsPatternLiteral(type);

    // Evaluate the mutually recursive pattern predicates without an input-shaped
    // native call chain. False is a definitive result, not a relation-cache state.
    [ThreadStatic] private static ReusableStack<(Type Type, bool Placeholder, bool Finish)>? patternStack;
    [ThreadStatic] private static Dictionary<(Type, bool), bool>? patternValues;

    private static bool Pattern(Type root, bool placeholder)
    {
        var scratch = patternStack ??= new();
        using var pendingLease = scratch.Rent(out var pending);
        var values = patternValues ??= new();
        values.Clear();
        pending.Push((root, placeholder, false));
        while (pending.TryPop(out var frame))
        {
            var type = frame.Type;
            var key = (type, frame.Placeholder);
            if (values.ContainsKey(key))
                continue;
            if (frame.Placeholder && type is IntersectionType intersection)
            {
                if (!frame.Finish)
                {
                    pending.Push((type, true, true));
                    foreach (var part in intersection.TypesSpan)
                        if ((part.Flags & (F.Literal | F.Nullable)) == 0)
                            pending.Push((part, true, false));
                }
                else
                {
                    bool seen = false, valid = true;
                    foreach (var part in intersection.TypesSpan)
                    {
                        if ((part.Flags & (F.Literal | F.Nullable)) != 0 || values[(part, true)])
                            seen = true;
                        else if ((part.Flags & F.Object) == 0)
                        {
                            valid = false;
                            break;
                        }
                    }
                    values[key] = seen && valid;
                }
            }
            else if (frame.Placeholder && (type.Flags & (F.Any | F.String | F.Number | F.BigInt)) != 0)
                values[key] = true;
            else if (type is TemplateLiteralType template)
            {
                if (!frame.Finish)
                {
                    pending.Push((type, frame.Placeholder, true));
                    foreach (var part in template.TypesSpan)
                        pending.Push((part, true, false));
                }
                else
                    values[key] = template.Types.All(t => values[(t, true)]);
            }
            else if (type is StringMappingType mapping)
            {
                if (!frame.Finish)
                {
                    pending.Push((type, frame.Placeholder, true));
                    pending.Push((mapping.Target, true, false));
                }
                else
                    values[key] = values[(mapping.Target, true)];
            }
            else
                values[key] = false;
        }
        return values[(root, placeholder)];
    }
}
