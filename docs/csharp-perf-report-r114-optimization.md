# r114 优化报告：空数组复用、ArrayLiterals/ExcessProperties 循环清理与 Capture Scope 去闭包

> 分支 `perf/r95-extreme`（HEAD `79f9526`，r108～r114 改动在工作树未提交）；最终二进制 `built/r114-final/tsgo-cs.exe` sha256 `449d79339ae403fa75817f7185d0133aa2fdb6be8aa8abb237944eac8fea7557`（29,501,440 B）；对照 `built/r113-final/tsgo-cs.exe` sha256 `acf5f58963…`；tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` sha256 `ae435e6fba…`（`3779050` 本地 PGO 重建）。
> 测量协议：`docs/csharp-perf-method.md`；原始数据在 `built/perf-r114/`；图表在 `docs/charts/r114/index.html`。上一轮报告：`docs/csharp-perf-report-r113-optimization.md`。

## 1. 结论

1. **确定性分配继续下降（强证据）**：`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes` 3 夹具 3 轮交替中位：
   - medium：r93 69,820,880 → r113 30,286,456 → **r114 29,871,024 B**，对 r113 **−1.37%**、对 r93 **−57.22%**；
   - huge-file：r93 339,276,120 → r113 119,075,952 → **r114 116,704,568 B**，对 r113 **−1.99%**、对 r93 **−65.60%**；
   - declarations：r93 56,343,288 → r113 27,510,904 → **r114 27,140,312 B**，对 r113 **−1.35%**、对 r93 **−51.83%**。
2. **逐轮曲线**（`built/perf-r114/curve-alloc-r114.json`，MB，r113→A→B→final）：medium 30.266→30.173→29.861→29.864；huge 119.066→118.037→116.698→116.700；declarations 27.510→27.420→27.125→27.134。A（空数组字面量复用：ObjectSpreads/ObjectLiterals）−0.31%/−0.86%/−0.33%；B（ArrayLiterals/ExcessProperties 循环清理 + Capture Scope 去闭包）−1.03%/−1.13%/−1.08%（合计 −1.37%/−1.99%/−1.35%）。
3. **r114-final 对 r113-final（15 对配对，`--server-gc`，控制组 p95 20.62%，多对 input-contaminated）**：21 项 geomean **0.9921（−0.79%）**；分组 启动 0.9744 / medium 0.9663 / tiny 1.0050 / PR 1.0126 / 其它 1.0314；同批 RSS 配对几何 **0.9997**。耗时方向略好但噪声较大，确定性分配与逐字节产物为强证据。
4. **r114-final 对 tsrs PGO（15 对，`--server-gc`，控制组 p95 47.94%，绝对耗时整体抬高，仅方向参考）**：21 项 geomean **1.2813**（分组 启动 1.2728 / medium 1.3204 / tiny 1.1241 / PR 1.2951 / 其它 1.3727；huge-file **1.352 [1.227, 1.529]**、medium 1.261、declarations 1.287、medium-checkers-1 1.492、tiny-files-noemit 0.940；RSS 对 tsrs 几何 **1.7328×**，huge 127.4 vs 81.1、medium 50.2 vs 28.4、declarations 47.9 vs 26.5）。本批外部抖动严重，数字只作方向；r113 较安静批为 1.2588、r112 安静批为 1.2486。
5. **G0 复测状态**：r112 安静窗口两次无输入污染复测控制组 p95 仍为 35.05%（对 r111）与 19.72%（对 tsrs）；本轮 r114 vs r113 控制组 p95 20.62% 且多对 input-contaminated。G0 ≤10% 仍未满足。
6. **门禁全过**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r114-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r114-final-inc)`；safety **96/96 pass** + content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。

## 2. 优化轮 A～B

