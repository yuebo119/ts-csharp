// 性能验证夹具生成器：在 <directory>/fixtures 下生成 10 个负载夹具。
// 形状与官方 harness 同构（medium 64x24、huge 单文件、tiny-files 512、增量空转、
// 声明密集、错误密集 + clean 双胞胎、单行巨行、单点巨类型、跨文件泛型链）。
// 仅生成源码树，不含构建产物。
// 用法：node csharp/tools/perf-fixtures.mjs [--directory <dir>]
import { mkdirSync, rmSync, writeFileSync } from "node:fs";
import path from "node:path";
import { root } from "./common.mjs";

const option = name => {
    const i = process.argv.indexOf(name);
    return i < 0 ? undefined : process.argv[i + 1];
};
const directory = path.resolve(option("--directory") ?? path.join(root, "built/csharp/perf-fresh"));
const fixtures = path.join(directory, "fixtures");
rmSync(fixtures, { recursive: true, force: true });

function write(rel, content) {
    const file = path.join(fixtures, rel);
    mkdirSync(path.dirname(file), { recursive: true });
    writeFileSync(file, content);
}
const tsconfig = (options, include) => JSON.stringify({ compilerOptions: options, include }, null, 2) + "\n";

// ---- medium: 64 files x 24 interfaces, cross-file imports; emit + declaration + sourceMap + incremental
{
    const N = 64, IFACES = 24;
    for (let i = 0; i < N; i++) {
        const next = (i + 1) % N, other = (i * 7 + 3) % N;
        const lines = [];
        const hasBase = i + 1 < N;
        if (other === next) lines.push(`import type { I${next}_0, I${next}_1, I${next}_2 } from "./f${next}";`);
        else {
            lines.push(`import type { I${next}_0, I${next}_1 } from "./f${next}";`);
            lines.push(`import type { I${other}_2 } from "./f${other}";`);
        }
        lines.push("");
        for (let k = 0; k < IFACES; k++) {
            const ext = hasBase && k === 0 ? ` extends I${next}_0` : hasBase && k === 1 ? ` extends I${next}_1` : "";
            lines.push(`export interface I${i}_${k}${ext} {`);
            lines.push(`  kind: string;`);
            lines.push(`  value: number;`);
            lines.push(`  label?: string;`);
            lines.push(`  ref: I${other}_2 | null;`);
            lines.push(`  map: Record<string, I${i}_${(k + 1) % IFACES}>;`);
            if (k !== 0) lines.push(`  parent: I${i}_0;`);
            lines.push(`}`);
        }
        lines.push("");
        lines.push(`export function make${i}(seed: number): I${i}_0 {`);
        lines.push(`  const out = { kind: "k", value: seed, label: "x", ref: null, map: {}, parent: null as never } as I${i}_0;`);
        lines.push(`  return out;`);
        lines.push(`}`);
        lines.push(`export function use${i}(input: I${i}_0, other: I${other}_2): number {`);
        lines.push(`  if (input.kind === "k") return input.value + other.value;`);
        lines.push(`  return input.value;`);
        lines.push(`}`);
        write(`medium/src/f${i}.ts`, lines.join("\n") + "\n");
    }
    write("medium/src/main.ts", `import { make0, use0 } from "./f0";
import { I3_2 } from "./f3";
const v: number = use0(make0(1), { kind: "k", value: 2, label: "l", ref: null, map: {}, parent: make0(3) });
console.log(v);
`);
    write("medium/tsconfig.json", tsconfig({
        strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", types: [], rootDir: "src",
        outDir: "out", declaration: true, sourceMap: true, incremental: true,
    }, ["src/**/*.ts"]));
}

// ---- huge: one file, 16384 object literals in a single array
{
    const parts = ["export interface Item { id: number; name: string; ok: boolean; tags: string[]; }", "export const items: Item[] = ["];
    for (let i = 0; i < 16384; i++) {
        parts.push(`  {`);
        parts.push(`    id: ${i},`);
        parts.push(`    name: "item-${i}",`);
        parts.push(`    ok: ${i % 2 === 0 ? "true" : "false"},`);
        parts.push(`    tags: ["a", "b"],`);
        parts.push(`  },`);
    }
    parts.push("];");
    write("huge/src/big.ts", parts.join("\n") + "\n");
    write("huge/tsconfig.json", tsconfig({
        strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", types: [], rootDir: "src",
        outDir: "out", sourceMap: true,
    }, ["src/**/*.ts"]));
}

