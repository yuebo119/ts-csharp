# r110 跨模块结构优化：类型字面量复用与 Binder 跳过、对象字面量/打印/可见性路径去异步

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-18 ｜ 轮次: r110 ｜ 主题: structural-check-binder
> 分支 `perf/r95-extreme`（HEAD `79f9526`，r108/r109/r110 改动在工作树未提交）；最终二进制 `built/r110-final/tsgo-cs.exe` sha256 `d3bee85225830d0a17de607d27c40a18177d07fcb0aa5761464f20a691a72b6f`（29,435,392 B）；对照 `built/r109-final/tsgo-cs.exe` sha256 `e99b2651a5…`；tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` sha256 `ae435e6fba…`（`3779050` 本地 PGO 重建）。
> 测量协议：`docs/csharp-perf-method.md`；原始汇总与数据在 `built/perf-r110/`；图表在 `docs/charts/r110/index.html`。上一轮报告：`docs/csharp-perf-report-r109-optimization.md`。

## 1. 结论

1. **确定性分配继续大幅下降（强证据，`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes`，3 次交替中位）**：

   | 夹具 | r93 基线 | r109-final | r110-final | 对 r93 | 对 r109 |
   | --- | ---: | ---: | ---: | ---: | ---: |
   | medium | 69,965,024 B | 37,322,912 B | **36,328,672 B** | **−48.08%** | **−2.66%** |
   | huge-file | 339,368,128 B | 167,895,664 B | **142,684,392 B** | **−57.96%** | **−15.02%** |
   | declarations | 56,397,160 B | 34,595,440 B | **33,624,632 B** | **−40.38%** | **−2.81%** |

   huge-file 分配已接近 r93 基线的 42%（−58%）；r110 单轮再降 15.0%（约 25.2 MB），主要来自**类型字面量规范化复用 + Binder 跳过**（A/C）与**对象字面量/打印缓冲/可见性路径**（B/D/F）。
2. **结构指标（确定性计数，`--extendedDiagnostics`）**：huge-file `Types` **65,682 → 49,299**（少 16,383 个类型对象，恰好等于 16,384 个相同简单类型字面量合并为一）；`Symbols` **134,151 → 84,999**（少 49,152 个，等于 Binder 跳过的 16,384 个类型字面量符号 + 32,768 个成员符号）；`CLR managed bytes` 低峰 85.8→**73.7 MB（−14.1%）**；huge 相位 `Bind` 40→**28-29 ms（约 −30%）**；对象字面量探针 `Own alloc objectLiteral` 9.13→**7.55 MB**、`emitBufferGrow` **8.39 MB→0**、`ctxProperties` 1.84 MB→**488 B**。
3. **r110-final 对 r109-final（15 对配对，`--server-gc`，控制组 p95 19.39%）**：21 项 geomean **0.9852（−1.48%）**。由于本轮测量时外部负载很高（部分短负载出现 4～9 倍异常耗时，见 §6），耗时只作方向；同批 RSS 与确定性分配一致：峰值 RSS 配对几何平均 **0.9878**，huge-file **174.0→150.7 MiB（−13.4%）**、medium 57.4→56.5、declarations 55.2→54.2、medium-checkers-1 54.8→53.9、medium-checkers-8 57.4→56.5 MiB。huge-file 耗时比 0.935 [0.766, 0.996]（边界显著），medium 0.991、tiny 0.986、project-references 1.009。
4. **r110-final 对 tsrs PGO（15 对，`--server-gc`）**：控制组 p95 **97.81%**（本机外部负载严重污染，驱动记录 input-contaminated pair），21 项 geomean **1.3031**、分组 启动 1.2950 / medium 1.3401 / tiny 1.0901 / PR 1.3325；huge-file **1.553**、medium-checkers-1 **1.504**、tiny-files-noemit **0.933 [0.905, 0.986]**；RSS 对 tsrs 几何 **1.811×**（huge 150.7 vs 87.5 MiB、medium 56.4 vs 28.4）。**本批控制组噪声 97.81%，对 tsrs 数字只作噪声下的参考，不用于精确比较**；较干净的上轮 r109 批为 1.2973（控制组 35.97%）。r110 的收益强证据是同批确定性分配（对 r109 −2.66%/−15.02%/−2.81%）与结构计数/RSS。
5. **门禁全过**：`dotnet build TypeScript.slnx -c Release` 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r110-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r110-final-inc)`；safety **95/96 pass**（唯一失败 `--npm-process-safety`，脚本记载的已知环境不稳定基线）+ content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
6. **本轮修复的两处回退（记录以便复现）**：
   - C 轮首次构建（r110-c）在 `comment-shapes` 夹具触发 `NullReferenceException`（退出码 0xC0000409）：Binder 跳过了简单类型字面量的符号，但 `CheckedFunctionTypeWorkerAsync` 的通用栈遍历遇到嵌套在联合/数组等类型内的简单类型字面量时仍推入其 `PropertySignature`，随后 `FunctionDeclarations.VariableAsync` 取不到绑定符号。修复：遍历器在遇到简单类型字面量时不再展开其成员（其类型由规范化缓存提供，且简单字面量保证无成员诊断）。
   - r110-c2 的 `--checker-assignability-safety` 失败（`Cancellation ignored`）：规范化类型构建时直接写入预解析的 primitive 类型，跳过了 `host.TypeFromNodeAsync(keyword)` 上的 `BeforeNode` 观测/取消钩子。修复：规范化构建改为 async，对每个成员注解调用 `host.TypeFromNodeAsync(keyword, cancellation)` 再写入链接；成员只构造一次，成本极小且保留钩子行为。修复后 c3 通过专项与完整 safety 套件。

