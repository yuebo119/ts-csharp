namespace TypeScript.Compiler.Checking;

/// <summary>
/// Direct-mapped cache in front of union normalization. Covers up to four input types,
/// reduction mode, alias and origin identity; a hit skips flattening, sorting, literal
/// reduction and the union dictionary lookup.
/// </summary>
internal sealed class UnionPairCache
{
    private const int SlotCount = 16384;
    private const int SlotMask = SlotCount - 1;

    private static readonly bool enabled =
        Environment.GetEnvironmentVariable("TSHARP_UNION_MAP") != "0";
    private static long hits, misses;

    internal static bool Enabled => enabled;
    internal static long Hits => Interlocked.Read(ref hits);
    internal static long Misses => Interlocked.Read(ref misses);

    private struct Slot
    {
        internal uint K0, K1, K2, K3;
        internal int Count;
        internal UnionReduction Reduction;
        internal TypeAlias? Alias;
        internal Type? Origin;
        internal Type? Value;
    }

    private readonly Slot[] slots = new Slot[SlotCount];

    private static int BuildKey(IReadOnlyList<Type> types, UnionReduction reduction, TypeAlias? alias,
        Type? origin, Span<uint> keys, out uint hash)
    {
        int count = types.Count;
        for (int i = 0; i < count; i++)
            keys[i] = types[i].Id;
        for (int i = 1; i < count; i++)
        {
            uint value = keys[i];
            int j = i - 1;
            while (j >= 0 && keys[j] > value)
            {
                keys[j + 1] = keys[j];
                j--;
            }
            keys[j + 1] = value;
        }
        uint h = 2166136261u;
        for (int i = 0; i < count; i++)
        {
            h ^= keys[i];
            h *= 16777619u;
        }
        h ^= (uint)reduction;
        h *= 16777619u;
        h ^= (uint)count;
        h *= 16777619u;
        if (alias is not null)
        {
            h ^= (uint)alias.Symbol.Id;
            h *= 16777619u;
        }
        if (origin is not null)
        {
            h ^= origin.Id;
            h *= 16777619u;
        }
        h ^= h >> 16;
        hash = h;
        return count;
    }

    internal bool TryGet(IReadOnlyList<Type> types, UnionReduction reduction, TypeAlias? alias, Type? origin, out Type? value)
    {
        if (!enabled || types.Count > 4)
        {
            value = null;
            return false;
        }
        Span<uint> keys = stackalloc uint[4];
        int count = BuildKey(types, reduction, alias, origin, keys, out uint hash);
        ref var slot = ref slots[(int)(hash & SlotMask)];
        if (slot.Count == count && slot.Reduction == reduction
            && ReferenceEquals(slot.Alias, alias) && ReferenceEquals(slot.Origin, origin)
            && slot.K0 == keys[0]
            && (count < 2 || slot.K1 == keys[1])
            && (count < 3 || slot.K2 == keys[2])
            && (count < 4 || slot.K3 == keys[3]))
        {
            value = slot.Value;
            hits++;
            return true;
        }
        misses++;
        value = null;
        return false;
    }

    internal void Set(IReadOnlyList<Type> types, UnionReduction reduction, TypeAlias? alias, Type? origin, Type value)
    {
        if (!enabled || types.Count > 4)
            return;
        Span<uint> keys = stackalloc uint[4];
        int count = BuildKey(types, reduction, alias, origin, keys, out uint hash);
        ref var slot = ref slots[(int)(hash & SlotMask)];
        slot.K0 = keys[0];
        slot.K1 = count > 1 ? keys[1] : 0;
        slot.K2 = count > 2 ? keys[2] : 0;
        slot.K3 = count > 3 ? keys[3] : 0;
        slot.Count = count;
        slot.Reduction = reduction;
        slot.Alias = alias;
        slot.Origin = origin;
        slot.Value = value;
    }
}
