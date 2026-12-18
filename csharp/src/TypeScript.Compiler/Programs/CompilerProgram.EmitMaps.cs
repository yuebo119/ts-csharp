using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Emission;
using TypeScript.Compiler.Hosts;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Programs;

public sealed partial class CompilerProgram
{
    private sealed partial class FileEmitter
    {
        /// <summary>
        /// Upper bound on print segments per file. Defaults to an eighth of the machine (capped at 8,
        /// the printer's own limit): the emit pipeline already overlaps the two passes, and more
        /// concurrent printers only add GC contention. TSHARP_EMIT_SEGMENTS overrides it for
        /// measurement (0 disables segmented printing, N sets the cap).
        /// </summary>
        private static readonly int EmitSegments = ConfiguredSegments();

        private static int ConfiguredSegments()
        {
            string? configured = Environment.GetEnvironmentVariable("TSHARP_EMIT_SEGMENTS");
            if (string.IsNullOrEmpty(configured))
                return Math.Clamp(Environment.ProcessorCount / 8, 2, 8);
            if (!int.TryParse(configured, out int value) || value < 0) return 2;
            return value == 0 ? 1 : Math.Min(value, 64);
        }

        private ValueTask PrintAsync(SourceFileNode tree, SyntaxPrinter printer, Utf8String outputPath, Utf8String mapPath, bool sourceMap, bool inline)
            => PrintCoreAsync(tree, printer, outputPath, mapPath, sourceMap, inline, null, diagnostics, emitted, maps);

        private async ValueTask<EmitResult> PrintJobAsync(SourceFileNode tree, SyntaxPrinter printer, Utf8String outputPath, Utf8String mapPath,
            bool sourceMap, bool inline, IReadOnlyList<Diagnostic> diagnosticsSnapshot)
        {
            List<Diagnostic> jobDiagnostics = [];
            List<Utf8String> jobEmitted = [];
            List<SourceMapEmitResult> jobMaps = [];
            await PrintCoreAsync(tree, printer, outputPath, mapPath, sourceMap, inline, diagnosticsSnapshot, jobDiagnostics, jobEmitted, jobMaps)
                .ConfigureAwait(false);
            return new EmitResult(false, jobDiagnostics, jobEmitted, jobMaps);
        }

        private async ValueTask PrintCoreAsync(SourceFileNode tree, SyntaxPrinter printer, Utf8String outputPath, Utf8String mapPath, bool sourceMap, bool inline,
            IReadOnlyList<Diagnostic>? diagnosticsSnapshot, List<Diagnostic> targetDiagnostics, List<Utf8String> targetEmitted, List<SourceMapEmitResult> targetMaps)
        {
            SourceMapGenerator? generator = (sourceMap || inline) && source.ScriptKind != ScriptKind.JSON
                ? new(CompilerPath.BaseName(outputPath), options.SourceRoot is { Length: > 0 } root
                    ? CompilerPath.EnsureTrailingSeparator(CompilerPath.NormalizeSlashes(root)) : Utf8String.Empty,
                    MapDirectory(outputPath), program.UseCaseSensitiveFileNames, program.CurrentDirectory) : null;
            // The output text of a file tracks its input size closely, so seeding the writer with
            // the source length removes the doubling chain of orphaned growth buffers (measured
            // 16.9 MB own-allocation on the huge-file fixture, the largest emit-side frame).
            var writer = new EmitTextWriter(NewLine, capacity: Math.Max(1024, source.Source.Length));
            // A single large file has no file-level parallelism to fall back on, so its statements
            // are printed as independent ranges instead. Everything the split cannot preserve
            // (source maps, comments, helpers, generated names) makes the printer decline.
            if (!printer.TryWriteSegmented(tree, writer, generator, EmitSegments, cancellation))
                printer.Write(tree, tree, writer, generator, cancellation);
            int mapPosition = -1;
            if (generator is not null)
            {
                targetMaps.Add(new(outputPath, generator.Sources.ToArray(), generator.ToSourceMap()));
                var url = inline ? generator.ToSourceMap().ToDataUrl() : SourceMappingUrl(outputPath, mapPath);
                if (url.Length != 0)
                {
                    if (!writer.AtLineStart) writer.RawWrite(NewLine);
                    mapPosition = writer.Position;
                    writer.WriteComment("//# sourceMappingURL="u8);
                    writer.WriteComment(url);
                }
                if (mapPath.Length != 0) await WriteCoreAsync(mapPath, generator.ToSourceMap().ToJson(), new(source, 0), outputPath, targetDiagnostics, targetEmitted).ConfigureAwait(false);
            }
            else writer.WriteLine();
            // Nothing is appended to the writer after this point, so the buffer transfers instead
            // of copying the whole file content.
            var text = writer.DetachText();
            if (options.EmitBOM == true) text = "\uFEFF"u8 + text;
            await WriteCoreAsync(outputPath, text,
                new(source, mapPosition, diagnosticsSnapshot ?? DiagnosticCollection.SortAndDeduplicate(targetDiagnostics)),
                outputPath, targetDiagnostics, targetEmitted).ConfigureAwait(false);
        }

