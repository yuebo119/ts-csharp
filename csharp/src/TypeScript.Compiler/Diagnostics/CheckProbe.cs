using System.Diagnostics;

namespace TypeScript.Compiler.Diagnostics;

// Temporary r116 profiling hook (env TSHARP_CHECK_TRACE=1); remove before shipping.
public static class CheckProbe
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("TSHARP_CHECK_TRACE") == "1";
    internal const int ObjTotal = 0, Grammar = 1, Probability = 2, PropAsync = 3, TypeCreate = 4,
        Relation = 5, Mutable = 6, SymType = 7, VarAsync = 8, SourceElement = 9,
        VarAnn = 10, VarFlags = 11, VarValue = 12, VarExpr = 13, VarShadow = 14, VarRoot = 15,
        VarGrammar = 16, VarName = 17, VarDisp = 18, VarMerged = 19, VarList = 20, Unreach = 21,
        ObjCtx = 22, ObjTry = 23, ObjConst = 24, ObjProps = 25, Scan = 26;
    private static readonly long[] Ticks = new long[32];
    private static readonly long[] Counts = new long[32];

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static void End(int id, long start)
    {
        if (start == 0) return;
        Interlocked.Add(ref Ticks[id], Stopwatch.GetTimestamp() - start);
        Interlocked.Increment(ref Counts[id]);
    }

    public static void Dump()
    {
        if (!Enabled) return;
        string[] names = ["objTotal", "grammar", "propLoop", "propAsync", "typeCreate", "relation", "mutable", "symType", "varAsync", "sourceElement", "varAnn", "varFlags", "varValue", "varExpr", "varShadow", "varRoot", "varGrammar", "varName", "varDisp", "varMerged", "varList", "unreach", "objCtx", "objTry", "objConst", "objProps", "scan"];
        for (int i = 0; i < names.Length; i++)
            Console.Error.WriteLine($"CHECKTRACE {names[i]} ms={Ticks[i] * 1000.0 / Stopwatch.Frequency:F3} n={Counts[i]}");
    }
}