// ---- tiny512: 512 small files chained by imports
for (let i = 0; i < 512; i++) {
    const next = (i + 1) % 512;
    write(`tiny512/src/t${i}.ts`, `import { v${next} } from "./t${next}";\nexport const v${i}: number = ${i} + (${i === 511 ? "0" : "v" + next});\nexport function f${i}(x: number): number { return x + v${i}; }\n`);
}
write("tiny512/tsconfig.json", tsconfig({
    strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", noEmit: true, types: [], rootDir: "src",
}, ["src/**/*.ts"]));

// ---- inc512: 512 tiny files with incremental state (no-op round shape)
for (let i = 0; i < 512; i++) {
    const next = (i + 1) % 512;
    write(`inc512/src/t${i}.ts`, `import { v${next} } from "./t${next}";\nexport const v${i}: number = ${i} + (${i === 511 ? "0" : "v" + next});\nexport function f${i}(x: number): number { return x + v${i}; }\n`);
}
write("inc512/tsconfig.json", tsconfig({
    strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", types: [], rootDir: "src",
    outDir: "out", incremental: true,
}, ["src/**/*.ts"]));

// ---- dtsheavy: 150 declaration files with generics + one consumer
for (let i = 0; i < 150; i++) {
    const d = i * 3 + 1;
    const lines = [];
    if (i > 0) lines.push(`import type { Mapped${d % 150} } from "./d${d % 150}";`);
    lines.push(`export interface Shape${i}<T extends string = "x"> {`);
    lines.push(`  key: T;`);
    lines.push(`  value: number;`);
    lines.push(`  nested: Shape${i}<"y"> | null;`);
    if (i > 0) lines.push(`  dep: Mapped${d % 150} | undefined;`);
    lines.push(`}`);
    lines.push(`export type Mapped${i} = { [K in keyof Shape${i}]: Shape${i}[K] };`);
    lines.push(`export declare function pick${i}<K extends keyof Shape${i}>(item: Shape${i}, key: K): Shape${i}[K];`);
    write(`dtsheavy/src/d${i}.d.ts`, lines.join("\n") + "\n");
}
write("dtsheavy/src/consumer.ts", `import type { Shape0 } from "./d0";
import type { Mapped1 } from "./d1";
export const use: Mapped1 | null = null;
export function read(item: Shape0): string { return item.key; }
`);
write("dtsheavy/tsconfig.json", tsconfig({
    strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", types: [], rootDir: "src",
    outDir: "out", declaration: true,
}, ["src/**/*.ts", "src/**/*.d.ts"]));

// ---- mapped1: one file, 400-member interface + mapped/conditional types (single-hot-type shape)
{
    const N = 400;
    const shapes = [
        "string", "number", "Promise<string>", "string[]", "{ a: string; b: number }",
        "() => number", "readonly number[]", "Record<string, number>", "Model | null", "boolean",
    ];
    const lines = ["export interface Model {"];
    for (let i = 0; i < N; i++) lines.push(`  p${i}: ${shapes[i % shapes.length]};`);
    lines.push("}");
    lines.push("export type Box<K, T> = { value: T; meta: { key: K } };");
    lines.push("export type Mapped = { [K in keyof Model]: Box<K, Model[K]> };");
    lines.push("export type Unwrapped<T> = T extends Promise<infer U> ? U : T extends readonly (infer U)[] ? U : T;");
    lines.push("export type Flat = { [K in keyof Model]: Unwrapped<Model[K]> };");
    lines.push("declare const mapped: Mapped;");
    lines.push("declare const flat: Flat;");
    for (let i = 0; i < N; i++) {
        lines.push(`export const m${i} = mapped.p${i};`);
        lines.push(`export const f${i} = flat.p${i};`);
    }
    write("mapped1/src/model.ts", lines.join("\n") + "\n");
    write("mapped1/tsconfig.json", tsconfig({
        strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", noEmit: true, types: [], rootDir: "src",
    }, ["src/**/*.ts"]));
}

