using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TypeScript.Compiler.Binding;
using F = TypeScript.Compiler.Checking.TypeFlags;
using O = TypeScript.Compiler.Checking.ObjectFlags;

namespace TypeScript.Compiler.Checking;

// These operations require the checker's relations, member resolution and
// constraints. There is deliberately no default implementation of those services.
internal interface ITypeAlgebraHost
{
    ValueTask<Type?> GetBaseConstraintAsync(Type type, CancellationToken cancellation);

    ValueTask<bool> IsSubtypeAsync(Type source, Type target, bool strict, CancellationToken cancellation);

    ValueTask<bool> IsDerivedFromAsync(Type source, Type target, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Symbol>> GetPropertiesAsync(Type type, CancellationToken cancellation);

    ValueTask<Type> GetTypeOfSymbolAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<Type?> GetPropertyTypeAsync(Type type, Utf8String name, CancellationToken cancellation);

    ValueTask<bool> IsEmptyAnonymousObjectAsync(Type type, CancellationToken cancellation);

    ValueTask<bool> IsEmptyObjectAsync(Type type, CancellationToken cancellation);

    ValueTask<bool> IsGenericIndexAsync(Type type, CancellationToken cancellation);

    ValueTask<bool> MatchesPatternAsync(Type literal, Type pattern, CancellationToken cancellation);

    void ReportComplexity(Utf8String operation, long size);

    void TemplateLiteralTooLarge();
}

internal sealed partial class TypeAlgebra(TypeContext context, TypeOrder order, ITypeAlgebraHost host)
{
    private static readonly bool UseUnionMask = Environment.GetEnvironmentVariable("TSHARP_UNION_MASK") != "legacy";
    private static readonly bool VerifyUnionMask = Environment.GetEnvironmentVariable("TSHARP_UNION_SHADOW") == "1";
    internal TypeOrder Order => order;
    private readonly Dictionary<(uint First, uint Second, UnionReduction Reduction, TypeCacheKey Alias), Type> unionPairs = [];
    private readonly UnionPairCache pairCache = new();
    private readonly TypeCacheMap2<IntersectionFlags, Type> intersections = new();
    private readonly TypeCacheMap<List<Type>> subtypeReductions = new();
    private readonly Stack<List<Type>> pairInputPool = new();
    private List<Type> mergeScratch = [];

    internal ValueTask<Type> UnionAsync(Type first, Type second, UnionReduction reduction = UnionReduction.Literal,
        TypeAlias? alias = null, Type? origin = null, CancellationToken cancellation = default)
        => UnionSmallAsync(first, second, null, reduction, alias, origin, cancellation);

    internal ValueTask<Type> UnionAsync(Type first, Type second, Type third, UnionReduction reduction = UnionReduction.Literal,
        TypeAlias? alias = null, Type? origin = null, CancellationToken cancellation = default)
        => UnionSmallAsync(first, second, third, reduction, alias, origin, cancellation);

    private ValueTask<Type> UnionSmallAsync(Type first, Type second, Type? third, UnionReduction reduction,
        TypeAlias? alias, Type? origin, CancellationToken cancellation)
    {
        var list = pairInputPool.Count != 0 ? pairInputPool.Pop() : new List<Type>(3);
        list.Add(first);
        list.Add(second);
        if (third is not null)
            list.Add(third);
        var pending = UnionAsync(list, reduction, alias, origin, cancellation);
        if (pending.IsCompletedSuccessfully)
        {
            var result = pending.Result;
            ReturnPairInput(list);
            return ValueTask.FromResult(result);
        }
        return AwaitPairInputAsync(pending, list);
    }

