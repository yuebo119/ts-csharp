# r111 优化报告：表达式/上下文同步快路与对象字面量属性符号/链接紧凑化

> 分支 `perf/r95-extreme`（HEAD `79f9526`，r108/r109/r110/r111 改动在工作树未提交）；最终二进制 `built/r111-final/tsgo-cs.exe` sha256 `8b2d632e2aad7b81c0b76acc2546ac3b9483a108930556fa655ca3bde5fed013`（29,469,184 B）；对照 `built/r110-final/tsgo-cs.exe` sha256 `d3bee85225…`；tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` sha256 `ae435e6fba…`（`3779050` 本地 PGO 重建）。
> 测量协议：`docs/csharp-perf-method.md`；原始汇总与数据在 `built/perf-r111/`；图表在 `docs/charts/r111/index.html`。上一轮报告：`docs/csharp-perf-report-r110-optimization.md`。

## 1. 结论

1. **确定性分配继续明显下降（强证据）**：`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes` 3 夹具 3 轮交替中位：
   - medium：r93 69,832,456 → r110 36,313,744 → **r111 35,150,160 B**，对 r110 **−3.20%**、对 r93 **−49.67%**、对 r109 −5.66%；
   - huge-file：r93 339,283,968 → r110 142,639,112 → **r111 132,070,352 B**，对 r110 **−7.41%**、对 r93 **−61.07%**、对 r109 −21.30%；
   - declarations：r93 56,349,744 → r110 33,548,536 → **r111 32,400,368 B**，对 r110 **−3.42%**、对 r93 **−42.50%**、对 r109 −6.10%。
2. **逐轮曲线**（`built/perf-r111/curve-alloc-r111.json`，MB，r110→A→B→C→E→G→I→J→final）：medium 36.309→36.334→35.599→35.612→35.361→35.111→35.156→35.143→35.166；huge 142.617→142.613→139.513→137.428→136.124→134.945→132.034→132.073→132.068；declarations 33.547→33.562→32.850→32.863→32.619→32.351→32.370→32.391→32.389。最大三步为 B（属性名解析去掉逐名缓存/字面量类型创建）、I（对象字面量临时属性符号直接携带链接）、C/E（表达式上下文与对象元素上下文同步快路）。
3. **r111-final 对 r110-final（15 对配对，`--server-gc`，控制组 p95 21.61%）**：21 项 geomean **1.0004（+0.04%）**，耗时在噪声下基本持平；同批 RSS 配对几何平均 **0.9889**：huge-file **150.7→140.7 MiB（−6.6%）**、medium 56.5→55.1、declarations 54.2→53.0、medium-checkers-1 53.9→52.9、medium-checkers-8 56.5→55.1、project-references-package 24.6→24.6；tiny-files 50.3→50.4。大收益在分配、对象字面量探针与 RSS，耗时尚未稳定转化为端到端下降（控制组噪声 >10% 未过 G0）。
4. **r111-final 对 tsrs PGO（15 对，`--server-gc`）**：控制组 p95 **29.60%**，驱动记录全部 workload 的 pair 受输入/外部负载污染，两端绝对耗时均明显偏高（huge 469.58 vs 325.26 ms，r110 批为 327.12 vs 210.70 ms），因此只能作方向参考：21 项 geomean **1.2710**（本仓 ÷ tsrs，r110 1.3031、r109 1.2973），分组 启动 1.2590 / medium 1.3298 / tiny 1.0881 / PR 1.2884 / 其它 1.3336；huge-file **1.444 [1.374, 1.497]**、medium-checkers-1 1.433、tiny-files-noemit 0.910（CI 跨 1）。RSS 对 tsrs 几何 **1.797×**（r110 1.811×；huge 140.7 vs 81.3、medium 55.1 vs 28.4）。
5. **门禁全过**：`dotnet build TypeScript.slnx -c Release` 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r111-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r111-final-inc)`；safety **96/96 pass**（含 tracing-safety 断言下限 10974）；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
6. **未过 G0**：安静窗口重测未取得（r111 vs r110 控制组 p95 21.61%，r111 vs tsrs 29.60% 且全部 pair contaminated；外部 CPU 主要来自 ZCode 多进程、magpie、TGitCache、msedge 等）。耗时比值只作方向；分配、RSS、逐字节产物与安全套件为强证据。

## 2. 优化轮 A～J（逐轮改动、收益与原因）

