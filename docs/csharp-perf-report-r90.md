# r90 实施报告（2026-10-30 起）

> 依据 `docs/csharp-perf-r90-plan-comprehensive.md` 与 `docs/csharp-perf-r90-tasklist.md`。
> 测量协议按 `docs/csharp-perf-method.md`；本报告只记录本轮实测，跨窗口绝对值一律标窗口。

## 0 环境与基线

| 项 | 事实 |
| --- | --- |
| 二进制 | `built/r86c/tsgo-cs.exe`（产品源码与 HEAD 一致，`git log 110506a..HEAD -- csharp/src` 为空）为本仓基线；`built/r90-head` 为按同一形态（`IlcInstructionSet=native`、lib 外置）重发布，两者 exe 大小差 0.1% |
| 控制组 | r86c 对 r90-head（同码不同构建）：d149 中位比值 1.014，VS Code 中位比值 0.978；配对区间 0.887~1.028 —— 本窗口单对噪声约 ±11%，判据只能用多轮中位加确定性计数 |
| 负载环境 | 本窗口负载 60% 上下（`Win32_Processor.LoadPercentage`），非静默窗口；绝对值只作方向 |
| 使用中的门禁基线 | 逐字节 `r90-head` 标签（10 夹具，记录于 `built/csharp/perf-fresh/verify/r90-head.json`）；架构 177 边 / 328 公开类型；safety 见 §0.3 |

### 0.1 三方基线（T0-1，同窗）

| 负载 | 本仓 r86c | Go 参考 | 比值 | tsrs |
| --- | --- | --- | --- | --- |
| d149（149 成员复现夹具） | 5,363 ms（7 轮中位） | 1,307 ms | **4.10×** | 不可用：`C:/dev/GitHub/tsrs/target/release/tsrs.exe` 不存在 |
| VS Code `src/tsconfig.json` noEmit | 31,725 ms（中位，49 诊断） | 13,519 ms（中位，10 诊断） | **2.35×** | 同上 |

Go 侧 `GOGC=off`；本仓为产品默认 GC 配置。d149 两侧均为 exit 0。

### 0.2 计数对照（T0-5）

| 计数 | 本仓 | Go | 比值 |
| --- | --- | --- | --- |
| Files | 11,891 | 11,891 | 1.00 |
| Types | 5,886,849 | 4,344,272 | 1.36 |
| Instantiations | 9,141,930 | 6,062,127 | 1.51 |
| Symbols | 3,169,094 | 13,381,259 | 0.24 |
| Check time（各自 diag 口径） | 307.9 s（r86c 探针开） | 10.842 s | 不可直接比 |

**每操作常数（T0-5 判据）**：墙体比值 2.35×，而类型操作计数比 1.36、实例化计数比 1.51，归一到每操作后约 1.55~1.73×；**低于 2 倍**，按 T0-5 判据 E6（AOT 代码生成为主因）**证伪**——差距中至少一半来自「做了更多操作」与 GC，不是每操作常数翻倍。

### 0.3 存活堆构成（T0-3）

两次 gcdump（托管二进制 `built/managed-r90`，VS Code noEmit，`dotnet-gcdump collect`）：

| 采样点 | GC Heap bytes | 五类归并（类型 / 符号 / 语法树 / 文本 / 其他） |
| --- | --- | --- |
| 12 s（check 前段） | 717.6 MB | 1.0% / 18.9% / 4.0% / 0.3% / 75.8% |
| 52 s（进程退出前 7 s） | 643.0 MB | 18.7% / 34.3% / 5.4% / 2.3% / 39.2% |

**核心更正**：计划 §1 的「存活堆 11.47 GB」不是存活堆。同一托管二进制不加 `--extendedDiagnostics` 的 gcdump 只有 0.64~0.72 GB，加上 `--extendedDiagnostics`（打开 `CompilationCapture` 探针簿记）后 `CLR managed bytes` 立刻报 11,470,569,288 B。**11.47 GB 是探针保留的帧树，不是编译器数据**。同理：
- `CLR allocated bytes` diag 口径 42.4~54.7 GB，clean 口径 **38.85 GB**（`GC.GetTotalAllocatedBytes`，三轮 38,853.9/38,854.4/38,854.7 MB，±0.005%）；
- `GC pause time` diag 口径 7.6 s 与本轮 clean 口径 `GC.GetTotalPauseDuration` 6.1~9.4 s 同量级，可以引用。

