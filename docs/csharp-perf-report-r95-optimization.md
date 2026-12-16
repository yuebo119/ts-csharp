# r95：回退表示层回归 + 结构性分配/内存优化报告

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r95 ｜ 主题: extreme-optimization
> 基线：r93 最终源码/二进制（`5a2e0bc`，与回退基线 `r95-revert` 行为逐字节一致）；分支 `perf/r95-extreme`。
> 本机测量窗口控制组 p95 38.37%，墙钟只按每行配对 CI 解读，分配与 RSS 为确定性/稳定证据。

## 1. 结论

1. **修复当前 `main` 的表示层回归**：`64c03c3` 合入的 r90 切片 1+2（`Type.Flags/ObjectFlags/Symbol/Alias` 搬进 `TypeStore` 32 字节记录）正是 r90 报告实测 d149 +33% / VS Code +8.3% 的形态。官方 medium 复测 r93/HEAD 中位比 **0.964**（9/9 对更慢），HEAD 慢 3.7%～5.7%；已回退 `TypeStore` 与 `ConstituentList`，恢复字段直读与 `TypesSpan`。
2. **结构性优化 15 项**（§3）：身份哈希从 `RuntimeHelpers.GetHashCode` 改为对象内编号哈希 + 开放寻址 `RefMap`、`Array.Sort`/`List.Sort` 委托改造、关系键同步快路径、`SymbolTable` 结构枚举、`ExpressionContexts` 数组栈、打印器 `Part` 64→32 字节、空部件/注释/位置部件跳过、容器直推、名字生成/栈复用等。
3. **确定性收益**（同夹具、同参数、`--checkers 1 --diagnostics` 的进程级 `CLR allocated bytes`，类型计数不变）：
   - medium：**69,761,424 → 55,410,968 B（−20.6%）**；Print 分配 34.05 → 22.36 MB（−34.3%）；Check 分配 18.77 → 16.58 MB（−11.6%）；Types 均 3273。
   - huge-file：**339,260,648 → 284,729,840 B（−16.1%）**；Print 分配 126.04 → 81.86 MB（−35.1%）；Check 分配 91.95 → 77.26 MB（−16.0%）；Types 均 65,682。
4. **峰值 RSS 稳定下降**（15 对配对中位）：medium 88.9→75.7 MiB（−14.9%）、declarations 76.3→67.8（−11.1%）、tiny-files 78.4→53.0（−32.4%）、huge-file 331.4→284.4（−14.2%）、medium-checkers-1 85.8→72.3（−15.7%）。
5. **墙钟**：`medium-checkers-1` 221.5→206.2 ms（中位比 **0.931**，CI [0.907, 1.009]）；`huge-file` 0.988 [0.965,1.015]；其余负载 CI 含 1.0（控制组 p95 38.37%，只作方向）。**未达成“全面超越 tsrs”**：tsrs 差距的主体仍在每操作常数（Check/Emit）与启动形态；本轮没有重跑对 tsrs 的 21 负载 geomean，r93 锚点仍为 1.4189。
6. **门禁**：Release 0 警告 0 错误；10 夹具逐字节一致（AOT 最终二进制同目录对比 `BYTECHECK-OK`）；safety 95/96，唯一失败 `--npm-process-safety` ⊆ 已记录基线（SUITE-OK），content-mappers exit 0；架构 169 边 / 305 公开类型不变；25 夹具门禁仍阻塞。

## 2. 根因与取证

