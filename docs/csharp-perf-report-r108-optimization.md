# r108 极致优化轮：从热点到分配削减

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-18 ｜ 轮次: r108 ｜ 主题: extreme-optimization
> 分支 `perf/r95-extreme`（HEAD `79f9526`，r108 改动在工作树未提交）；本仓最终二进制 `built/r108-final/tsgo-cs.exe` sha256 `01851cfecd09…`；r107 基线 `built/r107-final/tsgo-cs.exe` sha256 `9913441c79…`；tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` sha256 `ae435e6fba…`（`3779050` 本地 PGO 重建，与 r107 同一二进制）。
> 测量协议：`docs/csharp-perf-method.md`；原始汇总与数据在 `built/perf-r108/`；图表在 `docs/charts/r108/index.html`。

## 1. 结论

1. **目标与结果**：r108 在不改变对外语义与产物的前提下，沿「诊断 → 分轮优化 → 逐轮门禁 → 最终复测」推进 A 至 J 共 10 轮（J 实测中性已回退）。
   - **确定性分配（强证据，`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes`，3 次交替中位）**：相对 r107-final，medium **46,976,040 → 40,595,568 B（−13.58%）**、huge-file **251,877,080 → 192,272,032 B（−23.66%）**、declarations **41,180,408 → 37,015,712 B（−10.11%）**；相对 r93 起点 **−41.86% / −43.33% / −34.28%**。逐轮曲线见 §4 与 `charts/r108/optimization-curve.svg`。
   - **r108-final 对 r107-final（15 对配对，同批）**：21 项 geomean **0.9604（−3.96%）**；显著项：huge-file **0.845 [0.835, 0.874]**、medium-checkers-1 **0.766 [0.738, 0.781]**、medium-checkers-2 **0.878 [0.866, 0.885]**、project-references 族 **0.935～0.957**（其中 5 项 CI 排除 1，noop 的 CI 上界 1.018）；medium 0.992 [0.976, 1.016]、tiny-files 1.013 [0.968, 1.029] 等 CI 含 1。峰值 RSS 配对几何平均 **0.9527**（huge-file 254.1→197.2 MiB、medium 67.0→60.5 MiB、ck1 64.0→58.0 MiB）。控制组 p95 28.46%（未过 G0）。
   - **r108-final 对 tsrs PGO（21+1 负载，两批各 15 对，`--server-gc`）**：21 项 geomean **1.3082 / 1.3106**（两批几何平均 1.309；较 r93 锚点 1.4189 低约 7.6%～7.8%）。分组（批1/批2）：启动 **1.2438 / 1.2474**、medium 族 **1.3535 / 1.3479**、tiny-files 族 **1.1098 / 1.1267**、project-references **1.3178 / 1.3164**。tiny-files-noemit 0.983 / 0.996（CI 含 1，基本平手）；最大差距项仍是 huge-file 1.786 / 1.826 与 medium-checkers-1 1.561 / 1.592。控制组 p95 **38.10% / 30.04%** 未达 G0（≤10%），且本批 tsrs huge-file 绝对耗时（229 ms）高于 r107 两批（202 ms），跨批绝对值有机器状态漂移，**对 tsrs 的比值只作方向性结论，改善幅度以上一行的同批配对与确定性分配为准**。
2. **内存形态**：本次同时对分配与峰值 RSS 削减。对 tsrs 的峰值 RSS 几何平均为 **1.89 倍**（batch1：medium 60.5 vs 28.4 MiB、huge-file 197.2 vs 81.1 MiB、tiny-files 50.7 vs 37.0 MiB、declarations 57.4 vs 26.5 MiB），仍偏高，主因是 NativeAOT/GC 堆形态与保留容量，不是逻辑对象数量。
3. **门禁全过**：
   - `dotnet build TypeScript.slnx -c Release`：0 警告 0 错误。
   - 15 夹具逐字节：`BYTECHECK-OK (r93-base-all-rebuild == r108-final-all)`。
   - 增量门禁：`INCREMENTAL-OK (r93-base-inc-rebuild == r108-final-inc)`。
   - safety 套件：**95/96 pass**，失败项为已知基线 `--npm-process-safety`（脚本记载为环境不稳定类，重试可过），content-mappers exit 0，`SUITE-OK (failures within documented baseline)`。
   - 架构门禁：`ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