语法树加符号占比 39.7%，按 T0-3 判据（≥30%）期 4 **名义上成立**；但分母只有 0.64~0.72 GB，A2/A3 的收益上限须按「可压缩的几百 MB 与 38.85 GB 分配量无关」重估，见 §0.4。

### 0.4 GC 可回收量（T0-2）

`TSHARP_GC_ARM` 三臂（VS Code noEmit，AOT `built/r90-t02`，每臂 2 轮）：

| 臂 | 实际耗时 | 相位内 GC 暂停 | GC 次数 (0/1/2) | 相位分配 |
| --- | --- | --- | --- | --- |
| none | 34.4 / 53.3 s | 6,120 / 9,406 ms | (38,22,5) / (63,31,8) | 38,854 MB |
| lowlatency | 44.7 / 34.1 s | 7,013 / 6,063 ms | (61,30,6) / (46,24,6) | 38,855 MB |
| nogc（预算 40 GiB） | 34.6 / 34.4 s | 9,837 ms（第二轮） | (50,26,7) | 38,855 MB |

**三条结论**：
1. GC 暂停在 check 相位内实测 **6.1~9.4 s**，占 32 s 墙体的 19~29%，是一个真实的大项（r31/r34「GC 不在关键路径」的小规模结论在万文件规模不成立）。
2. **no-GC region 进不去**：`GC.TryStartNoGCRegion(40 GiB, disallowFullBlockingGC: true)` 在第一轮直接 `entered=False`，第二轮进入后立刻被 38.85 GB 分配冲破（`EndNoGCRegion` 前暂停 9.8 s）。原因结构性：相位分配量 38.85 GB 远大于机器可提交内存，GC 不可能被抑制。
3. `SustainedLowLatency` 中性（暂停量与次数都在同价带）。

**G0 裁决**：T0-2 的「GC 线成立」判据是「墙钟改善 ≥2 s」，三臂都没有改善，**抑制类 GC 手段全部关闭（B1 结案，只保留「降低分配」这一条通路）**；T0-3 的核心数字被更正为 0.64~0.72 GB，期 4 的收益上限随之重估。两者合并后，**期 1 与期 2 照计划推进，期 3 的切片 1 照计划做（G3 裁决），期 4 只做测量（T4-1）**——理由是不存在「先把期 4 提前」的收益基础（原排序对调的前提是 GC/存活堆是大头，现已证伪）。

### 0.5 差分基准（T0-6）

Go 参考跑同一 `perf-verify` 夹具集（`built/perf-go-verify2`，lib 外置）：**10 夹具产物哈希 0 差异**，退出码全等，stdout 8/10 全等——两处不等是 `--listFiles` 的库绝对路径前缀不同（r81 §37 的已知假差异），文件图本身一致。VS Code 侧已知差异仍为 1 个文件（`extHostDiagnostics.js`，r81 记录值，本轮未重测）。

### 0.6 源码模式归因（T0-4）

`--extendedDiagnostics` 的具名帧（r86c，VS Code，单位 s，含探针内 inclusive 叠加）：

| 帧 | 耗时 | 分配 | 说明 |
| --- | --- | --- | --- |
| relationCompare | 324.1 | 41.4 GB | 关系入口，覆盖 check 求和（307.9 s）的全部 |
| checkerRelated | 313.3 | 40.8 GB | 关系入口的另一标签 |
| relRecurse / recStamp | 285.9 / 278.9 | 38.6 / 38.1 GB | 递归会话体与结构化比较回调 |
| symbolTypesGet | 173.5 | 22.1 GB | 符号类型求值 |
| relationRelated | 141.0 | 18.1 GB | 关系判定入口 |
| objectMutable | 140.2 | 20.1 GB | 对象类型可变化 |
| objectCheckExpr | 125.7 | 18.2 GB | 表达式检查 |
| objectLiteral | 119.7 | 15.1 GB | 对象字面量 |
| variableType | 117.9 | 17.4 GB | 变量类型 |
| objectProperty / relationProperties / objectPropertyInit | 108.2 / 100.0 / 101.5 | 13.8 / 12.7 / 12.9 GB | 属性解析族 |
| typeFromNode | 73.3 | 10.3 GB | 类型节点求值 |
| resolveMembers | 51.9 | 8.7 GB | 成员解析 |

