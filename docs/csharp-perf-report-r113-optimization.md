# r113 优化报告：数值字面量扫描与 regular literal 快路、ObjectType 惰性字段、foreach over IReadOnlyList 普查

> 分支 `perf/r95-extreme`（HEAD `79f9526`，r108～r113 改动在工作树未提交）；最终二进制 `built/r113-final/tsgo-cs.exe` sha256 `acf5f5896357f6c76a64b372069e8ab9a8879a36b2f6d38c1a6108edbca24604`（29,504,512 B）；对照 `built/r112-final/tsgo-cs.exe` sha256 `9d12eae6ef…`；tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` sha256 `ae435e6fba…`（`3779050` 本地 PGO 重建）。
> 测量协议：`docs/csharp-perf-method.md`；原始数据在 `built/perf-r113/`；图表在 `docs/charts/r113/index.html`。上一轮报告：`docs/csharp-perf-report-r112-optimization.md`。

## 1. 结论

1. **确定性分配继续下降（强证据）**：`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes` 3 夹具 3 轮交替中位：
   - medium：r93 69,828,080 → r112 31,038,592 → **r113 30,287,696 B**，对 r112 **−2.42%**、对 r93 **−56.63%**；
   - huge-file：r93 339,265,192 → r112 122,080,872 → **r113 119,073,808 B**，对 r112 **−2.46%**、对 r93 **−64.90%**；
   - declarations：r93 56,337,464 → r112 28,260,280 → **r113 27,503,408 B**，对 r112 **−2.68%**、对 r93 **−51.18%**。
2. **逐轮曲线**（`built/perf-r113/curve-alloc-r113.json`，MB，r112→A→B→C→final）：medium 31.035→30.520→30.510→30.212→30.258；huge 122.086→120.392→119.078→119.054→119.082；declarations 28.250→27.758→27.756→27.520→27.521。三步分别为 A（数值字面量扫描去重扫描 + ObjectType 惰性字段：−1.66%/−1.39%/−1.74%）、B（MutableAsync regular literal 快路：huge −1.09%，medium/declarations 位移 −0.03%）、C（关系/检查器 foreach over IReadOnlyList 普查：medium −0.98%、declarations −0.85%、huge −0.02%）。
3. **r113-final 对 r112-final（15 对配对，`--server-gc`，控制组 p95 50.50%）**：21 项 geomean **0.9940（−0.60%）**；分组 启动 0.9979 / medium 0.9893 / tiny 0.9926 / PR 0.9994；medium 0.960 [0.878,1.041]、tiny-files 0.963 [0.935,1.018]、huge-file 1.003 [0.954,1.016]；同批 RSS 配对几何 **0.9956**（huge-file **131.2→128.3 MiB**、medium 51.1→50.3、declarations 48.8→48.0、medium-checkers-1 49.0→48.3）。控制组噪声大，耗时只作方向，分配与 RSS 为强证据。
4. **安静窗口 G0 复测（r112-final）**：无 `Recorded input-contaminated pair` 输出，但控制组 p95 仍超标：
   - r112-final 对 r111-final：21 项 geomean **1.0034（+0.34%）**，控制组 p95 **35.05%**（medianRatio 1.0352），RSS 几何 **0.9737**；未过 G0；
   - r112-final 对 tsrs PGO：21 项 geomean **1.2486**（分组 启动 1.2072 / medium 1.2814 / tiny 1.0762 / PR 1.2868；huge 1.415 [1.395,1.430]、ck1 1.432、tiny-noemit 0.969），RSS 几何 **1.7386×**；控制组 p95 **19.72%**（medianRatio 1.0007），仍 >10%，未过 G0。
5. **r113-final 对 tsrs PGO（15 对，`--server-gc`，控制组 p95 35.50%，部分 pair 输入污染）**：21 项 geomean **1.2588**（分组 启动 1.2181 / medium 1.2905 / tiny 1.0997 / PR 1.2918 / 其它 1.3735）；huge-file **1.386 [1.305, 1.507]**、medium 1.259、declarations 1.251、medium-checkers-1 1.410、tiny-files-noemit **0.976 [0.960, 0.992]**；RSS 对 tsrs 几何 **1.7339×**（huge 128.3 vs 81.0、medium 50.3 vs 28.4、declarations 48.0 vs 26.5）。r112 安静复测批为 1.2486、RSS 1.7386×。
6. **门禁全过**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r113-final2-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r113-final2-inc)`；safety **95/96 pass**（唯一失败 `--npm-process-safety` 已知基线；`--tracing-safety` 10974 断言下限通过）+ content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。

