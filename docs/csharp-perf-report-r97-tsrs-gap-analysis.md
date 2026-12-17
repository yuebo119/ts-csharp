# r97：对标 tsrs 的全流程分块差距分析与结构性优化

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r97 ｜ 主题: beat-tsrs-gap-analysis / copy-elimination
> 基线：r96-final（分支 `perf/r95-extreme`，提交 `9c76277`）；对照实现：`oxc-project/tsrs@3779050`（证据见 `docs/csharp-perf-report-r92-tsrs-latest.md`）。
> 本轮只按“行为等价先于性能”工作：先过 10 夹具逐字节、safety 96 flags、架构门禁，再用确定性分配与配对采样判读收益。当前机器负载高（控制组 p95 43.31%），行级耗时只作方向参考。

## 1. 结论

1. **已交付 r97 结构性优化 8 组**：解析器 `NodeBuilder` 池化并精确移交、`StructuredMembers.SetCoreAsync` 单数组双端直填、打印器 `Push` 固定参数重载消除 `InlineArray<Part>` 拷贝、`VariableDeclarationNode`/`TypeOperatorNode` 直接入栈与静态文本、打印器文件/块/类/枚举/元组等容器直推、`CollectAssignmentsAsync` 复用工作栈并把诊断上下文移入匹配分支、`FromModifierFlags` 去 LINQ、打印器栈预置容量，以及解析器变量声明/联合类型列表数组化。
2. **确定性分配继续下降**（同口径 AOT，`--checkers 1 --diagnostics`，Types/Symbols/Instantiations 全等）：

| 夹具 | r96-final | r97-final | 变化 | 对 r93 回退基线 |
| --- | ---: | ---: | ---: | ---: |
| medium | 53,900,840 B | **49,720,368 B** | **−7.76%** | −28.73%（69,761,424 B） |
| huge-file | 282,746,424 B | **267,483,368 B** | **−5.40%** | −21.16%（339,260,648 B） |

   `CLR managed bytes`（存活相关口径）：medium 15,775,144 → 15,703,392 B（−0.46%），huge-file 105,878,968 → 85,012,056 B（−19.71%）。分阶段看，medium 的 `Alloc print (summed)` 21,479,544 → 17,400,264 B（−18.99%）、`Alloc transform (summed)` 18,058,064 → 14,570,072 B（−19.32%）、`Alloc emit (summed)` 24,315,280 → 20,327,232 B（−16.40%）；Check 基本持平（15,993,944 → 16,004,224 B）。`Alloc parse (summed)` 受并行解析线程交错影响，不作为判据，以进程总量为准。
3. **峰值 RSS 稳定下降**（官方 harness 9 对）：medium 73.80 → 69.68 MiB（−5.6%）、declarations 66.59 → 63.51 MiB（−4.6%）、huge-file 282.53 → 267.80 MiB（−5.2%）、medium-checkers-1 70.89 → 66.73 MiB（−5.9%）、version 12.45 → 12.43 MiB、tiny-files-noemit 40.53 → 40.36 MiB（−0.4%）。
4. **门禁全绿**：Release 构建 0 警告 0 错误；AOT 10 夹具 `BYTECHECK-OK (r93-base-fixed == r97-final)`；safety 95/96（唯一 `--npm-process-safety` 属于文档基线）且 content-mappers exit 0（`SUITE-OK`）；架构门禁 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
5. **仍未全面超越 tsrs**：本轮没有在安静窗口重测 21 负载对 tsrs PGO 的 geomean（r93 锚点 1.4189，追平仍需总体再降约 29.5%）。本轮 harness 耗时（9 对，控制组 p95 43.31%）中位比方向为 medium 0.966、huge-file 0.949、declarations 1.026、medium-checkers-1 1.005，所有配对 CI 均含 1.0，不能宣告耗时收益；本轮可确定宣告的是分配、RSS 与门禁等价。
6. **对差距的结构判断不变**：tsrs 在本机上的优势主要来自表示层与构建形态（紧凑句柄/arena、PGO+BOLT、32 位/非 GC 布局），不是可以逐行照抄的算法；本仓下一批可落地的空间集中在 Check 的克隆/类型判定常数、打印器剩余容器/部件与声明转换的列表拷贝，以及仍需 G0 安静窗口才能裁决的 emit 流水线。r90 表示层重写线继续受既有用户裁决约束，不在本轮重开。

## 2. 与 tsrs 的量化差距（现有证据）

### 2.1 端到端差距

r93 最终 21 负载对 tsrs PGO 同批配对（15 对，控制组 p95 39.87%）：

| 分组 | 项数 | 本仓/tsrs geomean | 主要差距 |
| --- | ---: | ---: | --- |
| 启动（version、empty-project、small-first-diagnostic） | 3 | 1.2706 | NativeAOT 运行时初始化、镜像与 lib 外置 |
| medium 族 | 7 | 1.5607 | 单 checker 每操作常数、emit/print 与检查 |
| tiny-files 族 | 3 | 1.1063 | 已接近，tiny-files-noemit 的 CI 含 1.0 |
| project-references | 6 | 1.4388 | 每工程固定成本与项目图构图 |
| 全部 21 项 | 21 | **1.4189** | 追平需总体再降约 29.5% |

代表性对比：`medium-checkers-1` 本仓/tsrs 为 2.403（r94 方案表），`huge-file` 本仓快 2.409 倍，`version` 为 1.171。峰值内存约 2～4 倍（r92：medium 88.8 vs 28.4 MiB、huge 331.4 vs 81.1 MiB；r97 已把本仓 medium/huge RSS 再压低 5%～6%）。

单 checker 相位取证（r92 普通 Release 臂，仅作结构定位）：Check time 0.073 s 对 tsrs 0.010 s，Emit time 0.147 s 对 0.026 s，Total time 0.275 s 对 0.059 s；Types 3273 对 3212、Instantiations 2 对 2，说明算法工作量接近，差距落在每操作常数与发射实现。

