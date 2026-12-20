using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Emission;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Programs;

public sealed partial class CompilerProgram
{
    public ValueTask<EmitResult> EmitAsync(EmitOptions? emitOptions = null, CancellationToken cancellation = default)
        => EmitCoreAsync(emitOptions, null, cancellation);

    internal ValueTask<EmitResult> EmitWithCheckerAsync(EmitOptions emitOptions, Checker checker, CancellationToken cancellation)
        => EmitCoreAsync(emitOptions, checker, cancellation);

    /// <summary>Transforms the target files on the caller's checker and queues print/write jobs on
    /// the supplied worker scheduler; results are collected from <paramref name="deferred"/>.</summary>
    internal ValueTask<EmitResult> EmitWithCheckerDeferredAsync(EmitOptions emitOptions, Checker checker, DeferredEmitResult deferred, CancellationToken cancellation)
        => EmitCoreAsync(emitOptions with { DeferredResult = deferred }, checker, cancellation, deferred);

    private async ValueTask<EmitResult> EmitCoreAsync(EmitOptions? emitOptions, Checker? externalChecker, CancellationToken cancellation, DeferredEmitResult? deferred = null)
    {
        cancellation.ThrowIfCancellationRequested();
        emitOptions ??= new();
        var targets = emitOptions.SourceFiles ?? SourceFiles.Select(file => file.Syntax).ToArray();
        foreach (var source in targets)
            if (!ReferenceEquals(GetFile(source.FileName)?.Syntax, source))
                throw new ArgumentException("Source file belongs to another program", nameof(emitOptions));
        var options = Configuration.Options;
        bool signature = emitOptions.Only == EmitOnly.BuilderSignature;
        if (!emitOptions.Force && !signature && options.NoEmit == true)
            return new(emitOptions.SourceFiles is not null, [], [], []);
        using var captured = CompilationCapture.Current?.Begin("emit"u8, "emit"u8);
        var checker = externalChecker ?? await CreateCheckerAsync(cancellation);
        if (!emitOptions.Force && !signature && options.NoEmitOnError == true)
        {
            var errors = await DiagnosticsBeforeEmitAsync(checker, targets, externalChecker is null, cancellation);
            if (errors.Count != 0) return new(true, errors, [], []);
        }
        bool forceDeclarations = signature || emitOptions.Force && emitOptions.Only == EmitOnly.Declarations;
        bool forceJavaScript = emitOptions.Force && emitOptions.Only == EmitOnly.JavaScript;
        bool skipped = false;
        List<Diagnostic> diagnostics = [];
        List<Utf8String> emitted = [];
        List<SourceMapEmitResult> maps = [];
        foreach (var source in targets)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!SourceFileMayBeEmitted(source, forceDeclarations, forceJavaScript)) continue;
            var paths = GetOutputPaths(source, forceDeclarations, forceJavaScript, emitOptions.Force && emitOptions.Only == EmitOnly.Declarations);
            var emitter = new FileEmitter(this, checker, source, emitOptions, cancellation);
            if (deferred is not null)
            {
                await emitter.EmitAsync(paths);
                continue;
            }
            var result = await emitter.EmitAsync(paths);
            skipped |= result.EmitSkipped;
            diagnostics.AddRange(result.Diagnostics);
            emitted.AddRange(result.EmittedFiles);
            maps.AddRange(result.SourceMaps);
        }
        return new(skipped, diagnostics.ToArray(), emitted.ToArray(), maps.ToArray());
    }

    public ValueTask<IReadOnlyList<Diagnostic>> GetDeclarationDiagnosticsAsync(SourceFileNode? source = null,
        CancellationToken cancellation = default)
        => GetDeclarationDiagnosticsCoreAsync(source, null, cancellation);

    internal ValueTask<IReadOnlyList<Diagnostic>> GetDeclarationDiagnosticsWithCheckerAsync(SourceFileNode source,
        Checker checker, CancellationToken cancellation)
        => GetDeclarationDiagnosticsCoreAsync(source, checker, cancellation);

    private async ValueTask<IReadOnlyList<Diagnostic>> GetDeclarationDiagnosticsCoreAsync(SourceFileNode? source,
        Checker? externalChecker, CancellationToken cancellation)
    {
        if (source is not null && !ReferenceEquals(GetFile(source.FileName)?.Syntax, source))
            throw new ArgumentException("Source file belongs to another program", nameof(source));
        var checker = externalChecker ?? await CreateCheckerAsync(cancellation);
        List<Diagnostic> diagnostics = [];
        foreach (var file in source is null ? SourceFiles.Select(file => file.Syntax) : [source])
        {
            cancellation.ThrowIfCancellationRequested();
            if (!SourceFileMayBeEmitted(file) || file.ScriptKind == ScriptKind.JSON) continue;
            var transform = new DeclarationTransformer(NewEmitContext(), checker, Configuration.Options, cancellation);
            await transform.VisitAsync(file);
            diagnostics.AddRange(transform.Diagnostics);
        }
        return DiagnosticCollection.SortAndDeduplicate(diagnostics);
    }

    private async ValueTask<IReadOnlyList<Diagnostic>> DiagnosticsBeforeEmitAsync(Checker checker,
        IReadOnlyList<SourceFileNode> targets, bool includeGlobalDiagnostics, CancellationToken cancellation)
    {
        List<Diagnostic> result = [.. Configuration.Diagnostics];
        foreach (var source in targets)
            result.AddRange(DiagnosticCollection.SortAndDeduplicate(source.ParseDiagnostics.Concat(source.JSDiagnostics)
                .Select(diagnostic => diagnostic with { FileName = source.FileName })));
        if (result.Count != Configuration.Diagnostics.Length) return result.ToArray();
        result.AddRange(Diagnostics.Where(diagnostic => !Configuration.Diagnostics.Contains(diagnostic, DiagnosticEqualityComparer.Instance)));
        if (Configuration.Options.ListFilesOnly == true) return result.ToArray();
        if (includeGlobalDiagnostics) result.AddRange(DiagnosticCollection.SortAndDeduplicate(checker.DetailedDiagnosticsForFile(null)));
        if (result.Count != Configuration.Diagnostics.Length) return result.ToArray();
        foreach (var source in targets)
            if (!checker.SkipProgramFile(source)) await checker.CheckSourceFileAsync(source, cancellation);
        foreach (var source in targets) result.AddRange(DiagnosticCollection.SortAndDeduplicate(checker.DetailedDiagnosticsForProgramFile(source)));
        if (includeGlobalDiagnostics) result.AddRange(DiagnosticCollection.SortAndDeduplicate(checker.DetailedDiagnosticsForFile(null)));
        if (result.Count == Configuration.Diagnostics.Length && (Configuration.Options.Declaration == true || Configuration.Options.Composite == true))
            foreach (var source in targets)
            {
                if (!SourceFileMayBeEmitted(source) || source.ScriptKind == ScriptKind.JSON) continue;
                var transform = new DeclarationTransformer(NewEmitContext(), checker, Configuration.Options, cancellation);
                await transform.VisitAsync(source);
                result.AddRange(DiagnosticCollection.SortAndDeduplicate(transform.Diagnostics));
            }
        return result.ToArray();
    }

    internal EmitContext NewEmitContext() => new() { Program = this };

    private sealed partial class FileEmitter(CompilerProgram program, Checker checker, SourceFileNode source,
        EmitOptions emitOptions, CancellationToken cancellation)
    {
        private readonly CompilerOptions options = program.Configuration.Options;
        private readonly List<Diagnostic> diagnostics = [];
        private readonly List<Utf8String> emitted = [];
        private readonly List<SourceMapEmitResult> maps = [];
        private bool skipped;
        // Same-binary A/B switch for the printer work stack. The default sizes the stack from the
        // statement count so 512-file projects stop reserving ~33 MB of unused parts;
        // TSHARP_PRINT_CAPACITY=large restores the historical 1024-part margin.
        private static readonly int PendingCapacityMargin =
            Environment.GetEnvironmentVariable("TSHARP_PRINT_CAPACITY") == "large" ? 1024 : 64;
        private Utf8String NewLine => options.NewLine == NewLineKind.CRLF ? "\r\n"u8 : "\n"u8;

        /// <summary>Statement count from which overlapping the two transforms pays for the thread hand-off.</summary>
        private const int ParallelTransformMinStatements = 512;

        internal async ValueTask<EmitResult> EmitAsync(EmitOutputPaths paths)
        {
            long emitFileStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            // The JavaScript and declaration outputs of one file are independent: separate trees,
            // separate EmitContexts and separate printers. Measured on the huge-file fixture they
            // cost 0.347 s and 0.289 s of emit and simply add up to 0.651 s. The one thing they do
            // share is the checker, so instead of running both passes at once we overlap the part
            // that never touches it: the JavaScript print runs while the declaration transform
            // borrows the checker, and the declaration print follows once the checker is free.
            // When the JavaScript transform itself never calls the checker, the declaration
            // transform starts first and overlaps that transform too.
            Task? javascriptPrint = null;
            Task<DeclarationPass>? declaration = null;
            bool deferredMode = emitOptions.DeferredResult is not null && emitOptions.PrintScheduler is not null;
            Task<EmitResult>? pendingPrint = null;
            try
            {
                bool wantJavaScript = emitOptions.Only is EmitOnly.All or EmitOnly.JavaScript && paths.JavaScript.Length != 0;
                bool wantDeclaration = emitOptions.Only != EmitOnly.JavaScript && paths.Declaration.Length != 0;
                // The signature pass already transformed and printed this file's declarations. A
                // declaration map needs its own print, and a forced emit bypasses the incremental
                // bookkeeping, so both keep the full path.
                bool cachedDeclaration = emitOptions.CachedDeclaration is not null && !emitOptions.Force
                    && options.DeclarationMap != true;
                bool javascriptBlocked = wantJavaScript && !emitOptions.Force
                    && (options.NoEmit == true || program.IsEmitBlocked(paths.JavaScript));
                SourceFeatures.Flags? scriptFeatures = null;
                // Starting the second transform on a worker costs a thread hand-off and, for small
                // files, buys nothing: the two transforms together finish faster than the hand-off.
                if (wantJavaScript && !javascriptBlocked && wantDeclaration && !cachedDeclaration && emitOptions.PipelineDeclarationTransform
                    && !emitOptions.Force && source.Statements is { Count: >= ParallelTransformMinStatements }
                    && ScriptTransformer.IsCheckerFree(source, options, scriptFeatures ??= SourceFeatures.Scan(source)))
                {
                    // Prime the program's per-file caches on this thread before either transform reads
                    // them concurrently.
                    program.EmitModuleFormat(source);
                    declaration = Task.Run(() => DeclarationPassAsync(paths), cancellation);
                }
                if (wantJavaScript)
                {
                    if (javascriptBlocked) skipped = true;
                    else
                    {
                        var context = program.NewEmitContext();
                        SourceFileNode tree;
                        using (CompilationCapture.Measure("transform"u8))
                            tree = await ScriptTransformer.TransformAsync(source, context, program, checker, cancellation, scriptFeatures);
                        var printer = new SyntaxPrinter(new()
                        {
                            RemoveComments = options.RemoveComments == true, NewLine = NewLine,
                            NoEmitHelpers = options.NoEmitHelpers == true, TargetYear = options.EmitTargetYear,
                            InlineSources = options.InlineSources == true
                        }, context, 3 * (tree.Statements?.Count ?? 0) + PendingCapacityMargin);
                        if (deferredMode)
                        {
                            var snapshot = DiagnosticCollection.SortAndDeduplicate(diagnostics);
                            var jsTree = tree;
                            var jsPrinter = printer;
                            pendingPrint = SchedulePrint(emitOptions.DeferredResult!, () =>
                                PrintJobAsync(jsTree, jsPrinter, paths.JavaScript, paths.SourceMap, options.SourceMap == true, options.InlineSourceMap == true, snapshot), null);
                        }
                        else if (emitOptions.PipelineDeclarationTransform && emitOptions.Only == EmitOnly.All && paths.Declaration.Length != 0)
                            // Off the calling thread: PrintAsync prints synchronously before its first
                            // await, so without Task.Run the JavaScript print would finish before the
                            // declaration transform ever started and nothing would overlap.
                            javascriptPrint = Task.Run(() => PrintJavaScriptAsync(tree, printer, paths), cancellation);
                        else
                            using (CompilationCapture.Measure("print"u8))
                                await PrintAsync(tree, printer, paths.JavaScript, paths.SourceMap, options.SourceMap == true, options.InlineSourceMap == true);
                    }
                }
                if (wantDeclaration)
                {
                    if (cachedDeclaration)
                    {
                        // Same skip decision DeclarationPassAsync makes for the transform's diagnostics.
                        var cached = emitOptions.CachedDeclaration!;
                        bool cachedSkip = options.NoEmit == true || program.IsEmitBlocked(paths.Declaration) || cached.Diagnostics.Count != 0;
                        if (cachedSkip) skipped = true;
                        // Deferred until the JavaScript print has finished so neither pass mutates the
                        // shared diagnostic list while the other reads it.
                        if (javascriptPrint is not null) await javascriptPrint.ConfigureAwait(false);
                        diagnostics.AddRange(cached.Diagnostics);
                        if (!cachedSkip)
                        {
                            if (deferredMode)
                            {
                                var snapshot = DiagnosticCollection.SortAndDeduplicate(diagnostics);
                                var data = new EmitWriteFileData(source, -1, snapshot);
                                var declarationPath = paths.Declaration;
                                var cachedText = cached.Text;
                                pendingPrint = SchedulePrint(emitOptions.DeferredResult!, () => WriteDeferredJobAsync(declarationPath, cachedText, data), pendingPrint);
                            }
                            else
                            {
                                using (CompilationCapture.Measure("print"u8))
                                    await WriteAsync(paths.Declaration, cached.Text,
                                        new(source, -1, DiagnosticCollection.SortAndDeduplicate(diagnostics)), paths.Declaration);
                            }
                        }
                    }
                    else
                    {
                        var pass = declaration is null
                            ? await DeclarationPassAsync(paths).ConfigureAwait(false)
                            : await declaration.ConfigureAwait(false);
                        var tree = pass.Tree;
                        bool signature = pass.Signature;
                        bool skipDeclaration = pass.Skip;
                        if (skipDeclaration) skipped = true;
                        // Deferred until the JavaScript print has finished so neither pass mutates the
                        // shared diagnostic list while the other reads it.
                        if (javascriptPrint is not null) await javascriptPrint.ConfigureAwait(false);
                        diagnostics.AddRange(pass.Diagnostics);
                        if (!skipDeclaration)
                        {
                            var mapping = program.GetFile(source.FileName)?.Mapping;
                            var originalName = program.IncludeReasons.GetValueOrDefault(source.FileName)?
                                .FirstOrDefault(reason => reason.Kind == FileIncludeKind.MapperSupplemental)?.ContainingFile ?? source.FileName;
                            var printer = new SyntaxPrinter(new()
                            {
                                RemoveComments = options.RemoveComments == true, NewLine = NewLine, NoEmitHelpers = true,
                                TargetYear = options.EmitTargetYear, OnlyPrintJSDocStyle = true, OmitBraceSourceMapPositions = true,
                                MapSourcePosition = mapping is null ? null : (file, position) => file.FileName != source.FileName
                                    ? new(file.FileName, file.Source, position) : mapping.Map.TryMapExactPosition(position, out int original)
                                        ? new(originalName, mapping.Original, original) : null
                            }, pass.Context, 3 * (tree.Statements?.Count ?? 0) + PendingCapacityMargin);
                            if (deferredMode)
                            {
                                var snapshot = DiagnosticCollection.SortAndDeduplicate(diagnostics);
                                var declTree = tree;
                                var declPrinter = printer;
                                var declarationPath = paths.Declaration;
                                var declarationMap = paths.DeclarationMap;
                                bool declarationMapRequested = !signature && options.DeclarationMap == true;
                                pendingPrint = SchedulePrint(emitOptions.DeferredResult!, () =>
                                    PrintJobAsync(declTree, declPrinter, declarationPath, declarationMap, declarationMapRequested, false, snapshot), pendingPrint);
                            }
                            else
                            {
                                using (CompilationCapture.Measure("print"u8))
                                    await PrintAsync(tree, printer, paths.Declaration, paths.DeclarationMap, !signature && options.DeclarationMap == true, false);
                            }
                        }
                    }
                }
                if (javascriptPrint is not null) await javascriptPrint.ConfigureAwait(false);
            }
            finally
            {
                if (javascriptPrint is not null && !javascriptPrint.IsCompleted)
                    await javascriptPrint.ConfigureAwait(false);
                CompilationCapture.Current?.RecordEmitDuration(
                    paths.JavaScript.Length != 0 ? paths.JavaScript : paths.Declaration,
                    System.Diagnostics.Stopwatch.GetTimestamp() - emitFileStarted);
            }
            if (deferredMode)
            {
                if (skipped) emitOptions.DeferredResult!.MarkSkipped();
                emitOptions.DeferredResult!.AddDiagnostics(diagnostics);
                return new EmitResult(skipped, [], [], []);
            }
            return new(skipped, DiagnosticCollection.SortAndDeduplicate(diagnostics), emitted.ToArray(), maps.ToArray());
        }

        private Task<EmitResult> SchedulePrint(DeferredEmitResult deferred, Func<ValueTask<EmitResult>> work, Task<EmitResult>? previous)
        {
            Task<EmitResult> task = emitOptions.PrintScheduler!.Schedule(async () =>
            {
                using (CompilationCapture.Measure("print"u8))
                    return await work().ConfigureAwait(false);
            }, previous, cancellation);
            deferred.Add(task);
            return task;
        }

        private async ValueTask<EmitResult> WriteDeferredJobAsync(Utf8String path, Utf8String text, EmitWriteFileData data)
        {
            List<Diagnostic> jobDiagnostics = [];
            List<Utf8String> jobEmitted = [];
            await WriteCoreAsync(path, text, data, path, jobDiagnostics, jobEmitted).ConfigureAwait(false);
            return new EmitResult(false, jobDiagnostics, jobEmitted, []);
        }

        private sealed record DeclarationPass(SourceFileNode Tree, EmitContext Context, IReadOnlyList<Diagnostic> Diagnostics,
            bool Skip, bool Signature);

        private async Task<DeclarationPass> DeclarationPassAsync(EmitOutputPaths paths)
        {
            var context = program.NewEmitContext();
            var transform = new DeclarationTransformer(context, checker, options, cancellation, paths.Declaration);
            SourceFileNode tree;
            using (CompilationCapture.Measure("transform"u8))
                tree = (SourceFileNode)(await transform.VisitAsync(source))!;
            AddSupplementalReferences(tree, paths.Declaration);
            bool signature = emitOptions.Only == EmitOnly.BuilderSignature;
            bool declarationDiagnostics = transform.Diagnostics.Count != 0;
            bool skip = !emitOptions.Force && !signature
                && (options.NoEmit == true || program.IsEmitBlocked(paths.Declaration) || declarationDiagnostics);
            return new(tree, context, transform.Diagnostics, skip, signature);
        }

        private async Task PrintJavaScriptAsync(SourceFileNode tree, SyntaxPrinter printer, EmitOutputPaths paths)
        {
            using (CompilationCapture.Measure("print"u8))
                await PrintAsync(tree, printer, paths.JavaScript, paths.SourceMap, options.SourceMap == true, options.InlineSourceMap == true);
        }

        private void AddSupplementalReferences(SourceFileNode tree, Utf8String declarationPath)
        {
            // Supplemental mapper outputs only exist for content-mapper configurations; the
            // ordinary compiler path previously scanned every program file for every emitted file.
            if (program.Configuration.ContentMappers.Length == 0)
                return;
            bool force = emitOptions.Only == EmitOnly.BuilderSignature || emitOptions.Force && emitOptions.Only == EmitOnly.Declarations;
            List<FileReference>? references = null;
            foreach (var file in program.SourceFiles)
            {
                if (program.IncludeReasons.GetValueOrDefault(file.Syntax.FileName)?.Any(reason =>
                    reason.Kind == FileIncludeKind.MapperSupplemental && reason.ContainingFile == source.FileName) != true
                    || !program.SourceFileMayBeEmitted(file.Syntax, force)) continue;
                var path = program.GetOutputPaths(file.Syntax, force).Declaration;
                if (path.Length == 0) continue;
                references ??= [.. tree.ReferencedFiles];
                var relative = CompilerPath.Relative(
                    CompilerPath.DirectoryName(CompilerPath.Resolve(program.CurrentDirectory, declarationPath)),
                    CompilerPath.Resolve(program.CurrentDirectory, path), program.UseCaseSensitiveFileNames);
                if (!relative.StartsWith((byte)'.') && !CompilerPath.IsAbsolute(relative)) relative = "./"u8 + relative;
                references.Add(new(relative, -1, -1));
            }
            if (references is not null) tree.ReferencedFiles = references;
        }
    }
}