## 2. 诊断：r109 之后的主要剩余成本

r109 结束时（med4/huge4 采样与 `--extendedDiagnostics` 探针）：

- **huge-file 类型/符号规模**：16,384 个 `export const valueN: { count: number; text: string } = ...` 产生 65,682 个 Types 与 134,151 个 Symbols；每个注解类型字面量在 Binder 建立 1 个类型字面量符号 + 2 个成员符号 + MemberTable，在 Checker 为每个语法节点创建独立 `InterfaceType` + `TypeNodeLinks`，再在 `ObjectLiterals` 里为初始化的 2 个属性各建 1 个临时符号 + `ValueSymbolLinks`；三个相同形状的注解完全重复。
- **对象字面量检查**：`ObjectLiterals.CreateLiteralAsync` 的内部 `async` 局部函数捕获十几个可变局部变量，每个对象字面量分配一个显示类加状态机（huge 9.13 MB、medium 1.33 MB own）；`CreateAsync` 又重复调用了一次 `contexts.ConstAsync`。
- **打印缓冲**：分段打印 `TryWriteSegmented` 为每个 segment 创建 `EmitTextWriter`（默认 capacity 0），大文件 8 个 segment 反复 `Array.Resize`：huge `emitBufferGrow` 占比 8.39 MB（120 次扩容）。
- **声明转换字典**：`lateStatements` 从 0 容量开始随语句数增长，huge 反复扩容拷贝；`Symbol.ExportTable` 只有枚举有容量预估，SourceFile 的导出表从 0 扩容到 16k 项；`FlowTypes.StableAsync` 每次进入都分配 `loopStack = []`。
- **上下文属性查询**：medium 的每个 `ItemN` 上下文查询都走 `ContextualProperties.GetAsync → ConstituentAsync → ConcreteAsync → properties.PropertyAsync → values.GetAsync` 多层异步；huge 规范化后虽可复用类型，但 `ContextualProperties` 未走同步快路，`ctxProperties` 探针 1.84 MB；`InterfaceType` 继承 `TypeReference` 被条件误排除，导致 medium 无法命中快路。
- **Parser/Formatter/Binder 剩余自耗**：`Scanner.Scan` ~3.5%、`DrainPending` ~2.5%、`BeginNode` ~1.6%、`Binder.EachChild` ~1-2%、`RefMap` 系列 ~3-4%、进程启动/GC 堆形态仍是长尾。

