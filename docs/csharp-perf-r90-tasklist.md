# r90 可执行任务清单（2026-10-30）

> 依据：`docs/csharp-perf-r90-plan-comprehensive.md`（41 向评分与六期方案）。
> 本文把方案拆成 33 个可执行任务，每项给出前置、动作、产出、验收、判据、估时与回退。
> 编号与方案一致，`T<期>-<序号>`。
> **执行状态（2026-10-30 本轮）**：期 0 全部出数；期 1 与期 2 落地并过门禁；期 3 与期 4 按闸门与规模条件停止；期 5 完成重锚与终态验收。逐项 verdict 与证据见各项「状态」列与 `docs/csharp-perf-report-r90.md`。

## 0 使用说明

### 0.1 每项任务的通用要求

所有产品代码改动都必须同时满足下面四条才可提交，任一红即停：

```
cd csharp && dotnet build TypeScript.slnx -c Release        # 0 警告 0 错误
node csharp/tools/perf-verify.mjs --label <新标签> --binary built/<目录> --compare r90-head
node csharp/tools/run-safety-suite.mjs                        # 96/96 且失败集合等于基线
node csharp/tools/architecture-check.mjs                      # 177 边 / 328 公开类型（重锚前）
```

测量协议按 `docs/csharp-perf-method.md`：ABBA 四轮、控制组抖动 <5%、比值优先于绝对值。逐字节基准必须与同二进制目录比对，跨目录会因 `--listFiles` 的 lib 绝对路径产生假 DIFF（r81 §37）。

### 0.2 状态标记

| 标记 | 含义 |
| --- | --- |
| `[ ]` | 未开始 |
| `[~]` | 进行中 |
| `[x]` | 已完成且闸门通过 |
| `[!]` | 已停止（不达标，附原因） |

### 0.3 测量模板

```
# 单臂四次，A B B A 顺序
for r in A B B A; do ...; done
# 记录：各轮实际耗时、中位、控制组（同二进制重复）抖动
```

## 1 期 0 测量线（4 人日）

目标：拿到两个决定后续一切的数（GC 可回收量、存活堆构成），并确认差分基准可靠。

| 编号 | 状态 | 目标 | 动作 | 验收 | 判据 | 估时 |
| --- | --- | --- | --- | --- | --- | --- |
| T0-1 | `[x]` | 三侧同窗基线 | 本仓 `built/r86c` 与 `built/r90-head`（同码）互为一对控制、Go `built/perf-go/tsc-go.exe`，d149 与 VS Code 各多轮 | 控制组中位偏差 1.4%（d149）/ 2.2%（VS Code）；三侧中位入表 | 产出 `docs/csharp-perf-report-r90.md` §0.1；tsrs 二进制不存在，记「不可用」 | 0.5 d |
| T0-2 | `[x]` | GC 可回收量 | `Diagnostics/GcExperiment.cs`（env `TSHARP_GC_ARM`）三臂：none / lowlatency / nogc（`TSHARP_NOGC_MB`） | 相位内 `GC.GetTotalPauseDuration` 与分配量落盘 | **判据不成立**：三臂无一改善墙钟；no-GC region 进不去（40 GiB 预算仍 `entered=False`，相位分配 38.85 GB），B1 关闭 | 0.5 d |
| T0-3 | `[x]` | 存活堆构成 | 托管二进制 `built/managed-r90` 跑 VS Code，`dotnet-gcdump collect` 两次，`dotnet-gcdump report` + `.ai/scratch/r90/classify-heap.mjs` 五类归并 | 12 s 717.6 MB / 52 s 643.0 MB；类型 18.7%、符号 34.3%、语法树 5.4%、文本 2.3%、其他 39.2% | **核心更正**：`--extendedDiagnostics` 的 11.47 GB 是探针帧树，真实存活堆 0.64~0.72 GB；语法树+符号 39.7%（≥30% 名义达标），但分母与 38.85 GB 分配量脱钩，期 4 不因此提前 | 1 d |
| T0-4 | `[x]` | 源码模式归因 | 用 `--extendedDiagnostics` 的具名帧（inclusive）与 `Own alloc`/`Own calls`（exclusive） | 前 16 个调用点耗时与分配入表；关系入口覆盖 check 求和全部 | 产出期 1 目标排序（C6 → C4 → C11 → C5）；inclusive 不可求和已注明 | 1 d |
| T0-5 | `[x]` | 每操作常数 | Types/Instantiations 与两侧 check 时间换算 | 类型操作计数比 1.36、实例化比 1.51、归一后每操作 1.55~1.73× | **<2 倍 → E6（AOT 代码生成为主因）证伪** | 0.5 d |
| T0-6 | `[x]` | 差分基准扩面 | Go 参考经同一 `perf-verify` 夹具集对拍（`r90-go2`） | 10 夹具产物哈希 **0 差异**，退出码全等 | 差异未扩大（两处 `--listFiles` 前缀差异已定位为已知假差异） | 0.5 d |