## 2. 优化轮 A～C（逐轮改动、收益与原因）

| 轮次 | 改动 | 确定性分配结果（相对 r112-final） | 为什么起作用 / 没起作用 |
|---|---|---|---|
| **A** | ① `Checker.Expression.LiteralGrammar` 不再用 `Scanner` 重扫数值字面量，而是直接按节点 `Pos..End` 切原始源码检查 `.`（保留 `number.TokenFlags` 判定），删除 `literalScanner` 字段；② `StructuredType`/`ObjectType` 将 `CallSignatures`/`ConstructSignatures`/`IndexInfos`/`WithoutAbstractConstructSignatures`/`Mapper`/`Instantiations` 移入惰性 `StructuredExtras`（`Target` 保留内联，空集合赋值不分配） | medium **−1.66%**、huge **−1.39%**、decl **−1.74%** | ① 数值扫描原先每字面量经 `ScanNumber` 调用 `NumberText(double)` 分配约 64 B（huge 16,384 个数字 ≈1.05 MB，探针 `numGrammar` 1,048,728 B）；节点 span 已含原始 token，直接切片无分配。② ObjectType 每字面量省 48 B（huge `objectType` 探针 3.41→2.75 MB）；空签名/index 赋值不创建 extras，`Target` 保持内联避免 TypeReference 额外对象。 |
| **B** | `ExpressionContexts.MutableAsync` 对 6 种直接字面量（Numeric/String/NoSubstitutionTemplate/BigInt/True/False）调用新增 `CheckExpressionRegularLiteralAsync` 返回 **regular** 字面量而不是 fresh；`WidenLiteralAsync`/`TypeWidening.LiteralAsync` 增加 `regularLiteral` 放宽规则（慢分支保持原语义）；trace 模式（`context.TraceRecorder != null`）保留旧 fresh 路径 | huge **−1.09%**（−1.31 MB）；medium/declarations −0.03% | MutableAsync 最终结果总是 `RegularTypeAsync` 或 primitive，fresh 字面量对象只在临时步骤内使用后丢弃；huge 16,384 个不同数字值各有一个 80 B fresh LiteralType。medium/declarations 重复值少（fresh 类型被缓存复用），所以收益小。trace 保留分支修复 tracing-safety 断言从 10971 回到 ≥10974。 |
| **C** | `foreach` over `IReadOnlyList<T>` 普查第一批：`ObjectRelations`（Weak/CommonProperties/ExcessTarget/Properties/MembersToIndex 的 Types 与属性表循环）、`StructuralRelations`（Intersection 目标循环）、`ContextualProperties`（`TrySimpleIndex` 的 `IndexInfos` 循环、intersection 循环）、`ExpressionContexts`（composite.Types）、`TypeFactQueries`、`TypeProperties`、`TypeKeys`、`TypeNormalization`、`TypeAlgebra`（Union 构造 Filter）、`ObjectSpreads`（union.Types）改成 `TypesSpan`/索引循环 | medium **−0.98%**、declarations **−0.85%**、huge −0.02% | `IReadOnlyList<T>` 的 `foreach` 通过 `IEnumerable<T>.GetEnumerator()` 分配 boxed 枚举器（即使是空数组也分配）。medium 数组元素上下文 `TrySimpleIndex` 对 `IndexInfos` 的空枚举占主要部分；关系对象属性遍历、类型查询循环也受益。huge 主要路径多命中已有简单快路，收益小。 |
| **final** | 使用 C 代码加 tracing 分支再次发布 `built/r113-final`（sha `acf5f589…`，29,504,512 B），重跑全部门禁与测量 | 与 C 一致 | 确认最终二进制与逐轮结果一致。 |