// ---- genericdeep: 32 files, cross-file conditional inference with infer clauses
{
    const N = 32, F = 20;
    const keys = ["id", "value", "next"];
    for (let i = 0; i < N; i++) {
        const lines = [];
        if (i > 0) lines.push(`import type { Item0, Unwrap0 } from "./g0";`);
        lines.push(`export interface Item${i} { id: number; value: string; next?: Item${i}; }`);
        lines.push(`export type Unwrap${i}<T> = T extends Promise<infer U> ? U : T extends readonly (infer U)[] ? U : T;`);
        lines.push(`export type Mapped${i} = { [K in keyof Item${i}]: Unwrap${i}<Item${i}[K]> };`);
        if (i > 0) {
            lines.push(`export type Cross${i}A = Unwrap0<Item0["id"]>;`);
            lines.push(`export type Cross${i}B = Unwrap0<Item0["value"]>;`);
            lines.push(`export type Cross${i}C = Unwrap0<Item0["next"]>;`);
            lines.push(`export type Cross${i}D = Unwrap0<Promise<Item0>>;`);
        }
        for (let k = 0; k < F; k++) {
            lines.push(`export function f${i}_${k}<T, K extends keyof T>(x: T, key: K): T[K] { return x[key]; }`);
            lines.push(`export function u${i}_${k}<T>(x: T): Unwrap${i}<T> { return x as never; }`);
        }
        lines.push(`declare const item${i}: Item${i};`);
        for (let k = 0; k < F; k++) lines.push(`export const r${i}_${k} = f${i}_0(item${i}, "${keys[k % keys.length]}");`);
        write(`genericdeep/src/g${i}.ts`, lines.join("\n") + "\n");
    }
    write("genericdeep/tsconfig.json", tsconfig({
        strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", noEmit: true, types: [], rootDir: "src",
    }, ["src/**/*.ts"]));
}

// ---- small3: three files (checker-count experiment shape)
write("small3/src/a.ts", `export interface A { a: number }\nexport const a: A = { a: 1 };\n`);
write("small3/src/b.ts", `import { A } from "./a";\nexport interface B extends A { b: string }\nexport const b: B = { a: 1, b: "x" };\n`);
write("small3/src/c.ts", `import { b } from "./b";\nexport function c(): string { return b.b; }\n`);
write("small3/tsconfig.json", tsconfig({
    strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", noEmit: true, types: [], rootDir: "src",
}, ["src/**/*.ts"]));

// ---- errdense / errdense-clean: 200 files x 25 consts, wrong types vs correct (diagnostics trigger)
for (const [name, bad] of [["errdense", true], ["errdense-clean", false]]) {
    for (let i = 0; i < 200; i++) {
        const lines = [];
        for (let k = 0; k < 25; k++) {
            lines.push(bad
                ? `export const e${i}_${k}: number = "not-a-number-${i}_${k}";`
                : `export const e${i}_${k}: number = ${i} + ${k};`);
        }
        write(`${name}/src/f${i}.ts`, lines.join("\n") + "\n");
    }
    write(`${name}/tsconfig.json`, tsconfig({
        strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", noEmit: true, types: [], rootDir: "src",
    }, ["src/**/*.ts"]));
}

// ---- editbig: 64 files x 200 interfaces (~22 KB each), declaration + incremental (edit-round shape)
{
    const N = 64, IFACES = 200;
    for (let i = 0; i < N; i++) {
        const hasBase = i + 1 < N;
        const lines = [];
        if (hasBase) lines.push(`import type { Big${(i + 1) % N}_0 } from "./f${(i + 1) % N}";`);
        for (let k = 0; k < IFACES; k++) {
            const ext = hasBase && k === 0 ? ` extends Big${(i + 1) % N}_0` : "";
            lines.push(`export interface Big${i}_${k}${ext} {`);
            lines.push(`  kind: string;`);
            lines.push(`  value: number;`);
            lines.push(`  label?: string;`);
            lines.push(`  map: Record<string, Big${i}_${(k + 1) % IFACES}>;`);
            lines.push(`}`);
        }
        write(`editbig/src/f${i}.ts`, lines.join("\n") + "\n");
    }
    write("editbig/tsconfig.json", tsconfig({
        strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", types: [], rootDir: "src",
        outDir: "out", declaration: true, incremental: true,
    }, ["src/**/*.ts"]));
}

