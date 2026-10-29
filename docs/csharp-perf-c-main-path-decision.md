# 检查器主路径重构的定价材料（r81 §18.2 移交，2026-10-28）

> **类型**: decision-material ｜ 关联: `docs/csharp-perf-plan-r81-large-project.md` §16.10/§17/§18.2、`.ai/perf-ledger.md` r27/r43/r46/r57
> 用途：为「是否立项检查器主路径重构」提供可判定的测量计划、量具现状、成本与风险。本文不含收益承诺，收益必须由原型定价。

## 1 为什么只剩这条路

r81 的四族分配归属测量（VS Code noEmit，Own 口径）已经把可回收质量定位到「不存在 ≥2 GB 的块」：

| 族 | Own 分配 | 归属结论 |
| --- | ---: | --- |
| `objectCheckExpr` | 7.99 GB（29.3%） | 每个可变上下文表达式的检查本体，形状化不消除 |
| `resolveMembers` | 4.22 GB（15.5%） | 重复率 0、268 字节/成员，载荷正常 |
| `relationRelated` | 3.95 GB（14.5%） | inclusive 17.05 GB 中 82.8% 是 `CompareAsync` 本体 |
| `variableType` | 2.21 GB（8.1%） | inclusive 20.37 GB 中 94% 在推断路径 |

物化路径（`symbolTableBuild` 62.5 MB + `namedScan` 51.9 MB）合计 114 MB，占 47.87 GB 的 0.24%，且 b 路径第 0 步已证伪（字面量成员表与 `symbol.Exports` 95.4% 不一致）。所以任何 ≥2 GB 的削减都必须动上述四族的本体，即检查器主路径。

## 2 量具现状（决定能否定价）

| 量具 | AOT 可用性 | 能回答什么 | 证据 |
| --- | --- | --- | --- |
| `--extendedDiagnostics` 相位与分配 | 可用 | 相位墙钟、进程分配、按站点 Own/Inclusive 分配 | r81 全部测量 |
| 进程内 `Probe` 分配标记 | 可用 | 任意命名帧的分配量与调用数（本会话已用于 `relCompare`/`relSession`/`namedScan`） | `AllocationProbes` 40 个槽位 |
| 进程内 `Probe time` | 可用（`ProbeDurations` 已能输出 `Probe time <name>`） | 任意命名帧的墙钟增量 | `emitBufferGrow` 曾输出 0.027 s |
| EventPipe / `dotnet-trace` / `dotnet-counters` | **不可用** | 全进程 CPU 采样、总线下钻 | r27、r49 两次确认 AOT 挂接失败 |
| 指令计数（Linux `perf stat`） | 需 Linux runner | 确定性指令数，可替代采样做 A/B | 未接入 |
| 隔离巨文件批次 | 可用 | 关系链改动的布局敏感回归 | r27 纪律，`huge` 夹具 |

**关键结论**：r27 记录的「布局扰动归因前置未解」指 EventPipe 不通，但**进程内时间探针在 AOT 上可用**（本会话已用同类机制测出 `emitBufferGrow` 的耗时）。因此布局扰动并非不可归因，只是要走「双构建 + 同名帧时间差值」的路线，而不是采样。

## 3 定价原型的最小口径（1~2 周）

1. **基线**：HEAD 构建加 8 个关系子帧时间探针（`relNormalize`/`relSimple`/`relWeak`/`relIdentical`/`relUnion`/`relRecurse`/`relKeys`/`relCompare`，分配版已存在，补时间版），记录 `huge` 隔离批次与 VS Code 的帧级墙钟；
2. **变体**：取第 1 至 2 周内成本最低的一处布局改动（例如 `RelationOperation` 字段重排或 `Type` 子类字段收敛），同批两臂交替 10 对以上；
3. **判据**：若帧级时间差能解释整体墙钟差（误差 <1 个噪声带），说明归因路线成立，可进入主路径重构的规模化定价；若不能，则布局扰动仍不可归因，重构的回归风险无法控制，**不予立项**；
4. **产物**：一张帧级时间对照表 + 一次布局改动的 A/B + 归因是否成立的结论。

### 3.1 第 1 步已完成：帧级耗时在 AOT 上可读（2026-10-28 实测）

不需要新增探针：既有的分配探针在 `NoteProbe` 里同时累加耗时（`ticks > 0` 时写入 `probeDurations`），只是打印被 `Take(16)` 截断。把时间探针的输出上限临时放开到 48 后，`huge` 隔离批次（单次，`--extendedDiagnostics`）直接读出关系子帧的帧级耗时：

| 帧 | 耗时（summed） |
| --- | ---: |
| `relationCompare` | 0.814 s |
| `checkerRelated` | 0.803 s |
| `relRecurse` | 0.735 s |
| `recStamp` | 0.714 s |
| `relationProperties` | 0.343 s |
| `relationRelated` | 0.226 s |
| `relWeak` | 0.036 s |
| `relKeys` / `relSimple` / `relNormalize` / `relUnion` / `relIdentical` | 各 ≤0.003 s |

**这条数据的意义**：r27 记的「布局扰动归因前置未解」在实践上已解除。帧级耗时可以在 AOT 二进制上通过进程内探针读出，因此「改布局 → 同批两臂 → 比对同名帧耗时差」的定价路线可行，不需要 EventPipe。注意这些帧互相嵌套（`relationCompare` ⊂ `checkerRelated` ⊂ `relRecurse`），所以只能做同帧跨构建的差值比较，不能直接相加当作分账。

**剩余的第 2 至 4 步**（布局改动 A/B、帧差能否解释整体、结论）需要一次产品改动，属需要授权的部分。

## 4 成本与风险（不给收益承诺）

- **成本**：到达可测量原型 1~2 周；若原型通过，规模化重构（`CompareAsync` 分发与 `objectCheckExpr` 检查本体）按周计，且需重跑 r38 级三侧基线（Go 参考、C# 基线、夹具期望输出全部重锚）。
- **风险**：表 3 的关系链禁区；`Type`/`Operation` 对象布局敏感（r27 池化 +2.3~3.0% 前例）；已发布基线全部不可比；AOT 全链路验证（P0 #3）每次改动都要重跑。
- **收益**：只能由原型给出。参照量级：若 `CompareAsync` 本体削减 20%，按 inclusive 14.1 GB 与检查相位占比折算，端到端在个位数百分比区间；`objectCheckExpr` 同理。**不承诺任何数字。**

## 5 需要用户的一个决定

- 授权立项：我从 §3 的第 1 步开工（加 8 个时间探针 + 一次布局改动 A/B），不碰产品语义；
- 不授权：维持 r81 §17 的归档与两条防回潮线（noEmit ≤30 s、分配 ≤47.9 GB），本材料留档。

无论哪条，分配目标 47.87 → ≤45.87 GB 在 r81 范围内都不再作为承诺（§16.10 已撤回，依据是四族归属测量）。
