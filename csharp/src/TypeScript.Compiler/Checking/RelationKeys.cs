namespace TypeScript.Compiler.Checking;

internal readonly struct RelationKey : IEquatable<RelationKey>
{
    internal readonly record struct Part(byte Kind, Type? Type = null, int Ordinal = 0);

    // Simple keys pack [30-bit source id | 30-bit target id | 2-bit intersection state] into one
    // word; the object reference is only non-null for generic or (practically unreachable) id-out-of-
    // range keys. The 16-byte layout keeps key construction and ValueTask results out of the bulk
    // memmove/write-barrier path (32-byte RelationKey + 40-byte tuple copies measured 11% of checker
    // CPU on the medium fixture).
    private const int IdBits = 30;
    private const uint IdMask = (1u << IdBits) - 1;

    private readonly object? extra;
    private readonly ulong packed;

    private sealed class SimpleData
    {
        internal readonly Type Source, Target;
        internal readonly IntersectionState Intersection;
        internal readonly int Hash;

        internal SimpleData(Type source, Type target, IntersectionState intersection)
        {
            Source = source;
            Target = target;
            Intersection = intersection;
            Hash = RelationKey.Pack(source.Id, target.Id, (uint)intersection);
        }
    }

    private sealed class PartsData
    {
        internal readonly Part[] Parts;
        internal readonly IntersectionState Intersection;
        internal readonly int Hash;
        internal readonly bool Constrained;

        internal PartsData(Part[] parts, IntersectionState intersection, bool constrained)
        {
            Parts = parts;
            Intersection = intersection;
            Constrained = constrained;
            var builder = new HashCode();
            builder.Add(intersection);
            foreach (var part in parts)
                builder.Add(part);
            Hash = builder.ToHashCode();
        }
    }

    internal IntersectionState Intersection => extra switch
    {
        null => (IntersectionState)(uint)(packed & 3u),
        SimpleData simple => simple.Intersection,
        PartsData parts => parts.Intersection,
        _ => 0
    };

    internal bool Constrained => extra is PartsData { Constrained: true };

    internal RelationKey(Type source, Type target, IntersectionState intersection)
    {
        if ((source.Id | target.Id) <= IdMask && ((uint)intersection & ~3u) == 0)
        {
            extra = null;
            packed = ((ulong)source.Id << 32) | ((ulong)target.Id << 2) | (uint)intersection;
        }
        else
        {
            extra = new SimpleData(source, target, intersection);
            packed = 0;
        }
    }

    // r90 T2-1：两个 id 加状态位合进一个 64 位字做一次乘法混合，替掉 HashCode.Combine 的三轮
    // 组合。哈希只决定桶位置，等值判定仍走 Equals，因此换混合函数不改变缓存语义。
    private static int Pack(uint first, uint second, uint state)
        => unchecked((int)(((ulong)first << 32 | second) * 0x9E3779B97F4A7C15UL >> 32) ^ (int)state);

    internal RelationKey(IEnumerable<Part> parts, IntersectionState intersection) : this(parts, intersection, false) { }

    internal RelationKey(IEnumerable<Part> parts, IntersectionState intersection, bool constrained)
    {
        var array = parts.ToArray();
        if (!constrained && array is [{ Kind: (byte)'s', Type: null, Ordinal: 0 },
            { Kind: (byte)'t', Type: not null, Ordinal: 0 }, { Kind: (byte)'t', Type: not null, Ordinal: 0 }])
        {
            var source = array[1].Type!;
            var target = array[2].Type!;
            if ((source.Id | target.Id) <= IdMask && ((uint)intersection & ~3u) == 0)
            {
                extra = null;
                packed = ((ulong)source.Id << 32) | ((ulong)target.Id << 2) | (uint)intersection;
            }
            else
            {
                extra = new SimpleData(source, target, intersection);
                packed = 0;
            }
            return;
        }
        extra = new PartsData(array, intersection, constrained);
        packed = 0;
    }

    internal bool EqualsRef(in RelationKey other)
    {
        if (extra is null)
            return other.extra is null && packed == other.packed;
        if (extra is SimpleData simple)
            return other.extra is SimpleData that
                && simple.Hash == that.Hash && simple.Intersection == that.Intersection
                && ReferenceEquals(simple.Source, that.Source) && ReferenceEquals(simple.Target, that.Target);
        if (extra is not PartsData parts || other.extra is not PartsData otherParts)
            return false;
        return parts.Hash == otherParts.Hash && parts.Intersection == otherParts.Intersection
            && parts.Parts.AsSpan().SequenceEqual(otherParts.Parts);
    }

    public bool Equals(RelationKey other) => EqualsRef(in other);
    public override bool Equals(object? obj) => obj is RelationKey other && EqualsRef(in other);
    public override int GetHashCode()
    {
        if (extra is null)
        {
            uint sourceId = (uint)(packed >> 32) & IdMask;
            uint targetId = (uint)(packed >> 2) & IdMask;
            return Pack(sourceId, targetId, (uint)packed & 3u);
        }
        return extra is SimpleData simple ? simple.Hash : ((PartsData)extra).Hash;
    }
}

// Generic keys rename unconstrained parameters by first occurrence across both
// references. Concrete types and constrained parameters retain their identities.
internal sealed class RelationKeys(TypeContext context, TypeReferences references, TypeConstraints constraints)
{
    internal async ValueTask<(RelationKey Key, bool Constrained)> CreateAsync(Type source, Type target,
        IntersectionState intersection = 0, bool identity = false, bool ignoreConstraints = false, CancellationToken cancellation = default)
    {
        var key = await CreateKeyAsync(source, target, intersection, identity, ignoreConstraints, cancellation).ConfigureAwait(false);
        return (key, key.Constrained);
    }

