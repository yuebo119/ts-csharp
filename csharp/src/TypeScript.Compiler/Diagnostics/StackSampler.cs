using System.Collections.Concurrent;
using System.Diagnostics;

namespace TypeScript.Compiler.Diagnostics;

// 临时探针（TSHARP_STACK_SAMPLE=1）：AOT 上 EventPipe 不可用，后台线程又采不到别的线程的栈，
// 因此改成在热路径上按固定间隔自采样当前线程栈，按「声明类型.方法」聚合帧数。
// 目的只是判定这条路线是否可行（AOT 是否保留方法名），定位结束后整文件删除。
internal static class StackSampler
{
    internal static readonly bool Enabled =
        Environment.GetEnvironmentVariable("TSHARP_STACK_SAMPLE") == "1";

    private const int Interval = 9973;

    private static readonly ConcurrentDictionary<string, int> hits = new();
    private static long sequence;

    [ThreadStatic]
    private static bool inside;

    internal static void MaybeSample()
    {
        if (!Enabled || inside)
            return;
        if (Interlocked.Increment(ref sequence) % Interval != 0)
            return;
        inside = true;
        try
        {
            var trace = new StackTrace(2, false);
            for (int i = 0; i < trace.FrameCount; i++)
            {
                // AOT 与裁剪环境下 StackFrame.GetMethod 被标注为不可用（IL2026），
                // DiagnosticMethodInfo 是运行时提供的替代品，保留了方法名。
                var frame = trace.GetFrame(i);
                var info = frame is null ? null : System.Diagnostics.DiagnosticMethodInfo.Create(frame);
                string name = info is null
                    ? "<unknown>"
                    : $"{info.DeclaringTypeName ?? "<type>"}.{info.Name}";
                hits.AddOrUpdate(name, 1, static (_, value) => value + 1);
            }
        }
        catch (Exception exception)
        {
            hits.AddOrUpdate("<error:" + exception.GetType().Name + ">", 1, static (_, value) => value + 1);
        }
        finally
        {
            inside = false;
        }
    }

    internal static void Report(TextWriter output)
    {
        if (!Enabled)
            return;
        foreach (var (name, count) in hits.OrderByDescending(pair => pair.Value).Take(40))
            output.WriteLine($"stack {name,-60} {count,8}");
    }
}
