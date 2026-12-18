# r109 优化轮：转换克隆、可见性查询与解析器/绑定器的分配与遍历削减

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-18 ｜ 轮次: r109 ｜ 主题: optimization-round-2
> 分支 `perf/r95-extreme`（HEAD `79f9526`，r108/r109 改动在工作树未提交）；最终二进制 `built/r109-final/tsgo-cs.exe` sha256 `e99b2651a5…`（29,394,432 B）；对照 `built/r108-final/tsgo-cs.exe` sha256 `01851cfecd09…`；tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` sha256 `ae435e6fba…`（`3779050` 本地 PGO 重建）。
> 测量协议：`docs/csharp-perf-method.md`；原始汇总与数据在 `built/perf-r109/`；图表在 `docs/charts/r109/index.html`。上一轮报告：`docs/csharp-perf-report-r108-optimization.md`。

## 1. 结论

1. **确定性分配继续显著下降（强证据，`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes`，3 次交替中位）**：

   | 夹具 | r93 基线 | r108-final | r109-final | 对 r93 | 对 r108 |
   | --- | ---: | ---: | ---: | ---: | ---: |
   | medium | 69,890,648 B | 40,651,936 B | **37,319,744 B** | **−46.60%** | **−8.20%** |
   | huge-file | 339,306,096 B | 192,281,168 B | **167,809,872 B** | **−50.54%** | **−12.73%** |
   | declarations | 56,380,656 B | 37,065,256 B | **34,529,600 B** | **−38.76%** | **−6.84%** |

   逐轮曲线见 §3；huge-file 分配已从 r93 基线腰斩（−50.5%），medium −46.6%，declarations −38.8%。
2. **r109-final 对 r108-final（15 对配对，同批，`--server-gc`，控制组 p95 26.21%）**：21 项 geomean **0.9904（−0.96%）**。显著项：huge-file **0.913 [0.875, 0.931]**；其余多数 CI 含 1，medium 0.959 [0.910, 1.019]、project-references-declaration 0.938 [0.929, 1.002]、medium-256m-heap-setting 0.975 [0.946, 1.028]。峰值 RSS 配对几何平均 **0.9760**：huge-file **197.2→173.9 MiB（−11.8%）**、medium 60.6→57.4、medium-checkers-1 58.0→54.8、medium-checkers-8 60.6→57.4、medium-256m 57.2→53.3、declarations 57.4→55.1。控制组 p95 26.21% 未过 G0，端到端耗时只作方向性；分配与 RSS 为强证据。
3. **r109-final 对 tsrs PGO（15 对，`--server-gc`）**：21 项 geomean **1.2973**（r108 两批 1.3082 / 1.3106；控制组 p95 **35.97%**，未过 G0 只作方向）。分组：启动 **1.2238**、medium 族 **1.3502**、tiny-files 族 **1.1095**、project-references **1.3063**。tiny-files-noemit **0.974 [0.941, 1.009]**（首次点估计低于 tsrs）；最大差距项 huge-file **1.644**、medium-checkers-1 **1.599**、medium-checkers-2 **1.411**、host-paths **1.413**。峰值 RSS 对 tsrs 几何平均 **1.835×**（huge 173.9 vs 87.1 MiB、medium 57.4 vs 28.4 MiB、tiny 50.3 vs 37.1 MiB）。本批机器负载较高（对照 tsrs huge-file 绝对耗时 252.75 ms，r108 批次为 229 ms），跨批比值只作方向，改善量以第 2 条同批配对与确定性分配为准。
4. **门禁全过**：`dotnet build TypeScript.slnx -c Release` 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r109-final2-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r109-final2-inc)`；safety **96/96 pass** + content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
5. **本轮门禁发现并修复一处行为回退**：r109-g 将声明可见性预扫描收窄为语句级扫描后，`--checker-visibility-safety` 与 `--checker-program-safety` 失败（`Cancelled visibility precalculation completed`：测试的 `BeforeVisibilityNode` 钩子在 `ExportSpecifier` 的 Name 标识符上取消，但收窄扫描没有访问该子节点）。已在 final 中让扫描对 ExportSpecifier/Identifier 等关键节点继续调用钩子，专项与全套 96 flags 均恢复通过。教训：性能优化必须保留观测钩子覆盖的节点集合，不能把内部回调当死代码跳过。

