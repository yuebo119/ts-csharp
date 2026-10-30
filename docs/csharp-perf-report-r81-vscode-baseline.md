# VS Code 万文件四方基准与分配普查（r81 基线，2026-10-27 本机实测）

> **元数据** ｜ 类型: report ｜ 日期: 2026-10-27 ｜ 轮次: r81-baseline ｜ 主题: large-project-4way
> 本文是 `docs/csharp-perf-plan-r81-large-project.md` 的测量依据；取代 r66 四方表的 VS Code 部分（该表本仓节点为 r66f，本轮节点为 HEAD `52d0317`）。
> 负载：`C:\dev\GitHub\vscode`（main 检出），`src/tsconfig.json`，11,888 文件参与、4,247,271 行、222 MB。
> 机器：Ryzen 9 8945HX 16C/32T。

## 0 实现与口径

| 实现 | 版本 | 来源 | 形态 | 位置 |
| --- | --- | --- | --- | --- |
| 本仓 HEAD | 7.1.0-dev | `52d0317`（r80） | NativeAOT + ServerGC + DATAS off，noembed | `built/perf-head-r80/` |
| Go 参考 | 7.1.0-dev | microsoft/TypeScript `6ed638d3a5`（r38 锚） | go1.27.3 重建，`-tags=noembed -trimpath` | `built/perf-go/` |
| tsc7-cs | 7.1.0-dev | hozuki `107ded1` | NativeAOT 内嵌 | `built/perf-tsc7cs/` |
| tsrs | 7.1.0-beta | oxc-project `0.19.0-ts7.1.0-beta`（2026-10-25 构建） | cargo release 内嵌 | `C:\dev\GitHub\tsrs\target\release\tsrs.exe` |

口径与披露：

1. 本仓加 `--types mocha,semver,sinon,winreg`。项目原 `types` 含 `@webgpu/types`，本仓解析失败（TS2688）并连带整体跳过语义检查（as-is 9.4 s、1 条诊断），覆盖后检查真实执行。**该缺口本身登记为 r81 P0-1。**
2. Go 二进制为今日用 go1.27.3 重建，sha256 前缀 `c54ed3e5`，与 r38 锚构建（go1.27.1）不同源；行为对齐验证见 §1 与 §2 的对照结论。
3. noEmit 为三轮轮转取中位（`run-bench.ps1`：Stopwatch 墙钟 + 100 ms 轮询 PeakWorkingSet64）；emit 为单次。绝对耗时带机器态漂移，本轮内四方同批可比。
4. 本仓相位数字来自 `--extendedDiagnostics` 口径，含统计设施自身开销（r56 §5：Total 读数偏大约 28%）；相位用于结构分解，对外墙钟取 §1/§2 的干净口径。

## 1 noEmit 全量类型检查（三轮中位）

| 实现 | 墙钟 | 对 Go 比值 | 峰值 RSS | 诊断错误行 |
| --- | ---: | ---: | ---: | ---: |
| tsrs | 2.05 s | **0.165** | 3,620 MB | 10（与 Go 同集合） |
| Go 参考 | 12.45 s | 1.000 | 9,451 MB | 10 |
| tsc7-cs | 19.57 s | 1.573 | 12,462 MB | 16（多 6 条，代码族 TS2719/2416/2322/2304） |
| 本仓 HEAD | 32.74 s | **2.633** | 13,259 MB | 133（注记见 §5） |

三轮原始值：本仓 38.61 / 31.95 / 32.74；Go 13.16 / 12.45 / 11.81；tsc7-cs 22.49 / 18.13 / 19.57；tsrs 2.14 / 2.02 / 2.05。本仓对 tsrs 差距约 16 倍。

## 2 emit 完整编译（单次，各自独立 outDir）

| 实现 | 墙钟 | 产物 | 对 Go 逐文件哈希 |
| --- | ---: | --- | --- |
| tsrs | 3.84 s | 10,818 文件 / 174,346,692 B | 全等 |
| Go 参考 | 16.67 s | 10,818 / 174,346,692 B | 基准 |
| tsc7-cs | 25.54 s | 10,818 / 174,346,692 B | 全等 |
| 本仓 HEAD | 40.85 s | 10,818 / **174,346,606 B** | **10,817 全等，差 1**（`vs/workbench/api/common/extHostDiagnostics.js`，r80 归档的参考实现重复发射分歧） |

对照 r66 表：Go emit 16,295 ms / 174,346,692 B，本仓 46,237 ms；本轮 Go 重建件字节数与 r66 完全一致，本仓从 46.2 s 推进到 40.85 s，差异文件数从 124 降到 1（r64 至 r79 序列的累积成果在万文件负载上的兑现）。

## 3 本仓 HEAD 相位分解

noEmit 口径（`--extendedDiagnostics`）：Config 0.22~0.30 s；Program 8.55~9.60 s；Check summed 155~171 s；Total（diag 口径）40~44 s；GC 停顿 6.7~6.9 s；存活堆 10.33 GB；进程分配 44.6 GB。

check 墙钟推算（干净口径 Total 32.74 s 减 Config 与 Program）约 24 s，8 checker 并行效率约 6.5 倍。`--checkers 16`（diag 口径）Total 37.60 s 对默认 8 的 39.96 s，即 −5.9%，check summed +66%。

emit 口径（`--extendedDiagnostics`）：Config 0.30 s；Program 9.48 s；Check summed 156.9 s；Emit summed 64.5 s（Print 31.98 s / Transform 32.36 s）；Total（diag 口径）49.40 s；GC 7.23 s；分配 56.3 GB。emit 对干净墙钟的净贡献约 8 s。

对照 tsrs（2.05 s 完成同一负载）：本仓 Program 单项即 4.2 倍于 tsrs 全部工作。

## 4 分配普查（noEmit，Own 口径合计 27.24 GB）

| 站点 | Own 分配 | 占 Own 合计 | 调用数 | 均值 |
| --- | ---: | ---: | ---: | ---: |
| objectCheckExpr | 7.99 GB | 29.3% | 1,805,778 | 4.4 KB |
| resolveMembers | 4.22 GB | 15.5% | 1,397,770 | 3.0 KB |
| relationRelated | 3.95 GB | 14.5% | 17,748,730 | 222 B |
| variableType | 2.21 GB | 8.1% | 1,458,167 | 1.5 KB |
| symbolTypesGet | 1.52 GB | 5.6% | 31,449,145 | 48 B |
| objectLiteral | 0.89 GB | 3.3% | 487,576 | 1.8 KB |
| recStamp | 0.87 GB | 3.2% | 2,530,756 | 345 B |

与 r35 普查（真实工程 291 文件，字面量族占 check 7.7%）相比，对象字面量检查族在万文件规模上升为第一大独占分配族：objectCheckExpr 加 mutableConst（0.56 GB，调用数与 objectCheckExpr 完全相同）加 objectLiteral 加 objectProperty/book 合计约 10.3 GB，占 Own 合计约 38%。resolveMembers 按均值 3.0 KB/次、139.8 万次成为第二族，在 r46 的小规模榜上未进前十二。

Inclusive 侧（跨调用重复计入，仅供定位不分账）：relationCompare 33.6 GB、checkerRelated 33.2 GB、relRecurse 31.3 GB、recStamp 30.9 GB，四者仍是 inclusive 主体，与 r46 排序一致。

纪律注记（r59 §1 延续）：并行相位分配为多 checker 重叠求和，绝对值不可用于立项分账；本文只用族间占比。

## 5 口径更正与诊断注记

1. **Config 相位更正**：2026-10-27 上午的探针在 `built/perf-latest/tsgo-cs.exe`（其行为早于 r58 修复）上测得 Config 17.6~19.9 s、目录枚举约 1.7 ms/目录、每匹配文件约 1 ms 超线性，并据此把 config 列为头号优化项。**HEAD 实测 Config 0.219 s，该问题已由 r58 三个提交（92e21e2 / da6d4e1 / d97d935）修复，勿再立项。** 旧探针数据保留在 `.ai/scratch/vscode-scale/`，仅作修复效果旁证（17.6 s 到 0.22 s）。
2. 上午的另一疑点「发布表 35.4 s 未跑完整检查」不成立：HEAD 完整检查三轮 31.9~38.6 s 与发布值一致，疑点撤销。
3. 诊断 133 条中至少 29 条（TS2304 的 TrustedType / GPU / FileSystemHandle 族）来自 `--types` 覆盖丢掉三个类型包，属测量手段引入；发布口径（类型包齐备）为 49 条对 10 条，多报三族已在 r65 归因未实施，登记为独立正确性线。
4. 存活堆 10.33 GB 对 tsrs 峰值 RSS 3.62 GB；本仓分配率约 44.6 GB/次运行（emit 口径 56.3 GB）。r34 的「GC 不在关键路径」（291 文件规模）与 r57 的「类型图 16 MiB 常驻 L3」（同规模）在万文件形态不适用，见 plan §5。

## 6 复现

```sh
bash .ai/scratch/vscode-scale/bench-rounds.sh     # noEmit 四方三轮
bash .ai/scratch/vscode-scale/bench-emit.sh       # emit 四方 + 本仓相位
node .ai/scratch/vscode-scale/compare-emit.mjs    # 产物哈希对比
built/perf-head-r80/tsc.exe -p C:/dev/GitHub/vscode/src/tsconfig.json --noEmit \
  --extendedDiagnostics --types mocha,semver,sinon,winreg
```

## 7 补充测量（同日，r81 plan v2 的输入）

### 7.1 Go 参考同工程相位（`--extendedDiagnostics`，单次）

| 相位 | Go 参考 |
| --- | ---: |
| Config | 0.264 s |
| Parse | 2.496 s |
| Bind | 0.217 s |
| Check | 10.051 s |
| Total | 13.119 s |
| 存活内存 / 分配次数 | 8.31 GB / 48.1M |
| Types / Instantiations / Symbols | 4.34M / 6.06M / 13.38M（计数口径与本仓不同，不并排比较） |

