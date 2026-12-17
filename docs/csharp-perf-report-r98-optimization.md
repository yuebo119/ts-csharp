# r98：解析器、声明转换与重写器分块的深度去分配轮

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r98 ｜ 主题: deep-block-optimization
> 基线：r97-final（分支 `perf/r95-extreme`，提交 `c995514`）；最终产物：`built/r98-final3`（源码已回退 handoff 试验，与 r98-final3 产物一致）。
> 全流程 8 个一级阶段、49 个细块的基线拆解见 `docs/csharp-perf-report-r97-tsrs-gap-analysis.md`；本报告更新被本轮触碰的细块并给出新的证据与剩余空间。

## 1. 结论

1. **本轮把 r97 列出的 P1 候选中可安全验证的部分落地**（13 个文件改动）：
   - 解析器剩余列表路径迁到 `NodeBuilder`：`ParseFileCore`（顶层 statements）、`SwitchCore`（clauses/statements）、`HeritageCore`（clauses/types）、`TemplateCore`（template spans）、`Parser.Jsx`（attributes/children），并处理 JSX 修复路径的 `content.AsSpan().ToArray()`。
   - 声明转换：`VariablesAsync` 的非 CommonJS 路径取消两份 `List<SyntaxNode>`（复用精确 `NodeList` 拷贝），`DeclarationTransformer.Modifiers` 与 `FromModifierFlags` 去 LINQ 并改两遍精确数组分配。
   - 打印器：`BuildList` 去 `Any` 枚举器；`ArrayLiteralExpression` 的 `preserveLines` 去 `Skip/Where/Any`；`Modifiers`、`NamedBindings`、`ArrayLiteralExpression` 多行路径、`EmitModule` 从 `List<Part>` 迁到池化 SoA `PartBlock`；heritage 修饰符文本改 `Utf8Literals` 静态量。
   - 检查器：`DeferredSourceNodes` 列表与 `unusedIdentifierScopesByFile` HashSet 预置 16 容量，减少 `List.AddWithResize`/`HashSet.Resize`。
   - 重写器：`SyntaxRewriter.VisitEachChildAsync` 从 167 个类型模式 case 改为 **173 个 `SyntaxKind` 跳转表**（含 6 个多 Kind 节点），并同步更新 `csharp/tools/generate-emission.mjs`。
2. **确定性分配继续下降**（同口径 AOT，`--checkers 1 --diagnostics`，Types/Symbols/Instantiations 全等）：

| 夹具 | r97-final | r98-final3 | 变化 | 对 r93 回退基线 |
| --- | ---: | ---: | ---: | ---: |
| medium | 49,724,688 B | **48,120,952 B** | **−3.23%** | **−31.02%**（69,761,424 B） |
| huge-file | 267,495,112 B | **259,108,200 B** | **−3.14%** | **−23.63%**（339,260,648 B） |

   medium 分项（AOT `--diagnostics`）：`Alloc print (summed)` 17,405,240 → 15,814,536 B（−9.14%）、`Alloc transform (summed)` 14,617,888 → 13,173,640 B（−9.88%）、`Alloc emit (summed)` 20,326,536 → 18,831,504 B（−7.36%）、`Alloc check (summed)` 16,010,680 → 15,939,992 B（−0.44%）。`Alloc parse (summed)` 因 `NodeBuilder` 扩容改走 GC 数组从 23,080,768 升到 24,843,368 B（+7.64%，属于作用域归属的中间数组，不是进程总量；进程总量仍降 3.23%）。
3. **峰值 RSS 继续下降**（官方 harness 9 对，`--server-gc`）：medium 69.69 → 68.20 MiB（−2.14%）、declarations 63.50 → 62.69（−1.28%）、huge-file 267.83 → 259.85（−2.98%）、medium-checkers-1 66.79 → 65.25（−2.31%）、version 12.42 → 12.43（+0.06%）、tiny-files-noemit 40.38 → 40.41（+0.07%）。
4. **耗时本轮不宣告**：该批控制组 p95 33.99%、同二进制控制组 medianRatio 1.0786，绝对耗时高于前批（medium 149～182 ms、huge 700 ms 级）；所有配对 CI 均含 1.0。medium 中位比方向 0.818 [0.609,1.136]、declarations 0.950、huge 1.022、ck1 1.025，不能作为收益。
5. **门禁全绿**：Release 0 警告 0 错误；AOT 10 夹具 `BYTECHECK-OK (r93-base-fixed == r98-final3)`；safety 95/96（唯一 `--npm-process-safety` ⊆ 基线）且 content-mappers exit 0（`SUITE-OK`）；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
6. **仍未全面超越 tsrs**：21 负载对 tsrs PGO 的 geomean 仍未在安静窗口重测（r93 锚点 1.4189）；25 夹具 bytecheck 与 G0 控制组门槛仍阻塞。本轮仍只对确定性分配、RSS 与逐字节等价性负责。