## 2. 诊断：r108 之后还剩什么

r108 已消掉打印/声明转换里按变量语句膨胀的克隆与大部分检查/打印快路径，r109 起点重新用托管采样与相位测量找剩余成本（r108-final 在 med4/huge4 上的 `dotnet-trace`，以及相位对照）：

- **huge4 自耗时前列**（5171 ms 样本）：`MemberwiseClone` 13.1%、`CastHelpers.IsInstanceOfClass` 3.9%、`Scanner.Scan` 3.5%、`SyntaxPrinter.DrainPending` 3.3%、`BeginNode` 2.6%、`Binder.EachChild` 2.3%、`EmitTextWriter.RawWrite` 1.4%、`Binder.Visit` 1.3%、`RefMap.TryGet`/`Grow`/`GetValueRefOrAddDefault` 约 4%、`DeclarationTransformer.CollectAssignments` 0.9%、`SourceFeatures.Scan` 0.8%、`Checker.Precheck...` 等。
- **r108 结束后仍有整树/整表无关遍历**：
  - `DeclarationTransformer` 对每个 `VariableStatement` 仍用 `Clone` 生成声明树（虽然只改了 modifier 或 initializer 的可见输出）；
  - `EsModuleTransformer` 在关闭 relative import rewriting 时仍对整棵树 `VisitEachChildAsync`；
  - `Checker.PrecalculateDeclarationEmitVisibilityAsync` 对每个文件做全 AST 遍历找 locale/CommonJS/export 别名，实际只需要语句级 exports；
  - `DeclarationVisible` 每次查询分配 `List<SyntaxNode>`、`VisibilityChanges` 每次查询急切分配两个集合、`IsDeclarationVisibleAsync` 每次分配闭包；
  - `FlowReachability.ReachableAsync` 每次传 `[]` 新 List 并走异步状态机；`CheckSourceElementAsync` 对每个节点调用异步 `CheckUnreachableAsync`/`UnreachableAsync`；
  - 解析器的每个递归 production 以 `await ParseStack` 开始（`Task.CompletedTask.ConfigureAwait` 的配置等待器每个调用都生成），`WithJSDocCore` 对所有节点走异步方法。
- **结构性瓶颈（未在 r109 处理）**：checker 中类型字面量/对象字面量逐声明建立 Type/Symbol/links（huge 65,682 个类型）、async 关系与流层、Parser 每个语句的语法节点与列表构造、NativeAOT 进程启动/GC 堆形态。

## 3. 逐轮优化：改了什么、收益多少、为什么有效或无效

> 每轮均构建 0/0 后测；A~I 的二进制保存在 `built/r109-a`～`built/r109-i`，确定性分配由 `.ai/scratch/r109-curve.mjs` 在同一夹具副本上 3 夹具 × 2 轮交替重测（取较小值）。表中分配百分比是该轮相对上一轮。