相位语义未逐项对齐（Go 的 Parse 相位墙钟按 tsc 惯例含其程序构造与解析），作量级对照。差距分解（干净口径 32.74 − 12.45 = 20.29 s）：check 墙钟差 13.9 s（69%）+ Program 差 5.9 s（29%）。

### 7.2 解析槽位探针（本仓 HEAD，`TSHARP_PARSE_CONCURRENCY`，单次）

| 槽位 | Program | parse summed | bind summed | Total |
| ---: | ---: | ---: | ---: | ---: |
| 2 | 11.587 s | 4.923 s | 2.561 s | 46.245 s |
| 4（默认，四样本） | 8.23~9.60 s | 5.383 s | 2.834 s | 40~44.4 s |
| 8 | 9.419 s | 6.800 s | 3.528 s | 44.892 s |

读数：4 槽已是拐点，8 槽无墙钟收益且 parse summed +26%；Program 残余（8.5 s 对 parse+bind 流水线理想值约 2.05 s）约 6.5 s 不在 parse/bind 吞吐里。r33 的 4 槽结论外推到万文件成立（ledger 已入账防重开）。

## 8 P0-1 修复后的基线重锚（2026-10-27 晚，取代 §1 的本仓读数与 §5 注记 3）

**修复**：`CompilerProgram.BuildGraph` 拼自动类型指令的合成包含文件时用了进程 cwd，参考实现取配置文件目录（`tsc/internal/compiler/fileloader.go:280`）。`-p` 指向他处时次级 node_modules 查找从错误祖先链开始，`types` 里的非 @types 包（`@webgpu/types`、`trusted-types`）报 TS2688；全局诊断存在会整体跳过语义检查（实测 Check 0.000 s、1 条诊断）。修法 = `config.FileName` 非空时用其目录，否则退回 cwd。提交 `91ef551`。

**验证**：探针工程 trace 显示 `@webgpu/types` 经其 package.json `types` 字段解析成功（Go 参考同探针同样能解析，且同样对 DOM 重复声明报 TS2300，属固有冲突，VS Code 用 skipLibCheck 规避）；VS Code 原 `src/tsconfig.json` 直跑出 **49 条诊断**（此前 1 条），检查真实执行。门禁：build 0/0、safety 95/96 ⊆ 基线、bytecheck 同目录换二进制后 gate-pre == gate-post；新增 `typescope` 夹具，pre 二进制对该夹具 exit 0→2 DIFF、post 通过（灵敏度已验证）。

**新基线（原 tsconfig，三轮干净口径）**：

| 项 | 读数 |
| --- | --- |
| 墙钟（三轮） | 37.32 / 37.04 / 38.03 s，中位 **37.04 s** |
| 峰值 RSS | 15,634 / 13,594 / 13,134 MB |
| 诊断错误行 | 49（与 r66 发布口径一致） |
| 对 Go 12.45 s / tsrs 2.05 s | **2.97× / 18.1×** |
| 相位（diag 单次） | Config 0.70、Program 9.2~12.1、Check summed 155~177、GC 6.4~7.4 s、存活堆 10.33 GB、分配 44.5 GB |

**口径作废**：§1 的 32.74 s / 2.633× / 16× 是用 `--types mocha,semver,sinon,winreg` 覆盖掉三个类型包的结果，不是完整类型检查的读数；对外比值与预算锚改用本节的 37.04 s / 2.97× / 18.1×。发布表 r66 的 35.4 s（49 条诊断）与本轮同口径，二者一致。

## 9 P0-3 Program 分段结论（同日探针，量后回退）

探针形态：`TSHARP_R81_PROBE=1` 闸门下的 Interlocked 计数器（`CompilerProgram` 临时字段），输出 roots / apply / order / prepare / slot / lookups / await 七项。原始输出保留在 `.ai/scratch/vscode-scale/r81-probe4.txt`。

| 分段 | 读数（summed） | 结论 |
| --- | ---: | --- |
| 根枚举（11,888 次 RootPath） | 3 ms | 可忽略 |
| 串行发布 apply 段（resolutions/dependencies/files.Add） | 71~241 ms | 可忽略 |
| 图排序与 reasons 合并（DFS + orderedReasons + spellings） | 0 ms | 不是瓶颈（O(n²) 疑点排除） |
| `await entry.Prepared`（发布循环阻塞） | 1.6~1.8 s | 小 |
| resolve 槽位等待 | 250 s summed（均值 21 ms/任务） | 排队严重，见下 |
| import 解析本体（lookups） | 9.15 s summed | 最大单块 |
| parse + bind | 5.6 + 3.0 s summed | 第二块 |
| Program 墙钟 | 9.2~9.3 s | — |

**推论**：Program 的工作量总和（parse 5.6 + bind 3.0 + lookups 9.2 ≈ 17.8 s）在 4 槽下只兑现 1.9 倍并行（墙钟 9.3 s）；槽位加到 8 时求和膨胀、墙钟不动（§7.2），说明吞吐受共享资源限制，不是任务排队或串行段。按约 4.5 万次 lookup 折算均值约 200 µs，解析本体是 P1 的第一靶点，parse/bind 第二。**P1 的候选从「resolve 等待 / 发布失配」改判为「解析每次调用的成本」**，发布循环与图排序按数据排除。

**单线程口径补测**（`--singleThreaded`）：Program 19.114 s（parse 4.635 + bind 1.801），即解析本体约 11~12 s 的串行工作；4 槽只兑现 2.2 倍并行。另两条假设同批证伪：线程池饥饿（`DOTNET_ThreadPool_MinThreads=64` 后 Program 8.78→8.34 s，噪声内）与 GC 通道（`DOTNET_GCgen0size` 64/256 MB 两档 Program 8.77/8.53 s，无响应）。

## 10 P2-1 checker 数按规模分级（已实施，裁决项 A 的落地）

改动（`CheckerPool.DefaultCheckerCountFor`）：文件数 ≥5,000 走 `Clamp(ProcessorCount/2, 8, 16)`，否则维持旧的 `Clamp(ProcessorCount/4, 4, 8)`；`--checkers` 显式覆盖仍优先。阈值 5,000 是暂定值（1k/5k/10k 三点配对未做）。

**配对 A/B（同会话交替三轮，干净口径，VS Code 原 tsconfig）**：

| 轮 | 8 checker | 16 checker | 比值 |
| ---: | ---: | ---: | ---: |
| 1 | 32.73 s | 29.61 s | 0.905 |
| 2 | 31.33 s | 30.74 s | 0.981 |
| 3 | 31.88 s | 29.00 s | 0.910 |
| 中位 | 31.88 s | 29.61 s | **0.910（−9.0%，3/3 同向）** |

峰值 RSS：8 checker 11.6~11.7 GB，16 checker 12.7~14.0 GB，三对全部更高。**该代价击穿了 r81 方案的「峰值 RSS 不回归超过 5%」硬约束**（会话内 RSS 单臂方差本身有 11.6~15.6 GB 的跨度，10~20% 的结论只在配对同向意义上成立）。处置：按阶段目标（墙钟优先）先接受，回退一行即可（`DefaultCheckerCountFor` 改回 `DefaultCheckerCount`，或运行期 `--checkers 8`）；该例外需用户追认（裁决项 A），若否决则按退化路径把墙钟目标上调 2 s。

门禁：构建 0/0；逐字节 `r81-fixed == tier-post`（同目录换二进制，含 44 产物与 typescope）；safety 96/96（本轮 npm-process 也通过）；VS Code emit 与 Go 差异仍 **1** 个文件（`extHostDiagnostics.js`）。

## 11 P1 首个候选的负结果（RealPath 前缀缓存，已回退）

**机制**：`PhysicalFileSystem.RealPath` 在大小写不敏感的文件系统上，对路径的每个组件都 `Directory.EnumerateFileSystemEntries(父目录)` 一次以纠正拼写；解析链上每次成功解析都调用它，万文件工程即几十万次目录枚举。**实测代价**：单线程 `--singleThreaded` 的 Program 在加缓存后 19.114 → 16.300 s，即 RealPath 约占 **2.8 s 串行**。

**按前缀记忆后的效果**（配对三轮，VS Code 原 tsconfig，干净口径）：

| 轮 | 无缓存 | 有缓存 | 比值 |
| ---: | ---: | ---: | ---: |
| 1 | 28.31 s | 28.38 s | 1.002 |
| 2 | 29.09 s | 28.25 s | 0.971 |
| 3 | 28.87 s | 28.08 s | 0.973 |

中位比 0.973（−2.7%，2/3 同向），峰值 RSS 三对全部下降；逐字节门禁 `tier-post == rp-post-gate` 通过。

**否决理由**：`--native-command-safety` 变成基线外失败。同源 JIT 复跑两次可复现（有改动 94/96，`git stash` 后 96/96），机制未查清，疑似 watch 期间新建文件的拼写缓存陈旧。按「门禁红即回退」纪律全额撤销，产品源码零改动。**重开前置**：先定位该安全旗标在 watch 场景下的失效时序，并让端到端收益与 ±2.4% 伪差地板区分开（−2.7% 当前落在噪声带内）。

## 12 `bigapp` 万文件夹具（P0-2 落地）

**形状**：10,750 个 .ts（10,000 源文件分布在 250 个目录、三层树；500 个合成包，各带 package.json 的 types 字段与 index.d.ts），每文件 1 个包导入 + 1 个相对导入，全部 noEmit。生成耗时 4.5 秒（`perf-fixtures.mjs`）。

**基线（本仓 r81b，`--extendedDiagnostics` 单次）**：

| 指标 | 读数 |
| --- | ---: |
| Files / Lines / Symbols / Types | 10,813 / 188,142 / 265,782 / 85,640 |
| Config | 0.048 s |
| Program | 17.587 s（parse 0.458 / bind 3.113 → 解析本体约 14 s） |
| Check summed | 3.539 s |
| Total（diag 口径） | 18.763 s |
| CLR 分配 / 存活 | 4.35 GB / 0.37 GB |
| GC 停顿 | 0.511 s |