## 3. 机制归因（为什么有效/为什么有限）

- **数值字面量扫描的 64 B 是 `Scanner.ScanNumber` 的规范化文本分配**：`LiteralGrammar` 只需要原始文本是否含 `.`，不需要 `Value` 规范化文本；节点 `Pos..End` 直接切源码即可，去掉隐藏的每次数字扫描分配。
- **ObjectType 布局压缩按真实字段使用率分配**：对象字面量类型的 `CallSignatures/ConstructSignatures/IndexInfos` 全为空、`Mapper/Instantiations` 为空，移动这些字段到惰性 extras 后每个 ObjectType 小 48 B；`Target` 保留内联是因为 TypeReference 上它是常用字段，若一起挪走会导致大量 TypeReference 额外分配。
- **fresh LiteralType 是 MutableAsync 的临时对象**：`MutableAsync` 的契约最终返回 regular/primitive，fresh 仅用于内部 widening/关系判断；向 `ExpressionTypes` 传入 regularLiteral 标记后先返回 base 类型，再由 `TypeWidening.LiteralAsync` 的 regular 分支完成同样的 widening，结果与逐字节产物验证一致。只在 trace 模式保留旧 fresh 路径以避免改变 trace 类型物化。
- **foreach 普查揭示系统性枚举器税**：检查器大量集合字段类型是 `IReadOnlyList<T>`，即使底层是数组，接口 `GetEnumerator()` 也分配 `SZGenericArrayEnumerator`（约 32 B/次，空列表同样分配）。`UnionOrIntersectionType.TypesSpan` 已存在，热关系/上下文/查询路径改索引循环即可省掉，无需改集合类型或表示层。剩余 132 处 `.Types` foreach 及更多 `IReadOnlyList` 循环仍是后续普查对象。
- **安静窗口复测**：本轮两次无输入污染复测控制组 p95 仍为 35.05%（r112 vs r111）与 19.72%（r112 vs tsrs），说明即使低输入活动，外部 CPU 抖动仍让 G0 失败；中位比值接近 1.0（1.0352/1.0007），不能据此宣称 G0 达标。

## 4. 确定性分配与曲线

### 4.1 正式分配（`--checkers 1`，3 次交替中位）

| 夹具 | r93 基线 | r111-final | r112-final | r113-final | 对 r112 | 对 r93 |
|---|---:|---:|---:|---:|---:|---:|
| medium | 69,828,080 | 35,155,112 | 31,038,592 | **30,287,696** | **−2.42%** | **−56.63%** |
| huge-file | 339,265,192 | 132,080,304 | 122,080,872 | **119,073,808** | **−2.46%** | **−64.90%** |
| declarations | 56,337,464 | 32,375,536 | 28,260,280 | **27,503,408** | **−2.68%** | **−51.18%** |

原始：`built/perf-r113/alloc-r113.json`。

### 4.2 逐轮曲线（MB，图见 `docs/charts/r113/optimization-curve.svg`）

| 轮次 | medium | huge-file | declarations | 相对上一轮（medium / huge / decl） |
|---|---:|---:|---:|---|
| r112-final | 31.035 | 122.086 | 28.250 | — |
| A | 30.520 | 120.392 | 27.758 | −1.66% / −1.39% / −1.74% |
| B | 30.510 | 119.078 | 27.756 | −0.03% / −1.09% / −0.01% |
| C | 30.212 | 119.054 | 27.520 | −0.98% / −0.02% / −0.85% |
| **final** | **30.258** | **119.082** | **27.521** | +0.15% / +0.02% / +0.00%（本轮 2 轮取小波动；正式 3 轮中位见 §4.1） |

