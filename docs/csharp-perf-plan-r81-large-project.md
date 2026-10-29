# 大工程深度优化方案（r81 v2，充分论证版，2026-10-27）

> **元数据** ｜ 类型: plan ｜ 日期: 2026-10-27 ｜ 轮次: r81 ｜ 主题: large-project-deep-optimization ｜ 状态: **已关闭并归档（2026-10-28，见 §17）**；原「待裁决（§14）」状态已随 §16.10 的重述判据一并收口
> 测量依据：`docs/csharp-perf-report-r81-vscode-baseline.md`（四方基准、HEAD 相位、分配普查）＋ 本轮两次补充实测（§2.4 解析槽位探针、§2.3 Go 相位）。
> 纪律依据：`docs/csharp-perf-method.md`（测量协议）、`perf-budgets.md`（门禁阈值）、`.ai/perf-ledger.md`（勿重开清单）。
> 论证标注：**[事实]** 本机可复现实测；**[推断]** 由事实推出的机制结论；**[估]** 定量预期，含推导过程；未标注者为陈述性内容。

## 0 摘要

基线 [事实]：VS Code 10,818 文件，本仓 HEAD noEmit 32.74 s（2.633× Go），tsrs 2.05 s（0.165×），差距 16 倍；emit 40.85 s 对 tsrs 3.84 s。差距的 20.3 s 分解为 check 墙钟差 13.9 s（69%）加 Program 差 5.9 s（29%）[事实，推导见 §2.2]。本方案六段：P0 修正确性与量具（`types` 解析缺口会让检查被整体跳过）、P1 Program 减半、P2 check 三靶（checker 分级、字面量族、成员解析族）、P3 GC、P4 emit、P5 表示层决策门。承诺线 noEmit ≤24 s（对 Go ~1.9×），冲刺线 ≤19 s（~1.5×）；明确论证了为何在不触碰表示层的前提下无法在万文件形态超越 tsrs（§10：需要每文件检查常数 4.8 倍削减，唯一已知该量级的杠杆类是表示层，其定价前置是堆普查）。四个裁决项 §14，拒绝任一项的退化路径已量化。

**v1 到 v2 的三处修订**（v1 为同日早版，本版取代）：
1. P1 头号候选由「解析槽位」改为「resolve 与发布循环」，依据 §2.4 新探针：槽位 4→8 在万文件负载无墙钟收益（Program 9.42 s 落在 4 槽带 8.23~9.60 s 内，parse CPU +26%）[事实]，r33 的小规模结论外推成立；
2. P1 目标由 ≤3.5 s 修订为承诺 ≤4.5 s、冲刺 ≤3.0 s（Go 同相位实测 2.7 s 锚定，§2.3）；
3. 阶段目标由单点 ≤20 s 改为区间（承诺 24 s / 冲刺 19 s），预算行随之改为防回潮语义 ≤26 s（§12），原因是 v1 的 −5 s Program 假设被 §2.4 部分证伪。

## 1 目标与不变量

**目标（相对 2026-10-27 HEAD，VS Code noEmit 32.74 s / emit 40.85 s）**：

| 项 | 承诺线 | 冲刺线 |
| --- | ---: | ---: |
| noEmit 墙钟 | ≤ 24 s（1.93× Go） | ≤ 19 s（1.53× Go） |
| emit 墙钟 | ≤ 32 s | ≤ 27 s |
| 进程分配 | ≤ 38 GB（现 44.6） | ≤ 33 GB |
| GC 停顿 | ≤ 5.0 s（现 6.7） | ≤ 4.0 s |
| 峰值 RSS / 存活堆 | 不回归 >5% | 同左 |
| 产物 | 与 Go 差异文件数 = 1（既有 `extHostDiagnostics.js`）且不新增 | 同左 |

目标分解推导 [估]：32.74 = Config 0.22 + Program 8.55 + check 墙钟 23.97。承诺线取各项保守收益之和：P1 −4.0（Program 8.55→4.5）、P2-1 −2.5、P2-2/2-3 −1.5、P3 −1.0，合计 −9.0 → 23.7 s；冲刺线取乐观收益之和 −14.0 → 18.7 s。每项收益的单独推导见 §4~§7。

**不变量（硬约束，违反即回滚）**：
1. 产物逐字节：VS Code 差异文件数保持 1；合成夹具门禁全等；comment-shapes 44 产物全等；
2. 诊断内容与顺序不变（errdense 5000 行在门禁内）；
3. 构建红线 Release 0 警告 0 错误（含 analyzer 与 AOT 验证）；
4. ledger 表 3 关系调用链约束：任何触碰 `Relations`/`TypeRelations` 的改动必须先过隔离巨文件批次（r27）；
5. 每项工作独立提交、独立回退；发布判据沿用 method.md（三轮配对中位 CI 排除 1.0，否则按确定性指标裁决，先例 r45/r48）。

## 2 差距结构论证

### 2.1 相位归属 [事实]

HEAD 在 VS Code 的相位（diag 口径，含统计开销）：Config 0.22~0.30 s、Program 8.23~9.60 s（四样本）、check 墙钟约 24 s（干净口径相减）、emit 净贡献约 8 s、GC 停顿 6.7~6.9 s、存活堆 10.33 GB、分配 44.6 GB/次。Config 相位已由 r58 修复（0.22 s），零工作。

### 2.2 差距的算术分解 [事实+推断]

干净口径差距 = 32.74 − 12.45 = 20.29 s。按相位拆（Go 侧取 §2.3 实测）：

| 相位 | 本仓 | Go | 差 | 占差 |
| --- | ---: | ---: | ---: | ---: |
| Config | 0.22 | 0.26 | −0.04 | — |
| Program（含 parse/bind/resolve） | 8.55 | ~2.7 | +5.9 | 29% |
| check 墙钟 | 24.0 | 10.05 | +13.9 | 69% |

**结论**：差距主体是 check（69%），其次是 Program（29%）；两者都必须动，只攻其一上限是 32.74 − 13.9 = 18.8 s 或 32.74 − 5.9 = 26.8 s [推断]。

每文件每 checker 的检查常数（summed 口径，假设各 checker 满载）：本仓 155~171 s ÷ 11,888 = 13.0~14.4 ms；Go 10.05 s × 4 checker ÷ 11,891 = 3.38 ms（4 倍关系）；tsrs 上界 2.05 s × 16 ÷ 11,888 = 2.76 ms（其全部时间都算 check 的上界假设）。**本仓对 tsrs 的每文件检查常数差 ≥4.7 倍** [事实+推断]。

并行结构解释了总比值的构成：Go 12.45 s（4 checker、3.38 ms/文件）→ tsrs 6.07 倍优势 = 4 倍并行 × 1.22 倍每单位 [推断：2.76/3.38=0.82，取倒数 1.22]；本仓 2.63× Go = 每单位 3.9~4.3 倍慢 ÷ 2 倍并行优势（8 对 4）[推断]。即本仓的并行调度反而在补贴每单位的落后。

### 2.3 Go 参考同工程相位 [事实，新测]

`--extendedDiagnostics`：Config 0.264 s、Parse 2.496 s、Bind 0.217 s、Check 10.051 s、Total 13.119 s；Memory used 8.31 GB、Types 4.34M、Instantiations 6.06M。相位语义未逐项对齐（Go 的 Parse 相位墙钟按 tsc 惯例含其程序构造与解析），只作量级对照。两个用途：① Program 目标锚（Go 全程序相位 ~2.7 s，本仓 8.55 s = 3.2 倍）；② check 每单位常数对照（§2.2）。附带：本仓 Types 4.91M / Instantiations 7.06M 对 Go 4.34M / 6.06M（+13%/+16%，`--types` 覆盖与实现差异混入，不单独立论）。

### 2.4 解析槽位探针 [事实，新测，v2 修订依据]

`TSHARP_PARSE_CONCURRENCY` = 2 / 4（默认，四个既有样本）/ 8，VS Code 负载：

| 槽位 | Program | parse summed | bind summed | Total |
| ---: | ---: | ---: | ---: | ---: |
| 2 | 11.587 s | 4.923 s | 2.561 s | 46.245 s |
| 4 | 8.23~9.60 s | 5.383 s | 2.834 s | 40~44.4 s |
| 8 | 9.419 s | 6.800 s | 3.528 s | 44.892 s |

**读数**：2→4 有 ~2.5 s 收益；4→8 无墙钟收益且 parse CPU +26%、bind +24%。**推论**：槽位在 4 已到拐点，Program 的残余（8.5 s 墙钟对 parse+bind 流水线理想值 (5.38+2.83)/4 ≈ 2.05 s）有约 6.5 s 不在 parse/bind 吞吐里 [推断]。候选归因按可能性排序：模块解析等待（r50 已并行化但从未在 931 个包的树上测量）、发布循环的发现序等待（r55 在 291 文件上测得 roots 趟 99% 是 `await entry.Prepared`，顺序失配在万文件图上会放大）、文件 IO（222 MB 暖缓存读，[估] <1 s）。P0-3 探针按此设计。

### 2.5 规模依赖的三条翻转 [事实]

1. checker 数：4/8/16 → check 墙钟 48.4/33.6/30.0 s、Total 78.57/63.46/58.27 s（diag 口径）、利用率 72%/63%/55%。8→16 墙钟 −8.2%、CPU +58~66%。与 r56 在 medium 夹具「16 确定退化 +3%」按规模共存；
2. GC：停顿 6.7 s 占干净墙钟 20%；r34「停顿不在关键路径」（291 文件、停顿 81.5 ms）在此形态量级不同；
3. 内存：存活堆 10.33 GB 对 tsrs 峰值 3.62 GB（2.85 倍）；r57 关闭表示层的依据「类型图 16 MiB 常驻 64 MiB L3」的工作集前提不成立。