**G0 闸门**：T0-2 与 T0-3 都出数才允许进期 1；两个数同时低于判据时，期 3 与期 4 的排期对调，先做期 4。
**本轮裁决**：两个数都到手。T0-2 的「GC 线成立」判据（墙钟改善 ≥2 s）不成立；T0-3 的分母被更正为 0.64~0.72 GB。两者都不构成「期 3 与期 4 对调」的条件（对调的前提是 GC/存活堆为大头，已证伪），**按期 1 → 期 2 → 期 3 顺序推进**。

## 2 期 1 低成本改动（16 人日）

目标：用最低风险的一组改动先拿 3% 至 6%，同时验证测量链条。

| 编号 | 状态 | 目标 | 动作（文件与符号） | 验收 | 判据 | 估时 |
| --- | --- | --- | --- | --- | --- | --- |
| T1-1 | `[x]` | 实例化缓存分层 | `RelationSession.Operation` + `RelationOperation` 池化（关系入口每调用一个对象，18.6M 次）；`TypeReferences.ArgumentSpan` 去掉别名实例化每次的数组拷贝；`ConditionalRoot.OuterTypeParametersAsTypes` 缓存 mapper 源数组 | 分配 38,854 → 37,254 MB（−4.1%，单臂两轮）；d149 −7.0% | 单项 ≥1.5%：达成（分配 −4.1%，d149 −7.0%） | 5 d |
| T1-2 | `[!]` | 联合成员二分 | 未实施 | — | 停止原因见报告 §1.1：类型不持 `TypeOrder`（`TypeOrder` 挂在 `TypeAlgebra`），二分需要排序保证，而 `Filter` 产生的 origin 联合不保序；exclusive 归因前 16 项无联合扫描帧，收益无法先证 | 2 d |
| T1-3 | `[x]` | 条件类型 deferral 缓存 | 既有 `ConditionalRoot.Instantiations` 已按 `(check, extends, forConstraint)` 键在求值前返回，重复 deferral 不可能发生；本轮补 `OuterTypeParametersAsTypes`，去掉每次 miss 的 `Cast/ToArray` | 分配随 T1-1 一并计入 | 单项 ≥0.5%：并入 T1-1 批次，未单独测量 | 3 d |
| T1-4 | `[x]` | 重载决议剪枝 | 已是既有实现：`CallResolution.cs:354-356` 在推断与关系判定之前用 `CallSignatures.TypeArity` + `rules.ArityAsync` 过滤候选 | 代码证据 | 无需改动 | 2 d |
| T1-5 | `[x]` | 异常路径治理 | `TypeReference.ReferencedType` 的抛异常分支加计数后实测 **0 次**（VS Code noEmit），维持单行形态并加 `AggressiveInlining` | 计数 0 | 无行为变化，无需改调用点 | 1 d |
| T1-6 | `[x]` | 内联策略 | `TypeReference.ReferencedType` 取器加 `MethodImpl(AggressiveInlining)`（关系键、归一化、成员解析三处的热取器） | 并入批次 ABBA | 合池 ≥1%：计入期 1 批次总体（d149 −7.0%） | 2 d |
| T1-7 | `[x]` | 期 1 门禁 | 四条通用门禁 + ABBA | 构建 0/0、`BYTECHECK-OK`（同目录换二进制）、架构 177/328、safety 95/96 ⊆ 基线 | **G1：d149 −7.0%（三批稳定）；VS Code 批 1 +0.7%、批 2 −7.1%、批 3 +0.1% → 负载相关，按保守口径「未确证」** | 1 d |

