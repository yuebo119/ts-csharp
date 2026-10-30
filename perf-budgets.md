# perf-budgets.md（性能预算契约 · typescript-cs）

> EPSL 接入草案（2026-10-11，agent 起草；标【草案】处待用户裁决，其余数字全部有实测锚点）。
> 本文件是性能**门禁阈值**的单一事实源；测量协议的权威是 `docs/csharp-perf-method.md`（L2 范本），本文件只引用不复述。
> 修订触发：量级越界或预算重谈时，本文件与门禁阈值同一次提交内更新（防死文档）。

## 1. 量级声明

| 项 | 当前 | 预期 | 用途 |
| --- | --- | --- | --- |
| 真实工程（packages/typescript） | 326 文件（113 源码 + 35 dist 枚举 + 178 lib/@types；2026-10-13 修复夹具 dist/ 后复测，0 错误） | 【草案：随上游 TypeScript 主干演进，本仓无独立增长计划】 | 分配与墙钟的主锚负载 |
| 巨文件 | 单文件 ~107k 行 / 32K 对象字面量 | 同上 | 单文件解析/检查/打印压力位 |
| tiny-files | 512 文件 | 同上 | 并行调度与启动开销位 |
| 并行度 | 8 checker（16C/32T 主机） | 【草案】 | 容量与 GC 堆数决策依据 |

夹具态注记（2026-10-13，r32-comparison）：r28 时代后夹具根 `dist/` 曾丢失导致 `#enums/*` 导入全部 TS2307、文件图不完整（291 文件的破损态）；本会话用产品自举重建 `dist/` 修复。历史分配数字（866.0/811.5 MB）测于旧夹具态，与现行 326 文件态的数字不可直接比较；`@types/node` 现由仓库根 workspace node_modules 提供（22.20.1）。

文件图口径注记（2026-10-16，r38）：r38 重建的感官工程夹具为 **291 文件图**（113 src + 178 lib/@types）。与历史 326 文件图（多 35 个 `dist/enums/*.enum.d.ts`）的差已用 `--traceResolution` 在四个二进制上定位：现行工具链把 `#enums/*` 的 imports 目标代换到 `src/enums/*.enum.ts`（Go/r34 期/基线/当前四侧行为一致），dist 枚举不再进图；历史二进制在同一 291 图上读数同样低 ~4.7%，证明偏移来自夹具图。跨图绝对值按 1.046 系数折算，同图内比较不受影响（r38 报告 §5.1）。

分配口径注记（2026-10-13，r34）：旧锚点 371.0/521.5/465.8 MB 三节点数字全部测于 **check 恢复态**（`--outDir` 兄弟状态文件被后续运行读取，check 跳过、仅 emit；同程序全量态为 1,005.1 MB，r34 实测复现）。三节点间的相对关系仍有效（同态对比），但绝对值不是全量编译成本；现行门禁按全量态计量，陷阱细节与规避方法见 `docs/csharp-perf-method.md` §7.1。

量级越界 10×（EPSL §4.1）触发节点化地毯审计；夹具两侧 tsconfig 与源码必须逐字节相同（method.md §7）。

## 2. SLO 预算（防回潮线，非冲刺目标）

预算语义：节点审计或触碰对应面的轮次中，实测越过预算线 = 门禁红，须当轮解释（负载/环境态）或回滚。