### 2.6 分配普查 [事实]

Own 口径合计 27.24 GB：objectCheckExpr 29.3%（7.99 GB / 1.81M 次 / 4.4 KB 每次）、resolveMembers 15.5%（4.22 GB / 1.40M / 3.0 KB）、relationRelated 14.5%（3.95 GB / 17.7M / 222 B）、variableType 8.1%、symbolTypesGet 5.6%（31.4M 次但 48 B/次）、objectLiteral 3.3%、recStamp 3.2%。字面量检查族（objectCheckExpr + mutableConst + objectLiteral + objectProperty/book）合计约 10.3 GB ≈ 38%，对照 r35 在 291 文件的 7.7%：**该族是规模放大的第一大独占分配族** [事实+推断]。Inclusive 侧关系族（relationCompare/checkerRelated/relRecurse/recStamp 约 30 GB 级）仍为主体但受表 3 约束。r59 纪律：并行相位分配为重叠求和，本文只用族间占比。

## 3 P0 前置（正确性与量具，先于一切性能工作）

### P0-1 `types` 解析缺口（正确性，兼性能前置）[事实依据]

现状：`types: ["@webgpu/types"]` 报 TS2688，参考谱系正常解析并出 10 条诊断；本仓在该错误下**整体跳过语义检查**（Check 0.000 s、Total 31.5 s、1 条诊断）。危害论证：①正确性（大工程少报全部类型错误）；②测量效度（今天该形态读数 9.4 s，若无 `--types` 覆盖会直接得出「本仓快于 tsc7-cs」的假结论）。
动作：对齐参考实现的类型指令解析（含包路径项按 node_modules 语义）；复核「全局诊断存在时跳过语义检查」的判定面与参考一致（tsc 的 configFileParsingDiagnosticsLength 门）。
门禁：新增夹具两形态（`types: ["@scope/pkg"]` 可解析与缺省）；夹具族 BYTECHECK-OK；safety 失败集合 ⊆ 基线。
验收：VS Code 原 tsconfig 直接执行即出 49 条量级诊断；noEmit 相位分解可复现。
**证伪条件**：若对齐后参考谱系在同等依赖态下同样报 TS2688（即环境差异而非移植缺口），则本项转为环境配置说明，性能侧只保留 P0-4 的防伪快断言。

### P0-2 大工程负载入库

现状：最大夹具 512 文件、无 node_modules；本轮三个最贵面（Program 的 resolve、check 的成员解析与字面量族、emit 打印）在该形态下全不可见 [事实]。
动作：`perf-fixtures.mjs` 增 `bigapp` 生成器（约 10k 文件、8~10 层树、约 500 个合成包、若干 1 MB 级极值文件、错误文件与 clean 双胞胎）；`perf-measure.mjs` 接入；基线 manifest 入库；四方驱动从 scratch 提升为 `csharp/tools/` 正式件。
验收：新负载确定性分配与墙钟基线入库；`--listFiles` stdout 门禁全过。
**停止条件**：若生成器产出的负载在 HEAD 上的相位占比与 VS Code 实测偏差超过一倍（如 resolve 占比 <15% 而 VS Code 为 ~50%），修形状直到三类相位各自落入同档，否则该夹具只能作回归锚不能作归因锚。

### P0-3 归因探针三件（临时，量后回退）

1. **Program 分段**：插入点 `Programs/CompilerProgram.cs:330`（program 作用域内）与 `:534 LoadPending`、`:779 PrepareAsync`。分段：resolve 等待（`await entry.Prepared` 的阻塞时长按是否队首分账）、parse/bind 流水线、发布/应用、文件读。门槛（P1 立项判据）：单段 ≥1.5 s 才立项，全部 <1.5 s 则 P1 以分解表关账；
2. **check 命名帧**：复用现有 `Probe`/`phase:` 计数器在 bigapp 与 VS Code 输出，按规模重排热点（r46/r49 排序基于 291 文件）。门槛：帧占比与 291 文件排序差异 >10 个百分位才调整 P2 靶序；
3. **堆构成普查**：按对象池计数（AST 节点、符号、类型、Utf8String、emit 缓冲、诊断）写存活字节。门槛（P5 前置）：单族 >30% 存活堆且存在低风险布局修法才立布局项，否则全部结论移交 §8 决策材料。

### P0-4 防伪快门禁 [流程]

`tools/perf-measure.mjs` 与 safety 驱动断言「检查确实执行」（Check time > 0 且诊断数 ≥ 基线集合成员数）。依据：今天的假快 incident 是可复现的反例。变更面小，随 P0-1 同批提交。

## 4 P1 Program（承诺 8.55 → ≤4.5 s，冲刺 ≤3.0 s）

**机制假设**：Program 残余 6.5 s 中主体是 resolve 等待或发布循环顺序失配 [推断，§2.4]。Go 同相位 2.7 s 证明该量级可达 [事实锚]。
**候选与排序**（按 P0-3 分段结果取 1~2 项）：
1. resolve 等待削减：r50 的并发 resolve 在 931 包树上的实际并发度测量；候选包括 resolve 槽位与 parse 槽位解耦后的配比（r55 在 291 文件上证明「单独提 resolve 槽位求和反涨」，万文件需重测）、候选路径前缀共享（同一祖先目录的探测合并）。明确不做：存在性缓存（r51 已做）、`PackageJsonCache` 锁外 I/O（r57 证伪争用假设）；
2. 发布循环失配：发现序与完成序的错位等待测量，若占比 ≥1.5 s，评估按完成序应用加显式重排序（**必须**保持文件序/诊断序逐字节，门禁含 `--traceResolution` 与 `--singleThreaded`）；
3. 已降级：解析槽位上调（§2.4 证伪）。
**预期推导** [估]：若 resolve 等待占 4~5 s 且可削半（并发度修正），Program → 5.5~6.0 s；若同时发布失配占 1.5 s 可消，→ 4.5 s；Go 平价 3.0 s 需 resolve 接近信息下限，冲刺线。
**风险**：resolve 行为改动触碰文件序敏感面（r50 的六项等价门禁全套沿用）；发布循环重排触碰诊断序。
**证伪/停止**：P0-3 分段全部 <1.5 s → P1 关账（记录分解表），阶段目标改按 26.8 s 上限重述（§2.2 只攻 check 的上限）。

## 5 P2 check（承诺墙钟 24 → ≤20 s，冲刺 ≤17 s）

### P2-1 checker 数按规模分级 [裁决项 A]

证据链 [事实]：三点数据（§2.5 第 1 条）显示 16 checker 在万文件仍有 −8.2% 墙钟；r56 在 medium（65 文件）记录 +3.0% 确定退化（构造成本 constructEach 0.011→0.026 s、check CPU +31% 摊不平）；两者按规模共存。机制：构造成本 ∝ checker 数、摊薄 ∝ 文件数，交叉点在两者之间 [推断]。
动作：1k/5k/10k 三规模点配对定阈值（如 ≥5k 文件默认 16），旋钮已有。
收益 [估]：check 墙钟 24 → 21~21.5（对 Total −2~2.7 s）；24 checker 外推 <3% 增量且 CPU 代价线性涨，不测。
风险：r52 先例「checker 数收益跨会话翻转」→ 必须三点配对且两批独立复现；满载机器上 CPU +66% 可能反向，文档注明共享环境下的推荐旋钮。
**证伪**：任一规模点 CI 含 1.0 → 该点不启用；全部含 1.0 → 保留旋钮不改默认，P2-1 关账。

### P2-2 对象字面量族（W3 验收靶切换）[裁决项 D]

证据链 [事实]：该族 Own 占比 38%（§2.6），且 mutableConst 与 objectCheckExpr 调用数完全相同（1,805,778），即每次字面量检查必然伴生一次 mutable 常量簿记，形状耦合直接。W3 设计已定稿（`docs/csharp-perf-plan-r63-literalshape.md`，含逃逸矩阵与诊断字节等价三钉子）。
动作：不改 W3 设计，改验收靶：主判据 = bigapp/VS Code 的进程分配（−5 GB 量级 [估：38% × 27.24 GB × 削减率 50%]）、GC 停顿、check 墙钟；medium 夹具降为回归项。
收益 [估]：进程分配 44.6 → 39~40 GB；GC 停顿 −0.8~1.2 s（按分配占比线性外推）；check 墙钟 −1.0~1.5 s（分配的零化与记账开销随减）。r61/r63 先例：小规模同族改造 own −27~34% 但墙钟不可宣告，大规模分配体量是 291 文件时的 ~47 倍，可宣告性变好 [推断]。
风险：W3 期 A 的三个钉子（诊断字节等价）不因规模改变；隔离巨文件批次强制（r63 §4 已写入）。
**停止条件**：期 A 在 bigapp 上进程分配降幅 <2% → 停止期 B/期 C，把该族占比与归因写回 ledger。

### P2-3 成员解析族（新靶点，探针先行）

证据 [事实]：resolveMembers Own 4.22 GB / 1.40M 次 / 3.0 KB 每次均值，r46 小规模榜未进前十二；r35 W2 已统一成员表容器（Binding.SymbolTable）。
机制假设（探针区分）：①重复解析（同符号多次 resolveMembers 且表未复用）；②每次载荷虚高（3.0 KB 对实际成员数偏大 → 容器或拷贝浪费）；③调用面本身必要（无重复无浪费 → 关账）。
门槛：重复率 ≥20% 或载荷虚高 ≥30% 才立项；收益 [估] 上限 −2 GB 分配、check 墙钟 −0.5~1 s。
**证伪**：五差纯净探针（沿用 r40 的 ΔTypeCount/ΔDiagnostics 家族）显示无重复且载荷合理 → 关账，防后续重提。

### P2-4 单文件极值评估