| 轮次 | 改动 | 确定性分配结果（relative r110-final） | 为什么起作用 / 没起作用 |
|---|---|---|---|
| **A** | `ExpressionTypes.CheckAsync` 拆同步包装 + `WorkerAsync` 原始字面量/void 同步返回；`WorkerSlowAsync` 承担复合表达式；`Checker.Expression.FinishExpressionAsync`、`GenericExpressions.FinishAsync` 同步包装（无 inferential 标志直接返回） | medium 36.334（+0.07%）、huge 142.613（0.00%）、declarations 33.562（+0.04%）：**中性** | 这些调用原本多数同步完成，AOT Release 无异步状态机堆分配；只省同步跳转，declarations check 57→54ms、medium 55→54ms 为方向性小收益；保留作为 B～J 的基础。 |
| **B** | `ObjectLiterals.GrammarCoreAsync` 简单属性名（Identifier/StringLiteral/NoSubstitutionTemplate/Numeric/BigInt/PrivateIdentifier）直接映射，不再逐名调用 `LiteralNameTypeAsync` 或写入 `Dictionary<SyntaxNode,Utf8String?>` `effectiveNames`；computed/其它仍使用原缓存；追踪开启（`context.TraceRecorder != null`）保留原路径 | medium **−2.02%**（−0.735 MB）、huge **−2.17%**（−3.10 MB）、declarations **−2.12%**（−0.712 MB） | huge 16384 个字面量 ×2 属性名导致 32768 个 `effectiveNames` 字典条目（含多轮扩容旧数组）与 32768 次 `LiteralNameTypeAsync`；直接取 `IdentifierNode.Text` 等值即可得到相同 `Utf8String`。追踪分支保留旧的类型物化，修复 tracing-safety 断言从 10971 回到 ≥10974。 |
| **C** | `ExpressionContexts.ApparentAsync`/`InstantiateAsync` 拆分同步完成包装：上下文 `IsCompletedSuccessfully` 直接走 `ApparentResultAsync` 纯对象快路，`InstantiateAsync` 在非 instantiable 或 `InferenceFor` 为空时同步返回；慢路径保留原 async 方法 | huge **−1.49%**（−2.085 MB）；medium/declarations **中性**（+0.01 MB 内） | huge 的上下文是规范化匿名 `{ count; text }` 对象类型，命中“纯对象即 apparent”路径，删掉每次属性初值的异步组合层；medium 的上下文是 `ItemN` interface（TypeReference），仍走 `MapAsync`/视图慢路，因此对 medium 中性。 |
| **D** | `Checker.Member.BindableNameAsync` 改同步包装（非 computed 名直接 true） | 中性（未单独发布） | 原方法已经同步短路；说明“减少 async 关键字”本身不是万能药，必须区分真正进入慢路/分配点的路径。 |
| **E** | `Checker.Context.ObjectElementContextAsync` 改同步包装 + `ObjectElementContextCoreAsync`/`WithApparentAsync` 拆分：普通命名属性直接取 `program.Symbols.Declaration(node)` 与 `ContextualProperties.GetAsync`，computed/索引走异步慢路 | huge **−0.96%**（−1.310 MB）、medium −0.70%、declarations −0.74% | 每个对象属性调用一次；消除外层异步 pending/状态机与重复的 Core 调度。huge 探针 `ctxElement` own 2,884,184→`1,573,464 B`（每属性 88→48 B），medium `ctxElement` own 786 KB 仍存在（待继续同步/定位）。 |
| **F** | 试验：按 `BoundSourceFile.SymbolCount` 预分配 `CheckerLinks.Values` 的 `RefMap` | **回退**：huge 总分配持平（−0.01%），medium/declarations **+1.5%/+1.6%** | 全程序符号数大于实际 ValueLinks 数导致表整体过配；且 emit/检查会创建多个 checker 实例，每实例都预分配；总分配没有净收益而中等夹具明显退化，故回退（保留教训：链接表扩容垃圾要用真实链接数而非符号数估算）。 |
| **G** | `ValueSymbolLinks` 瘦身：仅保留常用 `ResolvedType`/`Target`/`NameType` 三引用（72→48 B）；`WriteType`/`Mapper`/`ContainingType`/`FunctionOrConstructorChecked` 延迟到私有 `ValueSymbolLinksExtra` 对象 | huge **−0.87%**（−1.179 MB）、medium −0.71%、declarations −0.83%；`managed` 低峰同步 −1.7% | 32768 个对象属性链接及大量变量链接不使用写类型/mapper/容器字段；懒字段只有在真正写入非空值时才分配额外对象。 |
| **H** | 试验：在 `Symbol` 基类加 `object? CheckerValueLinks` 字段并让检查器私有对象链接绕过表 | **回退**：huge −1.6% 但 medium/declarations **+0.6%** | 字段加宽所有 Symbol（huge 85k/medium 20k），中等夹具属性符号少，基类字段成本超过表项节省；改为 I 的子类方案。 |
| **I** | `TransientPropertySymbol : Symbol`（`Symbol` 取消 `sealed`，内部子类仅检查器创建）承载 `OwnedLinks`；`ObjectLiterals` 属性符号用该子类，`SymbolValueLinks.GetOwned/TryGet/Remove/Has` 优先读写实例字段，未标记的传统符号仍走 `RefMap` | huge **−2.16%**（−2.911 MB），`objectPropertyBook` own **8.71→4.98 MB**；medium/declarations 轻微 +0.1%（+0.02～0.05 MB） | 对象字面量属性符号是检查器私有、每 checker 各建一份：把 32768 个 `ValueSymbolLinks` 从共享 RefMap（含扩容旧表 3.99 MB）移出；huge 收益大，medium 仅 4608 个属性，子类 8 B 字段成本略高于表项节省；总体按 huge/几何平均保留。 |
| **J** | `ExpressionContexts.GetAsync` 同步快速扫描上下文栈/`InWithStatement`/`Parenthesized`/`NonNull`/`PropertyAssignment`，未命中回退 `GetSlowAsync`；`DeclarationAsync` 类型注解快速返回 `TypeFromNodeNullableAsync`；`EnterCachedAsync` 同步 push 包装 | 分配**中性**（huge 132.034→132.073 MB）；check 相位 huge 184→181 ms、total 436→426 ms（方向） | Release/AOT 下原方法同步完成无堆状态机，主要是控制流简化；保留并过全部门禁。 |
| **final** | 使用 J + tracing 保留分支再次发布 `built/r111-final`（sha `8b2d632e…`，29,469,184 B），重跑全部门禁与最终测量 | 分配与 J 一致 | 确认最终二进制与逐轮结果一致。 |