## 2. 本轮触及的分块与状态更新

r97 的 8 阶段/49 细块表见 `docs/csharp-perf-report-r97-tsrs-gap-analysis.md` §3。本轮更新如下：

| 细块 | r97 状态 | r98 更新 | 剩余空间 |
| --- | --- | --- | --- |
| C4 解析列表构建 | `NodeBuilder` 池化 + 精确 Detach；VariableDeclarations/UnionType 已迁 | 新增 `ParseFileCore`、`SwitchCore`、`HeritageCore`、`TemplateCore`、`Parser.Jsx` 两处列表；`NodeBuilder.AddRange`；`NodeBuilder` 初始/增长改 GC 数组，避免 SharedArrayPool 长期保留 | `Detach` 精确复制在本轮 trace 仍占约 15.7% 采样权重（最大单热点）；剩余小列表点：JSON expressions、`ModifiersCore`、`Parser.SourceMetadata` 的 imports/augmentations、`Parser.Reparse` 的 parameters/properties |
| C5 错误恢复/JSX/JSDoc | `VisitListAsync` 跨 await 修复 | JSX attributes/children 改 NodeBuilder；`content.AsSpan().ToArray()` 替代 LINQ `ToArray` | JSDoc/Reparse 仍有 `List<SyntaxNode>`；低优先级 |
| D1/D2 绑定/符号表 | `SymbolTable` 结构枚举、身份哈希 | 未改动本块 | `SymbolTable` 小表 `Array.Resize`、Binder 字典扩容仍在采样 0.4～0.5% 级 |
| E3/E4 符号类型/结构化成员 | r97 成员表双端直填 | `DeferredSourceNodes` 列表容量 16、`unusedIdentifierScopesByFile` HashSet 容量 16 | `MemberwiseClone` 约 4.8% 采样；`CheckedFunctionTypeWorkerAsync` 的 `CastHelpers` 0.80% 单点；`List.AddWithResize`/`HashSet.Resize` 仍需按调用方继续核查 |
| E5/E6 关系/联合代数 | RelationKey 16 B、union 归并/mask | 未改动本块 | 关系族仍占 Check 主要线程时间；受表3布局敏感约束 |
| E9 表达式/字面量/上下文 | 数组栈、帧池化、字面量形状 | `ObjectLiterals` 的 `DeferredSourceNodes` 列表预置容量 | `ObjectLiterals.GrammarCoreAsync` 的 `CastHelpers` 0.32%、`CheckedFunctionTypeWorkerAsync` 等局部 CastHelpers 仍可去类型链 |
| E11 诊断/可见性/全局合并 | `CollectAssignmentsAsync` 去每节点闭包 | `Modifiers`/`FromModifierFlags` 去 LINQ；`VariablesAsync` 去两份 List | `DeclarationTransformer.ClassMembersAsync`/`ReplaceLateAsync` 仍建 List + ToArray；`DeclarationTransformer` 的其他 LINQ 点（见 §5） |
| F3/F4 模块转换/声明转换 | `VariablesAsync` List 拷贝是采样热点（约 1.0%） | `VariablesAsync` 非 CJS 快路径 + 精确 `CopyNodeList`；修饰符循环/精确数组 | `ReplaceLateAsync` 的 `results` List、`ClassMembersAsync` 的 `properties/result` List、`Expandos`/`JavaScript` 中 `.OfType/.Where/.Select` |
| F5 节点克隆/重写 | `ShallowClone` + `VisitListAsync` 数组化 | `VisitEachChildAsync` 改 173 case `SyntaxKind` 跳转表；CastHelpers 主调用链中 `VisitEachChildAsync` 消失 | `MemberwiseClone` 仍约 4.8%；`EmitContext.Clone` 整节点克隆次数未减 |
| G1 打印工作栈/容器 | `PartStack` SoA、`PartBlock` 池、`Push` 固定重载、`EmitSourceFile`/`BlockBody` 直推 | `BuildList` 去 `Any`；`Modifiers`、`NamedBindings`、数组字面量、`EmitModule` 改池化 `PartBlock`；heritage 静态文本 | `Segments.cs` 三处 `List<Part>`（增量/大文件分段打印）；`SyntaxPrinter.cs` 中未调用的旧 `BlockBody`/`BlockMembers` 死方法未清理；`Array.Resize` 仍出现在 `PartStack.Reserve` 0.53%、`PartBlock.EnsureCapacity` 0.53% |
| G2 节点分派/发射器 | Kind 跳转表、VariableDeclaration/TypeOperator 直推 | 数组字面量去 LINQ；heritage 静态文本；`NamedBindings` 改 PartBlock | `BeginNode` 1.99%+`DrainPending` 1.88%（采样自占比上升，分母为较小总权重）；`NeedsParentheses`/`InExtendsForChild` 仍有 `CastHelpers`；剩余内联 u8 字面量（ImportAttributes/MetaProperty 等） |
| H1/H4 收尾/增量 | 10 夹具与增量门禁 | 未触碰增量代码；`EmitModule`/声明转换改动会影响 declaration 输出，已过 10 夹具逐字节 | 增量 `perf-verify-incremental.mjs` 本轮未跑（改动未触碰增量源码，但发布前可补跑） |