| 轮次 | 优化内容 | 实测收益（相对上一轮） | 为什么有效/无效 |
| --- | --- | --- | --- |
| **A** | **声明/转换克隆消除与快路径**：`EmitContext` 增加可打印覆盖（初始在 NodeData，E 改为紧凑表）：`OmitType`（JS 擦除时跳过 type/exclamation 打印）、`OmitInitializer`（声明文件跳过 initializer 打印）；`TypeEraser.VariableDeclarationNode` 在 name/initializer 未变时不再 Clone VariableDeclaration 及其 VariableDeclarationList/VariableStatement 祖先链；`DeclarationTransformer.VariablesAsync`/`VariableAsync`/`InterfaceAsync`/`TypeAliasAsync` 在子节点与 modifier 未变时返回原节点（`VariablesAsync` 的声明列表未变时复用原列表，只记录 modifier 覆盖）；`BindingNameAsync` 对 `IdentifierNode` 直接返回；`WithoutDecorators` 无 decorator 时返回原 modifier 列表，使 `ReferenceEquals` 快路径真正命中。 | 分配 medium **−3.92%**、huge **−6.28%**、decl **−2.30%**；huge 分配 192.3→180.2 MB、medium 40.6→39.0 MB。 | 之前每处理一个 `export const` 至少克隆 VariableStatement/VariableDeclarationList/VariableDeclaration（JS 与声明各一条链），而各字段其实未变，只有初始化和修饰符的**打印形态**不同；把差异移到 EmitContext 的打印覆盖后，整条祖先链不再克隆，直接少了成百上千个 `MemberwiseClone`、`ClearBindingState` 和身份编号。`WithoutDecorators` 的复制 bug 曾让带 modifier 的属性绕开 PropertyAsync 快路，修正后合并收益。 |
| **B** | **Checker/声明转换元数据快路**：`DeclarationTransformer.PrivateAsync` 先查源节点及变量语句链是否可能含 `private` 关键字，不可能时直接 false，跳过 `GetEffectiveDeclarationFlagsForEmitAsync` 的 queryGate 查询；`CombinedFlags` 用 `SyntaxKind` switch 且不对 null ModifierList 分配 `new([])`；`DeclarationTransformer.VisitNodeAsync` 对 `KeywordTypeNode` 直接返回；`PropertyAsync` 对无 modifier、无 initializer、非 Reparsed、非 JS 的 keyword 类型属性签名直接返回。 | 分配 **−0.70% / −1.17% / −0.90%**；huge 180.2→178.1 MB。 | 声明转换会为每个变量、参数和类型字面量属性查询「effective flags(Private)」；实际上显式 private 只出现在类成员/构造函数参数，绝大多数查询的答案是 0。关键字类型（`number`/`string` 等）是叶子且无可见性检查，不该走 SubtreeAsync 的上下文保存与 SetDiagnosticContext。 |
| **C** | **EsModuleTransformer 浅遍历、Binder 同步快路与 Scanner 内联**：`EsModuleTransformer.VisitNodeAsync` 在 `RewriteRelativeImportExtensions != true` 时只递归 `SourceFile`/`ModuleDeclaration`/`ModuleBlock`，其余节点直接返回（不再整树下降）；Binder 的 `Each`/`EachChild`/`VisitChildren` 先检查子 `Visit` 返回的 `ValueTask.IsCompletedSuccessfully`，同步完成时直接 `GetResult`，只有真正未完成时切到异步续体；Scanner 的 `Char`/`CodePoint` 改为直接数组索引+内联并 `AggressiveInlining`。 | 分配 −0.12% / +0.02% / +0.03%（时间收益为主：huge 相位 transform **−25%**（117→87 ms）、emit **−14%**（94→81 ms）、total **−5.2%**（483→458 ms）；program/parse −3%）。 | ESM 输出在没有 relative-import 改写时只关心顶层 import/export 和命名空间块，整棵表达式树遍历只是白走；原来每个文件在打印前额外走一遍完整 AST。Binder 的递归同步完成是常态（除深栈强制让出），逐个 async 方法调用会为每个节点构造状态机；快路径只在真正挂起时付异步成本。Scanner 的 ASCII 路径占绝对多数，内联绕过 Rune/span 包装。 |
| **D+M**→**E** | **修饰符覆盖存入紧凑表**：D 先实现「`VariablesAsync` 仅 modifier 变化时返回原 statement，由 `EmitContext.SetModifiersOverride` 提供替换列表，打印机 `ModifiersOf`/`PushModifiers` 读取覆盖」；D 把覆盖塞进 `NodeData`，导致分配 **+0.43% / +0.73% / +0.43%**（每个语句的 NodeData 对象加上字典表开销比克隆还大）。E 立即把 `OmitType`/`OmitInitializer`/`OverrideModifiers` 改为独立的开放寻址紧凑表：`OverrideEntry[] { SyntaxNode? Key; byte Flags; }` + `RefMap<SyntaxNode, NodeList>`，不再为覆盖创建 `NodeData`，并让 `Clone` 传播覆盖。 | D 分配回退 +0.43/+0.73/+0.43%；E 后 **−1.40% / −3.81% / −1.23%**（D+E 合计仍净降，且保住语句克隆消除的时间收益：huge emit 89→81/−9%）。 | D 的教训：不能为了免除一个语法节点克隆就改付一个更大的元数据对象。改用 `(Key, byte)` 紧凑条目后，只有写覆盖的节点付 ~16-24 B，且读路径只做一次开放寻址探测（`Emit(VariableDeclaration)` 一次取回两个 omit 位）。 |
| **F** | **Printer主分发快路径**：`DrainPending` 对精确的 `EndNodeFlag`/`TextSetFlag`/`TextSet|Raw`/`NewLineFlag`/`TrailingSemicolonFlag` 与 `flags == 0 && target is SyntaxNode` 先于多标志级联处理；`BeginNode` 合并两次 `states.TryPeek` 为一次。 | 分配 **+0.02% / 0.00% / +0.06%**（噪声内）；时间未能在本机 G0 下单独分辨，保持输出逐字节一致。 | 打印 token 流以纯文本、节点头、End 标记为主；把它们从长 `if/else if` 级联前面拿出来，减少每 part 的位测试；BeginNode 原本每个节点 peek 栈两次（一次 functionBody、一次 parenthesized），合并后省一次栈探测。这是低风险局部整理，不是本轮主收益。 |
| **G** | **声明可见性查询减遍历与分配**：`Checker.PrecalculateDeclarationEmitVisibilityAsync` 由整棵 AST 遍历改为语句级扫描（只检查顶层/模块块语句中的 CommonJS `exports.x = id`、`ExportAssignment`、`ExportDeclaration` 的具名 specifier；仍对 ExportSpecifier 及其 Name 等节点调用 `BeforeVisibilityNode`，final 修复了安全测试的钩子覆盖）；`VisibilityChanges` 的 Declarations/Files 改为按需创建；`VisibilityQueryAsync` 增加 state 重载，`IsDeclarationVisibleAsync` 用静态 lambda 消除每次调用的闭包；`DeclarationVisible` 用 `ArrayPool<SyntaxNode>` 暂存待标记祖先而非每次 `new List<SyntaxNode>`。 | 分配 **−2.66% / −2.42% / −2.90%**；huge 分配 172.6→168.5 MB、medium 38.3→37.3 MB；huge emit 88→81 ms（相位）。 | 声明发射对每个源文件的可见性预扫描之前只为了找极少数 export 形式就遍历整棵树（huge 4 文件达到 200 万节点），而真正能引入可见性别名的只有语句级 export 形式。`VisibilityChanges` 与 lambda 的分配则与声明数量成正比：每个 `export const` 的 `BindingVisibleAsync` 都会调用 `IsDeclarationVisibleAsync`；读查询不记录任何变更，惰性集合与静态 lambda 把每次查询降到几次栈/引用操作。 |
| **H** | **FlowReachability/Unreachable 同步快路**：`ReachableAsync` 对 `lastFlow` 命中或 flow 不含 Shared/Assignment/Condition/ArrayMutation/Call/BranchLabel/LoopLabel/SwitchClause/ReduceLabel 的简单流做同步返回（查 Unreachable 位），其余才进异步 worker；`ReachableWorkerAsync` 的 reductions 列表改为按需分配（null 直到 BranchLabel/ReduceLabel）；`UnreachableAsync`/`CheckUnreachableAsync` 改为同步 `ValueTask` 包装，常见 reachable 流不经过 async 状态机；`Executable` 的 LINQ `OfType/Any` 改手写循环。 | 分配 **−0.15% / −0.36% / −0.10%**；时间在 G0 噪声内，方向中性偏正（huge 相位 total −0.8%）。 | 顶层声明的流节点绝大多数是简单 Start/Unreachable 链；原实现每次可达性检查都新建 `List<FlowNode>`、进入 `ReachableAsync`→`ReachableWorkerAsync` 两层异步状态机。同步快路径直接返回，只有真正分支/循环流才分配 reductions。 |
| **I** | **解析器调用约定优化**：`Parser.Stack.cs` 的 `ParseStack` 从 `Task.CompletedTask.ConfigureAwait(...)` 改为零分配自定义 awaitable（`IsCompleted => RuntimeHelpers.TryEnsureSufficientExecutionStack()`，仅在栈不足时 `OnCompleted` 调度 `ForceYielding` 续体）；`WithJSDocCore` 在 trivia 不含 PrecedingJSDocComment/PrecedingJSDocWithDeprecated 时同步返回原节点，只有带 JSDoc 标记才进异步慢路径。 | 分配 **+0.03% / 0.00% / +0.04%**（噪声内）；huge 相位 parse **−3.2%**（63→61 ms，ck8 −6.5% 62→58）、program −1.9%（105→103），total **−3.8%**（530→510 ms）；tiny 相位 total −6.5%。 | 解析器每个递归 production 都以 `await ParseStack` 开头，原写法每次都要取 `Task.CompletedTask` 并构造 `ConfiguredTaskAwaitable`/`TaskAwaiter` 再做已完成检查；自定义 awaitable 只做一次栈探测，挂起路径才复用 Task 调度。每条语句结束的 `WithJSDocCore` 对无 JSDoc 的普通语句本可以直接返回，却每次都进入 async ValueTask。 |
| **final** | 修复声明可见性预扫描的钩子覆盖（见 §1 第 5 条），重建 `built/r109-final`（sha `e99b2651a5…`，29,394,432 B），重跑 15 夹具/增量/safety/架构与全部最终测量。 | 分配与 I 一致（曲线 final 差 ≤0.04%）。 | 恢复安全测试/探针依赖的节点钩子调用顺序语义；benchmark 路径无额外成本。 |