**读数与定位**：该夹具是**解析主导**形状（Program 对 parse+bind+check 约 4.9 比 1），按 2 万次导入折算每次约 700 µs，正好把 VS Code 上被 parse/check 掩盖的解析成本单独放大。它的用途是解析成本的回归锚与 P1 的实验台，**不代表真实应用的相位配比**（真实锚仍是 VS Code 外部负载）。门禁：已入 `perf-measure`（自带 CHECK-SKIPPED 断言）；**未加入 `perf-verify` 逐字节门禁**（单次约 19 秒，每次改动都跑会把门禁拖长），按需在触碰解析/检查路径的轮次单独跑。夹具集重建后旧 verify 标签失效，已用 r81b 重录 `r81-fixtures-v2` 基线。

## 13 单文件极值归因（P0-3 第二件 + P2-4，2026-10-27 晚）

**观测面**（永久化）：`--extendedDiagnostics` 新增 `Slowest check <path>: N.NNNs` 前十行（`CompilationCapture.RecordCheckDuration` + `CompilationStatistics.SlowestChecks`），仅诊断口径采集，普通运行零成本。

**VS Code 实测（r81d，16 checker）**：

| 文件 | 单文件检查耗时 |
| --- | ---: |
| `platform/agentHost/test/node/mapSessionEvents.test.ts` | **13.572 s** |
| `platform/agentHost/test/node/copilotAgentSession.test.ts` | 6.044 s |
| `platform/agentHost/test/node/agentService.test.ts`（磁盘最大，2.4 MB） | 3.090 s |
| `platform/agentHost/test/node/copilotFusionEventIdentity.test.ts` | 2.700 s |
| `workbench/contrib/chat/test/browser/agentSessions/agentHostChatContribution.test.ts` | 2.101 s |

**结论**：单个文件占检查实际耗时约 47%（13.57 s 对约 29 s），**P2-4 的 15% 门槛以三倍余量通过**。附带两点证据：①该文件不是磁盘最大的文件（2.4 MB 的 `agentService.test.ts` 只占 3.09 s），与 r52「静态权重与类型级成本方向相反」同向；②该负载的检查下界 13.6 s、总实际耗时下界约 21.5 s（13.6 + Program 7.7 + Config 0.2），当前 29.6 s 还有约 8 s 的调度余量在极值文件之外。门禁：逐字节 `r81-fixtures-v2 == r81-slowest`、safety 通过。

## 14 单文件成本构成（P2-4 可行性评估，探针量后回退）

**结论：语句级切分被证伪；成本集中在每文件的延迟表达式通道。**

`mapSessionEvents.test.ts` 的 `CheckSourceFileAsync` 体内分段（`TSHARP_STMT_PROBE` 闸门 + 绝对时间标记，单次运行）：

| 标记 | 累计耗时 |
| --- | ---: |
| grammar | 0.0 ms |
| 顶层语句循环（41 条） | **2.9 ms** |
| 延迟源节点通道（`CheckDeferredSourceAsync`） | **10,556.6 ms** |
| 延迟迭代诊断 / 缺失属性 / 声明名 / 外部导出 / 未用检查 | 各 0.0 ms |
| 文件总计 | 10,556.9 ms |

三点判断：①顶层语句本身只要 2.9 毫秒，按语句切分解决不了这个文件；②成本全在 `deferredSourceNodes[file]` 的逐项 `CheckDeferredSourceAsync`；③单 checker 复测该文件 9.419 s（16 checker 时 13.3~14.2 s），说明其中约 2 到 4 秒来自跨 checker 争用，主体是固有工作量。**下一步靶点**：对延迟列表逐项计时并按节点类型分桶（预期落在条件类型、泛型实例化与联合归约三族），再判断能否在项级别并行。

## 15 存活堆按相位分账（P0-3 第三件）

`TSHARP_HEAP_PROBE=1` 在三个相位边界各做一次全量 GC 后读 `GC.GetTotalMemory(true)`（VS Code noEmit，16 checker）：

| 边界 | 存活字节 |
| --- | ---: |
| 程序构造完成（AST、符号、源文本、解析结构） | **3,173 MB** |
| check 完成 | **10,916 MB** |
| emit 完成（noEmit） | 10,916 MB |

check 相位新增 **7,743 MB，占存活堆 71%**，单族占比远超 P5 决策门的 30% 阈值。按 491 万类型折算，每类型均摊约 1.6 KB，远高于 `Type` 基类 56 字节，说明主体是类型周边的成员表、关系缓存、联合/交叉列表与实例化缓存，而非 `Type` 对象本身。**这把 r57 的「类型图 16 MiB」估算在万文件形态上推翻**：表示层重写的收益面应按 check 相位新增的 7.7 GB 计价，P5 决策材料的最小输入已齐备。

## 16 P1 解析内部分段（2026-10-27 深夜，探针量后回退）

**叶子操作分账**（`TSHARP_RESOLVE_PROBE`，单线程与 16 checker 各一次）：

| 叶子操作 | 调用数 | 单线程累计 | 16 checker 累计 |
| --- | ---: | ---: | ---: |
| 解析请求（cache miss） | 66,227 | 3,301 ms | 6,455~8,120 ms |
| `FileExists`（含缓存命中） | 69,198 | 549 ms | 1,253~1,351 ms |
| `DirectoryExists`（含缓存命中） | 156,978 | 204 ms | 331~364 ms |
| `Package()`（package.json 查询） | 15,694 | 34 ms | 255~265 ms |
| `Scope()` | 1,657 | 8 ms | 139~145 ms |
| `RealPath` | 543 | **717 ms** | **1,794 ms** |
| `Message`（含 params 数组） | 509,585 | 11 ms | 14~15 ms |

**三条判读**：①`Message` 的 51 万次调用只花 11 毫秒，参数数组与 `ExtensionNames` 的开销可忽略，此前怀疑不成立；②`RealPath` 是唯一的单次高成本叶子（543 次 717 毫秒，即每次约 1.3 毫秒），但占比只有解析总和的 22%；③**单线程 Program 18.379 s 里 parse 4.610 + bind 1.824 + 解析 3.301 合计 9.7 s，仍有 8.65 s 未归因**。

**RealPath 代际缓存实施与回退**：把 `RealPath` 结果放进解析器代际缓存（`Invalidate` 时清空，避开上次在 `PhysicalFileSystem` 全局缓存导致的 watch 失效）：解析累计从 8,120 降到 6,455 毫秒、`RealPath` 从 1,794 降到 447 毫秒，**但 Program 实际耗时 7.972 → 7.969 秒不变，配对两轮端到端 28.66/28.68 与 28.65/29.02 无差异**。按「无可测收益不上线」回退，产品源码零改动。

**方向更正（重要）**：Program 不受解析约束。解析在单线程 Program 里只占 18%（3.3/18.4），把它砍掉一半也换不到实际耗时。**P1 的下一个靶点必须是那 8.65 秒残余**。残余的两个候选已同批排除一个：逐文件读取不是原因，Node 用同样的 `readFileSync` 读完整棵树（10,814 文件 / 164 MB）只要 **551 毫秒**，即每次约 51 微秒，比残余小一个数量级；`Message` 与 `RealPath` 也已排除。

## 17 Program 残余的二层定界（2026-10-28，探针量后回退）

`TSHARP_PROG_PROBE=1` 打点 `ParseAndBind` 整体、调度循环体、`await Prepared`，并与既有 parse/bind 分段对照：

| 分段 | 单线程 | 16 checker |
| --- | ---: | ---: |
| Program 总计 | 19.019 s | 7.987 s |
| `ParseAndBind` 整体（含读取、解码、parse、bind） | 8.001 s | 13,486 s 求和（均值 1.13 s/文件，几乎全是 parse 槽位排队） |
| 调度循环体（含同步执行的 `PrepareAsync` 与解析） | 13.696 s | 1.745 s |
| `await entry.Prepared` | 0 ms | 1.695 s |
| parse / bind 分段 | 4.668 / 1.875 s | 5.669 / 3.191 s |

**单线程的分解**：调度循环 13.696 秒 = `ParseAndBind` 8.001（其中读取加解码约 1.45、parse 4.67、bind 1.88）+ 解析 3.301 + 记账约 2.4（约 6.6 万次 pending 弹出，含重复依赖，每次约 36 微秒）。循环之外只剩 apply 0.24、lib 通道 0.5（`--noLib` 对照实测 19.019 → 18.497，仅 0.52 秒）、根枚举 3 毫秒、图排序 0 毫秒，**仍有约 5 秒落在 `BuildGraph` 内既有的所有已打点区段之外**。下一轮需要在外层循环体（含 `Include` 依赖入队）与 `BuildGraph` 前后段逐段打点才能收口；在此之前 P1 不立项任何实现。

**多线程侧的读数同样有用**：`ParseAndBind` 求和 13,486 秒说明 4 个 parse 槽位上的排队是并发形态的主要成本（均值 1.13 秒/文件），而解析求和只有 6.5 秒，即排队远大于实际工作；这与 r55「槽位翻倍求和涨、实际耗时不动」同源。

## 18 Program 残余收口：循环之后的图排序段 4.78 秒（2026-10-28，探针量后回退）

四轮打点的最终结果（`TSHARP_PROG_PROBE=1`，单线程）：

| 分段 | 读数 |
| --- | ---: |
| Program 总计 | 18.915 s |
| 外层迭代（走到 `files.Add` 的 11,911 次） | 13.625 s |
| 重复 pending 弹出（137,073 次，其中深度变浅 1,572 次） | **54 ms** |
| **循环之后的图排序段** | **4,784 ms** |

**两个候选一真一假**：①「重复依赖弹出是残余主体」被证伪，13.7 万次重复弹出合计只要 54 毫秒，说明 `!seen.Add` 分支的字典与深度比较很便宜；②**残余的主体是 `BuildGraph` 循环之后的图排序段，4.78 秒，占那 5.38 秒的 89%**。该段包含四块：`stack` DFS（11,911 文件 + 6.6 万依赖，逐依赖做 `reasons` 查找与 `LastOrDefault` 扫描）、`ordered` 与 `explanationFiles` 的排序构造（每元素一次 `Array.IndexOf(libraryNames, …)`）、`orderedReasons` 合并（`includes.AddRange(existing.Where(reason => !includes.Contains(reason)))` 的 O(n×m)）、以及 `reasons` 的重建（`remainingReasons` 物化后 Clear 再回填）。