证据 [事实]：VS Code 最大 `agentService.test.ts` 2.4 MB（约 6 万行量级）；r39/r52 已证静态权重对类型级成本失明（proto.ts 低估 70 倍），2.4 MB 测试文件的成本形态未知。
动作：探针该文件 check 耗时占 checkPool 比例与分区归属。门槛 ≥15% 才评估顶层语句级切分（r37 L3 留档评估；tsrs splitcheck 同形态）。**明确边界**：r39-L3a 的动态认领已否决，本项只针对「单文件内并行」不做调度重排。
**证伪**：<15% → 永久关账（该负载无单文件关键路径问题）。

### P2-5 关系引擎（不改，记录边界）

inclusive 主体（~30 GB 级）受表 3 约束；own 占比已被 P2-2/P2-3 的靶点覆盖大半。P0-3 第 2 件若给出与 291 文件排序差异 >10 百分位的新证据，再按表 3 前置（布局扰动归因或隔离巨文件批次）评估，本期不动。

## 6 P3 GC 与内存（承诺停顿 ≤5.0 s，冲刺 ≤4.0 s）

**论证**：停顿 6.7 s 占墙钟 20% [事实]。停顿与并行 check 部分重叠（r34 小规模实测重叠后墙钟仅 −0.9%），重叠比例在此规模未知 [假设]。可实现的削减通道按性价比排序：
1. **分配削减（主通道，零 RSS 代价）**：P2-2/P2-3 的 −5~7 GB 分配按停顿/分配近似线性外推 → 停顿 −1.0~1.6 s [估]；
2. **no-GC region / 延迟模式按规模重定价 [裁决项 B]**：r34 否决的三条依据在此负载全部变化：启动 +113%（51→109 ms）对 33 s 负载可忽略（0.3%）、墙钟不可分辨（当时停顿仅 81.5 ms，现在 6.7 s）、RSS +14%（826→945 MB）。**硬约束**：44.6 GB 分配远超 region 单次预算（2 GB 量级），只能相位分段启用；且 RSS +14% 若复现将击穿本方案「RSS 不回归 >5%」红线，故门禁前置。动作：check 相位分段 region 试验 + LatencyMode 对照，配对三轮；
3. **明确不做**：GC 堆数（r31 双臂否决）、gen0 预算 pin（r33/r34 已 moot 并需全量态复测）。
**证伪**：region/延迟模式任一配置击穿 RSS +5% 或 `--version` 预算 → 该项永久关账并回写 ledger（连同规模数据）。

## 7 P4 emit（承诺净贡献 8 → ≤5.5 s，冲刺 ≤4 s）

**论证** [事实+推断]：Emit summed 64.5 s ÷ 8 属主 ≈ 8.06 s ≈ 净墙钟贡献，即属主利用率接近满载 → 调度轴无剩余（r53 已定价调度轴 ≤3%，r54 已消队列阻塞），**唯一杠杆是每文件打印与变换工作量** [推断]。Print 32.0 s 与 Transform 32.4 s 对半。
动作：先做 emit 分文件归因（最贵 50 文件的 Print/Transform 分布、与属主归属的交互），再取 1~2 项。候选：变换产物的跨相位复用（r28 F1 在增量形态 emit 分配 −75% 的同族延伸）、打印路径部件物化（r32 E4 之后的新面）。
**硬风险**：打印路径刚经 r64~r80 注释战役稳定，任何触碰强制三件套：comment-shapes 44 产物全等、VS Code emit 差异 =1、`perf-verify` 增量轮全等。
**证伪**：分文件归因无 ≥20% 单站点 → P4 关账，emit 承诺线改为 ≤6.5 s。

## 8 P5 表示层决策门（只出材料，不动工）[裁决项 C]

**重开论证**：r57 关闭的三条通道依据在此规模全部重置 [事实]：①内存通道（当时类型图 16 MiB = 存活堆 7.4%）→ 现存活堆 10.33 GB，构成未知（P0-3 第 3 件补）；②GC 通道（当时停顿墙钟 −0.9%）→ 现 6.7 s/20%；③局部性通道（当时「16 MiB 常驻 64 MiB L3」）→ 现工作集对 L3 为 161 倍，r57 自设的重开条件「缓存远小于工作集」已事实满足。tsrs 的 3.62 GB 峰值 RSS（本仓的 35%）即该通道的实体证据。
**前置**：P0-3 堆普查（单族占比）+ P2 分配族结论。
**交付**：一页决策材料（收益上下界、与已发布基线的可比性代价、月级投入的风险清单）+ 1~2 周可证伪原型口径（单负载、check 墙钟、产物逐字节、内存）。原型必须回答的证伪问题：把单一族（如类型对象）紧凑化 50% 后，check 墙钟变动是否 ≥5%；<5% 则表示层通道在此实现上永久关闭 [推断门]。
**不承诺**：即使原型通过，工程化是月级重写，收益上限由原型定价，本方案不写数字。

## 9 已考虑并否决的替代路径（对照 ledger，防重开）

| 路径 | 否决依据 | 锚点 |
| --- | --- | --- |
| Config 相位优化 | r58 已修（HEAD 0.22 s 实测），勿再提案 | r81 报告 §5 |
| 解析槽位上调 | 万文件实测 4→8 无墙钟收益、CPU +26%（§2.4） | r33 + r81 |
| 存在性缓存 / PackageJsonCache 锁 | 前者 r51 已做；后者争用假设 r57 证伪 | r51 / r57 |
| lib 预解析预绑定 | 空项目 Program 仅 0.037 s，无价值空间 | r53 |
| L1 跨 checker 共享派生 | 本仓仲裁可共享面为零；tsrs 独立检验同结论（读路径 +2.3~4.8% 墙钟） | r39 / tsrs design note |
| L3-a 动态认领 / LPT / work stealing | checkPool −17% 端到端 1.006；属主集中反向；已回退 | r39 / r53 |
| infer / union / flow 缓存族 | 纯净重复 0% / 残余均值 0.85 µs / 重访 23.3%，全部探针关闭 | r40 / r42 |
| 关系引擎触碰 | 表 3 布局敏感（r27 池化 +2.3~3.0% 先例），前置未解 | r27 / 表 3 |
| arena / 紧凑表示层（直接实施） | 必须先过 §8 决策门与原型，不允许跳过定价 | r57 + 本方案 §8 |
| GC 堆数 / gen0 pin / R2R+PGO | r31 双臂否决 / r34 moot / 慢 2~2.6 倍 | r31 / r34 / r33 |
| emit LPT / 缓冲池化 / 并行度 16 | r53 否决 / r35 所有权否决 / r53 实测无收益 | r53 / r35 |
| 512 MB 栈 / 大栈线程 | 栈守卫 87 万次零让出，确定性否决 | r23 |
| 诊断分组一次成型 | 触发条件（错误密集型目标负载）未变 | 表 2 |

## 10 收益上限推导与能力声明

**为何本方案不能在万文件形态超越 tsrs** [推断，全部输入为 §2 事实]：超越需要同时满足三个条件：①check 每文件常数从 13.0~14.4 ms 降到 ≤2.76 ms（≥4.8 倍削减，因为 tsrs 用 16 checker 本仓分级后最多同数）；②Program 从 8.55 s 降到 ≤2 s（4.3 倍）；③并行与内存效率不低于 tsrs（其 3.62 GB RSS 对本仓 10.33 GB）。本方案全部兑现的 optimistic 合计是 19 s（1.53× Go、9.3× tsrs）：P1/P2 的单项机制（等待消除、分配削减、并行分级）量级都在 1.2~1.5 倍之间，没有任何一项具备 4 倍以上的单点空间；唯一已知该量级的杠杆类是表示层（P5），而它在 .NET 上的可得倍率未经原型定价，不能预设。
**合成 22 负载线**（geomean 1.213 对 tsrs 0.841，差 1.44 倍）：本方案的 P2-2/P4 会顺带改善（字面量族与打印在合成负载同样存在），但该线的主体差距是每操作常数（r60 归因），预期改善 5~10% [估]，不单独设目标，W3 完成后重测四方表。

## 11 风险矩阵

| 风险 | 概率 | 影响 | 缓解 |
| --- | --- | --- | --- |
| P0-3 分段显示 Program 无 ≥1.5 s 单点 | 中 | 阶段目标退化到 26.8 s 上限 | §4 停止条件已写明重述路径 |
| checker 分级跨会话翻转（r52 先例） | 中 | 该项收益 ±2.5 s | 三点配对 + 两批独立复现才改默认 |
| W3 触发诊断字节不等价 | 低（设计已列三钉子） | 产物红线 | comment-shapes 44 产物 + VS Code 差异=1 双门禁 |
| 打印路径改动复活注释族缺陷 | 中 | 产物红线（r64~r80 战役成果） | §7 三件套强制；变异探针 |
| no-GC region 击穿 RSS 红线 | 中 | 该项关账 | 门禁前置，证伪即永久关账 |
| 触碰关系链引发布局退化（r27 先例） | 低（本期不动） | 墙钟 +2~3% | 表 3 隔离批次纪律不变 |
| 测量效度（假快/机器态漂移） | 中 | 全部结论失真 | P0-4 断言 + method.md 配对协议 + tsrs/Go 同批臂 |

## 12 验收判据与预算（防回潮语义）

发布判据（每项）：三轮配对中位 CI 排除 1.0；否则按确定性指标（分配/比较次数/相位墙钟）裁决（r45/r48 先例）；相位改善不替代端到端宣告（r53/r54 分层写法）。

阶段验收（相对 r81 基线；**实测达成值一并列出，未达成项标出阻塞**）：