## 3. 本轮实现与验证

### 3.1 实现要点

- **Parser**：
  - `Parser.Stack.cs`：`NodeBuilder.AddRange(List<SyntaxNode>)`；`NodeBuilder` 初始/扩容改用普通 `SyntaxNode[]`（避免 `ArrayPool<SyntaxNode>.Shared` 在 AOT 下让扩容中间数组长期留在共享池）；`Detach` 保持精确复制。
  - `Parser.cs`：`ParseFileCore` 的 statements 改 NodeBuilder（try/finally 归还池）；JSON expressions 仍保留 List。
  - `Parser.Statements.cs`：`SwitchCore` 的 clauses/statements、`HeritageCore` 的 clauses/types 改 NodeBuilder，均用 `Detach(out count)` + `count:` 构造 `NodeList`。
  - `Parser.Expressions.cs`：`TemplateCore` 的 spans 改 NodeBuilder。
  - `Parser.Jsx.cs`：`JsxElementCore` 的 attributes、`JsxChildrenCore` 的 children 改 NodeBuilder（try/finally 归还池）；`content.AsSpan().ToArray()`。
- **Checker**：`Checker.Expression.cs`（`deferredSourceNodes` 新列表容量 16）；`Checker.Function.cs`（`unusedIdentifierScopesByFile` HashSet 容量 16）。
- **DeclarationTransformer**：
  - `DeclarationTransformer.Declarations.cs`：`VariablesAsync` 非 CommonJS 走 `CopyNodeList(list.Declarations)`（保持原实现的 `NodeList` 重置位置语义），CommonJS 仅在确有 `require` 声明时才建 imports/ordinary；`CopyNodeList` 通过 `AsSpan().CopyTo` 拷贝精确数组。
  - `DeclarationTransformer.Types.cs`：`HasReparsedModifier`/`WithoutDecorators` 手写循环替代 `.Any/.Where().ToArray()`；`FromModifierFlags` 两遍扫描精确数组。
- **Printer**：
  - `SyntaxPrinter.cs`：`BuildList` 的 `StartOnNewLine` 检查改循环；`Modifiers` 两个分支与 `NamedBindings`、数组多行路径、`EmitModule` 改 `RentPartBlock` + `AddNode/AddText/AddSimple/AddIndent/AddComment`，由 `DrainPending` 统一归还池。
  - `SyntaxPrinter.Nodes.cs`：`ArrayLiteralExpression.preserveLines` 改手写相邻元素循环；`HeritageClauseNode` 使用 `Utf8Literals.ExtendsClause/ImplementsClause`。
  - `Utf8Literals.cs`：新增 `ExtendsClause`/`ImplementsClause`。