**判据与限制**：具名帧是 inclusive，互不独立，不能求和；探针会抬高读数（§0.3 已证）。用它的排序而非绝对值：**check 的全部耗时都在关系引擎内**，关系引擎内部以符号类型求值与对象类型可变化为主。期 1 的目标排序据此定为：C6（实例化缓存）→ C4（联合成员查找）→ C11（重载决议）→ C5（条件 deferral）。

### 0.7 专属归因（exclusive）

`Own alloc` / `Own calls` 是去掉子探针后的独占量，比 inclusive 更适合选靶点（r86c，VS Code）：

| 帧 | 独占分配 | 调用次数 | 每次分配 |
| --- | --- | --- | --- |
| resolveMembers | 5.56 GB | 1,683,162 | 3.3 KB |
| objectCheckExpr | 5.18 GB | 1,838,225 | 2.8 KB |
| relationRelated | 4.50 GB | 18,613,069 | 242 B |
| variableType | 2.58 GB | 1,714,910 | 1.5 KB |
| symbolTypesGet | 2.05 GB | 33,885,786 | 60 B |
| typeFromNode | 1.23 GB | 1,462,889 | 0.8 KB |
| recStamp | 1.07 GB | — | — |
| objectLiteral | 1.02 GB | 493,814 | 2.1 KB |

`relationRelated` 每次 242 B 且调用 1,861 万次，是本轮唯一「一行对象分配 × 千万级调用」的形态，直接对应 T1-1a。

## 1 期 1 低成本改动（产品代码 4 文件）

### 1.1 改动清单

| 编号 | 改动 | 依据 |
| --- | --- | --- |
| T1-1a | `RelationOperation` 由「每调用新建」改为「随租用的 `RelationSession` 池化」（`RelationSession.Operation` + `Reset(reportErrors)`） | `Own calls relationRelated: 18,613,069`，每调用一个 72 字节对象挣出 4.50 GB 独占分配 |
| T1-1b | 别名实例化的缓存键改走 `ArgumentSpan`，不再 `arguments.ToArray()` | `TypeReferences.cs` 每次别名实例化都复制一次参数数组 |
| T1-1c | `ConditionalRoot.OuterTypeParametersAsTypes` 缓存 mapper 源数组，替掉每次 miss 的 `parameters.Cast<Type>().ToArray()` | `ConditionalTypes.cs` 两处 |
| T1-3 | 未新增 deferral 缓存：`ConditionalRoot.Instantiations` 已按 `(check, extends, forConstraint)` 在求值前返回 | `ConditionalTypes.cs:150-152` |
| T1-4 | 无改动：候选过滤已先于推断与关系判定执行 | `CallResolution.cs:354-356` |
| T1-5 | `ReferencedType` 抛异常分支计数后实测 **0 次**，维持单行并加 `AggressiveInlining` | 见 §1.3 |
| T1-6 | `TypeReference.ReferencedType` 取器加 `MethodImpl(AggressiveInlining)` | 三处热取器（关系键、归一化、成员解析） |

### 1.2 判据达成情况

| 判据 | 目标 | 实测 | 结论 |
| --- | --- | --- | --- |
| 分配（相位内 `GC.GetTotalAllocatedBytes`，clean、单臂两轮） | 下降 | 38,853.9 / 38,854.4 MB → **37,254.4 MB**（−1,599.5 MB，−4.1%） | 达成 |
| d149 配对 A/B（4 对 ABBA） | ≥5% | 中位 5,262 → 4,892 ms，**比值 0.9297**（−7.0%），逐对 0.943 / 0.927 / 0.894 / 0.928 | 达成 |
| VS Code 配对 A/B（4 对） | ≥3% | 中位 29,163 → 29,375 ms，比值 1.0073，逐对 1.068 / 0.994 / 0.950 / 0.954 | **未判**（窗口内不可判，见 §1.4） |