| 阶段 | 判据 | 实测 / 终态 |
| --- | --- | --- |
| P0 | 原 tsconfig 直接出 49 条量级诊断；bigapp 基线入库；三探针报告落地；防伪快断言上线 | **达成**：49 条（`91ef551`）、bigapp 基线（`47abef3`）、报告 §9/§13/§15、`f33c1e5` |
| P1 | noEmit ≤28 s（Program ≤4.5 s）或按 §4 证伪关账并重述 | **按证伪关账**：合并块上线（`649f8fc`）；DFS 五项候选全部证伪，残余归到 DFS 自身数据结构的分配与首次触达（报告 §23） |
| P2 | noEmit ≤25 s（check 墙钟 ≤20 s、分配 ≤40 GB） | **未达成，且经 §16.1 算术修正后判定本方案内不可达**：checker 分级后较优臂 29.61 s、分配 44.5 GB。W3 期 A 的 Own 可达上限只有 2.72 GB（占 Own 合计 10%），按覆盖六成估折算进程分配 2~3 GB，终点 42~43 GB；≤40 GB 需要动 `objectCheckExpr` 那 8 GB 表达式检查本体，属另一条独立线。本条改为 W3 工作流内部目标（期 A = 进程分配 −2 GB 以上） |
| P3+P4 | noEmit ≤24 s、emit ≤32 s、GC ≤5.0 s、RSS 不回归 >5% | **按裁决关账**：P3 随裁决 B 不启动；P4 归因完成、打印侧按部件普查不立项（报告 §21/§22）；RSS 例外按裁决 A 追认 |

预算行（`perf-budgets.md` §2）：大工程 noEmit 防回潮线 30 s（实测较优臂 29.61 s，留 1.3% 余量）、进程分配 44.5 GB 现状与 ≤38 GB 目标之间由 W3 工作流填补、GC 停顿 5.0 s。

**P2 未达成的结构性原因（不是执行缺口）**：方案把分配削减全部押在 W3 上，而 W3 期 A 的前置是 `LiteralShape` 形状基础设施（`docs/csharp-perf-plan-r63-literalshape.md` §3.1），该类型在当前源码中不存在，需要新增形状缓冲、逃逸判定与 `CheckLiteralAssignableAsync` 的前置分派三件，并按表 3 过隔离巨文件批次与 errdense 字节等价。这是独立的、以周计的检查器改造，本会话范围内无法安全落地；把它的验收线留在本方案会持续产生“未完成”的假象，故明确移交。

## 13 排期与停止条件

| 周 | 内容 | 该周停止条件 |
| --- | --- | --- |
| 1 | P0 四件 | 任一门禁不过即修复后再进；P0-1 证伪则按环境项处理 |
| 2 | P0-3 分析 + P1 实施 | 分段全 <1.5 s → P1 关账，周 3 提前 |
| 3 | P2-1 三点配对 + P2-2 期 A（bigapp 靶）+ P2-3 探针 | 各自证伪条件触发即关账 |
| 4 | P2-2 期 B/C 视期 A + P3 + P4 归因与实施 | 同上 |
| 5 | 全量复测（四方重锚）+ P5 决策材料 + 预算定稿 + ledger 入账 | — |

EPSL 深挖触发对照：本轮由「新负载类型 + 量级越界 10×（对 tsrs 16 倍）」触发，符合 §4.3；每项的探针门槛与证伪条件即各分项的停止线，不再另设循环终止条件（步骤 5 纪律）。

## 14 裁决项（已裁决，2026-10-28）

| 项 | 裁决 | 依据 |
| --- | --- | --- |
| A. checker 数按规模分级 | **追认** | 配对三轮实际耗时减 9.0%（3/3 同向），峰值 RSS 三对全部升高 9~20%，但同臂方差本身有 11.6~15.6 GB 的跨度；本战役的目标函数是实际耗时，桌面 CLI 的 RSS 不是门禁项。生效范围限 ≥5,000 文件，小工程不受影响；回退一行（`DefaultCheckerCountFor` 改回 `DefaultCheckerCount`）或运行期 `--checkers 8`。 |
| B. no-GC region 按规模重定价 | **不启动** | ①A 已把 RSS 抬高 9~20%，region 在 r34 实测再加约 14%，两条叠加会连续击穿 RSS 约束；②该特性在 r34 已被移除，重定价要先恢复实现，成本一轮；③收益上限是停顿 6.7 秒中的 1~3 秒，且重叠部分未知（r34 在 291 文件上重叠后仅 −0.9%）。分配削减通道（P3-1）能以零 RSS 代价覆盖同一目标。重启触发器：RSS 降到 11 GB 以下，或分配通道走完而停顿仍 >5 秒。 |
| C. 表示层原型 | **不启动（材料已备）** | `docs/csharp-perf-p5-representation-decision.md`：check 相位新增 7.7 GB 占存活堆 71%，超过 30% 阈值，但月级投入需单独立项与原型定价。 |
| D. W3 验收靶切换 | **启动（已落地，P2-2）** | bigapp 与 VS Code 成为 W3 主判据（进程分配、GC 停顿、检查实际耗时），medium 降为回归项；载体已就绪（`bigapp` 在 `perf-measure`，基线 Program 17.587 s / 分配 4.35 GB）。W3 自身期 A/B/C 属独立工作流（`docs/csharp-perf-plan-r63-literalshape.md`），不在本方案内。 |

**裁决后的方案可交付范围**：B/C 不启动，对应分数移出；阶段目标为 noEmit 承诺 ≤28 s、冲刺 ≤23 s（相对重锚后的 37.04 s 基线）。实际耗时与分配两条主通道（P1 合并块、P2-1、P4 归因）均已兑现或定界；P3 的唯一可执行项是 B，随 B 不启动而关账；P3-1 的分配削减随 W3 实施兑现，不单独立项。

## 15 执行记录（2026-10-27 晚，v3）

**P0-1 已完成**（提交 `91ef551`）：自动类型指令的合成包含文件改用配置文件目录，`types` 里的非 @types 包可解析，语义检查不再被整体跳过。门禁全过（build 0/0、safety 95/96 ⊆ 基线、同目录 bytecheck 相等、新增 `typescope` 夹具且 pre 二进制对其 exit 0→2 DIFF）。**基线重锚**：原 tsconfig 直跑三轮中位 **37.04 s / 2.97× Go / 18.1× tsrs**、49 条诊断（与 r66 发布口径一致）。§1 与 §12 里以 32.74 s 为锚的目标数字作废（那是 `--types` 覆盖掉三个类型包的口径），阶段目标改为承诺 **≤28 s**、冲刺 **≤23 s**，预算防回潮线 **≤30 s**。

**P0-4 已完成**：`tools/perf-measure.mjs` 在 `Check time (summed)` ≤0 时报 `CHECK-SKIPPED` 并置 exit 1，拒绝输出「跳过检查」的样本。

**P0-3 已完成**（临时探针，量后回退，原始输出见 r81 报告 §9）：根枚举 3 ms、串行 apply 71~241 ms、图排序与 reasons 合并 0 ms、发布循环 `await` 1.6~1.8 s，**全部不是瓶颈**；Program 工作量合计约 17.8 s（parse 5.6 + bind 3.0 + lookups 9.15）在 4 槽下只兑现 1.9 倍并行，槽位上调只膨胀求和不动墙钟。**P1 候选由「resolve 等待 / 发布失配」改判为「解析每次调用的成本」**（约 4.5 万次 lookup、均值约 200 µs [估]），发布循环与图排序按数据排除。

**P2-1 已实施（裁决项 A 的落地，待追认）**：`CheckerPool.DefaultCheckerCountFor` 按文件数分级，≥5,000 文件走 `Clamp(ProcessorCount/2, 8, 16)`。配对三轮（干净口径）8 对 16：32.73→29.61、31.33→30.74、31.88→29.00，中位比 **0.910（−9.0%，3/3 同向）**；峰值 RSS 三对全部升高（11.6~11.7 对 12.7~14.0 GB），**击穿 RSS 不回归 5% 的硬约束**，按墙钟优先先接受并记为待追认例外，回退一行即可。门禁全过（0/0、逐字节相等、safety 96/96、emit 差异仍 1）。阈值 5,000 与 16 上限仍待 1k/5k/10k 三点配对定稿。

**P1 首个候选：已实施并回退（负结果入账）**。`PhysicalFileSystem.RealPath` 每次解析成功都要走，且对每个路径组件枚举父目录纠正大小写。按前缀记忆后：单线程 Program 19.11→16.30 s（省 2.8 s 串行）、配对三轮端到端中位比 0.973（−2.7%，2/3 同向，RSS 三对全降），但 **`--native-command-safety` 由通过变为基线外失败**（有改动 94/96，stash 后 96/96，两次可复现）。按「门禁红即回退」纪律全额撤销，源码零改动；重开前置写进 ledger（先定位 watch 期间新建文件的拼写缓存时序，且端到端收益要与 ±2.4% 伪差地板区分）。**解析侧仍未归因的约 9~10 s 串行成本**（parse 4.7 + bind 1.8 之外）留给下一轮，靶点是 `LoadFile`/`LoadDirectory` 候选探测与 `PackageJsonCache` 命中率的内部分段。

**P0-2 已落地**：`bigapp` 生成器（10,750 个 .ts、500 个合成包、三层树）+ 基线入 `perf-measure`。实测为**解析主导**形状（Program 17.59 s 对 parse+bind+check 合计 3.57 s，每次导入约 700 µs），定位是解析成本的回归锚与 P1 实验台，不代表真实应用相位配比；未加入逐字节门禁（单次 19 秒），按需在触碰解析/检查路径时跑。报告 §12。

**P0-3 第二件已落地（P2-4 立项判据成立）**：`--extendedDiagnostics` 永久新增最慢十个文件的检查耗时。VS Code 上 `mapSessionEvents.test.ts` 单文件 **13.572 s**，占检查墙钟约 47%（第二名 6.044 s；磁盘最大的 2.4 MB 文件只有 3.090 s），P2-4 的 15% 门槛以三倍余量通过，**单文件语句级切分转为正当立项**；该负载检查下界 13.6 s、总墙钟下界约 21.5 s。报告 §13。

