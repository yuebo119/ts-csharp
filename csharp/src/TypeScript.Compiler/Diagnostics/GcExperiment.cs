using System.Runtime;

namespace TypeScript.Compiler.Diagnostics;

/// <summary>
/// r90 T0-2 实验：把检查相位放进不同的 GC 形态，量出 GC 可回收耗时。
/// TSHARP_GC_ARM 未设时完全中性（只读一次环境变量）。
///   none       → 只统计 GC 暂停/次数/分配
///   lowlatency → SustainedLowLatency
///   nogc       → TryStartNoGCRegion(TSHARP_NOGC_MB MiB)
/// 三种臂都会在相位结束时向 stderr 打一行统计，供离线比对。
/// </summary>
internal static class GcExperiment
{
    internal static IDisposable? Begin()
    {
        var arm = Environment.GetEnvironmentVariable("TSHARP_GC_ARM");
        if (string.IsNullOrEmpty(arm) || arm == "off")
            return null;
        var start = new Snapshot();
        return arm switch
        {
            "lowlatency" => new Session(arm, start, LowLatency()),
            "nogc" => new Session(arm, start, NoGc()),
            _ => new Session(arm, start, null)
        };
    }

    private readonly record struct Snapshot(long PauseTicks, int Gen0, int Gen1, int Gen2, long Allocated)
    {
        internal static Snapshot Take() => new(
            GC.GetTotalPauseDuration().Ticks,
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            GC.GetTotalAllocatedBytes(precise: false));
    }

    private static void Report(string arm, Snapshot start, Snapshot end)
        => Console.Error.WriteLine(
            $"gc-arm: {arm} pause_ms={(end.PauseTicks - start.PauseTicks) / 10_000.0:F1} " +
            $"gc=({end.Gen0 - start.Gen0},{end.Gen1 - start.Gen1},{end.Gen2 - start.Gen2}) " +
            $"alloc_mb={(end.Allocated - start.Allocated) / 1048576.0:F1} " +
            $"typestore_verify={Checking.TypeStore.Verifying} typestore_mismatches={Checking.TypeStore.Mismatches} " +
            $"unionmap_enabled={Checking.UnionPairCache.Enabled} unionmap_hits={Checking.UnionPairCache.Hits} " +
            $"unionmap_misses={Checking.UnionPairCache.Misses} " +
            $"relprobe=({Checking.RelationProbe.Calls},{Checking.RelationProbe.IdentityFlags}," +
            $"{Checking.RelationProbe.Unstructured},{Checking.RelationProbe.Session})");

    private static IDisposable? LowLatency()
    {
        var previous = GCSettings.LatencyMode;
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        Console.Error.WriteLine($"gc-arm: lowlatency engaged (previous {previous})");
        return new ModeRestore(previous);
    }

    private static IDisposable? NoGc()
    {
        long megabytes = 8 * 1024;
        if (long.TryParse(Environment.GetEnvironmentVariable("TSHARP_NOGC_MB"), out var parsed) && parsed > 0)
            megabytes = parsed;
        long budget = megabytes * 1024 * 1024;
        bool entered;
        try
        {
            entered = GC.TryStartNoGCRegion(budget, disallowFullBlockingGC: true);
        }
        catch (Exception e) when (e is InsufficientMemoryException or InvalidOperationException or OutOfMemoryException)
        {
            entered = false;
        }
        Console.Error.WriteLine($"gc-arm: nogc budget={megabytes}MiB entered={entered}");
        return entered ? new EndRegion() : null;
    }

    private sealed class Session(string arm, Snapshot start, IDisposable? mode) : IDisposable
    {
        private string? name = arm;
        private Snapshot begin = start;
        private IDisposable? modeScope = mode;

        public void Dispose()
        {
            modeScope?.Dispose();
            modeScope = null;
            if (name is null)
                return;
            Report(name, begin, Snapshot.Take());
            name = null;
        }
    }

    private sealed class ModeRestore(GCLatencyMode previous) : IDisposable
    {
        public void Dispose() => GCSettings.LatencyMode = previous;
    }

    private sealed class EndRegion : IDisposable
    {
        public void Dispose()
        {
            if (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion)
                return;
            try
            {
                GC.EndNoGCRegion();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}