- **SyntaxRewriter**：
  - `SyntaxRewriter.generated.cs`：`VisitEachChildAsync` 改为 `switch (node.Kind)`，覆盖 173 个 Kind，`default` 返回原节点；6 个多 Kind 类（BindingPattern、ForInOrOfStatement、CaseOrDefaultClause、TypeAliasDeclaration、ImportDeclaration、JSDocParameterOrPropertyTag）在同一 Kind 组下强转后调用对应 `VisitChildrenAsync`。
  - `generate-emission.mjs`：同步改为从 `Nodes.generated.cs` 解析 class→Kind 映射并生成 Kind 跳转表（含 `using TypeScript.Compiler.Syntax`/`K` 别名）。

### 3.2 验证与测量

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`perf-verify.mjs --label r98-final3 --binary built/r98-final3 --compare r93-base-fixed`） | `BYTECHECK-OK (r93-base-fixed == r98-final3)`；medium 195 artifacts、huge 2、comment-shapes 44、errdense exit 2 等全等 |
| safety 96 flags | 95/96 pass，唯一失败 `--npm-process-safety` ⊆ 基线；content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（AOT，`--checkers 1 --diagnostics`） | medium 49,724,688→48,120,952 B（−3.23%，对 r93 回退基线 −31.02%）；huge 267,495,112→259,108,200 B（−3.14%，对回退基线 −23.63%）；Types/Symbols/Instantiations 全等（medium 3273/20038/2，huge 65682/134151/0） |
| harness 9 对（`--server-gc`，控制组 p95 33.99%） | 耗时中位比 version 1.010 [0.847,1.087]、medium 0.818 [0.609,1.136]、declarations 0.950 [0.771,1.156]、huge 1.022 [0.912,1.053]、tiny-files-noemit 1.159 [0.930,1.505]、medium-checkers-1 1.025 [0.834,1.094]；CI 全含 1.0，不宣告耗时收益；RSS 见 §1 第 3 条 |

### 3.3 采样与试验记录

- **CPU 采样**（`trace-managed-med4-r98a.speedscope.json`，4×medium，CoreCLR `dotnet-sampled-thread-time`）：总权重 2,750 ms（与 r97b 的 30,169 ms 属不同负载窗口，不比较绝对值）。为对照 r97b 的占比：`CastHelpers.IsInstanceOfClass` 自占比从 5.84% 降到 4.72%（同时 Check 相位占比从 32.8% 升到 43.7%，说明每单位 Check 的 CastHelpers 成本实质下降）；r97b 中 `CastHelpers <- VisitEachChildAsync` 的主调用链在 r98a 顶部消失，剩余 CastHelpers 改由 `Checker.CheckedFunctionTypeWorkerAsync`（0.80%）、`ObjectLiterals.GrammarCoreAsync`（0.32%）、`IdentityKeys.Hash`/`RefMap.Grow`（0.32%）、`SyntaxPrinter.InExtendsForChild`/`NeedsParentheses`（约 0.39%）等占位。`BulkMoveWithWriteBarrier` 在打印机 `Emit` 路径上不再出现于前列，剩余主要是 `ModuleExports` 的 KeyCollection 枚举（0.44%）、`IncrementalProgram` BuildInfo 字典（0.43%）、`SymbolTable` 扩容（0.42%）。
- **最大剩余热点**：`NodeBuilder.Detach` 的 `Array.Copy` 在 r98a 中约 15.7% 采样权重（`ListCore <- InterfaceCore` 8.01%、`DelimitedCore <- PrimaryExpressionCore` 6.22% 等）。做了 **handoff 试验**：对 `count >= 64 && items.Length - count <= count` 的列表直接移交池化数组并清尾部；确定性分配只改善 medium 48,120,952→48,083,048 B（−0.08%）、huge 259,108,200→258,961,192 B（−0.06%），RSS 变化 ≤0.04%（medium 68.25/68.22 MiB、huge 259.86/259.70 MiB），3 对耗时 CI 全部含 1.0（控制组 p95 2.75%），收益不足以抵消缓冲生命周期复杂度，已回退并在 §4 保留。
- **口径说明**：`CLR managed bytes` 在 r98-final3 AOT huge-file 上为 105,339,160 B，高于 r97-final 的 85,018,816 B（同二进制复跑稳定 105.3 MB），但 CoreCLR 探针为 84,938,536 B，且峰值 RSS 实际下降 2.98%。判断为 NativeAOT/Server GC 下 `GC.GetTotalMemory(forceFullCollection:true)` 的堆段/存活口径差异，不作为门禁依据；记录为未解口径缺口。
- **handoff/噪声测试**：quiet 窗口尝试中控制组 p95 33.99%、medianRatio 1.0786，说明本机批间噪声仍高；耗时结论仍只能等 G0 满足后再判。