| 指标 | 预算【草案】 | 锚点实测 | 测量口径 |
| --- | --- | --- | --- |
| 真实工程 CLR 总分配 | ≤ 1,050 MB（全量 check + emit 口径，r34 重设；旧线 ≤480 MB 测于 check 恢复态，见 §1 注记） | 950.2 MB（r38，3 run 带宽 <0.01%；r35 998.7 / r34 1,001.8 / r32 1,005.2 / r28 1,090.6、naot-svr 1,221.7，全量态累计 −18.3%；r38 夹具为 291 文件图，326 图折算 ~994 MB，图口径见 §1 注记与 r38 报告 §5.1） | 单行 `CLR allocated bytes`（进程总量），同夹具态、**删 outDir 兄弟状态文件**、交错 ≥3 组、带宽 <0.5 MB 才有效（method.md §7.1） |
| 分配相对 Go | 待 Go 侧重测后重设（旧锚 x5.2 测于旧夹具态 + r15 口径 Go 峰值，现不可直接除） | — | 同上 + Go 侧 GOGC=off |
| 重负载墙钟平均（11 负载族）对 Go 默认 | ≤ x1.50 | x1.384~x1.423（五次全量测量：r32 表 x1.397 / r34 首批 x1.423 / r34 复测 x1.398 / fresh 重建 x1.396 / r38 x1.384；真实值 ~x1.40） | 同批配对中位比值；控制组 medianRatio CI 含 1.0 |
| 最差单负载 medium-checkers-1 | ≤ x2.20 | x1.973（r38 表 AB150；r34 x2.070 / r32 x1.943） | 同上 |
| 巨文件 | ≤ x1.55 | x1.369（r38 表 AB150；r34 x1.393 / r32 x1.368） | 同上 |
| 启动类负载（version/help/empty-project） | ≤ x1.35 | x1.148~1.214（r38 表 AB150；r34 x1.22~1.24 / r32 x1.18~1.27） | 同上 |
| 大工程 noEmit 实际耗时（≥10k 文件、含 node_modules） | ≤ 30 s（r81 防回潮线；承诺线 28 s / 冲刺线 23 s 见 r81 plan §15，裁决 A/B/C/D 已按 plan §14 关闭，收尾状态见 `docs/csharp-perf-r81-closeout-decision.md`） | **28.72 s**（2026-10-28 用发布二进制三轮中位：30.36 / 27.75 / 28.72 s，49 条诊断、峰值 RSS 12.4~12.6 GB；历史锚 37.04 s 为 P0-1 修复后的重锚值） | clean 口径（不带 `--extendedDiagnostics`），同机轮转 3 轮取中位；当轮方差约 ±1.3 s，跨时段对比须同批两臂；**2026-10-30 复核为 30.92 s（31.46 / 30.88 / 30.92），同批 Go 参考 15.97 s 对记录值 12.45 s，说明窗口整体慢约 28%，判为环境而非产品回退；30 s 线判定必须带同批 Go 对照（报告 §33）**；锚点报告 `docs/csharp-perf-report-r81-vscode-baseline.md` §8 与 §25；门禁载体 = r81 P0-2 的 `bigapp` 夹具（外部锚为 VS Code 检出，不入库） |
| 大工程进程分配 | ≤ 55.0 GB（2026-10-30 重锚：16 checker 默认配置、VS Code 11,891 文件；旧锚 47.87 GB 在任何可构建状态下均不可复现，见报告 §34。「−2 GB」目标已按 r81 §16.10 与 §17 撤回，三项改动实测净降 4.805 GB） | **54.74 GB**（2026-10-30 HEAD 二进制两次 54.7412 / 54.7441 GB；pre-fix `81377b5` 为 59.55 GB）；同二进制 8 checker 51.52 GB、4 checker 49.63 GB | 单行 `CLR allocated bytes`，diag 口径，**必须锁定 checker 数**（4/8/16 分别为 49.63/51.52/54.74 GB，随 checker 数近似线性上升）；同一二进制重复运行稳定 ±0.008%，跨构建不可直接比；报告 §34。**2026-10-30 r90 更正：diag 口径含探针簿记，clean 口径（`GC.GetTotalAllocatedBytes`，不带 `--extendedDiagnostics`）基线 38.85 GB（r90-t02 三臂 38,853.9 / 38,854.4 / 38,854.7 MB），r90 改动后 **37.41 GB**（−3.7%）；两口径不可混比，本行以 diag 为准，clean 口径为 r90 起的第二锚（报告 §0.3）** |
| 大工程 GC 停顿 | ≤ 5.0 s | 6.7 s（r81 基线）；**2026-10-30 r90 clean 口径实测 6.1~9.4 s（`GC.GetTotalPauseDuration`，检查相位内），5.0 s 线为红** | `--extendedDiagnostics` 的 `GC pause time (process)`，同负载同协议；r81 plan §12。**r90 起加 clean 口径：`TSHARP_GC_ARM=none` 时在检查相位首尾读 `GC.GetTotalPauseDuration`/`CollectionCount`/`GetTotalAllocatedBytes`，不依赖探针（报告 §0.4）** |
| 产物等价 | 逐字节 100%（25 夹具） | 25/25（r27d/r28）；r38 复跑 6 夹具三方全等 + AB 逐对断言（25 夹具 full gate 未复跑） | 退出码 + stdout + 发射文件哈希 |
| safety 套件 | ≥ 90/96 且失败集合 ⊆ 已知基线集合 | 96/96（2026-10-22 修复后 program-emit 18/18、checker-relation-context 14/14 转绿；npm-process 属环境不稳定项，基线集合保留它，偶发失败不红；旗标枚举数 96） | docs 轮次报告口径 |
| 构建红线 | Release 0 警告 0 错误（含 analyzer 段与 AOT 验证） | 0/0（r28；r38 复跑 0/0） | `csharp/` 下 `dotnet build TypeScript.slnx -c Release` |

已知例外（不算回潮）：tiny-files-noemit 对自身基准 −12.8%（r18 DATAS 关闭的既有代价，换重负载 14~31% 的已接受取舍；r32 表 AB128 CI [1.05, 1.09]）。

## 3. 复杂度契约（热路径清单）

| 路径 | 复杂度上限 | 依据 | 承载物 |
| --- | --- | --- | --- |
| 解析（scanner→parser） | O(n)，n=源码长度 | 实测 ~0.9 µs/行（107k 行 0.094 s，r30 取证）；阶梯实测分配比 9.95~10.12×/10×输入（2026-10-11） | `--parser-ladder`（Compatibility 工程；探针 `--parser-ladder-probe`） |
| 检查器（单文件） | 【待勘：r14 归因显示关系引擎弥散（44.7% 分配、最大子帧 13.3% 为透传），复杂度契约未立】 | — | — |
| emit 打印 | 每文件一次写（全量缓冲） | r30 取证健康（单 `Utf8StringBuilder`） | 逐字节门禁已覆盖 |

