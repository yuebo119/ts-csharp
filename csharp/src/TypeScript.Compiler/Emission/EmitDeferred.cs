using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Emission;

/// <summary>
/// Bounded worker pool for print/write jobs. Checker-owning threads hand off completed transforms
/// and immediately continue with the next file's transform, so a single checker no longer serializes
/// printing and file writes behind it. Jobs are plain thread-pool tasks (the ambient capture flows
/// through the execution context); the semaphore caps concurrent printers to bound memory and GC
/// contention.
/// </summary>
internal sealed class EmitPrintScheduler : IDisposable
{
    private readonly SemaphoreSlim slots;
    private readonly List<Task> pending = [];
    private readonly object gate = new();

    internal EmitPrintScheduler(int maxConcurrent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrent, 1);
        slots = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        MaxConcurrent = maxConcurrent;
    }

    internal int MaxConcurrent { get; }

    internal Task<EmitResult> Schedule(Func<ValueTask<EmitResult>> work, Task<EmitResult>? previous, CancellationToken cancellation)
    {
        Task<EmitResult> task = Task.Run(async () =>
        {
            if (previous is not null)
                await previous.ConfigureAwait(false);
            await slots.WaitAsync(cancellation).ConfigureAwait(false);
            try { return await work().ConfigureAwait(false); }
            finally { slots.Release(); }
        }, CancellationToken.None);
        lock (gate) pending.Add(task);
        return task;
    }

    internal async ValueTask FlushAsync()
    {
        Task[] tasks;
        lock (gate)
        {
            tasks = [.. pending];
            pending.Clear();
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    internal async ValueTask DrainAsync()
    {
        Task[] tasks;
        lock (gate)
        {
            tasks = [.. pending];
            pending.Clear();
        }
        if (tasks.Length == 0)
            return;
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch { /* the owner failure is already propagating */ }
    }

    public void Dispose() => slots.Dispose();
}

/// <summary>Per-file slot collecting transform diagnostics and deferred print/write jobs.</summary>
internal sealed class DeferredEmitResult
{
    private readonly List<Task<EmitResult>> jobs = [];
    private readonly List<Diagnostic> ownerDiagnostics = [];
    private readonly object gate = new();
    private bool skipped;

    internal void Add(Task<EmitResult> job)
    {
        lock (gate) jobs.Add(job);
    }

    internal void AddDiagnostics(IEnumerable<Diagnostic> diagnostics)
    {
        lock (gate) ownerDiagnostics.AddRange(diagnostics);
    }

    internal void MarkSkipped()
    {
        lock (gate) skipped = true;
    }

    internal async ValueTask<EmitResult> CompleteAsync()
    {
        Task<EmitResult>[] pendingJobs;
        Diagnostic[] owner;
        bool emitSkipped;
        lock (gate)
        {
            pendingJobs = [.. jobs];
            owner = [.. ownerDiagnostics];
            emitSkipped = skipped;
        }
        var results = await Task.WhenAll(pendingJobs).ConfigureAwait(false);
        List<Diagnostic> diagnostics = [.. owner];
        List<Utf8String> emitted = [];
        List<SourceMapEmitResult> maps = [];
        foreach (var result in results)
        {
            emitSkipped |= result.EmitSkipped;
            diagnostics.AddRange(result.Diagnostics);
            emitted.AddRange(result.EmittedFiles);
            maps.AddRange(result.SourceMaps);
        }
        return new(emitSkipped, DiagnosticCollection.SortAndDeduplicate(diagnostics), emitted, maps);
    }
}