4. **优化曲线**：确定性分配从 r107 到 r108-final 单调下降（除 B/C/D/E/F 的噪声级波动与 E 流水线的 +0.3%～+0.5% 分配代价），三夹具分别累计 **−13.6% / −23.7% / −10.1%**；对 tsrs PGO 的 21 项 geomean 历史趋势为 r92 1.4550 → r93 1.4189 → r105/r106 1.3676 → r107 1.3730/1.3647 → r108 1.3082/1.3106。图见 §7。

## 2. 诊断基线（与 tsrs 的差距来源）

诊断用两个口径交叉验证：

- **相位与分配对比**（`built/perf-r108/r108-phase` 与自建 `r108-phase.mjs`，`--checkers 1 --extendedDiagnostics`，只作同口径相对参考）：medium 上本仓 check 约 52 ms vs tsrs 6 ms、emit 约 87 vs 29 ms（其中 print 74 vs 8 ms）、Program/Parse/Bind 约 14/14/6 vs 7/11；huge-file 上 check 约 259 vs 30 ms、Program 约 98 vs 27 ms、emit 约 144 vs 110 ms。config 固定项 5～7 vs 1～2 ms。
- **托管采样**（`dotnet-trace` 在 Release managed dll 上采 medium/huge 4 倍放大副本，`r108-analyze.mjs` 聚合，AOT 无法直接采样）：打印器 `BeginNode`/`DrainPending`、表达式上下文、`GenerateNames`、注释探测、`BindingVisibleAsync`、`DeclarationTransformer` 的 `MemberwiseClone`（后续 G 轮前占 huge 采样约 13%）、`Binder` 遍历、`Parser` 与类型系统对象字面量/关系计算是主要成本。
- **结构结论**：与 tsrs 的差距不是单一热点，而是四层叠加：① print/transform 的重复遍历与克隆；② check 的声明/类型注解/属性元数据查询走完整异步分层；③ parse/bind 与 Program 固定成本；④ NativeAOT/GC 的保留堆与 RSS。r108 针对前两层与内存分配试点，每轮用确定性分配与相位口径选下一轮方向。

## 3. 逐轮优化：改了什么、收益多少、为什么有效或无效

> 每轮改动均先编译 0/0 再测；A 至 J 的二进制完整保留在 `built/r108-a`～`built/r108-j`，确定性分配由 `r108-curve.mjs` 在同一夹具副本上重测（见 §4）。端到端耗时/相位数字为对应轮次的内部诊断口径，仅作方向性。

