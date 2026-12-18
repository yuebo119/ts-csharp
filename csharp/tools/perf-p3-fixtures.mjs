// P3 目标夹具生成器：生成 exports-heavy、declaration-heavy、discriminant-heavy、clean 四个探针负载。
// 用于评估 C5（module-specifier 重复率）、N5（声明 emit 死工作）、N4（判别联合 key-property）、
// C8（clean 空诊断路径）。仅生成源码树，不含构建产物。
// 用法：node csharp/tools/perf-p3-fixtures.mjs [--directory <dir>]
import { mkdirSync, writeFileSync } from "node:fs";
import path from "node:path";
import { root } from "./common.mjs";

const option = name => {
    const i = process.argv.indexOf(name);
    return i < 0 ? undefined : process.argv[i + 1];
};
const outRoot = path.resolve(option("--directory") ?? path.join(root, "built/csharp/p3-fixtures"));
const write = (rel, content) => {
    const file = path.join(outRoot, rel);
    mkdirSync(path.dirname(file), { recursive: true });
    writeFileSync(file, content);
};
const tsconfig = (opts, include = ["src/**/*.ts"]) => JSON.stringify({ compilerOptions: {
    target: "es2022", module: "esnext", moduleResolution: "bundler", lib: ["es5"], strict: true,
    skipLibCheck: true, declaration: true, rootDir: "src", outDir: "out", ...opts,
}, include }, null, 2) + "\n";

// ---- exports-heavy: package exports map + inferred imported types in declarations
{
    write("exports-heavy/package.json", JSON.stringify({ private: true, type: "module" }) + "\n");
    const exportsMap = { ".": { types: "./index.d.ts", import: "./index.js" } };
    for (let i = 0; i < 20; i++) exportsMap[`./m${i}`] = { types: `./m${i}.d.ts`, import: `./m${i}.js` };
    write("exports-heavy/node_modules/pkg/package.json", JSON.stringify({
        name: "pkg", version: "1.0.0", type: "module", exports: exportsMap,
    }, null, 2) + "\n");
    write("exports-heavy/node_modules/pkg/index.d.ts", `export interface Root { root: true; }\n`);
    for (let i = 0; i < 20; i++) {
        write(`exports-heavy/node_modules/pkg/m${i}.d.ts`,
            `export interface Shape${i} { id: number; name: string; nested: { a: number; b: string } }\n`
            + `export declare function make${i}(seed: number): Shape${i};\n`
            + `export declare function pair${i}(a: Shape${i}, b: number): Shape${i};\n`);
    }
    for (let f = 0; f < 64; f++) {
        const m0 = f % 20, m1 = (f + 7) % 20;
        const lines = [`import { make${m0}, pair${m0} } from "pkg/m${m0}";`];
        lines.push(`import { make${m1} as makeB, pair${m1} as pairB } from "pkg/m${m1}";`);
        for (let k = 0; k < 24; k++) {
            lines.push(`export const v${f}_${k} = make${m0}(${k});`);
            lines.push(`export function g${f}_${k}(x: ReturnType<typeof make${m0}>) { return pair${m0}(x, ${k}); }`);
            lines.push(`export type A${f}_${k} = ReturnType<typeof pair${m0}>;`);
        }
        write(`exports-heavy/src/f${f}.ts`, lines.join("\n") + "\n");
    }
    write("exports-heavy/tsconfig.json", tsconfig({
        module: "nodenext", moduleResolution: "nodenext", declarationMap: false,
    }));
}

// ---- declaration-heavy: many exported declarations + declarationMap
{
    write("declaration-heavy/package.json", JSON.stringify({ private: true, type: "module" }) + "\n");
    write("declaration-heavy/src/shared.ts", `export interface Shared { id: number; label: string; nested: { ok: boolean; tags: string[] } }\n`);
    for (let f = 0; f < 64; f++) {
        const lines = [`import type { Shared } from "./shared";`];
        for (let j = 0; j < 50; j++) {
            lines.push(`/** Doc for interface ${f}_${j}. */`);
            lines.push(`export interface I${f}_${j} extends Shared { readonly code: ${j}; value: number; optional?: string; }`);
            lines.push(`/** Doc for alias ${f}_${j}. */`);
            lines.push(`export type T${f}_${j}<X> = X extends string ? { text: X; n: number } : { n: number };`);
            lines.push(`/** Doc for class ${f}_${j}. */`);
            lines.push(`export class C${f}_${j} {`);
            lines.push(`    private secret = ${j};`);
            lines.push(`    public readonly id: number = ${f * 100 + j};`);
            lines.push(`    constructor(public value: number) {}`);
            lines.push(`    get doubled(): number { return this.value * 2; }`);
            lines.push(`    method(input: T${f}_${j}<string>): number { return input.n + this.secret; }`);
            lines.push(`}`);
            lines.push(`export function fn${f}_${j}(x: number, y: string): I${f}_${j} { return { id: x, label: y, code: ${j}, value: x, nested: { ok: true, tags: [y] } }; }`);
        }
        write(`declaration-heavy/src/f${f}.ts`, lines.join("\n") + "\n");
    }
    write("declaration-heavy/tsconfig.json", tsconfig({
        declarationMap: true, sourceMap: false,
    }));
}

// ---- discriminant-heavy: 20-variant discriminated union, many object literals / switches
{
    write("discriminant-heavy/package.json", JSON.stringify({ private: true, type: "module" }) + "\n");
    const shared = [];
    for (let i = 0; i < 20; i++) shared.push(`export interface V${i} { kind: "v${i}"; value: number; extra${i}: string; }`);
    shared.push(`export type U = ${Array.from({ length: 20 }, (_, i) => `V${i}`).join(" | ")};`);
    write("discriminant-heavy/src/shared.ts", shared.join("\n") + "\n");
    for (let f = 0; f < 16; f++) {
        const lines = [`import type { U } from "./shared";`];
        for (let k = 0; k < 60; k++) {
            const variant = (f * 60 + k) % 20;
            lines.push(`export const v${f}_${k}: U = { kind: "v${variant}", value: ${k}, extra${variant}: "x" };`);
            lines.push(`export function n${f}_${k}(u: U): number {`);
            lines.push(`    if (u.kind === "v${variant}") return u.value + ${k};`);
            lines.push(`    return 0;`);
            lines.push(`}`);
            lines.push(`export function s${f}_${k}(u: U): number {`);
            lines.push(`    switch (u.kind) {`);
            for (let s = 0; s < 20; s++) lines.push(`        case "v${s}": return u.value + ${s};`);
            lines.push(`    }`);
            lines.push(`}`);
        }
        write(`discriminant-heavy/src/f${f}.ts`, lines.join("\n") + "\n");
    }
    write("discriminant-heavy/tsconfig.json", tsconfig({
        declaration: true, declarationMap: false,
    }));
}

// ---- clean: small clean project for C8 diagnostics-path timing
{
    write("clean/package.json", JSON.stringify({ private: true, type: "module" }) + "\n");
    for (let f = 0; f < 64; f++) {
        write(`clean/src/f${f}.ts`, `export const value${f}: number = ${f};\nexport interface I${f} { id: number; name: string; }\n`);
    }
    write("clean/tsconfig.json", tsconfig({ declaration: true, declarationMap: false }));
}

console.log(`P3 fixtures generated at ${outRoot}`);