### 2.2 tsrs 侧可核实的机制来源

从 `built/refs/tsrs/notes/` 与 `docs/` 提取的、与本仓分块直接对应的数据：

| 机制 | tsrs 证据 | 对本仓的可迁移性 |
| --- | --- | --- |
| 解析低分配与指令削减 | `notes/perf-parse.md`：bench 每轮指令 18.95→14.54 G（−23.5%）、堆分配 11.40M→1.22M（−89%） | 部分可学：本仓已有零拷贝 `Utf8String`；本轮做 NodeBuilder 缓冲池与列表数组化，仍可继续减少 parser 剩余 List 与 scanner 常数 |
| emit 流水线与死工作消除 | `notes/perf-emit.md`：38k 文件 codebase emit 6.77→3.70 s、指令 −14.6%；emit 本体分解为写文件 9.4 CPU-s、转换 12.9 s、打印 4.0 s；声明模块说明符生成 4.8 s 是转换大项 | 可迁移到 C2（print/write worker）与 N5（声明 emit 死工作），但本仓 G0 噪声未过且需拆分 `FileEmitter` |
| checker 工作普查 | `notes/perf-checker-algorithms.md`：union 构造 9.3%、indexed access 12.5%、flow 3.9%、泛型调用重复推断约 8%、conditional 2.6～4.7% | 重复类缓存（infer/union/flow）已被本仓 r40/r42 探针关闭；剩余是每操作常数与访问模式，不能照搬 |
| 重文件与调度 | `notes/perf-heavy-files.md`：最重文件决定 check 阶段结束；多数是算法必要工作或每 checker 重复 | 本仓 r52 测得关键路径由 `proto.ts` 单文件决定，r56 证明 checker 数与端到端非单调，调度线已关闭 |
| checker 默认数 | `notes/perf-default-checkers-16.md`：16 vCPU 上 8→16 checker 使 7 工程快 16～38%，峰值内存涨 8～30% | 本仓 r56 在 16C/32T 上 `--checkers 16` 使 medium 确定退化 +3.0%，默认 8 保留；不能直接照搬 |
| 构建形态 | 文档记录 PGO −13.5% 指令、Linux BOLT −2.7～3.2%、32 位句柄 −14～15% 峰值但 +6.5% 指令 | NativeAOT 无静态 PGO 支持；arena/压缩句柄/表示层全量重写受 r90 裁决与既有否决约束，不在本轮重开 |
| 内存与分配 | `notes/mem-*.md`：arena、leaf region、32 位句柄等 | 本仓 no-GC region、arena、TypeStore 切片均有实测否决；只吸收不改变语义的局部去拷贝/去分配 |

## 3. 端到端流程拆解

按源码实际执行顺序拆为 **8 个一级阶段、49 个可独立度量的细块**。每块标注：已优化（可追溯到轮次/提交或本轮）、未优化/剩余空间、已关闭约束（不重开）。

### 3.1 A 启动、CLI 与配置（A1～A5）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| A1 | 运行时初始化与镜像加载 | NativeAOT 单文件、Server GC 编译期启用 + DATAS 关闭（r18）；r94 取证 `--version` 本仓约 90 ms 对 Go 80 ms、`cmd.exe /c echo` 61 ms，属平台启动地板 | 镜像裁剪、ILC 特征开关与静态初始化器拆分的空间未定量；`InitHelpers.CallClassConstructor` 在 medium 采样中出现约 0.43%（含 `OptionDefinitions..cctor` 单样本），候选但需探针 |
| A2 | CLI 参数解析与 version/help 快路径 | r93 C7：精确 `--version`/`-v` 在构造命令前返回（提交 `5a2e0bc`），31 对中位比 1.062；rc2 bootstrap 与选项表已存在 | 其余启动负载（`--help`、empty-project）仍构造命令对象；Main 内对象仪式约 5 ms、预期 1～2 ms（r92 §4） |
| A3 | tsconfig 解析与 extends 链 | 已有 JsonStrings/OptionDefinitions/ConfigParser；r58 修 config 相位三因子，tiny-files/host-paths 大幅下降 | 配置 JSON 解析与扩展链每工程成本仍未单独画像；与 tsrs 的配置常数量级未知（需夹具） |
| A4 | 文件模式匹配与 include/exclude 归一化 | r58 `FilePattern.Matches` 零分配 span 枚举 + 双缓冲 NFA；SelectFiles 后处理 O(n²)→O(n)（`ConfigParser`） | 嵌套目录深树的 glob 仍有性能面，但 r58 后 host-paths 已接近启动地板；不再作为主项 |
| A5 | 项目引用配置收集 | r93 C3：`ProjectBuilder` 已解析 config 注入 `ProjectReferences`，20 工程构图 31 对中位比 0.4421 | 标准两工程 pr 族端到端 CI 含 1.0；大图多工程成本仍有空间但需大工程夹具验证 |

