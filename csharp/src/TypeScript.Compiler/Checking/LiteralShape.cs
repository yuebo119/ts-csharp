namespace TypeScript.Compiler.Checking;

/// <summary>
/// r81 W3 期 A 的覆盖率影子统计（TSHARP_SHAPE_PROBE=1）。只观察、不改变任何检查行为：
/// 对每个对象字面量判断形状路径是否适用（无 spread/computed、全部为属性赋值、有注解目标、
/// 非解构、非 as const），并统计属性数分布与能否落在定长前缀内。用途是在实现形状分派之前
/// 先量出期 A 的覆盖面上限，形状缓冲本身按 plan §16 另行实现。
/// </summary>
internal static class LiteralShapeProbe
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("TSHARP_SHAPE_PROBE") == "1";
    private static long literals, candidates, candidateProperties, overflowed;

    internal static void Observe(bool shapeApplicable, int propertyCount, bool fitsInline)
    {
        if (!Enabled) return;
        Interlocked.Increment(ref literals);
        if (!shapeApplicable) return;
        Interlocked.Increment(ref candidates);
        Interlocked.Add(ref candidateProperties, propertyCount);
        if (!fitsInline) Interlocked.Increment(ref overflowed);
    }

    internal static void Dump()
    {
        if (!Enabled) return;
        double ratio = literals == 0 ? 0 : 100.0 * candidates / literals;
        double avg = candidates == 0 ? 0 : (double)candidateProperties / candidates;
        Console.Error.WriteLine(
            $"shapeProbe literals={literals} candidates={candidates} ({ratio:F1}%) "
            + $"avgProperties={avg:F2} overflowedInline={overflowed}");
    }
}