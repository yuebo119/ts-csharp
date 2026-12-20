import {
    readFile,
    writeFile,
} from "node:fs/promises";
import path from "node:path";

// Patch only the frozen development oracle. The runner normally returns a program
// that has already emitted; retain its original semantic snapshot for Phase 4.
export async function prepareCheckerCorpusOracle(source) {
    const file = path.join(source, "internal/testutil/harnessutil/harnessutil.go");
    let text = await readFile(file, "utf8");
    if (text.includes("CSharpSemanticDiagnostics")) return;
    const replacements = [
        ["preErrors = append(preErrors, getCheckerDiagnostics(t, ctx, host, preConfig, preProgram, harnessOptions.CheckOrder)...)", "preErrors = append(preErrors, getCheckerDiagnostics(t, ctx, host, preConfig, preProgram, harnessOptions.CheckOrder)...)\n\tpreSemantic := preProgram.GetSemanticDiagnostics(ctx, nil)\n\tpreGlobal := preProgram.GetGlobalDiagnostics(ctx)"],
        ["return newCompilationResult(host, harnessOptions.CurrentDirectory, config.CompilerOptions(), postProgram, emitResult, errors, harnessOptions)", "result := newCompilationResult(host, harnessOptions.CurrentDirectory, config.CompilerOptions(), postProgram, emitResult, errors, harnessOptions)\n\tresult.CSharpSemanticDiagnostics = preSemantic\n\tresult.CSharpGlobalDiagnostics = preGlobal\n\treturn result"],
        ["type CompilationResult struct {", "type CompilationResult struct {\n\tCSharpSemanticDiagnostics []*ast.Diagnostic\n\tCSharpGlobalDiagnostics []*ast.Diagnostic"],
    ];
    for (const [before, after] of replacements) {
        if (text.split(before).length !== 2) throw Error(`Oracle snapshot patch does not match: ${before}`);
        text = text.replace(before, after);
    }
    await writeFile(file, text);
}