### 3.2 B Program 与模块图（B1～B6）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| B1 | 根文件读取与源码解码 | `Wtf8.DecodeString` ASCII 快路径（r32 S2）、`ReadAllBytes` + `SourceText`；读取占 parse 阶段内固定成本 | 文件读取与小文件批量读取的 I/O 往返（r50/r51 后目录/文件探测已压到信息下限）；非 ASCII 解码剩余量低 |
| B2 | 模块解析（node_modules、package.json、exports/imports、paths） | r50 解析并行化（`PrepareAsync` 并发启动导入解析，按发现序应用；Program 中位 0.442→0.284 s，Total −15.3%）；r51 存在性缓存（文件系统调用 3,080→623） | 单次解析路径的 `ModuleResolver` 每候选构造、JSON 解析与条件匹配尚未逐函数画像；热门大图工程可测但标准 21 负载收益已薄 |
| B3 | parse/bind/resolve 并发编排 | `TSHARP_PARSE_CONCURRENCY` 默认 4（r32 S1）；r50 拆 resolveSlots 与 parseSlots 避免循环等待；r51 后 Program 约 0.17～0.28 s 主要等 Prepared | 串行发布循环已证明只占约 2 ms（r55）；加并发在 r55 中导致求和膨胀与墙钟不降；调度轴按既有结论不再重开 |
| B4 | lib/@types 自动引入 | 单工程 L4 lib 预绑定已关闭（反序列化成本吃掉收益）；r93 C4 在 build 生命周期内复用 library parse+bind（20 工程构图 31 对 0.7834） | 单工程仍每次解析/绑定 lib；恢复前置是低成本预绑定格式或跨进程缓存，当前无收益证据 |
| B5 | 项目引用图构建与构建模式 | r93 C3/C4 已落地；r28 F1 emit 复用诊断期 checker 池；r50/r51 解析缓存 | C5 module-specifier exports memo 需要 exports-heavy 夹具与条件/根路径键覆盖；N5 声明 emit 死工作需本仓 profile；当前不立项 |
| B6 | 图诊断、文件列表与 `--listFiles`/JSON 输出 | 10 夹具门禁含 tiny512/small3 的 `--listFiles` stdout 校验；`--traceResolution` 逐字节对拍（r50/r51） | 图诊断排序/去重与 `--explainFiles` 等冷路径未单列优化；收益低于噪声 |

### 3.3 C 词法与语法解析（C1～C6）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| C1 | Scanner 主循环与字符分派 | `SearchValues` 字符集合（r20/r30）、零拷贝 `Utf8String` 视图、JSDoc tag 单遍检测（r32 P3-2）；r97 采样中 Scanner.Scan 约 1.38% | `Scan` 自约 1.38% + `ScanIdentifier` 0.39% + `ScanNumber` 0.33%，合计约 2.1% CPU 样本；可做 ASCII 快路径/分支顺序微调，但需独立微基准，预期端到端小于 1% |
| C2 | 标识符、数字、正则与模板字面量扫描 | `Scanner` 已复用单实例（r34 F5）；`NumberText` 与 `TokenFacts` 有静态缓存 | `Number.TryParseNumber` 曾在旧采样出现，但已移出热点；新扫描器优化候选需以热点轮次触发 |
| C3 | Parser 递归下降主链 | `ParseStack` 仅在栈空间不足时让出；同步快路径 `RunParse`；r96 已修 2 处跨 await 的列表枚举 | 递归解析器单个节点常数仍占 parse 主体；语法错误恢复分支未单独优化 |
| C4 | Parser 列表构建（NodeList） | r96：`NodeList` 增加显式 count 与 `Parser.NodeBuilder` 数组移交，消除逐列表 `List.ToArray`；r97：`NodeBuilder` 改 `ArrayPool` 缓冲 + 精确移交，消除中间 `Array.Resize`（采样 11.6%→消失），并把 `VariableDeclarationsCore`、`UnionTypeCore` 改用 NodeBuilder | **剩余空间**：`NodeBuilder.Detach` 精确拷贝在 r97 采样仍占约 8.1%；可选方案是容量接近时移交缓冲（省拷贝但提高 AST 数组尾随内存），需在 medium/huge 上做内存-耗时权衡实验。Parser 仍有 `SwitchCore`、`HeritageCore`、`ParseFileCore`、JSX、模板 spans、Reparse、ModifiersCore 等 List + ToArray 点，全部可复用 NodeBuilder |
| C5 | 错误恢复、重解析与 JSX/JSDoc 解析 | r96 修 `VisitListAsync` 跨 await 循环；JSDoc 解析与错误恢复夹具（errdense、comment-shapes）逐字节通过 | `Parser.Reparse.cs` 仍用 `List<SyntaxNode>` 与 LINQ；错误密集场景占端到端比例低，作为低优先级 |
| C6 | 解析诊断与 `TokenFacts` 查表 | `TokenFacts.FromText` 静态表；r97 新增 `Utf8Literals` 操作符文本静态量 | `TokenFacts.FromText` 仍占约 0.23% 样本；可做首字节/长度分派但收益小 |

### 3.4 D 绑定 Binder（D1～D4）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| D1 | 符号声明与声明表登记 | `Binding.Symbol` 身份哈希用 `Id`（r95）；`SymbolTable` 小表内联 Entry、大表 Dictionary（r35）；r97 保持语义 | 采样中 Binder.Declare 约 0.30%、`EachChild` 0.58%、`Visit` 0.53%；`SymbolTable.GetValueRefOrAddDefault` 的 Array/Resize 仍有约 0.4～0.5%，可考虑小表初始容量与增长策略 |
| D2 | 作用域、locals 与 SymbolTable 扩容 | r35 W2 统一 `SymbolTable`；r95 `SymbolTable` 结构枚举器避免 boxed `IReadOnlyDictionary` 状态机 | 小表 Entry[] 从 0 起按 `Array.Resize` 增长，可改为池/预设容量；需先量化表大小分布 |
| D3 | 模块导入导出与 CommonJS 指标 | 身份比较器集中替换（r95 `Binder`/`CheckerSymbols`/`ModuleExports` 等）；`SymbolTable` 具体表枚举（r96） | `ModuleExports.ResolveAsync` 的 KeyCollection 枚举与 `Dictionary.AddRange` 拷贝曾出现在 0.4～0.5% 调用链；可改为具体表结构枚举 |
| D4 | 树遍历、父指针与绑定状态清理 | `SyntaxNode` 线程局部块编号身份哈希（r95）；父指针和子节点数组按 AST 形态生成 | `Binder.EachChild`/`VisitChildren` 的 child 分派仍靠节点类型判断；与 rewriter 一样可评估 `SyntaxKind` 跳转表，但需逐字节与 safety 双验 |