### 4.3 结构指标（探针 own）

- medium：`objectCheckExpr` 977→**584 KB**、`ctxProperties` 246→**98 KB**、`objectType` 331→**270 KB**、`objectLiteral` 278 KB、`objectPropertyBook` 700 KB、`mutableContextual` 590 KB、`symbolTypesGet` 815 KB、`relationRelated` 337 KB、`ctxElement` 112 B；
- huge-file：`objectCheckExpr` 5.0→**2.65 MB**、`objectType` 3.41→**2.75 MB**、`objectLiteral` 3.16 MB、`objectPropertyBook` 4.98 MB、`relationRelated` 3.55 MB、`symbolTypesGet` 1.83 MB；`relIdentical` 160 B（r112 修复保持）、`ctxElement` 112 B、`mutableWiden` 0；
- 剩余可优化项：`objectLiteral` own 3.16 MB（SymbolTable ≈1.7 MB + DeferredExpressions/deferredSourceNodes 等）、`objectPropertyBook` 4.98 MB（符号/链接表示）、`relationRelated` 3.55 MB（关系内部对象/异步/归一化）、`objectType` 2.75 MB、`symbolTypesGet` 1.83 MB；剩余 `foreach over IReadOnlyList` 132 处（`.Types` 等）可直接按 `TypesSpan` 模板继续清理。

## 5. 配对结果（`--server-gc`，15 对交替）

### 5.1 r113-final 对 r112-final（控制组 p95 50.50%）

原始：`built/perf-r113/AB-final-vs-r112-final/summary.json`。比值 = r113 ÷ r112（<1 本仓更快）；控制组噪声大，耗时只作方向。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **0.9940（−0.60%）** |
| 分组 geomean | 启动 0.9979 / medium 0.9893 / tiny 0.9926 / PR 0.9994 |
| medium | 0.960 [0.878, 1.041]（RSS 51.1→50.3 MiB） |
| declarations | 1.020 [0.918, 1.072]（48.8→48.0 MiB） |
| huge-file | 1.003 [0.954, 1.016]（131.2→128.3 MiB） |
| 峰值 RSS 配对几何 | **0.9956** |
| 控制组 p95 相对配对差 | **50.50%**（未过 G0 ≤10%） |

### 5.2 r112-final 安静窗口 G0 复测

| 批次 | geomean（本仓 ÷ 对照） | 控制组 p95 | RSS 配对几何 | 备注 |
|---|---:|---:|---:|---|
| r112-final 对 r111-final | **1.0034**（+0.34%） | **35.05%**（medianRatio 1.0352） | **0.9737** | 无 input-contaminated 输出；短负载仍有抖动，未过 G0 |
| r112-final 对 tsrs PGO | **1.2486** | **19.72%**（medianRatio 1.0007） | **1.7386×** | 无 input-contaminated 输出；控制组仍 >10%，未过 G0 |

r112 安静对 tsrs 批细节：分组 启动 1.2072 / medium 1.2814 / tiny 1.0762 / PR 1.2868 / 其它 1.3696；huge 1.415 [1.395,1.430]、medium 1.235、declarations 1.255、ck1 1.432、tiny-noemit 0.969（CI 含 1）。

### 5.3 r113-final 对 tsrs PGO（控制组 p95 35.50%，部分 pair 输入污染，仅参考）