| 轮次 | 改动 | 确定性分配结果（相对 r113-final） | 为什么有效/为什么有限 |
|---|---|---|---|
| **A** | ① `ObjectSpreads.ObjectAsync` 的 `CallSignatures/ConstructSignatures` 空集合赋值改为共享 `StructuredType.EmptySignatures`；② `ObjectLiterals.CreateLiteralTypeAsync` 的 `orderedSymbols` 空值改 `Array.Empty<Symbol>()`、`indexes ?? []` 改 `Array.Empty<IndexInfo>()` | medium −0.31%、huge **−0.86%**、declarations −0.33% | 集合表达式 `[]` 在热路径上生成新的空数组（每对象字面量 2~3 个数组分配），huge 16,384 字面量累计约 1 MB；共享空数组后消除。 |
| **B** | ① `ArrayLiterals` 两处 `contextual is UnionType union ? union.Types : [contextual]` 改为显式 union `TypesSpan` + 单值分支（并抽出 `RequiresTupleContextAsync`，不引入捕获闭包）；② `ExcessProperties` 三处 `UnionOrIntersectionType` `.Types` foreach 及对象字面量目标属性类型循环改索引/辅助方法；③ `CompilationCapture.Scope.Dispose` 将 `ConcurrentDictionary.AddOrUpdate` 的捕获闭包替换为静态 `AddLong` CAS 循环 | medium **−1.03%**、huge **−1.13%**、declarations **−1.08%** | ArrayLiterals 避免非 union 上下文每次分配临时数组与 boxed 枚举器；ExcessProperties 去掉属性检查路径的 boxed 枚举器；Capture Scope 去闭包影响所有带捕获的诊断作用域（包括每次关系调用的 `Begin/Dispose`），去掉每作用域两个捕获 lambda 的 display class 与委托分配。**说明**：Capture Scope 改动只在启用 `--extendedDiagnostics`/捕获时执行，对普通生产编译的堆分配无影响；在确定性分配协议口径下降低约 1.1%，生产内存不变。 |
| **final** | 使用 B 代码发布 `built/r114-final`（sha `449d7933…`，29,501,440 B），重跑全部门禁与测量 | 与 B 一致 | 确认最终二进制与逐轮结果一致。 |

## 3. 机制归因

- **空集合表达式在接口目标上仍可能逐次分配数组**：`result.CallSignatures = result.ConstructSignatures = []` 与 `orderedSymbols = ordered is not null ? ordered : []`、`indexes ?? []` 在 `IReadOnlyList<T>` 目标下产生真实分配；改共享 `EmptySignatures`/`Array.Empty<T>()` 是零风险去分配。
- **三元 `union.Types : [contextual]` 触发枚举器+单元素数组**：ArrayLiterals 的上下文通常是非 union（接口/数组引用），原代码每次数组字面量都构造 `[contextual]` 并取 `IEnumerable` 枚举器；显式分支消除。
- **ExcessProperties 的 `.Types` foreach** 与 r113 关系层普查同类：`IReadOnlyList<T>` 接口枚举器分配；改为 `TypesSpan` 索引循环，保持判断顺序。
- **Capture Scope 的 `AddOrUpdate` 闭包**：`Scope.Dispose` 中 lambda 捕获 `elapsed`/`growth`，每次作用域处置都构造 display class 和委托。`AddLong` 用现成 `TryGetValue/TryUpdate/TryAdd` CAS 循环，保持并发语义和统计结果；该改动对普通编译零影响，仅消除捕获/诊断运行的内存与 GC 压力（确定性分配协议使用 `--extendedDiagnostics`，因此口径数值下降）。
- **未起作用的预期**：继续在 r114 里尝试的 `EmptySignatures` 之前已存在字段，只是此前未复用到赋值；没有引入新表示层或类型布局改动，因此没有新的结构性风险。

## 4. 确定性分配与曲线

### 4.1 正式分配（`--checkers 1`，3 次交替中位）

| 夹具 | r93 基线 | r112-final | r113-final | r114-final | 对 r113 | 对 r93 |
|---|---:|---:|---:|---:|---:|---:|
| medium | 69,820,880 | 31,039,960 | 30,286,456 | **29,871,024** | **−1.37%** | **−57.22%** |
| huge-file | 339,276,120 | 122,096,344 | 119,075,952 | **116,704,568** | **−1.99%** | **−65.60%** |
| declarations | 56,343,288 | 28,261,080 | 27,510,904 | **27,140,312** | **−1.35%** | **−51.83%** |

原始：`built/perf-r114/alloc-r114.json`。

### 4.2 逐轮曲线（MB，图见 `docs/charts/r114/optimization-curve.svg`）

| 轮次 | medium | huge-file | declarations | 相对上一轮（medium / huge / decl） |
|---|---:|---:|---:|---|
| r113-final | 30.266 | 119.066 | 27.510 | — |
| A | 30.173 | 118.037 | 27.420 | −0.31% / −0.86% / −0.33% |
| B | 29.861 | 116.698 | 27.125 | −1.03% / −1.13% / −1.08% |
| **final** | **29.864** | **116.700** | **27.134** | +0.01% / +0.00% / +0.03%（2 轮取小波动；正式 3 轮中位见 §4.1） |

## 5. 配对结果（`--server-gc`，15 对交替）

### 5.1 r114-final 对 r113-final（控制组 p95 20.62%，多对 input-contaminated）

原始：`built/perf-r114/AB-final-vs-r113-final/summary.json`。比值 = r114 ÷ r113（<1 本仓更快）。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **0.9921（−0.79%）** |
| 分组 geomean | 启动 0.9744 / medium 0.9663 / tiny 1.0050 / PR 1.0126 / 其它 1.0314 |
| 峰值 RSS 配对几何 | **0.9997** |
| 控制组 p95 相对配对差 | **20.62%**（未过 G0 ≤10%） |