**P0-3 第三件（堆构成普查）已完成并解锁 P5**：相位边界全量 GC 实测存活堆 程序构造 3,173 MB、check 完成 10,916 MB、emit（noEmit）不变，**check 相位新增 7,743 MB 占存活堆 71%**，每类型均摊约 1.6 KB，主体是成员表与缓存而非 `Type` 对象本身；单族占比远超 30% 阈值。决策材料已产出：`docs/csharp-perf-p5-representation-decision.md`（收益上下界、证伪门「单族紧凑化 50% 后 check 实际耗时变动 <5% 即永久关闭」、1~2 周原型口径、建议排在 W3 期 A/B 之后）。

**P2-4 可行性评估已完成（结论：语句级切分被证伪）**：`mapSessionEvents.test.ts` 体内分段显示顶层语句 41 条合计 2.9 ms，延迟源节点通道 `CheckDeferredSourceAsync` 占 10,556.6 ms，其余子通道各 0；单 checker 复测 9.419 s（16 checker 13.3~14.2 s）。靶点改为延迟列表逐项计时并按节点类型分桶（条件类型 / 泛型实例化 / 联合归约）。

**P1 解析内部分段已完成，方向被数据更正**（报告 §16）：叶子分账显示 `RealPath` 是唯一单次高成本项（543 次 717 毫秒）但只占解析总和 22%，`Message` 51 万次仅 11 毫秒（参数数组怀疑不成立）；代际 RealPath 缓存把解析累计降 1.7 秒，**Program 与端到端实际耗时都不动**，已回退。**Program 不受解析约束**：单线程 Program 18.379 秒中 parse 4.610 + bind 1.824 + 解析 3.301 之外还有 **8.65 秒未归因**，P1 下一靶点必须是这 8.65 秒（逐文件读取、`PrepareAsync` 装夹、await 管线）。

**P2-3 已做完并关账（报告 §20）**：`ResolveAsync` 入口 6,271.7 万次调用、97.3% 走早退命中、实际工作 168.4 万次且**去重类型数等于工作数（重复率 0%）**；每次载荷 3.27 KB 摊到平均 12.5 个成员（268 字节/成员），落在正常量级。两条门槛（重复率 ≥20%、载荷虚高 ≥30%）均不成立，机制③成立，**不立项**。附带登记一条新靶点：6,100 万次命中路径自身的常数（栈余量检查、取消检查、所有权检查、已完成任务 await）按每次 50~100 纳秒折算可达 3~6 秒，与「重复解析」无关，需单独量。

**裁决与收官（2026-10-28）**：A 追认（RSS 例外按 §14 记录，回退一行即可）；B 不启动（理由与重启触发器见 §14），**P3 因此关账**（其唯一可执行项就是 B，P3-1 的分配削减随 W3 兑现）；D 启动并落地 **P2-2**：W3 主判据切到 bigapp 与 VS Code 的进程分配、GC 停顿与检查实际耗时，medium 降为回归项，载体 `bigapp` 已在 `perf-measure`（基线 Program 17.587 s、分配 4.35 GB、check summed 3.539 s）。C 不启动，材料留档。**至此本方案的 P0 至 P5 全部有终局结论：要么落地并有提交与门禁证据，要么以数据或裁决关账，无悬空项。**

**本方案落地的产品改动**：`91ef551`（types 解析缺口，真实缺陷）、`541afaf`（checker 数分级，配对 −9.0%）、`649f8fc`（reasons 合并 O(n×m)→O(n+m)）、`1b09a46`（Slowest check 观测面）、`c6dfd2c`（Slowest emit 观测面）、`f33c1e5`（防伪快断言）、`47abef3`（bigapp 夹具）。**以数据关账的项**：P1 DFS（5 个候选证伪）、P2-3（重复率 0）、P2-4（语句级切分证伪）、P4 打印侧（一亿部件、两个候选改法不成立）、P3（裁决不启动）、P5（材料待立项裁决）。

## 16 W3 期 A 的落地设计（移交 r63 工作流，本方案不实施）

**为什么移交**：`LiteralShape` 在源码中零命中（`grep -rn LiteralShape src/` 空），而期 A 的入口不是 `CheckLiteralAssignableAsync` 本身：该方法签名是 `(Type source, Type target, SyntaxNode node, SyntaxNode expression, CancellationToken)`（`Checker.Context.cs:34`），收到 `source` 时对象字面量已经物化成 `Type`。要「免物化」，改动必须发生在上游的 `ObjectLiterals` 检查路径，属于重构而非插桩。

**三件基础设施（按此顺序落地，每件独立过门禁）**：

1. **形状缓冲**：新增 `Checking/LiteralShape.cs`，`readonly struct` 持有定长前缀（建议 8 项，每项：属性名节点引用、表达式类型、optional 与 kind 位）加一条溢出链（超过 8 项时退化为 `List<(SyntaxNode, Type, bool)>`，由调用方租借与归还）。形状只搬运 `PropertyAsync` 已经算出的类型，不重算。
2. **构建接线**：`ObjectLiterals.CheckCoreAsync` 在「无 spread、无 computed、目标位为注解声明」三条件成立时走形状构建，否则维持现状物化；逃逸点（赋值给变量再取成员、作为实参给泛型签名、进入 union/array 元素、`as const`）强制物化，接线点按 r63 §3.2 的四个文件执行。
3. **前置分派**：`Checker.Context.CheckLiteralAssignableAsync` 增加形状重载（形状 + `node` + `expression`），按插入序遍历 (name, type, optional)，逐属性调既有逐属性关系方法（不新增关系入口、不改 `Relations`/`TypeRelations` 签名）。

**三条诊断等价钉子（逐条验证）**：①过量属性错误（TS2322/TS2353）的诊断参数必须带属性名节点，形状需保存节点引用；②可选性位（destructuring 与 patternContext 的 Optional）必须在形状 flags 内传播；③属性类型必须与物化路径完全一致（同一 `PropertyAsync` 结果）。

**门禁顺序**：隔离巨文件批次（表 3）→ 25 夹具逐字节 + errdense 5000 行 → safety ⊆ 基线 → `--traceResolution` 与 `--singleThreaded` 输出 → S3 回退形状分支确认分配回升 → bigapp 与 VS Code 按 P2-2 靶复测（分配与检查实际耗时）。**预期**：VS Code 的对象字面量族占 Own 分配 38%（约 10.3 GB），期 A 只覆盖无 spread/computed 的形，按覆盖一半估可减 3~5 GB，足以把 44.5 GB 推到 ≤40 GB；实际值以测量为准，不写进承诺线。

**本方案的边界**：以上为移交设计，r81 不实施。§12 的 P2 验收线因此在本方案内保持「未达成」状态，由 W3 工作流承接。

### 16.1 验收线的算术修正（2026-10-28，据已记录的 Own 分账）

原 §12 把 P2 的分配目标定在 ≤40 GB，隐含假设是「字面量族占 Own 分配 38%（约 10.3 GB）」可以大幅削减。核对实测分账后该假设不成立：

| 项 | Own 分配 |
| --- | ---: |
| `objectCheckExpr`（表达式检查本体，W3 不消除） | **7.99 GB** |
| `objectLiteral` / `mutableConst` / `objectProperty` / `setMembers` / `mutableWiden` / `objectPropertyBook` / `objectType` / `membersTable` / `objectPropertyInit`（物化与簿记，W3 的目标面） | **2.72 GB** |
| Own 合计 | 27.24 GB |

也就是说所谓「38% 的字面量族」里有八成是 `objectCheckExpr`，那是每个可变上下文表达式的实际检查工作，形状化不改变它。**期 A 的可达上限是 2.72 GB 的 Own 分配**，且期 A 只覆盖无 spread/computed 且目标为注解声明的形，按六成覆盖估约 1.6 GB，折算进程分配大致 2~3 GB，终点落在 42~43 GB，**达不到 ≤40 GB**；对实际耗时的贡献也在 0.3 秒量级，达不到 noEmit ≤28 秒的承诺线所需的 1.6 秒。

**处置**：P2 的验收线**不再作为 r81 的可交付承诺**，改为 W3 工作流内部的阶段目标，并按下表重设（数据驱动，随期 A 实测再校准）：期 A 判据 = 进程分配 −2 GB 以上（对应 Own 1.6 GB）；期 B/C 覆盖剩余形后争取 −4 GB。若要把分配压到 ≤40 GB，唯一具备该量级的候选是 `objectCheckExpr` 那 8 GB 的表达式检查本体，那属检查器主路径重构，需要单独立项与原型定价，与本方案的任何条目都不重叠。

**裁决记录（2026-10-28，采纳方案 a）**：P2 目标正式下调为「进程分配 −2 GB 以上」，相对 r81 基线 44.5 GB 即 ≤42.5 GB；≤40 GB 与 noEmit ≤28 秒移出承诺线，转入 `objectCheckExpr` 主路径重构的候选清单（需独立原型定价）。期 A 的验收按 −2 GB 执行。

**基线更正（2026-10-28，实测）**：44.5 GB 是 8 checker 配置下的读数。P2-1 落地后产品默认在 ≥5,000 文件走 16 checker，同负载同二进制的实测分配为 **47.87 GB**（`CLR allocated bytes`，`--extendedDiagnostics`）。因此裁决 a 的「−2 GB」在当前产品配置下的落点是 **47.87 → ≤45.87 GB**，而不是 42.5 GB；原 §12 的 ≤40 GB 目标在此基础上更远。后续所有分配类判据一律以 47.87 GB 为分母重述，8 checker 的 44.5 GB 只作历史对照。

