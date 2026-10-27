# 大工程深度优化方案（r81，2026-10-27）

> **元数据** ｜ 类型: plan ｜ 日期: 2026-10-27 ｜ 轮次: r81 ｜ 主题: large-project-deep-optimization
> 测量依据：`docs/csharp-perf-report-r81-vscode-baseline.md`（同日四方基准与分配普查）。纪律依据：`docs/csharp-perf-method.md`、`perf-budgets.md`、`.ai/perf-ledger.md`。
> 适用范围：万文件级真实工程（10k 量级文件、深目录树、多包 node_modules）。合成夹具族（≤512 文件）的既有结论不回写，除非本文显式说明。
> 状态：方案定稿待裁决。裁决项集中在 §8。

## 1 目标与不变量

**目标（相对 2026-10-27 HEAD 实测）**：VS Code noEmit 从 32.74 s 推进到 **18~20 s**（对 Go 从 2.63× 降到 1.4~1.6×，对 tsrs 从 16× 降到 9~10×）；emit 从 40.85 s 推进到 **26~28 s**；峰值 RSS 与存活堆不回归超过 5%。

**不变量（全部硬约束）**：

- 产物逐字节等价：VS Code 差异文件数保持 1（现有 `extHostDiagnostics.js` 已知分歧），合成夹具门禁保持全等；
- 诊断内容与顺序不变（errdense 5000 行在门禁内）；
- 构建红线：`csharp/` 下 Release 0 警告 0 错误（含 analyzer 与 AOT 验证）；
- 表 3 关系调用链约束不变：任何触碰 `Relations` / `TypeRelations` 调用链的改动必须先过隔离巨文件批次（r27）；
- 全部工作项独立提交、独立回退。

**能力声明**：本方案**不承诺在万文件形态上超越 tsrs**。16 倍差距的主体是每操作常数与内存足迹（本仓存活堆 10.33 GB 对 tsrs 峰值 3.6 GB），本文可交付上限约 1.6~1.9 倍改善；进一步追平需要 §5 表示层决策门的重写，其上限必须由原型实测定价。合成 22 负载的 1.44× 差距属另一条线（W3 完成后重测，见 P2-2）。

## 2 差距结构（一行一条，数字取自 r81 基线报告）

| 相位 | HEAD | 归因状态 |
| --- | --- | --- |
| Config | 0.22 s | 已由 r58 修复，本期零工作（上午旧二进制读数已作废） |
| Program | 8.55 s | parse summed 5.4 s + bind summed 2.8 s ≈ Program 墙钟，说明槽位未重叠；resolve 在 931 包 node_modules 上的成本未归因（r49/r50/r51 的夹具无 node_modules） |
| check 墙钟 | ≈24 s | summed 155~171 s，8 checker 效率 6.5×；16 checker 墙体 −5.9%、CPU +66%；单文件极值 2.4 MB |
| emit（full 口径） | 净约 8 s | summed 64.5 s（Print 32.0 / Transform 32.4） |
| GC 停顿 | 6.7~6.9 s | 存活堆 10.33 GB、分配 44.6 GB/次；r34 的小规模结论在此不适用 |
| 正确性前置 | 阻塞 | `types` 解析缺口使检查可被整体跳过，直接污染读数 |

分配侧的规模信号（Own 口径合计 27.24 GB）：objectCheckExpr 29.3%、resolveMembers 15.5%、relationRelated 14.5%、variableType 8.1%、symbolTypesGet 5.6%。对象字面量检查族合计约 38%，与 r35 在 291 文件上测得的 7.7% 相比是规模放大后的新排序。

## 3 P0 前置（正确性与量具，先于一切性能工作）

**P0-1 `types` 解析缺口（正确性，兼性能前置）**

- 现状：`types: ["@webgpu/types"]` 报 TS2688，参考谱系（Go/tsrs）正常解析；本仓在该错误下整体跳过语义检查（Check 0.000 s）。
- 动作：对齐参考实现的 `types` 项解析（含包路径的项按 node_modules 语义解析）；复核「存在全局诊断时跳过语义检查」的判定面是否与参考一致。
- 门禁：新增夹具（`types: ["@scope/pkg"]` 与类型包缺省两形态）；现有夹具族 BYTECHECK-OK；safety 失败集合 ⊆ 基线。
- 验收：VS Code 原 tsconfig 直接执行即产出 49 条量级诊断（不再是 1 条），且 noEmit 墙钟与相位分解可复现。

**P0-2 大工程负载入库**

