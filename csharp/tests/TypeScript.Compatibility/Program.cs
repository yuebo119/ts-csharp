using System.Text;
using TypeScript.Compiler.Text;

namespace TypeScript.Compatibility;

internal static class Program
{
    public static int Main(string[] commandLine)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        Utf8String[] args = commandLine.Select(Utf8String.FromString).ToArray();
        try
        {
            if (args is [var tracing] && tracing == "--tracing-safety"u8)
            {
                Console.WriteLine($"Tracing safety: {TracingTests.SafetyAsync().GetAwaiter().GetResult()} assertions"); return 0;
            }
            if (args is [var lspWatchLines] && lspWatchLines == "--lsp-watch-lines"u8) { LspWatchTests.Lines(); return 0; }
            if (args is [var lspWatch] && lspWatch == "--lsp-watch-safety"u8)
            {
                Console.WriteLine($"LSP watch safety: {LspWatchTests.SafetyAsync().GetAwaiter().GetResult()} assertions"); return 0;
            }
            if (args is [var lspNativeWatch, var watchDirectory] && lspNativeWatch == "--lsp-native-watch-safety"u8)
            {
                Console.WriteLine($"LSP native watch safety: {LspWatchTests.NativeAsync(watchDirectory.ToString()).GetAwaiter().GetResult()} assertions"); return 0;
            }
            if (args is [var specifierRegex] && specifierRegex == "--specifier-regex-lines"u8)
            {
                SpecifierRegexTests.Lines();
                return 0;
            }
            if (args is [var autoImportIndex] && autoImportIndex == "--autoimport-index-lines"u8)
            {
                AutoImportIndexTests.Lines();
                return 0;
            }
            if (args is [var importSort] && importSort == "--import-sort-normalization"u8)
            {
                Console.WriteLine(ImportSortTests.NormalizationDigest());
                return 0;
            }
            if (args.Length == 1 && args[0] == "--formatting-safety"u8)
            {
                Console.WriteLine($"Formatting safety: {FormattingTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--formatting-lines"u8)
            {
                FormattingTests.FormattingLinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--insertion-lines"u8)
            {
                FormattingTests.InsertionLinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--indentation-lines"u8)
            {
                FormattingTests.IndentationLinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args is [var developerSafety, var developerProfileDirectory] && developerSafety == "--developer-safety"u8)
            {
                Console.WriteLine($"Developer services safety: {DeveloperTests.SafetyAsync(developerProfileDirectory).GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args is [var telemetrySafety] && telemetrySafety == "--telemetry-safety"u8)
            {
                Console.WriteLine($"Telemetry safety: {TelemetryTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args is [var lspSafety] && lspSafety == "--lsp-safety"u8)
            {
                Console.WriteLine($"LSP safety: {LspTests.SafetyAsync().GetAwaiter().GetResult() + LspApiTests.SafetyAsync().GetAwaiter().GetResult() + LspSemanticTests.SafetyAsync().GetAwaiter().GetResult() + LspFormattingTests.SafetyAsync().GetAwaiter().GetResult() + CodeLensTests.LspSafetyAsync().GetAwaiter().GetResult() + InlayHintTests.LspSafetyAsync().GetAwaiter().GetResult() + DocumentDiagnosticTests.LspSafetyAsync().GetAwaiter().GetResult() + DocumentDiagnosticTests.PushSafetyAsync().GetAwaiter().GetResult() + DocumentDiagnosticTests.RefreshSafetyAsync().GetAwaiter().GetResult() + CompletionTests.LspSafetyAsync().GetAwaiter().GetResult() + CodeActionTests.LspSafetyAsync().GetAwaiter().GetResult() + LspProjectTests.SafetyAsync().GetAwaiter().GetResult() + ProgressTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args is [var lspProtocol] && lspProtocol == "--lsp-protocol-lines"u8)
            {
                LspProtocolTests.Lines();
                return 0;
            }
            if (args is [var lspMode, var lspFiles] && lspMode == "--lsp-test-server"u8)
            {
                LspTests.ServerAsync(lspFiles).GetAwaiter().GetResult();
                return 0;
            }
            if (args is [var projectLspMode, var projectLspFiles] && projectLspMode == "--lsp-project-test-server"u8)
            {
                LspProjectTests.ServerAsync(projectLspFiles).GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--syntax-services-lines"u8)
            {
                SyntaxServiceTests.LinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--syntax-services-safety"u8)
            {
                Console.WriteLine($"Syntax service safety: {SyntaxServiceTests.SafetyAsync().GetAwaiter().GetResult() + HoverTests.SafetyAsync().GetAwaiter().GetResult() + SignatureHelpTests.SafetyAsync().GetAwaiter().GetResult() + DefinitionTests.SafetyAsync().GetAwaiter().GetResult() + ReferenceTests.SafetyAsync().GetAwaiter().GetResult() + HighlightTests.SafetyAsync().GetAwaiter().GetResult() + RenameTests.SafetyAsync().GetAwaiter().GetResult() + CallHierarchyTests.SafetyAsync().GetAwaiter().GetResult() + CodeLensTests.SafetyAsync().GetAwaiter().GetResult() + InlayHintTests.SafetyAsync().GetAwaiter().GetResult() + AutoInsertionTests.SafetyAsync().GetAwaiter().GetResult() + DocumentDiagnosticTests.SafetyAsync().GetAwaiter().GetResult() + CompletionTests.SafetyAsync().GetAwaiter().GetResult() + CodeActionTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--navigation-lines"u8)
            {
                NavigationTests.LinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--rpc-safety"u8)
            {
                Console.WriteLine($"RPC safety: {RpcTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--hostile-input-safety"u8)
            {
                Console.WriteLine($"Hostile input safety: {HostileInputTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--api-session-lines"u8)
            {
                ApiSessionTests.LinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--request-filesystem-safety"u8)
            {
                Console.WriteLine($"Request filesystem safety: {RequestFileSystemTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--request-filesystem-lines"u8)
            {
                RequestFileSystemTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ast-decode-lines"u8)
            {
                AstCodecTests.DecodeLinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ast-codec-safety"u8)
            {
                Console.WriteLine($"AST codec safety: {AstCodecTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ast-codec-lines"u8)
            {
                AstCodecTests.LinesAsync().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--npm-process-safety"u8)
            {
                Console.WriteLine($"Npm process safety: {NpmProcessTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--typings-safety"u8)
            {
                Console.WriteLine($"Typings safety: {TypingsTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--typings-lines"u8)
            {
                TypingsTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--project-lines"u8)
            {
                ProjectReplay.SnapshotLines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--overlay-lines"u8)
            {
                ProjectReplay.OverlayLines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--project-safety"u8)
            {
                Console.WriteLine($"Project safety: {ProjectTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--native-command-safety"u8)
            {
                Console.WriteLine($"Native command safety: {WatchTests.CommandSafetyAsync().GetAwaiter().GetResult()} assertions; {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--scripted-build-lines"u8)
            {
                ScriptedBuildTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--watch-lines"u8)
            {
                WatchTransitionTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--watch-safety"u8)
            {
                Console.WriteLine($"Watch safety: {WatchTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--native-watch-safety"u8)
            {
                Console.WriteLine($"Native watch safety: {WatchTests.NativeSafetyAsync().GetAwaiter().GetResult()} assertions; {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--build-lines"u8)
            {
                BuildTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--incremental-lines"u8)
            {
                IncrementalTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--incremental-safety"u8)
            {
                Console.WriteLine($"Incremental safety: {IncrementalTests.SafetyAsync().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--build-info-lines"u8)
            {
                BuildInfoTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--build-info-safety"u8)
            {
                Console.WriteLine($"Build info safety: {BuildInfoTests.Safety()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--transpile-lines"u8)
            {
                TranspileTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--transpile-safety"u8)
            {
                Console.WriteLine($"Transpile safety: {TranspileTests.Safety().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--program-emit-lines"u8)
            {
                ProgramEmissionTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--program-emit-safety"u8)
            {
                Console.WriteLine($"Program emission safety: {ProgramEmissionTests.Safety().GetAwaiter().GetResult()} assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--declaration-safety"u8)
            {
                Console.WriteLine($"Declaration emit: {DeclarationEmissionTests.Safety().GetAwaiter().GetResult()} assertions; depth 20000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--declaration-lines"u8)
            {
                DeclarationEmissionTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-workload-lines"u8)
            {
                CheckerWorkloadTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--printer-lines"u8)
            {
                EmissionTests.PrinterLines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--emit-foundations-lines"u8)
            {
                EmissionTests.FoundationLines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--emit-foundations-safety"u8)
            {
                Console.WriteLine($"Emit foundations: {EmissionTests.FoundationSafety().GetAwaiter().GetResult()} assertions; depth 20000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--module-specifiers-lines"u8)
            {
                ModuleSpecifierTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--module-specifiers-safety"u8)
            {
                Console.WriteLine($"{ModuleSpecifierTests.Safety()} module naming/path/extension/cancellation assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--module-program-specifiers-safety"u8)
            {
                Console.WriteLine(
                    $"Program module specifier safety: {ModuleSpecifierProgramTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--diagnostic-node-printer-safety"u8)
            {
                Console.WriteLine($"Diagnostic node printer safety: {DiagnosticNodePrinterTests.Safety()} assertions passed; depth 20000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--computed-symbols-safety"u8)
            {
                Console.WriteLine(
                    $"Computed symbol safety: {DiagnosticNodePrinterTests.ComputedSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--module-generation-safety"u8)
            {
                Console.WriteLine($"Module generation safety: {ModuleSpecifierGenerationTests.Safety()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--module-node-specifiers-safety"u8)
            {
                Console.WriteLine($"Node module specifier safety: {ModuleSpecifierTests.NodeModuleSafety()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--module-package-specifiers-safety"u8)
            {
                Console.WriteLine($"{ModuleSpecifierTests.PackageSafety()} package-map/output-path/cancellation assertions; depth 20000");
                return 0;
            }
            if (args is [_, var reusedBlobDirectory, var matchedText] && args[0] == "--checker-corpus-lines"u8 && matchedText == "--reuse-syntax"u8)
            {
                CheckerCorpusTests.Lines(reusedBlobDirectory, true);
                return 0;
            }
            if (args is [_, var blobDirectory] && args[0] == "--checker-corpus-lines"u8)
            {
                CheckerCorpusTests.Lines(blobDirectory);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-emit-syntax-safety"u8)
            {
                Console.WriteLine($"Emit syntax safety: {CheckerEmitSyntaxTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-node-builder-safety"u8)
            {
                Console.WriteLine(
                    $"Node builder tracking safety: {CheckerNodeBuilderTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-return-syntax-safety"u8)
            {
                Console.WriteLine(
                    $"Return recovery safety: {CheckerEmitSyntaxTests.ReturnSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-module-grammar-safety"u8)
            {
                Console.WriteLine(
                    $"Module grammar safety: {CheckerProgramTests.ModuleGrammarSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-program-relations-safety"u8)
            {
                Console.WriteLine(
                    $"Program relation safety: {CheckerProgramTests.ProgramRelationsSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-mapped-exports-safety"u8)
            {
                Console.WriteLine(
                    $"Mapped/export safety: {CheckerProgramTests.MappedExportSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-private-declarations-safety"u8)
            {
                Console.WriteLine(
                    $"Private/declaration safety: {CheckerProgramTests.PrivateDeclarationSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-diagnostic-values-safety"u8)
            {
                Console.WriteLine(
                    $"Diagnostic value safety: {CheckerProgramTests.DiagnosticValueSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-declaration-grammar-safety"u8)
            {
                Console.WriteLine(
                    $"Declaration grammar safety: {CheckerProgramTests.DeclarationGrammarSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-relation-context-safety"u8)
            {
                Console.WriteLine(
                    $"Relation context safety: {CheckerProgramTests.RelationContextSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-module-context-safety"u8)
            {
                Console.WriteLine(
                    $"Module context safety: {CheckerProgramTests.ModuleContextSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-declaration-block-safety"u8)
            {
                Console.WriteLine(
                    $"Declaration block safety: {CheckerProgramTests.DeclarationBlockSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-pool-safety"u8)
            {
                Console.WriteLine($"Checker pool safety: {CheckerPoolTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-pool-cancellation"u8)
            {
                Console.WriteLine(
                    $"Checker pool cancellation: {CheckerPoolTests.CancellationSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args is [_, var poolInput, var poolOutput] && args[0] == "--checker-pool-partitions"u8)
            {
                CheckerPoolTests.Partitions(poolInput, poolOutput);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-diagnostic-identity-safety"u8)
            {
                Console.WriteLine(
                    $"Diagnostic identity safety: {CheckerProgramTests.DiagnosticIdentitySafety().GetAwaiter().GetResult()} assertions passed; chain depth 20000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-recovery-safety"u8)
            {
                Console.WriteLine(
                    $"Syntax recovery safety: {CheckerEmitSyntaxTests.RecoverySafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-emit-links-safety"u8)
            {
                Console.WriteLine(
                    $"Emit linking safety: {CheckerEmitQueryTests.LinkedSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-emit-queries-safety"u8)
            {
                Console.WriteLine($"Emit query safety: {CheckerEmitQueryTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-signature-declarations-safety"u8)
            {
                Console.WriteLine(
                    $"Signature declaration safety: {CheckerTypeSyntaxTests.DeclarationSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-syntax-names-safety"u8)
            {
                Console.WriteLine(
                    $"Type syntax names safety: {CheckerTypeSyntaxTests.NamesSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-syntax-options-safety"u8)
            {
                Console.WriteLine(
                    $"Type syntax options safety: {CheckerTypeSyntaxTests.OptionsSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-symbol-type-arguments-safety"u8)
            {
                Console.WriteLine(
                    $"Symbol type arguments safety: {CheckerSymbolDisplayTests.TypeArgumentsSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-signature-syntax-safety"u8)
            {
                Console.WriteLine(
                    $"Signature syntax safety: {CheckerTypeSyntaxTests.SignatureSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-conditional-syntax-safety"u8)
            {
                Console.WriteLine(
                    $"Conditional/property syntax safety: {CheckerTypeSyntaxTests.ConditionalSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-type-syntax-safety"u8)
            {
                Console.WriteLine($"Type syntax core safety: {CheckerTypeSyntaxTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-type-renderer-safety"u8)
            {
                Console.WriteLine(
                    $"Diagnostic renderer safety: {CheckerTypeSyntaxTests.DiagnosticSafety().GetAwaiter().GetResult()} assertions passed; array depth 5000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-display-formats-safety"u8)
            {
                Console.WriteLine(
                    $"Display format safety: {CheckerDisplayTests.FormatSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-symbol-type-nodes-safety"u8)
            {
                Console.WriteLine(
                    $"Symbol type node safety: {CheckerSymbolTypeNodeTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-symbol-formats-safety"u8)
            {
                Console.WriteLine(
                    $"Symbol format mode safety: {CheckerSymbolDisplayTests.FormatSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-symbol-display-safety"u8)
            {
                Console.WriteLine(
                    $"Symbol display/accessibility safety: {CheckerSymbolDisplayTests.Safety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-access-safety"u8)
            {
                CheckerAccessTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-identifiers-safety"u8)
            {
                CheckerIdentifierTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-flow-safety"u8)
            {
                CheckerFlowTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-references-safety"u8)
            {
                CheckerReferenceTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-binary-safety"u8)
            {
                CheckerBinaryTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-expressions-safety"u8)
            {
                CheckerExpressionTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-inference-safety"u8)
            {
                CheckerInferenceTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-conditional-safety"u8)
            {
                CheckerConditionalTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-generic-relations-safety"u8)
            {
                CheckerGenericRelationTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-indexing-safety"u8)
            {
                CheckerIndexTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-assignability-safety"u8)
            {
                CheckerAssignabilityTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-relations-safety"u8)
            {
                CheckerRelationTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-relation-diagnostics-safety"u8)
            {
                Console.WriteLine(
                    $"Relation diagnostic safety: {CheckerRelationTests.DiagnosticSafety().GetAwaiter().GetResult()} assertions passed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-signatures-safety"u8)
            {
                CheckerSignatureTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-properties-safety"u8)
            {
                CheckerPropertyTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-values-safety"u8)
            {
                CheckerSymbolTypeTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-members-safety"u8)
            {
                CheckerMemberTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-type-nodes-safety"u8)
            {
                CheckerTypeNodeTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-alias-safety"u8)
            {
                CheckerAliasTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-query-safety"u8)
            {
                Console.WriteLine(
                    $"{CheckerQueryTests.Safety().GetAwaiter().GetResult()} type-location query ownership/cancellation assertions; depth 20000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-symbol-query-safety"u8)
            {
                Console.WriteLine(
                    $"{CheckerQueryTests.SymbolSafety().GetAwaiter().GetResult()} symbol-location query identity/ownership/cancellation assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-scope-query-safety"u8)
            {
                Console.WriteLine(
                    $"{CheckerQueryTests.ScopeSafety().GetAwaiter().GetResult()} scope/symbol-type query identity/cancellation assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-context-query-safety"u8)
            {
                Console.WriteLine(
                    $"{CheckerContextQueryTests.Safety().GetAwaiter().GetResult()} context/signature query cache/cancellation assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-visibility-safety"u8)
            {
                Console.WriteLine(
                    $"{CheckerVisibilityTests.Safety().GetAwaiter().GetResult()} declaration visibility/alias/rollback assertions; depth 20000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-symbol-chains-safety"u8)
            {
                Console.WriteLine(
                    $"{CheckerSymbolChainTests.Safety().GetAwaiter().GetResult()} accessible-chain identity/qualification/rollback assertions; depth 20000");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-accessibility-safety"u8)
            {
                Console.WriteLine(
                    $"{CheckerAccessibilityTests.Safety().GetAwaiter().GetResult()} accessibility/container/entity-visibility/rollback assertions");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-program-safety"u8)
            {
                CheckerProgramTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-program-lines"u8)
            {
                CheckerProgramTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-mapped-members-safety"u8)
            {
                CheckerMappedMemberTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-mapped-safety"u8)
            {
                CheckerMappedTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-objects-safety"u8)
            {
                CheckerObjectTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-instantiation-safety"u8)
            {
                CheckerInstantiationTests.Safety();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-constraints-safety"u8)
            {
                CheckerConstraintTests.Safety();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-algebra-safety"u8)
            {
                CheckerAlgebraTests.Safety();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-names-safety"u8)
            {
                CheckerNameTests.Safety();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-symbols-lines"u8)
            {
                CheckerSymbolTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-names-lines"u8)
            {
                CheckerNameTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-state"u8)
            {
                CheckerStateTests.Safety();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--checker-types-lines"u8)
            {
                CheckerTypeTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--mapper-codec-lines"u8)
            {
                MapperCodecTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--program-safety"u8)
            {
                ProgramGraphTests.Safety().GetAwaiter().GetResult();
                return 0;
            }
            if (args is [_, var mapperRepository] && args[0] == "--content-mappers"u8)
            {
                ContentMapperTests.Run(mapperRepository).GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--mapping-lines"u8)
            {
                MappingTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--program-lines"u8)
            {
                ProgramGraphTests.Lines().GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--binding-lines"u8)
            {
                BindingTests.Lines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--resolution-lines"u8)
            {
                ResolutionTests.Lines();
                return 0;
            }
            if (args is [_, var syntaxRepository] && args[0] == "--javascript-syntax"u8)
            {
                JavaScriptSyntaxTests.Run(syntaxRepository);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--parser-single-worker"u8)
            {
                ParserSafetyTests.RunSingleWorkerDocumentation();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--modules"u8)
            {
                ModuleTests.Run();
                return 0;
            }
            if (args is [_, var hostRepository] && args[0] == "--hosts"u8)
            {
                HostTests.Run(hostRepository);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--host-lines"u8)
            {
                HostTests.RunLines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--parser-safety"u8)
            {
                ParserSafetyTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--parser-ladder"u8)
            {
                ParserLadderTests.Run(probe: false);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--parser-ladder-probe"u8)
            {
                // The probe passes by exiting 1: it feeds the band check a synthetic
                // quadratic ratio and must be rejected. Exit 0 here means the gate cannot fail.
                ParserLadderTests.Run(probe: true);
                return 0;
            }
            if (args is [_, var repository] && args[0] == "--foundations"u8)
            {
                FoundationTests.Run(repository);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--scan-lines"u8)
            {
                SyntaxTests.ScanLines();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--native-check"u8)
            {
                if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
                    throw new InvalidOperationException("Expected the published NativeAOT runtime");
                Console.WriteLine(
                    $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; Vector128={System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated}; Vector256={System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated}; Vector512={System.Runtime.Intrinsics.Vector512.IsHardwareAccelerated}");
                return 0;
            }
            throw new ArgumentException("Unsupported compatibility flag");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

}