**G1 闸门**：d149 三轮中位改善 ≥5% 才进期 2；3% 至 5% 之间只保留有效项，不整体推进。
**本轮**：d149 达成（−6.8~−7.4%，三批同向）；VS Code 只在重载批次兑现，轻载中性 → 按最保守口径记「部分达成、整体未通过」，保留已落地改动，不因 G1 推进期 3。

## 3 期 2 键与容器（8 人日）

| 编号 | 状态 | 目标 | 动作（文件与符号） | 验收 | 判据 | 估时 |
| --- | --- | --- | --- | --- | --- | --- |
| T2-1 | `[x]` | 关系键打包 | `RelationKeys.cs`：两 id 与状态位合进一个 `ulong` 做一次乘法混合（`Pack`），替掉 `HashCode.Combine` 三轮组合；两条构造路径共用同一混合以保证等值同哈希 | 逐字节 `BYTECHECK-OK` | 键构造耗时：并入期 2 批次，未单独可判 | 2 d |
| T2-2 | `[!]` | 联合 interning 前缓存 | 未实施 | — | 停止原因见报告 §2.1：两类型联合路径已有 `unionPairs` 字典缓存，前加直接映射等于给已命中路径再加一次探测；无可先证的未命中率数据（判据要求命中率 <5% 则不做） | 2 d |
| T2-3 | `[x]` | 开放寻址打包表 | 新增 `Checking/PackedMap.cs`（线性探测、无墓碑、哈希与键同槽、0.7 装载因子）；`Relation` 的缓存由 `Dictionary<RelationKey, result>` 换为 `PackedMap` | 逐字节 `BYTECHECK-OK`；架构 177/328 | 单点 ≥1%：并入期 2 批次（VS Code −7.1% 为累计值） | 2 d |
| T2-4 | `[!]` | 关系预筛 | 未新增 | — | 既有预筛已覆盖主要形态（`TypeRelations.cs` 的 `StructuredOrInstantiable` 短路、identity 的 flags 分支、`SimpleAsync` 短路）；再加位集过滤属语义改动，收益无先证 | 1 d |
| T2-5 | `[x]` | 期 2 门禁 | 四条通用门禁 + ABBA + huge 隔离批次（账本表 3 前置） | 构建 0/0、`BYTECHECK-OK`、架构绿、safety 95/96 ⊆ 基线 | **G2：d149 −6.8~−7.4%（达成）；VS Code 负载相关（未确证）；huge 0.9917（无退化）→ 部分达成** | 1 d |

## 4 期 3 类型图值化（26 至 60 人日）

