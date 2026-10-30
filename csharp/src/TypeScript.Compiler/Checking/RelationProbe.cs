namespace TypeScript.Compiler.Checking;

/// <summary>
/// r90 T2-4 的探针：统计关系入口的短路分布，用来判断「再加一层 flags 位集预筛」有没有空间。
/// 只在 TSHARP_REL_PROBE=1 时计数；未设时三个静态只读判断，不改变行为。
/// 分类与 <see cref="TypeRelations.RelatedCoreAsync"/> 的现有分支一一对应：
///   1. identity 的 flags 不等 → false（已有的按位短路）
///   2. 两侧都不含 StructuredOrInstantiable → false（已有的按位短路）
///   3. 其余进入递归会话（结构化比较，flags 无法单独决定）
/// </summary>
internal static class RelationProbe
{
    private static readonly bool enabled =
        Environment.GetEnvironmentVariable("TSHARP_REL_PROBE") == "1";
    private static long calls, identityFlags, unstructured, session;

    internal static bool Enabled => enabled;
    internal static long Calls => Interlocked.Read(ref calls);
    internal static long IdentityFlags => Interlocked.Read(ref identityFlags);
    internal static long Unstructured => Interlocked.Read(ref unstructured);
    internal static long Session => Interlocked.Read(ref session);

    internal static void Call() => Interlocked.Increment(ref calls);

    internal static void IdentityFlagMismatch() => Interlocked.Increment(ref identityFlags);

    internal static void UnstructuredFalse() => Interlocked.Increment(ref unstructured);

    internal static void EnteredSession() => Interlocked.Increment(ref session);
}