## 3. 逐轮优化：改了什么、收益多少、为什么有效或无效

> 每轮均构建 0/0 后测；A～F 二进制保存在 `built/r110-a`～`built/r110-f`；逐轮分配曲线由 `.ai/scratch/r110-curve.mjs`（3 夹具 × 2 轮交替取小）重测，见 §4。

| 轮次 | 优化内容 | 实测收益（相对上一轮） | 为什么有效/无效 |
| --- | --- | --- | --- |
| **A** | **简单 keyword 类型字面量规范化复用 + 类型节点解析同步快路**：`CheckerFunction.IsSimpleKeywordTypeLiteral` 移到 `SemanticSyntax.IsSimpleKeywordTypeLiteral`（增加错误/JSDoc 标志检查，保证无诊断/无成员语义）；`TypeNodes` 为相同形状（属性名+类型关键字序列）的简单 `TypeLiteralNode` 维护规范化 `Dictionary<long,List<(TypeLiteralNode,Type)>>` 缓存，命中直接返回同一 `ObjectType`；`TypeNodes.WorkerAsync`/`FromNodeAsync` 对 keyword 叶子、简单字面量命中及 resolved 节点改为同步 `ValueTask.FromResult`，非叶递归队列移入 `WorkerSlowAsync`；`TypeNodeFlow.ApplyAsync` 增加无 conditional/mapped 触发的同步快速返回（只走父链检查）。 | 分配 **+0.05% / −5.15% / −0.06%**（huge 167.8→159.2 MB）；huge `Types` 65,682→49,299；相位 huge check 240→197 ms。 | 16,384 个相同 `{ count: number; text: string }` 注解原本各自创建 `InterfaceType`、`TypeNodeLinks` 并重复解析成员；规范化后整个文件共享 1 个类型与 1 份成员缓存，`Types` 精确减少 16,383。类型字面量成员全部是显式 keyword 且无修饰/初始化/计算名/重名/错误/JSDoc，类型结构与显示文本完全一致，故可共享。同步快路消除 keyword 与已解析类型的异步状态机开销；`TypeNodeFlow` 对普通注解只走 3 层父链，不应进入 async 状态机。 |
| **B** | **对象字面量闭包消除、打印缓冲预分配、字典/栈懒分配**：`ObjectLiterals.CreateLiteralAsync` 删除捕获十余个可变局部变量的本地 `async` 函数，拆成 `CreateLiteralTypeAsync`（显式参数、复用外层已算的 `isConst`，不再重复 `contexts.ConstAsync`）与 `CreateSpreadResultAsync`（仅 spread 路径的 lambda 留在单独方法，普通字面量不再创建显示类）；`TryWriteSegmented` 按 `tree.Source.Length / k` 预分配每个 segment 的 `EmitTextWriter`；`DeclarationTransformer.SourceAsync` 对顶层语句数 `lateStatements.EnsureCapacity`；`Symbol.ExportTable` 对 `SourceFileNode` 按语句数预分配；`FlowTypes.loopStack` 改为可空按需分配（`StableAsync` 不再每次 `[]`）。 | 分配 **−1.62% / −5.19% / −1.73%**（huge 159.2→150.9 MB、medium 37.3→36.7 MB、decl 34.5→33.9 MB）；huge `Own alloc objectLiteral` 9.13→7.55 MB；`emitBufferGrow` 8.39 MB→0。 | 局部 async 函数把 `table/ordered/stringKey/contextual/...` 提升到显示类，每个对象字面量分配数百字节（huge 16,384 次）；拆为实例方法后参数进入方法参数/状态机字段，无显示类；去掉重复 `ConstAsync` 也少一次异步链。大文件声明输出略大于 source 的 1/k 时预分配把 8 段 `Array.Resize` 的 8.39 MB 全消掉。`lateStatements`/ExportTable 预分配消除 0→16k 的几何扩容拷贝；`loopStack` 懒分配省去每次表达式检查一个 List 对象。 |
| **C** | **Binder 跳过简单类型字面量 + Checker 合成规范化符号/成员**：`Binder.Visit` 遇到 `SemanticSyntax.IsSimpleKeywordTypeLiteral` 的 `TypeLiteralNode` 直接返回（不 `DeclareNode`、不进入容器、不访问成员子节点；该形态已保证无 flow/成员/错误）；`TypeNodes.CreateSimpleKeywordLiteralTypeAsync` 不再依赖 binder 符号，按规范形状创建 `Symbol(TypeLiteral, InternalType)`、`MemberTable` 与每个成员 `Symbol(Property)`，各成员类型通过 `await host.TypeFromNodeAsync(keyword, cancellation)` 解析（保留 `BeforeNode` 取消钩子）后写入 `links.Values`；`CheckedFunctionTypeWorkerAsync` 通用栈遍历遇到嵌套的简单类型字面量直接跳过子树（修复 r110-c 崩溃）；`ITypeNodeHost` 增加 `TypeFromNodeAsync` 接口声明（实现即既有 `Checker.TypeFromNodeAsync`）。 | 分配 **−0.08% / −4.27% / −0.10%**（huge 150.9→144.5 MB）；huge `Symbols` 134,151→**84,999**；`Bind` 相位 40→**28 ms**；`CLR managed` 79.1→**73.0 MB（低峰）**。 | Binder 为每个简单注解类型字面量建立 3 个符号 + 成员表，而规范化缓存只保留形状；这些符号的声明节点/成员表只是随后被 Checker 丢弃，跳过是纯减负。Checker 用形状模板自行构造规范类型，成员类型直接走已有的 primitive 解析快路（同时保留观测钩子）。两次中间失败（嵌套检查崩溃、取消钩子漏调）说明跳过绑定必须同步跳过所有依赖绑定符号的检查路径，并保留 host 观测接口。 |
| **D** | **ContextualProperties 同步快路**：`ContextualProperties.GetAsync` 对 `ObjectType` 且 `MembersResolved`、非 Mapped/Union/Intersection（r110-f 起允许 `InterfaceType`）且成员表中存在 Value 属性的情况，直接调用 `values.GetAsync(property)`，若完成则同步返回 `NonMissing` 结果，未完成才进 `AwaitValueAsync`；`GenericMappedAsync` 对非 `MappedType` 直接返回 false，不再进入 async 方法。 | 分配 **+0.10% / −1.26% / +0.07%**（huge 144.5→142.7 MB）；huge `ctxProperties` 探针 1.84 MB→488 B；huge check 193→188 ms（ck8 192→177 ms）。 | 规范化后同一个类型被 16k 个对象字面量复用，其成员表与成员类型均已解析；原实现仍为每次属性上下文查询进入 `GetAsync→GetCoreAsync→ConstituentAsync→ConcreteAsync` 四层异步。快路只在“成员表已解析且属性类型可同步得到/已在解析”时启用，否则回退原逻辑，行为不变。 |
| **E** | **上下文查询 pending 快路与成员过滤去异步**：`ContextualProperties.GetAsync` 快路允许 `values.GetAsync(property)` 返回未完成 `ValueTask` 时由 `AwaitValueAsync` 接管（保留 probe 报表和 `RequireOwned`）；`StructuredMembers.NamedAsync` 对无需 alias 解析的 `Value`/非 Alias 符号同步返回（原 async 方法在每个成员上创建状态机）。 | 分配 **−0.05% / −0.04% / −0.02%**（中性）。 | 快路覆盖更多首次解析的属性；`NamedAsync` 对普通对象字面量/VTable 成员几乎全部是 `SymbolFlags.Value`，不需要 `aliases.FlagsAsync`。这轮收益小是因为 D 已经覆盖主要命中群体，属于补齐。 |
| **F** | **InterfaceType 上下文快路**：D 的快路条件 `type is not TypeReference` 误排除了 `InterfaceType`（`InterfaceType` 继承自 `TypeReference`），改为 `(type is not TypeReference || type is InterfaceType)`。 | 分配 **−0.94% / +0.06% / −0.96%**（medium 36.7→36.38 MB、decl 33.9→33.6 MB）；medium `ctxProperties` own 1.25→0.91 MB（−27%）。 | 无泛型参数的 `ItemN` 解析结果是 `InterfaceType`（声明类型）而非泛型 `TypeReference`；放开后 medium 的接口属性上下文查询可复用成员表同步返回。剩余慢路径是首次解析每个接口/属性类型的必要工作（每个 `ItemN` 只出现一次）。 |
| **final** | 使用 r110-f 代码再次发布 `built/r110-final`（sha `d3bee85225…`，29,435,392 B），重跑 15 夹具/增量/safety/架构与最终测量。 | 分配与 F 一致（曲线 final 差 ≤0.1%）。 | 确认最终二进制与逐轮结果一致；无额外功能改动。 |

