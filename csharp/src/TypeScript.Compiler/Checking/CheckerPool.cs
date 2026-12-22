using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Checking;

internal sealed class CheckerPool
{
    // Checker-local caches make extra checkers pay off only up to a point: measured on a 16-core
    // host, throughput bottoms out at eight checkers (medium 310/191/176/192 ms at 1/4/8/16) while
    // resident memory keeps growing, so scale with the machine but stay inside that band.
    internal static int DefaultCheckerCount => Math.Clamp(Environment.ProcessorCount / 4, 4, 8);
    // 万文件级工程里构造期成本被文件数摊薄，加倍池子仍有净收益：r81 在 VS Code（11,888 文件）
    // 上实测 8 对 16 的端到端 63.5 s -> 58.3 s（CPU +66%）；而 65 文件的 medium 夹具上 16 是
    // 确定性退化 +3.0%（r56）。按文件数分级，让小工程永远走旧带；阈值 5,000 在 1k/5k/10k
    // 三点配对落地前是暂定值。
    private const int LargeProjectFileCount = 5000;
    internal static int DefaultCheckerCountFor(int fileCount) => fileCount >= LargeProjectFileCount
        ? Math.Clamp(Environment.ProcessorCount / 2, 8, 16)
        : DefaultCheckerCount;
    private const int MaximumCheckerCount = 256;
    private readonly CompilerProgram program;
    private readonly Checker[] checkers;
    private readonly SemaphoreSlim[] gates;
    private readonly Dictionary<SourceFileNode, int> associations;
    private readonly List<int>[] filesByChecker;
    private readonly bool reverseOrder;
    private readonly bool typesFirst;
    private readonly bool editorFirst;