## 4. 本轮记录：已优化、可优化未做、剩余空间

### 4.1 已优化（含轮次追溯）

- 解析：r95/96 去 `ReferenceEqualityComparer`/List.ToArray/`VisitListAsync` 拷贝；r97 `NodeBuilder` 池化 + 精确 Detach + VariableDeclarations/UnionType；r98 ParseFileCore/Switch/Heritage/Template/JSX lists、NodeBuilder GC 数组增长、JSX 精确复制、`AddRange`。
- 检查：r95 身份哈希/`RefMap`/SortSymbols/RelationKey 快路径；r96 RelationKey 16 B、`CreateKeyAsync`、StructuredMembers 成员池；r97 Single-array 双端直填；r98 DeferredSourceNodes/HashSet 预容量；r97/r98 CollectAssignments 去每节点上下文闭包。
- 转换：r96 `VisitListAsync` 数组化；r97 `CollectAssignmentsAsync`/`FromModifierFlags`；r98 `VariablesAsync` 非 CJS 去双 List、`Modifiers` 去 LINQ、`SyntaxRewriter` 173-case Kind 跳转表。
- 打印：r95 Part 32 B/空部件跳过/`fastCode` 跳过注释位置；r96 SoA `PartStack`/池化 `PartBlock`/Kind 表/去 Payload；r97 `Push` 固定参数重载/`EmitSourceFile`/`BlockBody`/类/枚举/元组直推/静态文本；r98 `BuildList`/数组字面量去 LINQ、`Modifiers`/`NamedBindings`/`ArrayLiteral`/`EmitModule` 改 PartBlock、heritage 静态文本。
- 编排/配置（r93 及之前）：C3 config 复用、C4 build 内 lib parse/bind 复用、N1 union mask、N3 tuple spread、C7 version 快路径、r50/r51 解析并发与存在性缓存、r58 config 三因子、r54 emit 属主派发、r48 union 多段归并等均已记录于 ledger 与 r93/r96/r97 报告。

### 4.2 可优化但尚未做（按证据/成本）

| 项 | 现状/证据 | 建议门槛 |
| --- | --- | --- |
| `NodeBuilder.Detach` 去拷贝 | r98a 约 15.7% 采样；handoff 试验分配/RSS 几乎不变、耗时不可判 | 需在 G0 安静窗口做内存-耗时对照；若只求内存保持，维持精确复制 |
| Parser 剩余 List 点 | `Parser.cs` JSON expressions、`ModifiersCore` 的 `nodes`、`SourceMetadata` imports/augmentations、`Reparse` parameters/properties | 复用 NodeBuilder；低风险，确定性分配可再降但量级小 |
| Printer `Segments.cs` 的 3 处 `List<Part>` | 仅大文件分段/增量打印路径；当前热负载未必命中 | 改部分池 `PartBlock`/直推；需大文件分段夹具逐字节 |
| `SyntaxPrinter` 死代码 `BlockBody`/`BlockMembers` | r97 直推后热路径不再调用，但仍保留在源码中 | 清理项，无运行时收益 |
| `PartStack.Reserve`/`PartBlock.EnsureCapacity` 的 `Array.Resize` | r98a 各约 0.5% 采样；容量跳动时四数组扩容 | 可预置容量/按文件语句数粗估；需控制 RSS |
| `DeclarationTransformer.ClassMembersAsync`/`ReplaceLateAsync`/`Expandos` LINQ 与 List | 声明转换剩余 List + ToArray；r98 已清 VariablesAsync/Modifiers | 继续数组化/去 LINQ；需 10 夹具与 safety 逐字节 |
| Checker `MemberwiseClone` | 约 4.8% 采样，集中于 `DeclarationTransformer`/`TypeEraser` 的 `EmitContext.Clone` | 先统计各节点克隆次数与可只改少数字段的场景；高风险，勿直接改节点布局 |
| Checker CastHelpers 残余 | `CheckedFunctionTypeWorkerAsync` 0.80%、`ObjectLiterals.GrammarCoreAsync` 0.32%、`RefMap.Grow` 的 `IdentityKeys` 0.32%、`SyntaxPrinter.NeedsParentheses`/`InExtendsForChild` 约 0.39% | 按热点做局部 Kind/flag 快路径，单点验证 |
| `ModuleExports` 的字典拷贝/KeyCollection 枚举 | r98a `BulkMove` 0.44%+0.15%，`Dictionary.Resize` 相关 1% 级 | 研究复用 SymbolTable/避免 AddRange 拷贝；关系/导出语义需 shadow |
| `DeclarationTransformer.SourceAsync` 的 TypeReference/LibReference `Where/Select/ToArray`、`ClassMembersAsync`、`ReplaceLateAsync` | r97/r98 未动；低频但存在 | 低成本去 LINQ/精确数组 |
| `C2` 跨文件 print 流水线 | r92/r94 已有安全约束与上限估计；G0 噪声未过 | 安静窗口先测 ck1 `emitTotal ≥10%` 与端到端两批 CI 排除 1.0 |
| `C5/N5/N4/C8` | 缺 exports-heavy/declaration-heavy/discriminant-heavy/clean 夹具或本仓 profile | 先补夹具/探针，再决定 |