// ---- longline: one file on a single very long line (source-map column shape)
{
    const parts = [];
    for (let i = 0; i < 20000; i++) parts.push(`const v${i}: number = ${i} + 1`);
    write("longline/src/one.ts", "export " + parts.join("; ") + ";\n");
    write("longline/tsconfig.json", tsconfig({
        strict: true, target: "es2017", module: "esnext", moduleResolution: "bundler", types: [], rootDir: "src",
        outDir: "out", sourceMap: true,
    }, ["src/**/*.ts"]));
}

// ---- comment-shapes: the comment-placement shapes that escaped the old gate (header + blank line
// + import, stacked headers, many imports, JSDoc, line comments, comments between imports, bare and
// type imports). Emit shape with nodenext so the CommonJS rewrite path runs: these were the forms
// behind the VS Code file-header comment explosion (r64), now pinned so a regression turns the
// byte gate red.
{
    const header = `/*---------------------------------------------------------------------------------------------
 *  Copyright (c) Microsoft Corporation. All rights reserved.
 *  Licensed under the MIT License. See License.txt in the project root for license information.
 *--------------------------------------------------------------------------------------------*/
`;
    const files = {
        "f0-header-blank-import.ts": header + `\nimport * as b from './b.js';\nexport const v0 = b.w;\n`,
        "f1-double-header.ts": header + header + `\nimport * as b from './b.js';\nimport * as c from './b.js';\nexport const v1 = b.w + c.w;\n`,
        "f2-thirty-imports.ts": header + `\n` + Array.from({ length: 30 }, (_, i) => `import * as b${i} from './b.js';`).join("\n")
            + `\nexport const v2 = ${Array.from({ length: 30 }, (_, i) => `b${i}.w`).join(" + ")};\n`,
        "f3-jsdoc.ts": header + `/** doc comment */\nimport * as b from './b.js';\nexport const v3 = b.w;\n`,
        "f4-line-comments.ts": header + `// line one\n// line two\nimport * as b from './b.js';\nexport const v4 = b.w;\n`,
        "f5-between-imports.ts": `import * as b from './b.js';\n/* between */\nimport * as c from './b.js';\nexport const v5 = b.w + c.w;\n`,
        "f6-bare-import.ts": header + `// bare\nimport './b.js';\nexport const v6 = 1;\n`,
        "f7-type-import.ts": header + `import type { W } from './b.js';\nexport const v7: W = 1;\n`,
        // Element-trailing comments: after a comma must stay on the delimiter's line, before a
        // closing bracket only exist when a trailing comma keeps the list open (r65 A1).
        "f8-array-comments.ts": `const base = ['x'];\nexport const tags = Object.freeze([\n    ...base,\n    'input', // comment after comma\n]);\nexport const arr2 = [\n    1, // one\n    2 // dropped: no trailing comma\n];\nexport const pairs = [\n    [0, 1, 'IntlHash', 0], // nested element comment\n];\n`,
        // Empty-list comments: a single-line empty statement block must print the inner comment
        // exactly once, as the opening brace's trailing comment. Emitting it from the statement
        // list as well printed `catch { /* ignore */ /* ignore */ }` (r66). Multi-line empty
        // blocks, function bodies, and empty object/array/type-literal brackets were already
        // single-emission shapes; they are pinned here so the block fix cannot move them.
        "f9-empty-block-comments.ts": `declare const x: number;\ndeclare function g(): void;\nexport function a() { try { g(); } catch { /* c1 */ } }\nexport function b() { try { g(); } finally { /* c2 */ } }\nexport function c() {\n    try { g(); } catch {\n        /* c3 */\n    }\n}\nexport function d() {\n    /* c4 */\n}\nexport const o = { /* c5 */ };\nexport const arr = [ /* c6 */ ];\nexport type T = { /* c7 */ };\nexport const f2 = () => { /* c8 */ };\n`,
        // Detached comments around a rewritten statement list: a comment separated from the
        // following code by a blank line belongs to the statement list and must print after the
        // module prologue (`c2`), while a comment leading an erased declaration is dropped (`c1`).
        // Emitting them from a value-initialized work item instead printed `c1` inside the
        // synthesized `Object.defineProperty(...)` preamble (r66 A2).
        "f10-detached-comments.ts": header + `\n// c1 leads an erased declaration\n\ninterface Unused { a: number }\n\n// c2 separated from the first statement\n\nexport const v10 = 1;\n`,
        // List-separator comments. The reference drops a comment on the opening bracket's line
        // (`[  // drop1`) and one after a synthesized last element (a const-enum inlined value,
        // `A.g, // drop2`), while it keeps the same comment when the element itself survives
        // (`2, // keep1` in a plain array, and the property form `b: A.g, // keep2`, where only
        // the initializer is replaced). Emitting the first two, or dropping the last two, is
        // what r67 fixed; all six forms are pinned here.
        "f11-list-separator-comments.ts": `const enum A { g = 103, z = 122 }
export const bracket = [  // drop1
    1,
    2,
];
export const plain = [
    1,
    2, // keep1
];
export const inlined = Object.freeze([
    A.z,
    A.g, // drop2
]);
export const property = {
    a: A.z,
    b: A.g, // keep2
};
export const ownLine = [
    // drop3 own line after the bracket
    1,
];
export const ownLineRun = [
    1,
    2, // keep3
    // keep4 own-line run before the closing bracket
    // keep5
];
export const propertyRun = {
    a: 1,
    // keep6 own-line run before the closing brace
};
export const inlinedRun = Object.freeze([
    A.z,
    A.g, // drop4 (synthesized last element)
    // keep7 own-line run after a synthesized last element
    // keep8
]);
`,
        // Comments before a closing brace: the clause list of a switch owns them, so they print at
        // the clause indent. Without that list-end query they fall through to the `}` token query,
        // which runs after the indent was decreased and printed them one level too shallow (r68).
        "f12-switch-tail-comments.ts": `export function f(x: string): number {
    switch (x) {
        case "a":
            return 1;
        // keep1 clause-level comment before the closing brace
    }
    return 0;
}
export function g() {
    if (true) {
        return;
    }
    // keep2 block-level comment before the closing brace
}
export function h(x: string): number {
    switch (x) {
        default: {
            return 2;
        }
        // keep3 after a braced clause
    }
    return 0;
}
`,
        // Closing bracket placement. An array whose first element starts on the line after `[` is
        // marked MultiLine by the parser and the reference always breaks before `]` (break1),
        // while an array that starts on the `[` line follows the source: `2]);` stays inline
        // (inline1) and a `]` on its own line still breaks (break2). r69 fixed the second group,
        // which had always broken.
        "f13-closing-bracket.ts": `export const break1 = [
    1,
    2];
export const inline1 = [1,
    2];
export const break2 = [1,
    2
];
export const nested = f([1,
    2]);
function f(x: number[]) { return x; }
`,
        // Bracket punctuation. The reference writes a list's brackets as punctuation (no token
        // comment queries) and emits the comments before the closing bracket from the list tail:
        // a same-line comment after a signature's `)` is dropped (drop1), an own-line comment
        // before it is kept (keep1), the same own-line comment after a trailing comma is dropped
        // (drop2, the tail position is then the last element's end). Control flow and `new` write
        // their `)` as tokens, so they keep the same-line comment (keep2/keep3).
        "f14-bracket-punctuation.ts": `export function drop1(a: number, b: number) /* drop1 */ { return a + b; }
export function keep1(a: number,
    // keep1 own-line before the closing paren
    b: number) { return a + b; }
export function drop2(a: number,
    b: number,
    // drop2 own-line after a trailing comma
    ) { return a + b; }
export class E { }
export function keep3() {
    if (a1(1)) /* keep2 */ {
        a2();
    }
    const e = new E() /* keep3 */;
    void e;
}
declare function a1(x: number): boolean;
declare function a2(): void;
`,
        // The closing bracket follows the source for arrays that start on the `[` line, including
        // when the last element is a spread or an object literal. The line check needs the original
        // parent chain: transforms clone nodes, so a child's Parent can still point at the array it
        // was copied from (r73 fixed the reference comparison that made these break).
        "f15-array-close-origin.ts": `interface C { label: string; kind: number }
declare const a: C[];
declare const b: C[];
export function mix(): C[] {
    return [...a, {
        label: "x",
        kind: 1
    },
    ...b] satisfies C[];
}
export function spreads(): C[] {
    return [
        ...a,
        ...b];
}
export function objects(): C[] {
    return [{
        label: "y",
        kind: 2
    }];
}
`,
        // The extra dot for a numeric literal property access is skipped when the writer just
        // emitted a comment, matching the reference's HasTrailingComment/Whitespace guards. The
        // const-enum inliner attaches such a comment, so `B.BuiltIn.toString()` must print
        // `1 /* B.BuiltIn */.toString()`; without the guard it printed `..toString()` (invalid JS,
        // r74). The other shapes pin the double dot where it is still required.
        "f16-numeric-dot.ts": `const enum B { BuiltIn = 1 }
export const inlined = B.BuiltIn.toString();
export const parenthesized = (1).toString();
export const doubleDot = 1..toString();
export const decimal = 1.5.toString();
declare const x: number;
export function identifier(): string { return x.toString(); }
`,
        // Empty bracketed lists carry the same pair of comment queries as non-empty ones in the
        // reference: a trailing query at the list start and a leading one at the list end. Only the
        // first existed here, so a comment on its own line inside `{` / `[` was dropped (r75).
        "f17-empty-list-comments.ts": `export const objOwnLine = {
    // own line inside an empty object
};
export const arrOwnLine = [
    // own line inside an empty array
];
export const objSameLine = { /* same line */ };
export const arrSameLine = [ /* same line */ ];
export const objPlain = {};
export const arrPlain = [];
declare function g(o: object): void;
declare function h(a: number[]): void;
export function callers() {
    g({
        // own line in a call argument
    });
    h([
    ]);
}
`,
        // A single-element array whose `[` shares the element line still follows the source for the
        // closing bracket: the array list format carries LFPreserveLines (but not LFMultiLine), so
        // `[{\n}\n]` breaks before `]` while `[{\n}]` stays joined (r76). The elision array `[,\n]`
        // belongs to the same rule.
        "f18-array-close-single-element.ts": `export const arrBreak = [{
        previewText: "foo"
    }
];
export const arrJoin = [{
        previewText: "foo"
    }];
export const arrBreak2 = [
    {
        previewText: "foo"
    }
];
export const arrElision = [,
];
`,
        // Parameter properties of a class nested inside a constructor body: the constructor of the
        // *outer* class is lowered for its field initializer, and the nested class's constructor
        // must be lowered too even though the nested class has no field initializers of its own.
        // Bailing out there dropped every `this.x = x` assignment (r77; measured on a real VS Code
        // file where a local `ResizeState` class lost all four assignments).
        "f19-local-class-parameter-properties.ts": `export class Outer1 {
    element = { flag: 1 };
    constructor(private x: number) {
        class Inner {
            constructor(readonly a: number, public b = false) { }
        }
        void new Inner(x, false);
    }
}
export class Outer2 {
    private _content = new Map<string, number>();
    constructor(
        private readonly editor: string,
        private readonly _storage: string,
    ) {
        class ResizeState {
            constructor(
                readonly persistedSize: string | undefined,
                public persistHeight = false,
            ) { }
        }
        void ResizeState;
        void this._content;
    }
}
`,
        // Parameter properties carry the accessibility modifiers, `readonly` and `override` in the
        // reference (ModifierFlagsParameterPropertyModifier). Missing `override` put its assignment
        // into the field-initializer group, so a derived constructor emitted it after every field
        // instead of right after `super()` (r79). The plain and base-class forms are controls.
        "f20-parameter-property-order.ts": `declare function mock<T>(): new (...args: unknown[]) => { policyData: T | null; onA: T | null; current: unknown };
declare class Emitter<T> { event: T | null; fire(x: unknown): void; }
export class ParamOrder extends mock<{ flag: boolean }>() {
    private readonly _a = new Emitter<{ flag: boolean } | null>();
    override readonly onA = this._a.event;
    override current: unknown = null;
    constructor(override policyData: { flag: boolean } | null, readonly plain: number, private tagged = "x") {
        super();
        void this.tagged;
    }
}
export class PlainOrder extends mock<{ flag: boolean }>() {
    private readonly _b = new Emitter<unknown>();
    constructor(readonly value: number) {
        super();
    }
}
export class BaseOrder {
    private readonly _c = new Emitter<unknown>();
    constructor(readonly value: number) { }
    read(): number { return this.value; }
}
`,
        "b.ts": header + `export type W = number;\nexport const w = 42;\n`,
    };
    for (const [name, content] of Object.entries(files)) write(`comment-shapes/src/${name}`, content);
    write("comment-shapes/tsconfig.json", tsconfig({
        strict: true, target: "ES2024", module: "nodenext", moduleResolution: "nodenext", types: [], rootDir: "src",
        outDir: "out", declaration: true,
    }, ["src/**/*.ts"]));
}