| 轮次 | 优化内容 | 实测收益（相对上一轮） | 为什么有效 |
| --- | --- | --- | --- |
| **A** | **打印器/转换/绑定首热点**：`SyntaxPrinter.Names.GenerateName(s)` 在 `GeneratedNameCount == 0` 时直接返回；`BeginNode` 注释探测改为仅当源文件有注释或 `CommentCount != 0` 才进入；`DeclarationTransformer.BindingVisibleAsync` 非 pattern 直接单声明检查，pattern 改用 `ArrayPool` 显式栈；`SourceFeatures.Scan` 用池化数组栈，`IsCheckerFree` 与 `TransformAsync` 共享一次扫描消除双扫；`EmitContext.TryData` 在 `nodeDataCount == 0` 时跳过字典查询。 | 分配 medium **−9.15%**、huge **−11.20%**、declarations **−5.66%**；huge print −42%、emit(ck1) −15%、medium emit(ck1) −8%。 | 打印和转换按语法节点逐次调用，此前绝大多数节点没有生成名/注释/附加数据，却仍执行完整函数体、遍历与字典查询；短路把「每个节点固定税」降为一次整数比较。共享 SourceFeatures 把每文件两次整树扫描减为一次。 |
| **B** | **启动与 config 固定成本**：`ConfigParser` 根层无 `extends` 时跳过 `RealPath`（子层仍规范化防循环，解析出 parents 后才对根做 RealPath）；`FileMatcher.ReadDirectory` 入口 `DirectoryExists` 短路，文件/目录循环改显式 for 去掉每文件 LINQ 闭包；`PhysicalFileSystem.GetAccessibleEntries` 单次读取 `info.Attributes` 并复用 `Utf8String name`。 | config 相位 5→3 / 6→4 / 7→4 ms；分配变化 +0.04% / −0.01% / +0.01%（噪声内）。 | 根 config 的 RealPath 与目录扫描是每个进程必经固定成本，尤其影响 small/empty/version 等短进程；跳过没有循环风险收益的根规范化、去掉每文件委托分配直接减少启动路径。绝对量只有数 ms，因此对 geomean 贡献小但无副作用。 |
| **C** | **打印器主路径与取消检查分摊**：`OriginalText` 前导 ASCII 空白（空格、制表、CR、LF、VT、FF）用内联循环跳过，遇到 `/` 或非 ASCII 才回退 `SkipTrivia`；`TypeNeedsParentheses` 按父节点 Kind 早期返回；`EmitContext.TryData` 零附加数据短路；`PartStack` 记录 `highWater`，`Clear()` 按高水位清理且 `DrainPending` 去掉逐 part 置零；取消令牌按每 128 次写分块检查。 | medium print −2.5%、huge print −6%；分配 medium **−0.74%**、huge **−0.47%**（declarations 持平）。 | 打印每个 token 都要求前导空白与括号判定，纯 ASCII 路径占绝大多数，内联循环避免通用 trivia 扫描的调用与分支；高节点数下字典查询、逐 part 清零和每 part 取消检查都是固定税。 |
| **D** | **Check 首批**：`CheckedFunctionTypeWorkerAsync` 对 `KeywordTypeNode`/`TokenNode` 直接走 `Nodes.FromNodeAsync`；`DuplicateProperties` 字典改为首次需要时分配；`ObjectLiterals` 语法错误标志改为 `bool?` 惰性计算，`LiteralShapeProbe.Observe` 前加 `Enabled` 判断；`ExpressionContexts.ApparentAsync` 普通对象快路；`Checker.Function` 增加简单 Keyword `TypeLiteral` 快路；取消检查分摊。 | huge check **−5.2%**；分配 huge **−2.00%**、medium −0.28%、decl −0.32%。 | 类型注解中 keyword 与简单对象类型占多数，它们无需完整符号/关系解析即可复用节点；惰性字典与惰性源文件诊断把「每个声明都付」的检查成本推迟到真正重复或出错时。 |
| **E / F** | **Emit 打印/写入流水线（E 尝试，F 加门控）**：新增 `Emission/EmitDeferred.cs` 的 `EmitPrintScheduler`（`SemaphoreSlim` 限流 + 任务链）与 `DeferredEmitResult`；`CompilerProgram.Emit` 与 `EmitMaps` 拆出 `PrintJobAsync`/`WriteDeferredJobAsync`，检查与转换完成后把打印/写出/诊断收集交给后台按顺序任务；F 加 `workers <= 2` 门控（env `TSHARP_EMIT_PIPELINE_MAX_WORKERS` 默认 2、`TSHARP_EMIT_PIPELINE_WORKERS` 默认 `Clamp(ProcessorCount/4, 2, 8)`，禁用开关 `TSHARP_EMIT_PIPELINE=0`）。 | E 初版在 8 属主下 tiny-files **+5.0% [1.015, 1.094]**、RSS +2.1 MiB（回归）；F 门控后 ck1 **0.813 [0.790, 0.877]**、ck2 **0.907 [0.851, 0.939]**、tiny-files 0.997 中性；分配 E/F 相对 D 为 **+0.47% / +0.36%**（medium/declarations，任务对象开销）。 | 低并发（ck1/ck2、单文件）时 check 与 print/write 原本严格串行，重叠直接缩短关键路径；高并发时 checker 已占满 CPU，重叠没有空闲核反而增加调度与分配，所以只对 `workers <= 2` 启用，避免 tiny-files 回归。这是典型的「用 0.5% 分配换 19% 串行时间」权衡。 |
| **G** | **转换深度与克隆削减**：`DeclarationTransformer.PropertyAsync` 先计算 modifiers/type/initializer，若结果与节点字段引用相同且无 Reparsed/ExclamationToken 则直接返回原节点（跳过 Clone）；`TypeEraser.VisitWorkerAsync` 在擦除 switch 后对 `ChildCount == 0` 叶节点直接返回；`TypeProperties.PropertyAsync` 对 `InterfaceType` 也走成员快路（原仍排除 TypeReference）。 | huge emit **−10.6%**、transform **−9.1%**；分配 huge **−5.18%**、decl **−1.82%**、medium **−1.68%**；managed bytes 101→92 MB。 | `MemberwiseClone` 此前占 huge 托管采样约 13%，大量属性签名在声明转换后字段完全未变却被复制；引用相等早退把克隆降为真正需要改写的少数节点，直接减少分配与后续 GC 拷贝。叶节点提前返回避免为无子节点创建访问帧。 |
| **H** | **Check 与打印第二批**：`ContextualDeprecationsAsync` 开头用 `ContextualTypeCannotHaveDeprecatedMembers` 判断（ObjectType 且非联合/交叉/映射，声明全为 TypeLiteral/ObjectLiteral/无 Heritage 的 Interface/Class，且所有成员无 `PossiblyContainsDeprecatedTag`）直接返回；`LateMembers.TableAsync` 增加 `HasLateMember` 扫描，无 late 成员时直接返回 `symbol.Exports`/`Members`；`EmitModuleKind` 按 `SourceFileNode` 缓存；`CheckDeclarationName` 先看名字首字节，仅 `r/e/O/P/W/R` 开头的名字进入后续检查；`SyntaxPrinter.PushList` 单元素快路；`PushModifiers` 在 fastCode 下 token 直接 `PushText`。 | huge check **−5.9%**、medium check **−4.3%**；分配 medium **−2.72%**、huge **−4.82%**、decl **−2.94%**。 | deprecated 与 late member 表是为名字查找服务的通用结构，但绝大多数上下文类型与符号不含相关成员，构造表/合并导出前先做轻量扫描即可免去整表工作；首字节过滤把绝大多数常见名字（call/const/let/function/var 等）挡在昂贵的声明名检查外；单元素列表与 token 修饰符在语法树中占比高，省掉列表包装与节点帧。 |
| **I** | **Check 第三批**：`FunctionDeclarations.VariableAsync` 对注入注解仅在非 KeywordType 时调用 `CheckedFunctionTypeAsync`；简单 Keyword `PropertySignature` 早退；`VariableAliasAsync` 仅当 `SymbolFlags.Alias` 置位时调用；简单 Keyword `TypeLiteral` 整体快路；`CheckDeclarationFlags` 对单声明且 `ValueDeclaration == node` 直接返回。 | huge check **−6.3%**；分配 huge **−2.36%**、medium **−0.08%**、decl **−0.05%**。 | 真实工程中绝大多数变量注记和对象类型都是简单 keyword 类型、单声明符号，完整符号解析与标志推断的结果可直接按语法节点构造规则得出；跳过重复检查减少大量 `await` 帧与符号表写入。 |
| **J（中性，已回退）** | **ContextualProperties 快路尝试**：`GetAsync` 对非 Union 直接调用 `ConstituentAsync`，避免经 `MapAsync` 包装。 | 分配 medium +0.01% / huge −0.01% / decl +0.01%，check 相位在噪声内；无净收益。 | 该处虽有闭包/异步状态机理论开销，但已被上游缓存与常见类型判断吸收，真正成本在 `PropertyAsync` 深层成员解析、`values.GetAsync` 与 `relations`，不在这层分支；按纪律回退，不保留无效复杂度。 |
| **final** | 回退 J 后重建 `built/r108-final`（sha `01851cfe…`，29,375,488 B），重跑门禁与最终测量。 | 与 I 相同代码，分配曲线 final 与 I 差 ≤0.02%；final 对 r107 配对 geomean **0.9604**。 | 最终二进制与 I 行为一致；重跑 15 夹具/增量/safety/架构确认回退无副作用。 |