### 为什么收益集中在这些方向

- **A/E 是本轮最大头（−3.9%/−6.3%/−2.3% + −1.4%/−3.8%/−1.2%）**：直接去掉「按声明数量」增长的克隆/元数据对象；这正是 huge-file（16,384 个 `export const`）与 medium/declarations（每文件数百个同构声明）的线性成本。huge-file 分配从 r108 的 192.3 MB 降到 167.8 MB，直接带动 GC 暂停与 RSS 下降（huge RSS −11.8%）。
- **G 次之（−2.7%/−2.4%/−2.9%）**：全树可见性预扫描与每声明 Lambda/集合分配是「按文件/按声明」固定成本，改成语句级扫描与惰性集合后同比例消失。r109 的 total 时间收益在 huge 上显著（对 r108 配对 0.913、RSS 197.2→173.9 MiB），在 medium 上分配和 RSS 明确下降（−8.2% 分配、−5.3% RSS），但端到端时间 CI 仍含 1（并行调度与噪声覆盖了单线程收益）。
- **C/I 主要改善时间而非分配**：EsModule 浅遍历对 huge 的 transform/emit 时序收益大（−25%/−14%），Parser awaitable 让 parse/program 小幅下降；这些不改变分配量级，属于指令/调度路径优化。
- **D 的反例**：为了消除克隆而引入更大元数据对象，导致分配回退；改为紧凑表后才转正。说明「减少克隆」必须连同元数据成本一起计量，不能只看 MemberwiseClone 消失。