// ---- typescope: automatic type directive naming a scoped package that is not under @types.
// The secondary node_modules lookup must start from the config directory, not the process cwd;
// perf-verify runs this fixture from the fixtures root with `--project typescope`, so a
// cwd-anchored lookup fails with TS2688 and the byte gate turns red (r81 P0-1 regression pin).
{
    write("typescope/node_modules/@scope/pkg/package.json",
        JSON.stringify({ name: "@scope/pkg", version: "1.0.0", types: "index.d.ts" }, null, 2) + "\n");
    write("typescope/node_modules/@scope/pkg/index.d.ts",
        "declare const scopeGlobal: number;\ndeclare interface ScopeShape { value: number; }\n");
    write("typescope/src/a.ts", "export const v: number = scopeGlobal;\nexport const s: ScopeShape = { value: 1 };\n");
    write("typescope/tsconfig.json", tsconfig({
        strict: true, target: "es2022", module: "nodenext", moduleResolution: "nodenext", types: ["@scope/pkg"], rootDir: "src",
        noEmit: true,
    }, ["src/**/*.ts"]));
}

// ---- bigapp: 万文件级真实工程形状（r81 P0-2）。目的是让「万文件 + 多包 node_modules」这个
// 形态能在 CI 里复现：现有夹具最大 512 文件且没有包图，Program 的解析成本、check 的成员解析
// 与字面量族在该形态下全部不可见（r81 报告 §9）。形状：10,000 个源文件分布在 250 个目录
// （三层树）、500 个合成包（package.json types 字段 + index.d.ts）、每文件 2 个包导入 + 1 个
// 相对导入；全部 noEmit，输出稳定。
{
    const PACKAGES = 500, DIRECTORIES = 250, PER_DIRECTORY = 40;
    for (let p = 0; p < PACKAGES; p++) {
        write(`bigapp/node_modules/pkg${p}/package.json`,
            JSON.stringify({ name: `pkg${p}`, version: "1.0.0", types: "index.d.ts" }) + "\n");
        write(`bigapp/node_modules/pkg${p}/index.d.ts`,
            `export interface Shape${p} { value: number; next?: Shape${p}; }\nexport declare function make${p}(seed: number): Shape${p};\n`);
    }
    for (let d = 0; d < DIRECTORIES; d++) {
        const path = `bigapp/src/area${d % 25}/group${d}`;
        write(`${path}/base.ts`, `export function base(seed: number): number { return seed + ${d}; }\n`);
        for (let f = 0; f < PER_DIRECTORY; f++) {
            const a = (d * 7 + f * 3) % PACKAGES;
            write(`${path}/f${f}.ts`,
                `import { make${a}, type Shape${a} } from "pkg${a}";\n`
                + `import { base } from "./base";\n`
                + `export interface Local${f} { kind: string; value: number; shape: Shape${a}; }\n`
                + `export function use${f}(seed: number): number {\n`
                + `  const shape: Shape${a} = make${a}(seed);\n`
                + `  const local: Local${f} = { kind: "k", value: base(seed), shape };\n`
                + `  const mapped: Record<string, number> = { a: local.value, b: shape.value };\n`
                + `  for (const key of Object.keys(mapped)) {\n`
                + `    if (mapped[key] > seed) return mapped[key] + local.value;\n`
                + `  }\n`
                + `  return shape.value + local.value;\n`
                + `}\n`);
        }
    }
    write("bigapp/tsconfig.json", tsconfig({
        strict: true, target: "es2022", module: "nodenext", moduleResolution: "nodenext", types: [], rootDir: "src",
        noEmit: true,
    }, ["src/**/*.ts"]));
}

console.log(`fixtures generated at ${fixtures}`);