### 为什么这轮收益集中在 huge-file 的分配与结构计数

- huge-file 是 16,384 个形状完全相同的 `export const`，**A 的正规范化**一次合并 16,383 个类型、**B 的闭包消除与分段缓冲**针对 16,384 个对象字面量与 2 个大输出文件、**C 的 Binder 跳过**一次省掉 49,152 个符号、**D 的上下文快路**把 32,768 次属性上下文查询从四层异步降为一次同步表查询。四条加总让 huge-file 分配从 r109 的 167.9 MB 降到 142.7 MB（−15%），`CLR managed` 低峰降至 73.7 MB，huge RSS 从 174.0 MiB 降到 150.7 MiB（配对同批，−13.4%）。
- medium 与 declarations 每个 `ItemN` 接口只使用一次，Binder/类型规范化无法跨文件合并（接口是不同符号），所以收益主要来自 B/F 的通用路径（−2.7%/−2.8% 分配），但 `Types` 保持 3,273、语义路径未变；其中 `ctxProperties` 快路在 medium 节省约 27% 查询分配。
- 失败与中性也明确记录：C 两次中间版本分别导致 `comment-shapes` 崩溃与 `--checker-assignability-safety` 取消钩子失败，已修复；E 基本中性，只为补齐 pending/alias-free 路径保留；没有把未验证的改动留进最终版本。

