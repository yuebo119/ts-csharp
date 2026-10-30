namespace TypeScript.Compiler.Checking;

/// <summary>
/// r90 T2-2: 1024 槽直接映射缓存，放在 <see cref="TypeAlgebra"/> 的 unionPairs 字典之前。
/// 只覆盖最常见的两类型联合（源与目标都是真实联合、无别名），键是「两个句柄 + 归约模式」。
/// 命中率由静态计数器记录，判据是「命中率 &lt;5% 则不做」；TSHARP_UNION_MAP=0 可关闭，
/// 用来做同二进制两臂 A/B（关闭时每次调用只多一次静态只读判断）。
/// </summary>
internal sealed class UnionPairCache
{
    private const int SlotCount = 1024;
    private const int SlotMask = SlotCount - 1;

    private static readonly bool enabled =
        Environment.GetEnvironmentVariable("TSHARP_UNION_MAP") != "0";
    private static long hits, misses;

    internal static bool Enabled => enabled;
    internal static long Hits => Interlocked.Read(ref hits);
    internal static long Misses => Interlocked.Read(ref misses);

    private struct Slot
    {
        internal uint First;
        internal uint Second;
        internal UnionReduction Reduction;
        internal bool Used;
        internal Type? Value;
    }

    private readonly Slot[] slots = new Slot[SlotCount];

    internal bool TryGet(uint first, uint second, UnionReduction reduction, out Type? value)
    {
        ref var slot = ref slots[SlotOf(first, second, reduction)];
        value = slot.Value;
        if (slot.Used && slot.First == first && slot.Second == second && slot.Reduction == reduction)
        {
            Interlocked.Increment(ref hits);
            return true;
        }
        Interlocked.Increment(ref misses);
        return false;
    }

    internal void Set(uint first, uint second, UnionReduction reduction, Type value)
    {
        ref var slot = ref slots[SlotOf(first, second, reduction)];
        slot.First = first;
        slot.Second = second;
        slot.Reduction = reduction;
        slot.Value = value;
        slot.Used = true;
    }

    private static int SlotOf(uint first, uint second, UnionReduction reduction)
        => (int)((first * 0x9E3779B1u + second * 0x85EBCA77u + (uint)reduction) >> 22) & SlotMask;
}