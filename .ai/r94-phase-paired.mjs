// r94 C2 相位配对测量：同一二进制、环境变量选臂、每轮全新夹具副本、逐对交替。
// 读 --extendedDiagnostics 的 phase:emitTotal（emit 相位墙钟），不使用逐文件求和的
// "Emit time (summed)" 当预算（后者是前者的 4~5 倍，见 r54 报告 §3）。
// 用法：
//   node .ai/scratch/r94-phase-paired.mjs --fixture medium --binary <dir> --checkers 1 \
//     --env-a TSHARP_PRINT_PIPELINE=inline --env-b TSHARP_PRINT_PIPELINE=worker --samples 15
// 当 env-a 与 env-b 相同时退化为控制组，输出 p95RelativePairDifference。
import { cpSync, mkdirSync, writeFileSync } from "node:fs";
import { spawnSync } from "node:child_process";
import path from "node:path";
import { fileURLToPath } from "node:url";

const argv = process.argv.slice(2);
const option = (name, fallback) => {
    const i = argv.indexOf(name);
    return i < 0 ? fallback : argv[i + 1];
};
const parseEnv = text => Object.fromEntries((text || "").split(",").filter(Boolean).map(pair => {
    const i = pair.indexOf("=");
    if (i <= 0) throw new Error(`Invalid env entry: ${pair}`);
    return [pair.slice(0, i), pair.slice(i + 1)];
}));

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../..");
const fixture = option("--fixture", "medium");
const binary = path.resolve(option("--binary"));
const checkers = option("--checkers", "1");
const samples = Number(option("--samples", "15"));
const warmups = Number(option("--warmups", "3"));
const envA = parseEnv(option("--env-a", ""));
const envB = parseEnv(option("--env-b", ""));
const directory = path.resolve(option("--directory", path.join(root, ".ai/scratch/r94-phase")));
const fixtureRoot = path.join(root, "built/csharp/perf-fresh/fixtures", fixture);
const exe = path.join(binary, "lib", process.platform === "win32" ? "tsgo-cs.exe" : "tsgo-cs");

const percentile = (values, fraction) => values.toSorted((a, b) => a - b)[Math.max(0, Math.ceil(values.length * fraction) - 1)];
const median = values => percentile(values, 0.5);
const pickSeconds = (text, key) => {
    const match = new RegExp(`^${key}:\\s+([\\d.]+)s`, "m").exec(text);
    if (!match) throw new Error(`Missing diagnostic line: ${key}`);
    return Number(match[1]);
};

function run(iteration, arm, extraEnv) {
    const folder = path.join(directory, `${arm}-${iteration}`);
    mkdirSync(folder, { recursive: true });
    // 只复制源码与配置，不复制上次运行留下的 out/ 与 tsbuildinfo，否则 check/emit 被增量跳过。
    cpSync(path.join(fixtureRoot, "src"), path.join(folder, "src"), { recursive: true, force: true });
    cpSync(path.join(fixtureRoot, "tsconfig.json"), path.join(folder, "tsconfig.json"), { force: true });
    const result = spawnSync(exe, ["--project", ".", "--pretty", "false", "--checkers", checkers, "--extendedDiagnostics"], {
        cwd: path.resolve(folder),
        env: { ...process.env, DOTNET_gcServer: "0", DOTNET_gcgen0size: "0x400000", DOTNET_GCLOHThreshold: "1000000", ...extraEnv },
        windowsHide: true,
        encoding: "utf8",
        maxBuffer: 64 * 1024 * 1024,
    });
    if (result.status !== 0) throw new Error(`${arm} ${iteration}: exit ${result.status}\nerror=${result.error?.message}\n${result.stderr}`);
    const checkTime = pickSeconds(result.stdout, "Check time \\(summed\\)");
    if (checkTime <= 0) throw new Error(`${arm} ${iteration}: check skipped (fake fast sample)`);
    return {
        emitTotal: pickSeconds(result.stdout, "phase:emitTotal"),
        emitSummed: pickSeconds(result.stdout, "Emit time \\(summed\\)"),
        transform: pickSeconds(result.stdout, "Transform time \\(summed\\)"),
        print: pickSeconds(result.stdout, "Print time \\(summed\\)"),
        check: checkTime,
        total: pickSeconds(result.stdout, "Total time"),
    };
}

const pairs = [];
for (let iteration = -warmups; pairs.length < samples; iteration++) {
    const first = iteration % 2 === 0 ? "a" : "b";
    const second = first === "a" ? "b" : "a";
    const one = run(iteration, first, first === "a" ? envA : envB);
    const two = run(iteration, second, second === "a" ? envA : envB);
    pairs.push({ a: first === "a" ? one : two, b: first === "b" ? one : two });
    if (iteration >= 0 && pairs.length % 5 === 0) console.error(`pair ${pairs.length}/${samples}`);
}

const summarize = key => {
    const a = pairs.map(p => p.a[key]), b = pairs.map(p => p.b[key]);
    const ratios = pairs.map(p => p.b[key] / p.a[key]);
    return {
        aMedian: median(a), bMedian: median(b),
        ratio: median(b) / median(a),
        ci95: [percentile(ratios, 0.025), percentile(ratios, 0.975)],
        p95RelativePairDifference: percentile(pairs.map(p => Math.abs(p.b[key] - p.a[key]) / p.a[key]), 0.95),
    };
};

const summary = {
    fixture, binary, checkers, samples, warmups, envA, envB,
    emitTotal: summarize("emitTotal"),
    emitSummed: summarize("emitSummed"),
    print: summarize("print"),
    transform: summarize("transform"),
    check: summarize("check"),
    total: summarize("total"),
    pairs,
};
mkdirSync(directory, { recursive: true });
writeFileSync(path.join(directory, "summary.json"), JSON.stringify(summary, null, 2));
const fmt = s => `${s.aMedian.toFixed(4)} -> ${s.bMedian.toFixed(4)} ratio ${s.ratio.toFixed(4)} CI [${s.ci95[0].toFixed(3)}, ${s.ci95[1].toFixed(3)}] p95diff ${(s.p95RelativePairDifference * 100).toFixed(2)}%`;
console.log(`phase:emitTotal  ${fmt(summary.emitTotal)}`);
console.log(`print summed     ${fmt(summary.print)}`);
console.log(`transform summed ${fmt(summary.transform)}`);
console.log(`total            ${fmt(summary.total)}`);
console.log(`summary: ${path.join(directory, "summary.json")}`);