        private ValueTask WriteAsync(Utf8String path, Utf8String text, EmitWriteFileData data, Utf8String diagnosticPath)
            => WriteCoreAsync(path, text, data, diagnosticPath, diagnostics, emitted);

        private async ValueTask WriteCoreAsync(Utf8String path, Utf8String text, EmitWriteFileData data, Utf8String diagnosticPath,
            List<Diagnostic> targetDiagnostics, List<Utf8String> targetEmitted)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                if (emitOptions.WriteFile is { } write) await write(path, text, data, cancellation);
                else program.fileSystem.WriteFile(path, text.Span);
                if (!data.SkippedDeclarationWrite) targetEmitted.Add(path);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                targetDiagnostics.Add(new(Messages.Could_not_write_file_0_Colon_1, -1, 0, [diagnosticPath, Utf8String.FromString(error.Message)]));
            }
        }

        private Utf8String MapDirectory(Utf8String path)
        {
            if (options.SourceRoot is { Length: > 0 }) return program.CommonSourceDirectory;
            if (options.MapRoot is not { Length: > 0 } mapRoot) return CompilerPath.DirectoryName(CompilerPath.Normalize(path));
            var directory = CompilerPath.DirectoryName(program.SourceInOutputDirectory(source.FileName, CompilerPath.NormalizeSlashes(mapRoot)));
            return CompilerPath.IsAbsolute(directory) ? directory : CompilerPath.Combine(program.CommonSourceDirectory, directory);
        }

        private Utf8String SourceMappingUrl(Utf8String path, Utf8String mapPath)
        {
            var name = CompilerPath.BaseName(mapPath);
            if (options.MapRoot is { Length: > 0 } root)
            {
                var directory = CompilerPath.DirectoryName(program.SourceInOutputDirectory(source.FileName, CompilerPath.NormalizeSlashes(root)));
                if (CompilerPath.IsAbsolute(directory)) return EncodeUri(CompilerPath.Combine(directory, name));
                var map = CompilerPath.Combine(program.CommonSourceDirectory, directory, name);
                var relative = CompilerPath.Relative(CompilerPath.DirectoryName(CompilerPath.Resolve(program.CurrentDirectory, path)),
                    CompilerPath.Resolve(program.CurrentDirectory, map), program.UseCaseSensitiveFileNames);
                if (CompilerPath.IsAbsolute(relative) && !CompilerPath.IsUrl(relative))
                    relative = (relative.StartsWith((byte)'/') ? "file://"u8 : "file:///"u8) + relative;
                return EncodeUri(relative);
            }
            return EncodeUri(name);
        }

        private static Utf8String EncodeUri(Utf8String value)
        {
            var result = new Utf8StringBuilder();
            foreach (byte item in value.Span)
                if (item is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
                    || ";,/?:@&=+$-_.!~*'()#"u8.Contains(item)) result.Append(item);
                else
                {
                    result.Append((byte)'%');
                    result.Append("0123456789ABCDEF"u8[item >> 4]);
                    result.Append("0123456789ABCDEF"u8[item & 15]);
                }
            return result.ToUtf8String();
        }
    }
}