### 为什么一些方向的收益大、一些方向没起作用

- **收益大的共性**：都砍在「按语法节点或按声明都要付的固定成本」上（A 的 print/transform、G 的克隆、H/I 的声明检查）。这些路径调用次数与节点数成正比，短路一次就线性省一次；确定性分配直接验证了节省量。
- **C/D 收益中等的共性**：属于同一路径上的次级税（字典查询、清零、取消检查、惰性源诊断），去掉后要等高频路径累积才体现，单轮百分比小但叠加稳定。
- **B 收益小**：绝对时间只有几 ms，主要为 short 负载降固定税；不改变分配形态。
- **E/F 的双面性**：串行关键路径显著缩短，但分配任务对象带来约 0.4% 分配成本；先测出 8 属主下 tiny-files 回归，后加 `workers <= 2` 门控才留下净收益。说明该优化是并行度相关的权衡，而不是无条件的「更少工作」。
- **J 无效**：优化层级不对，真正的对象查询成本在更深层，故不留代码。
- **跨批对的说明**：本机控制组 p95 长期 20%～44%，大于 G0 的 10% 门槛，导致对 tsrs 的绝对耗时和比值有批次漂移（本轮 tsrs huge-file 229 ms，r107 两批为 202 ms）；因此本报告把确定性分配与同批 r107 配对（0.9604）作为收益主证据，对 tsrs 表用于展示差距方向与量级。