## 3. 机制归因（为什么这几步有效）

- **真实分配点集中在“每字面量/每属性”的小缓存与链接结构**，而非异步语法本身：
  - `effectiveNames`：`Dictionary<SyntaxNode, Utf8String?>` 的条目 40 B/条 + 多轮扩容旧数组，huge 32768 条约 3 MB；
  - `ValueSymbolLinks`：huge/medium 每属性 72 B（瘦身后 48 B）+ `RefMap` 条目与扩容旧表；
  - `ObjectLiterals` 属性符号：`Symbol` 96 B + 链接 72→48 B，huge 32768 个；I 把链接从表迁到检查器私有子类后，`objectPropertyBook` 探针精确降到 `152 B×32768 = 4,980,736 B`；
  - `TransientPropertySymbol` 额外 8 B 对所有对象字面量属性不可避免，但只作用于检查器创建的临时属性，不拖累全仓 Symbol。
- **为什么 A/D/J 这类纯 async 包装重写没带来分配收益**：NativeAOT Release 对同步完成的方法不产生堆状态机；这些改动只在 CPU 分支/帧调度上有小收益，不能把“同步化”当成无差别收益。
- **为什么 C/E 有收益而 A 没有**：C/E 删掉的是高频嵌套的 `ApparentAsync`/`InstantiateAsync`/`ObjectElementContextAsync` 组合层，并且在 huge 上命中纯对象/命名属性的同步快路；A 的原路径本来就一路同步返回，没有组合层开销。
- **为什么 F 的回退是重要数据**：基于上界（SymbolCount）预分配不是有效上界——实际 ValueLinks 只是符号子集且多 checker 各自持表；下次若再做表压缩，应按实际链接数或对象字面量批量预判，不可用全符号数。

## 4. 确定性分配与曲线

### 4.1 正式分配（`--checkers 1`，3 次交替中位）