**下一轮的实施与验证路径**：先在该段内四块各打一个点（预期 DFS 与 `orderedReasons` 合并为主），再按数据改：`orderedReasons` 合并换 HashSet 去重、`LastOrDefault` 换成按 `(dependency, containingFile)` 建一次索引、`ordered` 的 `Priority` 键先物化一次而不是在比较器里算。改动必须保持文件序、`reasons` 记账与诊断序不变，门禁为 `--traceResolution` 行数、`--singleThreaded` 输出、逐字节产物三件。

## 19 图排序段四块分账（2026-10-28，探针量后回退）

`TSHARP_POST_PROBE=1`，单线程：

| 块 | 耗时 |
| --- | ---: |
| DFS 遍历（`while (stack.TryPop(...))`） | **3,956 ms** |
| `ordered` 与 `explanationFiles` 排序构造 | 2 ms |
| `orderedReasons` 合并 | **813 ms** |
| `reasons` 重建 | 1 ms |

四块合计 4,772 ms，与上一轮 4,784 ms 吻合，分账收口。排序构造与 `reasons` 重建各只要毫秒级，**靶点是 DFS 与合并两块**。

**DFS 内部的候选机制（读码定位，未逐项计时）**：`CompilerProgram.cs` 第 454 至 468 行的「大小写不一致」分支，命中条件是 `file.Syntax.FileName != path`（路径被 redirect 或拼写与磁盘不一致）。该分支对**每个命中文件**做两件重活：①`foreach (var includes in reasons.Values.Concat(orderedReasons.Values))` 全量扫描所有 reasons（约 13.7 万条）并就地改写 `ContainingFile`；②`Parser.ParseSourceFileAsync` 重解析整棵树，再用 `DescendantsAndSelf().Zip(...).ToDictionary(...)` 重建全节点映射并重新绑定。若有数百个文件命中，光第①项就是数千万次比较。

**合并块的机制**：`includes.AddRange(existing.Where(reason => !includes.Contains(reason)))` 是 O(n×m) 且每条都走 `FileIncludeReason` 的结构比较。

**实施项（下一轮，按风险排序）**：①合并块换 HashSet 去重（O(n+m)，语义等价，风险低）；②DFS 的 reasons 重写改为按 `ContainingFile` 建索引后只改命中项（需要处理 `orderedReasons` 在 DFS 期间追加导致的索引失效，风险中）；③`LastOrDefault` 换手写倒扫，去掉每依赖一次的闭包与委托分配（风险低）。三件都必须过 `--traceResolution` 行数、`--singleThreaded` 输出、逐字节产物三道门禁。

**实施进展（提交 `649f8fc`）**：第①项已发布。合并块改为一次性 HashSet 去重后按原序追加，集合语义与追加顺序不变。等价性证据：`--explainFiles` 输出逐字节相同（两二进制同目录对比）、逐字节门禁 `r81-slowest == r81-merge`、safety `SUITE-OK`。端到端配对三轮比值 0.994 / 1.048 / 0.982（中位 0.994），但该批次机器负载把同一二进制的耗时从 33 秒抬到 49 秒，噪声淹没 2.7% 的预期收益，故按确定性依据（块耗时 813 毫秒加复杂度下降）发布。

**第②③项已实施并回退（负结果）**：两项都过完了三件门禁（`--traceResolution` 1208 行逐字节相同、errdense 的 `--singleThreaded` 5000 行逐字节相同、逐字节门禁 `r81-merge == r81-dfs`、safety `SUITE-OK`），但配对 A/B 都稳定变慢：

| 改动 | 配对三轮比值（新/旧） | 中位 |
| --- | --- | ---: |
| ② reasons 重写索引化（另含 ③） | 1.063 / 1.032 / 1.246 | 1.063 |
| ③ `LastOrDefault` 手写倒扫 | 1.039 / 1.074 / 1.052 | 1.052 |

两批都是 3 对全部偏向旧版，且同一批内两臂的读数很紧（旧臂 32.4~32.7 秒、新臂 34.0~35.2 秒），不像随机漂移。机制判断：③ 只删了每依赖一次的闭包分配（约 6.6 万次，量级毫秒级），不可能产生 1.6 秒的差异，唯一解释是 **AOT 代码布局扰动**，与账本 r27「关系调用池化 +2.3~3.0%」属同一族现象。按「无可测收益即回退」纪律两项全额撤销，`CompilerProgram.cs` 回到只含合并块修复的状态（`e3b26d9`）。**结论：DFS 的 3.96 秒不能靠方法体内的微优化拿，要减少命中该分支的文件数或重排整段结构；任何触碰此处的改动都必须先做同批两臂 A/B，不能只看门禁。**
## 20 P2-3 成员解析探针（2026-10-28，探针量后回退）

`TSHARP_MEMBER_PROBE=1` 在 `StructuredMembers.ResolveAsync` 入口统计（VS Code noEmit，16 checker）：

| 指标 | 读数 |
| --- | ---: |
| 调用总数 | 62,717,018 |
| 命中（`MembersResolved` 已置位，早退） | 61,032,907（**97.3%**） |
| 实际工作次数 | 1,684,111 |
| 去重类型数 | 1,684,111（**重复率 0%**） |
| 产出成员总数（属性 + 三种签名 + 索引） | 21,109,724 |
| 平均成员数 / 次 | 12.5 |
| 每次载荷（内建 Own 探针 5.50 GB ÷ 168.4 万次） | **3.27 KB** |
| 每成员载荷 | **268 字节** |

**裁决**：方案 P2-3 的两条立项门槛是「重复率 ≥20% 或载荷虚高 ≥30%」。重复率实测为 0（工作次数与去重类型数完全相等，说明 `MembersResolved` 守卫有效、没有同一类型被重复解析）；每次 3.27 KB 摊到 12.5 个成员是 268 字节/成员，落在「符号对象 + 容器项」的正常量级，看不出容器或拷贝浪费。机制③（调用面本身必要）成立，**该项关账，不立项**。

**两条量测教训**：①用 `GC.GetTotalAllocatedBytes()` 包住单次工作读到的是进程级分配，16 checker 并发下会读到 58 KB/次（真值 3.27 KB），载荷必须用内建 Own 探针；②97.3% 的调用走早退路径，6,100 万次命中路径自身的常数（栈余量检查、取消检查、所有权检查、对已完成任务的 await）按每次 50~100 纳秒折算可达 3~6 秒，值得在后续轮次单独量一次，但那是「命中路径常数」而不是「重复解析」，与本项结论不冲突。

## 21 P4 emit 逐文件归因（2026-10-28）

**观测面**（永久化，诊断口径）：`--extendedDiagnostics` 新增 `Slowest emit <path>: N.NNNs` 前十行（`CompilationCapture.RecordEmitDuration` + `CompilationStatistics.SlowestEmits`），与 `Slowest check` 同构。

**VS Code 完整编译实测**（r81s，`--outDir` 指向 scratch）：

| 指标 | 读数 |
| --- | ---: |
| Emit summed | 88.246 s |
| 其中 Transform / Print | 45.833 / 42.198 s |
| 总实际耗时（含 check） | 45.460 s |
| 最贵单文件发射（`agentService.test.js`，源 2.4 MB） | **1.413 s** |
| 第二至第四贵 | 0.941 / 0.897 / 0.733 s |

**裁决**：emit 相位是**工作量受限**，不是关键路径受限。最贵单文件 1.41 秒，而 88.2 秒求和摊到 16 个属主约 5.5 秒，后者才是相位下界，说明没有单个文件顶住相位，优化必须落在每字节成本上。换算打印吞吐：174 MB 输出 ÷ 42.2 秒 ≈ **4.1 MB/s**，对比同机 tsrs 全量编译 3.8 秒（含 emit）明显偏低。

**可实施方向（未实施，风险高）**：打印侧的瓶颈形态是每部件（`Part`）的创建与排空，不是字符串拼接；r32 的部件池化与 r35 的缓冲预置已拿过一轮，剩余要么进一步压缩每部件字段与分支，要么改部件表示。该路径刚经 r64 至 r80 的注释战役稳定（44 产物逐字节门禁），任何改动都必须带 comment-shapes 全等与 VS Code 差异等于 1 两件门禁，并按本会话教训先做同批两臂 A/B。

## 22 打印器部件普查与 P4 实施裁决（2026-10-28，探针量后回退）

`TSHARP_PART_PROBE=1` 在 `DrainPending` 排空循环里计数（VS Code 完整编译，16 checker）。注意探针本身给每部件加了一次 `Interlocked`，所以耗时读数被抬高（Print summed 105 秒对无探针的 42 秒），只取计数与比值。

| 指标 | 读数 |
| --- | ---: |
| 排空部件总数 | **101,033,341** |
| 其中纯文本部件 | 16,429,549（16.3%） |
| 文本字节（仅文本部件部分） | 25,859,725 |
| 换行 / 注释 / 其它 / 嵌套容器 | 3,141,977 / 7,630,980 / 30,929,865 / 42,900,970 |
| 每部件平均成本 | 889 纳秒（含探针开销约 594 纳秒，扣减后约 **295 纳秒**） |
| 部件数每输出千字节 | 4,000（按文本字节）或 580（按 174 MB 实际输出） |

**裁决：打印侧的瓶颈是部件数量，不是字段宽度；方案里的两个候选改法都不成立。**

①字段压缩：`Part` 是 `Stack<Part>` 里的结构体，内存被栈复用，每次排空只做值拷贝，压缩 8 字节对 295 纳秒的排空成本没有杠杆；②合并相邻纯文本部件：纯文本只占 16.3%（1,643 万个），即便把它们全部合并到极限，总量也只降约 8%，落在噪声带内。真正的量级差要来自减少「每 1.7 字节一个部件」这种结构：42.9M 的嵌套容器部件加 30.9M 的其它部件（节点进出、位置记录、名称作用域）才是主体，而那是打印器的结构改造，不是本轮可安全落地的改动。

