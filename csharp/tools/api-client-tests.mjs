import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { createWriteStream } from "node:fs";
import {
    cp,
    mkdir,
    readFile,
    stat,
    writeFile,
} from "node:fs/promises";
import path from "node:path";
import {
    json,
    output,
    referenceRevision,
    root,
    sha256,
} from "./common.mjs";
import { generateClient } from "./generate-client.mjs";

const option = (key, fallback) => process.argv.includes(key) ? process.argv[process.argv.indexOf(key) + 1] : fallback;
const directory = path.resolve(option("--directory", path.join(output, "phase7-validation/api-client")));
const client = path.join(directory, "packages/typescript");

async function exists(file) {
    try { await stat(file); return true; } catch { return false; }
}

let sourceClient;
const requestedClient = option("--client-directory", "");
if (requestedClient) {
    const resolved = path.resolve(requestedClient);
    sourceClient = await exists(path.join(resolved, "packages/typescript/package.json"))
        ? path.join(resolved, "packages/typescript") : resolved;
}
else sourceClient = await generateClient(path.join(directory, "generated"));
if (!await exists(path.join(sourceClient, "package.json"))) throw new Error(`Client package not found: ${sourceClient}`);
await mkdir(client, { recursive: true });
await cp(sourceClient, client, { recursive: true, force: true });

const wasmStub = path.join(client, "node_modules/@typescript/typescript-wasip1-wasm");
await mkdir(path.join(wasmStub, "src"), { recursive: true });
await json(path.join(wasmStub, "package.json"), {
    name: "@typescript/typescript-wasip1-wasm",
    version: "0.0.0",
    type: "module",
    exports: { ".": { "@typescript/source": "./src/index.js", "default": "./src/index.js" } },
});
await writeFile(path.join(wasmStub, "src/index.js"), 'export const wasmURL = new URL("./tsc.wasm", import.meta.url);\n');

const adaptations = [];
async function adapt(relative, transform) {
    const file = path.join(client, relative), original = await readFile(file, "utf8"), modified = transform(original);
    if (original === modified) return;
    await writeFile(file, modified);
    adaptations.push({ file: relative, originalSha256: sha256(original), adaptedSha256: sha256(modified) });
}
await adapt("lib/getExePath.js", text => {
    const marker = "export default function getExePath({ fs, module, path, url }) {";
    assert.ok(text.includes(marker), "Unexpected getExePath signature in generated client");
    const override = '    if (process.env.CSHARP_API_EXE && typeof process.getBuiltinModule === "function" && fs === process.getBuiltinModule("node:fs")) return process.env.CSHARP_API_EXE;';
    if (text.includes(override)) return text;
    return text.replace(marker, marker + "\n" + override);
});
const protocol = await readFile(path.join(client, "src/api/node/protocol.ts"), "utf8");
assert.match(protocol, /PROTOCOL_VERSION = 10/);
await json(path.join(directory, "client-adaptations.json"), adaptations);

const candidate = path.resolve(option("--executable",
    path.join(option("--managed-directory", path.join(root, "csharp/src/TypeScript.CommandLine/bin/Release/net11.0")), "tsgo-cs.exe")));
const requestedReference = option("--reference-executable", path.join(root, "built/v712/tsc-go.exe"));
const reference = await exists(requestedReference) ? path.resolve(requestedReference) : null;
const filter = option("--filter", "printNode|printFile");
const candidateOnly = process.argv.includes("--candidate-only");

async function execute(executable, label, mode) {
    const child = spawn(process.execPath, ["--conditions", "@typescript/source", "--test", "--test-reporter", "tap", "--test-timeout=180000", "--test-skip-pattern", "Benchmarks", "--test-name-pattern", filter, `test/${mode}/api.test.ts`], {
        cwd: client, windowsHide: true,
        env: { ...process.env, CSHARP_API_EXE: executable },
    });
    let stdout = "", stderr = "";
    const out = createWriteStream(path.join(directory, `${label}-${mode}.tap`)), err = createWriteStream(path.join(directory, `${label}-${mode}.stderr`));
    child.stdout.on("data", data => { stdout += data; out.write(data); });
    child.stderr.on("data", data => { stderr += data; err.write(data); });
    const exitCode = await new Promise((resolve, reject) => {
        child.on("error", reject);
        child.on("close", resolve);
    });
    await Promise.all([new Promise(resolve => out.end(resolve)), new Promise(resolve => err.end(resolve))]);
    const counts = Object.fromEntries([...stdout.matchAll(/^# (tests|pass|fail|cancelled|skipped) (\d+)$/gm)].map(match => [match[1], +match[2]]));
    return { label, mode, exitCode, ...counts, stdout, stderr };
}

const results = [];
for (const mode of ["async", "sync"]) {
    const runs = [];
    if (reference && !candidateOnly) runs.push(execute(reference, "reference", mode));
    runs.push(execute(candidate, "candidate", mode));
    results.push(...await Promise.all(runs));
}
const summary = {
    referenceRevision, filter, results: results.map(({ stdout, stderr, ...result }) => result),
    compilerSha256: await exists(path.join(path.dirname(candidate), "TypeScript.Compiler.dll"))
        ? sha256(await readFile(path.join(path.dirname(candidate), "TypeScript.Compiler.dll"))) : null,
    ...(requestedClient ? { generatedClient: sourceClient } : {}),
    clientAdaptations: "Executable selection only; protocol v10 UTF-16 assertions retained",
};
await json(path.join(directory, "summary.json"), summary);
console.log(JSON.stringify(summary));
if (results.some(result => result.exitCode !== 0)) {
    for (const result of results) if (result.exitCode !== 0) console.error(result.stderr || result.stdout.slice(-2000));
}
assert(results.every(result => result.exitCode === 0));