硬规则：任何随两变量乘积伸缩的算法（O(n×m)）进热路径必须显式质询并记录裁决；解析阶梯已机械化（时间带宽 [4,26]、分配带宽 [8,12]，10× 输入步进），检查器/emit 契约待勘期间由 review 检查单承载。

## 4. GC 与运行时形态决策

| 决策 | 位置 | 依据 |
| --- | --- | --- |
| 产品：Server GC 编译期启用 + DATAS 关闭 | `GarbageCollectionAdaptationMode=0`（r18） | 重负载再快 14~31%；代价见 §2 已知例外 |
| 测量配置：工作站 GC / gen0 4 MiB / LOH 1 MiB | `docs/csharp-perf-method.md` §6（权威，不在此重复） | 各带实测数字。**注意（r33 修正）：该环境的 GC 行为与产品配置截然不同——工作站 GC 下真实工程 24 次 gen0、停顿 ~190ms；产品配置（Server GC）下同样负载全程 0.0ms 停顿、仅 1 次 gen0。跨环境搬运 GC 相关结论会失真，墙钟对比一律用产品配置（--no-gc-env）** |
| GC 堆数（HeapCount 4/8） | r31 双臂否决（表2） | 配置面已清零；r33 追加证实产品配置下停顿≈0，堆数/预算/延迟模式/latency 均无作用对象 |

## 4.1 GC 停顿前提修正（r33，2026-10-13；r34 再修正）

r26 以来多份文档引用「GC 停顿占墙钟 10~20%」。r33 在产品自身配置（烤制 Server GC + DATAS 关）下复测并宣布该数字是工作站 GC 测量环境的产物（产品配置「0.0ms 停顿、1 次 gen0」）。**r34 证明 r33 的复测本身落在 check 恢复态**（374 MB 分配正是恢复态家族，method.md §7.1），结论对全量负载不成立：

- 全量 check + emit（326 文件、状态文件已删、不带 `--extendedDiagnostics`）：进程 GC pause **81.5 ms**、gen0 3 次 / gen1 2 次 / gen2 2 次；带 `--extendedDiagnostics` 时其强制全量 GC 把读数抬到 0.22~0.24 s。
- 但停顿几乎不与墙钟竞争：no-GC region 把停顿压到 3.9 ms，全量负载墙钟中位仅 −0.90%（10 对，低于 1.1% 噪声下限，判不可分辨）——Server GC 的停顿大部分与并行 checker 工作重叠。剩余对 Go 的差距主体仍是每操作 CPU 常数，此结论不变，但「产品配置不触发 GC」的表述作废。
- no-GC region 复测（r34，含 `TSHARP_NO_GC_REGION_MB` 旋钮默认 2048 MB）：重负载收益不可分辨，`--version` 51.1 → 109.2 ms（+113%，击穿 §2 启动类预算），峰值 RSS 826 → 945 MB（+14%）。**否决**，ledger 表2 已更新该行。

## 5. 明确不做

单一事实源在 `.ai/perf-ledger.md` 表2（含否决理由与分解数据），本文件不重复。

## 6. 门禁接线表

| 预算项 | 执行载体 | 触发时机 |
| --- | --- | --- |
| 构建红线 | `csharp/.editorconfig` analyzer 段 + `Directory.Build.props` TreatWarningsAsErrors | 每次构建 |
| 复杂度契约（解析 O(n)） | `--parser-ladder` / `--parser-ladder-probe`（Compatibility 工程） | 触碰解析器的轮次 + 节点审计 |
| 分配 | 真实工程交错配对（§2 行 1） | 触碰分配敏感区的轮次 |
| 墙钟 | `tools/perf-cli.mjs` AB 交替批次（噪声下限 1.1%，本机批次分辨率 ~±1.5%，小于此判"不可分辨"） | 节点审计 |
| 产物等价 | bytecheck 脚本形态（25 夹具） | 每轮产品改动 |
| safety | 96 flags 套件（61 项断言数下限，`csharp/tools/safety-floors.json`） | 每轮产品改动 |
| 增量产物等价 | `node csharp/tools/perf-verify-incremental.mjs --label X --binary <dir>`（editbig 全量 + 3 轮编辑，128 产物） | 触碰增量/发射路径的轮次 |
| 新 analyzer 规则 | 变异探针先行（注入坏值确认会红） | 规则上线时 |

口径注记：三方对比表用三节点契约（Go 默认 / Go@400 / 优化前基准）；行级 p95÷min ≤ 3 判批有效；RSS 只在同批内比比值，跨会话不可比（r18 更正）；绝对耗时跨批次禁比（本机漂移 10~60%）。