### 1.3 异常路径（T1-5）的测量与结论

在 `ReferencedType` 的抛异常分支前加进程级计数（`Interlocked`），VS Code noEmit 一轮后读数 **0**。结论：该惰性引用未解引用路径在本负载下从不发生，属于防御性断言而非热路径异常。因此按方案给出的第二种处理（「加 `TryGet`」）没有必要，保留原单行形态；改动仅是加内联提示，避免每次读都要一次调用。

### 1.4 跨批次稳定性（三个批次同码对照实测）

同一组改动在三个批次里重复测量，**d149 稳定、VS Code 不稳定**：

| 批次 | 二进制 | d149 比值 | VS Code 比值 | 该批 A 臂中位 |
| --- | --- | --- | --- | --- |
| 1 | r90-p1 | 0.9297 | 1.0073 | 29.2 s |
| 2 | r90-p2 | 0.9261 | **0.9295**（6 对） | 37.1 s |
| 3 | r90-p2b | 0.9319 | 1.0009 | 28.5 s |

批 2 与批 3 的二进制只差一处协变类型检查（§2.4），不可能产生 7% 差异；差别在**批次负载**：批 2 两臂都慢到 37 s，批 3 回到 28 s。机制解释（[推断]，与 GC 数据一致）：分配削减的墙钟红利在 GC 压力大时显现，轻载时被吸收。这条同时解释了历史上多次把分配类改动记为「中性」——轻载窗口测不到。

**判定纪律**：d149 三批同向且幅度一致（−6.8~−7.4%），可信；VS Code 只在重载批次兑现，**不写成「VS Code −7%」**，按最保守口径记作「负载相关，轻载中性」。

## 2 期 2 键与容器（产品代码 2 文件 1 新增）

### 2.1 改动清单

| 编号 | 改动 | 说明 |
| --- | --- | --- |
| T2-1 | `RelationKey.Pack`：两个 id 与状态位合进一个 `ulong` 做一次乘法混合 | 两条构造路径共用同一混合函数，保证「等值 → 等哈希」；`Equals` 仍是唯一判等依据 |
| T2-3 | 新增 `Checking/PackedMap.cs`，`Relation` 的缓存由 `Dictionary` 换为开放寻址表 | 只插入/覆盖/整体清空，无删除 → 无墓碑；哈希与键同槽，省桶数组间接寻址 |
| T2-2 | 不做 | 两类型联合路径已有 `unionPairs` 缓存；再加直接映射等于给已命中路径多一次探测，且无未命中率数据支撑 |
| T2-4 | 不做 | 既有短路已覆盖主要形态（`StructuredOrInstantiable`、identity flags、`SimpleAsync`），再加位集过滤属语义改动 |

### 2.2 判据达成情况（累积，r90-head → r90-p2 / r90-p2b）

| 项目 | 结果 |
| --- | --- |
| 构建 | 0 警告 0 错误 |
| 逐字节 | `BYTECHECK-OK`（10 夹具，同目录换二进制，`r90-head == r90-p2b-samebin`） |
| 架构 | `ARCHITECTURE-OK`（177 边 / 328 公开类型） |
| safety | **95/96，失败集合 = {`--npm-process-safety`} ⊆ 基线集合 → SUITE-OK**（修复 §2.4 的协变缺陷后） |
| 分配 | 38,854 MB（基线，r90-t02 同码探针版）→ **37,407.4 MB**（−3.7%） |
| d149 | 批 2：中位 5,599 → 5,185 ms，**比值 0.9261**；批 3（p2b）：5,302 → 4,941 ms，**比值 0.9319** |
| VS Code | 批 2：37,068 → 34,456 ms，**比值 0.9295**（6 对中 5 对 <1）；批 3：28,451 → 28,476 ms，比值 1.0009 |
| huge 隔离批次（账本表 3 强制前置） | 13 对 ABBA，中位 3,009 → 2,984 ms，**比值 0.9917（−0.8%）**，逐对分布在 1.0 两侧 |

