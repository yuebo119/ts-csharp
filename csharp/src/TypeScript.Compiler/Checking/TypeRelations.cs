using System.Runtime.CompilerServices;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Diagnostics;

namespace TypeScript.Compiler.Checking;

internal interface ITypeRelationHost
{
    ValueTask<bool> EnumRelatedAsync(Symbol source, Symbol target, CancellationToken cancellation, RelationOperation? operation = null);

    ValueTask<Ternary> IdentityAsync(RelationOperation operation, Type source, Type target, CancellationToken cancellation);

    ValueTask<Ternary> RelatedAsync(RelationOperation operation, Type source, Type target, RecursionFlags recursion,
            IntersectionState intersection, CancellationToken cancellation);

    ValueTask ComplexityOverflowAsync(Type source, Type target, CancellationToken cancellation);
}

internal sealed class TypeRelations(TypeContext context, TypeNormalization normalization, TypeViews views,
    RelationKeys keys, TypeRecursion recursion, ITypeRelationHost host)
{
    private readonly Relation[] relations = Array.ConvertAll(Enum.GetValues<RelationKind>(), static kind => new Relation(kind));
    private readonly Stack<RelationSession>?[] availableSessions = new Stack<RelationSession>?[Enum.GetValues<RelationKind>().Length];
    private readonly Func<Type, Type, CancellationToken, ValueTask> reportOverflow = host.ComplexityOverflowAsync;
    private Func<Type, Type, CancellationToken, ValueTask<Ternary>>? identityTernary;
    private Func<Type, Type, CancellationToken, ValueTask<Ternary>>? assignableTernary;
    private Func<Type, Type, CancellationToken, ValueTask<bool>>? identityPredicate;
    internal RelationState State { get; } = new();

    internal Func<Type, Type, CancellationToken, ValueTask<Ternary>> IdentityTernary =>
        identityTernary ??= (source, target, cancellation) => CompareTernaryAsync(source, target, RelationKind.Identity, cancellation);

    internal Func<Type, Type, CancellationToken, ValueTask<Ternary>> AssignableTernary =>
        assignableTernary ??= (source, target, cancellation) => CompareTernaryAsync(source, target, RelationKind.Assignable, cancellation);

    internal Func<Type, Type, CancellationToken, ValueTask<bool>> IdentityPredicate =>
        identityPredicate ??= (source, target, cancellation) => RelatedAsync(source, target, RelationKind.Identity, cancellation);

    private async ValueTask<Ternary> CompareTernaryAsync(Type source, Type target, RelationKind kind, CancellationToken cancellation) =>
        await RelatedAsync(source, target, kind, cancellation).ConfigureAwait(false) ? Ternary.True : Ternary.False;

    private RelationSession RentSession(RelationKind kind)
    {
        if (availableSessions[(int)kind] is { } available && available.TryPop(out var session))
        {
            session.Reset();
            return session;
        }
        return new(context, relations[(int)kind], keys, recursion, State);
    }

    private void ReturnSession(RelationKind kind, RelationSession session)
    {
        var available = availableSessions[(int)kind] ??= [];
        available.Push(session);
    }

    // The operation lives with its session (kind is fixed per session, the rest is per call).
    private RelationOperation Operation(RelationSession session, RelationKind kind, bool reportErrors)
    {
        var operation = session.Operation ??= new RelationOperation(context, this, session, normalization, host, kind);
        operation.Reset(reportErrors);
        return operation;
    }

    internal async ValueTask<bool> HasOverflowAsync(Type source, Type target, RelationKind kind, CancellationToken cancellation)
    {
        RelationKey key;
        if (!keys.TryCreateSimple(source, target, 0, kind == RelationKind.Identity, out key))
            key = await keys.CreateKeyAsync(source, target, identity: kind == RelationKind.Identity,
                cancellation: cancellation).ConfigureAwait(false);
        return (relations[(int)kind].Get(key) & RelationComparisonResult.Overflow) != 0;
    }

    internal Relation Cache(RelationKind kind) => relations[(int)kind];

    internal bool TryGetCached(RelationKind kind, Type source, Type target, out bool result)
    {
        result = false;
        if (!keys.TryCreateSimple(source, target, 0, kind == RelationKind.Identity, out var key))
            return false;
        var cached = relations[(int)kind].Get(in key);
        if (cached == 0 || (cached & RelationComparisonResult.Overflow) != 0)
            return false;
        State.Reliability |= cached & RelationComparisonResult.ReportsMask;
        result = (cached & RelationComparisonResult.Succeeded) != 0;
        return true;
    }

    internal async ValueTask<(RelationExplanation? Explanation, bool Overflow, Ternary Result)> ExplainAsync(Type source, Type target, RelationKind kind, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var session = RentSession(kind);
        var operation = Operation(session, kind, reportErrors: true);
        using var captured = context.TraceRecorder is null ? null : context.Capture?.Begin("checkTypes"u8, "structuredTypeRelatedTo"u8,
            checker: context.TraceRecorder.Index, sourceId: source.Id, targetId: target.Id, sampled: true);
        try
        {
            var result = await operation.CompareAsync(source, target, cancellation: cancellation).ConfigureAwait(false);
            // Go 的 checkTypeRelatedToEx 只在顶层溢出时记录缓存键并在 errorNode 上报告 2859，
            // 不会同时保留普通的 2322 解释链；溢出诊断由调用方在其节点上统一报告。
            await session.CompleteAsync(source, target, static (_, _, _) => ValueTask.CompletedTask, cancellation).ConfigureAwait(false);
            bool overflow = session.Overflow;
            return (result == Ternary.False && !overflow ? operation.Explanation : null, overflow, result);
        }
        catch
        {
            session.Abort();
            throw;
        }
        finally
        {
            ReturnSession(kind, session);
        }
    }

    internal async ValueTask<bool> SignatureAsync(Signature source, Signature target, SignatureAssignability signatures,
        SignatureInstantiation instantiation, bool ignoreReturn, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var sourceType = instantiation.FromSignature(source);
        var targetType = instantiation.FromSignature(target);
        var session = RentSession(RelationKind.Assignable);
        var operation = Operation(session, RelationKind.Assignable, reportErrors: false);
        try
        {
            var result = await signatures.CompareAsync(
                operation,
                source,
                target,
                ignoreReturn ? SignatureCheckMode.IgnoreReturnTypes : 0,
                cancellation: cancellation).ConfigureAwait(false);
            await session.CompleteAsync(sourceType, targetType, reportOverflow, cancellation).ConfigureAwait(false);
            return result != Ternary.False;
        }
        catch
        {
            session.Abort();
            throw;
        }
        finally
        {
            ReturnSession(RelationKind.Assignable, session);
        }
    }

    internal ValueTask<bool> RelatedAsync(Type source, Type target, RelationKind kind, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(source);
        context.RequireOwned(target);
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            var pending = RelatedCoreAsync(source, target, kind, cancellation);
            if (pending.IsCompletedSuccessfully)
            {
                var result = pending.Result;
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelationRelated, allocMark);
                return ValueTask.FromResult(result);
            }
            return AwaitRelatedAsync(pending, allocMark);
        }
        catch
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelationRelated, allocMark);
            throw;
        }
    }

    private static async ValueTask<bool> AwaitRelatedAsync(ValueTask<bool> pending, Diagnostics.CompilationCapture.ProbeMark allocMark)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelationRelated, allocMark);
        }
    }

    private async ValueTask<bool> RelatedCoreAsync(Type source, Type target, RelationKind kind, CancellationToken cancellation)
    {
        if (RelationProbe.Enabled)
            RelationProbe.Call();
        if (source is LiteralType sl && sl.FreshType == source)
            source = sl.RegularType;
        if (target is LiteralType tl && tl.FreshType == target)
            target = tl.RegularType;
        if (source == target)
            return true;
        if (kind != RelationKind.Identity)
        {
            if (kind == RelationKind.Comparable
                && (target.Flags & TypeFlags.Never) == 0
                && await SimpleAsync(target, source, kind, cancellation).ConfigureAwait(false)
                || await SimpleAsync(source, target, kind, cancellation).ConfigureAwait(false))
                return true;
        }
        else if (((source.Flags | target.Flags) & (TypeFlags.UnionOrIntersection | TypeFlags.IndexedAccess | TypeFlags.Conditional | TypeFlags.Substitution)) == 0)
        {
            if (source.Flags != target.Flags)
            {
                if (RelationProbe.Enabled)
                    RelationProbe.IdentityFlagMismatch();
                return false;
            }
            if ((source.Flags & TypeFlags.Singleton) != 0)
                return true;
        }
        if (((source.Flags | target.Flags) & TypeFlags.StructuredOrInstantiable) == 0)
        {
            if (RelationProbe.Enabled)
                RelationProbe.UnstructuredFalse();
            return false;
        }
        if (RelationProbe.Enabled)
            RelationProbe.EnteredSession();
        var relation = relations[(int)kind];
        // 缓存结果按归一化后的类型对存储。能同步确定归一化结果的类型（普通对象、原始类型、
        // 已缓存引用与无交叉并集）先查顶层缓存，命中即绕过会话、RelationOperation 与异步链。
        bool bothObjects = source is ObjectType && target is ObjectType;
        bool canTryNormalized = TypeNormalization.TryNormalizeCached(source, false, out var normalizedSource)
            & TypeNormalization.TryNormalizeCached(target, true, out var normalizedTarget);
        if (canTryNormalized || bothObjects)
        {
            RelationKey key;
            if (!keys.TryCreateSimple(normalizedSource, normalizedTarget, 0, kind == RelationKind.Identity, out key))
                key = await keys.CreateKeyAsync(
                    normalizedSource,
                    normalizedTarget,
                    identity: kind == RelationKind.Identity,
                    cancellation: cancellation).ConfigureAwait(false);
            if (canTryNormalized)
            {
                if (ReferenceEquals(normalizedSource, normalizedTarget))
                    return true;
                if (kind == RelationKind.Identity)
                {
                    if (normalizedSource.Flags != normalizedTarget.Flags)
                        return false;
                    if ((normalizedSource.Flags & TypeFlags.Singleton) != 0)
                        return true;
                }
            }
            var cached = relation.Get(in key);
            if (cached != 0)
            {
                // Preserve reliability flags recorded with the cached result so variance measurement
                // keeps Unmeasurable/Unreliable when a probe is answered from the cache.
                State.Reliability |= cached & RelationComparisonResult.ReportsMask;
                return (cached & RelationComparisonResult.Succeeded) != 0;
            }
        }
        var session = RentSession(kind);
        var operation = Operation(session, kind, reportErrors: false);
        using var captured = context.TraceRecorder is null ? null : context.Capture?.Begin("checkTypes"u8, "structuredTypeRelatedTo"u8,
            checker: context.TraceRecorder.Index, sourceId: source.Id, targetId: target.Id, sampled: true);
        try
        {
            var result = await operation.CompareAsync(source, target, cancellation: cancellation).ConfigureAwait(false);
            await session.CompleteAsync(source, target, reportOverflow, cancellation).ConfigureAwait(false);
            return result != Ternary.False;
        }
        catch
        {
            session.Abort();
            throw;
        }
        finally
        {
            ReturnSession(kind, session);
        }
    }

    internal async ValueTask<bool> SimpleAsync(Type source, Type target, RelationKind relation, CancellationToken cancellation = default,
        RelationOperation? operation = null)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(source);
        context.RequireOwned(target);
        var s = source.Flags;
        var t = target.Flags;
        if ((t & TypeFlags.Any) != 0 || (s & TypeFlags.Never) != 0 || source == context.WildcardType)
            return true;
        if ((t & TypeFlags.Unknown) != 0 && !(relation == RelationKind.StrictSubtype && (s & TypeFlags.Any) != 0))
            return true;
        if ((t & TypeFlags.Never) != 0)
            return false;
        if ((s & TypeFlags.StringLike) != 0 && (t & TypeFlags.String) != 0)
            return true;
        if ((s & (TypeFlags.StringLiteral | TypeFlags.EnumLiteral)) == (TypeFlags.StringLiteral | TypeFlags.EnumLiteral)
            && (t & TypeFlags.StringLiteral) != 0 && (t & TypeFlags.EnumLiteral) == 0 && LiteralEqual(
                ((LiteralType)source).Value,
                ((LiteralType)target).Value))
            return true;
        if ((s & TypeFlags.NumberLike) != 0 && (t & TypeFlags.Number) != 0)
            return true;
        if ((s & (TypeFlags.NumberLiteral | TypeFlags.EnumLiteral)) == (TypeFlags.NumberLiteral | TypeFlags.EnumLiteral)
            && (t & TypeFlags.NumberLiteral) != 0 && (t & TypeFlags.EnumLiteral) == 0 && LiteralEqual(
                ((LiteralType)source).Value,
                ((LiteralType)target).Value))
            return true;
        if ((s & TypeFlags.BigIntLike) != 0 && (t & TypeFlags.BigInt) != 0
            || (s & TypeFlags.BooleanLike) != 0 && (t & TypeFlags.Boolean) != 0
            || (s & TypeFlags.ESSymbolLike) != 0 && (t & TypeFlags.ESSymbol) != 0)
            return true;
        if ((s & TypeFlags.Enum) != 0 && (t & TypeFlags.Enum) != 0 && source.Symbol!.Name == target.Symbol!.Name
            && await host.EnumRelatedAsync(source.Symbol, target.Symbol, cancellation, operation).ConfigureAwait(false))
            return true;
        if ((s & TypeFlags.EnumLiteral) != 0 && (t & TypeFlags.EnumLiteral) != 0)
        {
            if (source is UnionType
                && target is UnionType
                && await host.EnumRelatedAsync(source.Symbol!, target.Symbol!, cancellation, operation).ConfigureAwait(false))
                return true;
            if (source is LiteralType a && target is LiteralType b && LiteralEqual(a.Value, b.Value)
                && await host.EnumRelatedAsync(source.Symbol!, target.Symbol!, cancellation, operation).ConfigureAwait(false))
                return true;
        }
        if ((s & TypeFlags.Undefined) != 0
            && (!context.StrictNullChecks && (t & TypeFlags.UnionOrIntersection) == 0 || (t & (TypeFlags.Undefined | TypeFlags.Void)) != 0))
            return true;
        if ((s & TypeFlags.Null) != 0
            && (!context.StrictNullChecks && (t & TypeFlags.UnionOrIntersection) == 0 || (t & TypeFlags.Null) != 0))
            return true;
        if ((s & TypeFlags.Object) != 0 && (t & TypeFlags.NonPrimitive) != 0
            && !(relation == RelationKind.StrictSubtype
                && await views.EmptyAnonymousAsync(source, cancellation).ConfigureAwait(false)
                && (source.ObjectFlags & ObjectFlags.FreshLiteral) == 0))
            return true;
        if (relation is RelationKind.Assignable or RelationKind.Comparable)
        {
            if ((s & TypeFlags.Any) != 0)
                return true;
            if ((s & TypeFlags.Number) != 0
                && ((t & TypeFlags.Enum) != 0
                    || (t & (TypeFlags.NumberLiteral | TypeFlags.EnumLiteral)) == (TypeFlags.NumberLiteral | TypeFlags.EnumLiteral)))
                return true;
            if ((s & TypeFlags.NumberLiteral) != 0 && (s & TypeFlags.EnumLiteral) == 0 && ((t & TypeFlags.Enum) != 0
                || (t & (TypeFlags.NumberLiteral | TypeFlags.EnumLiteral)) == (TypeFlags.NumberLiteral | TypeFlags.EnumLiteral)
                    && LiteralEqual(((LiteralType)source).Value, ((LiteralType)target).Value)))
                return true;
            if (context.StrictNullChecks && target is UnionType
                && await views.UnknownLikeUnionAsync(target, cancellation).ConfigureAwait(false))
                return true;
        }
        return false;
    }

    private static bool LiteralEqual(object? left, object? right) => left is double a && right is double b ? a == b : Equals(left, right);
}