## 4. 优化曲线：确定性分配逐轮下降

数据源：`built/perf-r108/curve-alloc.json`（每个二进制 × 夹具 × 2 轮交替，取较小值）；累计对比 `built/perf-r108/alloc-r108.json`（3 轮交替中位）。单位 MB（10^6 B），括号内为该轮相对上一轮变化（medium / huge-file / declarations）。

| 轮次 | medium | huge-file | declarations | 相对上一轮 |
| --- | ---: | ---: | ---: | --- |
| r107-final | 47.003 | 251.896 | 41.174 | 基线 |
| A | 42.702 | 223.695 | 38.845 | −9.15% / −11.20% / −5.66% |
| B | 42.718 | 223.673 | 38.849 | +0.04% / −0.01% / +0.01% |
| C | 42.402 | 222.628 | 38.847 | −0.74% / −0.47% / 0.00% |
| D | 42.285 | 218.174 | 38.723 | −0.28% / −2.00% / −0.32% |
| E | 42.484 | 218.165 | 38.861 | +0.47% / 0.00% / +0.36% |
| F | 42.494 | 218.184 | 38.868 | +0.02% / +0.01% / +0.02% |
| G | 41.781 | 206.888 | 38.162 | −1.68% / −5.18% / −1.82% |
| H | 40.645 | 196.924 | 37.038 | −2.72% / −4.82% / −2.94% |
| I | 40.613 | 192.267 | 37.021 | −0.08% / −2.36% / −0.05% |
| J（中性） | 40.617 | 192.249 | 37.026 | +0.01% / −0.01% / +0.01% |
| **r108-final** | **40.610** | **192.280** | **37.029** | −0.02% / +0.02% / +0.01% |
| **累计（对 r107）** | **−13.60%** | **−23.67%** | **−10.07%** | |

正式分配门禁口径（`--checkers 1`，`--extendedDiagnostics`，全新夹具副本，3 次交替中位）：

| 夹具 | r93 基线 B | r107 B | r108-final B | 对 r93 | 对 r107 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,827,848 | 46,976,040 | **40,595,568** | **−41.86%** | **−13.58%** |
| huge-file | 339,275,120 | 251,877,080 | **192,272,032** | **−43.33%** | **−23.66%** |
| declarations | 56,322,848 | 41,180,408 | **37,015,712** | **−34.28%** | **−10.11%** |

## 5. 最终性能对比

### 5.1 r108-final 对 tsrs PGO（两批，各 15 对，`--server-gc`）