    private CheckerPool(CompilerProgram program, Checker[] checkers, int[] assignments, bool reverseOrder, bool typesFirst, bool editorFirst)
    {
        this.program = program;
        this.checkers = checkers;
        this.reverseOrder = reverseOrder;
        this.typesFirst = typesFirst;
        this.editorFirst = editorFirst;
        gates = checkers.Select(_ => new SemaphoreSlim(1, 1)).ToArray();
        associations = new(program.SourceFiles.Count);
        filesByChecker = checkers.Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < program.SourceFiles.Count; i++)
        {
            associations.Add(program.SourceFiles[i].Syntax, assignments[i]);
            filesByChecker[assignments[i]].Add(i);
        }
        if (reverseOrder)
            foreach (var group in filesByChecker)
                group.Reverse();
    }

    internal int Count => checkers.Length;

    internal static async ValueTask<CheckerPool> CreateAsync(CompilerProgram program, bool singleThreaded,
        CancellationToken cancellation = default, bool reverseOrder = false, bool typesFirst = false, bool editorFirst = false)
    {
        cancellation.ThrowIfCancellationRequested();
        using var capture = CompilationCapture.Measure("phase:checkConstruct"u8, traced: false);
        int count = singleThreaded ? 1 : program.Configuration.Options.Checkers ?? DefaultCheckerCountFor(program.SourceFiles.Count);
        count = Math.Clamp(count, 1, Math.Max(1, Math.Min(program.SourceFiles.Count, MaximumCheckerCount)));
        var assignments = CheckerPartitions.ForProgram(program, count, cancellation);
        var checkers = new Checker[count];
        if (count == 1)
            checkers[0] = await program.CreateCheckerAsync(cancellation);
        else
            await Task.WhenAll(Enumerable.Range(0, count).Select(index => Task.Run(async () =>
                checkers[index] = await program.CreateCheckerAsync(cancellation), cancellation)));
        cancellation.ThrowIfCancellationRequested();
        return new(program, checkers, assignments, reverseOrder, typesFirst, editorFirst);
    }

    internal int OwnerOf(SourceFileNode file) => associations.TryGetValue(file, out int owner)
        ? owner
        : throw new ArgumentException("Source file does not belong to this checker pool", nameof(file));

    internal async ValueTask<Lease> AcquireAsync(SourceFileNode? file = null, CancellationToken cancellation = default)
    {
        int index = file is null ? 0 : OwnerOf(file);
        await gates[index].WaitAsync(cancellation);
        return new(checkers[index], gates[index]);
    }

    internal async ValueTask<IReadOnlyList<Diagnostic>> GetGlobalDiagnosticsAsync(CancellationToken cancellation = default)
    {
        var globals = new IReadOnlyList<Diagnostic>[Count];
        for (int i = 0; i < Count; i++)
        {
            await gates[i].WaitAsync(cancellation).ConfigureAwait(false);
            try { globals[i] = checkers[i].DetailedDiagnosticsForFile(null, includeEmitOnly: true); }
            finally { gates[i].Release(); }
        }
        cancellation.ThrowIfCancellationRequested();
        return DiagnosticCollection.SortAndDeduplicate(globals.SelectMany(d => d));
    }

    internal async ValueTask<(IReadOnlyList<Diagnostic> Semantic, IReadOnlyList<Diagnostic> Global)> GetDiagnosticsAsync(
        CancellationToken cancellation = default, IReadOnlySet<SourceFileNode>? selected = null)
    {
        var (semantic, global) = await CollectDiagnosticsAsync(cancellation, selected, includeDeferredGlobals: false).ConfigureAwait(false);
        return (semantic.SelectMany(d => d).ToArray(), global);
    }

    internal async ValueTask<(Dictionary<SourceFileNode, IReadOnlyList<Diagnostic>> Semantic, IReadOnlyList<Diagnostic> Global)> GetDiagnosticsForIncrementalAsync(
        CancellationToken cancellation = default, IReadOnlySet<SourceFileNode>? selected = null)
    {
        var (semantic, global) = await CollectDiagnosticsAsync(cancellation, selected, includeDeferredGlobals: true).ConfigureAwait(false);
        var byFile = new Dictionary<SourceFileNode, IReadOnlyList<Diagnostic>>();
        for (int i = 0; i < semantic.Length; i++)
            if (semantic[i] is { } diagnostics) byFile[program.SourceFiles[i].Syntax] = diagnostics;
        return (byFile, global);
    }

    private async ValueTask<(IReadOnlyList<Diagnostic>[] Semantic, IReadOnlyList<Diagnostic> Global)> CollectDiagnosticsAsync(
        CancellationToken cancellation, IReadOnlySet<SourceFileNode>? selected, bool includeDeferredGlobals)
    {
        var semantic = new IReadOnlyList<Diagnostic>?[program.SourceFiles.Count];
        var globals = new IReadOnlyList<Diagnostic>[Count];
        using var capture = CompilationCapture.Measure("phase:checkPool"u8, traced: false);
        // r90 T0-2：TSHARP_GC_ARM 未设时中性，不改变任何行为。
        using var gcExperiment = GcExperiment.Begin();
        if (Count > 1 && (selected is null || selected.Count == program.SourceFiles.Count)
            && !typesFirst && !editorFirst && !reverseOrder && program.SourceFiles.Count >= LargeProjectFileCount)
            return await CollectDynamicAsync(semantic, globals, selected, includeDeferredGlobals, cancellation).ConfigureAwait(false);
        async Task CheckGroupAsync(int index)
        {
            await gates[index].WaitAsync(cancellation);
            using var lease = new Lease(checkers[index], gates[index]);
            // A partition may be empty. Its checker still contributes global diagnostics.
            var checker = checkers[index];
            HashSet<Diagnostic>? seenGlobals = includeDeferredGlobals
                ? new HashSet<Diagnostic>(checker.DetailedDiagnosticsForFile(null, includeEmitOnly: true), DiagnosticEqualityComparer.Instance)
                : null;
            List<Diagnostic>?[]? newGlobals = includeDeferredGlobals ? new List<Diagnostic>?[program.SourceFiles.Count] : null;
            using (CompilationCapture.Measure("phase:partition"u8, traced: false))
            using (CompilationCapture.Measure(Utf8String.FromString("phase:partition#" + index), traced: false))
            {
                if (typesFirst)
                {
                    // Go harness checkorder=typesfirst: query every node of every file in reverse
                    // file order before checking files in program order.
                    for (int k = filesByChecker[index].Count - 1; k >= 0; k--)
                    {
                        int i = filesByChecker[index][k];
                        var file = program.SourceFiles[i].Syntax;
                        if (selected is not null && !selected.Contains(file) || checker.SkipProgramFile(file))
                            continue;
                        await CheckerOrderQueries.QueryNodesAsync(checker, file, cancellation).ConfigureAwait(false);
                    }
                }
                if (editorFirst)
                {
                    // Go harness checkorder=editorfirst: signature help, inlay hints and hover
                    // over every file in reverse file order before checking files normally.
                    for (int k = filesByChecker[index].Count - 1; k >= 0; k--)
                    {
                        int i = filesByChecker[index][k];
                        var file = program.SourceFiles[i].Syntax;
                        if (selected is not null && !selected.Contains(file) || checker.SkipProgramFile(file))
                            continue;
                        await CheckerOrderQueries.EditorFirstAsync(checker, program, file, cancellation).ConfigureAwait(false);
                    }
                }
                foreach (int i in filesByChecker[index])
                {
                    var file = program.SourceFiles[i].Syntax;
                    if ((selected is null || selected.Contains(file)) && !checker.SkipProgramFile(file))
                    {
                        var mark = includeDeferredGlobals ? checker.CaptureDiagnosticMark() : default;
                        await checker.CheckSourceFileAsync(file, cancellation).ConfigureAwait(false);
                        if (seenGlobals is not null)
                        {
                            List<Diagnostic>? added = null;
                            foreach (var diagnostic in checker.GlobalDiagnosticsSince(mark, includeEmitOnly: true))
                                if (seenGlobals.Add(diagnostic))
                                    (added ??= []).Add(diagnostic);
                            if (added is not null) newGlobals![i] = added;
                        }
                    }
                }
            }
            // Later files can add diagnostics to earlier files in the same partition.
            using (CompilationCapture.Measure("phase:partitionDiag"u8, traced: false))
            {
                var diagnostics = checker.GroupDiagnosticsByFile();
                foreach (int i in filesByChecker[index])
                {
                    var file = program.SourceFiles[i].Syntax;
                    var fileDiagnostics = checker.DetailedDiagnosticsForProgramFile(file, diagnostics[file], includeEmitOnly: selected is not null);
                    if (newGlobals?[i] is { } added)
                    {
                        bool plainJavaScript = (file.Flags & NodeFlags.JavaScriptFile) != 0
                            && file.CheckJsDirective?.Enabled != true && program.Configuration.Options.CheckJs != true;
                        if (plainJavaScript)
                            added = added.Where(diagnostic => JavaScriptDiagnostics.IsPlainError(diagnostic.Code)).ToList();
                        if (added.Count != 0)
                            fileDiagnostics = DiagnosticCollection.SortAndDeduplicate(fileDiagnostics.Concat(added));
                    }
                    semantic[i] = fileDiagnostics;
                }
                globals[index] = diagnostics[null].ToArray();
            }
        }
        if (Count == 1)
            await CheckGroupAsync(0).ConfigureAwait(false);
        else
            await Task.WhenAll(Enumerable.Range(0, Count).Select(index => Task.Run(() => CheckGroupAsync(index), cancellation))).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return (semantic.Select(d => d ?? Array.Empty<Diagnostic>()).ToArray(), DiagnosticCollection.SortAndDeduplicate(globals.SelectMany(d => d)));
    }

    private async ValueTask<(IReadOnlyList<Diagnostic>[] Semantic, IReadOnlyList<Diagnostic> Global)> CollectDynamicAsync(
        IReadOnlyList<Diagnostic>?[] semantic, IReadOnlyList<Diagnostic>[] globals,
        IReadOnlySet<SourceFileNode>? selected, bool includeDeferredGlobals, CancellationToken cancellation)
    {
        var cursors = new int[Count];
        var grouped = new ILookup<SourceFileNode?, Diagnostic>?[Count];
        var newGlobals = includeDeferredGlobals ? new List<Diagnostic>?[program.SourceFiles.Count] : null;
        var queues = new List<int>[Count];
        var weights = new long[program.SourceFiles.Count];
        for (int i = 0; i < weights.Length; i++)
        {
            var syntax = program.SourceFiles[i].Syntax;
            weights[i] = (long)syntax.NodeCount * 4 + syntax.Source.Bytes.Length / 64 + syntax.Imports.Count * 16L;
        }
        for (int i = 0; i < Count; i++)
        {
            var queue = new List<int>(filesByChecker[i]);
            queue.Sort((left, right) =>
            {
                int weight = weights[right].CompareTo(weights[left]);
                return weight != 0 ? weight : left.CompareTo(right);
            });
            queues[i] = queue;
        }
        async Task WorkerAsync(int index)
        {
            await gates[index].WaitAsync(cancellation).ConfigureAwait(false);
            using var lease = new Lease(checkers[index], gates[index]);
            var checker = checkers[index];
            HashSet<Diagnostic>? seenGlobals = includeDeferredGlobals
                ? new HashSet<Diagnostic>(checker.DetailedDiagnosticsForFile(null, includeEmitOnly: true), DiagnosticEqualityComparer.Instance)
                : null;
            using (CompilationCapture.Measure("phase:partition"u8, traced: false))
            using (CompilationCapture.Measure(Utf8String.FromString("phase:partition#" + index), traced: false))
            {
                while (true)
                {
                    int fileIndex = Claim(cursors, queues, index);
                    if (fileIndex < 0)
                        break;
                    var file = program.SourceFiles[fileIndex].Syntax;
                    if ((selected is not null && !selected.Contains(file)) || checker.SkipProgramFile(file))
                        continue;
                    var mark = includeDeferredGlobals ? checker.CaptureDiagnosticMark() : default;
                    await checker.CheckSourceFileAsync(file, cancellation).ConfigureAwait(false);
                    if (seenGlobals is not null)
                    {
                        List<Diagnostic>? added = null;
                        foreach (var diagnostic in checker.GlobalDiagnosticsSince(mark, includeEmitOnly: true))
                            if (seenGlobals.Add(diagnostic))
                                (added ??= []).Add(diagnostic);
                        if (added is not null)
                            newGlobals![fileIndex] = added;
                    }
                }
            }
            using (CompilationCapture.Measure("phase:partitionDiag"u8, traced: false))
            {
                var diagnostics = checker.GroupDiagnosticsByFile();
                grouped[index] = diagnostics;
                globals[index] = diagnostics[null].ToArray();
            }
        }
        await Task.WhenAll(Enumerable.Range(0, Count).Select(index => Task.Run(() => WorkerAsync(index), cancellation))).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var collector = checkers[0];
        for (int i = 0; i < program.SourceFiles.Count; i++)
        {
            var file = program.SourceFiles[i].Syntax;
            List<Diagnostic>? merged = null;
            for (int worker = 0; worker < Count; worker++)
            {
                foreach (var diagnostic in grouped[worker]![file])
                    (merged ??= []).Add(diagnostic);
            }
            IEnumerable<Diagnostic> fileDiagnostics = merged ?? Enumerable.Empty<Diagnostic>();
            var detailed = collector.DetailedDiagnosticsForProgramFile(file, fileDiagnostics, includeEmitOnly: selected is not null);
            if (newGlobals?[i] is { } added)
            {
                bool plainJavaScript = (file.Flags & NodeFlags.JavaScriptFile) != 0
                    && file.CheckJsDirective?.Enabled != true && program.Configuration.Options.CheckJs != true;
                if (plainJavaScript)
                    added = added.Where(diagnostic => JavaScriptDiagnostics.IsPlainError(diagnostic.Code)).ToList();
                if (added.Count != 0)
                    detailed = DiagnosticCollection.SortAndDeduplicate(detailed.Concat(added));
            }
            semantic[i] = detailed;
        }
        return (semantic.Select(d => d ?? Array.Empty<Diagnostic>()).ToArray(),
            DiagnosticCollection.SortAndDeduplicate(globals.SelectMany(d => d)));
    }

    private static int Claim(int[] cursors, List<int>[] queues, int self)
    {
        int index = self;
        while (true)
        {
            var queue = queues[index];
            int position = Volatile.Read(ref cursors[index]);
            if (position < queue.Count)
            {
                if (Interlocked.CompareExchange(ref cursors[index], position + 1, position) == position)
                    return queue[position];
                continue;
            }
            int best = -1, bestRemaining = 0;
            for (int victim = 0; victim < queues.Length; victim++)
            {
                if (victim == self)
                    continue;
                int remaining = queues[victim].Count - Volatile.Read(ref cursors[victim]);
                if (remaining > bestRemaining)
                {
                    bestRemaining = remaining;
                    best = victim;
                }
            }
            if (best < 0)
                return -1;
            index = best;
        }
    }

    internal sealed class Lease(Checker checker, SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? gate = gate;
        internal Checker Checker => gate is null ? throw new ObjectDisposedException(nameof(Lease)) : checker;

        public void Dispose() => Interlocked.Exchange(ref gate, null)?.Release();
    }
}