internal sealed record RelationExplanation(DiagnosticCode Code, Type? Source = null, Type? Target = null, Symbol? Property = null,
    RelationExplanation? Next = null, IReadOnlyList<object>? Arguments = null, bool SuppressRelatedInformation = false);

// The operation is per relation call, and relation entry is the hottest call site in the checker
// (18.6M calls on the VS Code load). It is owned by the leased session, which is already pooled per
// kind, so the object is allocated once per session instead of once per call: 72 bytes times
// millions of calls was 1.3 GB of the 38.85 GB the check phase allocates.
internal sealed class RelationOperation
{
    private readonly TypeContext context;
    private readonly TypeRelations relations;
    private readonly RelationSession session;
    private readonly TypeNormalization normalization;
    private readonly ITypeRelationHost host;
    private readonly RelationKind kind;
    private bool reportErrors;
    private int suppressed;

    internal RelationOperation(TypeContext context, TypeRelations relations, RelationSession session,
        TypeNormalization normalization, ITypeRelationHost host, RelationKind kind)
    {
        this.context = context;
        this.relations = relations;
        this.session = session;
        this.normalization = normalization;
        this.host = host;
        this.kind = kind;
        reportOverflow = OverflowExplanationAsync;
        Comparer = (source, target, cancellation) => CompareAsync(source, target, cancellation: cancellation);
    }