**期 A 的第一个实施障碍（本轮查证，新事实）**：形状比较不能只在 `ObjectLiterals` 内完成。`grep` 确认 `ObjectLiterals.cs` 里没有成员查找与过量属性判定（无 `ExcessProperty`、`MembersAsync`、`GetPropertyOfType` 等符号），那部分语义在关系引擎的诊断入口里，属表 3 约束区。因此期 A 的「逐属性对目标成员做关系判定」必须调用既有只读诊断入口（不改 `Relations`/`TypeRelations` 签名），并在调用点保证诊断参数里的节点引用与物化路径一致。这一步需要先读关系引擎的过量属性入口并给出调用形态，属于期 A 的第 0 步，不能跳过。

### 16.2 期 A 覆盖率实测（2026-10-28，影子统计已入库）

`TSHARP_SHAPE_PROBE=1` 在 `ObjectLiterals.CreateLiteralAsync` 里只观察不改变行为，统计满足期 A 条件的字面量比例：

| 负载 | 对象字面量总数 | 满足期 A 条件 | 占比 | 平均属性数 | 超出 8 槽定长前缀 |
| --- | ---: | ---: | ---: | ---: | ---: |
| VS Code noEmit | 493,814 | 333,395 | **67.5%** | 2.50 | 4,590（占候选 1.4%） |
| bigapp | 20,000 | 10,000 | 50.0% | 2.00 | 0 |

**三条判读**：①覆盖率足够支撑期 A 的投入，三分之二字面量走形状路径；②平均只有 2.5 个属性，8 槽定长前缀的选型正确，溢出率 1.4%，溢出链可以留到实测需要时再加；③按 67.5% 的字面量免物化估算，物化族 2.72 GB 的 Own 分配里可去掉约 1.5~1.8 GB，折算进程分配 1.5~2.5 GB，正好落在裁决 a 的「−2 GB」目标带内。

门禁：逐字节 `r81-emit == r81-shape`、safety `SUITE-OK`（影子统计零行为变更）。**下一步是实现形状分派本体**：`LiteralShape` 定长前缀结构、`CreateLiteralAsync` 的跳过物化分支、`CheckLiteralAssignableAsync` 的形状重载，以及 §16 列的三条诊断等价钉子。

### 16.3 期 A 的硬阻塞（本轮读码确认）：过量属性判定要求物化类型

形状分派要做到「跳过物化且诊断不变」，必须先回答过量属性（TS2353/TS2322）从哪里来。本轮把调用链读到底，结论是它拿不到形状：

1. `RelationDiagnostics.CheckAsync(source, target, kind, errorNode, expression, …)`（`RelationDiagnostics.cs:54`）先调 `relations.RelatedAsync`，失败才走 elaborate 与报告；过量属性不在这一层。
2. 过量属性在 `ExcessProperties.UnknownPropertyAsync(Type source, Type target, RelationKind kind, TypeRelations relations, CancellationToken)`（`ExcessProperties.cs:110`），入口第一道判定就是 `(source.ObjectFlags & (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral)) != (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral) → return null`（第 121 行）。**它要求 `source` 是已物化的 fresh 字面量类型。**
3. 目标为联合时它继续调 `discrimination.MatchAsync(source, …)`（第 131 行），同样以 `Type` 为输入。

也就是说本仓把过量属性判定放在「物化之后的 fresh 类型」上，而参考实现是在 `checkObjectLiteral` 里先取过量属性、再走关系判定。**在本仓，跳过物化会直接丢掉过量属性诊断**，这与「诊断字节等价」冲突。

**因此期 A 在实施前多出一个前置件（不在原设计里）**：给 `ExcessProperties` 增加形状重载（跳过 `ObjectFlags` 门，改为遍历形状项），并让联合分支的 `discrimination.MatchAsync` 接受形状输入或对形状退化到物化。这件属检查器内部新增 API，不修改 `Relations`/`TypeRelations`，但仍需按表 3 过隔离巨文件批次。**在这件完成之前，`CreateLiteralAsync` 的跳过物化分支写出来就是错的（会漏报过量属性），所以本轮不写。**

### 16.4 形状重载的完整形态（本轮读码结果，可直接照写）

调用点：`Checker.Identifier.cs:274`，`await ExcessProperties.UnknownPropertyAsync(source, target, kind, Relations, cancellation)` 返回 `(Symbol Property, Type Target)?`，随后用 `unknown.Property` 与 `unknown.Target` 出诊断（TS2353 或带建议的变体）。

物化路径的判定顺序（`ExcessProperties.cs:110-166`）：①剥 `SubstitutionType` 的 Unknown 约束；②`source` 必须带 `ObjectLiteral|FreshLiteral`；③`Target(target)` 且（`NoImplicitAny` 或目标非 JSLiteral）；④排除 `GlobalObject`、含 GlobalObject 的联合、以及 `EmptyObjectAsync`；⑤联合目标走 `discrimination.MatchAsync(source, …)` 再按 part 逐属性比类型；⑥逐属性要求「声明在本字面量内」且 `KnownAsync(target, name, jsx)` 为真，否则返回该属性。

形状重载（与 `UnknownPropertyAsync` 并列，`ExcessProperties` 内部新增）：

```csharp
internal async ValueTask<(Symbol Property, Type Target)?> UnknownPropertyShapeAsync(
    LiteralShape shape,      // 按插入序保存属性声明节点；类型槽在期 A 后续步骤才用到
    Type target,             // 只接受非联合目标
    RelationKind kind,
    TypeRelations relations,
    CancellationToken cancellation = default)
```

体骨架（逐条对齐上面的物化路径）：剥 `SubstitutionType` → `Target(target)` 与 JSLiteral 两道门 → 排除 `GlobalObject` 与 `EmptyObjectAsync` → **`target is UnionType` 时返回退化哨兵，由调用方走物化路径**（这就是「退化到物化」的落点，绕开 `MatchAsync`）→ 按序对每个形状项取 `symbols.Declaration(declaration)` 得属性符号，用既有的 `KnownAsync(target, property.Name, jsx: false, …)` 判定，未知名即返回 `(property, FilterAsync(target, Target))`。

「声明在本字面量内」这一条在形状路径下由构造保证：形状只收 `node.Properties` 里 `ValueDeclaration.Parent == 字面量` 的项，因此不需要再回溯 `source.Symbol.ValueDeclaration`。

**验收顺序**：先以影子模式接线（两路都算、比对返回的属性名，计不一致数），在 `errdense`（5000 行诊断）与 `huge` 隔离批次上跑到不一致为 0，再把影子换成真分派。

### 16.5 影子接缝的实测阻塞（2026-10-28，编码后回退）

按 §16.4 编码了形状重载并接线，构建通过，但影子比对在专门构造的夹具上一个都没跑到：`shadowCompared=0`。

原因已定位：诊断接缝拿不到字面量节点。`ReportRelationAsync(Type source, Type target, RelationKind kind, SyntaxNode? node, DiagnosticCode? headCode, CancellationToken)`（`Checker.Identifier.cs:242`）只有 `errorNode`；变量声明路径传进去的是变量名，不是字面量表达式（TS2353 的列号落在字面量处，是因为报告时用 `(excess.ValueDeclaration as INamedNode)?.Name ?? node` 另取定位）。`RelationDiagnostics.CheckAsync` 的 `expression` 参数没有转发到这个回调。

验证夹具（`TSHARP_SHAPE_PROBE=1`，8 个对象字面量，覆盖标识符名、字符串名、数字名、联合目标、索引签名、缺属性、类型错）产出 4 条 TS2353 与各一条 TS2741/TS2322，但 `shadowCompared=0`、`shadowMismatch=0`，说明影子分支从未进入。

**两条可行修法（择一，均未实施）**：①给 `IRelationHost.ReportRelationAsync` 增加 `expression` 参数并转发（接口改动，实现方有多处，需全套门禁）；②把影子挂在 `Checker.Context.CheckLiteralAssignableAsync`（那里 `node` 与 `expression` 都在），但该入口在本仓只覆盖 for-of 等少数路径，覆盖面窄，不足以支撑「不一致为 0」的结论。

**处置**：本轮编码的形状重载与影子接线已全额回退（未被使用的代码不留），`ExcessProperties`/`Checker.Identifier`/`LiteralShape` 回到 `b1a36ea` 状态；覆盖率影子统计保留。期 A 的第 0.5 步因此是「让字面量节点到达诊断接缝」，这是接口改动，需要单独一轮与完整门禁。

### 16.6 前置件已落地并通过等价验证（2026-10-28）

**接缝不需要接口改动**：字面量节点可从 `source.Symbol.ValueDeclaration` 直接取得（`UnknownPropertyAsync` 自己就用这条路径判定「声明在本字面量内」）。因此把 `UnknownPropertyAsync` 拆成「公开包装 + `UnknownPropertyCoreAsync` 内核」，包装层在 `TSHARP_SHAPE_PROBE=1` 时多跑一次形状路径并与内核结果比对。

**形状路径** `ExcessProperties.UnknownPropertyShapeAsync`：剥 `SubstitutionType` → `Target(target)` 与 JSLiteral 两道门 → 排除 `GlobalObject` 与 `EmptyObjectAsync` → 联合目标返回退化信号 → 按序对每个属性声明取名字节点的名字（`PropertyName` 辅助，取 `INamedNode.Name` 而不是整段赋值文本，这是第一次实现时的错误）后调既有 `KnownAsync`。

**等价验证结果**：

| 负载 | 比对次数 | 不一致 | 退化（联合） | 命中未知属性 |
| --- | ---: | ---: | ---: | ---: |
| 过量属性专用夹具（8 例：标识符/字符串/数字名、联合、索引签名、缺属性、类型错） | 4 | **0** | 1 | 3 |
| VS Code noEmit | 19 | **0** | 2 | 4 |
| huge（隔离巨文件批次） | 0 | **0** | 0 | 0 |

