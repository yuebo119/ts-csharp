# r112 优化报告：上下文索引/接口快路、LateBoundSymbol 快判、字面量缩放同步化与关系 IdenticalShape 去枚举器

> 分支 `perf/r95-extreme`（HEAD `79f9526`，r108～r112 改动在工作树未提交）；最终二进制 `built/r112-final/tsgo-cs.exe` sha256 `9d12eae6ef75733738cce4c4bdb820df59cd111b675428e1cac07c4fe3613fbf`（29,505,024 B）；对照 `built/r111-final/tsgo-cs.exe` sha256 `8b2d632e2a…`；tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` sha256 `ae435e6fba…`（`3779050` 本地 PGO 重建）。
> 测量协议：`docs/csharp-perf-method.md`；原始数据在 `built/perf-r112/`；图表在 `docs/charts/r112/index.html`。上一轮报告：`docs/csharp-perf-report-r111-optimization.md`。

## 1. 结论

1. **确定性分配大幅下降（强证据）**：`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes` 3 夹具 3 轮交替中位：
   - medium：r93 69,843,384 → r111 35,141,632 → **r112 31,036,840 B**，对 r111 **−11.68%**、对 r93 **−55.56%**；
   - huge-file：r93 339,276,064 → r111 132,072,584 → **r112 122,099,896 B**，对 r111 **−7.55%**、对 r93 **−64.01%**；
   - declarations：r93 56,320,808 → r111 32,372,536 → **r112 28,282,688 B**，对 r111 **−12.63%**、对 r93 **−49.78%**。
2. **逐轮曲线**（`built/perf-r112/curve-alloc-r112.json`，MB，r111→A→C→D→E→F→final）：medium 35.136→33.256→31.616→31.044→31.043→31.051→31.042；huge 132.060→132.060→125.793→123.672→123.652→122.091→122.099；declarations 32.397→30.497→28.873→28.268→28.286→28.265→28.271。最大三步：A（medium/declarations 上下文索引/接口同步快路，−5.35%/−5.86%）、C（`LateBoundSymbol` 普通符号早退，−4.93%/−4.74%/−5.33%）、D（字面量缩放与 regular 类型同步包装，−1.8%～−2.1%）；F 的 `IdenticalShape` 索引循环带来 huge 额外 −1.28%。
3. **r112-final 对 r111-final（15 对配对，`--server-gc`，控制组 p95 25.62%）**：21 项 geomean **0.9712（−2.88%）**；分组 启动 0.9393 / medium 0.9733 / tiny 0.9750 / PR 0.9783 / 其它 0.9859；huge-file 0.977 [0.936,1.066]；同批 RSS 配对几何 **0.9726**：huge-file **140.7→131.2 MiB（−6.8%）**、medium 55.1→51.1、declarations 52.8→48.8、medium-checkers-1 53.0→49.0、tiny-files 50.4→50.2。分配下降开始部分转化为端到端改善；控制组噪声仍 >10%，未过 G0。
4. **r112-final 对 tsrs PGO（15 对，`--server-gc`）**：控制组 p95 **16.11%**（较 r111 的 29.60% 明显收敛，部分 pair 仍受外部污染），21 项 geomean **1.2530**（本仓 ÷ tsrs，r111 1.2710、r110 1.3031），分组 启动 1.2326 / medium 1.2824 / tiny 1.0580 / PR 1.3031 / 其它 1.3573；huge-file **1.379 [1.272, 1.671]**、medium 1.256、declarations 1.306、medium-checkers-1 1.398、tiny-files-noemit 0.932（CI 含 1）；RSS 对 tsrs 几何 **1.7436×**（r111 1.797×；huge 131.1 vs 80.9 MiB、medium 51.1 vs 28.4、declarations 48.8 vs 26.5）。
5. **门禁全过**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r112-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r112-final-inc)`；safety **96/96 pass**；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
6. **G0 仍未过**：r112 vs r111 控制组 p95 25.62%，r112 vs tsrs 16.11%（接近但仍 >10%）；外部负载与输入污染仍在，耗时只作方向；确定性分配、RSS、探针与逐字节产物为强证据。

## 2. 优化轮 A～F（逐轮改动、收益与原因）