    internal Func<Type, Type, CancellationToken, ValueTask<Ternary>> Comparer { get; }

    // Go 的 recursiveTypeRelatedTo 在命中带 Overflow 的缓存条目时通过 r.reportError 把
    // 2859 写入错误链，而不是立即发出独立诊断；错误链最终由顶层检查在其 errorNode 上汇总。
    private ValueTask OverflowExplanationAsync(Type source, Type target, CancellationToken cancellation)
    {
        if (ReportErrors)
            Explain(DiagnosticCode.ExcessiveComplexityComparingTypes0And1, source, target);
        return ValueTask.CompletedTask;
    }

    // A pooled operation must not carry state across calls: the explanation chain and the
    // suppression depth are per-call, the dependencies are per-session.
    internal void Reset(bool reportErrors)
    {
        Explanation = null;
        suppressed = 0;
        this.reportErrors = reportErrors;
    }

    internal RelationKind Kind => kind;
    internal RelationSession Session => session;
    internal RelationExplanation? Explanation { get; private set; }
    internal bool ReportErrors => reportErrors && suppressed == 0;

    internal void RestoreExplanation(RelationExplanation? explanation) => Explanation = explanation;

    internal void Explain(DiagnosticCode code, Type? source = null, Type? target = null, Symbol? property = null)
    {
        if (ReportErrors)
            Explanation = new(code, source, target, property, Explanation);
    }