## 4. 优化曲线：确定性分配逐轮下降

数据源：`built/perf-r110/curve-alloc-r110.json`（每个二进制 × 3 夹具 × 2 轮交替，取较小值）。单位 MB（10^6 B），括号内为该轮相对上一轮（medium / huge-file / declarations）。

| 轮次 | medium | huge-file | declarations | 相对上一轮 |
| --- | ---: | ---: | ---: | --- |
| r109-final | 37.320 | 167.839 | 34.568 | 基线 |
| A（类型字面量复用/同步快路） | 37.339 | 159.198 | 34.546 | +0.05% / −5.15% / −0.06% |
| B（对象字面量闭包/打印缓冲/字典预分配） | 36.733 | 150.934 | 33.948 | −1.62% / −5.19% / −1.73% |
| C（Binder 跳过 + 规范符号） | 36.702 | 144.485 | 33.913 | −0.08% / −4.27% / −0.10% |
| D（ContextualProperties 快路） | 36.738 | 142.658 | 33.936 | +0.10% / −1.26% / +0.07% |
| E（pending/alias-free） | 36.721 | 142.603 | 33.929 | −0.05% / −0.04% / −0.02% |
| F（InterfaceType 快路） | 36.376 | 142.683 | 33.603 | −0.94% / +0.06% / −0.96% |
| **r110-final** | **36.334** | **142.685** | **33.599** | −0.12% / 0.00% / −0.01% |
| **累计（对 r109）** | **−2.64%** | **−14.99%** | **−2.80%** | |

正式分配门禁口径（`--checkers 1`，`--extendedDiagnostics`，全新夹具副本，3 次交替中位）：见 §1 第 1 条表格与 `built/perf-r110/alloc-r110.json`。

