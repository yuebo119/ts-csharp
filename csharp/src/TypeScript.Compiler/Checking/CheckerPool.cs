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

    private CheckerPool(CompilerProgram program, Checker[] checkers, int[] assignments, bool reverseOrder, bool typesFirst)
    {
        this.program = program;
        this.checkers = checkers;
        this.reverseOrder = reverseOrder;
        this.typesFirst = typesFirst;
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
        CancellationToken cancellation = default, bool reverseOrder = false, bool typesFirst = false)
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
        return new(program, checkers, assignments, reverseOrder, typesFirst);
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
                    // Go harness checkorder=typesfirst: before checking files in program order,
                    // query every node of every file in reverse order so checker caches are
                    // populated in that order.
                    var ordered = filesByChecker[index].AsEnumerable();
                    if (reverseOrder) ordered = ordered.Reverse();
                    foreach (int i in ordered)
                    {
                        var file = program.SourceFiles[i].Syntax;
                        if (selected is not null && !selected.Contains(file) || checker.SkipProgramFile(file))
                            continue;
                        foreach (var node in file.DescendantsAndSelf())
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if ((node.Flags & NodeFlags.Reparsed) != 0)
                                continue;
                            if (node is TypeScript.Compiler.Ast.IdentifierNode or CallExpressionNode or NewExpressionNode
                                or PropertyAccessExpressionNode or ElementAccessExpressionNode or BinaryExpressionNode)
                            {
                                await checker.GetTypeAtLocationAsync(node, cancellation).ConfigureAwait(false);
                                if (node is TypeScript.Compiler.Ast.IdentifierNode)
                                {
                                    var symbol = await checker.GetSymbolAtLocationAsync(node, cancellation).ConfigureAwait(false);
                                    if (symbol is not null)
                                        await checker.GetTypeOfSymbolAtLocationAsync(symbol, node, cancellation).ConfigureAwait(false);
                                }
                                else
                                    await checker.GetSymbolAtLocationAsync(node, cancellation).ConfigureAwait(false);
                            }
                            if (node is CallExpressionNode or NewExpressionNode)
                                await checker.GetResolvedSignatureAsync(node, cancellation).ConfigureAwait(false);
                        }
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

    internal sealed class Lease(Checker checker, SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? gate = gate;
        internal Checker Checker => gate is null ? throw new ObjectDisposedException(nameof(Lease)) : checker;

        public void Dispose() => Interlocked.Exchange(ref gate, null)?.Release();
    }
}