    internal void ExplainArguments(DiagnosticCode code, params object[] arguments)
    {
        if (ReportErrors)
            Explanation = new(code, Next: Explanation, Arguments: arguments);
    }

    internal void BeginSuppressErrors() => suppressed++;
    internal void EndSuppressErrors() => suppressed--;

    internal async ValueTask<Ternary> WithoutErrorsAsync(Func<ValueTask<Ternary>> compare)
    {
        suppressed++;
        try
        {
            return await compare().ConfigureAwait(false);
        }
        finally
        {
            suppressed--;
        }
    }

    internal async ValueTask<Ternary> CompareWithoutErrorsAsync(Type source, Type target, RecursionFlags recursion = RecursionFlags.Both,
        IntersectionState intersection = 0, CancellationToken cancellation = default)
    {
        suppressed++;
        try
        {
            return await CompareAsync(source, target, recursion, intersection, cancellation).ConfigureAwait(false);
        }
        finally
        {
            suppressed--;
        }
    }

    internal ValueTask<bool> SimpleAsync(Type source, Type target, CancellationToken cancellation = default, bool report = true)
        => relations.SimpleAsync(source, target, kind, cancellation, report && ReportErrors ? this : null);

    private readonly Func<Type, Type, CancellationToken, ValueTask> reportOverflow;