## 5. 最终性能对比

### 5.1 r110-final 对 r109-final（15 对，`--server-gc`）

原始：`built/perf-r110/AB-final-vs-r109-final/summary.json`；控制组 p95 **19.39%**。**本批外部负载很高**（部分短负载出现异常 4～9 倍耗时，如 small-first 507→400 ms、medium 825→846 ms、tiny-files 2654→2628 ms，远高于正常 ~70/120/300 ms），墙钟只作方向；RSS 与确定性分配更可靠。比值为「after(r110) ÷ before(r109)」。

| 负载 | r109 ms | r110 ms | r110/r109 [95% CI] | RSS r109→r110 MiB |
| --- | ---: | ---: | --- | ---: |
| version | 159.83 | 167.82 | 1.050 [0.935, 1.117] | 12.5→12.5 |
| empty-project | 167.07 | 164.12 | 0.982 [0.896, 1.115] | 16.7→16.7 |
| small-first-diagnostic | 507.23 | 400.17 | 0.789 [0.778, 1.170] | 22.6→22.5 |
| medium | 825.11 | 846.27 | 1.026 [0.962, 1.561] | 57.4→56.5 |
| declarations | 106.70 | 104.31 | 0.978 [0.954, 1.010] | 55.2→54.2 |
| tiny-files | 2654.31 | 2628.02 | 0.990 [0.962, 1.033] | 50.4→50.4 |
| huge-file | 368.60 | 344.48 | **0.935 [0.766, 0.996]** | **174.0→150.7** |
| host-paths | 78.67 | 79.44 | 1.010 [0.970, 1.026] | 23.8→23.8 |
| tiny-files-noemit | 121.78 | 122.57 | 1.007 [0.890, 1.016] | 40.1→40.0 |
| tiny-files-noemit-on-error | 359.45 | 345.72 | 0.962 [0.952, 1.037] | 57.0→57.0 |
| tiny-files-incremental-edit | 385.22 | 381.60 | 0.991 [0.919, 1.033] | 54.6→54.5 |
| medium-checkers-1 | 159.13 | 155.02 | 0.974 [0.933, 1.017] | 54.8→53.9 |
| medium-checkers-2 | 139.50 | 138.96 | 0.996 [0.932, 1.077] | 55.3→54.5 |
| medium-checkers-4 | 146.54 | 145.89 | 0.996 [0.926, 1.055] | 55.8→54.9 |
| medium-checkers-8 | 144.37 | 138.21 | 0.957 [0.884, 1.082] | 57.4→56.5 |
| medium-256m-heap-setting | 117.55 | 119.16 | 1.014 [0.978, 1.031] | 52.7→51.9 |
| project-references-clean | 84.16 | 83.31 | 0.990 [0.960, 1.031] | 25.9→25.9 |
| project-references-noop | 73.22 | 75.61 | 1.033 [0.942, 1.086] | 15.5→15.5 |
| project-references-implementation | 88.10 | 88.81 | 1.008 [0.957, 1.031] | 23.8→23.8 |
| project-references-declaration | 91.06 | 93.12 | 1.023 [0.951, 1.052] | 26.7→26.7 |
| project-references-config | 76.67 | 77.11 | 1.006 [0.954, 1.038] | 23.4→23.3 |
| project-references-package | 81.83 | 81.58 | 0.997 [0.892, 1.022] | 24.6→24.6 |

21 项 geomean：**0.9852（−1.48%）**；RSS 配对几何平均 **0.9878**。注意本批控制组 p95 19.39% 未过 G0，且机器外部负载异常；**分配 −2.66%/−15.02%/−2.81%、Types/Symbols 下降与 RSS huge −13.4% 才是本轮强证据**。

### 5.2 r110-final 对 tsrs PGO（15 对，`--server-gc`）

原始：`built/perf-r110/AB-final-vs-tsrs-pgo/summary.json`；控制组 p95 **97.81%**（极高，驱动记录 input-contaminated pair；本批数据严重受外部负载污染，**仅作噪声参考**）。比值为「本仓 ÷ tsrs」。