| 夹具 | r93 基线 | r109-final | r110-final | r111-final | 对 r110 | 对 r93 |
|---|---:|---:|---:|---:|---:|---:|
| medium | 69,832,456 | 37,260,800 | 36,313,744 | **35,150,160** | **−3.20%** | **−49.67%** |
| huge-file | 339,283,968 | 167,805,344 | 142,639,112 | **132,070,352** | **−7.41%** | **−61.07%** |
| declarations | 56,349,744 | 34,506,872 | 33,548,536 | **32,400,368** | **−3.42%** | **−42.50%** |

原始：`built/perf-r111/alloc-r111.json`。

### 4.2 逐轮曲线（MB，相对 r110-final 归一化见 `docs/charts/r111/optimization-curve.svg`）

| 轮次 | medium | huge-file | declarations | 相对上一轮（medium / huge / decl） |
|---|---:|---:|---:|---|
| r110-final | 36.309 | 142.617 | 33.547 | — |
| A | 36.334 | 142.613 | 33.562 | +0.07% / −0.00% / +0.04% |
| B | 35.599 | 139.513 | 32.850 | −2.02% / −2.17% / −2.12% |
| C | 35.612 | 137.428 | 32.863 | +0.04% / −1.49% / +0.04% |
| E | 35.361 | 136.124 | 32.619 | −0.70% / −0.95% / −0.74% |
| G | 35.111 | 134.945 | 32.351 | −0.71% / −0.87% / −0.82% |
| I | 35.156 | 132.034 | 32.370 | +0.13% / −2.16% / +0.06% |
| J | 35.143 | 132.073 | 32.391 | −0.04% / +0.03% / +0.07% |
| **final** | **35.166** | **132.068** | **32.389** | +0.07% / −0.00% / −0.01% |

原始：`built/perf-r111/curve-alloc-r111.json`（2 轮交替取小；最终正式值为 3 轮中位，见 §4.1）。

### 4.3 结构指标（huge-file，`--checkers 1 --extendedDiagnostics`）

- `objectLiteral` 探针 own：7.55 MB（r110）→ **3.95 MB**（B 去掉逐名 `effectiveNames` 后），`objectPropertyBook` own：9.50 MB（r110）→ **4.98 MB**（G 瘦身 + I 属性私有链接，按 `152 B×32768` 精确匹配）；
- `ctxElement` own：3.93 MB（r110）→ **1.57 MB**（E 同步快路）；
- `Symbols` 84,999、`Types` 49,297 与 r110 同量级（r110-A 规范类型复用成果保持）；`CLR managed bytes` 低峰 73.0 MB → **69.1 MB**（J/I 批探针/phase 读数）。

## 5. 配对结果（`--server-gc`，15 对交替）

### 5.1 r111-final 对 r110-final（控制组 p95 21.61%）

原始：`built/perf-r111/AB-final-vs-r110-final/summary.json`。比值 = r111 ÷ r110（<1 本仓更快）。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **1.0004（+0.04%）** |
| 分组 geomean | 启动 1.0091 / medium 1.0037 / tiny 0.9946 / PR 1.0106 / 其它 0.9549 |
| huge-file | **0.951 [0.893, 1.014]**（RSS 150.7→140.7 MiB） |
| medium | 1.001（56.5→55.1 MiB） |
| declarations | 1.023（54.2→53.0 MiB） |
| 峰值 RSS 配对几何 | **0.9889** |
| 控制组 p95 相对配对差 | **21.61%**（未过 G0 ≤10%） |

说明：外部 CPU 活动明显（ZCode 多进程、dotnet、TGitCache、msedge、QQPCTray），驱动记录多个 input-contaminated pair；耗时变化落在噪声内，但 RSS 与确定性分配一致下降。

### 5.2 r111-final 对 tsrs PGO（控制组 p95 29.60%，全部 pair 受污染，仅参考）

原始：`built/perf-r111/AB-final-vs-tsrs-pgo/summary.json`。比值 = 本仓 ÷ tsrs（<1 本仓更快）。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **1.2710**（r110 批 1.3031，r109 批 1.2973） |
| 分组 geomean | 启动 1.2590 / medium 1.3298 / tiny 1.0881 / PR 1.2884 / 其它 1.3336 |
| huge-file | **1.444 [1.374, 1.497]**（本仓 469.58 vs tsrs 325.26 ms；RSS 140.7 vs 81.3 MiB = 1.731×） |
| medium-checkers-1 | 1.433（RSS 1.96×） |
| medium | 1.219（55.1 vs 28.4 MiB） |
| declarations | 1.267（52.8 vs 26.5 MiB） |
| tiny-files-noemit | 0.910（CI [0.816, 1.081] 跨 1） |
| RSS 对 tsrs 几何 | **1.797×**（r110 1.811×） |
| 控制组 p95 相对配对差 | **29.60%**（未过 G0 ≤10%；外部 CPU 与输入污染） |