原始：`built/perf-r108/AB-final-vs-tsrs-pgo/summary.json`、`AB-final-vs-tsrs-pgo-2/summary.json`；控制组 p95 **38.10% / 30.04%**，未过 G0，只作方向性。比值为「本仓 ÷ tsrs」，>1 表示本仓更慢；CI 为批 1 配对 bootstrap 95%（summary 为 tsrs/本仓，已取倒数）。

| 负载 | 批1 本仓 ms | 批1 tsrs ms | 批1 本仓/tsrs [95% CI] | 批2 本仓/tsrs | 峰值 RSS 本仓/tsrs MiB |
| --- | ---: | ---: | --- | ---: | ---: |
| version | 59.40 | 49.38 | 1.203 [1.170, 1.221] | 1.178 | 12.4 / 5.2 |
| empty-project | 63.72 | 51.63 | 1.234 [1.219, 1.251] | 1.238 | 16.7 / 8.8 |
| small-first-diagnostic | 73.92 | 57.04 | 1.296 [1.244, 1.320] | 1.332 | 22.5 / 12.9 |
| medium | 115.50 | 89.32 | 1.293 [1.272, 1.317] | 1.303 | 60.5 / 28.4 |
| declarations | 95.83 | 73.82 | 1.298 [1.246, 1.325] | 1.295 | 57.4 / 26.5 |
| tiny-files | 268.78 | 233.11 | 1.153 [1.137, 1.186] | 1.182 | 50.7 / 37.0 |
| huge-file | 409.77 | 229.44 | 1.786 [1.769, 1.824] | 1.826 | 197.2 / 81.1 |
| host-paths | 74.76 | 54.27 | 1.378 [1.352, 1.422] | 1.374 | 23.7 / 13.4 |
| tiny-files-noemit | 112.17 | 114.15 | 0.983 [0.965, 1.019] | 0.996 | 40.1 / 20.2 |
| tiny-files-noemit-on-error | 285.88 | 236.98 | 1.206 [1.162, 1.252] | 1.214 | 57.5 / 37.4 |
| tiny-files-incremental-edit* | 281.09 | 256.93 | 1.094 [1.074, 1.134] | 1.105 | 54.9 / 39.0 |
| medium-checkers-1 | 141.33 | 90.57 | 1.561 [1.546, 1.585] | 1.592 | 58.0 / 26.1 |
| medium-checkers-2 | 119.59 | 83.70 | 1.429 [1.394, 1.458] | 1.405 | 58.4 / 27.5 |
| medium-checkers-4 | 115.55 | 84.44 | 1.368 [1.315, 1.398] | 1.333 | 58.9 / 28.4 |
| medium-checkers-8 | 114.55 | 89.65 | 1.278 [1.239, 1.301] | 1.256 | 60.5 / 30.3 |
| medium-256m-heap-setting | 112.86 | 88.77 | 1.271 [1.247, 1.308] | 1.281 | 60.5 / 28.4 |
| project-references-clean | 81.68 | 61.43 | 1.330 [1.300, 1.356] | 1.337 | 25.8 / 16.1 |
| project-references-noop | 66.58 | 52.01 | 1.280 [1.256, 1.292] | 1.253 | 15.4 / 6.7 |
| project-references-implementation | 76.65 | 58.83 | 1.303 [1.277, 1.326] | 1.303 | 23.7 / 15.5 |
| project-references-declaration | 79.63 | 59.13 | 1.347 [1.330, 1.360] | 1.359 | 26.6 / 16.4 |
| project-references-config | 75.97 | 58.66 | 1.295 [1.274, 1.331] | 1.293 | 23.3 / 15.3 |
| project-references-package | 82.00 | 60.53 | 1.355 [1.336, 1.381] | 1.356 | 24.5 / 15.1 |

*历史口径的 21 项 geomean 不含 `tiny-files-incremental-edit`（沿用 r92 起口径）。

| 分组 | 批1 geomean | 批2 geomean |
| --- | ---: | ---: |
| 启动 3 项 | 1.2438 | 1.2474 |
| medium 族 7 项 | 1.3535 | 1.3479 |
| tiny-files 族 3 项 | 1.1098 | 1.1267 |
| project-references 6 项 | 1.3178 | 1.3164 |
| **全部 21 项** | **1.3082** | **1.3106** |