**处置**：P4 打印侧实施**不立项**，本项以归因加数据关账；`Slowest emit` 观测面保留（提交 `c6dfd2c`）。若后续重启，前置是先回答「为什么 174 MB 输出需要一亿个部件」，并把候选限定在「减少节点级 enter/exit 部件」这一族。

## 23 P1 DFS 段结构改法的判定（2026-10-28，探针量后回退）

上一轮把 DFS 的 3.96 秒归到「大小写不一致」分支（`CompilerProgram.cs` 第 452 至 468 行）。本轮按验证器要求先量化该分支的命中数再决定结构改法：`TSHARP_SPELL_PROBE=1` 在分支入口计数并在 reasons 全量扫描前后计时。

**结果：`hits = 0`，`scan = 0 ms`。** VS Code 这个工程里没有任何文件命中该分支，上一轮的读码归因被直接证伪。

**至此 DFS 的 3.96 秒已无 in-body 候选**：本轮及前几轮依次证伪了重复 pending 弹出（137,073 次仅 54 毫秒）、大小写分支（0 命中）、逐文件读取（Node 同树 551 毫秒）、`RealPath`（缓存收益 1.7 秒但实际耗时不动）、`Message`（51 万次 11 毫秒）、`DirectoryExists`（15.7 万次 204 毫秒）、GC（gen0 放大后 Program 不动）与线程池（MinThreads=64 无响应）。**剩余解释是 DFS 自身数据结构的分配与首次触达**：`orderedReasons`（13.7 万条目）、`visited`、`spellings`、`packageOwners` 与两个 11,911 元素的列表都在这一段内新建，首次写触发的缺页与 GC 全部记在这一段，而它们没有便宜的改法（要改就得改整个 reasons 记账的数据结构）。

**处置：P1 的 DFS 项关账，不立项。** 重启前置：先用 `GC.GetTotalPauseDuration()` 与首次触达计数把「这一段到底是缺页、GC 还是字典哈希」分开；在分开之前，任何对该段的重写都只是把成本搬到别处。**P1 至此只剩已发布的合并块（`649f8fc`）一项。**

## 24 成员解析命中路径的同步快路径（2026-10-28，实测中性，回退）

P2-3 关账时留过一句：62.72M 次调用里 61.03M 次命中，命中路径自身的常数「按每次 50~100 ns 折算可达 3~6 秒」，值得单独量一次。本节把这句话验掉。

**改动（实验补丁，已回退）**：`StructuredMembers.ResolveAsync` 原本是 `async ValueTask<StructuredType>`，命中判断在方法体中部，因此每次命中都要支付状态机、`Task.CompletedTask.ConfigureAwait()` 结构与返回包装。改为同签名的同步入口：命中时只做栈探针、取消检查、归属检查三项，未命中转给 `ResolveCoreAsync`（原方法体原样保留）。语义保持的对照点三处：命中且已取消仍抛取消、外来 `type` 仍抛归属异常、深栈仍强制让出（栈探针保留在快路径条件里），`null` 输入仍落到内核的归属检查抛 `ArgumentNullException`。

**测量（同批两臂交替）**：

| 口径 | 基线 | 变体 | 中位比 |
| --- | --- | --- | ---: |
| `huge` 隔离批次 10 对 | 2.643~2.893 s | 2.628~2.772 s | 0.988（7/9 偏变体） |
| `huge` 单线程 `Check time` 3 对 | 3.222 / 3.135 / 3.290 s | 3.287 / 3.192 / 3.182 s | 0.991 |
| VS Code noEmit 8 对 | 中位 33.57 s | 中位 34.79 s | 1.036（两臂各 4 对） |

VS Code 两侧诊断数（49 条）与峰值 RSS（12.3~12.9 GB）一致；后半程两臂读数整体上移约 3 秒，属机器漂移。

**判定：三组读数全部落在噪声带内，没有可发布的收益。** 结论有两条：①61.03M 次命中的状态机开销在 AOT 上不可测，P2-3 关账时记的 50~100 ns 估计偏高，实际量级不足以在端到端上体现；②因此「去掉 async 包装」不是可用杠杆，后续以它为卖点的提案直接引用本节拒绝。**处置：按「无可测收益不上线」回退，产品源码零改动，构建 0 警告 0 错误。**

## 25 单文件极值的完整归因与一次已发布的推断优化（2026-10-28，`cf62102`）

§14 把极值文件 `mapSessionEvents.test.ts` 的 13.57 秒记在延迟检查通道上。本节把它一路拆到具体代码行为止，并在终点拿下一处 26% 的确定收益。

**逐层归因（每层都是临时探针，定位后全部回退）**：

| 层 | 量法 | 结果 |
| --- | --- | --- |
| 延迟检查按节点种类 | 在 `CheckSourceFileAsync` 的延迟循环外包计时 | 目标文件 15.10 s 全在「函数」桶（230 次调用） |
| 函数分支内部 | `CheckFunctionPathsAsync` / 注解 / 返回类型 / 函数体四段 | 函数体 15.096 s（116 次），其余三段合计 0 |
| 函数体内的语句种类 | 在 `CheckSourceElementAsync` 内做独占耗时归因（子帧扣除） | `ExpressionStatement` 独占 15.214 s（286 次） |
| 表达式种类 | 在 `ExpressionTypes.CheckAsync` 内做同样的独占归因 | `CallExpression` 独占 16.658 s（1,201 次） |
| 调用点 | 按被调函数名聚合慢调用（阈值：单次超过 10 毫秒才计入） | **`event(...)` 157 次共 17.95 s**，其余被调函数无一进入聚合表 |
| 调用相位 | `resolution.GetAsync` / `signatures.ReturnAsync` | `resolution.GetAsync` 10.13 s，其余 0.009 s |
| 重载解析内部 | 参数求值 / 推断 / 实例化 / 适用性判定 | **推断 9.80 s**，实例化 0.001 s、适用性 0.012 s |
| 推断内部 | 上下文查找 / 返回类型 / 参数循环 /  GetAll | **上下文返回类型推断 9.71 s**（`ctxInferSource` 4.90 + `ctxTrailInfer` 4.81） |

`event` 的真实签名是 `event<K extends SessionEvent['type']>(type: K, data: SessionEventPayload<K>['data'], overrides?: Partial<Omit<SessionEventPayload<K>, 'type' | 'data'>>): SessionEventPayload<K>`，其中 `SessionEventPayload<T> = Extract<SessionEvent, { type: T }>`，而 `SessionEvent` 是 149 个成员的事件联合。

**机制（与 Go 参考同构，非本仓算法缺陷）**：推断源是上下文里的 149 成员联合，目标是条件类型。`inferToConditionalType` 取真/假两个分支（真分支就是那个 149 成员联合），随后 `inferToMultipleTypes` 对目标 149 个成员各调一次 `inferFromTypes`，而源是联合又展开 149 个成员，于是成对推断 149 × 149 ≈ 2.2 万次，每次调用做两遍（两条推断路径）。Go 的 `inference.go:554` 是同样的结构，所以这是语义量级，不是可消除的重复劳动。

**能在终点拿下的部分**：这条路径上每次成对推断都要过一次重入去重 `OnceAsync`，原实现每次调用分配一个 `Func<ValueTask>` 闭包，且 `Visited` 字典以 `(Type, Type)` 元组为键（`Type.GetHashCode` 是 sealed override，元组哈希走两次虚调用）。改为按类型 Id 组合键并把闭包换成内部派发后：

| 口径 | 改前 | 改后 | 比值 |
| --- | --- | --- | ---: |
| 复现夹具 d149（149 成员、149 次调用） | 中位 7852 ms | 中位 5776 ms | **0.736（3/3）** |
| 同夹具 Go 参考 / tsc7-cs | 1.32 s / 2.08 s | 同左 | 剩余 4.4 倍 |
| VS Code noEmit（三轮配对） | 中位 31.99 s | 中位 31.31 s | 0.979（2/3） |
| 极值单文件 `Slowest check` | 14.085 s | 13.679 s | 0.971 |
| `huge` 隔离批次（10 对） | 中位 2694 ms | 中位 2667 ms | 0.990（6/10） |

门禁：构建 0 警告 0 错误、逐字节 `r83-base == r83-infer2`（10 夹具）、safety 96/96、架构 177 边 / 328 公开类型；实例化计数（9,141,930）与诊断数（49 条）两侧完全一致，说明改动只动了记账方式。

**复现夹具**：`.ai/scratch/union-extract/make-calls.mjs` 生成「N 个成员 × N 次调用把结果放进联合数组」的最小工程，`include` 真实 `@github/copilot-sdk` 的 d.ts（`skipLibCheck`）。它把本仓与 Go 的差距从整工程的 2.4 倍放大到 5.9 倍，适合做这类推断路径的定点标尺。

**剩余差距**：夹具上仍是 Go 的 4.4 倍，但已定位到「递归扇出」而非某个单点，且排除了调用开销。无时间戳计数实测 d149 单次运行的派发结构：`FromAsync` 3,324 万次（每次 `event(...)` 调用 22.3 万次），其中 1,328 万次在目标不含类型变量时立即返回，进入推断重入去重 1,330 万次，真正记录推理结果的只有 4.45 万次（簿记与产出比 300:1）。据此把四成早退提到 async 帧之前后，中位 6048 降到 5960 ms（−1.5%，3/4 对），仍在噪声内并已回退。

**「去掉 async」这一族到此关闭**：四次独立实验方向一致，分别是签名解析命中路径 6,100 万次、`CouldContain` 718 万次、`OnceAsync` 每对闭包、`FromAsync` 早退 1,328 万次，最好的一次也只有 −1.5%。说明 .NET 11 AOT 已把同步完成的 `async ValueTask` 方法优化到与同步方法相当，后续同类提案直接拒绝、不必再测。另外确认 `ConditionalTrueAsync`/`FalseAsync` 按 `ResolvedTrueType`/`ResolvedFalseType` 缓存，1,330 万次重入是字段检查而非求值重算。

