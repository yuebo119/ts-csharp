namespace TypeScript.Compiler.Checking;

internal sealed partial class TypeInference
{
    private async ValueTask<(IReadOnlyList<Type> Sources, IReadOnlyList<Type> Targets)> MatchAsync(State state,
        IReadOnlyList<Type> sources, IReadOnlyList<Type> targets, bool baseIdentity, bool closely, CancellationToken cancellation)
    {
        List<Type>? matchedSources = null;
        List<Type>? matchedTargets = null;
        for (int ti = 0; ti < targets.Count; ti++)
        {
            var target = targets[ti];
            for (int si = 0; si < sources.Count; si++)
            {
                var source = sources[si];
                if (await MatchesAsync(source, target, baseIdentity, closely, cancellation).ConfigureAwait(false))
                {
                    if (!closely)
                        await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
                    matchedSources ??= [];
                    if (!matchedSources.Contains(source))
                        matchedSources.Add(source);
                    matchedTargets ??= [];
                    if (!matchedTargets.Contains(target))
                        matchedTargets.Add(target);
                }
            }
        }
        if (closely && matchedTargets is not null)
        {
            var depths = new Dictionary<Type, int>();
            foreach (var type in matchedTargets)
                depths[type] = await DepthAsync(type, 3, cancellation).ConfigureAwait(false);
            matchedTargets.Sort(
                (left, right) => depths[left] != depths[right] ? depths[right].CompareTo(depths[left]) : order.Compare(left, right));
            foreach (var target in matchedTargets)
                foreach (var source in matchedSources!)
                    if (await MatchesAsync(source, target, baseIdentity, closely, cancellation).ConfigureAwait(false))
                        await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
        }
        if (matchedSources is null)
            return (sources, targets);
        var remainingSources = new List<Type>(sources.Count);
        for (int i = 0; i < sources.Count; i++)
            if (!matchedSources.Contains(sources[i]))
                remainingSources.Add(sources[i]);
        var remainingTargets = new List<Type>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
            if (!matchedTargets!.Contains(targets[i]))
                remainingTargets.Add(targets[i]);
        return (remainingSources, remainingTargets);
    }

    private async ValueTask<bool> MatchesAsync(Type source, Type target, bool baseIdentity, bool closely,
        CancellationToken cancellation)
    {
        if (closely)
            return source is ObjectType && target is ObjectType && source.Symbol is not null && source.Symbol == target.Symbol
                || source.Alias is { TypeArguments.Count: > 0 } a && target.Alias is { } b && a.Symbol == b.Symbol;
        if (baseIdentity && target == context.MissingType)
            return source == target;
        if (ReferenceEquals(source, target))
            return true;
        // 联合匹配按成员乘积调用恒等关系；先归一化并比较标志位，省掉对数百万对不匹配类型的
        // 关系入口、缓存与会话开销。
        if (TypeNormalization.TryNormalizeCached(source, false, out var normalizedSource)
            && TypeNormalization.TryNormalizeCached(target, true, out var normalizedTarget))
        {
            if (ReferenceEquals(normalizedSource, normalizedTarget))
                return true;
            if (normalizedSource.Flags != normalizedTarget.Flags)
                return false;
            if ((normalizedSource.Flags & TypeFlags.Singleton) != 0)
                return true;
        }
        return await relations.RelatedAsync(source, target, RelationKind.Identity, cancellation).ConfigureAwait(false)
            || baseIdentity && ((target.Flags & TypeFlags.String) != 0 && (source.Flags & TypeFlags.StringLiteral) != 0
                || (target.Flags & TypeFlags.Number) != 0 && (source.Flags & TypeFlags.NumberLiteral) != 0);
    }

    private async ValueTask<int> DepthAsync(Type type, int remaining, CancellationToken cancellation)
    {
        using var pendingLease = depthStack.Rent(out var pending);
        pending.Push((type, remaining, 0));
        int result = 0;
        while (pending.TryPop(out var item))
        {
            cancellation.ThrowIfCancellationRequested();
            result = Math.Max(result, item.Depth);
            if (item.Remaining == 0)
                continue;
            IReadOnlyList<Type>? args = item.Type.Alias?.TypeArguments;
            if (args is not { Count: > 0 } && item.Type is TypeReference reference && (reference.ObjectFlags & ObjectFlags.Reference) != 0)
                args = await host.TypeArgumentsAsync(reference, cancellation).ConfigureAwait(false);
            if (args is { Count: > 0 })
                foreach (var argument in args)
                    pending.Push((argument, item.Remaining - 1, item.Depth + 1));
            else if (item.Type is UnionOrIntersectionType composite)
                foreach (var part in composite.TypesSpan)
                    pending.Push((part, item.Remaining, item.Depth));
        }
        return result;
    }