### 5.2 r108-final 对 r107-final（15 对，`--server-gc`）

原始：`built/perf-r108/AB-final-vs-r107-final/summary.json`；控制组 p95 **28.46%**，未过 G0，但同批配对可看方向与显著项。比值为「after(r108) ÷ before(r107)」，<1 表示更快。

| 负载 | r107 ms | r108 ms | r108/r107 [95% CI] | RSS r107→r108 MiB |
| --- | ---: | ---: | --- | ---: |
| version | 55.47 | 56.86 | 1.025 [0.990, 1.041] | 12.4→12.4 |
| empty-project | 62.34 | 62.46 | 1.002 [0.984, 1.209] | 16.7→16.7 |
| small-first-diagnostic | 70.22 | 70.02 | 0.997 [0.991, 1.046] | 22.6→22.5 |
| medium | 106.99 | 106.10 | 0.992 [0.976, 1.016] | 67.0→60.5 |
| declarations | 96.18 | 95.90 | 0.997 [0.984, 1.023] | 61.8→57.4 |
| tiny-files | 259.57 | 262.99 | 1.013 [0.968, 1.029] | 52.3→50.8 |
| huge-file | 461.54 | 389.95 | **0.845 [0.835, 0.874]** | 254.1→197.2 |
| host-paths | 73.50 | 73.69 | 1.003 [0.997, 1.015] | 23.7→23.7 |
| tiny-files-noemit | 106.94 | 106.57 | 0.997 [0.958, 1.004] | 40.3→40.1 |
| tiny-files-noemit-on-error | 261.42 | 270.49 | 1.035 [0.957, 1.052] | 59.3→57.6 |
| tiny-files-incremental-edit | 284.53 | 299.32 | 1.052 [0.993, 1.074] | 56.5→55.0 |
| medium-checkers-1 | 187.28 | 143.47 | **0.766 [0.738, 0.781]** | 64.0→58.0 |
| medium-checkers-2 | 135.81 | 119.30 | **0.878 [0.866, 0.885]** | 64.4→58.5 |
| medium-checkers-4 | 121.71 | 122.61 | 1.007 [0.957, 1.057] | 65.3→58.9 |
| medium-checkers-8 | 112.02 | 111.84 | 0.998 [0.943, 1.046] | 67.0→60.5 |
| medium-256m-heap-setting | 112.43 | 111.26 | 0.990 [0.976, 1.005] | 61.9→57.0 |
| project-references-clean | 81.83 | 77.78 | **0.951 [0.932, 0.967]** | 26.0→25.8 |
| project-references-noop | 70.34 | 66.09 | 0.940 [0.925, 1.018] | 15.6→15.5 |
| project-references-implementation | 81.14 | 75.85 | **0.935 [0.926, 0.948]** | 23.9→23.7 |
| project-references-declaration | 83.43 | 79.81 | **0.957 [0.943, 0.965]** | 26.8→26.6 |
| project-references-config | 76.40 | 72.89 | **0.954 [0.941, 0.966]** | 23.4→23.3 |
| project-references-package | 86.35 | 80.79 | **0.936 [0.918, 0.961]** | 24.6→24.5 |

21 项 geomean（不含 `tiny-files-incremental-edit`）：**0.9604（−3.96%）**；启动 1.0080、medium 族 0.9428、tiny-files 族 1.0147、project-references 0.9451。峰值 RSS 配对几何平均 **0.9527**。注：version 的 CI 下界 0.990、上界 1.041 含 1，且 RSS/绝对耗时受机器负载影响；中位数改善与分配下降在 huge/ck1/ck2/pr 上一致。