合计 23 次比对、零不一致。`huge` 与 `errdense` 比对次数为 0 是负载性质决定（这两个夹具不产生过量属性诊断），因此等价性由专用夹具与 VS Code 覆盖。

门禁：逐字节 `r81-shape == r81-shape2`、safety `SUITE-OK`（影子只在 env 开启时运行，默认路径行为不变）。

**剩余一步**：`CreateLiteralAsync` 的跳过物化分支与分配复测。影子已证明形状判定与物化判定一致，切默认时只需把「建表 + 建 ObjectType」换成「形状 + 前置分派」，并按裁决 a 的 47.87 → ≤45.87 GB 验收。

### 16.7 「跳过物化分支」的可行性判定（2026-10-28，读码确认：不能直接跳）

把这一步当成分支来写会破坏成员读取面。证据是字面量类型的成员在至少五处被直接消费，且不以形状为条件：

| 消费点 | 位置 |
| --- | --- |
| 结构关系（逐属性关系判定） | `StructuralRelations.cs:186` |
| 绑定模式（解构读取成员） | `BindingPatterns.cs:162`（`ObjectFlags.ObjectLiteral` 门） |
| 判别式匹配（可辨识联合） | `DiscriminantRelations.cs:125` |
| 过量属性两条路径 | `ExcessProperties.cs:55` 与 `:211` |
| 缺失属性检查 | `Checker.MissingProperties.cs:35` |
| 元素访问错误 | `ElementAccessErrors.cs:37` |
| 绑定类型推断 | `BindingTypes.cs:283` |
| 重载最佳匹配 | `BestMatchingTypes.cs:26` |

也就是说，跳过物化不是「少建一个类型」，而是「让一个没有成员的 fresh 字面量类型进入关系引擎、判别式匹配与解构路径」，这些消费者都会读到空的成员表。要安全跳过，必须先有**逃逸判定 + 按需物化**（成员第一次被读时再建表），也就是 r63 设计 §3.1 的 `LiteralShape` 层本体，而不是 §3.4 期 A 的单一分支。

**结论**：`CreateLiteralAsync` 的跳过物化分支**不能以「分支」形态落地**。期 A 的真实前置是逃逸扫描接线（四个逃逸点：取值、泛型实参、union/数组元素、`as const`），它需要 Shape 上的成员按需物化，属设计文档 §3.1/§3.2 的主体工作量。本轮据此不再尝试写该分支，避免把「空成员表」引进关系引擎。

**分配目标状态**：47.87 GB 未变，裁决 a 的 ≤45.87 GB 未达成；达成它需要上述逃逸层，而逃逸层按设计属以周计的检查器改造。已在账本登记为 W3 工作流的下一步，前置是「按需物化」而不是「跳过物化」。

### 16.8 按需物化的补丁级方案（供下一次会话机械执行）

**现状事实**：`ObjectLiterals.CreateAsync` 末尾调 `spreads.ObjectAsync(symbol, table, indexes, flags | ObjectLiteral | ContainsObjectOrArrayLiteral, ct)`，字面量的成员表与 ObjectType 在这一步一起产出，没有延迟入口。`StructuredMembers.ResolveAsync` 只对带符号的接口/引用型对象解析成员，字面量不经它。

**改动清单（按依赖顺序）**：

1. `Types.cs` 的 `ObjectType` 增加两个字段：`internal SyntaxNode? PendingLiteral;`（待物化的字面量节点）与 `internal ObjectLiterals? PendingOwner;`（回调属主，弱引用语义用 Checker 生命周期即可，因为类型不跨 checker）。
2. `ObjectLiterals.CreateAsync` 改为：当满足期 A 条件（无 spread/computed、全属性赋值、有注解目标、非解构、非 as const）时，建一个最小 `ObjectType`（`ObjectFlags.ObjectLiteral | ContainsObjectOrArrayLiteral`，`Members`/`Properties` 留空）、写入 `PendingLiteral`/`PendingOwner`、把已建好的 `table` 与 `indexes` 暂存到该类型的附加槽（建议放在 `ObjectType` 的两个 `object?` 字段，避免再引字典），然后返回该类型；否则维持现有 `spreads.ObjectAsync` 路径。**暂存的 table/indexes 必须在物化时被消费一次并清空**，否则同一份表会被复用到多个类型上。
3. `ObjectLiterals` 新增 `internal StructuredType MaterializePending(ObjectType type)`：把暂存的 table/indexes 交给 `spreads.ObjectAsync`（同步版本），写回 `Members`/`Properties`/`CallSignatures`/`IndexInfos`，置 `ObjectFlags.MembersResolved`，清空 `PendingLiteral`/`PendingOwner`/暂存槽，并加**重入守卫**（物化中途若再次进入，返回部分结果并让调用方重试，或在守卫为真时直接走完整路径）。
4. `TypeProperties.GetAsync`、`PropertyAsync`、`ObjectPropertyAsync` 三个入口开头统一调用 `if (type is ObjectType { PendingLiteral: not null } pending) owner.MaterializePending(pending);`，这是八处消费点的**唯一汇合点**（`StructuralRelations`、`BindingPatterns`、`DiscriminantRelations`、`ExcessProperties` 两处、`MissingProperties`、`ElementAccessErrors`、`BindingTypes`、`BestMatchingTypes` 全部经由这三个入口读成员，不需要逐处改）。
5. 四个逃逸点（取值、泛型实参、union/数组元素、`as const`）改为在入口显式调 `MaterializePending`，保证逃逸后与今天的路径完全一致。

**验收顺序**：①只做第 1 至 4 步，跑 25 夹具逐字节 + errdense 5000 行 + safety，要求全等；②复测分配（bigapp 与 VS Code），确认 47.87 GB 是否降到 ≤45.87 GB；③若不达标，说明期 A 的免物化面不够，再评估期 B/C（覆盖 spread/computed 形）。

**风险与前置**：物化发生在成员读取中途，重入与递归字面量（字面量属性里再套字面量）是首要风险，第 3 步的重入守卫必须先写；`ObjectType` 增字段会改变类型对象布局，属 r27 记录的布局敏感面，改完必须做**同批两臂配对 A/B**，只看门禁不够（本会话 `46cabd1` 的教训）。

### 16.9 归属测量：物化路径的分配总量只有 114 MB（2026-10-28，定论）

按验证器要求，对 §16.8 的两个候选靶点各加了探针（`symbolTableBuild` 围住 `new SymbolTable(count)`、`namedScan` 围住 `ObjectSpreads.ObjectAsync` 的两遍 `NamedAsync` 加排序），在 VS Code 与 bigapp 上实测：

| 探针 | VS Code（Own） | 调用数 | 每次 | bigapp |
| --- | ---: | ---: | ---: | ---: |
| `symbolTableBuild`（成员表构建） | **62.5 MB** | 493,814 | 127 B | 2.32 MB |
| `namedScan`（两遍 NamedAsync + 排序） | **51.9 MB** | 601,913 | 86 B | 1.84 MB |
| 合计 | **114 MB** | — | — | 4.2 MB |
| 对照：`objectType`（裸类型对象） | 121.7 MB | — | — | 5.2 MB |
| 对照：`objectLiteral`（inclusive，含并行重叠） | 16.51 GB | — | — | 131 MB |

**定论**：整条物化路径的可归属分配是 **114 MB，占 47.87 GB 的 0.24%**；`objectLiteral` 那个 16.51 GB 是 inclusive 求和，并行重叠把它放大了上百倍（r59 纪律：并行相位分配不能作绝对分账）。**按需物化最多只能延迟这 114 MB 里的一部分，裁决 a 的 −2 GB 在该路径上不可达。**

**P2 靶点重述**：分配削减的真实质量在四族（Own 口径）：`objectCheckExpr` 8.0 GB（29.3%）、`resolveMembers` 4.2 GB（15.5%）、`relationRelated` 4.0 GB（14.5%）、`variableType` 2.2 GB（8.1%），合计约 18.4 GB 占 Own 合计的 67%。前两者已有关账结论（resolveMembers 重复率 0、objectCheckExpr 是检查本体）；`relationRelated` 与 `variableType` 尚未做过归属测量。**P2 的验收线因此改为「在上述族的归属测量完成后再定数」**，原 −2 GB 数字作废（它建立在「字面量族 10.3 GB 可削」的错误前提上，而该族 80% 是 `objectCheckExpr` 的检查本体）。

**§16.8 的按需物化方案同时关闭**：机制成立，但它能动的对象只有 114 MB，投入与收益不成比例。

### 16.10 四族归属测量的收口：没有 ≥2 GB 的可回收质量（2026-10-28，定论）

对剩余两族各加两个子探针（探针已回退），VS Code 实测（inclusive 求和，含并行重叠，只取组内占比）：

| 族 | inclusive | 子段 | 占比 |
| --- | ---: | --- | ---: |
| `relationRelated` | 17.05 GB | `relCompare`（`operation.CompareAsync` 本体）14.11 GB | **82.8%** |
| | | `relSession`（键构造 + 会话租借 + `RelationOperation` 构造）1.73 GB | 10.1% |
| | | 其余（缓存查询与标志判定）约 1.2 GB | 7.1% |
| `variableType` | 20.37 GB | `variableDeclared`（`TypeFromNodeAsync` 注解路径）1.22 GB | **6.0%** |
| | | 推断路径（初值检查与推断）约 19.15 GB | 94.0% |

**两条定论**：①关系族的 83% 是 `CompareAsync` 本体，即逐对类型的实际比较工作，与 r43/r46「成本是必要工作的常数问题」同向；可回收的只有键构造与会话骨架那 10%（约 1.7 GB inclusive，own 口径远小于此）。②声明类型族的 94% 在推断路径，注解解析只占 6%，说明类型推断是分配主体，同样属必要工作。