## 4. 优化曲线：确定性分配逐轮下降

数据源：`built/perf-r109/curve-alloc-r109.json`（每个二进制 × 3 夹具 × 2 轮交替，取较小值）。单位 MB（10^6 B），括号内为该轮相对上一轮（medium / huge-file / declarations）。

| 轮次 | medium | huge-file | declarations | 相对上一轮 |
| --- | ---: | ---: | ---: | --- |
| r108-final | 40.623 | 192.293 | 37.037 | 基线 |
| A | 39.030 | 180.219 | 36.187 | −3.92% / −6.28% / −2.30% |
| B | 38.757 | 178.118 | 35.862 | −0.70% / −1.17% / −0.90% |
| C | 38.711 | 178.154 | 35.874 | −0.12% / +0.02% / +0.03% |
| D | 38.878 | 179.461 | 36.029 | +0.43% / +0.73% / +0.43% |
| E | 38.332 | 172.624 | 35.588 | −1.40% / −3.81% / −1.23% |
| F | 38.340 | 172.626 | 35.608 | +0.02% / 0.00% / +0.06% |
| G | 37.322 | 168.452 | 34.577 | −2.66% / −2.42% / −2.90% |
| H | 37.267 | 167.848 | 34.543 | −0.15% / −0.36% / −0.10% |
| I | 37.277 | 167.841 | 34.558 | +0.03% / 0.00% / +0.04% |
| **r109-final** | **37.279** | **167.824** | **34.545** | +0.01% / −0.01% / −0.04% |
| **累计（对 r108）** | **−8.23%** | **−12.73%** | **−6.73%** | |