原始：`built/perf-r113/AB-final-vs-tsrs-pgo/summary.json`。比值 = 本仓 ÷ tsrs。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **1.2588**（r112 安静批 1.2486） |
| 分组 geomean | 启动 1.2181 / medium 1.2905 / tiny 1.0997 / PR 1.2918 / 其它 1.3735 |
| huge-file | **1.386 [1.305, 1.507]**（本仓 299.48 vs tsrs 216.01 ms；RSS 128.3 vs 81.0 MiB） |
| medium | 1.259（50.3 vs 28.4 MiB） |
| declarations | 1.251（48.0 vs 26.5 MiB） |
| medium-checkers-1 | 1.410（48.3 vs 26.3 MiB） |
| tiny-files-noemit | **0.976 [0.960, 0.992]**（本仓 106.98 vs tsrs 109.64 ms） |
| RSS 对 tsrs 几何 | **1.7339×**（r112 安静批 1.7386×） |
| 控制组 p95 相对配对差 | **35.50%**（未过 G0 ≤10%，部分 workload 记录 input-contaminated pair） |

## 6. 限制与下一步

1. **G0 仍未满足**：两次无输入污染的安静复测控制组 p95 分别为 35.05% 与 19.72%，中位比值接近 1；外部 CPU 抖动使 p95 门槛失效，需真正无干扰窗口或调整优先级的受控测量才能判定。
2. **剩余分配热点**：huge `objectPropertyBook` 4.98 MB（Symbol 96B + ValueLinks 48B + 表项/扩容）、`relationRelated` 3.55 MB（关系内部对象与异步路径，需细分探针）、`objectLiteral` 3.16 MB（SymbolTable/DeferredExpressions）、`objectType` 2.75 MB（可继续压缩 Members/Properties 关系或移除 ObjectType 额外字段）、`symbolTypesGet` 1.83 MB、`objectCheckExpr` 2.65 MB（base LiteralType + boxed double + 数字缓存；fresh 已消除）。
3. **foreach 普查剩余**：`Checking/` 中仍有约 132 处 `foreach (var part in X.Types)` 以及 `IReadOnlyList` 属性/成员遍历，下一步按 `TypesSpan`/索引循环模板批量清理（优先 `TypeAlgebra.Intersections`、`TypeInference`、`MappedTypes`、`Discriminated`、`ContextualProperties` 等），预计 medium/declarations 还能继续下降，huge 取决于命中路径。
4. **时间侧**：r113 对 r112 geomean −0.60%、分配 −2.4%；下一步仍需在安静窗口确认，重点仍是 check 相位与 relation 内部结构。

## 7. 门禁与验证

| 门禁 | 结果 |
|---|---|
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r113-final） | `BYTECHECK-OK (r93-base-all-rebuild == r113-final2-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r113-final2-inc)` |
| safety 套件 | **95/96 pass**（唯一 `--npm-process-safety` 已知基线；`--tracing-safety` 10974 断言通过）+ content-mappers exit 0 + `SUITE-OK` |
| 架构检查 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 最终二进制 | `built/r113-final/tsgo-cs.exe` sha256 `acf5f5896357f6c76a64b372069e8ab9a8879a36b2f6d38c1a6108edbca24604`，29,504,512 B |

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r113-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r113-final2-all --binary built/r113-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r113-final2-inc --binary built/r113-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/r113-alloc.mjs
node .ai/scratch/r113-curve.mjs
node .ai/scratch/r113-pkg.mjs r113-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r112/manifest-r112-final.json \
  --manifest built/perf-r113/manifest-r113-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r113/AB-final-vs-r112-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r113-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r113/AB-final-vs-tsrs-pgo
node .ai/scratch/r113-charts.mjs
```

## 9. 图表

- [index.html](charts/r113/index.html)
- [optimization-curve.svg](charts/r113/optimization-curve.svg)
- [alloc-vs-r93.svg](charts/r113/alloc-vs-r93.svg)
- [ratio-vs-tsrs.svg](charts/r113/ratio-vs-tsrs.svg)
- [duration-vs-tsrs.svg](charts/r113/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r113/geomean-history.svg)
- [vs-r112.svg](charts/r113/vs-r112.svg)
- [rss-vs-tsrs.svg](charts/r113/rss-vs-tsrs.svg)