    internal async ValueTask<RelationKey> CreateKeyAsync(Type source, Type target,
        IntersectionState intersection = 0, bool identity = false, bool ignoreConstraints = false, CancellationToken cancellation = default)
    {
        var mark = Diagnostics.CompilationCapture.Mark();
        try
        {
            return await CreateCoreAsync(source, target, intersection, identity, ignoreConstraints, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelKeys, mark);
        }
    }

    private async ValueTask<RelationKey> CreateCoreAsync(Type source, Type target,
        IntersectionState intersection, bool identity, bool ignoreConstraints, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(source);
        context.RequireOwned(target);
        if (identity && source.Id > target.Id)
            (source, target) = (target, source);
        // The plain two-type key is the common case, and a reference without the Reference flag
        // can never be generic, so the two probing calls are skipped outright.
        if (!GenericCandidate(source) && !GenericCandidate(target))
            return new RelationKey(source, target, intersection);
        if (!await GenericAsync(source, cancellation).ConfigureAwait(false)
            || !await GenericAsync(target, cancellation).ConfigureAwait(false))
            return new RelationKey(source, target, intersection);
        return await CreateGenericAsync((TypeReference)source, (TypeReference)target, intersection, ignoreConstraints,
            cancellation).ConfigureAwait(false);
    }

    // 同步判定候选是否真的包含类型参数：已解析的具体实例（Promise<void>、Array<string> 等）
    // 的泛型键与简单键等价，可直接走栈上的简单键，避免每次关系比较都异步构造泛型键。
    private static bool GenericCandidate(Type type)
    {
        if (type is not TypeReference { Node: null } candidate
            || (candidate.ObjectFlags & ObjectFlags.Reference) == 0)
            return false;
        return GenericArguments(candidate.ResolvedTypeArguments, 8);
    }

    private static bool GenericArguments(IReadOnlyList<Type>? arguments, int depth)
    {
        if (arguments is null)
            return true;
        for (int i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument is TypeParameter)
                return true;
            if (argument is TypeReference { Node: null } nested && (nested.ObjectFlags & ObjectFlags.Reference) != 0)
            {
                if (depth == 0 || GenericArguments(nested.ResolvedTypeArguments, depth - 1))
                    return true;
            }
        }
        return false;
    }

    internal bool TryCreateSimple(Type source, Type target, IntersectionState intersection, bool identity, out RelationKey key)
    {
        context.RequireOwned(source);
        context.RequireOwned(target);
        if (identity && source.Id > target.Id)
            (source, target) = (target, source);
        if (GenericCandidate(source) || GenericCandidate(target))
        {
            key = default;
            return false;
        }
        key = new RelationKey(source, target, intersection);
        return true;
    }

    // Keep the recursive writer's closure and collections off the ordinary two-type path.
    private async ValueTask<RelationKey> CreateGenericAsync(TypeReference source, TypeReference target,
        IntersectionState intersection, bool ignoreConstraints, CancellationToken cancellation)
    {
        var parts = new List<RelationKey.Part>();
        bool constrained = false;
        parts.Add(new((byte)'g'));
        var parameters = new Dictionary<Type, int>();
        await WriteAsync((TypeReference)source, 0).ConfigureAwait(false);
        parts.Add(new((byte)','));
        await WriteAsync((TypeReference)target, 0).ConfigureAwait(false);
        async ValueTask WriteAsync(TypeReference type, int depth)
        {
            parts.Add(new((byte)'t', type.ReferencedType));
            foreach (var argument in type.ResolvedTypeArguments!)
            {
                cancellation.ThrowIfCancellationRequested();
                if (argument is TypeParameter parameter)
                {
                    if (ignoreConstraints
                        || await constraints.ParameterConstraintAsync(parameter, cancellation).ConfigureAwait(false) is null)
                    {
                        if (!parameters.TryGetValue(parameter, out int ordinal))
                            parameters.Add(parameter, ordinal = parameters.Count);
                        parts.Add(new((byte)'=', Ordinal: ordinal));
                        continue;
                    }
                    constrained = true;
                }
                else if (depth < 4 && await GenericAsync(argument, cancellation).ConfigureAwait(false))
                {
                    parts.Add(new((byte)'<'));
                    await WriteAsync((TypeReference)argument, depth + 1).ConfigureAwait(false);
                    parts.Add(new((byte)'>'));
                    continue;
                }
                parts.Add(new((byte)'-', argument));
            }
        }
        return new RelationKey(parts, intersection, constrained);
    }

    private async ValueTask<bool> GenericAsync(Type type, CancellationToken cancellation)
    {
        if (type is not TypeReference { Node: null } reference || (type.ObjectFlags & ObjectFlags.Reference) == 0)
            return false;
        var arguments = await references.TypeArgumentsAsync(reference, cancellation).ConfigureAwait(false);
        Stack<Type>? pending = null;
        for (int i = arguments.Count - 1; i >= 0; i--)
        {
            var argument = arguments[i];
            if (argument is TypeParameter)
                return true;
            if (argument is TypeReference { Node: null } nested && (nested.ObjectFlags & ObjectFlags.Reference) != 0)
                (pending ??= []).Push(nested);
        }
        while (pending is not null && pending.TryPop(out var current))
        {
            cancellation.ThrowIfCancellationRequested();
            var next = await references.TypeArgumentsAsync((TypeReference)current, cancellation).ConfigureAwait(false);
            for (int i = next.Count - 1; i >= 0; i--)
            {
                var argument = next[i];
                if (argument is TypeParameter)
                    return true;
                if (argument is TypeReference { Node: null } nested && (nested.ObjectFlags & ObjectFlags.Reference) != 0)
                    pending.Push(nested);
            }
        }
        return false;
    }
}
