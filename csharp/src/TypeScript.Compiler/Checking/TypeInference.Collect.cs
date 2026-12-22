using System.Runtime.CompilerServices;

namespace TypeScript.Compiler.Checking;

internal sealed partial class TypeInference
{
    private readonly struct VisitKey : IEquatable<VisitKey>
    {
        private readonly uint source, target, priority, flags;

        public VisitKey(uint source, uint target, InferencePriority priority, bool contravariant, bool bivariant)
        {
            this.source = source;
            this.target = target;
            this.priority = (uint)priority;
            flags = (contravariant ? 1u : 0u) | (bivariant ? 2u : 0u);
        }

        public bool Equals(VisitKey other) =>
            source == other.source && target == other.target && priority == other.priority && flags == other.flags;

        public override bool Equals(object? obj) => obj is VisitKey other && Equals(other);

        public override int GetHashCode()
        {
            ulong hash = ((ulong)source << 32) | target;
            hash ^= hash >> 30;
            hash *= 0xBF58476D1CE4E5B9UL;
            hash ^= hash >> 27;
            uint mixed = (uint)hash ^ (priority * 0x9E3779B1u) ^ (flags * 0x85EBCA6Bu);
            return (int)(mixed ^ (mixed >> 16));
        }
    }

    private sealed class State
    {
        internal InferenceContext Context = null!;
        internal Type OriginalSource = null!;
        internal Type OriginalTarget = null!;
        internal InferencePriority Priority;
        internal InferencePriority InferencePriority;
        internal bool Contravariant;
        internal bool Bivariant;
        internal Type? PropagationType;
        internal ExpandingFlags Expanding;
        internal Dictionary<VisitKey, InferencePriority> Visited { get; } = [];
        internal List<Type> Sources { get; } = [];
        internal List<Type> Targets { get; } = [];

        internal void Reset(InferenceContext inference, Type source, Type target, InferencePriority priority, bool contravariant)
        {
            Context = inference;
            OriginalSource = source;
            OriginalTarget = target;
            Priority = priority;
            InferencePriority = InferencePriority.MaxValue;
            Contravariant = contravariant;
            Bivariant = false;
            PropagationType = null;
            Expanding = 0;
            if (Visited.Count != 0) Visited.Clear();
            if (Sources.Count != 0) Sources.Clear();
            if (Targets.Count != 0) Targets.Clear();
        }
    }

    private readonly Stack<State> statePool = [];

