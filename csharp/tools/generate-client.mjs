import { access, copyFile, cp, mkdir, symlink } from "node:fs/promises";
import { constants as fsConstants } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import {
    json,
    npmCommand,
    output,
    referenceRoot,
    root,
    run,
} from "./common.mjs";

const clientDependencySpecs = [
    "typescript@6.0.3",
    "typescript7@npm:typescript@7.1.2",
    "tinyexec@1.3.1",
    "dprint@0.64.3",
    "@dprint/typescript@0.101.0",
    "@dprint/json@0.26.0",
    "dprint-plugin-yaml@0.6.0",
    "@jakebailey/dprint-plugin-gofumpt@0.0.20",
    "@types/node@22.20.5",
];

async function exists(file) {
    try {
        await access(file, fsConstants.F_OK);
        return true;
    }
    catch {
        return false;
    }
}

async function validNodeModules(directory) {
    return await exists(path.join(directory, "typescript/lib/tsc.js"))
        && await exists(path.join(directory, "tinyexec/package.json"))
        && await exists(path.join(directory, "dprint/bin.cjs"));
}

export async function clientNodeModules() {
    const configured = process.env.TS_CLIENT_NODE_MODULES ?? process.env.TS_CLIENT_DEPS;
    const candidates = [
        ...(configured ? [path.resolve(configured), path.join(path.resolve(configured), "node_modules")] : []),
        path.join(referenceRoot, "node_modules"),
        path.join(root, "node_modules"),
        path.join(output, "client-deps/node_modules"),
        path.join(root, "built/v712/client-deps/node_modules"),
    ];
    for (const candidate of candidates)
        if (await validNodeModules(candidate)) return candidate;
    const deps = path.join(output, "client-deps");
    await mkdir(deps, { recursive: true });
    await json(path.join(deps, "package.json"), { private: true, type: "module" });
    const [command, args] = npmCommand(["install", "--no-save", "--package-lock=false", "--ignore-scripts", ...clientDependencySpecs]);
    await run(command, args, { cwd: deps });
    const installed = path.join(deps, "node_modules");
    if (!await validNodeModules(installed)) throw new Error(`Client generator dependencies were not installed in ${installed}`);
    return installed;
}

async function linkNodeModules(directory, source) {
    const target = path.join(directory, "node_modules");
    if (await exists(target)) return;
    try {
        await symlink(source, target, process.platform === "win32" ? "junction" : "dir");
    }
    catch (error) {
        if (error?.code === "EEXIST") return;
        await cp(source, target, { recursive: true });
    }
}

export async function generateClient(directory = path.join(output, "client")) {
    directory = path.resolve(directory);
    const client = path.join(directory, "packages/typescript");
    const nodeModules = await clientNodeModules();
    await mkdir(client, { recursive: true });
    await cp(path.join(referenceRoot, "packages/typescript"), client, { recursive: true, force: true });
    const scripts = path.join(directory, "tools/scripts");
    for (const name of ["gen", "tsc"]) await cp(path.join(referenceRoot, "tools/scripts", name), path.join(scripts, name), { recursive: true, force: true });
    await copyFile(path.join(referenceRoot, ".dprint.jsonc"), path.join(directory, ".dprint.jsonc"));
    await copyFile(path.join(referenceRoot, "package-lock.json"), path.join(directory, "package-lock.json"));
    await linkNodeModules(directory, nodeModules);
    const environment = {
        ...process.env,
        PATH: path.join(nodeModules, ".bin") + path.delimiter + (process.env.PATH ?? ""),
    };
    for (const generator of ["generate-ts-ast.ts", "generate-encoder.ts"])
        await run(process.execPath, ["--conditions", "@typescript/source", path.join(scripts, "tsc", generator)], { cwd: directory, env: environment });
    const compiler = await exists(path.join(nodeModules, "typescript7/lib/tsc.js"))
        ? path.join(nodeModules, "typescript7/lib/tsc.js") : path.join(nodeModules, "typescript/lib/tsc.js");
    await run(process.execPath, [compiler, "-b", path.join(client, "tsconfig.json"), "--force"], { cwd: directory, env: environment });
    await json(path.join(directory, "client-generation.json"), {
        protocolVersion: 10,
        coordinateContract: "UTF-16 code units",
        source: "packages/typescript",
        generators: ["generate-ts-ast.ts", "generate-encoder.ts"],
    });
    return client;
}

if (path.resolve(process.argv[1] ?? "") === fileURLToPath(import.meta.url)) {
    const index = process.argv.indexOf("--directory");
    console.log(await generateClient(index < 0 ? undefined : process.argv[index + 1]));
}
