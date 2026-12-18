# r106：重启后 P0 复测、15 夹具门禁与 P3 目标夹具/探针（含 C5 缓存）

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-18 ｜ 轮次: r106 ｜ 主题: p0-p3-restart
> 基线：r105-final（`6079fd8`，分支 `perf/r95-extreme`）；产物：`built/r106-final`。
> 测量协议：`docs/csharp-perf-method.md`；21 负载对照 tsrs PGO：`built/perf-r92/pkgs/tsrs-pgo/lib/tsrs.exe`（sha256 `6c0599e6…`）。

## 1. 结论

1. **P0 G0 仍未通过**：重启后控制组多次尝试 p95 为 **16.03%～50.04%**（8 次控制批 + 21 负载批），均高于 10% 门槛；外部 CPU 活动来自 ZCode 渲染/代理进程、其他工作区 `dotnet test`/MSBuild、TGitCache/Nexus.API 等。耗时结论一律只作方向，不宣告为收益。
2. **P0 21 负载重测（方向性）**：r105-final 对 tsrs PGO，15 对交替，控制组 p95 **16.03%**；全部 21 项 geomean（本仓÷tsrs）为 **1.3676**，较 r93 锚点 **1.4189** 改善 **3.62%**，追平仍需总体再降 **26.88%**。分组：启动 1.2244、medium 族 1.4614、tiny-files 族 1.1050、project-references 1.3764；huge-file 2.200、medium-checkers-1 2.048。逐对产物断言通过（退出码/stdout/发射文件哈希一致）。
3. **P0 25 夹具**：历史脚本（`built/epsl-a1-bytecheck.mjs`/`r28-bytecheck.mjs` 等）与夹具集已不在仓内且 git 历史未收录（被忽略的 `built/` 清理后不可恢复）。本轮将 `perf-verify.mjs` 增加 `--all`，覆盖仓内全部 **15 夹具**（补 `bigapp/editbig/genericdeep/inc512/mapped1`，noEmit 项用 `--listFiles` 纳入 stdout 哈希），生成 `r93-base-all` 基线；`r106-final-all` 结果 **`BYTECHECK-OK (r93-base-all == r106-final-all)`（15/15）**。仍不声称 25/25。
4. **P0 增量门禁**：`INCREMENTAL-OK (r93-base-inc == r106-inc)`（4 轮、128 产物、buildinfo 12695 B）。
5. **P3 C5 已立项并落地**：新建 exports-heavy 目标夹具（64 文件、20 个包 subpath exports、3072 个内联 `import("pkg/mX")` 说明符）；探针测得 `GetModuleSpecifiers` 调用 3072 次、唯一键 64 个、**重复率 97.9%**。在 `ModuleSpecifierGenerator.ForFile` 增加结果 memo（键覆盖 source/target/Relative/Ending/mode/forAutoImport，跳过带 `Excluded` 谓词的调用，上限 16384 条，命中前检查取消）。exports-heavy AOT 确定性分配 3 次中位 **133,076,016→121,869,080 B（−11,206,936 B，−8.42%）**，Transform 中位 0.155→0.132 s（方向性），产物逐字节无差异。标准夹具分配在噪声内（medium +0.009%、huge +0.005%、declarations +0.067%）。
6. **P3 N4/N5/C8 已建夹具并评估，均未达立项门槛**：
   - N4（discriminant-heavy，20 变体联合、16 文件、960 对象字面量 + 960 if/switch）：探针测得 `KeyAsync` 43,200 次中 43,199 次命中缓存（仅 1 次计算候选属性扫描 1 个属性、`MapAsync` 1 次解析 20 属性），`PropertyAsync` 40,320 次中 40,319 次命中缓存；N4 路径约 21 ms / 诊断总 1.3 s（探针口径约 1.6%），远低于 ≥10% 门槛 → 不立项。
   - N5（declaration-heavy，64 文件×50 组 interface/alias/class/function、declarationMap true，AOT 分配 465,715,576 B）：`--diagnostics` 单次 Check 0.673 s / Emit 0.731 s / Transform 0.358 s / Print 0.494 s（含统计开销、噪声窗口，仅定位用）。源码核查：可见性查询已是纯布尔不格式化名称；声明 source map 仅在 `declarationMap` 时创建；重复 module-specifier 工作已由 C5 memo 覆盖；raw map 为每次 print 局部变量；声明诊断并行路径只用于 NoEmit/NoEmitOnError。未发现 ≥3% 的单一死工作子项，本轮不实施。
   - C8（clean 64 文件、errdense-clean 200 文件）：探针测得 clean 侧诊断后处理 0.42 ms / 0.61 ms（池尾 0.08/0.09 ms），errdense 错误侧 7.32 ms；clean 侧低于 ≥1 ms 门槛 → 不立项。