    internal async ValueTask InferAsync(InferenceContext inference, Type source, Type target, InferencePriority priority = 0,
        bool contravariant = false, CancellationToken cancellation = default)
    {
        context.RequireOwned(source);
        context.RequireOwned(target);
        var state = statePool.Count != 0 ? statePool.Pop() : new State();
        state.Reset(inference, source, target, priority, contravariant);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
        }
        finally
        {
            statePool.Push(state);
        }
    }

    private ValueTask FromAsync(State state, Type source, Type target, CancellationToken cancellation)
    {
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return FromYieldedAsync(state, source, target, cancellation);
        return FromCoreAsync(state, source, target, cancellation);
    }

    private async ValueTask FromYieldedAsync(State state, Type source, Type target, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await FromCoreAsync(state, source, target, cancellation).ConfigureAwait(false);
    }

    private async ValueTask FromCoreAsync(State state, Type source, Type target, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // 命中了缓存的「能否包含类型变量」判定时不必等待，省掉一次 async 调用；未命中回落到内核。
        bool couldContain = variables.CachedCouldContain(target)
            ?? await variables.CouldContainAsync(target, cancellation).ConfigureAwait(false);
        if (!couldContain || NoInfer(target))
            return;
        if (source == context.WildcardType || source == context.BlockedStringType)
        {
            var previous = state.PropagationType;
            state.PropagationType = source;
            try
            {
                await FromAsync(state, target, target, cancellation).ConfigureAwait(false);
            }
            finally
            {
                state.PropagationType = previous;
            }
            return;
        }
        if (source.Alias is { } sourceAlias && target.Alias is { } targetAlias && sourceAlias.Symbol == targetAlias.Symbol)
        {
            if (sourceAlias.TypeArguments.Count != 0 || targetAlias.TypeArguments.Count != 0)
                await OnceAliasAsync(state, source, target, cancellation).ConfigureAwait(false);
            return;
        }
        if (source == target && source is UnionOrIntersectionType same)
        {
            foreach (var part in same.Types)
                await FromAsync(state, part, part, cancellation).ConfigureAwait(false);
            return;
        }
        if (target is UnionType unionTarget)
        {
            var (firstSources, firstTargets) = await MatchAsync(
                state,
                Parts(source),
                unionTarget.Types,
                true,
                false,
                cancellation).ConfigureAwait(false);
            var (sources, targets) = await MatchAsync(state, firstSources, firstTargets, false, true, cancellation).ConfigureAwait(false);
            if (targets.Count == 0)
                return;
            target = await algebra.UnionAsync(targets, cancellation: cancellation).ConfigureAwait(false);
            if (sources.Count == 0)
            {
                await PriorityAsync(state, source, target, InferencePriority.NakedTypeVariable, cancellation).ConfigureAwait(false);
                return;
            }
            source = await algebra.UnionAsync(sources, cancellation: cancellation).ConfigureAwait(false);
        }
        else if (target is IntersectionType intersection
            && !await AllGenericFreeCachedAsync(intersection, cancellation).ConfigureAwait(false)
            && source is not UnionType)
        {
            var (sources, targets) = await MatchAsync(
                state,
                source is IntersectionType sourceIntersection ? sourceIntersection.Types : [source],
                intersection.Types, false, false, cancellation).ConfigureAwait(false);
            if (sources.Count == 0 || targets.Count == 0)
                return;
            source = await algebra.IntersectionAsync(sources, cancellation: cancellation).ConfigureAwait(false);
            target = await algebra.IntersectionAsync(targets, cancellation: cancellation).ConfigureAwait(false);
        }
        if (target is IndexedAccessType or SubstitutionType)
        {
            if (NoInfer(target))
                return;
            target = await mapped.ActualVariableAsync(target, cancellation).ConfigureAwait(false);
        }
        if ((target.Flags & TypeFlags.TypeVariable) != 0)
        {
            if (Blocked(source))
                return;
            if (Info(state, target) is { } info)
            {
                if ((source.ObjectFlags & ObjectFlags.NonInferrableType) != 0 || source == context.NonInferrableAnyType)
                    return;
                if (!info.IsFixed)
                {
                    var candidate = state.PropagationType ?? source;
                    if (candidate == context.BlockedStringType)
                        return;
                    if (state.Priority < info.Priority)
                    {
                        if (info.CandidateCount != 0 || info.ContraCandidateCount != 0)
                            info.ClearCandidates();
                        info.TopLevel = true;
                        info.Priority = state.Priority;
                    }
                    if (state.Priority == info.Priority)
                    {
                        if (info.TryAddCandidate(state.Contravariant && !state.Bivariant, candidate))
                            state.Context.ClearCached();
                    }
                    if ((state.Priority & InferencePriority.ReturnType) == 0 && target is TypeParameter && info.TopLevel
                        && !await TopLevelAsync(state.OriginalTarget, target, cancellation).ConfigureAwait(false))
                    {
                        info.TopLevel = false;
                        state.Context.ClearCached();
                    }
                }
                state.InferencePriority = Min(state.InferencePriority, state.Priority);
                return;
            }
            var simplified = await host.SimplifyAsync(target, false, cancellation).ConfigureAwait(false);
            if (simplified != target)
                await FromAsync(state, source, simplified, cancellation).ConfigureAwait(false);
            else if (target is IndexedAccessType access)
            {
                var index = await host.SimplifyAsync(access.IndexType, false, cancellation).ConfigureAwait(false);
                if ((index.Flags & TypeFlags.Instantiable) != 0)
                {
                    var objectType = await host.SimplifyAsync(access.ObjectType, false, cancellation).ConfigureAwait(false);
                    var distributed = await indexed.DistributeIndexAsync(objectType, index, false, cancellation).ConfigureAwait(false);
                    if (distributed is not null && distributed != target)
                        await FromAsync(state, source, distributed, cancellation).ConfigureAwait(false);
                }
            }
        }
        if (source is TypeReference sourceReference && target is TypeReference targetReference
            && (source.ObjectFlags & target.ObjectFlags & ObjectFlags.Reference) != 0
            && (sourceReference.Target == targetReference.Target || host.IsArray(source) && host.IsArray(target))
            && !(sourceReference.Node is not null && targetReference.Node is not null))
            await OnceReferenceAsync(state, source, target, cancellation).ConfigureAwait(false);
        else if (source is IndexType sourceIndex && target is IndexType targetIndex)
            await ContraAsync(state, sourceIndex.Target, targetIndex.Target, cancellation).ConfigureAwait(false);
        else if ((Literal(source) || (source.Flags & TypeFlags.String) != 0) && target is IndexType targetKeys)
            await PriorityAsync(state, await host.EmptyInferenceObjectAsync(source, cancellation).ConfigureAwait(false), targetKeys.Target,
                InferencePriority.LiteralKeyof, cancellation, contravariant: true).ConfigureAwait(false);
        else if (source is IndexedAccessType sourceAccess && target is IndexedAccessType targetAccess)
        {
            await FromAsync(state, sourceAccess.ObjectType, targetAccess.ObjectType, cancellation).ConfigureAwait(false);
            await FromAsync(state, sourceAccess.IndexType, targetAccess.IndexType, cancellation).ConfigureAwait(false);
        }
        else if (source is StringMappingType sourceMapping && target is StringMappingType targetMapping)
        {
            if (source.Symbol == target.Symbol)
                await FromAsync(state, sourceMapping.Target, targetMapping.Target, cancellation).ConfigureAwait(false);
        }
        else if (source is SubstitutionType substitution)
        {
            await FromAsync(state, substitution.BaseType, target, cancellation).ConfigureAwait(false);
            var substitute = NoInfer(source) ? substitution.BaseType
                : await algebra.IntersectionAsync(
                    [substitution.Constraint, substitution.BaseType],
                    cancellation: cancellation).ConfigureAwait(false);
            await PriorityAsync(state, substitute, target, InferencePriority.SubstituteSource, cancellation).ConfigureAwait(false);
        }
        else if (target is ConditionalType conditional)
            await OnceAsync(state, source, target, conditional, cancellation).ConfigureAwait(false);
        else if (target is UnionOrIntersectionType composite)
            await MultipleAsync(state, source, composite.Types, composite.Flags, cancellation).ConfigureAwait(false);
        else if (source is UnionType union)
        {
            foreach (var part in union.Types)
                await FromAsync(state, part, target, cancellation).ConfigureAwait(false);
        }
        else if (target is TemplateLiteralType template)
            await TemplateAsync(state, source, template, cancellation).ConfigureAwait(false);
        else
        {
            source = await views.ReducedAsync(source, cancellation).ConfigureAwait(false);
            if (source is MappedType sourceMap && target is MappedType targetMap
                && await mapped.IsGenericAsync(sourceMap, cancellation).ConfigureAwait(false)
                && await mapped.IsGenericAsync(targetMap, cancellation).ConfigureAwait(false))
                await OnceAsync(state, source, target, sourceMap, targetMap, cancellation).ConfigureAwait(false);
            if (!((state.Priority & InferencePriority.NoConstraints) != 0
                && (source.Flags & (TypeFlags.Intersection | TypeFlags.Instantiable)) != 0))
            {
                var apparent = await views.ApparentAsync(source, cancellation).ConfigureAwait(false);
                if (apparent != source && (apparent.Flags & (TypeFlags.Object | TypeFlags.Intersection)) == 0)
                {
                    await FromAsync(state, apparent, target, cancellation).ConfigureAwait(false);
                    return;
                }
                source = apparent;
            }
            if ((source.Flags & (TypeFlags.Object | TypeFlags.Intersection)) != 0)
                await OnceObjectsAsync(state, source, target, cancellation).ConfigureAwait(false);
        }
    }

    // 推断的重入去重在这条路径上是热代码：联合源推断进条件类型目标时按成员数平方次调用
    // （d149 夹具实测每次 event(...) 调用约 4.5 万次）。原实现每次调用分配一个闭包并让
    // Dictionary 以 (Type, Type) 元组为键（哈希走两次虚调用）；改为按类型 Id 组合键并
    // 用内部派发代替闭包，语义不变。
    private ValueTask OnceAsync(State state, Type source, Type target, ConditionalType conditional, CancellationToken cancellation)
        => OnceCoreAsync(state, source, target, OnceKind.Conditional, conditional, null, null, cancellation);

    private ValueTask OnceAsync(State state, Type source, Type target, MappedType sourceMap, MappedType targetMap,
        CancellationToken cancellation)
        => OnceCoreAsync(state, source, target, OnceKind.GenericMapped, null, sourceMap, targetMap, cancellation);

    private ValueTask OnceObjectsAsync(State state, Type source, Type target, CancellationToken cancellation)
        => OnceCoreAsync(state, source, target, OnceKind.Objects, null, null, null, cancellation);

    private ValueTask OnceAliasAsync(State state, Type source, Type target, CancellationToken cancellation)
        => OnceCoreAsync(state, source, target, OnceKind.Alias, null, null, null, cancellation);

    private ValueTask OnceReferenceAsync(State state, Type source, Type target, CancellationToken cancellation)
        => OnceCoreAsync(state, source, target, OnceKind.Reference, null, null, null, cancellation);

    private enum OnceKind : byte
    {
        Conditional,
        GenericMapped,
        Objects,
        Alias,
        Reference,
    }

    private async ValueTask OnceCoreAsync(State state, Type source, Type target, OnceKind kind, ConditionalType? conditional,
        MappedType? sourceMap, MappedType? targetMap, CancellationToken cancellation)
    {
        var key = new VisitKey(source.Id, target.Id, state.Priority, state.Contravariant, state.Bivariant);
        if (state.Visited.TryGetValue(key, out var previous))
        {
            state.InferencePriority = Min(state.InferencePriority, previous);
            return;
        }
        state.Visited[key] = InferencePriority.Circularity;
        var priority = state.InferencePriority;
        var expanding = state.Expanding;
        state.InferencePriority = InferencePriority.MaxValue;
        state.Sources.Add(source);
        state.Targets.Add(target);
        try
        {
            if (await recursion.IsDeeplyNestedAsync(source, state.Sources, 2, cancellation).ConfigureAwait(false))
                state.Expanding |= ExpandingFlags.Source;
            if (await recursion.IsDeeplyNestedAsync(target, state.Targets, 2, cancellation).ConfigureAwait(false))
                state.Expanding |= ExpandingFlags.Target;
            if (state.Expanding != ExpandingFlags.Both)
            {
                switch (kind)
                {
                    case OnceKind.Conditional:
                        await ConditionalAsync(state, source, conditional!, cancellation).ConfigureAwait(false);
                        break;
                    case OnceKind.GenericMapped:
                        await GenericMappedAsync(state, sourceMap!, targetMap!, cancellation).ConfigureAwait(false);
                        break;
                    case OnceKind.Alias:
                    {
                        var args = await host.AliasInferenceArgumentsAsync(source.Alias!, target.Alias!, cancellation).ConfigureAwait(false);
                        await ArgumentsAsync(state, args.Source, args.Target, args.Variances, cancellation).ConfigureAwait(false);
                        break;
                    }
                    case OnceKind.Reference:
                        await ArgumentsAsync(state, await host.TypeArgumentsAsync((TypeReference)source, cancellation).ConfigureAwait(false),
                            await host.TypeArgumentsAsync((TypeReference)target, cancellation).ConfigureAwait(false),
                            await host.InferenceVariancesAsync((TypeReference)((TypeReference)source).Target!, cancellation).ConfigureAwait(false),
                            cancellation).ConfigureAwait(false);
                        break;
                    default:
                        await ObjectsAsync(state, source, target, cancellation).ConfigureAwait(false);
                        break;
                }
            }
            else
                state.InferencePriority = InferencePriority.Circularity;
            state.Visited[key] = state.InferencePriority;
        }
        finally
        {
            state.Targets.RemoveAt(state.Targets.Count - 1);
            state.Sources.RemoveAt(state.Sources.Count - 1);
            state.Expanding = expanding;
            state.InferencePriority = Min(state.InferencePriority, priority);
        }
    }

    private async ValueTask ArgumentsAsync(State state, IReadOnlyList<Type> sources, IReadOnlyList<Type> targets,
        IReadOnlyList<VarianceFlags> variances, CancellationToken cancellation)
    {
        for (int i = 0; i < Math.Min(sources.Count, targets.Count); i++)
            if (i < variances.Count && (variances[i] & VarianceFlags.VarianceMask) == VarianceFlags.Contravariant)
                await ContraAsync(state, sources[i], targets[i], cancellation).ConfigureAwait(false);
            else
                await FromAsync(state, sources[i], targets[i], cancellation).ConfigureAwait(false);
    }

    private async ValueTask PriorityAsync(State state, Type source, Type target, InferencePriority priority,
        CancellationToken cancellation, bool contravariant = false)
    {
        var previous = state.Priority;
        state.Priority |= priority;
        try
        {
            if (contravariant)
                await ContraAsync(state, source, target, cancellation).ConfigureAwait(false);
            else
                await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
        }
        finally
        {
            state.Priority = previous;
        }
    }

    private async ValueTask ContraAsync(State state, Type source, Type target, CancellationToken cancellation)
    {
        state.Contravariant = !state.Contravariant;
        try
        {
            await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
        }
        finally
        {
            state.Contravariant = !state.Contravariant;
        }
    }

    private static InferenceInfo? Info(State state, Type type)
    {
        if ((type.Flags & TypeFlags.TypeVariable) == 0)
            return null;
        var parameter = NonDistributed(type);
        var inferences = state.Context.Inferences;
        for (int i = 0; i < inferences.Length; i++)
            if (inferences[i].Parameter == parameter)
                return inferences[i];
        return null;
    }

    private bool Blocked(Type type)
    {
        if (type.Symbol is not { } symbol)
            return false;
        return SkippedInference(symbol);
    }

    private bool SkippedInference(Binding.Symbol symbol)
    {
        var declarations = symbol.Declarations;
        for (int i = 0; i < declarations.Length; i++)
            if (host.SkipDirectInference(declarations[i]))
                return true;
        return false;
    }

    private static Type NonDistributed(Type type) => type is TypeParameter parameter ? parameter.NonDistributed : type;

    private static bool NoInfer(Type type) =>
        type is SubstitutionType substitution && (substitution.Constraint.Flags & TypeFlags.Unknown) != 0;

    private static IReadOnlyList<Type> Parts(Type type)
    {
        return type is UnionType union ? union.Types : [type];
    }

    private static bool Literal(Type type) => (type.Flags & TypeFlags.Boolean) != 0 || (type.Flags & TypeFlags.Unit) != 0
            || type is UnionType union
                && (union.ObjectFlags & ObjectFlags.PrimitiveUnion) != 0
                && union.Types.All(t => (t.Flags & TypeFlags.Unit) != 0);

    private static InferencePriority Min(InferencePriority left, InferencePriority right) =>
        (InferencePriority)Math.Min((int)left, (int)right);

    // 「交集的每个成员都是非泛型对象」只取决于交集实例本身，却在每次派发里重算：
    // d149 夹具上这个谓词被调用 661 万次（含 1,328 万次 GenericFlags）。结果按交集实例缓存，
    // 成员的可泛化性由各自实例决定且不随时间变化。实测 d149 六轮 ABBA −8.1%（6/6 同向）。
    private readonly Dictionary<IntersectionType, bool> nonGenericObjectCache = [];

    private async ValueTask<bool> AllGenericFreeCachedAsync(IntersectionType intersection, CancellationToken cancellation)
    {
        if (nonGenericObjectCache.TryGetValue(intersection, out bool cached))
            return cached;
        bool result = await AllNonGenericObjectsAsync(intersection.Types, cancellation).ConfigureAwait(false);
        nonGenericObjectCache[intersection] = result;
        return result;
    }

    private async ValueTask<bool> AllNonGenericObjectsAsync(IReadOnlyList<Type> types, CancellationToken cancellation)
    {
        foreach (var type in types)
            if ((type.Flags & TypeFlags.Object) == 0
                || (await mapped.GenericFlagsAsync(type, cancellation).ConfigureAwait(false) & ObjectFlags.IsGenericObjectType) != 0)
                return false;
        return true;
    }
}