### 4.3 已关闭/不重开（沿用 r97 §3.9）

- 表示层 `TypeStore` 字段搬家/全量重写（r90 实测回归，r95 已回退）；GC 旋钮/no-GC region；infer/union/flow 缓存族；调度/work stealing/splitcheck/checker 数上调；NativeAOT 静态 PGO/R2R+BOLT/mimalloc/字符串驻留/扁平符号表/512MB 栈；`Part[]` 旧案/EndNode 深度栈/C1/C6 回退项。本轮未重开任何一项。

## 5. 对 tsrs 差距的更新判断

- r97 报告给出的分组差距（21 负载 geomean 1.4189：启动 1.2706、medium 1.5607、tiny 1.1063、pr 1.4388）没有本轮安静窗口重复测量，数值保持参考。
- 本轮在 medium/huge 的确定性分配上又推进 3.2%/3.1%，累计相对 r93 回退基线为 −31.02%/−23.63%，RSS 继续下探约 2～3%；但 tsrs 级差距的主体（Check 每操作常数、钳制类型表示与构建形态）未动，且 Copy/Clone/CastHelpers 仍占大量采样权重，不能把本轮 3% 的分配收益外推成对 tsrs 的耗时优势。
- 下一步优先级不变：**P0** 恢复 G0 与 25 夹具；**P1** 继续去拷贝（NodeBuilder.Detach、Segments、DeclarationTransformer/ClassMembers/ReplaceLate、AOT 口径核查）；**P2** CastHelpers/克隆常数；**P3** C2 与目标夹具；**P4** 若 P1/P2 后仍 >1.15 再裁决表示层原型。

## 6. 复现

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r98-final3

cd ..
node csharp/tools/perf-verify.mjs --label r98-final3 --binary built/r98-final3 --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs

# 确定性分配（同口径 AOT）
node .ai/scratch/probe-run.mjs medium ../built/r98-final3/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node .ai/scratch/probe-run.mjs huge-file ../built/r98-final3/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics

# 配对 harness（r97-final 包为基线，r98-final3 包见 built/r98-final3-pkg/lib）
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r97-final.json \
  --manifest built/perf-r95/manifest-r98-final3.json \
  --samples 9 --server-gc \
  --filter '^(version|medium|medium-checkers-1|declarations|huge-file|tiny-files-noemit)$' \
  --directory built/perf-r95/AB-r98-vs-r97-quiet
```

原始数据：`built/perf-r95/AB-r98-vs-r97-quiet/summary.json`；确定性探针 `.ai/scratch/r98-ab-r97-final-*.txt`、`.ai/scratch/r98-ab-r98f3-*.txt`；采样 `.ai/scratch/trace-managed-med4-r98a.speedscope.json`；门禁日志 `.ai/scratch/r98-final3-safety.log`、`.ai/scratch/r98-final3-publish.log`；handoff 试验记录 `.ai/scratch/r98-handoff-*.txt` 与 `built/perf-r95/AB-r98-handoff-vs-final3/summary.json`。