正式分配门禁口径（`--checkers 1`，`--extendedDiagnostics`，全新夹具副本，3 次交替中位）：见 §1 第 1 条表格与 `built/perf-r109/alloc-r109.json`。

## 5. 最终性能对比

### 5.1 r109-final 对 r108-final（15 对，`--server-gc`）

原始：`built/perf-r109/AB-final-vs-r108-final/summary.json`；控制组 p95 **26.21%**，未过 G0。比值为「after(r109) ÷ before(r108)」，<1 表示更快。

| 负载 | r108 ms | r109 ms | r109/r108 [95% CI] | RSS r108→r109 MiB |
| --- | ---: | ---: | --- | ---: |
| version | 62.25 | 62.31 | 1.001 [0.968, 1.063] | 12.4→12.5 |
| empty-project | 69.38 | 68.65 | 0.990 [0.943, 1.033] | 16.7→16.7 |
| small-first-diagnostic | 78.28 | 78.28 | 1.000 [0.981, 1.039] | 22.5→22.6 |
| medium | 129.13 | 123.80 | 0.959 [0.910, 1.019] | 60.6→57.4 |
| declarations | 107.26 | 107.25 | 1.000 [0.954, 1.039] | 57.4→55.1 |
| tiny-files | 311.10 | 314.00 | 1.009 [0.982, 1.038] | 50.8→50.4 |
| huge-file | 417.97 | 381.80 | **0.913 [0.875, 0.931]** | **197.2→173.9** |
| host-paths | 82.37 | 81.77 | 0.993 [0.955, 1.047] | 23.7→23.8 |
| tiny-files-noemit | 121.32 | 120.53 | 0.994 [0.974, 1.069] | 40.1→40.1 |
| tiny-files-noemit-on-error | 318.71 | 320.33 | 1.005 [0.988, 1.020] | 57.6→57.1 |
| tiny-files-incremental-edit | 324.09 | 325.71 | 1.005 [0.963, 1.024] | 55.0→54.6 |
| medium-checkers-1 | 147.12 | 148.56 | 1.010 [0.984, 1.100] | 58.0→54.8 |
| medium-checkers-2 | 138.29 | 137.58 | 0.995 [0.919, 1.012] | 58.5→55.4 |
| medium-checkers-4 | 135.17 | 132.81 | 0.983 [0.943, 1.030] | 58.9→55.8 |
| medium-checkers-8 | 123.80 | 122.32 | 0.988 [0.928, 1.065] | 60.6→57.4 |
| medium-256m-heap-setting | 130.69 | 127.45 | 0.975 [0.946, 1.028] | 57.2→53.3 |
| project-references-clean | 92.42 | 97.44 | 1.054 [0.990, 1.090] | 25.8→25.9 |
| project-references-noop | 67.35 | 67.66 | 1.005 [0.971, 1.017] | 15.5→15.5 |
| project-references-implementation | 79.33 | 79.09 | 0.997 [0.981, 1.021] | 23.7→23.8 |
| project-references-declaration | 94.19 | 88.37 | 0.938 [0.929, 1.002] | 26.7→26.7 |
| project-references-config | 77.86 | 77.99 | 1.002 [0.986, 1.118] | 23.3→23.4 |
| project-references-package | 84.43 | 84.13 | 0.996 [0.987, 1.017] | 24.5→24.6 |

21 项 geomean（不含 `tiny-files-incremental-edit`）：**0.9904（−0.96%）**；启动 0.9968、medium 族 0.9869、tiny-files 族 1.0026、project-references 0.9981；RSS 配对几何平均 **0.9760**。huge-file 的 0.913 显著，medium 族 0.9869 与 medium 0.959 方向一致但 CI 仍含 1；分配下降是确定的，墙钟在 G0 噪声下只在 huge 上稳定过关。

### 5.2 r109-final 对 tsrs PGO（15 对，`--server-gc`）