**真正的重启前置**：削减每对簿记的绝对工作量（`state.Visited` 每次推断上下文会长到约 8.9 万条、`Sources`/`Targets` 列表与 `IsDeeplyNestedAsync` 扫描都按对计费），或从算法层削减扇出。二者都属关系与推断引擎的结构改动，需要单独立项与原型定价，r81 范围内不做。

## 26 AOT 采样归属能力已解锁（2026-10-28，随 `cf62102` 之后入库）

r27、r49 与 r81 都记过同一条阻塞：EventPipe 与 `dotnet-trace` 挂不上 NativeAOT，所以按方法归属耗时不可得，只能退到「分段计时探针」。分段计时在千万级调用上误差与被测量同量级（每次约 40 纳秒），这正是本轮六族假设反复踩的坑。

本轮换了一条路并验证成功：**在热路径上按固定间隔自采样当前线程栈**。后台线程在 .NET 里采不到别的线程的栈，但把采样点放在热函数入口（`TypeInference.FromAsync`）即可按固定派发数取到当时的那条栈。

两个关键实现细节：

1. `StackFrame.GetMethod()` 在 NativeAOT 上被标注为 `RequiresUnreferencedCode`（构建直接 IL2026 失败），替代品是 **`System.Diagnostics.DiagnosticMethodInfo.Create(frame)`**，它在裁剪后仍保留 `DeclaringTypeName` 与 `Name`。
2. 计数用 `Interlocked.Increment` 取模，采样率 1/9973；d149 单次运行 3,324 万次派发得到 **3,332 个样本**，每条样本记录整条调用链的每一帧。

单次运行的首批样本（按出现次数降序，括号内为占样本比）：

| 帧 | 次数 |
| --- | ---: |
| `ExpressionTypes.CheckAsync` / `Checker.CheckSourceElementAsync` | 9,996 |
| `TypeInference.FromAsync` / `TypeInference.MultipleAsync` | 7,357 / 7,343 |
| `Checker.OtherExpressionAsync` / `CallInference.InferAsync` / `ArrayLiterals.CreateArrayLiteralAsync` | 6,664 / 6,664 / 3,332 |

这张表的读法是「到达 `FromAsync` 时的调用上下文」：约 73% 的推断派发发生在 `MultipleAsync` 之下，与条件类型分支扇出的结构判断一致；`ArrayLiterals` 只在 1/3 的样本里出现，说明数组字面量的上下文推断不是主路径。

**开销**：钩子关闭时只剩一次静态字段读取与分支，d149 三对中位 6077 对 6057 毫秒，中性；开启时 3,332 次取栈约十几毫秒。门禁全绿（逐字节 `BYTECHECK-OK`、safety `SUITE-OK`、架构 177 边）。

**用途与边界**：这是给下一战役准备的量具，不是产品收益。它能回答「哪条调用链吃掉了时间」，不能替代端到端配对；对 4.4 倍差距的下一步归因，正确用法是在多个热函数入口同时布点，用「各入口的样本占比」逼近时间占比。

## 27 当前基线与两条线的距离（2026-10-28 末次重测）

用发布二进制（源码与 HEAD 一致）在 VS Code `src/tsconfig.json` 上跑三轮 clean 口径：**30.36 / 27.75 / 28.72 秒，中位 28.72 秒**，49 条诊断，峰值 RSS 12.4 到 12.6 GB。

两点必须连同数字一起记：

1. **与 37.04 秒的历史锚不可直接比。** 跨时段方差本轮实测约 ±1.3 秒，且期间落了两项改动（checker 按文件数分级、推断重入去重改类型 Id 组合键）。任何跨时段结论都必须走同批两臂，单看两个绝对值会得出错误结论。
2. **这条线现在是贴线运行。** 防回潮线 ≤30 秒只剩约 1.3 秒余量，任何使 noEmit 上升 1.3 秒的改动都会触发红线；r81 的承诺线 ≤24 秒还差 4.7 秒，与 §25 记的推断单位成本差距一致。

## 28 一例假阴性的发现与修正（2026-10-28）

**背景**：当天早些时候所有配对实验都在噪声地板 17.5% 下做的（同一二进制背靠背六次 5848 到 6871 毫秒，系统里有累计占用 30,670 秒 CPU 的后台进程）。在这个噪声下，凡效应小于约 17% 的改动都会被判「中性」。

**发现**：交集「成员全为非泛型对象」谓词按实例缓存这一项，当时测出 4 对里 2 对偏向缓存、判为中性并回退。机器安静后（噪声 4.3%）重测：

| 批次 | 结果 |
| --- | --- |
| 六轮 ABBA | 6/6 同向，合池 6433 → 5911 毫秒（−8.1%） |
| 四轮 ABBA | 3/4 同向，合池 7170 → 6731 毫秒（−6.1%） |
| 诊断口径两轮 | 两次均更快（8.588/8.078 对 8.160/7.716 秒） |
| VS Code 端到端两轮 ABBA | 合池 33.24 对 32.81 秒（−1.3%，2/4，无回归） |

合计 11/13 次运行偏向缓存版，且机制是确定性的：约 661 万次谓词调用与 1,328 万次 `GenericFlags` 归零为「每个交集实例一次」。已作为产品改动发布（`0f0dff8`），门禁全绿（逐字节、safety、架构、诊断逐字节相同）。

**由此确立的规矩**：任何在噪声超过 10% 的批次里被判「中性」的候选，在被当作最终结论前必须在安静环境重测一次。本战役此前八次中性结论里已确认一例是假阴性，其余未重测者不能被引用为「零效应」。

**同时重测的一项仍为负**：Program 图排序集合预分配在安静窗口三轮 ABBA 合池 9.919 对 10.291 秒（+3.7%，2/3 轮偏向基线），确认无效。另外 Program 相位即使在安静窗口仍在 9.126 到 13.110 秒之间摆动，**该相位不具备 10% 以下的分辨力，不应再作为微改靶**。

`perf-budgets.md` 行 36 的实测列已按本节更新，方法列同时写明方差与「须同批两臂」的约束。

## 29 安静窗口重测战役（2026-10-28）

§28 记录了一例噪声导致的假阴性，据此立规：噪声超过 10% 的批次里判「中性」的候选必须重测。机器安静后（同一二进制背靠背六次，跨度 2.4%）把剩余候选逐个重测，每项六轮 ABBA，顺序在 ABBA 与 BAAB 之间交替以抵消单调漂移。

| 候选 | 高噪声时的判定 | 安静窗口的精确结果 | 处置 |
| --- | --- | --- | --- |
| 交集「成员全为非泛型对象」按实例缓存 | 2/4，中性 | 6/6 同向 −8.1%，复测 3/4 −6.1% | **已发布 `0f0dff8`** |
| 「能否含类型变量」走同步缓存入口 | −0.7%，噪声内 | 正反序交叉 6/6 同向 −2.5%；叠加后 ABBA 3/4 −2.0% | **已发布 `110506a`** |
| 入口级成对去重 | 4/4 变慢 | 6/6 变慢，+6.1% | 确认无效，永久关闭 |
| 解析后剪枝 | 4/4 变慢 | 5/6 变慢，+1.3% | 确认无效 |
| 深嵌套判定同步快路径 | 4/4 变慢 | 3/6，动静为 0.0% | 精确判为「零效应」而非「变慢」 |
| `bool[2]` 与方法组委托 | 2/4，中性 | 3/6，−1.0% | 与噪声同量级，不采纳 |
| Program 集合预分配 | 2/4，中性 | 2/3 变慢，+3.7% | 确认无效 |

**净结果**：两个真收益（本节新增 `110506a`，连同 §28 的 `0f0dff8`），两个确认无效，两个精确中性。d149 复现夹具从约 5783 毫秒降到约 5200 毫秒（合计约 −10%）；VS Code 端到端两项叠加后 −0.7%（2/4，诊断数 49 不变，无回归）。

**方法论结论**：噪声地板必须先量、且要随每次测量重新量（本日从 17.5% 降到 2.4% 只用了几十分钟）。在 17.5% 的地板下，一个真实的 −8% 会被判成中性；在 2.4% 下，−1% 也能被区分出来。功耗型指标（实际耗时）在同一天内波动 17%，而计数型指标（`Types`、`Instantiations`、关系调用次数）不随机器变，这是本轮唯一稳定的判据。

**当前产品的无配对读数（仅供量级参考，禁止跨窗口比较）**：`110506a` 在同一窗口三轮 33.78 / 31.94 / 31.55 秒，中位 31.94 秒，诊断 49，峰值 RSS 12.8 到 15.4 GB。这个数不能与 §27 的 28.72 秒直接比：两批相隔数小时，机器状态不同。跨窗口比绝对值会得出 10% 以上的假差异，只有同批配对才有效。

## 30 类型操作层的采样归属与「临时构建」配方（2026-10-28）

**做法**：在 `StackSampler` 上加一条按时间门控的入口（每站点每线程 1 毫秒最多一次），把它挂在 `TypeRelations.RelatedCoreAsync`、`TypeInstantiation.InstantiateAsync`、`TypeAlgebra.UnionWorker` 三个入口。打开 `TSHARP_STACK_SAMPLE=1` 即可按站点聚合整条调用链。

**实测归属**（d149 夹具，单线程）：关系入口 8,410 个采样点、实例化 3,184、联合构造 929。按 1 毫秒门控折算，关系调用覆盖夹具运行时间的大头，实例化约三分之一且基本都在关系调用之内，联合构造不足一成。这条归属与 §25 的「4.4 倍在类型操作本体」互相印证，并进一步指出主体在关系引擎而不是派发层。

**为什么不随产品发布**：三个站点的检查在关闭状态下实测 **+1.5%（六轮 ABBA 6/6 轮偏慢）**。一个默认关闭的观测件在热路径上占 1.5% 不可接受，因此代码已回退，只保留配方。需要归因时按下面三行临时加回，量完再删：