**读数注意**：本批两端绝对耗时比 r110 批整体高约 1.4～1.5 倍（外部负载），且 22 项均出现 input-contaminated pair；geomean 从 1.3031 降至 1.2710 仅作方向参考，不能当作 G0 达标的证据。强证据仍是 §4 的确定性分配、结构探针、同批 RSS 与逐字节门禁。

## 6. 限制与下一步

1. **G0 安静窗口仍未满足**：r110-final 对 r109-final 的安静窗口重测在本轮未取得（r111 测量窗口控制组 p95 21.61%/29.60%，外部进程大量占用 CPU）。建议机器空闲后复测 r111-final 对 r110-final 与 tsrs PGO。
2. **剩余分配热点**（huge，探针 own）：`objectCheckExpr` ~5.0 MB（主要是 16,384 个不同数值字面量的 base+fresh `LiteralType` 与数字缓存）、`objectType` ~3.4 MB（每字面量 `ObjectType` + `Properties` 数组）、`mutableWiden` 2.10 MB、`ctxElement` 1.57 MB、`objectProperty` 1.57 MB、`relationRelated` 3.6 MB；medium：`objectCheckExpr` 1.10 MB、`mutableContextual` 0.96 MB、`ctxProperties` 0.91 MB、`symbolTypesGet` 0.82 MB、`ctxElement` 0.79 MB、`objectPropertyBook` 0.70 MB、`mutableWiden` 0.59 MB。
3. **下一步候选**：medium `ctxElement`/`ctxProperties` 仍逐接口属性 170～197 B（`Contexts.GetAsync`/`ContextualProperties` 快路在 interface/TypeReference 上下文上未完全命中）；`LiteralType` 数值字面量 16,384 个 base+fresh 双对象与 `Dictionary<double, LiteralType>` 扩容（可评估 fresh 延迟/紧凑表示，但触及类型身份需单独原型与门禁）；Parser/Binder 迭代与 `ObjectType` 紧凑布局（`Target`/`Mapper`/`Instantiations` 懒字段）；`relRecurse`/`recStamp` 关系键分配。

## 7. 门禁与验证

| 门禁 | 结果 |
|---|---|
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r111-final） | `BYTECHECK-OK (r93-base-all-rebuild == r111-final-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r111-final-inc)` |
| safety 套件 | **96/96 pass**（含 `--tracing-safety` 10974 断言下限；`content-mappers` exit 0；`SUITE-OK`） |
| 架构检查 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 最终二进制 | `built/r111-final/tsgo-cs.exe` sha256 `8b2d632e2aad7b81c0b76acc2546ac3b9483a108930556fa655ca3bde5fed013`，29,469,184 B |

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r111-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r111-final-all --binary built/r111-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r111-final-inc --binary built/r111-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/r111-alloc.mjs
node .ai/scratch/r111-curve.mjs
node .ai/scratch/r111-pkg.mjs r111-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r110/manifest-r110-final.json \
  --manifest built/perf-r111/manifest-r111-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r111/AB-final-vs-r110-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r111-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r111/AB-final-vs-tsrs-pgo
node .ai/scratch/r111-charts.mjs
```

## 9. 图表

- [index.html](charts/r111/index.html)
- [optimization-curve.svg](charts/r111/optimization-curve.svg)：r110→final 逐轮确定性分配
- [alloc-vs-r93.svg](charts/r111/alloc-vs-r93.svg)：r93/r109/r110/r111 确定性分配
- [ratio-vs-tsrs.svg](charts/r111/ratio-vs-tsrs.svg)：r111 对 tsrs 比值（控制组 p95 29.60%，仅参考）
- [duration-vs-tsrs.svg](charts/r111/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r111/geomean-history.svg)
- [vs-r110.svg](charts/r111/vs-r110.svg)：r111 对 r110 比值与 95% CI
- [rss-vs-tsrs.svg](charts/r111/rss-vs-tsrs.svg)