- 现状：最大夹具 512 文件、无 node_modules；本轮三个最贵相位（Program 的 resolve、check 的成员解析、emit 的打印）在此形态下全不可见。
- 动作：`csharp/tools/perf-fixtures.mjs` 增 `bigapp` 生成器（约 10k 文件、8~10 层目录树、约 500 个合成包 node_modules、若干 1 MB 级极值文件、少量错误文件与 clean 双胞胎）；`perf-measure.mjs` 接入该负载；产出 baseline manifest。
- 外部锚保留：VS Code 检出作为验收负载（不入库），驱动脚本从 `.ai/scratch` 提升为 `csharp/tools/` 正式件（`run-bench.ps1` 重写为受支持的形态，或提供 .mjs 等价物），口径固化。
- 验收：新负载在 HEAD 上跑通并出确定性分配与墙钟基线；`--listFiles` stdout 与夹具族门禁全过。

**P0-3 归因探针三件（临时，量后回退）**

1. Program 分段：`loadRoots` / `resolve` / `parse` / `bind` / lib / 发布循环各自的墙钟与分配（沿 r49/r55 的临时作用域形态，作用到 `bigapp` 与 VS Code）。
2. check 命名帧：复用现有 `Probe`/`phase:` 计数器输出到文件，按规模重排热点（r46/r49 的排序基于 291 文件）。
3. 堆构成普查：按对象池计数（AST 节点、符号、类型、Utf8String、emit 缓冲、诊断）写出各族的存活字节，回答 §5 的前置问题。

**P0-4 防伪快门禁**：`tools/perf-measure.mjs` 与 safety 驱动断言「检查确实执行」（Check time > 0 且诊断数不低于基线集合成员数）。防止 P0-1 一类问题再次产出「更快」的假读数。

## 4 分期工作项

### P1 Program（目标 8.55 → ≤3.5 s）

- 依据：parse summed 5.4 s、bind summed 2.8 s 与 Program 墙钟 8.6 s 同量级，槽位（`TSHARP_PARSE_CONCURRENCY` 默认 4）与 resolve 的墙钟归属未定；r49/r50/r51 的解析优化全部在无 node_modules 的夹具上验证。
- 门槛：P0-3 分段探针给出 resolve 与 parse/bind 的墙钟占比。resolve 占 Program 墙钟一半以上才动解析路径；否则转 parse/bind 槽位定价。
- 候选（按探针结果取其一至两项）：解析槽位在万文件负载重新定价（r33 在 291 文件上 4→8 反向 −5.2%，结论不外推）；resolve 的候选路径枚举成本（r51 已把存在性探测压到信息下限，勿重复立项）。
- 门禁：`--singleThreaded` 与 `--traceResolution` 输出逐字节不变（r50/r51 既有纪律）；产物逐字节。
- 风险：若 resolve 已达下限，本项降级为槽位定价并如实记录。

### P2 check（目标墙钟 24 → ≤18 s）

- **P2-1 checker 数规模分级**。依据：今日 `--checkers 16` 墙钟 −5.9%（CPU +66%）；r56 在 medium 夹具上记录 16 为确定性退化，两条结论按规模共存。动作：按文件数分级（阈值由 1k/5k/10k 三点配对定），不改全局默认。门禁：三点配对 CI 排除 1.0 才改默认；否则保留旋钮。**裁决项 A。**
- **P2-2 对象字面量族（W3）验收靶切换**。依据：该族在万文件 Own 占比约 38%（objectCheckExpr 7.99 GB、mutableConst 与 objectCheckExpr 调用数完全相同、objectLiteral/property/book 合计约 1.7 GB）。W3 期 A/B/C 的设计与门禁沿用 `docs/csharp-perf-plan-r63-literalshape.md`，本期只改验收靶：以 `bigapp` 与 VS Code 的进程分配、GC 停顿、check 墙钟为主判据，medium 夹具降为回归项。**裁决项 D。**
- **P2-3 成员解析族探针（新靶点）**。resolveMembers Own 4.22 GB / 139.8 万次 / 均值 3.0 KB，在 r46 小规模榜上未进前十二。先探针（调用面、缓存命中、成员表构建路径与 W2 统一 Binding.SymbolTable 的关系），命中重复率或容器浪费才立项。
- **P2-4 单文件极值评估**。最大文件 `agentService.test.ts` 2.4 MB。探针：该文件 check 耗时占 checkPool 比例与分区归属；超过 15% 才评估语句级切分（r37 L3 的留档评估重新打开，tsrs 的 splitcheck 形态）。
- **P2-5 关系引擎**：inclusive 主体（relationCompare 等四者约 30 GB 级）受表 3 约束，本期不改；P0-3 若给出新证据再议，且必须先解决布局扰动归因或过隔离巨文件批次。

### P3 GC 与内存（目标停顿 6.7 → ≤4 s）

- P3-1：由 P2-2/P2-3 的分配削减自然兑现，不单独立项。
- P3-2：no-GC region 规模重定价。依据：r34 在 291 文件 / 2 s 负载上否决（启动 +113%、RSS +14%、墙钟不可分辨）；本负载为 33 s 墙钟 / 6.7 s 停顿，成本收益结构不同。动作：按规模分级启用（小负载关闭保证 `--version` 预算），配对复测。**裁决项 B。**
- P3-3：堆构成普查（P0-3 第 3 件）结论中任何单族超过存活堆 30% 且存在低风险布局修法时才立布局项；否则结论移交 P5。

