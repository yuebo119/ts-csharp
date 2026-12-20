import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import { mkdir, mkdtemp, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { output, referenceRoot } from "./common.mjs";
import { clientNodeModules } from "./generate-client.mjs";

const check = process.argv.includes("--check");
const nodeModules = await clientNodeModules();
const link = path.join(referenceRoot, "node_modules");
let createdLink = false;
if (!fs.existsSync(link)) {
    fs.symlinkSync(nodeModules, link, process.platform === "win32" ? "junction" : "dir");
    createdLink = true;
}

try {
    const { enumDefs, generateEnum } = await import(pathToFileURL(path.join(referenceRoot, "tools/scripts/tsc/generate-enums.ts")).href);
    const tsModule = await import(pathToFileURL(path.join(nodeModules, "typescript/lib/typescript.js")).href);
    const ts = tsModule.default ?? tsModule;
    const scratch = await mkdtemp(path.join(output, "client-enums-"));
    fs.copyFileSync(path.join(referenceRoot, ".dprint.jsonc"), path.join(scratch, ".dprint.jsonc"));
    fs.symlinkSync(nodeModules, path.join(scratch, "node_modules"), process.platform === "win32" ? "junction" : "dir");

    const generated = [];
    for (const def of enumDefs) {
        const camelName = def.fileName ?? def.name.charAt(0).toLowerCase() + def.name.slice(1);
        const { members, code } = generateEnum(def);
        const typeSource = code.replace("export enum ", "export declare enum ");
        const runtimeSource = ts.transpileModule(code, {
            compilerOptions: { module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ESNext },
        }).outputText;
        const rawType = path.join(scratch, `${camelName}.d.ts`);
        const rawRuntime = path.join(scratch, `${camelName}.js`);
        await writeFile(rawType, typeSource);
        await writeFile(rawRuntime, runtimeSource);
        generated.push({
            def,
            camelName,
            members,
            runtimeSource,
            typeFile: rawType,
            runtimeFile: rawRuntime,
            targetType: path.join(referenceRoot, def.outDir, `${camelName}.d.ts`),
            targetRuntime: path.join(referenceRoot, def.outDir, `${camelName}.js`),
        });
    }
    const files = generated.flatMap(entry => [entry.typeFile, entry.runtimeFile]);
    execFileSync(process.execPath, [path.join(nodeModules, "dprint/bin.cjs"), "fmt", ...files], {
        cwd: scratch,
        windowsHide: true,
        stdio: "pipe",
    });

    for (const entry of generated) {
        const typeText = await readFile(entry.typeFile, "utf8");
        const runtimeText = await readFile(entry.runtimeFile, "utf8");
        if (check) {
            assert.equal(await readFile(entry.targetType, "utf8"), typeText, `Stale generated enum: ${entry.targetType}`);
            assert.equal(await readFile(entry.targetRuntime, "utf8"), runtimeText, `Stale generated enum: ${entry.targetRuntime}`);
        }
        else {
            await mkdir(path.dirname(entry.targetType), { recursive: true });
            await writeFile(entry.targetType, typeText);
            await writeFile(entry.targetRuntime, runtimeText);
        }
    }
    for (const entry of generated) console.log(`  ${entry.def.name}: ${entry.members.length} members → ${entry.camelName}.d.ts, ${entry.camelName}.js`);
    console.log(check ? "Client enum artifacts match the reference snapshot." : "Client enum artifacts updated from the reference snapshot.");
}
finally {
    if (createdLink) {
        try { fs.rmdirSync(link); } catch { /* keep the link for other generators if another process is using it */ }
    }
}