| 轮次 | 改动 | 确定性分配结果（相对 r111-final） | 为什么起作用 / 没起作用 |
|---|---|---|---|
| **A** | `ContextualProperties.GetAsync` 增加 `TrySimpleIndex`：已解析 `ObjectType`（含非 instantiable 的 `TypeReference` 如 `ReadonlyArray<number>`）对数值/字符串索引签名同步返回，不再落入 `GetCoreAsync`；`ExpressionContexts.ApparentResultAsync` 的纯对象快路去掉 `TypeReference` 排除（非 instantiable 的 TypeReference 自身即 apparent，与 `TypeViews.ApparentAsync` 恒等一致） | medium **−5.35%**、declarations **−5.86%**、huge 0% | medium 的数组字面量 `[1,2,3]` 逐元素查上下文属性 `"0"/"1"/"2"`，原快路只在成员表找名字（找不到）→ 4608 次慢路，每次约 197 B；`TrySimpleIndex` 同步返回数值索引签名值类型。medium `ctxProperties` own 910→246 KB、`mutableContextual` own 958→590 KB；huge 无数组/接口，中性。 |
| **C** | `CheckerEnvironment.LateBoundSymbol` 将普通符号判定 `(Flags & ClassMember)==0 || Name != InternalComputed` 提前到 `LateMemberSymbol` 委托调用之前；普通符号直接返回，只有计算类成员才进入 `LateMembers.SymbolAsync` | medium **−4.93%**、huge **−4.74%**、declarations **−5.33%** | 发现 `Declaration` 的每调用成本都在 `host.LateBoundSymbol(symbol)`：普通符号也走委托并分配约 48 B/次。提前判定后 `CheckerSymbols.Declaration` 覆盖的所有声明查找受益；huge `objectProperty` own 1.57 MB（32768×48 B）→48 B，`ctxElement` own 48 B/call→0；medium `ctxElement` 295 KB→0，`objectLiteral`/`ctxProperties` 同步回落。 |
| **D** | `TypeWidening.LiteralAsync`/`LiteralBaseAsync` 与 `TypeAlgebra.RegularTypeAsync` 改为非 async 同步快路包装，慢分支保留（Union/限界/枚举宿主等），栈保护以 ForceYielding 慢路保持 | medium **−1.81%**、huge **−1.69%**、declarations **−2.10%** | 分段探针测得 `WidenLiteralAsync` 内 `widening.LiteralAsync` 与 `RegularTypeAsync` 各约 32 B/次（共 64 B/属性，huge 2.1 MB）；同步返回原语类型后 `mutableWiden` own 2.1 MB→0（medium 590 KB→0），直接去掉每属性异步包装分配。 |
| **E** | `SymbolTypes.GetAsync` 改同步包装（`StackGuard` 快判、`GetCoreAsync` 同步分发、缓存命中直接返回）；`VariableAsync` 拆缓存快路与 `VariableSlowAsync` | 分配中性（−0.0%） | 该路径原本就同步完成，收益仅在调用帧简化；保留作为无回归同步化并过全部门禁。 |
| **F** | `StructuralRelations.IdenticalShape` 两处 `foreach` over `IReadOnlyList<Symbol>` 改为索引 `for`；`TypeRelations.RelatedAsync`/`CompareAsync`/`CompareCoreAsync`、`Relations.RecursiveAsync` 增加同步完成包装，慢路保留 | huge **−1.28%**；medium/declarations 中性 | `IdenticalShape` 每次关系比较在 `IReadOnlyList<Symbol>` 上 boxed 枚举器两次，huge 16384 次比较 → `relIdentical` own 1.57 MB→160 B；关系入口包装本身分配收益约 0（`relationCompare` 96 B），保留为控制流简化。 |
| **final** | 使用 F 代码再次发布 `built/r112-final`（sha `9d12eae6…`，29,505,024 B），重跑全部门禁与测量 | 与 F 一致 | 确认最终二进制与逐轮结果一致。 |

## 3. 机制归因（为什么有效/为什么有些方向无效）