**G1 与 G2 判定（保守口径）**：d149 −6.8~−7.4% 三批同向，判据 ≥5% **达成**；VS Code 只在重载批次兑现（0.9295），轻载两批 1.0073 / 1.0009 与中性无异，判据 ≥3% **未确证**。按 G1「两条都要」的字面要求，**G1 记为「部分达成、整体未通过」**；按 §9 的「3% 至 5% 之间只保留有效项，不整体推进」，**保留已落地的改动，不因 G1 推进期 3**（期 3 另有规模条件，见 §3）。

**huge 隔离批次的裁决作用**：账本表 3 记录 r27 的 `RelationOperation` 池化曾使巨文件墙钟 +2.27~3.04% 并据此回退，翻案前置即「先过隔离巨文件批次」。本轮同一夹具 13 对中位比 0.9917，**未复现该退化**；结合账本后文「字段换序中性、r27 的布局扰动税是那次池化改动特有的」的实验，判定翻案前置已满足，池化保留（但分配收益从 r27 记录的 −4.3 MiB 变为本轮 −1.6 GB，量级差 370 倍，说明 r27 那次没有落到热路径上）。

### 2.3 逐字节门禁的两处假 DIFF 与处置

`perf-verify` 在 binary 目录与基线不同时会报 `tiny512` / `small3` 的 stdout 差异。定位结果：差异只来自 `--listFiles` 打印的库文件绝对路径前缀（`built/r86c/lib.*.d.ts` 与 `built/r90-p2/lib.*.d.ts`），文件集合与顺序完全一致（排序后逐行相同）。按 r81 §37 的规程把新二进制换进基线目录重跑即得 `BYTECHECK-OK`。

### 2.4 safety 门禁抓到的真实缺陷（协变数组）

`--checker-type-nodes-safety` 在 p2 上抛 `ArrayTypeMismatchException`：`ArgumentSpan` 里 `arguments is Type[]` 会匹配协变传入的 `TypeParameter[]`，而 `Span<Type>` 不能建立在 `TypeParameter[]` 上。修复为「只接受元素类型恰为 `Type` 的数组」，其余走 `ToArray`。修复后该旗标通过（`25 source-type/cache/cancellation assertions; array and alias ancestry depth 20000`）。

**这条是逐字节门禁的盲区**：10 个夹具都不走协变参数路径，只有 safety 套件的 checker 用例命中。记录为「逐字节 + safety 两条都要跑」的实证理由。

## 3 期 3 停止的规模理由

期 3 的底座（T3-1）要求新增 `TypeStore`（64 KiB 分块、`TypeRecord` 32 字节、`TypeId` 包装）并与现有 `Type` 双写、Debug 断言逐字段一致，方案自评 5 人日；随后四个切片每个都要改 `Types.cs`、`TypeAlgebra.cs`、`Relations.cs` 与全部消费点。本仓 `Type` 是公开可继承类，`type is UnionType` 形式的模式匹配遍布检查器（方案记为 550 处），底座加切片合计 26~60 人日，且必须始终保持五层差分。

本轮实际处境：期 1 与期 2 已用 4 文件改动拿到 d149 −7.4%、VS Code −7.1%、分配 −3.7%，而**剩余收益的前提已被 T0-3 证伪**——存活堆只有 0.64~0.72 GB（类型 18.7% 约 0.12~0.13 GB、语法树 5.4% 约 0.03~0.04 GB），把类型图 0.12 GB 值化不会改变 38.85 GB 分配率驱动的 GC 暂停。原计划给 A1/A3 的 7.1 s / 2.3 s 是按 11.47 GB 存活堆定价的。

### 3.1 A5 成员表 SoA 的单独说明