## 6. 门禁与测量限制

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r108-final） | `BYTECHECK-OK (r93-base-all-rebuild == r108-final-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r108-final-inc)` |
| safety 96 flags | **95/96 pass**，失败 `--npm-process-safety`（已知环境不稳定基线），content-mappers exit 0，`SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（3 次交替中位） | 对 r107 −13.58% / −23.66% / −10.11%；对 r93 −41.86% / −43.33% / −34.28% |
| 21 项 geomean（对 tsrs PGO） | 两批 1.3082 / 1.3106（控制组 p95 38.10% / 30.04%，G0 未过） |
| 21 项 geomean（对 r107） | 0.9604（−3.96%，控制组 p95 28.46%，G0 未过） |

**限制**：

1. **G0 未过**：本机外部 CPU 噪声长期超过 10% 门槛（本轮 28%～38%），绝对耗时与对 tsrs 比值只作方向性；确定性分配（字节级）与 15 夹具逐字节为强证据。r108 对 tsrs 的两批结果（1.3082 / 1.3106）虽然互相一致，但本批 tsrs 的 huge-file 绝对耗时比 r107 两批慢约 13%，不能把 1.369→1.309 的全部差值归因于代码。
2. **对 tsrs 的剩余差距**：check 相位仍约为 tsrs 的 7～8 倍（huge-file 约 212～222 ms vs 30 ms、medium 约 45～47 ms vs 6 ms，内部诊断口径），parse+bind 与 Program 固定成本在 huge 上仍约 94～102 ms vs 27 ms，print/transform 仍剩 `MemberwiseClone` 约 13%、`BeginNode`/`DrainPending` 与 Binder 遍历等热点；RSS 仍是 tsrs 的约 1.9 倍。下一阶段需要跨模块结构改造（异步状态机/关系层批量化、节点表示与克隆策略、Parser/Binder 共享与 NativeAOT 堆形态），不是单点快路能覆盖。
3. **停止条件**：本轮从 A 到 J 已覆盖打印器、转换/克隆、check 声明/属性路径、config/文件匹配、emit 流水线与内存分配；J 中性回退；剩余候选要么受 G0 无法判定、要么属高风险的表示层/异步层重构（r90 期已关闭，且r06～r30 大量否决记录在 `.ai/perf-ledger.md`）。在无新测量窗口与用户裁决前，继续堆局部补丁的预期收益低于噪声下限，故收口于 r108-final。
4. **历史限制**：25 夹具历史脚本/夹具集仍缺失（以 15/15 全夹具 `--all` 门禁替代，不声称 25/25）；r108 改动、报告与图表均未提交/推送；tsrs PGO 为本地重建，不是上游官方发布二进制。

## 7. 图表

图表位于 `docs/charts/r108/`（SVG 矢量，总览 `docs/charts/r108/index.html`）：

- [optimization-curve.svg](charts/r108/optimization-curve.svg)：**优化曲线**，确定性分配逐轮归一化（r107=100），含每轮 Δ%
- [ratio-vs-tsrs.svg](charts/r108/ratio-vs-tsrs.svg)：22 负载本仓 ÷ tsrs PGO 比值（分组着色，1.0 / 1.15 参考线）
- [duration-vs-tsrs.svg](charts/r108/duration-vs-tsrs.svg)：22 负载绝对耗时并列
- [geomean-history.svg](charts/r108/geomean-history.svg)：r92 → r93 → r105/r106 → r107 → r108 的 21 项 geomean 趋势
- [vs-r107.svg](charts/r108/vs-r107.svg)：r108-final 对 r107-final 比值与 95% CI
- [rss-vs-tsrs.svg](charts/r108/rss-vs-tsrs.svg)：峰值 RSS 对比
- [alloc-vs-r93.svg](charts/r108/alloc-vs-r93.svg)：确定性分配 r93 与 r108-final 对比

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp
# 构建最终源（r108 源码在工作树）
cd csharp && dotnet build TypeScript.slnx -c Release
# 门禁
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r108-final-all --binary built/r108-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r108-final-inc --binary built/r108-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
# 确定性分配曲线 + 正式分配
node .ai/scratch/r108-curve.mjs
node .ai/scratch/r108-alloc.mjs
# 配对测量（两批对 tsrs PGO，一批对 r107-final）
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r108-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r108/AB-final-vs-tsrs-pgo
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r108-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r108/AB-final-vs-tsrs-pgo-2
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r107/manifest-r107-final.json \
  --manifest built/perf-r108/manifest-r108-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r108/AB-final-vs-r107-final
# 图表
node .ai/scratch/r108-charts.mjs
```