原始：`built/perf-r109/AB-final-vs-tsrs-pgo/summary.json`；控制组 p95 **35.97%**，未过 G0，只作方向。比值为「本仓 ÷ tsrs」，CI 为配对 bootstrap 95%（已取倒数）。

| 负载 | 本仓 ms | tsrs ms | 本仓/tsrs [95% CI] | 峰值 RSS 本仓/tsrs MiB |
| --- | ---: | ---: | --- | ---: |
| version | 60.84 | 52.19 | 1.166 [1.129, 1.197] | 12.4 / 5.3 |
| empty-project | 66.42 | 56.12 | 1.183 [1.118, 1.351] | 16.7 / 8.8 |
| small-first-diagnostic | 74.89 | 56.36 | 1.329 [1.290, 1.416] | 22.6 / 12.9 |
| medium | 120.89 | 93.79 | 1.289 [1.228, 1.334] | 57.4 / 28.4 |
| declarations | 112.87 | 91.27 | 1.237 [1.210, 1.308] | 55.1 / 26.4 |
| tiny-files | 337.48 | 284.38 | 1.187 [1.148, 1.257] | 50.3 / 37.1 |
| huge-file | 415.60 | 252.75 | 1.644 [1.535, 1.658] | 173.9 / 87.1 |
| host-paths | 91.50 | 64.76 | 1.413 [1.324, 1.486] | 23.8 / 13.4 |
| tiny-files-noemit | 119.09 | 122.25 | **0.974 [0.941, 1.009]** | 40.0 / 20.1 |
| tiny-files-noemit-on-error | 302.03 | 255.65 | 1.181 [1.152, 1.208] | 56.9 / 37.4 |
| tiny-files-incremental-edit* | 321.01 | 291.05 | 1.103 [1.048, 1.166] | 54.4 / 39.0 |
| medium-checkers-1 | 158.71 | 99.27 | 1.599 [1.531, 1.670] | 54.8 / 26.1 |
| medium-checkers-2 | 131.28 | 93.06 | 1.411 [1.393, 1.453] | 55.3 / 27.6 |
| medium-checkers-4 | 120.70 | 90.21 | 1.338 [1.306, 1.426] | 55.8 / 28.4 |
| medium-checkers-8 | 120.01 | 92.19 | 1.302 [1.264, 1.443] | 57.4 / 30.4 |
| medium-256m-heap-setting | 125.30 | 95.88 | 1.307 [1.259, 1.406] | 57.4 / 28.4 |
| project-references-clean | 85.82 | 64.11 | 1.339 [1.299, 1.437] | 25.9 / 16.1 |
| project-references-noop | 66.64 | 54.87 | 1.215 [1.183, 1.258] | 15.5 / 6.7 |
| project-references-implementation | 78.98 | 61.36 | 1.287 [1.260, 1.322] | 23.7 / 15.4 |
| project-references-declaration | 87.21 | 64.32 | 1.356 [1.314, 1.434] | 26.7 / 16.5 |
| project-references-config | 77.69 | 60.63 | 1.281 [1.258, 1.320] | 23.3 / 15.3 |
| project-references-package | 92.14 | 67.40 | 1.367 [1.351, 1.459] | 24.6 / 15.2 |

*历史口径的 21 项 geomean 不含 `tiny-files-incremental-edit`。

| 分组 | r109 geomean | r108 批1/批2 |
| --- | ---: | ---: |
| 启动 3 项 | 1.2238 | 1.2438 / 1.2474 |
| medium 族 7 项 | 1.3502 | 1.3535 / 1.3479 |
| tiny-files 族 3 项 | 1.1095 | 1.1098 / 1.1267 |
| project-references 6 项 | 1.3063 | 1.3178 / 1.3164 |
| **全部 21 项** | **1.2973** | **1.3082 / 1.3106** |

**注意**：本批机器外部负载高于 r108 批（tsrs huge 绝对耗时 252.75 ms vs r108 批 229 ms），控制组 p95 35.97%；1.2973 只作方向性参考，不能与 1.3082/1.3106 作精确跨批差。同批 r109 vs r108 配对（0.9904，huge 0.913）和确定性分配（r109 对 r108 −8.2%/−12.7%/−6.8%）是收益的强证据。