- **medium 的 hidden 成本是“索引签名上下文查询 + 接口上下文 TypeReference”**：`ContextualProperties` 命名成员快路对数组元素 `"0"` 不适用；`ApparentAsync` 对非 instantiable TypeReference 的额外 `MapAsync` 没有语义必要。补齐两条同步快路直接省下 `ctxProperties` 与 `mutableContextual` 的大部分 own 分配与调用开销。
- **普通符号也付出 LateBoundSymbol 代价**：之前只有 computed class member 需要 late binding，但 `CheckerEnvironment.LateBoundSymbol` 在检查快速条件前无条件调用委托；将该条件 hoist 后所有 `Declaration`/`Parent` 调用受益，且语义与 `LateMembers.SymbolAsync` 第一段完全一致。
- **`async ValueTask` 同步包装在 AOT 下不是零成本**：D 的分段探针证实 `widening.LiteralAsync`、`algebra.RegularTypeAsync` 各产生约 32 B/次的同步完成分配（与小型 AOT 微测试的零分配结果不同，真实方法体/调用形态触发了 StateMachine 相关分配）；改成同步快路包装后大范围下降。E 证明并非所有同步包装都有分配收益，需按探针判定。
- **接口集合 `foreach` 仍会分配 boxed 枚举器**：`IReadOnlyList<T>` 无结构枚举器，`IdenticalShape` 每次嵌套扫描两次分配；索引循环去掉 1.57 MB。这也是下一步扫描 medium/huge 其他 `foreach` over `IReadOnlyList` 的模板。
- **为什么 F 的关系入口包装没有额外收益**：探针显示 `relationRelated` own 仍约 3.55 MB、`relationCompare` own 96 B，说明关系层剩余成本主要不在入口 async 包装，而在 `RelatedCoreAsync` 内部对象/集合/归一化路径；下一步应针对性做关系层计时/分配剖析，而不是继续包装入口。

## 4. 确定性分配与曲线

### 4.1 正式分配（`--checkers 1`，3 次交替中位）

| 夹具 | r93 基线 | r110-final | r111-final | r112-final | 对 r111 | 对 r93 |
|---|---:|---:|---:|---:|---:|---:|
| medium | 69,843,384 | 36,318,664 | 35,141,632 | **31,036,840** | **−11.68%** | **−55.56%** |
| huge-file | 339,276,064 | 142,625,656 | 132,072,584 | **122,099,896** | **−7.55%** | **−64.01%** |
| declarations | 56,320,808 | 33,559,504 | 32,372,536 | **28,282,688** | **−12.63%** | **−49.78%** |

原始：`built/perf-r112/alloc-r112.json`。

### 4.2 逐轮曲线（MB，归一化图见 `docs/charts/r112/optimization-curve.svg`）

| 轮次 | medium | huge-file | declarations | 相对上一轮（medium / huge / decl） |
|---|---:|---:|---:|---|
| r111-final | 35.136 | 132.060 | 32.397 | — |
| A | 33.256 | 132.060 | 30.497 | −5.35% / 0.00% / −5.86% |
| C | 31.616 | 125.793 | 28.873 | −4.93% / −4.74% / −5.33% |
| D | 31.044 | 123.672 | 28.268 | −1.81% / −1.69% / −2.10% |
| E | 31.043 | 123.652 | 28.286 | −0.00% / −0.02% / +0.06% |
| F | 31.051 | 122.091 | 28.265 | +0.03% / −1.28% / −0.07% |
| **final** | **31.042** | **122.099** | **28.271** | −0.03% / +0.01% / +0.02% |

### 4.3 结构指标（探针 own）

- medium：`ctxProperties` 910→246 KB、`ctxElement` 786→0（探针 own 112 B）、`mutableContextual` 958→590 KB、`mutableWiden` 590→0 KB、`objectLiteral` 474→278 KB、`objectCheckExpr` 1,100→977 KB；
- huge-file：`relIdentical` 1.57 MB→160 B、`objectProperty` 1.57 MB→48 B、`ctxElement` 48 B/call→0、`mutableWiden` 2.10 MB→0、`objectLiteral` 3.95→3.16 MB；
- 剩余 huge own 热点：`objectCheckExpr` 5.0 MB（16,384 独特数值字面量 base+fresh LiteralType 与数字缓存）、`objectPropertyBook` 4.98 MB（Symbol+ValueLinks，152 B×32768）、`relationRelated` 3.55 MB、`objectType` 3.41 MB、`objectLiteral` 3.16 MB、`symbolTypesGet` 1.83 MB；medium：`objectCheckExpr` 0.98 MB、`symbolTypesGet` 0.82 MB、`objectPropertyBook` 0.70 MB、`mutableContextual` 0.59 MB、`objectLiteral` 0.28 MB、`ctxProperties` 0.25 MB、`objectType` 0.33 MB。

## 5. 配对结果（`--server-gc`，15 对交替）

### 5.1 r112-final 对 r111-final（控制组 p95 25.62%）