### 3.5 E 检查 Checker（E1～E11）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| E1 | Checker 池、分区、构造与合并 | `CheckerPool` 复用诊断期 checker（r28 F1）；r52 证关键分区由 `proto.ts` 单文件决定、利用率 48～51%；r56 否决提高 checker 数（medium +3.0%）；类型检查并发不重开 | 检查相位仍是端到端主项（本轮 fresh trace 样本 36.46%）；单 checker 每操作常数是最大结构性差距 |
| E2 | 单文件检查驱动与声明扫描 | `CheckSourceFileAsync`/`CheckSourceElementAsync`；分区作用域；r52 语句级归因已定位 `proto.ts` 单别名 | 每文件固定成本（checkConstruct/globalMerge 等约数毫秒）与每节点 `CastHelpers` 类型判定；可用 profile-first 的局部替代，但无单个大项 |
| E3 | 符号类型与变量/函数声明 | r95 去除多段 LINQ 与身份哈希热路径；`SymbolTypes.VariableAsync` 采样约 0.34%；`Checker.CheckedFunctionTypeWorkerAsync` 栈池化（r96） | `BaseTypes.GetAsync` 在样本中单点约 0.42%、`ExpressionContexts.ConstAsync/MutableAsync` 约 0.8%、`CastHelpers` 合计约 5.8%；候选为先做类型判定去 `is` 链与缓存查询顺序，不动表示层 |
| E4 | 结构化成员表（接口/类/对象类型） | r97：`StructuredMembers.SetCoreAsync` 由两份 `List<Symbol>` + `CopyTo` 改为单数组双端直填 + `Span` 排序，消除 `List.CopyTo`/`Array.Copy` 热点（r96 采样合计约 7%） | 若 `NamedAsync` 过滤成员导致 compaction，会在少数表上多一次 `Array.Resize`；可后续用池化/精确估算去掉。`InstantiateTableAsync`、`Inherit` 与 `Concatenate` 仍有 List/数组分配 |
| E5 | 关系引擎（Related/Recursive/缓存） | `RelationKey` 16 字节打包（r96，30+30 位 id+2 位状态）、`ValueTask<RelationKey> CreateKeyAsync`、`PackedMap`/`Relation` `in` 参数；r95 身份哈希与 `RefMap`；关系定向 56/27/10/57 断言通过 | 关系引擎仍占检查线程时间最大块（r48/r49 记录 1.2～1.5 s 级）；表3 约束：触碰布局敏感重写需隔离巨文件批次。可做的安全小项：缓存键查找去重、`RefMap` 探测链与 `PackedMap` 容量增长 |
| E6 | 联合/交集代数 | r45 单逆序双段归并、r48 多段归并（比较次数 −50.9%、端到端两批 CI 排除 1.0）、r93 N1 primitive-union membership mask（300×256 交集负载 31 对 0.6366、分配 −6.6%） | 大 union/交集仍依赖 `TypeOrder.Compare` 与 `AddUnionTypes` 分配；r46 已否决 NamedUnions 复用/缓冲池化路径（递归阻碍），不重开同一提案 |
| E7 | mapped/conditional/indexed/tuple 类型 | r93 N3 tuple spread 批量拷贝；IndexedTypes.simplified 全量 memo 已有；N2 OrderedArray、N8 facts 已回退；N6/N7 研究项 | `proto.ts` 的 `APIResponse` 单别名仍可占单文件检查绝大部分（r41/r52）；N6/N7 会改 TS2589 计数或符号身份，默认关闭；没有新证据不启动 |
| E8 | 控制流分析 Flow | loop 缓存 + 每节点入口缓存 `CachedFlowExpressionAsync`；r40 探针重访 23.3%，flow 家族 3.9%，无证据表明可迁移 tsrs flow memo | `FlowTypes.StableAsync` 在 trace 的 inclusive 中出现（约 15.6% 在旧 trace，含嵌套类型）；可针对 `StableAsync` 内部同步快路径做局部去分配，不能重开 flow memo |
| E9 | 表达式、对象/数组字面量、上下文类型 | r34 字面量上下文优化、r61 `ExpressionContexts` 帧/池、r63 字面量形状；r95 手写数组栈 + 同步 `CachedFrame`；r96 `k` 字面量/对象属性上下文 | `ObjectLiterals.CreateLiteralAsync`、`ExpressionContexts.GetAsync`、`ArrayLiterals.CreateArrayLiteralAsync` 各约 0.3～0.5% 样本；可继续做逐函数局部去分配/去 `CastHelpers`，需热点轮次触发 |
| E10 | 泛型推断、实例化与条件判断 | `TypeInstantiation` 计数和 `simplified` 缓存；r42 证本仓 infer walk 短（平均 2.7～4.1 步、纯净重复 0%），infer memo 不立项；r93 单检查器配置保留 | `PrecalculateDeclarationEmitVisibilityAsync`、`CheckedFunctionTypeWorkerAsync` 的小对象/闭包仍出现；泛型缓存命中率已由 r40/r42 关闭，重开需新数据 |
| E11 | 诊断、可见性、全局合并与预计算 | 诊断线由 r28 F2～F5 收尾；r94 诊断探针表已入库；r97 `CollectAssignmentsAsync` 去掉每节点上下文闭包并复用遍历栈 | `Checker.PrecalculateDeclarationEmitVisibilityAsync` 的 `Stack<SyntaxNode>` 与闭包样本约 0.25～0.3%；r97 后 `CollectAssignmentsAsync` 仍有可选优化：对所有非 JS 文件是否可基于语义条件提前跳过，需要单独等价性证明（不改默认） |