```
// TypeRelations.RelatedCoreAsync 开头
Diagnostics.StackSampler.MaybeSampleSite(0);
// TypeInstantiation.InstantiateAsync 开头
Diagnostics.StackSampler.MaybeSampleSite(1);
// TypeAlgebra.UnionWorker 开头
Diagnostics.StackSampler.MaybeSampleSite(2);
```

配套的门控实现要点：`[ThreadStatic] long[] last` 记录每站点上次采样时间，间隔取 `Stopwatch.Frequency / 1000`；采样本体用 `DiagnosticMethodInfo.Create(frame)`（`StackFrame.GetMethod` 在 AOT 上触发 IL2026）。

## 31 关系引擎的缓存扩面被证伪（2026-10-28）

§30 把成本主体定位到关系比较引擎后，第一个有界实验是它的缓存。

**发现**：`TypeRelations.RelatedCoreAsync` 的缓存命中检查被 `source is ObjectType && target is ObjectType` 守住，d149 夹具上只有 **34,705 次（0.5%）** 走到检查，其余 **6,639,978 次（99.5%）** 完全绕过缓存。TS 的实现对所有类型对都查 `relation.relatedTo`，这里存在形态差异，值得一探。

**探针结果（不改行为，只补一次键构造与查表）**：对全部 664 万个非对象对做 `keys.CreateAsync` 加 `relation.Get`，命中 **302 次**，未命中 6,639,676 次，**命中率 0.005%**。

**结论**：关系引擎几乎不做重复比较。664 万次比较里 99.995% 是不同的对，缓存扩面除了给每次调用加一次键构造之外没有收益，方案作废。

这条数字同时解释了此前所有「削减重复」类假设为何全军覆没：推断层的重复访问（122 倍）在关系层对应的是**不同**的对，重复只发生在推断派发层，而那里的去重已经在 `cf62102` 里做过一轮（−26.4%）。关系层的成本是每个比较的实现常数，不是冗余。

## 32 单站点时间门控采样：入口采样拿不到时间归属（2026-10-30，探针量后回退）

**目的**：裁决记录 §0.4 把「AOT 无可用归因手段」列为不启动整层重写的第三条理由。本轮把这条理由从推断做成实测：给 `StackSampler` 加一个按时间门控的模式（`TSHARP_STACK_TIME=1`，每线程 1 毫秒最多采一次），只挂在 `TypeInference.FromAsync` 一个入口，避免 §30 多点嵌套门控的自污染。

**测量**（d149 夹具，同一份 AOT 二进制 `built/r87-cli`，带 `--extendedDiagnostics`）：

| 口径 | 实际耗时 |
| --- | --- |
| 关闭采样（控制） | 7,243 ms |
| 打开时间门控采样 | 9,645 ms |

采样把整轮抬高 **33%**。

**profile 结果**：两份输出的前 32 帧完全同构，逐行比值落在 **1.326~1.353**（唯一例外是只有 12 个采样的 `ObjectsAsync`，比值 7.75）。也就是说时间门控版与派发计数版给出的是同一份分布，只是样本总数不同。原因在于采样点固定在 `FromAsync` 入口：任何一个样本到达该入口时，调用链形状都相同（`CheckSourceElementAsync` → `CheckAsync` → … → `MultipleAsync` → `FromAsync`），所以每个帧的计数等于样本数乘以它在栈里的重数（`CheckAsync` 3 重、`FromAsync` 2.1 重），与时间无关。

**由此推翻 §30 的一处换算**：§30 写「按 1 毫秒门控折算，关系调用覆盖夹具运行时间的大头」。单站点单线程 1 毫秒门控在 5.8 秒内最多允许 5,800 个采样点，而 §30 记录关系站点 **8,410** 个，说明那一批不是单线程，或门控并非每线程 1 毫秒。折算基数从未核对，该段的时间比例不能引用。

**结论**：在 AOT 形态下，入口自采样只能给出调用链形状，不能给出时间归属；唯一可用的时间量具仍是分区段计时（`Probe time`），而它在被测区域密集时把读数抬高约 2.2 秒（账本第二十一条），因此不能跨区求和。细粒度时间归属在本环境不可得。裁决记录 §0.4 第三条理由（执行条件不具备）由「推断」升级为「实测」。

**处置**：探针代码回退（`StackSampler` 恢复为 `615a642` 的形态），配方与两份原始输出留在 `.ai/scratch/d149-time-r1.txt` 与 `.ai/scratch/d149-sample-r1.txt`。构建 0 警告 0 错误。

## 33 验收复核测量与跨窗口归一（2026-10-30）

复核用 HEAD 产品二进制（`built/r86c`，产品源码与 `110506a` 一致）在 VS Code `src/tsconfig.json` 上重跑，并同批跑 Go 参考做归一：

| 口径 | 三轮读数 | 中位 | 诊断 |
| --- | --- | --- | --- |
| 本仓 noEmit（今日窗口） | 31.46 / 30.88 / 30.92 s | **30.92 s** | 49 |
| Go 参考（今日窗口，两轮） | 15.68 / 16.26 s | 15.97 s | 10 |
| 本仓 noEmit（2026-10-28，§27，发布二进制三轮） | 30.36 / 27.75 / 28.72 s | **28.72 s** | 49 |
| Go 参考（2026-10-28 记录值） | 12.45 s | 12.45 s | 10 |

**一处更正**：本节初版引用了一组「2026-10-28 安静窗口 26.04 / 26.26 / 26.33 s」并归因到 §29。复核发现 §29 没有这组读数（它的无配对读数是 33.78 / 31.94 / 31.55 s）；26.04 实际来自账本第二十六条那次「按文件长度降序调度」实验的**配对合池基线**（26.04 → 26.32 秒，+1.1%），是两臂合池的中间量，不是一组独立的三轮基线读数。把它当作「最好窗口读数」并推出「缺口约 2 秒」是错的，现改用有归档的 §27 三轮读数 28.72 s，缺口按 4.7 秒计，无归档证据的读数不进入结论。

**同批比值**：今日 30.92 ÷ 15.97 = **1.936×**；记录窗口 28.72 ÷ 12.45 = **2.307×**。两个窗口相对 Go 的比值不同，方向是本仓今日更好，说明今日窗口整体变慢（本仓 +7.7%、Go +28.3%），**30.92 s 不是产品回退**。

**两条用处**：①这是「跨窗口比绝对值会产生 10% 以上假差异」这条纪律（`docs/csharp-perf-method.md`）的又一个具体实例：同一份二进制两天内从 28.72 读到 30.92，差 7.7%；换成同批 Go 对照后方向相反。②防回潮线 30 s 的判定必须带同批 Go 对照，否则会把环境变慢误判成突破防回潮线，进而误触发裁决记录 §2 的重开触发器第二条。本轮按同批对照判定为环境因素，不触发重开。

**目标状态不变**：今日窗口距 24 s 为 6.9 s，记录窗口为 4.7 s，两处都未达成；Program 相位未在今日窗口重测，沿用 8.5 s 的记录值。今日程序规模 `Files` 11,891、`Lines` 4,250,618，记录值为 11,888 与 4.25M，差 3 个文件，不解释任何量级差异。

## 34 分配预算线的参照值失效与三项改动的净降幅（2026-10-30，`--extendedDiagnostics`）

验收复核时发现 `perf-budgets.md` 行 37 的参照值 47.87 GB（16 checker）与今日读数 54.74 GB 相差 14%，于是用可复现的方式做了三组对照。全部运行都是 VS Code `src/tsconfig.json`、**49 条诊断**、默认配置，分配字节由运行时记账，同一二进制重复运行稳定到 ±0.008%。

| 二进制 | checker 数 | CLR allocated bytes | Check time (summed) | Total time (diag) |
| --- | --- | --- | --- | --- |
| `81377b5`（三项改动之前，独立 worktree 构建） | 16（默认） | **59.546 GB**（两次 59.5458 / 59.5509） | 263.9 s | 42.40 s |
| HEAD `r86c`（三项改动之后） | 16（默认） | **54.741 GB**（两次 54.7412 / 54.7441） | 242.1 s | 40.46 s |
| HEAD `r86c` | 8 | 51.518 GB | 161.4 s | 46.24 s |
| HEAD `r86c` | 4 | 49.626 GB | 117.6 s | 60.49 s |

三条结论：

1. **参照值 47.87 GB 无法复现。** 三项改动之前的二进制是 59.55 GB，之后是 54.74 GB，两个状态都远高于 47.87；把 checker 数降到 8 与 4 也只有 51.52 与 49.63。现存任何可构建状态下都没有 47.87 GB，行 37 的锚点失效，重锚前不能据此判红。
2. **三项改动（`cf62102` / `0f0dff8` / `110506a`）的净分配变化是 −4.805 GB（−8.07%）。** 这是同负载、同配置、同构建参数下的两状态对照，且各自重复一次稳定。按可复现基线重述，已实现的降幅超过「−2 GB」的名义幅度；原先「47.87 GB 未降」的表述是拿一个不可复现的参照值比的，应作废。
3. **分配随 checker 数近似线性上升**：4→8 为 +1.89 GB，8→16 为 +3.22 GB，4→16 合计 +5.12 GB（+10.3%）。这与 r56 记录的「每 checker 重复派生」机制一致，是 P2-1 分级用分配换实际耗时的代价，未来任何分配类比较都必须锁定 checker 数。

**顺带修正一条方法纪律**：账本把「分配」当跨窗口确定性指标使用是成立的（同一二进制 ±0.008%），但**跨构建不可直接比**。今天两次不同构建的差异（59.55 对 54.74）来自代码变化，而更早的 `r81z` 二进制（构建于实验补丁期间）是 59.55 GB，与 pre-fix 同值，说明临时补丁也会改变分配。分配类判据只能同二进制或同构建参数的两状态 A/B。

## 35 调度上界的实测：按实测耗时做 LPT 平衡反而增加工作量（2026-10-30，两处探针量后回退）