原始：`built/perf-r112/AB-final-vs-r111-final/summary.json`。比值 = r112 ÷ r111（<1 本仓更快）；部分 pair 受输入污染，耗时只作方向。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **0.9712（−2.88%）** |
| 分组 geomean | 启动 0.9393 / medium 0.9733 / tiny 0.9750 / PR 0.9783 / 其它 0.9859 |
| huge-file | 0.977 [0.936, 1.066]（RSS 140.7→131.2 MiB） |
| medium | 1.042（RSS 55.1→51.1 MiB） |
| declarations | 0.956（52.8→48.8 MiB） |
| 峰值 RSS 配对几何 | **0.9726** |
| 控制组 p95 相对配对差 | **25.62%**（未过 G0 ≤10%） |

### 5.2 r112-final 对 tsrs PGO（控制组 p95 16.11%，部分 pair 污染，仅参考）

原始：`built/perf-r112/AB-final-vs-tsrs-pgo/summary.json`。比值 = 本仓 ÷ tsrs（<1 本仓更快）。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **1.2530**（r111 1.2710，r110 1.3031，r109 1.2973） |
| 分组 geomean | 启动 1.2326 / medium 1.2824 / tiny 1.0580 / PR 1.3031 / 其它 1.3573 |
| huge-file | **1.379 [1.272, 1.671]**（本仓 430.33 vs tsrs 311.95 ms；RSS 131.1 vs 80.9 MiB） |
| medium | 1.256（51.1 vs 28.4 MiB） |
| declarations | 1.306（48.8 vs 26.5 MiB） |
| medium-checkers-1 | 1.398（49.0 vs 26.3 MiB） |
| tiny-files-noemit | 0.932（CI 含 1） |
| RSS 对 tsrs 几何 | **1.7436×**（r111 1.7972×） |
| 控制组 p95 相对配对差 | **16.11%**（仍 >10%，未达 G0） |

## 6. 限制与下一步

1. **G0 仍未满足**：r112 对 tsrs 控制组 p95 从 29.60% 降至 16.11%，但仍高于 10%；r112 对 r111 为 25.62%；部分 workload 仍记录 input-contaminated pair。需真正空闲窗口复测（建议 r112-final 对 r110/r111/tsrs）。
2. **剩余分配热点**：huge `objectCheckExpr` 约 5.0 MB（numeric literal base/fresh LiteralType 与 `Dictionary<double,LiteralType>` 扩容，下一步评估紧凑数字缓存或 fresh 表示惰性化，触及类型身份需隔离原型与全门禁）；`objectPropertyBook` 4.98 MB（符号/链接表示，下一步考虑属性符号块表/更紧凑链接）；`relationRelated` 3.55 MB（关系层内部对象/foreachi/归一化，不应再做入口包装）；`objectType` 3.41 MB（ObjectType 惰性签名/index/目标字段压缩）；`objectLiteral` 3.16 MB（SymbolTable 与逐字面量构造）。
3. **时间侧**：r112 对 r111 geomean −2.88% 已开始反映分配收益，但 medium 单负载与短负载仍受噪声；稳定后重点看 check 相位与 relation 路径的 CPU 采样，再决定是否投入 ObjectType/LiteralType 表示层改动。

## 7. 门禁与验证

| 门禁 | 结果 |
|---|---|
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r112-final） | `BYTECHECK-OK (r93-base-all-rebuild == r112-final-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r112-final-inc)` |
| safety 套件 | **96/96 pass**，`content-mappers` exit 0，`SUITE-OK` |
| 架构检查 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 最终二进制 | `built/r112-final/tsgo-cs.exe` sha256 `9d12eae6ef75733738cce4c4bdb820df59cd111b675428e1cac07c4fe3613fbf`，29,505,024 B |

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r112-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r112-final-all --binary built/r112-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r112-final-inc --binary built/r112-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/r112-alloc.mjs
node .ai/scratch/r112-curve.mjs
node .ai/scratch/r112-pkg.mjs r112-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r111/manifest-r111-final.json \
  --manifest built/perf-r112/manifest-r112-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r112/AB-final-vs-r111-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r112-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r112/AB-final-vs-tsrs-pgo
node .ai/scratch/r112-charts.mjs
```

## 9. 图表

- [index.html](charts/r112/index.html)
- [optimization-curve.svg](charts/r112/optimization-curve.svg)
- [alloc-vs-r93.svg](charts/r112/alloc-vs-r93.svg)
- [ratio-vs-tsrs.svg](charts/r112/ratio-vs-tsrs.svg)
- [duration-vs-tsrs.svg](charts/r112/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r112/geomean-history.svg)
- [vs-r111.svg](charts/r112/vs-r111.svg)
- [rss-vs-tsrs.svg](charts/r112/rss-vs-tsrs.svg)