### 3.6 F 转换 Transform（F1～F6）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| F1 | 源文件特性扫描（SourceFeatures） | `SourceFeatures.Scan` 单次扫描；r93 C6 单次特性扫描实测 huge 0.997 已回退 | 该块已做为已回退项，不再单独提案；保留为 transform 固定成本 |
| F2 | 类型擦除（TypeEraser） | `SyntaxRewriter.VisitListAsync` 数组化（r96）；r97 进一步减少节点 Emit/Clone 路径的临时对象 | `MemberwiseClone` 4.4～5.1% 样本，主要来自 `EmitContext.Clone` 的 `ShallowClone`；要降只能减少克隆次数或做按需字段复制，属于下一批高风险候选 |
| F3 | 模块转换、import elision、严格模式 | `EsModuleTransformer`/`CommonJsModuleTransformer`；r96 修列表改写；r97 `CollectAssignmentsAsync` 限定匹配分支设置上下文 | `DeclarationTransformer.JavaScript.cs` 的 `ClassMembersAsync`、`ReplaceLateAsync` 仍有 List + ToArray 与 LINQ；`ImportHelper`/`ExportDeclaration` 中少量 `.OfType/.Where` 可去 LINQ |
| F4 | 声明转换（DeclarationTransformer） | r97：`CollectAssignmentsAsync` 复用工作栈、`FromModifierFlags` 去 LINQ、`Modifiers` 分派保持；声明夹具与 10 夹具逐字节通过 | `VariablesAsync` 每变量语句建 2 个 List 并 `ToArray`（采样约 1.0%）；`ClassMembersAsync`、`Modifiers` 中 `.Any/.Where`、`ReplaceLateAsync` 的 List 仍可数组化；声明 emit 死工作（N5）无本仓 profile 前不立项 |
| F5 | 节点克隆与语法重写（SyntaxNode/Context） | 身份哈希与 `ShallowClone` 复用（r95）；`VisitListAsync` 增量数组（r96）；r97 `CollectAssignmentsAsync`/打印容器直推减少节点复制 | `MemberwiseClone` 仍占约 5.1% 样本；`EmitContext.Clone` 常整节点克隆只为清字段，可研究局部 clone（仅改需要改的字段）但需严格证明不受 `SetParents`/位置/注释影响 |
| F6 | 辅助函数、名字生成与模块说明符 | `NameGenerator` 惰性跟踪、`GeneratedName` 快路径、r96 helper 文本与名字生成池；r97 `TypeOperator` 静态文本消除每次 `Utf8String.Concat` | `ModuleSpecifierGenerator` 的 exports memo（C5）无 exports-heavy 夹具；初步可检测目标夹具重复率后决定 |

### 3.7 G 打印与写出（G1～G6）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| G1 | 打印工作栈与部件容器 | r95 `Part` 64→32 B、跳过空部件；r96 pending 改 SoA `PartStack`、池化 SoA `PartBlock`、去 `Payload`；r97 `Push` 1～8 固定参数重载避免 `InlineArray<Part>` 的 `BulkMoveWithWriteBarrier`（采样 11.05%→1.78%），`EmitSourceFile`/`BlockBody`/`BlockMembers`/类/模块块/枚举/元组直推 | 仍有 `Modifiers`（PreserveSourceNewlines 分支）、`NamedBindings`、`ArrayLiteralExpression`、`ModuleDeclaration`、Segments 局部 `List<Part>`；`PartStack.Reserve` 仍用 `Array.Resize` 四数组；可继续把剩余 5 处 List<Part> 改直推/PartBlock |
| G2 | 节点分派与热点发射器 | r96 `SyntaxKind` 跳转表；r97 `VariableDeclarationNode`/`TypeOperatorNode` 直接 `PushNode/PushText`，替换内联 `u8` 隐式转换（`Utf8String.Copy` 每调用分配）为 `Utf8Literals` 静态量 | `NeedsParentheses`/`BeginNode`/`ExprPrecedence` 的类型判定 `CastHelpers` 合计约 1.2%；`Emit(SyntaxNode)` 仍有若干分支发射器走旧 `S(...)` 容器；`DeclarationTransformer` 仍在每文件/节点创建若干临时字符串 |
| G3 | 注释、位置与 detached comments | r32 E4 注释路径实例 scratch + 原地压实；r65 注释对齐修复（A1/A2/A3）；r95/r96 `fastCode` 跳过注释/位置部件；r96 `BeginNode` 单次 NodeData 探测 | 注释启用且 `PreserveSourceNewlines` 时仍有 `LeadingLines/ClosingLines` 与 `ListBoundary` 字符串扫描（属于 correctness 敏感区）；`InitializeNames`/`OriginalText` 已缓存 `mostOriginalSource` |
| G4 | Source map 与 map JSON 写出 | r32 E3 `Utf16Length` ASCII 向量化；r35 W7 按源文件长度预置 writer 容量；r36/37 映射相关修复 | 本轮示例夹具多数不启用 sourceMap；大工程 sourceMap 的 `SourceMapGenerator` 与 JSON 写出未在 r97 采样中做主项，后续以 map-heavy 负载单独画像 |
| G5 | `EmitTextWriter` UTF-8 缓冲与换行/列号 | 单 `Utf8StringBuilder` 全量缓冲、每文件一次写（r30）；`TrackLineStarts` + atLineStart O(1)（r32 E1）；列号增量维护（f4fd9a3）；r96 r97 Writer 未动 | `EmitTextWriter.RawWrite` 采样约 0.35%；该路径已是纯字节写，剩余优化只能减少调用次数/合并小段写入，需输出敏感验证 |
| G6 | 文件写入与 FS 宿主 | `program.fileSystem.WriteFile` 单次写；写缓冲不复用（`DetachText` 所有权不允许 ArrayPool，已否决） | 文件 I/O 是系统调用主导（tsrs 同样如此）；外部宿主回调不可线程化到 worker，留给 C2 设计边界 |