    private readonly struct TwoTypes(Type first, Type second) : IReadOnlyList<Type>
    {
        public int Count => 2;
        public Type this[int index] => index == 0 ? first : second;
        public IEnumerator<Type> GetEnumerator()
        {
            yield return first;
            yield return second;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private async ValueTask MultipleAsync<TTargets>(
        State state,
        Type source,
        TTargets targets,
        TypeFlags flags,
        CancellationToken cancellation)
        where TTargets : IReadOnlyList<Type>
    {
        int variableCount = 0;
        if ((flags & TypeFlags.Union) != 0)
        {
            Type? naked = null;
            var sourceUnion = source is UnionType union ? union.Types : null;
            int sourceCount = sourceUnion?.Count ?? 1;
            bool[]? matched = sourceCount > 1 ? new bool[sourceCount] : null;
            bool singleMatched = false;
            bool circular = false;
            for (int ti = 0; ti < targets.Count; ti++)
            {
                var target = targets[ti];
                if (Info(state, target) is not null)
                {
                    naked = target;
                    variableCount++;
                }
                else
                    for (int i = 0; i < sourceCount; i++)
                    {
                        var part = sourceUnion is null ? source : sourceUnion[i];
                        var priority = state.InferencePriority;
                        state.InferencePriority = InferencePriority.MaxValue;
                        try
                        {
                            await FromAsync(state, part, target, cancellation).ConfigureAwait(false);
                            if (state.InferencePriority == state.Priority)
                            {
                                if (matched is not null) matched[i] = true;
                                else singleMatched = true;
                            }
                            circular |= state.InferencePriority == InferencePriority.Circularity;
                        }
                        finally
                        {
                            state.InferencePriority = Min(state.InferencePriority, priority);
                        }
                    }
            }
            if (variableCount == 0)
            {
                Type? variable = null;
                for (int ti = 0; ti < targets.Count; ti++)
                {
                    if (targets[ti] is not IntersectionType intersection)
                        return;
                    Type? candidate = null;
                    for (int i = 0; i < intersection.Types.Count; i++)
                    {
                        var part = intersection.Types[i];
                        if (Info(state, part) is not null)
                        {
                            candidate = part;
                            break;
                        }
                    }
                    if (candidate is null || variable is not null && variable != candidate)
                        return;
                    variable = candidate;
                }
                if (variable is not null)
                    await PriorityAsync(state, source, variable, InferencePriority.NakedTypeVariable, cancellation).ConfigureAwait(false);
                return;
            }
            if (variableCount == 1 && !circular)
            {
                if (sourceUnion is null)
                {
                    if (!singleMatched)
                        await FromAsync(state, source, naked!, cancellation).ConfigureAwait(false);
                    return;
                }
                List<Type>? unmatched = null;
                for (int i = 0; i < sourceUnion.Count; i++)
                    if (!matched![i])
                        (unmatched ??= new List<Type>()).Add(sourceUnion[i]);
                if (unmatched is not null)
                {
                    await FromAsync(
                        state,
                        await algebra.UnionAsync(unmatched, cancellation: cancellation).ConfigureAwait(false),
                        naked!,
                        cancellation).ConfigureAwait(false);
                    return;
                }
            }
        }
        else
            for (int ti = 0; ti < targets.Count; ti++)
            {
                var target = targets[ti];
                if (Info(state, target) is not null)
                    variableCount++;
                else
                    await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
            }
        if ((flags & TypeFlags.Intersection) != 0 ? variableCount == 1 : variableCount > 0)
            for (int ti = 0; ti < targets.Count; ti++)
            {
                var target = targets[ti];
                if (Info(state, target) is not null)
                    await PriorityAsync(state, source, target, InferencePriority.NakedTypeVariable, cancellation).ConfigureAwait(false);
            }
    }

    private async ValueTask ConditionalAsync(State state, Type source, ConditionalType target, CancellationToken cancellation)
    {
        if (source is ConditionalType conditional)
        {
            var s = await conditionals.NonDistributedAsync(conditional, cancellation).ConfigureAwait(false);
            await FromAsync(state, s.CheckType, target.CheckType, cancellation).ConfigureAwait(false);
            await FromAsync(state, s.ExtendsType, target.ExtendsType, cancellation).ConfigureAwait(false);
            await FromAsync(
                state,
                await constraints.ConditionalTrueAsync(s, cancellation: cancellation).ConfigureAwait(false),
                await constraints.ConditionalTrueAsync(target, cancellation: cancellation).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);
            await FromAsync(
                state,
                await constraints.ConditionalFalseAsync(s, cancellation: cancellation).ConfigureAwait(false),
                await constraints.ConditionalFalseAsync(target, cancellation: cancellation).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);
        }
        else
        {
            Type whenTrue = await constraints.ConditionalTrueAsync(target, cancellation: cancellation).ConfigureAwait(false);
            Type whenFalse = await constraints.ConditionalFalseAsync(target, cancellation).ConfigureAwait(false);
            var priority = state.Priority;
            if (state.Contravariant)
                state.Priority |= InferencePriority.ContravariantConditional;
            try
            {
                await MultipleAsync(state, source, new TwoTypes(whenTrue, whenFalse), target.Flags, cancellation).ConfigureAwait(false);
            }
            finally
            {
                state.Priority = priority;
            }
        }
    }

    private async ValueTask GenericMappedAsync(State state, MappedType source, MappedType target, CancellationToken cancellation)
    {
        await FromAsync(state, await mapped.ConstraintAsync(source, cancellation).ConfigureAwait(false),
            await mapped.ConstraintAsync(target, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
        await FromAsync(state, await mapped.TemplateAsync(source, cancellation).ConfigureAwait(false),
            await mapped.TemplateAsync(target, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
        var sourceName = await mapped.NameAsync(source, cancellation).ConfigureAwait(false);
        var targetName = await mapped.NameAsync(target, cancellation).ConfigureAwait(false);
        if (sourceName is not null && targetName is not null)
            await FromAsync(state, sourceName, targetName, cancellation).ConfigureAwait(false);
    }

    internal ValueTask<bool> TopLevelAsync(Type type, Type parameter, CancellationToken cancellation = default)
        => TopLevelAsync(type, parameter, 0, cancellation);

    private async ValueTask<bool> TopLevelAsync(Type type, Type parameter, int depth, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (type == parameter)
            return true;
        if (type is ConditionalType conditional && depth < 3)
        {
            // Keep branch evaluation lazy and in source order.
            return await TopLevelAsync(
                await constraints.ConditionalTrueAsync(conditional, cancellation: cancellation).ConfigureAwait(false),
                parameter,
                depth + 1,
                cancellation).ConfigureAwait(false)
                || await TopLevelAsync(
                    await constraints.ConditionalFalseAsync(conditional, cancellation).ConfigureAwait(false),
                    parameter,
                    depth + 1,
                    cancellation).ConfigureAwait(false);
        }
        if (type is not UnionOrIntersectionType)
            return false;
        using var pendingLease = topLevelStack.Rent(out var pending);
        pending.Push(type);
        while (pending.TryPop(out var item))
        {
            cancellation.ThrowIfCancellationRequested();
            if (item == parameter)
                return true;
            if (item is UnionOrIntersectionType composite)
            {
                for (int i = composite.Types.Count - 1; i >= 0; i--)
                    pending.Push(composite.Types[i]);
            }
            else if (depth < 3 && item is ConditionalType nested)
            {
                // Keep branch evaluation lazy and in source order.
                if (await TopLevelAsync(
                    await constraints.ConditionalTrueAsync(nested, cancellation: cancellation).ConfigureAwait(false),
                    parameter,
                    depth + 1,
                    cancellation).ConfigureAwait(false)
                    || await TopLevelAsync(
                        await constraints.ConditionalFalseAsync(nested, cancellation).ConfigureAwait(false),
                        parameter,
                        depth + 1,
                        cancellation).ConfigureAwait(false))
                    return true;
            }
        }
        return false;
    }

}