    private async ValueTask<Type> AwaitPairInputAsync(ValueTask<Type> pending, List<Type> list)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            ReturnPairInput(list);
        }
    }

    private void ReturnPairInput(List<Type> list)
    {
        list.Clear();
        pairInputPool.Push(list);
    }
    private List<int> runs = [];
    private List<int> nextRuns = [];

    private void RequireOwned(IReadOnlyList<Type> types, TypeAlias? alias = null)
    {
        for (int i = 0; i < types.Count; i++)
            context.RequireOwned(types[i]);
        if (alias is not null)
        {
            var arguments = alias.TypeArguments;
            for (int i = 0; i < arguments.Count; i++)
                context.RequireOwned(arguments[i]);
        }
    }

    internal ValueTask<Type> UnionAsync(IReadOnlyList<Type> types, UnionReduction reduction = UnionReduction.Literal,
        TypeAlias? alias = null, Type? origin = null, CancellationToken cancellation = default)
    {
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return UnionYieldedAsync(types, reduction, alias, origin, cancellation);
        return UnionCoreAsync(types, reduction, alias, origin, cancellation);
    }

    private async ValueTask<Type> UnionYieldedAsync(IReadOnlyList<Type> types, UnionReduction reduction,
        TypeAlias? alias, Type? origin, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await UnionCoreAsync(types, reduction, alias, origin, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> UnionCoreAsync(IReadOnlyList<Type> types, UnionReduction reduction,
        TypeAlias? alias, Type? origin, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        RequireOwned(types, alias);
        if (origin is not null)
            context.RequireOwned(origin);
        if (types.Count == 0)
            return context.NeverType;
        if (types.Count == 1)
            return types[0];
        bool cacheable = UnionPairCache.Enabled && types.Count <= 4;
        if (cacheable && pairCache.TryGet(types, reduction, alias, origin, out var direct))
            return direct!;
        if (types.Count == 2 && origin is null)
        {
            uint first = types[0].Id, second = types[1].Id;
            if (first > second)
                (first, second) = (second, first);
            if (types[0] is UnionType || types[1] is UnionType)
            {
                var key = (first, second, reduction, alias is null ? default : TypeCacheKey.Union([], null, alias));
                if (unionPairs.TryGetValue(key, out var cached))
                {
                    if (cacheable && cached != context.ErrorType)
                        pairCache.Set(types, reduction, alias, null, cached);
                    return cached;
                }
                var result = await UnionWorker(types, reduction, alias, null, cancellation).ConfigureAwait(false);
                unionPairs[key] = result;
                if (cacheable && result != context.ErrorType)
                    pairCache.Set(types, reduction, alias, null, result);
                return result;
            }
            var plain = await UnionWorker(types, reduction, alias, null, cancellation).ConfigureAwait(false);
            if (cacheable && plain != context.ErrorType)
                pairCache.Set(types, reduction, alias, null, plain);
            return plain;
        }
        var computed = await UnionWorker(types, reduction, alias, origin, cancellation).ConfigureAwait(false);
        if (cacheable && computed != context.ErrorType)
            pairCache.Set(types, reduction, alias, origin, computed);
        return computed;
    }

    private async ValueTask<Type> UnionWorker(IReadOnlyList<Type> types, UnionReduction reduction, TypeAlias? alias,
        Type? origin, CancellationToken cancellation)
    {
        var (set, includes) = AddUnionTypes(types, cancellation);
        if (reduction != UnionReduction.None)
        {
            if ((includes & F.AnyOrUnknown) != 0)
                return (includes & F.Any) == 0 ? context.UnknownType : IncludedAny(includes);
            if ((includes & F.Undefined) != 0 && set.Count >= 2 && set[0] == context.UndefinedType && set[1] == context.MissingType)
                set.RemoveAt(1);
            if ((includes & (F.Enum | F.Literal | F.UniqueESSymbol | F.TemplateLiteral | F.StringMapping)) != 0
                || (includes & (F.Void | F.Undefined)) == (F.Void | F.Undefined))
            {
                for (int i = set.Count - 1; i >= 0; i--)
                {
                    var type = set[i];
                    var flags = type.Flags;
                    if ((flags & (F.StringLiteral | F.TemplateLiteral | F.StringMapping)) != 0 && (includes & F.String) != 0
                        || (flags & F.NumberLiteral) != 0 && (includes & F.Number) != 0
                        || (flags & F.BigIntLiteral) != 0 && (includes & F.BigInt) != 0
                        || (flags & F.UniqueESSymbol) != 0 && (includes & F.ESSymbol) != 0
                        || reduction == UnionReduction.Subtype && (flags & F.Undefined) != 0 && (includes & F.Void) != 0
                        || type is LiteralType literal && literal.IsFreshLiteral && set.BinarySearch(literal.RegularType, order) >= 0)
                        set.RemoveAt(i);
                }
            }
            if ((includes & F.StringLiteral) != 0 && (includes & (F.TemplateLiteral | F.StringMapping)) != 0)
            {
                var patterns = set.Where(IsPatternLiteral).ToArray();
                for (int i = set.Count - 1; i >= 0; i--)
                    if ((set[i].Flags & F.StringLiteral) != 0)
                        foreach (var pattern in patterns)
                            if (await host.MatchesPatternAsync(set[i], pattern, cancellation).ConfigureAwait(false))
                            {
                                set.RemoveAt(i);
                                break;
                            }
            }
            if ((includes & F.IncludesConstrainedTypeVariable) != 0)
                await RemoveConstrainedVariables(set, cancellation).ConfigureAwait(false);
            if (reduction == UnionReduction.Subtype)
            {
                var reduced = await RemoveSubtypes(set, (includes & F.Object) != 0, cancellation).ConfigureAwait(false);
                if (reduced is null)
                    return context.ErrorType;
                set = reduced;
            }
            if (set.Count == 0)
            {
                bool regular = (includes & F.IncludesNonWideningType) != 0;
                if ((includes & F.Null) != 0)
                    return regular ? context.NullType : context.NullWideningType;
                if ((includes & F.Undefined) != 0)
                    return regular ? context.UndefinedType : context.UndefinedWideningType;
                return context.NeverType;
            }
        }
        if (origin is null && (includes & F.Union) != 0)
        {
            var named = NamedUnions(types, cancellation);
            var covered = new HashSet<Type>();
            long namedCount = 0;
            for (int i = 0; i < named.Count; i++)
            {
                var parts = named[i].Types;
                namedCount += parts.Count;
                for (int j = 0; j < parts.Count; j++)
                    covered.Add(parts[j]);
            }
            var remaining = new List<Type>(set.Count);
            for (int i = 0; i < set.Count; i++)
                if (!covered.Contains(set[i]))
                    remaining.Add(set[i]);
            if (alias is null && named.Count == 1 && remaining.Count == 0)
                return named[0];
            if (namedCount + remaining.Count == set.Count)
            {
                for (int i = 0; i < named.Count; i++)
                    Insert(remaining, named[i]);
                origin = context.NewUnionTypeOwned(remaining);
            }
        }
        var objectFlags = (includes & F.NotPrimitiveUnion) == 0 ? O.PrimitiveUnion : O.None;
        if ((includes & F.Intersection) != 0)
            objectFlags |= O.ContainsIntersections;
        return context.GetUnionFromSortedTypesOwned(set, objectFlags, alias, origin);
    }

    private (List<Type> Types, F Includes) AddUnionTypes(IReadOnlyList<Type> source, CancellationToken cancellation)
    {
        var types = new List<Type>(source.Count);
        F includes = 0;
        // Union constituents are already sorted. Adding another type (often
        // undefined) or union only needs a merge, not another structural sort.
        if (source.Count == 2 && (source[0] is UnionType || source[1] is UnionType))
        {
            var left = source[0] as UnionType;
            var right = source[1] as UnionType;
            if (left is { Alias: not null } or { Origin: not null } || right is { Alias: not null } or { Origin: not null })
                includes |= F.Union;
            int leftCount = left?.Types.Count ?? 1, rightCount = right?.Types.Count ?? 1;
            types.EnsureCapacity(leftCount + rightCount);
            int i = 0, j = 0;
            while (i < leftCount && j < rightCount)
            {
                cancellation.ThrowIfCancellationRequested();
                var a = left is null ? source[0] : left.Types[i];
                var b = right is null ? source[1] : right.Types[j];
                int comparison = order.Compare(a, b);
                AddUnionType(types, ref includes, comparison <= 0 ? a : b);
                if (comparison <= 0)
                    i++;
                if (comparison >= 0)
                    j++;
            }
            for (; i < leftCount; i++)
                AddUnionType(types, ref includes, left is null ? source[0] : left.Types[i]);
            for (; j < rightCount; j++)
                AddUnionType(types, ref includes, right is null ? source[1] : right.Types[j]);
            return (types, includes);
        }
        Type? previous = null;
        for (int si = 0; si < source.Count; si++)
        {
            var type = source[si];
            cancellation.ThrowIfCancellationRequested();
            if (type == previous)
                continue;
            if (type is UnionType union)
            {
                if (union.Alias is not null || union.Origin is not null)
                    includes |= F.Union;
                var constituents = union.TypesSpan;
                for (int k = 0; k < constituents.Length; k++)
                    AddUnionType(types, ref includes, constituents[k]);
            }
            else
                AddUnionType(types, ref includes, type);
            previous = type;
        }
        // Flattened unions frequently arrive as a sequence of ascending runs: the inputs are
        // already-sorted unions, so a descent only appears where one run meets the next. Merging
        // the runs bottom-up costs one comparison per element per pass, against an introsort's
        // n log n comparisons over the whole list. Measured on the real project: 59,844 elements
        // arrive with no descent, 53,683 with one, and 42,000 spread over 2..21 descents; the
        // sort path paid 618k comparisons for that last group alone.
        runs.Clear();
        runs.Add(0);
        for (int i = 1; i < types.Count; i++)
            if (order.Compare(types[i - 1], types[i]) > 0)
                runs.Add(i);
        if (runs.Count > 1)
            MergeAscendingRuns(types, runs);
        if (types.Count > 1)
        {
            int unique = 1;
            for (int i = 1; i < types.Count; i++)
                if (types[i] != types[unique - 1])
                    types[unique++] = types[i];
            types.RemoveRange(unique, types.Count - unique);
        }
        return (types, includes);

    }

    private void AddUnionType(List<Type> types, ref F includes, Type type)
    {
        F flags = type.Flags;
        if ((flags & F.Never) != 0)
            return;
        includes |= flags & F.IncludesMask;
        if ((flags & F.Instantiable) != 0)
            includes |= F.IncludesInstantiable;
        if (IsConstrainedVariable(type))
            includes |= F.IncludesConstrainedTypeVariable;
        if (type == context.WildcardType)
            includes |= F.IncludesWildcard;
        if (IsError(type))
            includes |= F.IncludesError;
        if (!context.StrictNullChecks && (flags & F.Nullable) != 0)
        {
            if ((type.ObjectFlags & O.ContainsWideningType) == 0)
                includes |= F.IncludesNonWideningType;
        }
        else
            types.Add(type);
    }

    // Merges the ascending runs whose start offsets are in runStarts, pairwise and bottom-up.
    // The comparator is a total order in which only identical types compare equal, so the
    // merged sequence is exactly what a full sort would produce; duplicates collapse in
    // the caller. Buffers are reused across calls and alternate source/destination between
    // passes, so the final sequence may end up in either one.
    private void MergeAscendingRuns(List<Type> list, List<int> runStarts)
    {
        int count = list.Count;
        runStarts.Add(count);
        var source = list;
        var target = mergeScratch;
        var sourceRuns = runStarts;
        var targetRuns = nextRuns;
        int runCount = sourceRuns.Count - 1;
        while (runCount > 1)
        {
            target.Clear();
            if (target.Capacity < count)
                target.Capacity = count;
            targetRuns.Clear();
            targetRuns.Add(0);
            int r = 0;
            while (r < runCount)
            {
                int start = sourceRuns[r];
                int end = sourceRuns[r + 1];
                if (r + 1 < runCount)
                {
                    int mid = sourceRuns[r + 1];
                    int end2 = sourceRuns[r + 2];
                    int i = start, j = mid;
                    while (i < mid && j < end2)
                        target.Add(order.Compare(source[i], source[j]) <= 0 ? source[i++] : source[j++]);
                    while (i < mid)
                        target.Add(source[i++]);
                    while (j < end2)
                        target.Add(source[j++]);
                    targetRuns.Add(target.Count);
                    r += 2;
                }
                else
                {
                    for (int i = start; i < end; i++)
                        target.Add(source[i]);
                    targetRuns.Add(target.Count);
                    r += 1;
                }
            }
            (source, target) = (target, source);
            (sourceRuns, targetRuns) = (targetRuns, sourceRuns);
            runCount = sourceRuns.Count - 1;
        }
        if (!ReferenceEquals(source, list))
        {
            for (int i = 0; i < count; i++)
                list[i] = source[i];
        }
        sourceRuns.Clear();
    }

    private static List<UnionType> NamedUnions(IReadOnlyList<Type> types, CancellationToken cancellation)
    {
        var result = new List<UnionType>();
        var seen = new HashSet<UnionType>();
        var pending = new Stack<Type>(types.Count);
        for (int i = types.Count - 1; i >= 0; i--)
            pending.Push(types[i]);
        while (pending.TryPop(out var type))
        {
            cancellation.ThrowIfCancellationRequested();
            if (type is not UnionType union)
                continue;
            if (union.Alias is not null || union.Origin is not null and not UnionType)
            {
                if (seen.Add(union))
                    result.Add(union);
            }
            else if (union.Origin is UnionType origin)
                for (int i = origin.Types.Count - 1; i >= 0; i--)
                    pending.Push(origin.Types[i]);
        }
        return result;
    }

    private bool Insert(List<Type> types, Type type)
    {
        int index = types.BinarySearch(type, order);
        if (index >= 0)
            return false;
        types.Insert(~index, type);
        return true;
    }

    private bool IsError(Type type) => type == context.ErrorType || (type.Flags & F.Any) != 0 && type.Alias is not null;

    private Type IncludedAny(F includes) => (includes & F.IncludesWildcard) != 0 ? context.WildcardType
            : (includes & F.IncludesError) != 0 ? context.ErrorType : context.AnyType;

    private static bool IsConstrainedVariable(Type type) =>
        type is IntersectionType && (type.ObjectFlags & O.IsConstrainedTypeVariable) != 0;

    private static (Type Variable, Type Primitive) ConstrainedParts(Type type)
    {
        var types = ((IntersectionType)type).Types;
        return (types[0].Flags & F.TypeVariable) != 0 ? (types[0], types[1]) : (types[1], types[0]);
    }

    private async ValueTask RemoveConstrainedVariables(List<Type> types, CancellationToken cancellation)
    {
        var variables = new List<Type>();
        for (int i = 0; i < types.Count; i++)
            if (IsConstrainedVariable(types[i]))
            {
                var variable = ConstrainedParts(types[i]).Variable;
                if (!variables.Contains(variable))
                    variables.Add(variable);
            }
        for (int vi = 0; vi < variables.Count; vi++)
        {
            cancellation.ThrowIfCancellationRequested();
            var variable = variables[vi];
            var primitives = new HashSet<Type>();
            for (int i = 0; i < types.Count; i++)
                if (IsConstrainedVariable(types[i]))
                {
                    var parts = ConstrainedParts(types[i]);
                    if (parts.Variable == variable)
                        primitives.Add(parts.Primitive);
                }
            var constraint = await host.GetBaseConstraintAsync(variable, cancellation).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Constrained intersection has no base constraint");
            bool all = true;
            if (constraint is UnionType constraintUnion)
            {
                for (int i = 0; i < constraintUnion.Types.Count; i++)
                    if (!primitives.Contains(constraintUnion.Types[i]))
                    {
                        all = false;
                        break;
                    }
            }
            else
                all = primitives.Contains(constraint);
            if (all)
            {
                for (int i = types.Count - 1; i >= 0; i--)
                    if (IsConstrainedVariable(types[i]))
                    {
                        var parts = ConstrainedParts(types[i]);
                        if (parts.Variable == variable && primitives.Contains(parts.Primitive))
                            types.RemoveAt(i);
                    }
                Insert(types, variable);
            }
        }
    }

    private async ValueTask<List<Type>?> RemoveSubtypes(List<Type> types, bool hasObjects, CancellationToken cancellation)
    {
        if (types.Count < 2)
            return types;
        var key = new TypeCacheKey(CollectionsMarshal.AsSpan(types));
        if (subtypeReductions.TryGetValue(key, out var cached))
            return cached;
        bool hasEmptyObject = false;
        if (hasObjects)
            foreach (var type in types)
                if ((type.Flags & F.Object) != 0 && await host.IsEmptyObjectAsync(type, cancellation).ConfigureAwait(false))
                {
                    hasEmptyObject = true;
                    break;
                }
        int length = types.Count, count = 0;
        for (int i = types.Count - 1; i >= 0; i--)
        {
            cancellation.ThrowIfCancellationRequested();
            var source = types[i];
            if (!hasEmptyObject && (source.Flags & F.StructuredOrInstantiable) == 0)
                continue;
            if (source is TypeParameter && await host.GetBaseConstraintAsync(source, cancellation).ConfigureAwait(false) is UnionType)
            {
                var others = new Type[types.Count];
                for (int j = 0; j < others.Length; j++)
                    others[j] = types[j] == source ? context.NeverType : types[j];
                if (await host.IsSubtypeAsync(
                    source,
                    await UnionAsync(others, cancellation: cancellation).ConfigureAwait(false),
                    true,
                    cancellation).ConfigureAwait(false))
                    types.RemoveAt(i);
                continue;
            }
            Symbol? property = null;
            Type? propertyType = null;
            if ((source.Flags & (F.Object | F.Intersection | F.InstantiableNonPrimitive)) != 0)
                foreach (var candidate in await host.GetPropertiesAsync(source, cancellation).ConfigureAwait(false))
                {
                    var type = await host.GetTypeOfSymbolAsync(candidate, cancellation).ConfigureAwait(false);
                    if (type.IsUnit)
                    {
                        property = candidate;
                        propertyType = await RegularTypeAsync(type, cancellation).ConfigureAwait(false);
                        break;
                    }
                }
            foreach (var target in types)
            {
                cancellation.ThrowIfCancellationRequested();
                if (source == target)
                    continue;
                if (count == 100_000)
                {
                    long estimated = (long)(count / (length - i)) * length;
                    if (estimated > 1_000_000)
                    {
                        host.ReportComplexity(Utf8Literals.RemoveSubtypes, estimated);
                        return null;
                    }
                }
                count++;
                if (property is not null && (target.Flags & (F.Object | F.Intersection | F.InstantiableNonPrimitive)) != 0)
                {
                    var targetProperty = await host.GetPropertyTypeAsync(target, property.Name, cancellation).ConfigureAwait(false);
                    if (targetProperty is not null && targetProperty.IsUnit
                        && await RegularTypeAsync(targetProperty, cancellation).ConfigureAwait(false) != propertyType)
                        continue;
                }
                if ((source == context.EmptyObjectType || source == context.UnknownEmptyObjectType) && target.Symbol is not null
                    && await EmptyAnonymous(target, cancellation).ConfigureAwait(false))
                    continue;
                if (await host.IsSubtypeAsync(source, target, true, cancellation).ConfigureAwait(false)
                    && ((Target(source).ObjectFlags & O.Class) == 0 || (Target(target).ObjectFlags & O.Class) == 0
                        || await host.IsDerivedFromAsync(source, target, cancellation).ConfigureAwait(false)))
                {
                    types.RemoveAt(i);
                    break;
                }
            }
        }
        subtypeReductions[key] = types;
        return types;
    }

    private static Type Target(Type type) => (type.ObjectFlags & O.Reference) != 0 ? ((TypeReference)type).ReferencedType : type;

    private ValueTask<bool> EmptyAnonymous(Type type, CancellationToken cancellation) => (type.ObjectFlags & O.Anonymous) != 0
            ? host.IsEmptyAnonymousObjectAsync(type, cancellation) : ValueTask.FromResult(false);

    private static bool Every(Type type, Func<Type, bool> predicate) =>
        type is UnionType union ? union.Types.All(predicate) : predicate(type);

    internal ValueTask<Type> RegularTypeAsync(Type type, CancellationToken cancellation = default)
    {
        context.RequireOwned(type);
        if (type is LiteralType literal)
            return ValueTask.FromResult<Type>(literal.RegularType);
        if (type is not UnionType union)
            return ValueTask.FromResult(type);
        if (union.RegularType is not null)
            return ValueTask.FromResult<Type>(union.RegularType);
        return RegularUnionAsync(union, cancellation);
    }

    private async ValueTask<Type> RegularUnionAsync(UnionType union, CancellationToken cancellation)
    {
        var source = union.Origin is UnionType origin ? origin.Types : union.Types;
        var result = new List<Type>(source.Count);
        bool changed = false;
        for (int i = 0; i < source.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var constituent = source[i];
            var mapped = await RegularTypeAsync(constituent, cancellation).ConfigureAwait(false);
            changed |= mapped != constituent;
            result.Add(mapped);
        }
        var regular = !changed ? (Type)union
            : await UnionAsync(result, UnionReduction.Literal, cancellation: cancellation).ConfigureAwait(false);
        return union.RegularType = regular;
    }

    internal ValueTask<Type?> MapAsync(Type type, Func<Type, ValueTask<Type?>> map, bool noReductions = false,
        CancellationToken cancellation = default)
    {
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return MapYieldedAsync(type, map, noReductions, cancellation);
        return MapCoreAsync(type, map, noReductions, cancellation);
    }

    private async ValueTask<Type?> MapYieldedAsync(Type type, Func<Type, ValueTask<Type?>> map, bool noReductions,
        CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await MapCoreAsync(type, map, noReductions, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type?> MapCoreAsync(Type type, Func<Type, ValueTask<Type?>> map, bool noReductions,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((type.Flags & F.Never) != 0)
            return type;
        if (type is not UnionType union)
        {
            var single = await map(type).ConfigureAwait(false);
            if (single is not null)
                context.RequireOwned(single);
            return single;
        }
        var source = union.Origin is UnionType origin ? origin.Types : union.Types;
        var result = new List<Type>(source.Count);
        bool changed = false;
        for (int i = 0; i < source.Count; i++)
        {
            var constituent = source[i];
            cancellation.ThrowIfCancellationRequested();
            var mapped = constituent is UnionType ? await MapAsync(constituent, map, noReductions, cancellation).ConfigureAwait(false)
                : await map(constituent).ConfigureAwait(false);
            changed |= mapped != constituent;
            if (mapped is not null)
            {
                context.RequireOwned(mapped);
                result.Add(mapped);
            }
        }
        return !changed ? type : result.Count == 0 ? null
            : await UnionAsync(
                result,
                noReductions ? UnionReduction.None : UnionReduction.Literal,
                cancellation: cancellation).ConfigureAwait(false);
    }

    internal Type FilterFlag(Type type, F flag)
    {
        context.RequireOwned(type);
        if (type is not UnionType union)
            return (type.Flags & F.Never) != 0 || (type.Flags & flag) == 0 ? type : context.NeverType;
        var types = union.Types;
        int count = 0;
        for (int i = 0; i < types.Count; i++)
            if ((types[i].Flags & flag) == 0)
                count++;
        if (count == types.Count)
            return type;
        var filtered = new Type[count];
        int index = 0;
        for (int i = 0; i < types.Count; i++)
            if ((types[i].Flags & flag) == 0)
                filtered[index++] = types[i];
        Type? origin = null;
        if (union.Origin is UnionType oldOrigin)
        {
            var originList = new List<Type>(oldOrigin.Types.Count);
            for (int i = 0; i < oldOrigin.Types.Count; i++)
            {
                var part = oldOrigin.Types[i];
                if (part is UnionType || (part.Flags & flag) == 0)
                    originList.Add(part);
            }
            var originTypes = originList.ToArray();
            if (oldOrigin.Types.Count - originTypes.Length == types.Count - filtered.Length)
            {
                if (originTypes.Length == 1)
                    return originTypes[0];
                origin = context.NewUnionTypeOwned(originTypes);
            }
        }
        return context.GetUnionFromSortedTypes(filtered, union.ObjectFlags & (O.PrimitiveUnion | O.ContainsIntersections), origin: origin);
    }

    internal Type FilterFlags(Type type, F flags)
    {
        context.RequireOwned(type);
        if (type is not UnionType union)
            return (type.Flags & F.Never) != 0 || (type.Flags & flags) != 0 ? type : context.NeverType;
        var types = union.Types;
        int count = 0;
        for (int i = 0; i < types.Count; i++)
            if ((types[i].Flags & flags) != 0)
                count++;
        if (count == types.Count)
            return type;
        var filtered = new Type[count];
        int index = 0;
        for (int i = 0; i < types.Count; i++)
            if ((types[i].Flags & flags) != 0)
                filtered[index++] = types[i];
        Type? origin = null;
        if (union.Origin is UnionType oldOrigin)
        {
            var originList = new List<Type>(oldOrigin.Types.Count);
            for (int i = 0; i < oldOrigin.Types.Count; i++)
            {
                var part = oldOrigin.Types[i];
                if (part is UnionType || (part.Flags & flags) != 0)
                    originList.Add(part);
            }
            var originTypes = originList.ToArray();
            if (oldOrigin.Types.Count - originTypes.Length == types.Count - filtered.Length)
            {
                if (originTypes.Length == 1)
                    return originTypes[0];
                origin = context.NewUnionTypeOwned(originTypes);
            }
        }
        return context.GetUnionFromSortedTypes(filtered, union.ObjectFlags & (O.PrimitiveUnion | O.ContainsIntersections), origin: origin);
    }

    internal Type FilterRemove(Type type, Type removed)
    {
        context.RequireOwned(type);
        if (type is not UnionType union)
            return (type.Flags & F.Never) != 0 || !ReferenceEquals(type, removed) ? type : context.NeverType;
        var types = union.Types;
        int count = 0;
        for (int i = 0; i < types.Count; i++)
            if (!ReferenceEquals(types[i], removed))
                count++;
        if (count == types.Count)
            return type;
        var filtered = new Type[count];
        int index = 0;
        for (int i = 0; i < types.Count; i++)
            if (!ReferenceEquals(types[i], removed))
                filtered[index++] = types[i];
        Type? origin = null;
        if (union.Origin is UnionType oldOrigin)
        {
            var originList = new List<Type>(oldOrigin.Types.Count);
            for (int i = 0; i < oldOrigin.Types.Count; i++)
            {
                var part = oldOrigin.Types[i];
                if (part is UnionType || !ReferenceEquals(part, removed))
                    originList.Add(part);
            }
            var originTypes = originList.ToArray();
            if (oldOrigin.Types.Count - originTypes.Length == types.Count - filtered.Length)
            {
                if (originTypes.Length == 1)
                    return originTypes[0];
                origin = context.NewUnionTypeOwned(originTypes);
            }
        }
        return context.GetUnionFromSortedTypes(filtered, union.ObjectFlags & (O.PrimitiveUnion | O.ContainsIntersections), origin: origin);
    }

    internal Type Filter(Type type, Func<Type, bool> predicate)
    {
        context.RequireOwned(type);
        if (type is not UnionType union)
            return (type.Flags & F.Never) != 0 || predicate(type) ? type : context.NeverType;
        // Two passes (count, then fill) instead of Where/ToArray: the predicate runs twice per part,
        // which is safe because it must be pure — the single call site tests flags only.
        var types = union.Types;
        int count = 0;
        for (int i = 0; i < types.Count; i++)
            if (predicate(types[i]))
                count++;
        if (count == types.Count)
            return type;
        var filtered = new Type[count];
        int index = 0;
        for (int i = 0; i < types.Count; i++)
            if (predicate(types[i]))
                filtered[index++] = types[i];
        Type? origin = null;
        if (union.Origin is UnionType oldOrigin)
        {
            var originList = new List<Type>(oldOrigin.Types.Count);
            for (int i = 0; i < oldOrigin.Types.Count; i++)
            {
                var part = oldOrigin.Types[i];
                if (part is UnionType || predicate(part))
                    originList.Add(part);
            }
            var originTypes = originList.ToArray();
            if (oldOrigin.Types.Count - originTypes.Length == types.Count - filtered.Length)
            {
                if (originTypes.Length == 1)
                    return originTypes[0];
                origin = context.NewUnionTypeOwned(originTypes);
            }
        }
        return context.GetUnionFromSortedTypes(filtered, union.ObjectFlags & (O.PrimitiveUnion | O.ContainsIntersections), origin: origin);
    }

    internal async ValueTask<Type> FilterAsync(Type type, Func<Type, ValueTask<bool>> predicate, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if (type is not UnionType union)
            return (type.Flags & F.Never) != 0 || await predicate(type).ConfigureAwait(false) ? type : context.NeverType;
        List<Type> filtered = new(union.TypesSpan.Length);
        var unionTypes = union.TypesSpan;
        for (int i = 0; i < unionTypes.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var part = unionTypes[i];
            if (await predicate(part).ConfigureAwait(false))
                filtered.Add(part);
        }
        if (filtered.Count == unionTypes.Length)
            return type;
        Type? origin = null;
        if (union.Origin is UnionType oldOrigin)
        {
            List<Type> originTypes = new(oldOrigin.TypesSpan.Length);
            var oldTypes = oldOrigin.TypesSpan;
            for (int i = 0; i < oldTypes.Length; i++)
            {
                var part = oldTypes[i];
                if (part is UnionType || await predicate(part).ConfigureAwait(false))
                    originTypes.Add(part);
            }
            if (oldOrigin.Types.Count - originTypes.Count == union.Types.Count - filtered.Count)
            {
                if (originTypes.Count == 1)
                    return originTypes[0];
                origin = context.NewUnionTypeOwned(originTypes);
            }
        }
        return context.GetUnionFromSortedTypes(
            filtered.ToArray(),
            union.ObjectFlags & (O.PrimitiveUnion | O.ContainsIntersections),
            origin: origin);
    }

    internal ValueTask<Type?> MapAsync<TState>(Type type, TState state,
        Func<TState, Type, CancellationToken, ValueTask<Type?>> map, bool noReductions = false, CancellationToken cancellation = default)
    {
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return MapYieldedAsync(type, state, map, noReductions, cancellation);
        return MapCoreAsync(type, state, map, noReductions, cancellation);
    }

    private async ValueTask<Type?> MapYieldedAsync<TState>(Type type, TState state,
        Func<TState, Type, CancellationToken, ValueTask<Type?>> map, bool noReductions, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await MapCoreAsync(type, state, map, noReductions, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type?> MapCoreAsync<TState>(Type type, TState state,
        Func<TState, Type, CancellationToken, ValueTask<Type?>> map, bool noReductions, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((type.Flags & F.Never) != 0)
            return type;
        if (type is not UnionType union)
        {
            var single = await map(state, type, cancellation).ConfigureAwait(false);
            if (single is not null)
                context.RequireOwned(single);
            return single;
        }
        var source = union.Origin is UnionType origin ? origin.Types : union.Types;
        var result = new List<Type>(source.Count);
        bool changed = false;
        for (int i = 0; i < source.Count; i++)
        {
            var constituent = source[i];
            cancellation.ThrowIfCancellationRequested();
            var mapped = constituent is UnionType
                ? await MapAsync(constituent, state, map, noReductions, cancellation).ConfigureAwait(false)
                : await map(state, constituent, cancellation).ConfigureAwait(false);
            changed |= mapped != constituent;
            if (mapped is not null)
            {
                context.RequireOwned(mapped);
                result.Add(mapped);
            }
        }
        return !changed ? type : result.Count == 0 ? null
            : await UnionAsync(result, noReductions ? UnionReduction.None : UnionReduction.Literal, cancellation: cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Type> FilterAsync<TState>(Type type, TState state,
        Func<TState, Type, CancellationToken, ValueTask<bool>> predicate, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if (type is not UnionType union)
            return (type.Flags & F.Never) != 0 || await predicate(state, type, cancellation).ConfigureAwait(false) ? type : context.NeverType;
        var unionTypes = union.TypesSpan;
        var filtered = new List<Type>(unionTypes.Length);
        for (int i = 0; i < unionTypes.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var part = unionTypes[i];
            if (await predicate(state, part, cancellation).ConfigureAwait(false))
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
                if (part is UnionType || await predicate(state, part, cancellation).ConfigureAwait(false))
                    originTypes.Add(part);
            }
            if (oldOrigin.Types.Count - originTypes.Count == union.Types.Count - filtered.Count)
            {
                if (originTypes.Count == 1)
                    return originTypes[0];
                origin = context.NewUnionTypeOwned(originTypes);
            }
        }
        return context.GetUnionFromSortedTypes(
            filtered.ToArray(),
            union.ObjectFlags & (O.PrimitiveUnion | O.ContainsIntersections),
            origin: origin);
    }

    internal static long CrossProductSize(IReadOnlyList<Type> types)
    {
        long size = 1;
        foreach (var type in types)
        {
            if (type is UnionType union)
            {
                if (union.Types.Count > 0 && size > long.MaxValue / union.Types.Count)
                    return long.MaxValue;
                size *= union.Types.Count;
            }
            else if ((type.Flags & F.Never) != 0)
                return 0;
        }
        return size;
    }

    internal bool CheckCrossProduct(IReadOnlyList<Type> types)
    {
        long count = CrossProductSize(types);
        if (count < 100_000)
            return true;
        host.ReportComplexity(Utf8Literals.CrossProduct, count);
        return false;
    }
}