| 负载 | 本仓 ms | tsrs ms | 本仓/tsrs [95% CI] | 峰值 RSS 本仓/tsrs MiB |
| --- | ---: | ---: | --- | ---: |
| version | 64.47 | 50.51 | 1.276 [1.232, 1.450] | 12.5 / 5.3 |
| empty-project | 62.60 | 50.15 | 1.248 [1.236, 1.259] | 16.7 / 8.8 |
| small-first-diagnostic | 72.10 | 52.90 | 1.363 [1.316, 1.605] | 22.5 / 12.8 |
| medium | 111.61 | 87.22 | 1.280 [1.246, 1.313] | 56.4 / 28.4 |
| declarations | 105.72 | 79.60 | 1.328 [1.283, 1.361] | 54.3 / 26.5 |
| tiny-files | 322.59 | 271.83 | 1.187 [1.108, 1.225] | 50.3 / 37.1 |
| huge-file | 327.12 | 210.70 | **1.553 [1.476, 1.573]** | **150.7 / 87.5** |
| host-paths | 80.37 | 58.70 | 1.369 [1.336, 1.397] | 23.8 / 13.4 |
| tiny-files-noemit | 115.22 | 123.50 | **0.933 [0.905, 0.986]** | 40.0 / 20.1 |
| tiny-files-noemit-on-error | 314.42 | 268.70 | 1.170 [1.143, 1.267] | 56.8 / 37.4 |
| tiny-files-incremental-edit* | 318.87 | 293.97 | 1.085 [1.044, 1.112] | 54.4 / 38.9 |
| medium-checkers-1 | 147.55 | 98.09 | **1.504 [1.492, 1.565]** | 53.9 / 26.3 |
| medium-checkers-2 | 123.12 | 90.40 | 1.362 [1.337, 1.392] | 54.4 / 27.6 |
| medium-checkers-4 | 125.05 | 94.76 | 1.320 [1.253, 1.363] | 54.9 / 28.4 |
| medium-checkers-8 | 119.61 | 90.97 | 1.315 [1.262, 1.364] | 56.4 / 30.4 |
| medium-256m-heap-setting | 116.55 | 90.68 | 1.285 [1.249, 1.346] | 56.4 / 28.4 |
| project-references-clean | 84.47 | 63.98 | 1.320 [1.283, 1.371] | 25.9 / 16.0 |
| project-references-noop | 71.44 | 54.38 | 1.314 [1.277, 1.346] | 15.5 / 6.7 |
| project-references-implementation | 81.11 | 62.73 | 1.293 [1.216, 1.322] | 23.8 / 15.5 |
| project-references-declaration | 93.59 | 66.19 | 1.414 [1.316, 1.446] | 26.7 / 16.4 |
| project-references-config | 81.14 | 62.29 | 1.303 [1.263, 1.317] | 23.3 / 15.3 |
| project-references-package | 82.76 | 61.08 | 1.355 [1.340, 1.392] | 24.6 / 15.2 |

*历史口径 21 项 geomean 不含 `tiny-files-incremental-edit`。

| 分组 | r110 geomean | r109 上一批 | r108 批1/批2 |
| --- | ---: | ---: | ---: |
| 启动 3 项 | 1.2950 | 1.2238 | 1.2438 / 1.2474 |
| medium 族 7 项 | 1.3401 | 1.3502 | 1.3535 / 1.3479 |
| tiny-files 族 3 项 | 1.0901 | 1.1095 | 1.1098 / 1.1267 |
| project-references 6 项 | 1.3325 | 1.3063 | 1.3178 / 1.3164 |
| **全部 21 项** | **1.3031** | **1.2973** | **1.3082 / 1.3106** |

**解释**：本轮控制组 p95 97.81% 远高于 G0 门槛，启动/PR 等短负载受抖动影响方向甚至反转，不能把 1.3031 解读为退化或精确收益；大负载（huge 327 ms vs r109 批 415 ms、tiny-noemit 0.933）与确定性分配/结构计数一致地显示改善。需要安静窗口重测 tsrs 对比才能给出精确跨实现比值。