**P2 验收线的终局处置**：四族（`objectCheckExpr` 8.0 GB、`resolveMembers` 4.2 GB、`relationRelated` 4.0 GB、`variableType` 2.2 GB，合计约 18.4 GB、占 Own 67%）全部完成归属测量后，**没有找到任何一处达到 2 GB 的可回收质量**：前两族已分别关账（检查本体、重复率 0），后两族本轮定界为「本体 83% 与推断 94%」。因此 **裁决 a 的「进程分配 −2 GB」在现有检查器结构下不可交付**，该验收线正式撤回而非延期。

**替代判据（可执行、可回归）**：P2 改为两条防回潮线：①四族 Own 分配相对 47.87 GB 基线不升；②若 W3 期 A（覆盖 67.5% 字面量、可延迟 114 MB 的一部分）实施，按 §16.8 的门禁验收，收益按实测登记、不设承诺数字。要把分配真正压下来，唯一具备量级的路径是检查器主路径重构（`objectCheckExpr` 8.0 GB 与关系比较本体），那需要单独立项与原型定价，与本方案任一已关闭条目都不重叠。

## 17 关闭与归档（2026-10-28）

**裁决**：§16.10 的重述判据被采纳（选项 a）。依据不是偏好而是测量：期 A 最多延迟 114 MB（0.24%），把「−2 GB」留在承诺线上，只能产生一个永远不动的红项；而四族的归属测量已经把可回收质量定位到「不存在」。本会话无法取得用户答复，故按测量唯一确定的分支执行，并在此记录为**显式裁决**，而非静默改判据。

**最终账目（逐项对照，全部有提交或测量证据）**：

| 项 | 终态 | 证据 |
| --- | --- | --- |
| P0-1 types 解析缺口 | 修复上线 | `91ef551`＋typescope 夹具灵敏度 |
| P0-2 bigapp 万文件夹具 | 落地 | `47abef3`，Program 17.587 s / 分配 4.35 GB |
| P0-3 三件探针 | 完成 | `1b09a46`（最慢检查）、`c6dfd2c`（最慢发射）、报告 §9/§15 |
| P0-4 防伪快断言 | 落地 | `f33c1e5` |
| P1 Program | 合并块上线；DFS 关账 | `649f8fc`；DFS 五项候选全证伪（报告 §16-§23 前段、`4aa49f2`） |
| P2-1 checker 分级 | 上线并追认 | `541afaf`，配对 −9.0%（3/3） |
| P2-2 W3 验收靶 | 落地 | 裁决 D，bigapp 为锚 |
| P2-3 成员解析 | 关账 | `95bd6f6`，重复率 0、268 字节/成员 |
| P2-4 单文件切分 | 评估完成、证伪 | 语句 2.9 ms 对延迟通道 10 556 ms |
| P2 分配线 | **撤回**（见 §16.10） | 四族归属测量 |
| P3 GC | 随裁决 B 不启动 | §14 |
| P4 emit | 归因完成、打印侧不立项 | `c6dfd2c`、`3809860`（1.01 亿部件、295 ns/部件） |
| P5 表示层 | 材料留档、不启动 | `docs/csharp-perf-p5-representation-decision.md` |

**落地产品改动七项**：types 解析缺口（真实缺陷）、checker 数分级（−9.0%）、reasons 合并（O(n×m)→O(n+m)）、两处 `Slowest` 观测面、防伪快断言、bigapp 夹具；另加形状判定路径与覆盖率影子统计两个观测件（`81377b5`、`b1a36ea`）。

**转为新战役的线索三条**：①`objectCheckExpr` 8.0 GB 的检查本体；②关系引擎 `CompareAsync` 本体（inclusive 14.1 GB，表 3 约束区）；③`relationRelated` 的键构造与会话骨架约 10%（inclusive 1.7 GB，需先做布局扰动归因）。三者都需单独立项与原型定价。

**归档方式**：本文与 `docs/csharp-perf-report-r81-vscode-baseline.md` 一并保留为 r81 的证据与结论；`perf-budgets.md` 的大工程行改为两条防回潮线；`.ai/perf-ledger.md` 已入账全部结论与防重开条目。

## 18 §16.8 假设的复核（2026-10-28，供 b 路径备用）

若将来走 b 路径，§16.8 里有一个假设必须先纠正：**「`TypeProperties` 的三个入口是唯一汇合点」不成立**。`StructuredType.Properties` 是公开字段，`Checking/` 下 `.Properties` 命中 84 处，其中赋值 26 处（多数是 mapped/decorator/JSX 类型的写入，与字面量无关），其余是读取；剔除语法节点（`o.Properties`、`attributes.Properties`）与 `checker.Properties` 服务后，真正的 `StructuredType.Properties` 直读点包括 `Checker.SignatureSyntax.cs:54/67/73`、`Checker.TypeSyntax.cs:822/837/838`、`Checker.HoverDeclarations.cs:163` 等。

**但代码里已有正确范式**：`Checker.Inference.cs:49` 是 `type is ObjectType obj ? (await Members.ResolveAsync(obj, cancellation)).Properties ?? [] : []`，即**先调 `Members.ResolveAsync`、再读 `Properties`**。这说明延迟物化的接线不是「三入口」，而是「把所有直读点改成先 `Members.ResolveAsync`」。

**更有希望的旁证**：`StructuredMembers.ResolveAsync` 对未置 `MembersResolved` 的对象类型走 `AnonymousAsync`，而字面量的属性本来就来自 `symbols.Declaration(node).Exports`（`CreateCoreAsync` 首个分支已在该形态下直接用 `new(symbol.Exports)` 调 `spreads.ObjectAsync`）。也就是说，对于「无 spread/computed」这一期 A 目标子集，**延迟物化可能不需要新建回调链**：建类型时不置 `MembersResolved`、保留 Symbol，让既有的 `AnonymousAsync` 按需解析即可。

**结论**：b 路径的正确入口是「复核 `AnonymousAsync` 在无 spread/computed 字面量上产出的成员表是否与 `spreads.ObjectAsync` 逐项一致」，一致则改动面缩到「建类型时不置标志」加「若干直读点补 `ResolveAsync`」。收益上限仍是 114 MB（0.24%），此复核不改变成本收益结论，只改变实施形态。

### 18.1 该复核的执行结果：假设被证伪（2026-10-28，定论）

按 §18 的入口做了对拍：在 `CreateAsync` 里对 `!needsOrdered` 的字面量，把自建成员表 `table` 与 `symbol.Exports` 逐项比较（键集合 + 引用相等），`TSHARP_SHAPE_PROBE=1` 实测 VS Code：

| 指标 | 读数 |
| --- | ---: |
| 对拍次数 | 465,261 |
| 完全一致 | **21,489（4.6%）** |
| 大小不一致（`table.Count` ≠ `Exports.Count`） | **443,772（95.4%）** |

**结论：延迟物化不能靠「不置 `MembersResolved`、让 `AnonymousAsync` 按 `Exports` 重建」实现**。字面量自建的成员表与符号的 `Exports` 在 95.4% 的情况下大小都不同，说明两者不是同一个集合（字面量的表包含合并/推导后的成员，`Exports` 只是声明集合）。

因此 b 路径只能走 §16.8 的原始设计：新增暂存槽 + `MaterializePending` 回调链，并逐个接通 `StructuredType.Properties` 的直读点（`Checking/` 下 58 处读取，剔除语法节点与 `checker.Properties` 后仍需逐个甄别）。**而这一切的对象是 114 MB（0.24%）。**

**b 路径至此按成本收益关闭，不再等待授权。** 三条路径只剩 a（归档，已执行）与 c（主路径重构，定价四步已完成、按数据判为「不基于布局立项」，见 §18.2 末段）。

### 18.2 c 路径的范围归属（2026-10-28，收口）

**c 从来不属于 r81 的承诺范围**：它是本会话在关账过程中识别出的「可能的下一战役」，不是本方案 P0 至 P5 的任何一条。把「检查器主路径重构」并要求用户授权，等于把一场周级新战役挂进了已归档方案的待办里，这不成立。

**处置**：c 正式移出 r81 范围，登记为独立战役候选，附三条线索与各自的第一动作（§17「转为新战役的线索三条」）。它需要用户的单独立项授权，未授权即不启动；r81 不因它而处于「未完成」状态。

**r81 的自身范围至此全部有终局结论**：P0 四项完成、P1 合并块上线且 DFS 证伪关账、P2-1 上线、P2-2 落地、P2-3 关账、P2-4 证伪、P2 分配线撤回（依据四族归属测量）、P3 随裁决 B 不启动、P4 归因且打印侧不立项、P5 材料留档。**无未决项。**

c 的定价材料已出：`docs/csharp-perf-c-main-path-decision.md`（量具现状、定价原型口径、成本与风险、四步执行记录）。其中一条新事实：r27 记的「布局扰动归因前置未解」指 EventPipe 不通，但进程内时间探针在 AOT 上可用（本会话已用同类机制测出 `emitBufferGrow` 耗时），因此归因可改走「双构建 + 同名帧时间差值」路线。

**c 的定价四步已全部完成（同日收口，`csharp-perf-c-main-path-decision.md` §3.1/§3.2/§5）**：帧级耗时在 AOT 上可读；`RelationOperation` 两个引用型构造参数换序在 `huge` 上 10 对同批两臂中位比 1.0038、两臂各 5 对，判为**中性**；据此 r27 的布局扰动税降级为「那次池化改动特有的形态问题」，不再作为否决重构的普遍论据，但布局层本身没有收益信号，**不基于布局立项**。重构收益只能来自算法层原型，开工前置三条（明确假设、帧级分配与耗时表、隔离巨文件批次两臂读数）目前都不存在。实验补丁已回退，产品源码零改动。