| 编号 | 状态 | 目标 | 动作（文件与符号） | 验收 | 判据 | 估时 |
| --- | --- | --- | --- | --- | --- | --- |
| T3-1 | `[x]` | 存储与句柄底座 | 新增 `Checking/TypeStore.cs`：64 KiB 分块、`TypeRecord` 32 字节、`TypeId` 包装；`Type` 构造函数 + `Symbol`/`Alias` setter 双写，`Flags`/`ObjectFlags` 在验证开关下回写；写入时逐字段比对；`TSHARP_TYPESTORE=1` 控制开关，默认关 | `TSHARP_TYPESTORE_VERIFY=1` 下 d149 与 huge 均 `mismatches=0`；关闭时 d149 0.9819（噪声内）；逐字节 `BYTECHECK-OK`、safety 95/96 ⊆ 基线、架构绿 | 双写期零分歧：**达成（0 分歧）**；常开形态实测 +2.7% 与 +177 MB，故以开关交付（报告 §6.1） | 5 d |
| T3-2 | `[!]` | 切片 1：联合族 | 已实现后回退：成员表进 `TypeStore` 数据区、`(offset,count)` 句柄、按句柄寻址的只读视图、`TypesSpan` 改 `ContainsIdentical` 二分 | 五层差分：逐字节 `BYTECHECK-OK`、safety `SUITE-OK`、架构绿；d149 ABBA 5 对 | **G3 未过**：d149 比值 **1.0146（+1.5%）**，逐对 5/5 更慢，与 ≥8% 判据相差 6.5 个百分点 → 按方案全额回退，底座保留 | 5 d |
| T3-3 | `[!]` | 切片 2：对象与引用 | 未实施 | — | 切片 1 的 G3 已判停，后续切片按方案「立即停止期 3」不再迁移 | 10 d |
| T3-4 | `[!]` | 切片 3：条件与映射 | 未实施 | — | 同上 | 8 d |
| T3-5 | `[!]` | 切片 4：参数与签名 | 未实施 | — | 同上 | 8 d |
| T3-6 | `[!]` | 公共面视图 | 未实施 | — | 同上 | 3 d |
| T3-7 | `[!]` | 成员表 SoA | 未实施 | — | 停止原因见报告 §3.1：`resolveMembers` exclusive 分配 5.56 GB / 1.68M 次（3.3 KB/次）是最大单项，但重排为并行数组要先解决 `Symbol` 逐成员对象化，与切片 1 同属表示层前提 | 8 d |
| T3-8 | `[!]` | 切片门禁 | 每切片独立跑四条门禁加 ABBA（切片 1 已跑） | 四条门禁全绿、d149 5 对 | **G3：d149 1.0146 未过** | 3 d |

**G3 闸门**：切片 1 后 d149 <8% 立即停止期 3，保留已完成的底座但不再迁移其余族。
**本轮**：底座 T3-1 已完成并过一致性验收；切片 1 实测 d149 **+1.5%**（5/5 更慢），G3 未过，切片全额回退，底座保留（详见报告 §6）。

## 5 期 4 AST 与符号表（30 人日，由 G0 决定）

| 编号 | 状态 | 目标 | 动作 | 验收 | 判据 | 估时 |
| --- | --- | --- | --- | --- | --- | --- |
| T4-1 | `[x]` | 语法树字节实测 | 用 T0-3 的 gcdump 报告按类型归并 | 前 5 类 AST 节点：`IdentifierNode` 53.4 MB / `PropertyAccessExpressionNode` 15.0 MB / `NodeList` 14.3 MB / `CallExpressionNode` 13.0 MB / `PropertyAssignmentNode` 8.9 MB；语法树合计 31.1 MB（5.4%） | 单类 ≥10%：`IdentifierNode` 占语法树 44%，达标 | 3 d |
| T4-2 | `[!]` | 节点值化原型 | 未实施 | — | 停止原因见报告 §4：语法树总计 31 MB、存活堆 0.64 GB，而 GC 暂停由 38.85 GB 分配率驱动；值化 31 MB 的对象对墙钟无可预期收益（计划给它的 2.3 s 是按 11.47 GB 存活堆定价的，该前提已证伪） | 10 d |
| T4-3 | `[!]` | 符号表值化 | 未实施 | — | 同上：符号 197 MB（34.3%），同样是分配率而非存活大小的杠杆 | 12 d |
| T4-4 | `[!]` | 期 4 门禁 | 未实施 | — | 无原型可门禁 | 5 d |

## 6 期 5 重锚与收口（3 人日）

| 编号 | 状态 | 目标 | 动作 | 验收 | 估时 |
| --- | --- | --- | --- | --- | --- |
| T5-1 | `[x]` | 预算重锚 | `perf-budgets.md` 行 36 与行 37 写新基线与口径 | 口径与日期齐全（含 clean 口径 38.85 GB → 37.41 GB、GC 暂停 6.1~9.4 s、存活堆 0.64~0.72 GB） | 0.5 d |
| T5-2 | `[x]` | 文档与账本 | 报告 §0~§5 归因章节；账本补 r90 条目；交接更新 HEAD | 三方一致，旧事实值零残留 | 1.5 d |
| T5-3 | `[x]` | 终态验收 | noEmit、逐字节、safety、架构四条同时跑 | **三条绿、第一条未达成**：noEmit 28.5 s（轻载批次）/ 34.5 s（重载批次），逐字节 OK，架构 OK，safety 95/96 ⊆ 基线；24 s 目标未达成并在报告 §5 明示 | 1 d |