### 3.8 H 收尾、诊断与增量（H1～H5）

| 编号 | 细块 | 现状与已优化 | 未优化/剩余空间 |
| --- | --- | --- | --- |
| H1 | 诊断排序、分组、格式化与 stdout | r28 F2～F5 每文件分桶；r32 E3 诊断参数 span 被否决（host-paths 主因已由 r58 解决）；errdense 5000 行诊断逐字节 | 错误密集场景诊断格式化仍有成本但 r94 量测显示不是墙钟瓶颈；只有错误负载成为目标时再看 |
| H2 | buildinfo / 增量签名与序列化 | r92/r93 迁移后增量夹具（inc512/editbig）与构建信息回归门禁已保留；r28 F1 | 增量签名复用已有（e264e59、medium 编辑轮 emit 分配 −66%）；256MB 设置与 buildinfo 序列化未在本轮触达 |
| H3 | 增量受影响文件与诊断缓存 | `IncrementalProgram.AffectedFiles`；r92 已记录 tsrs tsbuildinfo interface 标记不适用；r94 后才能复测 | 增量路径不在本轮优化面；保持不回归需跑 `perf-verify-incremental.mjs` 作为触碰 emit/增量时的门禁（本轮未触碰增量源码，但改动了 DeclarationTransformer/Printer，发布前可补跑） |
| H4 | 项目引用 build/noop/implementation/declaration/config/package | r93 C3/C4 两项已落地；r92 pr 族 geomean 1.4388；r97 打印/声明拷贝优化可能帮助 declaration/config 族 | 需要 `--build` 模式真实夹具分别 profile；C5 exports memo 与 build 内 lib parse 缓存是候选项，需夹具先证明 |
| H5 | 进程退出、清理与错误路径 | `CompilerCommand.ExecuteAsync` 退出码/诊断一致；10 夹具含 errdense exit 2 | 退出清理耗时低；异常路径验证由 safety/10 夹具覆盖 |

### 3.9 已关闭/不重开约束（与上述分块相邻）

| 方向 | 状态与依据 |
| --- | --- |
| 表示层 TypeStore 字段搬家、全量重写 | r90 实测 d149 +33%、VS Code +8.3%；r93 合入后在 r95 复测 medium 0.964 并回退（`20343ba`）；当前保持不局部搬字段 |
| GC 旋钮、no-GC region、延迟/堆数/区域调参 | r18/r31/r33/r34 已有否决；Server GC+DATAS 关闭保留 |
| infer/union/flow memo、缓存族 | r40/r42 探针：infer 纯净重复 0%、union 缓存 checkPool +9% 回退、flow 重访 15.9%/23.3% 未达门槛；不重开 |
| work stealing、语句级 splitcheck、静态 LPT、checker 数上调 | r39/r52/r55/r56 已回退或中性；`proto.ts` 决定关键路径，调度轴整体 ≤3% |
| NativeAOT 静态 PGO、R2R+PGO、BOLT、mimalloc、字符串驻留、扁平符号表、512MB 栈 | r30/r34/r55/r92 已逐项否决；无对应物 |
| 打印器 `Part[]` 旧案、纯文本合并、`EndNode` 深度栈（C1 已回退）、transform 单次扫描（C6 回退） | r92/r93 已关闭；只保留新发现的 `Push` InlineArray/剩余容器直推 |

## 4. 本轮 r97 实现与归因

| 改动 | 机制 | 证据 |
| --- | --- | --- |
| `Parser.Stack.cs`：`NodeBuilder` 改 `ArrayPool<SyntaxNode>` 缓冲，精确 `Detach` 复制；`Parser.Statements.cs`/`Parser.Types.cs` 变量声明列表与联合/交集类型列表改用 NodeBuilder | 原逐列表 `Array.Resize` 在 fresh trace 中 `NodeBuilder.Add` 占 11.59%；新实现去掉中间数组与多次复制，统一 `NodeList` 显式 count | r97b 采样 `Array.Resize` 热点消失，`Detach` 精确复制约 8.1%；确定性分配总降 7.8%（含其他改动） |
| `StructuredMembers.SetCoreAsync`：单 `Symbol[members.Count]`，声明成员向前填、继承成员向后填；仅过滤成员时 `Array.Copy` 压实并 `Array.Resize`；`Span` 排序 | 原两 `List<Symbol>` 池 + `CopyTo` 在 fresh trace 的 `List.CopyTo`+`Array.Copy` 合计约 7%；改为一次直填，无额外容器 | 采样中该链条热点消失；`Check` 分配基本持平（±0.1%），Types/Symbols 等全等 |
| `SyntaxPrinter.cs`：新增 1～8 元 `Push(in Part ...)` 固定重载；`VariableDeclarationNode` 直接 `PushNode`；`TypeOperatorNode` 用 `Utf8Literals` 静态文本，去掉 `Utf8String.Concat` 与内联 u8 隐式复制 | C# 的 `params ReadOnlySpan<Part>` 会在调用点合成 `InlineArrayN<Part>`，对含引用的 32 字节 Part 赋值产生 `BulkMoveWithWriteBarrier`；静态文本避免每节点分配 | `BulkMoveWithWriteBarrier` 样本占比从 11.05% 降到 1.78%；`VariableDeclaration`/`TypeOperator` 两条主链消失 |
| `SyntaxPrinter.cs`/`.Nodes.cs`：`PushBlockBody`、`EmitSourceFile` 直推、`PushBlockMembers/PushBraces` 参数补全、`PushHelpers/PushDirectives`、`ClassExpression/ClassDeclaration` 共用 `PushClass`、`ModuleBlock/CaseBlock/CaseOrDefaultClause/EnumDeclaration/TupleTypeNode` 直推 | 去掉 `List<Part>` 容器：此前 `EmitSourceFile` 对全文件语句构建 `List<Part>` 并展开；`BlockBody` 按函数体构建 List；直推在 LIFO 栈上按逆序压入 | 10 夹具逐字节通过；Print `Alloc (summed)` −18.99%；代码保留向后兼容的旧方法未在热路径调用（后续可清理） |
| `DeclarationTransformer.JavaScript.cs`：`CollectAssignmentsAsync` 用预序工作栈复用遍历，替代两次 `DescendantsAndSelf()`；诊断上下文 `SaveContext/SetDiagnosticContext` 移入匹配分支 | 原实现每个 AST 节点执行一次 `SetDiagnosticContext`，`CanDiagnose(node)` 为真时创建 `result => DeclarationDiagnostics.ForNode(node, result)` 闭包，随后又恢复上下文；对不匹配节点纯属浪费 | Transform 分配 −19.32%、`CollectAssignmentsAsync` 相关 CastHelpers/Descendants 样本消失；10 夹具与 safety 通过 |
| `DeclarationTransformer.Types.cs`：`FromModifierFlags` 由 LINQ `Where/Select/ToArray` 改循环 + List | 每个声明修饰符集合避免闭包/枚举器/临时数组 | 采样中 LINQ `SegmentedArrayBuilder` 两条链消失；行为一致 |
| 打印器字段：`states` 预置 64、`statePool` 16、`detachedComments` 8、`partBlockPool` 8；`Utf8Literals` 新增 `KeyOfSpace/UniqueSpace/ReadonlySpace/DoKeyword/ElseKeyword/FinallySpace/NewLine/AssertPrefix/WithPrefix/ZeroCommaPrefix` | 减少 `Stack<T>.PushWithResize` 与 `u8` 字面量隐式 `Utf8String.Copy` 每调用分配 | `PushWithResize` 相关增长点减少；10 夹具逐字节通过 |