**问题**：分区分表显示万文件规模下检查相位严重失衡。16 个 checker 的分区耗时从 12.620 秒到 23.814 秒，checkPool 23.816 秒，**最大与平均之比 1.58，利用率 63.5%**。这个规模下从未量化过调度轴的天花板，此前的调度实验只测「分区内排序」。

**两步测量**：①在诊断口径下把全部 **10,817** 个单文件检查耗时落盘，离线做 16 机 LPT：总和 249.50 秒，单文件极值 12.777 秒（`mapSessionEvents.test.ts`），**LPT 下界 15.59 秒且 16 个负载完全相等**。②把 LPT 结果作为分配表注入 `CheckerPartitions`，同一二进制、同一负载重跑。单文件耗时随窗口与争用变化（同一文件在更早一次 diag 运行里是 16.543 秒），跨运行的逐文件读数不可直接比；LPT 与 FENNEL 的对照全部在同一二进制 `r89` 内完成。

| 口径（同一二进制 `r89`） | FENNEL 对照 | LPT 分配 | 变化 |
| --- | --- | --- | --- |
| checkPool | 23.152 s | 23.434 s | **+1.2%**（没降） |
| Check time (summed) | 249.47 s | 283.60 s | **+13.7%** |
| CLR allocated bytes | 54.72 GB | 55.41 GB | +1.3% |
| 诊断条数 | 49 | 49 | 一致 |

**结论**：单文件检查耗时不是与分配无关的常数。把导入相关的文件拆到不同 checker 之后，共享类型的派生被重复做了一遍，总工作量涨了 13.7%，刚好抵消了平衡本该带来的收益。**15.59 秒这个 LPT 下界是假天花板**，它假设每文件成本可以搬运，而实际成本取决于同一 checker 上先检查了谁。

这条同时解释了两件事：一是 r81 两次分区内排序实验为什么都是中性（排序不改变归属，工作量不变）；二是参考实现为什么用带导入邻接的 FENNEL 而不是按成本分箱。调度轴在万文件规模也关闭，剩余缺口只能落在每操作成本上。

**处置**：两处探针（耗时落盘、分配注入）已回退，构建 0 警告 0 错误；原始数据在 `.ai/scratch/check-times.txt` 与 `.ai/scratch/vscode-diag-lpt*.txt`。

## 36 环境层面的采样 profiler：托管构建可用，AOT 二进制不可用（2026-10-30）

裁决记录 §0.4 把「环境层面取得可用的采样 profiler」列为重启整层重写的第一步。本轮把这一步做到可判定。

**做法**：用 `dotnet-trace collect --providers Microsoft-DotNETCore-SampleProfiler` 采集 CPU 采样栈。先在 AOT 二进制上确认不可用（无诊断端口，与此前 r27/r49 记录一致），随后建托管发布（`-p:PublishAot=false --self-contained true`）在 d149 上采集。

**两个口径的差别**：默认 8 checker 的采样里，主线程 75.41% 落在 `LowLevelThreadBlocker.TimedWait`、15.63% 落在 `WaitForMultipleObjects`，只有约 9% 是真实计算，原因是默认夹具只让一两个 checker 忙，采样被空闲线程稀释。改 `--singleThreaded` 后单线程口径干净，得到第一份函数级 CPU profile：

| 函数 | Inclusive | Exclusive |
| --- | --- | --- |
| `TypeInference.FromAsync` | 70.92% | 8.28% |
| `TypeInference.MultipleAsync` | 44.88% | 9.63% |
| `TypeInference.OnceCoreAsync` | 41.21% | 9.32% |
| `TypeInference.ConditionalAsync` | 26.89% | 2.20% |
| `TypeInference.MatchAsync` | 25.63% | 1.89% |
| `TypeRelations.RelatedAsync` | 24.56% | 2.53% |
| `TypeRelations.RelatedCoreAsync` | 21.96% | 4.88% |
| `RelationOperation.CompareCoreAsync` | 14.28% | 1.30% |
| `RelationOperation.CompareCoreInnerAsync` | 12.95% | 1.64% |
| `TypeNormalization.GetAsync` | 9.29% | 2.37% |
| `ConditionalTypes.SimplifyAsync` | 4.84% | 1.52% |

**可判定的部分**：推断派发层（`FromAsync`、`MultipleAsync`、`OnceCoreAsync`）在托管构建里占 exclusive **约 27%**，关系引擎在 `FromAsync` 内 inclusive 约 22%。也就是说，「派发体几乎没有可移除开销（−0.2%）」这个旧定价在 JIT 形态下不成立。

**不可判定的部分**：托管构建经过 JIT，异步状态机、内联与栈上分配都和 AOT 不同；本仓反复实测过「AOT 把同步完成的 `async ValueTask` 优化到与同步方法相当」，所以那 27% 在 AOT 上大概率显著更小，具体多少未知。AOT 侧的替代方案是系统级 ETW，本轮实测 `wpr.exe -start CPU` 报 `Failed to enable the policy to profile system performance`，需要提权，当前环境拿不到。

**结论**：任务要求的第一步**部分达成**。托管构建有可用 profiler 且已产出函数级归属；AOT 产品二进制仍然没有可用采样手段，整层重写的 AOT 侧止损点依旧不存在。继续推进需要一项环境前提：管理员权限下的 ETW/WPA 或等效工具。原始数据在 `.ai/scratch/d149-profile-single.txt`、`d149-single.nettrace` 与 `d149-managed.nettrace`。

**NativeAOT 诊断服务器的实测否决（同日补充）**：试过第三条路，用 `DOTNET_EnableDiagnostics=1` 启动 AOT 二进制。进程确实在跑（PID 24932，常驻 4.8 GB），但 `dotnet-trace ps` 的输出里对 `tsgo` 零匹配，列表只有 MSBuild、VBCSCompiler 等 CoreCLR 进程。这说明本仓的 NativeAOT 产物没有编入诊断 IPC 服务器，该变量打不开它。AOT 侧因此只剩系统级 ETW 一条路，而它需要管理员权限。三条路（EventPipe、诊断服务器环境变量、系统级 ETW）至此全部实测，结论一致：当前权限下采不到 AOT 形态的 CPU 采样。

**ETL 的分析端也缺工具（同日补充）**：即使拿到 ETL，本机没有 WPA 或 xperf，只有 `tracerpt`（无法解析 AOT 栈符号）。已下载微软官方 PerfView（`~/tools/perfview/PerfView.exe`，23.3 MB）并实测其命令行：`/NoGui` 的帮助原文是「Use the Command line version of the command」，只覆盖采集侧命令，`/zipReport` 这类报告参数不被接受（报 `Unexpected qualifier`）。因此「用户提供 ETL」这个选项还缺分析端：要么在 GUI 里由人操作 PerfView，要么另写基于 TraceEvent 的解析器，而后者没有 ETL 就无法验证。推进重写需要同时解决采集权限与分析工具两件事。

**自建无头分析器（同日，已用 nettrace 验证）**：用 TraceEvent 4.0.0 写了两个文件式应用，放在 `.ai/scratch/`（未入库）：

```
dotnet run .ai/scratch/trace-to-speedscope.cs -- <trace.etl|.etlx|.nettrace> <out.json>
node .ai/scratch/speed-agg.mjs <out.json> [topN]
```

转换器对 .nettrace 走 `CreateFromEventPipeDataFile` 再 `OpenOrConvert`，对 .etl 直接 `OpenOrConvert`，最后统一用 `SpeedScopeStackSourceWriter` 输出；聚合脚本同时支持 speedscope 的 sampled 与 evented 两种 profile。**互证**：同一份 `d149-single.nettrace` 分别经 `dotnet-trace convert`（sampled）与本转换器（evented）输出，聚合后调用链一致（`CheckerPool.GetDiagnosticsAsync` 分别为 76.6% 与 76.64%，`CheckSourceFileAsync` 76.5% 与 76.54%），说明符号解析与栈聚合两条路对得上。ETL 分支与 nettrace 分支只差 `TraceLog.OpenOrConvert` 一行，代码可编译，但**没有 ETL 因而未做数值验证**，拿到真实 ETL 后必须先跑一次再采信。

## 37 门禁在当前树上的复跑与一处假阳性（2026-10-30）

| 门禁 | 结果 | 命令 |
| --- | --- | --- |
| 构建 | 0 警告 0 错误 | `dotnet build TypeScript.slnx -c Release` |
| 逐字节产物 | `BYTECHECK-OK (audit-1030 == audit-1030d)` | `node csharp/tools/perf-verify.mjs --label … --binary built/r86c --compare audit-1030` |
| 架构 | `ARCHITECTURE-OK (177 edges, 328 hand-written public types)` | `node csharp/tools/architecture-check.mjs` |
| 安全套件 | `96/96 pass`，`SUITE-OK` | `node csharp/tools/run-safety-suite.mjs` |

**假阳性实例**：先用 `--binary built/r86c` 跑、再与 `r86c-base` 比对，得到 `BYTECHECK-FAIL: 2 differences`（`tiny512`、`small3` 的 stdout 差异）。排查结果是比较基准无效，不是回归：

1. `r86c-base` 的记录字段是 `binary = built\gate-r83\tsgo-cs.exe`，不是 `built\r86c`。
2. 同一二进制连跑两次（`audit-1030` 与 `audit-1030c`）在全部夹具上哈希完全一致，排除运行间抖动。
3. 两个夹具用 `--listFiles`，输出里带 lib 文件的绝对路径；`perf-verify` 只把夹具目标目录替换成 `<target>`，不会替换二进制目录，于是 `gate-r83\lib.d.ts` 与 `r86c\lib.d.ts` 进了哈希。
4. 换成同目录基准 `audit-1030` 比对即 `BYTECHECK-OK`。

**规程**：逐字节基准必须按二进制目录记录，跨目录比较对 `--listFiles` 型夹具无效。本轮已用 `built/r86c` 记录新的规范基准 `r90-head`（`built/csharp/perf-fresh/verify/r90-head.json`），后续比对以它为准；换二进制目录时必须重录基准。