### P4 emit（目标净贡献 8 → ≤5 s）

- 依据：Emit summed 64.5 s（Print 32.0 / Transform 32.4），属主派发已在 r54 发布，剩余为每文件打印与变换工作量。
- 动作：先做一次 emit 分文件归因（最贵文件、与属主派发的交互、Print 内部切片），再取一至两项。候选：声明变换与发射的复用（r28 F1 的延伸面）、打印路径部件物化。
- 门禁：逐字节产物（差异文件数保持 1 且同一文件）、`perf-verify` 增量轮全等。

### P5 表示层决策门（本期只出材料，不动工）

- 事实：存活堆 10.33 GB 对 tsrs 峰值 RSS 3.6 GB；r57 关闭表示层重写的依据是「类型图 16 MiB 本就常驻 64 MiB L3」，其自身写下的重开条件是「缓存远小于工作集」，本负载（10 GB 级工作集）满足该条件。
- 前置：P0-3 的堆构成普查 + P2 的分配族结论。
- 交付：一页决策材料（收益的上下界、风险、与已发布基线的可比性代价），以及一个 1~2 周可证伪原型的最小口径（单负载、check 墙钟、产物逐字节、内存）。**裁决项 C。**

## 5 明确不做与勿重开对照

- 沿用 ledger 表 2/表 3 全部否决项：arena 与紧凑表示层（在原型定价之前）、跨 checker 共享、infer/union/flow 缓存族、`PackageJsonCache` 锁外 I/O、R2R 加 PGO、Key 打包、扫描器深挖、LPT、L3-a 动态认领、lib 预绑定、诊断分组一次成型（触发条件未变）。
- **Config 相位**：r58 已修复，本期零工作（本方案纯记录，防重复提案）。
- **解析存在性缓存**：r51 已做，勿重复。
- 诊断多报三族（49 对 10）与 `extHostDiagnostics` 重复发射：正确性线，不在本性能方案内，独立推进。

## 6 验收判据与预算增补

**发布判据（每项工作）**：三轮配对中位比值的 95% CI 排除 1.0 才发布；CI 含 1.0 时按确定性指标（分配、比较次数、相位墙钟）裁决，先例为 r45/r48；不得以「相位改善」替代端到端宣告（r53/r54 的分层写法沿用）。

**阶段验收**：

| 阶段 | 判据（相对 HEAD 同日基线） |
| --- | --- |
| P0 完成 | 原 tsconfig 直接跑出 49 条量级诊断；`bigapp` 基线入库；三个探针报告落地 |
| P1+P2 完成 | noEmit ≤24 s；check summed ≤120 s；分配 ≤36 GB；产物差异 1 文件且同文件 |
| P3+P4 完成 | noEmit ≤20 s；emit ≤28 s；GC 停顿 ≤4 s；峰值 RSS 不回归 >5% |

**预算增补（`perf-budgets.md` §2 新增行，随测量落地）**：大工程负载（≥10k 文件、含 node_modules）noEmit ≤20 s、进程分配 ≤33 GB、GC 停顿 ≤4 s；锚点为 r81 基线与阶段验收读数。增补在 P0-2 完成时提交。

## 7 排期与交付物

| 周 | 内容 |
| --- | --- |
| 1 | P0（types 修复、bigapp 夹具与基线、三探针、防伪快门禁） |
| 2 | P1（按分段结果取项）+ 第一阶段复测 |
| 3 | P2（checker 分级、W3 靶切换、resolveMembers 探针） |
| 4 | P3/P4 + 全量复测（四方重锚）+ P5 决策材料 |

交付物：r81 report（基线，已完成）、本 plan、各工作项的临时探针补丁与轮次报告、`bigapp` 夹具与基线 manifest、`perf-budgets.md` 增补行、`.ai/perf-ledger.md` 入账（含 Config 更正与新增靶点）、P5 决策材料。

**状态（2026-10-27）**：基线与方案已落 `docs/`；产物与日志在 `.ai/scratch/vscode-scale/`（scratch 不入库）；对比二进制在 `built/perf-head-r80/`、`built/perf-go/`、`built/perf-tsc7cs/`。下一步为 P0-1 与 P0-3（探针），二者均不动产品性能路径。

## 8 裁决项（用户）

- **A. checker 数按规模分级**（≥5k 文件默认 16）：接受则已发布的部分基线需按规模分档重述；不接受则保留旋钮不接默认。
- **B. no-GC region 规模重定价**：r34 的否决建立在 291 文件负载上，本方案主张按规模分级重测一次（不改动画布与 RSS 预算红线）。
- **C. 表示层原型立项**：月级投入，前置为 P0-3 堆普查；收益上限须由原型定价，不在本方案承诺内。
- **D. W3 验收靶从 medium 切到 bigapp/VSCode**：会改变 W3 的收益计量口径与回归集权重。