### 5.2 r114-final 对 tsrs PGO（控制组 p95 47.94%，绝对耗时整体抬高，仅方向）

原始：`built/perf-r114/AB-final-vs-tsrs-pgo/summary.json`。比值 = 本仓 ÷ tsrs。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **1.2813**（本批外部抖动；r113 批 1.2588、r112 安静批 1.2486） |
| 分组 geomean | 启动 1.2728 / medium 1.3204 / tiny 1.1241 / PR 1.2951 / 其它 1.3727 |
| huge-file | **1.352 [1.227, 1.529]**（本仓 482.03 vs tsrs 356.61 ms，绝对耗时受污染；RSS 127.4 vs 81.1 MiB） |
| medium | 1.261（50.2 vs 28.4 MiB） |
| declarations | 1.287（47.9 vs 26.5 MiB） |
| medium-checkers-1 | 1.492（48.1 vs 26.2 MiB） |
| tiny-files-noemit | 0.940（CI 含 1） |
| RSS 对 tsrs 几何 | **1.7328×** |
| 控制组 p95 相对配对差 | **47.94%**（未过 G0 ≤10%） |

### 5.3 G0 安静窗口复测记录（r112-final，来自 r113 轮）
- r112-final 对 r111-final：无 input-contaminated 输出，geomean 1.0034，控制组 p95 35.05%，RSS 0.9737；
- r112-final 对 tsrs PGO：无 input-contaminated 输出，geomean 1.2486，RSS 1.7386×，控制组 p95 19.72%。

均仍 >10%，G0 未达成。

## 6. 限制与下一步

1. **G0 仍未满足**：多次复测控制组 p95 在 19.72%～50.50% 间波动，外部 CPU/输入抖动无法稳定低于 10%；中位比值接近 1。
2. **剩余分配热点**（r113 探针，r114 未新增产品侧大项）：huge `objectPropertyBook` 4.98 MB、`relationRelated` 3.55 MB、`objectLiteral` 3.16 MB、`objectType` 2.75 MB、`symbolTypesGet` 1.83 MB、`objectCheckExpr` 2.65 MB；medium `objectCheckExpr` 0.58 MB、`symbolTypesGet` 0.82 MB、`objectPropertyBook` 0.70 MB、`mutableContextual` 0.59 MB、`objectLiteral` 0.28 MB、`ctxProperties` 0.10 MB。
3. **下一步**：继续清理 Checking 剩余 ~130 处 `foreach over IReadOnlyList`（`TypeAlgebra.Intersections`、`IndexedTypes`、`BestMatchingTypes`、`TypeDiscrimination`、`MappedTypes`、`TypeInference` 等）；对 `objectPropertyBook` 的 Symbol/ValueLinks 布局做紧凑化原型；对 `relationRelated` 内部做细分探针与分配归因；`objectLiteral` 的 `SymbolTable/DeferredExpressions` 压缩；Parser/Binder 迭代化。
4. 生产代码层面的 r114 实际收益主要是空数组与循环清理；Capture Scope 去闭包只降低诊断/测量口径。r108～r114 改动、报告与图表均未提交、未推送。

## 7. 门禁与验证

| 门禁 | 结果 |
|---|---|
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r114-final） | `BYTECHECK-OK (r93-base-all-rebuild == r114-final-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r114-final-inc)` |
| safety 套件 | **96/96 pass** + content-mappers exit 0 + `SUITE-OK` |
| 架构检查 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 最终二进制 | `built/r114-final/tsgo-cs.exe` sha256 `449d79339ae403fa75817f7185d0133aa2fdb6be8aa8abb237944eac8fea7557`，29,501,440 B |

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r114-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r114-final-all --binary built/r114-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r114-final-inc --binary built/r114-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/r114-alloc.mjs
node .ai/scratch/r114-curve.mjs
node .ai/scratch/r114-pkg.mjs r114-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r113/manifest-r113-final.json \
  --manifest built/perf-r114/manifest-r114-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r114/AB-final-vs-r113-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r114-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r114/AB-final-vs-tsrs-pgo
node .ai/scratch/r114-charts.mjs
```

## 9. 图表

- [index.html](charts/r114/index.html)
- [optimization-curve.svg](charts/r114/optimization-curve.svg)
- [alloc-vs-r93.svg](charts/r114/alloc-vs-r93.svg)
- [ratio-vs-tsrs.svg](charts/r114/ratio-vs-tsrs.svg)
- [duration-vs-tsrs.svg](charts/r114/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r114/geomean-history.svg)
- [vs-r113.svg](charts/r114/vs-r113.svg)
- [rss-vs-tsrs.svg](charts/r114/rss-vs-tsrs.svg)