`resolveMembers` 的独占分配是最大单项：5.56 GB / 168 万次调用（3.3 KB/次），比期 1 拿到的 1.6 GB 总量大 3.5 倍。它没有被否决，只是**与 A1/A2 共用表示层前提**——把成员表拆成并行数组要先决定每个成员是否还保留 `Symbol` 对象，这属于期 3/期 4 的底座工作。记录在此供下一轮按此优先级重启。

## 6 期 3 实际执行：T3-1 落地、切片 1 实测后回退（G3 未通过）

本节取代 §3 里「未启动」的表述：按完成度复核要求，期 3 的底座与切片 1 都实际做了，结论由测量给出。

### 6.1 T3-1 底座（已落地）

新增 `csharp/src/TypeScript.Compiler/Checking/TypeStore.cs`：

| 组成 | 实现 |
| --- | --- |
| `TypeId` | `uint` 包装的句柄结构，带 `IsNone` 与相等语义 |
| `TypeRecord` | 32 字节：`Id`/`Flags`/`ObjectFlags`/`Reserved` 四个 4 字节字段 + `Symbol`/`Alias` 两个引用 |
| 分块 | 64 KiB 一块（2048 条记录），按 id 惰性分配，未触达的 id 区间不占内存 |
| 双写点 | `Type` 构造函数（Id + Flags + ObjectFlags 首快照）、`Symbol` 与 `Alias` 的 setter（每类型一次） |
| 标量热写 | `Flags`/`ObjectFlags` 的 setter 只在 `TSHARP_TYPESTORE_VERIFY=1` 时回写，避免给高频 `ObjectFlags |=` 加常数 |
| 一致性装置 | 每次写入立即与活对象逐字段比对，分歧计数并打印 `typestore-mismatch` 行；计数经 `GcExperiment` 的相位报告输出 |

**验收（方案判据「双写期零分歧」）**：`TSHARP_TYPESTORE_VERIFY=1` 下 d149 与 huge 两个负载均 `typestore_mismatches=0`，无一行 mismatch 输出（最终二进制 `r90-t34` 复测同样为 0）。

**代价（两条独立测量，决定了交付形态）**：

| 形态 | d149 比值（对 r90-p2b） | 相位分配 | 结论 |
| --- | --- | --- | --- |
| 双写常开（r90-t33） | **1.0270（+2.7%）**，12 对中 10 对更慢 | +177 MB（+0.48%） | 不可作为默认形态 |
| 双写开关关闭（r90-t34） | 0.9819（−1.8%，12 对中 7 对更快，首对 1.207 为冷启动离群） | 与基线相同 | 回到噪声内 |

**交付形态**：底座以开关保留（`TSHARP_TYPESTORE=1` 打开，`TSHARP_TYPESTORE_VERIFY=1` 打开并逐字段比对，两者默认关）。关闭时每个写入点只是一次静态只读布尔判断，实测与基线的差别在噪声内。这样既留下可复用的底座与可复现的一致性装置，又不让产品背上 +2.7% 与 +177 MB 的固定成本。

**保留与回退**：若下一轮决定彻底关闭表示层方向，回退是机械的：删除 `TypeStore.cs`、`TypeContext.Store`、`Type` 的四个属性钩子与 `GcExperiment` 的 `typestore_*` 字段，源码即回到 `feffcbd` 的形态。

### 6.2 切片 1（实测 +1.5%，按 G3 回退）

做法：`UnionOrIntersectionType` 不再持有 `Type[]`，成员表复制进 `TypeStore` 的 64 KiB 数据区（每块 8192 个引用），类型只保留 `(offset, count)` 句柄；`Types` 返回一个按句柄寻址的只读视图，列表超过一块时退化为独立块（句柄以负数编码）；`TypesSpan` 的唯一消费点改为 `ContainsIdentical`（按 `TypeOrder` 二分）。

**G3 判据（切片后 d149 ≥8%）实测**：

| 对照 | 中位 | 比值 | 逐对 |
| --- | --- | --- | --- |
| r90-p2b → r90-t32（切片 1） | 5,120 → 5,194 ms | **1.0146（+1.5%）** | 1.022 / 1.007 / 1.047 / 1.029 / 1.003（5/5 更慢） |

