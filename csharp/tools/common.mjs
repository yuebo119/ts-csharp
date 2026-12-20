import { spawn } from "node:child_process";
import { createHash } from "node:crypto";
import {
    mkdir,
    readFile,
    writeFile,
} from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

export const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../..");
export const referenceRoot = process.env.TS_REFERENCE_ROOT
    ? path.resolve(process.env.TS_REFERENCE_ROOT)
    : root;
export const output = path.join(root, "built/csharp");
export const referenceRevision = "715a8bf8d11b6ffac48be74167ea8caefa09e7a7";
export const sha256 = data => createHash("sha256").update(data).digest("hex");
export function npmCommand(args) {
    const script = process.env.npm_execpath ?? (process.platform === "win32"
        ? path.join(path.dirname(process.execPath), "node_modules/npm/bin/npm-cli.js") : undefined);
    return script ? [process.execPath, [script, ...args]] : ["npm", args];
}
export async function json(file, value) {
    await mkdir(path.dirname(file), { recursive: true });
    await writeFile(file, JSON.stringify(value, null, 4) + "\n");
}
export async function run(command, args, options = {}) {
    const child = spawn(command, args, { cwd: root, windowsHide: true, ...options });
    child.stdin?.end();
    const stdout = [];
    const stderr = [];
    child.stdout?.on("data", chunk => stdout.push(chunk));
    child.stderr?.on("data", chunk => stderr.push(chunk));
    await new Promise((resolve, reject) => {
        child.on("error", reject);
        child.on("close", code => code === 0 ? resolve() : reject(new Error(`${command} ${args.join(" ")} exited ${code}\n${Buffer.concat(stderr)}\n${Buffer.concat(stdout)}`)));
    });
    return Buffer.concat(stdout).toString("utf8").trimEnd();
}
export async function trackedFiles(base = root) {
    return (await run("git", ["ls-files", "-z"], { cwd: base })).split("\0").filter(Boolean).sort();
}
export async function hashFiles(files, base = root) {
    const hash = createHash("sha256");
    for (const file of files) {
        hash.update(file + "\0");
        hash.update(sha256(await readFile(path.join(base, file))) + "\n");
    }
    return hash.digest("hex");
}