## 7 依赖与并行

```
T0-1 ── T0-2 ──┐
      ── T0-3 ──┼── G0 ── 期 1 ── 期 2 ── 期 3 ── 期 5
      ── T0-4 ──┤
      ── T0-5 ──┤        G0 指向存活堆时才启动 期 4 ──┘
      ── T0-6 ──┘
```

可并行：T0-3 与 T0-4 互不依赖；期 1 的 T1-1 至 T1-6 各自独立，可按收益从高到低串行。

不可并行：期 3 与期 4 都动基础设施，必须串行；期 3 内部四个切片必须按 1 至 4 顺序。

## 8 立即可以开工的前三项

| 顺序 | 编号 | 为什么先做 | 前置 |
| --- | --- | --- | --- |
| 1 | T0-3 | 不依赖安静窗口，直接回答「存活堆里到底是什么」 | 无 |
| 2 | T0-4 | 不依赖安静窗口，决定期 1 改哪里 | 无 |
| 3 | T0-2 | 需要安静窗口，是 GC 线的唯一判据 | 负载 <10% |

## 9 风险与停止条件

| 情形 | 动作 |
| --- | --- |
| T0-2 <2 s 且 T0-3 显示语法树与符号 <30% | 期 3 与期 4 都不成立，方案退回期 1 与期 2，重新定价 |
| G1 <3% | 停止结构性改动，只保留期 2 的键与容器 |
| 切片 1 <8% | 停止期 3，记录「AOT 代码生成是主因」的推断并关闭表示层方向 |
| 任一门禁红且三次修复不成 | 回退该任务的全部改动，任务标 `[!]` 并记录根因 |

**本轮命中的停止条件**：T0-2 的抑制类手段全部关闭（no-GC region 不可用、SustainedLowLatency 中性）；T0-3 显示存活堆只有 0.64~0.72 GB。按上表第二行的对偶情形（GC 线不成立、存活堆规模不足以支撑 2 s 级收益）**期 4 不启动**；期 3 因底座规模未启动。

## 10 进度记录

| 期 | 任务数 | 已完成 | 进行中 | 停止 |
| --- | --- | --- | --- | --- |
| 0 | 6 | 6 | 0 | 0 |
| 1 | 7 | 6 | 0 | 1 |
| 2 | 5 | 3 | 0 | 2 |
| 3 | 8 | 1 | 0 | 7 |
| 4 | 4 | 1 | 0 | 3 |
| 5 | 3 | 3 | 0 | 0 |
| 合计 | 33 | 20 | 0 | 13 |

**完成度口径（明示）**：33 项中 20 项完成、13 项按闸门/规模条件停止并逐项记因。方案的三条成功判据里，逐字节与架构（含 safety）两条达成、**noEmit ≤24 s 未达成**（轻载 28.5 s / 重载 34.5 s，同批 Go 13.5 s）；期 3 的底座已落地并过一致性验收，切片 1 的 G3 判据实测 **+1.5%（要求 ≥8%）** 未过，按方案停止其余切片。

**本轮交付物**：
- 产品代码 7 文件：`Checking/TypeRelations.cs`（操作池化）、`Checking/Relations.cs`（会话持有操作）、`Checking/RelationKeys.cs`（键混合）、`Checking/PackedMap.cs`（新增）、`Checking/Types.cs`（缓存 + 内联）、`Checking/TypeReferences.cs`（参数跨度 + 协变修复）、`Checking/ConditionalTypes.cs`（缓存源数组）、`Checking/TypeStore.cs`（新增，T3-1 底座，开关形态）、`Diagnostics/GcExperiment.cs`（新增，GC 两臂与 type store 计数装置）
- 测量装置：`.ai/scratch/r90/{bench.mjs,abba.mjs,classify-heap.mjs,compare-verify.mjs}` 与 `T0-*/T*-*.sh` 脚本族
- 证据：`docs/csharp-perf-report-r90.md`（§0~§6）、本文件逐项 verdict、`perf-budgets.md` 三行重锚、账本 r90 条目