    internal ValueTask<Ternary> RecursiveAsync<TState>(Type source, Type target, RecursionFlags recursion, IntersectionState intersection,
        TState comparisonState, Func<TState, ValueTask<Ternary>> compare, CancellationToken cancellation = default)
        =>
            session.RecursiveAsync(
                source,
                target,
                intersection,
                recursion,
                ReportErrors,
                comparisonState,
                compare,
                reportOverflow,
                cancellation);

    internal ValueTask<Ternary> CompareContinuingAsync(Type source, Type target, RecursionFlags recursion = RecursionFlags.Both,
        IntersectionState intersection = 0, CancellationToken cancellation = default)
        => CompareAsync(source, target, recursion, intersection, cancellation, true);

    internal ValueTask<Ternary> CompareAsync(Type source, Type target, RecursionFlags recursion = RecursionFlags.Both,
            IntersectionState intersection = 0, CancellationToken cancellation = default, bool preservePriorExplanation = false)
    {
        if (!ReportErrors)
            return CompareCoreAsync(source, target, recursion, intersection, cancellation);
        return CompareWithExplanationAsync(source, target, recursion, intersection, cancellation, preservePriorExplanation);
    }

    private async ValueTask<Ternary> CompareWithExplanationAsync(Type source, Type target, RecursionFlags recursion,
        IntersectionState intersection, CancellationToken cancellation, bool preservePriorExplanation)
    {
        var previous = Explanation;
        Explanation = null;
        try
        {
            var result = await CompareCoreAsync(source, target, recursion, intersection, cancellation).ConfigureAwait(false);
            if (result == Ternary.False && preservePriorExplanation && previous is not null)
            {
                var pending = new Stack<RelationExplanation>();
                for (var current = Explanation; current is not null; current = current.Next)
                    pending.Push(current);
                Explanation = previous;
                while (pending.TryPop(out var current))
                    Explanation = current with { Next = Explanation };
            }
            Explanation = result == Ternary.False
                ? Explanation is { Code: DiagnosticCode.ExcessiveComplexityComparingTypes0And1, Next: null }
                    ? Explanation
                    : new(
                    kind == RelationKind.Comparable
                        ? DiagnosticCode.Type0IsNotComparableToType1
                        : DiagnosticCode.Type0IsNotAssignableToType1,
                    source,
                    target,
                    Next: Explanation)
                : previous;
            return result;
        }
        catch
        {
            Explanation = previous;
            throw;
        }
    }