7. **P3 C2 / 表示层 / 构建形态**：C2 跨文件 print/write 流水线需拆分 `FileEmitter`、诊断快照、按 index 合并与取消回滚；G0 仍未过（16%～50%），按 r94 方案 G0 出口不进入 C2 原型，无代码改动。表示层单子图原型：r105 后差距 1.3676 仍 >1.15，已满足重新裁决条件，但 r90 全量重写失败教训与 1～2 周隔离原型成本需要用户明确裁决是否重开，本轮未改表示层。构建形态：NativeAOT 无静态 PGO/BOLT，32 位句柄需完整表示层重写，当前约束下无新动作。
8. **门禁**：Release 0/0；10 夹具 `BYTECHECK-OK (r93-base-fixed == r106-final)`；15 夹具 `BYTECHECK-OK (r93-base-all == r106-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc == r106-inc)`；safety **96/96** + content-mappers exit 0；架构 `169 edges / 305 public types`。

## 2. 21 负载对 tsrs PGO（方向性；控制组 p95 16.03%）

比值为“本仓 ÷ tsrs”（`go`=本仓 `r105-final`，`csharp`=tsrs PGO；大于 1 表示本仓更慢）。15 对交替、3 预热、`--server-gc`；原始汇总 `built/perf-r105/AB-r105-vs-tsrs-pgo/summary.json`。

| 负载 | 本仓 ms | tsrs ms | 本仓/tsrs | 95% CI | RSS 本仓/tsrs MiB |
| --- | ---: | ---: | ---: | --- | --- |
| version | 56.81 | 49.94 | 1.137 | [1.092, 1.181] | 12.4 / 5.2 |
| empty-project | 63.00 | 51.37 | 1.227 | [1.204, 1.248] | 16.7 / 8.7 |
| small-first-diagnostic | 72.63 | 55.21 | 1.316 | [1.290, 1.348] | 22.6 / 12.8 |
| medium | 127.58 | 96.68 | 1.320 | [1.251, 1.372] | 66.9 / 28.3 |
| declarations | 107.14 | 81.47 | 1.315 | [1.237, 1.358] | 61.7 / 26.8 |
| tiny-files | 301.07 | 265.09 | 1.136 | [1.099, 1.168] | 52.1 / 37.1 |
| huge-file | 491.15 | 223.30 | 2.200 | [2.116, 2.303] | 254.1 / 81.0 |
| host-paths | 75.29 | 55.41 | 1.359 | [1.328, 1.448] | 23.7 / 13.6 |
| tiny-files-noemit | 111.54 | 112.72 | 0.990 | [0.961, 1.022] | 40.2 / 20.1 |
| tiny-files-noemit-on-error | 311.31 | 259.30 | 1.201 | [1.122, 1.260] | 59.0 / 37.3 |
| tiny-files-incremental-edit | 294.98 | 266.15 | 1.108 | [1.029, 1.155] | 56.3 / 38.9 |
| medium-checkers-1 | 202.68 | 98.94 | 2.048 | [1.992, 2.153] | 64.1 / 26.3 |
| medium-checkers-2 | 162.00 | 98.74 | 1.641 | [1.588, 1.710] | 64.4 / 27.5 |
| medium-checkers-4 | 134.93 | 94.00 | 1.435 | [1.366, 1.489] | 65.3 / 28.3 |
| medium-checkers-8 | 127.81 | 97.56 | 1.310 | [1.230, 1.407] | 67.0 / 30.3 |
| medium-256m-heap-setting | 124.87 | 96.22 | 1.298 | [1.268, 1.371] | 67.0 / 28.3 |
| project-references-clean | 94.88 | 66.96 | 1.417 | [1.355, 1.511] | 26.0 / 16.0 |
| project-references-noop | 72.22 | 53.26 | 1.356 | [1.312, 1.397] | 15.6 / 6.5 |
| project-references-implementation | 84.50 | 62.76 | 1.346 | [1.297, 1.403] | 23.9 / 15.3 |
| project-references-declaration | 88.08 | 62.76 | 1.404 | [1.383, 1.496] | 26.8 / 16.4 |
| project-references-config | 79.73 | 59.33 | 1.344 | [1.329, 1.369] | 23.5 / 15.1 |
| project-references-package | 90.59 | 65.00 | 1.394 | [1.376, 1.431] | 24.6 / 14.9 |