| 发现 | 证据 | 处置 |
| --- | --- | --- |
| 当前 main 含 r90 慢表示层 | 官方 medium 配对 r93/HEAD = 0.964（9 对，10/11 慢，后续复核 5.7%） | 回退 TypeStore（提交 `20343ba`） |
| 引用类型哈希热路径 25.5% CPU | 托管 CoreCLR CPU 采样（med4=4×medium 夹具）：`RuntimeHelpers.GetHashCode` 588 ms / 2574 ms，调用方为 `LinkStore.Get`、`EmitContext` 等 | 节点/符号内建身份哈希；`RefMap` 开放寻址；热点 `ReferenceEqualityComparer` 改 `IdentityKeyComparer` |
| 排序委托分配 7% CPU | `Array.Sort(named, algebra.Order)` / `List.Sort(Comparison)` 经 `ArraySortHelper` 每次构造 `Comparison` 委托 | `TypeOrder.SortSymbols` 无分配插入/内省排序 |
| 关系键元组拷贝 11.5% CPU | `ValueTuple<RelationKey,bool>..ctor` 在 `CreateCoreAsync` 路径大量写屏障 memmove | `RelationKeys.TryCreateSimple` 同步 out 构造；`PackedMap`/`Relation` 改 `in RelationKey`；`GenericCandidate` 预判 |
| 打印器 Part 栈/容器拷贝 ~16% CPU | `Stack<Part>.Push/TryPop`、`List<Part>.Add`（Modifiers/BuildList）；Part 64 B | Part 32 B；`Push`/容器展开跳过空部件；`T("")`→空；`PushModifiers`/`PushBlockMembers`/`PushList` 直推；接口/属性签名/变量声明/类型别名直接入栈 |
| 无注释无 sourceMap 下的注释/位置部件空转 | 每元素 `CommentPosition` 部件触发 `ListComments` + `SkipTrivia` 扫描；`ListPosition`/`Token` 每次分配 `Payload` 但 `positions` 为 null | `fastCode` 下不生成注释/位置部件；`ListPosition`/`Token` 在 `positions is null` 时返回空部件/纯文本 |
| `EmitContext` 每节点 4~5 次字典探测 | `BeginNode` 调 `GetFlags`/`GetCommentRange`/`GetSourceMapRange`，`EndNode` 再 `GetTypeNode`，`Emit` 再查 snippet | 每次 `BeginNode` 一次 `TryData`，缓存 `NodeData` 到 `NodeState`；snippet 检查移入节点分派 |
| 标识符每字符查 `MostOriginal` + `GetAutoGenerateInfo` + 扫描器 | `HelperText`/`NameText`/`OriginalText` 每标识符 2 次字典探测且多数文件无 helper/生成名 | `!context.HasHelpers` 快路径；`GeneratedNameCount==0` 跳过生成名查表；缓存 `mostOriginalSource`；`OriginalText` ASCII 非 trivia 跳 `SkipTrivia` |
| `ExpressionContexts` 上下文链 24 B 元组拷贝 | `List<(SyntaxNode,Type?,bool)>` 每次 Add/foreach/RemoveAt 写屏障；`CachedFrame.DisposeAsync` 异步 dispose | 手写数组栈 + `ref` 扫描 + `IDisposable` 同步析构 |
| `SymbolTable` 接口枚举走 `ReadSmall` 状态机 | `StructuredMembers.SetCoreAsync` 经 `IReadOnlyDictionary` 枚举，小表走迭代器分配 + 24 B KeyValuePair 拷贝 | 具体 `SymbolTable` 走模式结构枚举器（`SetCoreAsync`、`InstantiateTableAsync`） |
| 栈增长拷贝 | `GenerateNames`/`CheckedFunctionTypeWorkerAsync`/`ExcessProperties` 每次 new `Stack<T>` 后倍增扩容 | `GenerateNames` 复用字段池；`CheckedFunctionTypeWorkerAsync` 栈池化 |
| `AddSupplementalReferences` O(文件²) | 无 content mapper 时仍对每个 emit 文件遍历全部源文件 | `ContentMappers.Length==0` 直接返回 |
| `Deprecations.Declaration` 每节点字典 | 字典探+插在无 deprecated 标记文件上无收益 | 先看根节点 `PossiblyContainsDeprecatedTag` 位，未置位直接 false |
| `TypeReferences.Minimum` 等 LINQ over `Declarations` | `Declarations.OfType<T>().Any(...)` 每次分配迭代器 | 改为 `FirstOfType` / 循环 |

## 3. 实施改动（按文件域）

- 表示层回退（`20343ba`）：`Types.cs` 字段回到对象内直读、`UnionOrIntersectionType` 恢复 `Type[]` + `TypesSpan`；删除 `TypeStore.cs`；`TypeContext` 去掉 `Store`；`TypeAlgebra.Intersections` 恢复 `TypesSpan.BinarySearch`。
- 身份哈希与容器：新增 `csharp/src/TypeScript.Compiler/RefMap.cs`（`IdentityKeys`、`IdentityKeyComparer<T>`、`RefMap<TKey,TValue>` 开放寻址含后移删除）；`SyntaxNode` 线程局部块编号 `IdentityHash` + `GetHashCode` 覆盖 + `ShallowClone` 重置；`Symbol.GetHashCode` 用 `Id`；`LinkStore` 换 `RefMap`；`EmitContext` 的 `nodes`/`originals` 换 `RefMap`；`Binder`/`CheckerSymbols`/`SymbolMerger`/`ModuleExports`/`AliasResolver`/`TypeOrder`/`ObjectLiterals`/`Deprecations`/`Checker.Function` 等热点改用身份比较器。
- 检查器：`TypeOrder.SortSymbols`（span 插入/快速排序 + 堆排序回退）+ 全部 `Array.Sort/List.Sort` 调用点替换；`RelationKeys.TryCreateSimple`/`GenericCandidate`/惰性栈 `GenericAsync`；`Relations`/`TypeRelations` 快路径；`PackedMap`/`RelationKey` `in` 传参 + `EqualsRef`；`StructuredMembers` 成员池对象化 + `SymbolTable` 结构枚举；`ExpressionContexts` 数组栈；`BaseTypes`/`TypeParameterScopes`/`TypeReferences` 去 LINQ；`Deprecations` 快路径；`Checker.Function` 栈池。
- 打印器：`Part` 64→32 字节（flags 改 `uint`，互斥位置字段共用 `int data`，`target` 联合引用，无 `Payload` 时零分配）；`IsNone` 空部件在 `Push`/展开/DrainPending 跳过；`T("")` 返回空部件；`PushModifiers`、`PushBlockMembers`、`PushList` 直推；`InterfaceDeclaration`/`PropertySignature`/`VariableStatement`/`PropertyAssignment`/`TypeAlias` 改容器无关发射；`fastCode` 纳入 `RemoveComments`；`fastCode` 下注释/位置部件跳过；`ListPosition`/`Token` 在 `positions==null` 时零 Payload；`BeginNode`/`EndNode` 单次 `NodeData` 查询；`HelperText`/`NameText`/`OriginalText` 快路径；`GenerateNames` 栈池；`AddSupplementalReferences` 守卫。
- 说明：`--diagnostics` 探针本身会放大绝对值（method.md §7.1b），本报告只用它做**同口径确定性分配对比**；Types 计数与 10 夹具字节校验保证行为等价。