## 6. 门禁与测量限制

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r109-final） | `BYTECHECK-OK (r93-base-all-rebuild == r109-final2-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r109-final2-inc)` |
| safety 96 flags | **96/96 pass**，content-mappers exit 0，`SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（3 次交替中位） | 对 r93 −46.60% / −50.54% / −38.76%；对 r108 −8.20% / −12.73% / −6.84% |
| 21 项 geomean（对 r108） | 0.9904（−0.96%，控制组 p95 26.21%） |
| 21 项 geomean（对 tsrs PGO） | 1.2973（控制组 p95 35.97%） |

**限制**：

1. **G0 未过**：本轮配对控制组 p95 26.21%/35.97%，端到端耗时只作方向；确定性分配、RSS 下降与 15 夹具逐字节为强证据。
2. **剩余差距**：check 相位仍约 7 倍于 tsrs（huge ~200-230 ms vs ~30 ms，medium ~45-50 vs ~6 ms，内部诊断口径）；huge 的 Program/Parse/Bind 仍约 95 vs 27 ms；打印/转换虽大幅削减克隆，但 `DrainPending`/`BeginNode`/`Scanner`/`Binder` 仍是自耗时前列；RSS 仍是对 tsrs 的 1.84 倍（huge 173.9 vs 87.1 MiB、medium 57.4 vs 28.4 MiB）。剩余项需要跨模块结构改造：类型对象/匿名对象字面量的表示与复用、checker 关系/流层的异步与缓存结构、Parser/Binder 的迭代化与共享、NativeAOT 堆与启动形态。
3. **停止条件**：r108 与 r109 已覆盖打印器、转换克隆、声明可见性、checker 元数据/可达性、parser awaitable、binder 遍历、scanner、EsModule 遍历与分配元数据等局部方向，r109 在确定性分配上把相对 r93 的 medium/huge/declarations 降幅推进到 −46.6%/−50.5%/−38.8%；再往下只剩高风险的表示层/异步层/对象模型重构（r90 期表示层已关闭，r06~r30 大量否决在 ledger），在无安静测量窗口和用户裁决前，单点低风险优化收益已低于噪声下限，故在 r109-final 收口。
4. **历史限制**：25 夹具历史脚本/夹具集仍缺失（以 15/15 `--all` 门禁替代）；r108/r109 改动、报告与图表均未提交/未推送；tsrs PGO 为本地重建二进制。

## 7. 图表

图表位于 `docs/charts/r109/`（SVG 矢量，总览 `docs/charts/r109/index.html`）：

- [optimization-curve.svg](charts/r109/optimization-curve.svg)：**r109 优化曲线**，确定性分配逐轮归一化（r108=100），含每轮 Δ%
- [ratio-vs-tsrs.svg](charts/r109/ratio-vs-tsrs.svg)：22 负载本仓 ÷ tsrs PGO 比值（分组着色，1.0 / 1.15 参考线）
- [duration-vs-tsrs.svg](charts/r109/duration-vs-tsrs.svg)：22 负载绝对耗时并列
- [geomean-history.svg](charts/r109/geomean-history.svg)：r92 → r93 → r105/r106 → r107 → r108 → r109 的 21 项 geomean 趋势
- [vs-r108.svg](charts/r109/vs-r108.svg)：r109-final 对 r108-final 比值与 95% CI
- [rss-vs-tsrs.svg](charts/r109/rss-vs-tsrs.svg)：峰值 RSS 对比
- [alloc-vs-r93.svg](charts/r109/alloc-vs-r93.svg)：确定性分配 r93 / r108 / r109 对比

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r109-final
cd /c/ai/projects/typescript-csharp
# 门禁
node csharp/tools/perf-verify.mjs --label r109-final2-all --binary built/r109-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r109-final2-inc --binary built/r109-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
# 确定性分配与逐轮曲线
node .ai/scratch/r109-alloc.mjs
node .ai/scratch/r109-curve.mjs
# 配对测量
node .ai/scratch/r109-pkg.mjs r109-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r108/manifest-r108-final.json \
  --manifest built/perf-r109/manifest-r109-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r109/AB-final-vs-r108-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r109-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r109/AB-final-vs-tsrs-pgo
# 图表
node .ai/scratch/r109-charts.mjs
```