分组 geomean（本仓/tsrs）：启动 3 项 1.2244、medium 族 7 项 1.4614、tiny-files 族 3 项 1.1050、project-references 6 项 1.3764、全部 21 项 **1.3676**。r93 同口径为 1.4189；改善 3.62%，追平仍需再降 26.88%。

G0 控制组记录（同批次同二进制，15 对）：`control-g0-1..8` p95 = 49.31% / 25.52% / 34.39% / 18.06% / 35.12% / 46.94% / 41.22% / 50.04%；21 负载批控制组 p95 = 16.03%。**未达 G0 ≤10%，因此 §2 全部数值只作方向性参考，不构成超越/回退结论。**

## 3. P3 目标夹具与 C5 实现

- 夹具生成器入库：`csharp/tools/perf-p3-fixtures.mjs`（默认输出 `built/csharp/p3-fixtures`），生成 exports-heavy、declaration-heavy、discriminant-heavy、clean 四个负载；本轮探针夹具与 `--directory .ai/scratch/p3-fixtures-v3` 生成结果一致。
- C5 改动：`csharp/src/TypeScript.Compiler/Resolution/ModuleSpecifierGenerator.cs` 的 `ForFile` 增加 `forFileCache`（`ForFileKey(Source, Target, Relative, Ending, Mode, ForAutoImport)`；`Excluded != null` 不缓存；容量上限 16384；命中前 `cancellation.ThrowIfCancellationRequested()`）。`Program` 既有 `moduleSpecifierGate` 锁保证缓存访问串行。
- exports-heavy 对比（AOT，3 次交替，同产物）：

| 指标 | r105-final | r106-final | 变化 |
| --- | ---: | ---: | ---: |
| CLR allocated bytes（中位） | 133,076,016 | **121,869,080** | **−11,206,936（−8.42%）** |
| Transform time（诊断口径中位） | 0.155 s | 0.132 s | −14.8%（方向性） |
| Total time（诊断口径中位） | 0.387 s | 0.345 s | −10.8%（方向性） |
| 产物 | — | — | `EXPORTS-DIFF-NONE` |

- 标准夹具确定性分配（3 次中位，r105→r106）：medium 46,933,600→46,937,944（+0.009%）、huge 251,875,840→251,887,272（+0.005%）、declarations 41,116,920→41,144,472（+0.067%），均在噪声级；Types/Symbols/Instantiations 不变。

## 4. 验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r106-final`） | `BYTECHECK-OK (r93-base-fixed == r106-final)` |
| 15 夹具逐字节（`--all`，`r106-final-all`） | `BYTECHECK-OK (r93-base-all == r106-final-all)`（含 bigapp/editbig/genericdeep/inc512/mapped1） |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc == r106-inc)` |
| safety 96 flags | **96/96 pass**，content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 21 负载对 tsrs PGO | 见 §2；控制组 p95 16.03%，仅方向性 |
| C5 exports-heavy | 见 §3；`EXPORTS-DIFF-NONE` |

```sh
# r106 构建/发布
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r106-final
cd ..

# 10 / 15 夹具与增量门禁
node csharp/tools/perf-verify.mjs --label r106-final --binary built/r106-final --compare r93-base-fixed
node csharp/tools/perf-verify.mjs --label r93-base-all --binary built/r92-current --all
node csharp/tools/perf-verify.mjs --label r106-final-all --binary built/r106-final --compare r93-base-all --all
node csharp/tools/perf-verify-incremental.mjs --label r106-inc --binary built/r106-final --compare r93-base-inc
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs

# 21 负载对 tsrs PGO（控制组噪声高，只作方向）
node csharp/tools/performance-cli-local.mjs \
  --manifest built/perf-r92/manifest-tsrs-pgo.json \
  --go-executable built/r105-final/tsgo-cs.exe \
  --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r105/AB-r105-vs-tsrs-pgo

# P3 夹具
node csharp/tools/perf-p3-fixtures.mjs --directory .ai/scratch/p3-fixtures-v3
```

## 5. 剩余与阻塞

- **P0**：25 夹具历史脚本/夹具集仍缺失（现以 15/15 全夹具门禁替代并明确区分，不冒充 25/25）；G0 控制组 p95 16.03%～50.04% 未过；21 负载需在安静窗口复测确认方向。
- **P3**：C5 已落地；N4/N5/C8 已建夹具并给出低于门槛证据；C2 受 G0 门禁阻塞；表示层单子图原型需用户裁决是否重开（差距 1.3676 >1.15，r90 教训）；构建形态无当前工具链下的新动作。
- **Git**：r98～r105 已提交（`de04752`/`9884980`/`2f471a8`/`6079fd8`），未推送；r106 的 C5/门禁工具/报告待提交。
