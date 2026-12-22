using System.Runtime.CompilerServices;

namespace TypeScript.Compiler.Checking;

internal enum RelationKind
{
    Identity,
    Subtype,
    StrictSubtype,
    Assignable,
    Comparable
}

internal sealed class Relation(RelationKind kind)
{
    // r90 T2-3：关系缓存换成开放寻址表。它只有插入/覆盖/整体清空三种操作，没有删除，
    // 因此不需要墓碑；键的哈希与内容放在同一个槽里，省掉 Dictionary 的桶数组间接寻址。
    private readonly PackedMap results = new();
    internal RelationKind Kind { get; } = kind;
    internal int Count => results.Count;

    internal RelationComparisonResult Get(in RelationKey key) => results.Get(in key);
    internal void Set(in RelationKey key, RelationComparisonResult result) => results.Set(in key, result);
    internal void Clear() => results.Clear();
}

internal sealed class RelationState
{
    internal RelationComparisonResult Reliability { get; set; }
}

internal sealed class RelationSession(
    TypeContext context,
    Relation relation,
    RelationKeys keys,
    TypeRecursion recursion,
    RelationState state)
{
    private readonly List<RelationKey> maybe = [];
    private readonly HashSet<RelationKey> maybeSet = [];
    private readonly List<Type> sourceStack = [], targetStack = [];
    private ExpandingFlags expanding;
    private int active;
    private RelationComparisonResult initialReliability = state.Reliability;
    internal int Remaining { get; set; } = (16_000_000 - relation.Count) / 8;
    internal bool Overflow { get; private set; }
    // Owned per session so relation entry does not allocate one operation per call (r90 T1-1).
    internal RelationOperation? Operation { get; set; }
    internal int PendingCount => maybe.Count;
    internal IReadOnlyList<Type> SourceStack => sourceStack;
    internal IReadOnlyList<Type> TargetStack => targetStack;

    internal void Reset()
    {
        if (active != 0 || maybe.Count != 0 || sourceStack.Count != 0 || targetStack.Count != 0)
            throw new InvalidOperationException("Cannot reuse an active relation session");
        initialReliability = state.Reliability;
        Remaining = (16_000_000 - relation.Count) / 8;
        Overflow = false;
        expanding = 0;
    }

    internal ValueTask<Ternary> RecursiveAsync(
        Type source, Type target, IntersectionState intersection, RecursionFlags flags, bool reportErrors,
        Func<ValueTask<Ternary>> structured, Func<Type, Type, CancellationToken, ValueTask> reportOverflow,
        CancellationToken cancellation = default) =>
        RecursiveAsync(source, target, intersection, flags, reportErrors, structured, static compare => compare(), reportOverflow, cancellation);

    internal ValueTask<Ternary> RecursiveAsync<TState>(
        Type source,
        Type target,
        IntersectionState intersection,
        RecursionFlags flags,
        bool reportErrors,
        TState comparisonState,
        Func<TState, ValueTask<Ternary>> structured,
        Func<Type, Type, CancellationToken, ValueTask> reportOverflow,
        CancellationToken cancellation = default)
    {
        active++;
        ValueTask<Ternary> pending;
        try
        {
            pending = RecursiveCoreAsync(
                source,
                target,
                intersection,
                flags,
                reportErrors,
                comparisonState,
                structured,
                reportOverflow,
                cancellation);
        }
        catch
        {
            if (active == 1)
                Abort();
            active--;
            throw;
        }
        if (pending.IsCompletedSuccessfully)
        {
            active--;
            return ValueTask.FromResult(pending.Result);
        }
        return AwaitRecursiveAsync(pending);
    }

    private async ValueTask<Ternary> AwaitRecursiveAsync(ValueTask<Ternary> pending)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        catch
        {
            if (active == 1)
                Abort();
            throw;
        }
        finally
        {
            active--;
        }
    }

    private async ValueTask<Ternary> RecursiveCoreAsync<TState>(
        Type source,
        Type target,
        IntersectionState intersection,
        RecursionFlags flags,
        bool reportErrors,
        TState comparisonState,
        Func<TState, ValueTask<Ternary>> structured,
        Func<Type, Type, CancellationToken, ValueTask> reportOverflow,
        CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(Diagnostics.CompilationCapture.StackGuard());
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(source);
        context.RequireOwned(target);
        if (Overflow)
            return Ternary.False;
        RelationKey key;
        bool constrained = false;
        if (!keys.TryCreateSimple(source, target, intersection, relation.Kind == RelationKind.Identity, out key))
        {
            key = await keys.CreateKeyAsync(
                source,
                target,
                intersection,
                relation.Kind == RelationKind.Identity,
                cancellation: cancellation).ConfigureAwait(false);
            constrained = key.Constrained;
        }
        var cached = relation.Get(key);
        if (cached != 0
            && !(reportErrors && (cached & RelationComparisonResult.Failed) != 0 && (cached & RelationComparisonResult.Overflow) == 0))
        {
            state.Reliability |= cached & RelationComparisonResult.ReportsMask;
            if (reportErrors && (cached & RelationComparisonResult.Overflow) != 0)
                await reportOverflow(source, target, cancellation).ConfigureAwait(false);
            return (cached & RelationComparisonResult.Succeeded) != 0 ? Ternary.True : Ternary.False;
        }
        if (Remaining <= 0)
        {
            Overflow = true;
            return Ternary.False;
        }
        if (maybeSet.Contains(key))
            return Ternary.Maybe;
        if (constrained)
        {
            var broad = await keys.CreateKeyAsync(
                source,
                target,
                intersection,
                relation.Kind == RelationKind.Identity,
                true,
                cancellation).ConfigureAwait(false);
            if (maybeSet.Contains(broad))
                return Ternary.Maybe;
        }
        if (sourceStack.Count == 100 || targetStack.Count == 100)
            return Ternary.Maybe;
        int start = maybe.Count, sourceDepth = sourceStack.Count, targetDepth = targetStack.Count;
        var oldExpanding = expanding;
        var oldReliability = state.Reliability;
        maybe.Add(key);
        maybeSet.Add(key);
        Ternary result;
        RelationComparisonResult reliability = 0;
        try
        {
            if ((flags & RecursionFlags.Source) != 0)
            {
                sourceStack.Add(source);
                if (sourceStack.Count >= 3 && (expanding & ExpandingFlags.Source) == 0
                    && await DeeplyNestedAsync(recursion, source, sourceStack, cancellation).ConfigureAwait(false))
                    expanding |= ExpandingFlags.Source;
            }
            if ((flags & RecursionFlags.Target) != 0)
            {
                targetStack.Add(target);
                if (targetStack.Count >= 3 && (expanding & ExpandingFlags.Target) == 0
                    && await DeeplyNestedAsync(recursion, target, targetStack, cancellation).ConfigureAwait(false))
                    expanding |= ExpandingFlags.Target;
            }
            state.Reliability = 0;
            var stampMark = Diagnostics.CompilationCapture.Mark();
            try
            {
                result = expanding == ExpandingFlags.Both ? Ternary.Maybe : await structured(comparisonState).ConfigureAwait(false);
            }
            finally
            {
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RecStamp, stampMark);
            }
            cancellation.ThrowIfCancellationRequested();
            reliability = state.Reliability;
        }
        catch
        {
            Reset(start, 0, false);
            state.Reliability = oldReliability;
            throw;
        }
        finally
        {
            if (sourceStack.Count > sourceDepth)
                sourceStack.RemoveRange(sourceDepth, sourceStack.Count - sourceDepth);
            if (targetStack.Count > targetDepth)
                targetStack.RemoveRange(targetDepth, targetStack.Count - targetDepth);
            expanding = oldExpanding;
            state.Reliability |= oldReliability;
        }
        if (result != Ternary.False)
        {
            if (result == Ternary.True || sourceStack.Count == 0 && targetStack.Count == 0)
                Reset(start, reliability, result is Ternary.True or Ternary.Maybe);
        }
        else
        {
            Record(key, RelationComparisonResult.Failed | reliability);
            Remaining--;
            Reset(start, reliability, false);
        }
        return result;
    }

    private static async ValueTask<bool> DeeplyNestedAsync(TypeRecursion recursion, Type type, IReadOnlyList<Type> stack,
        CancellationToken cancellation)
    {
        var mark = Diagnostics.CompilationCapture.Mark();
        try { return await recursion.IsDeeplyNestedAsync(type, stack, 3, cancellation).ConfigureAwait(false); }
        finally { Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RecDeep, mark); }
    }

    private void Reset(int start, RelationComparisonResult reliability, bool succeeded)
    {
        for (int i = start; i < maybe.Count; i++)
        {
            maybeSet.Remove(maybe[i]);
            if (succeeded)
            {
                Record(maybe[i], RelationComparisonResult.Succeeded | reliability);
                Remaining--;
            }
        }
        maybe.RemoveRange(start, maybe.Count - start);
    }

    internal async ValueTask CompleteAsync(
        Type source,
        Type target,
        Func<Type, Type, CancellationToken, ValueTask> reportOverflow,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Overflow)
        {
            RelationKey key;
            if (!keys.TryCreateSimple(source, target, 0, relation.Kind == RelationKind.Identity, out key))
                key = await keys.CreateKeyAsync(
                    source,
                    target,
                    identity: relation.Kind == RelationKind.Identity,
                    cancellation: cancellation).ConfigureAwait(false);
            Record(key, RelationComparisonResult.Failed | RelationComparisonResult.ComplexityOverflow);
            await reportOverflow(source, target, cancellation).ConfigureAwait(false);
        }
        if (maybe.Count != 0) maybe.Clear();
        if (maybeSet.Count != 0) maybeSet.Clear();
        if (sourceStack.Count != 0) sourceStack.Clear();
        if (targetStack.Count != 0) targetStack.Clear();
    }

    private void Record(in RelationKey key, RelationComparisonResult result) => relation.Set(in key, result);

    internal void Abort()
    {
        // An interrupted comparison can have cached results based on unfinished assumptions.
        // Discard the cache on this rare path instead of journaling every successful comparison.
        relation.Clear();
        maybe.Clear();
        maybeSet.Clear();
        sourceStack.Clear();
        targetStack.Clear();
        expanding = 0;
        Overflow = false;
        Remaining = (16_000_000 - relation.Count) / 8;
        state.Reliability = initialReliability;
    }
}