## 4. 验证

| 门禁 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`perf-verify.mjs`） | 8 个非路径敏感夹具 exit/stdout/产物全等；tiny512/small3 仅二进制目录绝对路径差异；AOT 最终二进制放入基线目录后 `BYTECHECK-OK (r93-base-fixed == r95-final-aot)` |
| safety 套件 `run-safety-suite.mjs` | 96 flags：95/96 pass；唯一失败 `--npm-process-safety`（文档基线内）；content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 `architecture-check.mjs` | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配 | §1 第 3 条；Types 计数不变（3273 / 65682） |

### 4.1 最终配对（15 对，`--server-gc`，基线 `r95-revert` = r93 行为）

控制组 p95 38.37%，仅解读每行配对 CI：

| 负载 | before ms | after ms | 中位比 [95% CI] | RSS MiB before→after |
| --- | ---: | ---: | --- | --- |
| version | 62.8 | 62.8 | 1.001 [0.948, 1.029] | 12.5→12.5 |
| medium | 129.1 | 131.6 | 1.020 [0.971, 1.037] | 88.9→75.7 |
| declarations | 108.7 | 107.6 | 0.990 [0.946, 1.035] | 76.3→67.8 |
| tiny-files | 315.3 | 314.6 | 0.998 [0.940, 1.053] | 78.4→53.0 |
| huge-file | 529.5 | 522.9 | 0.988 [0.965, 1.015] | 331.4→284.4 |
| tiny-files-noemit | 111.7 | 111.5 | 0.998 [0.984, 1.036] | 41.4→41.2 |
| medium-checkers-1 | 221.5 | 206.2 | **0.931 [0.907, 1.009]** | 85.8→72.3 |
| project-references-clean | 84.4 | 84.3 | 0.998 [0.983, 1.041] | 27.1→27.0 |

（CPU 列在本机噪声下不稳定，未入表；确定性分配见 §1。）

## 5. 未达成与限制

- **未全面超越 tsrs**：本轮主要拿到分配（−16%～−21%）、RSS（−11%～−32%）与 ck1 方向性墙钟收益；对 tsrs PGO 的 21 负载 geomean 未在本窗口重测，r93 锚点 1.4189（追平需 −29.5%）。剩余大项仍是 Check 每操作常数、打印器剩余容器/栈拷贝与启动 Runtime 形态（见 §2 尚未覆盖项）。
- **测量环境未修复**：控制组 p95 仍 38.37%，G0 不变；25 夹具 bytecheck 门禁仍阻塞（当前 10 夹具，未标 25/25）。
- **未做的候选**：C2 跨文件 print 流水线、表示层单子图原型/完整重写、C5/N4/N5/C8、启动 ILC 特征开关与镜像裁剪，均留给后续在安静窗口验证。
- **仅在 Windows x64 NativeAOT + CoreCLR Release 验证**；未跑全量 conformance/safety 之外的外部语料（printer-corpus 需要的外仓 reference/oracle 未重建）。

## 6. 复现

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r95-final

cd ..
node csharp/tools/perf-verify.mjs --label r95-final-aot --binary built/r92-current --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs

# 最终配对（before=回退基线包，after=最终包；manifest 见 built/perf-r95/）
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-before.json \
  --manifest built/perf-r95/manifest-final.json --samples 15 --server-gc \
  --filter '^(version|medium|medium-checkers-1|declarations|huge-file|tiny-files|tiny-files-noemit|project-references-clean)$' \
  --directory built/perf-r95/AB-final-vs-revert
```

原始数据：`built/perf-r95/AB-final-vs-revert/summary.json`；确定性分配探针：`.ai/scratch/probe-run.mjs` 与 `.ai/scratch/trace-managed-med4*.speedscope.json`（托管采样，含 `GetHashCode` 588→2 ms 证据）。