## 6. 门禁与测量限制

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r110-final） | `BYTECHECK-OK (r93-base-all-rebuild == r110-final-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r110-final-inc)` |
| safety 96 flags | **95/96 pass**，唯一失败 `--npm-process-safety`（已知环境不稳定基线），content-mappers exit 0，`SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（3 次交替中位） | 对 r93 −48.08% / −57.96% / −40.38%；对 r109 −2.66% / −15.02% / −2.81% |
| 21 项 geomean（对 r109） | 0.9852（−1.48%，控制组 p95 19.39%，外部负载异常） |
| 21 项 geomean（对 tsrs PGO） | 1.3031（控制组 p95 97.81%，数据污染仅参考）；r109 批 1.2973（p95 35.97%） |

**限制**：

1. **G0 严重未过**：本轮对 r109 配对控制组 p95 19.39% 且外部负载导致短负载异常放大；对 tsrs 控制组 p95 97.81% 并记录 input-contaminated pair。端到端耗时只作方向，**不宣称耗时已达到精确收益**；确定性分配、结构计数（Types/Symbols/探针）与逐字节门禁是强证据。需要安静窗口重测 r110 vs r109 与 r110 vs tsrs。
2. **剩余差距**：huge check 相位约 180-190 ms vs tsrs ~30 ms；medium check ~45-48 ms vs ~6 ms；huge parse+bind/Program 约 85-95 ms vs ~27 ms（其中 parse 55-60、bind 28）；print/transform 仍有 `DrainPending`/`BeginNode`/`Scanner` 自耗；RSS 对 tsrs 约 1.81×（huge 150.7 vs 87.5 MiB、medium 56.4 vs 28.4）。继续优化需：object literal 临时属性符号/链接表示（9.5 MB huge）、checker 上下文/流层异步状态机化（objectCheckExpr/ctxElement/objectLiteral 剩余 ~12 MB huge）、Parser/Binder 迭代化与共享、NativeAOT 堆形态。
3. **历史限制**：25 夹具历史脚本/夹具集仍缺失（以 15/15 全夹具门禁替代，不声称 25/25）；r108/r109/r110 改动、报告与图表均未提交/未推送；tsrs PGO 为本地重建二进制。

## 7. 图表

图表位于 `docs/charts/r110/`（SVG 矢量，总览 `docs/charts/r110/index.html`）：

- [optimization-curve.svg](charts/r110/optimization-curve.svg)：**r110 优化曲线**，确定性分配逐轮归一化（r109=100），含每轮 Δ%
- [ratio-vs-tsrs.svg](charts/r110/ratio-vs-tsrs.svg)：22 负载本仓 ÷ tsrs PGO 比值（标注 p95 97.81% 污染）
- [duration-vs-tsrs.svg](charts/r110/duration-vs-tsrs.svg)：22 负载绝对耗时并列
- [geomean-history.svg](charts/r110/geomean-history.svg)：r92 → r93 → r105/r106 → r107 → r108 → r109 → r110 的 21 项 geomean 趋势
- [vs-r109.svg](charts/r110/vs-r109.svg)：r110-final 对 r109-final 比值与 95% CI
- [rss-vs-tsrs.svg](charts/r110/rss-vs-tsrs.svg)：峰值 RSS 对比
- [alloc-vs-r93.svg](charts/r110/alloc-vs-r93.svg)：确定性分配 r93 / r109 / r110 对比

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r110-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r110-final-all --binary built/r110-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r110-final-inc --binary built/r110-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/r110-alloc.mjs
node .ai/scratch/r110-curve.mjs
node .ai/scratch/r110-pkg.mjs r110-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r109/manifest-r109-final.json \
  --manifest built/perf-r110/manifest-r110-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r110/AB-final-vs-r109-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r110-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r110/AB-final-vs-tsrs-pgo
node .ai/scratch/r110-charts.mjs
```