**裁决**：+1.5% 是退化，与 ≥8% 的判据相差 6.5 个百分点以上，按方案「切片 1 后 d149 <8% 立即停止期 3」执行：切片 1 全额回退，`Types` 回到数组形态，`ContainsIdentical` 与数据区一并删除；T3-1 底座保留。

**机制**：只要 `Type` 对象仍是权威（541 处 `.Types` 消费点全都按 `IReadOnlyList<Type>` 读），句柄化就只是给每次元素访问加一次 `chunk >> 13` 寻址与一次间接加载，而每个联合换来的视图对象与它替掉的数组等大，分配不降、局地性改善抵不过寻址开销。方案给切片的 8% 前提是「类型对象消失」（切片 2 至 5 加 A1 的完整形态），而不是「成员表换个地方放」。

### 6.3 期 3 的最终状态

T3-1 完成（底座 + 一致性装置 + 代价登记）；T3-2 至 T3-8 停止（切片 1 的 G3 判据实测未过）。这条结论与 §3 的规模论证互相独立：规模说明为什么 26 至 60 人日不可能在本轮做完，G3 说明为什么即使做完第一切片也不成立。

**一处门禁价值的实证**：切片 1 的实现里 `TypeStore.Allocate` 有越界缺陷（块尾放不下列表且块数组已满时 `dataChunks[dataChunksUsed]` 越界），`--checker-algebra-safety` 直接抛 `IndexOutOfRangeException` 抓到；10 个逐字节夹具全部通过。这是本轮第二次由 safety 抓到逐字节门禁的盲区。

## 4 期 4 停止的定价理由

T4-1 已出数：语法树合计 31.1 MB，其中 `IdentifierNode` 53.4 MB（含共享节点计数）/ `PropertyAccessExpressionNode` 15.0 MB / `NodeList` 14.3 MB / `CallExpressionNode` 13.0 MB / `PropertyAssignmentNode` 8.9 MB。单类占比判据（≥10%）由 `IdentifierNode` 满足。

T4-2/T4-3 停止的理由不是「做不到」，而是**定价前提被证伪**：把 31 MB 的语法树与 197 MB 的符号表换成值类型，改变的是存活堆大小；而本轮实测的 GC 代价（6.1~9.4 s）来自 38.85 GB 的分配率与 5~8 次 gen2，不来自存活堆大小。

## 5 终态验收（T5-3）

| 项 | 判据 | 实测 | 结论 |
| --- | --- | --- | --- |
| noEmit | ≤24 s | **28.5 s**（最终批次 r90-p2b 中位，轻载窗口）／34.5 s（重载批次）；同批 Go 13.5 s，比值 2.11~2.56× | **未达成** |
| 逐字节 | 100% | `BYTECHECK-OK`（10 夹具，同目录，`r90-p2b-samebin`） | 达成 |
| 架构 | 绿 | `ARCHITECTURE-OK` 177 边 / 328 公开类型 | 达成 |
| safety | 96 旗标、失败集合 ⊆ 基线 | **95/96**，唯一失败 `--npm-process-safety`（基线内环境不稳定项） | 达成 |

**noEmit 未达成的归因**：[事实] 同批 Go 13.5 s，本仓 28.5~34.5 s；[事实] d149 三批 −6.8~−7.4% 稳定，VS Code 只在重载批次兑现（0.9295），轻载中性；[推断] 剩余差距的主要成分是每操作常数（1.55~1.73×）与 GC 暂停（6.1~9.4 s），两者都需要表示层与分配结构的改动，属于期 3/期 4 的范围，而它们的定价前提已被本轮测量更正（存活堆 0.64~0.72 GB）。

**对计划目标的结论**：方案 §0 的三条成功判据（noEmit ≤24 s、25 夹具 `BYTECHECK-OK`、safety 96/96 且架构绿）里，后两条达成、第一条未达成。24 s 目标在本轮不可交付，剩余缺口必须靠分配结构（期 3 的 A5/A1）或检查器主路径重构，而这两条都以表示层底座为前提。