    private ValueTask<Ternary> CompareCoreAsync(Type source, Type target, RecursionFlags recursion,
            IntersectionState intersection, CancellationToken cancellation)
    {
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return CompareCoreYieldedAsync(source, target, recursion, intersection, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (!ReportErrors
            && TypeNormalization.TryNormalizeCached(source, false, out var normalizedSource)
            && TypeNormalization.TryNormalizeCached(target, true, out var normalizedTarget))
        {
            if (ReferenceEquals(normalizedSource, normalizedTarget))
                return ValueTask.FromResult(Ternary.True);
            if (kind == RelationKind.Identity)
            {
                if (normalizedSource.Flags != normalizedTarget.Flags)
                    return ValueTask.FromResult(Ternary.False);
                if ((normalizedSource.Flags & TypeFlags.Singleton) != 0)
                    return ValueTask.FromResult(Ternary.True);
            }
            if (relations.TryGetCached(kind, normalizedSource, normalizedTarget, out bool cachedResult))
                return ValueTask.FromResult(cachedResult ? Ternary.True : Ternary.False);
        }
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            var pending = CompareCoreInnerAsync(source, target, recursion, intersection, cancellation);
            if (pending.IsCompletedSuccessfully)
            {
                var result = pending.Result;
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelationCompare, allocMark);
                return ValueTask.FromResult(result);
            }
            return AwaitCompareCoreAsync(pending, allocMark);
        }
        catch
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelationCompare, allocMark);
            throw;
        }
    }

    private async ValueTask<Ternary> CompareCoreYieldedAsync(Type source, Type target, RecursionFlags recursion,
        IntersectionState intersection, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await CompareCoreAsync(source, target, recursion, intersection, cancellation).ConfigureAwait(false);
    }

    private static async ValueTask<Ternary> AwaitCompareCoreAsync(ValueTask<Ternary> pending, Diagnostics.CompilationCapture.ProbeMark allocMark)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelationCompare, allocMark);
        }
    }

    private async ValueTask<Ternary> CompareCoreInnerAsync(Type source, Type target, RecursionFlags recursion,
            IntersectionState intersection, CancellationToken cancellation)
    {
        context.RequireOwned(source);
        context.RequireOwned(target);
        if (source == target)
            return Ternary.True;
        if (source is ObjectType && (target.Flags & TypeFlags.Primitive) != 0)
            return kind == RelationKind.Comparable
                && (target.Flags & TypeFlags.Never) == 0
                && await relations.SimpleAsync(target, source, kind, cancellation).ConfigureAwait(false)
                || await relations.SimpleAsync(source, target, kind, cancellation).ConfigureAwait(false) ? Ternary.True : Ternary.False;
        if (TypeNormalization.NeedsNormalization(source))
            source = await normalization.GetAsync(source, false, cancellation).ConfigureAwait(false);
        if (TypeNormalization.NeedsNormalization(target))
            target = await normalization.GetAsync(target, true, cancellation).ConfigureAwait(false);
        if (source == target)
            return Ternary.True;
        if (kind == RelationKind.Identity)
        {
            if (source.Flags != target.Flags)
                return Ternary.False;
            if ((source.Flags & TypeFlags.Singleton) != 0)
                return Ternary.True;
            return await session.RecursiveAsync(
                source,
                target,
                0,
                recursion,
                false,
                (Host: host, Operation: this, Source: source, Target: target, Cancellation: cancellation),
                static state => state.Host.IdentityAsync(state.Operation, state.Source, state.Target, state.Cancellation),
                reportOverflow,
                cancellation).ConfigureAwait(false);
        }
        return await host.RelatedAsync(this, source, target, recursion, intersection, cancellation).ConfigureAwait(false);
    }
}