### 4.1 本轮验证

| 门禁 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r97-final` AOT，对比 `r93-base-fixed`） | `BYTECHECK-OK`；medium 195 artifacts、huge 2、comment-shapes 44、errdense exit 2 等全过 |
| safety 96 flags | 95/96 pass；唯一失败 `--npm-process-safety` ⊆ 既有基线；content-mappers exit 0 |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（同口径 AOT，`--checkers 1 --diagnostics`） | medium 53,900,840→49,720,368 B（−7.76%）；huge 282,746,424→267,483,368 B（−5.40%）；Types/Symbols/Instantiations 全等（medium 3273/20038/2，huge 65682/134151/0） |
| harness 9 对（`--server-gc`） | 控制组 p95 43.31%；耗时中位比 medium 0.966 [0.931,1.061]、huge 0.949 [0.935,1.007]、declarations 1.026 [0.820,1.109]、ck1 1.005 [0.959,1.053]、version 1.001 [0.823,1.115]、tiny-noemit 1.003 [0.959,1.038]；CI 全含 1.0，仅作方向 |
| RSS（同 harness） | medium −5.6%、declarations −4.6%、huge −5.2%、ck1 −5.9%、tiny-noemit −0.4%、version −0.1% |

### 4.2 证据局限

- 本轮 fresh trace 中机器负载造成采样权重整体放大（同一 4×medium 样本权重 3,336 ms 与 30,169 ms 两批相差约 9 倍），只比较相对占比；一次 `SharedArrayPool<Utf8String>` 的 332 ms 为单样本终结器伪影，未计入热点判读。
- 未在安静窗口重测 21 负载对 tsrs PGO 的 geomean；r96/r97 的 harness 只证明相对 r96 的确定性分配与 RSS 下降，不把墙钟方向写成收益。
- 25 夹具 bytecheck 仍缺历史脚本与夹具集，当前只跑了仓内 10 夹具；不声称 25/25。

## 5. 全面超越 tsrs 的剩余路线（按可验证性排序）

1. **P0：恢复测量前提**：等控制组 p95 ≤10% 的安静窗口，重测 21 负载（含对 tsrs PGO 的分组 geomean）；同时补回 25 夹具脚本/夹具集。没有这两项，所有端到端“超越”结论都不可宣告。G0 之前只接受确定性分配、计数和逐字节门禁。
2. **P1：下一批确定性拷贝/分配清理**（无需表示层重写）：
   - Parser `NodeBuilder.Detach` 精确复制约 8.1%：做容量阈值移交缓冲 vs 精确数组的内存/耗时 A/B，若 medium/huge 峰值 RSS 不升超 2% 再采用；同时把剩余 Parser List + ToArray 点迁到 NodeBuilder（SwitchCore、HeritageCore、ParseFileCore、JSX、模板 spans、Reparse、ModifiersCore）。
   - Print/Transform 剩余 `List<Part>` 与 List 拷贝：`Modifiers`、`NamedBindings`、`ArrayLiteralExpression`、`ModuleDeclaration`、Segments，以及 `DeclarationTransformer.VariablesAsync`/`ClassMembersAsync`/`ReplaceLateAsync` 的 List；`FromModifierFlags`/`Modifiers` 的剩余 LINQ。
   - `SyntaxRewriter.VisitEachChildAsync`（约 1.1% CastHelpers）与 `NeedsParentheses`/`BeginNode`（约 1.2%）：评估按 `SyntaxKind` 跳转表或缓存前置判定；用 shadow/逐字节门禁证明等价。
3. **P2：Check 每操作常数**：`MemberwiseClone`（约 5.1%）的克隆次数/字段复制方案需先统计每类节点的克隆次数与是否只改少数字段；`ExpressionContexts`、`BaseTypes`、类型查询缓存与 `RefMap` 探测链逐个做热点轮次，单点要求可测确定性计数或 CI 排除 1.0，不触碰关系布局敏感面（表3）与已关闭缓存族。
4. **P3：emit 流水线与目标夹具**：C2 跨文件 print/write 流水线（需拆分 `FileEmitter`、诊断快照、按 index 合并、取消回滚与 in-flight 上限；先过 G0 的 ck1 emitTotal ≥10% 与两批端到端 CI 排除 1.0）；C5 exports memo、N5 声明 emit 死工作、N4 key-property、C8 clean 空诊断都必须先补目标夹具/探针，当前无命中证据不立项。
5. **P4：表示层与构建形态的决定性差距**：r90 类型对象/成员表紧凑重写的全量路径已完成过一次并因回归回退；若 P1/P2 后端到端差距仍 >1.15，需要重新做用户裁决与隔离原型（只选一个子图、shadow 对照、≥10% 检查相位）；NativeAOT 无静态 PGO 与 32 位句柄的结构性优势无法在 .NET 侧对等补回，必须靠表示层与局部常数收益覆盖。
6. **P5：验收口径**：所有新优化必须满足 Release 0/0、10 夹具逐字节（恢复后 25 夹具）、96 flags safety 失败集合不越界、架构门禁、Types/Symbols/Instantiations 不变；端到端未达阈值只记确定性口径，不改写结论。

## 6. 优先候选与估计空间（仅记录，不冒充收益）

| 候选 | 位置 | 当前证据 | 预期/门槛 | 风险 |
| --- | --- | --- | --- | --- |
| NodeBuilder 容量移交 | `Parser.Stack.cs` | r97b 采样 `Detach` 约 8.1% | 先做内存/耗时对照；RSS 增幅 ≤2% 才采用 | 尾随容量增加 AST 内存 |
| 剩余 parser List 数组化 | `Parser.Statements.cs`/`Parser.cs`/`Parser.Jsx.cs`/`Parser.Reparse.cs` | fresh trace `List.ToArray` 残余；r97 已消 `VariableDeclarations`/`UnionType` | 低风险确定性分配；预计总分配再降 1～3% | 位置/尾逗号/错误恢复需逐字节 |
| Print 剩余 List<Part> 直推 | `SyntaxPrinter.cs`/`.Nodes.cs`/`.Segments.cs` | 当前只剩 `Modifiers`/`NamedBindings`/`ArrayLiteral`/`ModuleDeclaration`/Segments；r97 Print 分配已降 19% | 消除剩余 Part 数组拷贝；按输出夹具验证 | 顺序/注释/位置敏感 |
| VisitEachChildAsync Kind 跳转 | `SyntaxRewriter.generated.cs` | 采样 CastHelpers 中 0.80%+0.25% 两条主链来自 `VisitEachChildAsync` | 约 0.5～1% CPU 量级；需生成器/字节门禁 | 生成文件需与生成器同步 |
| NeedsParentheses/BeginNode 类型判定 | `SyntaxPrinter.Parentheses.cs`/`SyntaxPrinter.cs` | 采样约 1.2% CastHelpers | 缓存/跳转表，先确保注释与位置行为 | 逻辑复杂，回归面大 |
| MemberwiseClone 克隆削减 | `SyntaxNode.ShallowClone`/`EmitContext.Clone` | 采样约 5.1%，分布于 DeclarationTransformer/TypeEraser | 需先统计克隆次数与只读字段比例；不先改布局 | 高风险（r27 布局敏感约束） |
| DeclarationTransformer List 清理 | `DeclarationTransformer.Declarations.cs`/`.JavaScript.cs`/`.Types.cs` | 采样 `VariablesAsync` List.ToArray 约 1.0%；`ClassMembersAsync`/`ReplaceLateAsync` 仍有 List | 确定性分配 1～2%，低风险 | 列表位置 reset 语义需逐字节 |
| C2 跨文件 print 流水线 | `CompilerProgram.Emit.cs`/`IncrementalProgram.Emit.cs` | r92 估计 ck1 可重叠 20～35 ms；r94 前置探针已确认线程安全约束 | 需 G0 安静窗口；ck1 emitTotal ≥10%、两批 CI 排除 1.0、RSS +≤5% | 诊断/写入顺序、取消回滚 |
| C5/N5/N4/C8 | 见 r92 §5.2 | 当前均无目标夹具/本仓 profile | 先建 exports-heavy/declaration-heavy/discriminant-heavy/clean 夹具再探针 | 无命中证据前不立项 |

## 7. 复现

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r97-final

cd ..
node csharp/tools/perf-verify.mjs --label r97-final --binary built/r97-final --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs

# 同口径确定性分配（AOT，--checkers 1 --diagnostics；用 probe-run.mjs 复制官方夹具）
node .ai/scratch/probe-run.mjs medium ../built/r97-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node .ai/scratch/probe-run.mjs huge-file ../built/r97-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics

# 配对 harness（r96-final 包为基线，r97-final 包已在 built/r97-final-pkg/lib 就绪）
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r96-final.json \
  --manifest built/perf-r95/manifest-r97-final.json \
  --samples 9 --server-gc \
  --filter '^(version|medium|medium-checkers-1|declarations|huge-file|tiny-files-noemit)$' \
  --directory built/perf-r95/AB-r97-vs-r96
```

原始数据：`built/perf-r95/AB-r97-vs-r96/summary.json`；本轮采样 `.ai/scratch/trace-managed-med4-r97.speedscope.json`、`trace-managed-med4-r97b.speedscope.json`；探针输出 `.ai/scratch/r97-ab-r9{6,7}-*.txt`、`.ai/scratch/r97-diag-medium-after*.txt`；门禁日志 `.ai/scratch/r97-safety.log`、`.ai/scratch/r97-final-publish.log`。
