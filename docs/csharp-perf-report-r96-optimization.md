# r96：结构性去拷贝与跳转表优化报告

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r96 ｜ 主题: copy-elimination / dispatch
> 基线：r95-final（`2b61bdf` 构建，`built/r95-final`）；分支 `perf/r95-extreme`；
> 控制组 p95 27.20%，耗时只按每行配对 CI 方向解读；分配字节与类型计数为确定性口径。

## 1. 结论

1. **继续从采样热点消除大额拷贝**（承接 r95 的分配/RSS 下降）：
   - `RelationKey` 从 32 字节压到 **16 字节**（30+30 位类型 id + 2 位 intersection 打包进 `ulong`，泛型/越界走 `PartsData`/`SimpleData` 引用），关系键异步入口改返回 `ValueTask<RelationKey>`，消除 `ValueTuple<RelationKey,bool>` 40 字节拷贝。
   - 打印器 work stack 改 **SoA 四数组**（target/text/data/flags），容器改 `PartBlock` SoA 池；去掉 `Payload` 对象改用标志位直存引用。
   - 打印器节点分发由约 150 分支的类型模式 switch 改为 **`SyntaxKind` 跳转表**。
   - 解析器列表建器改为可移交数组的 `NodeBuilder` + `NodeList` 显式 `count`，消除逐列表 `List<T>.ToArray` 拷贝；`SyntaxRewriter.VisitListAsync` 改为精确数组增量构建。
2. **确定性进程分配**（官方 medium / huge-file 夹具，`--checkers 1 --diagnostics`；Types 与 Instantiations 完全一致）：
   - medium：r95-final **55,419,736 → r96-final 53,883,984 B（−2.77%）**；对 r93 回退基线 69,761,424 B 累计 **−22.76%**。Check 分配 16,594,240→15,971,568（−3.75%）；Print 分配 22,182,216→21,497,752（−3.09%）。
   - huge-file：**284,750,136 → 282,753,648 B（−0.70%）**；对回退基线 339,260,648 B 累计 **−16.65%**。
3. **官方 harness 配对（9 对，r95-final → r96-final）**：

| 负载 | before ms | after ms | 中位比 [95% CI] | RSS MiB |
| --- | ---: | ---: | --- | --- |
| version | 62.34 | 60.74 | 0.974 [0.858, 1.043] | 12.5→12.4 |
| medium | 126.12 | 113.25 | **0.898 [0.797, 0.993]** | 75.8→73.7 |
| declarations | 105.86 | 101.74 | 0.961 [0.903, 1.025] | 67.9→66.6 |
| huge-file | 539.42 | 538.20 | 0.998 [0.987, 1.027] | 284.4→282.5 |
| tiny-files-noemit | 115.95 | 116.00 | 1.000 [0.978, 1.009] | 41.1→40.4 |
| medium-checkers-1 | 202.61 | 195.75 | 0.966 [0.957, 1.001] | 72.3→70.9 |

4. **累计到 r96-final（对 r93 行为基线）**：中等负载/单 checker 方向约 −10%（r95 ck1 0.931 × r96 ck1 0.966；本轮 medium 0.898 排除 1.0），RSS：medium 88.9→73.7（−17.1%）、ck1 85.8→70.9（−17.4%）、declarations 76.3→66.6（−12.7%）、huge 331.4→282.5（−14.8%），确定性分配 medium −22.8% / huge −16.7%。**仍远未全面超越 tsrs**（r93 锚点 1.4189，本轮未重跑 21 负载对 tsrs geomean），且 25 夹具门禁与 G0 噪声仍阻塞。

## 2. 根因与实施

| 热点（采样/剖析） | 机制 | 改动 |
| --- | --- | --- |
| `RelationKey` 32 B + `(RelationKey,bool)` 40 B 元组拷贝约 11% CPU | `TryCreateSimple` out 写、`CreateCoreAsync` 元组构造、泛型路径异步返回经 BulkMoveWithWriteBarrier | `RelationKey` 16 B（`ulong packed` + `object? extra`；30 位源/目标 id + 2 位状态；越界/泛型分别走 `SimpleData`/`PartsData` 且 `Constrained` 存于 `PartsData`）；新增 `CreateKeyAsync` 返回 `ValueTask<RelationKey>`；`Relation`/`TypeRelations`/`RelationSession` 改走 `TryCreateSimple` 或 `CreateKeyAsync`；`CreateAsync` 仅保留旧元组形状供测试/兼容调用 |
| 打印器 `Stack<Part>.Push/TryPop` 每部件 32 B BulkMove | `Stack<Part>` 值拷贝 | `PartStack` SoA（targets/texts/data/flags 四并行数组）；`TryPop` 改为 DrainPending 直接索引字段读取并清零引用；`Push` 对非文本部件不再携带 16 B 文本 |
| `List<Part>.Add` / `ToArray` 容器拷贝约 4% CPU | BuildList/PushList/List 用 `List<Part>` 构建再展开 | `PartBlock` SoA 容器（池化、展开后归还），`Part.target` 可存 `object` 容器；`BuildList/List/PushList` 全改直接写字段，消除 `List<Part>` 与逐元素 32 B 拷贝 |
| 打印器 `Emit(SyntaxNode)` 类型模式 switch（约 150 分支） | 每节点多次 `CastHelpers.IsInstanceOfClass`（~6% CPU），顺序类型测试 | 生成 `SyntaxKind` 跳转表分支（按 `Nodes.generated.cs` 构造器映射；5 个多 Kind 类按 Kind 多标签，重复空分支去重） |
| 打印器 `Payload` 对象分配与分发 | `GenerateList/Node/Helpers/Directives/PositionTarget` 每次 new Payload | `Part` 增加 5 个标志位直接以 `target` 承载引用；DrainPending 改按标志分发 |
| 打印器直接 Push 的 Part 临时拷贝 | `PushAnnotation/PushInitializer/Modifiers` 及热点节点 emitter 构造 32 B Part | `PartStack` 新增 `PushNode/PushText/PushSimple/PushIndent/PushNameScope/PushComment/PushDetached/PushGenerateList/PushPositionTarget/PushBlockReversed`；改写 `PushAnnotation`、`PushInitializer`、`PushModifiers`、`PushBlockMembers`、`PushTypeMembers` 以及 Interface/PropertySignature/PropertyAssignment/VariableStatement/TypeAlias 发射器 |
| `ExcessProperties.Target` 每调用 new `Stack<(Type,bool)>` + Dictionary | 每次调用栈增长与字典分配 | ThreadStatic 复用的栈与结果字典，try/finally 清理（同步函数、无重入） |
| 解析器 `List<SyntaxNode>.ToArray`（InterfaceCore/DelimitedCore 等 ~8% 采样） | 池化 List 的内部数组无法移交，每个列表再拷贝一次 | `NodeList` 增加 `count`（内部数组可大于逻辑长度）；`Parser` 新增 `NodeBuilder`（可 `Detach(out count)` 移交数组），DelimitedCore/ListCore 使用 builder；`NodeList.GetEnumerator` 改为 `ReadOnlySpan<SyntaxNode>.Enumerator`（显式 IEnumerable 用 `ArraySegment` 包装），修正 2 处跨 await/yield 的 foreach（TaggedTemplateTransformer、ReferenceNavigation）；`NodeList.Map`/`AsSpan`/`IndexOf`/`HasTrailingComma` 按 count 处理 |
| `SyntaxRewriter.VisitListAsync` `List.ToArray`（~5% 采样） | 改写列表先填 List 再 ToArray | 改为按需精确数组 + 手动容量增长，返回带 `count` 的 `NodeList`，未变更时仍复用原列表 |

## 3. 验证

| 门禁 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`perf-verify.mjs`，托管构建） | 8 个非路径敏感夹具 exit/stdout/产物全等；tiny512/small3 仅二进制目录路径前缀差异；非路径差异 0 |
| AOT 最终二进制同目录逐字节 | `BYTECHECK-OK (r93-base-fixed == r96-final-aot)` |
| safety 96 flags | 95/96 通过，唯一失败 `--npm-process-safety` ⊆ 基线；content-mappers exit 0；`SUITE-OK` |
| 关系键/可赋值性定向测试 | `--checker-relations-safety` 56、`--checker-generic-relations-safety` 27、`--checker-relation-diagnostics-safety` 10、`--checker-assignability-safety` 57 断言全部通过 |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性计数 | Types / Instantiations 在 medium（3273 / 2）与 huge-file（65682 / 0）上与基线一致 |

## 4. 未达与限制

- **未全面超越 tsrs**：本轮仍未重测 21 负载对 tsrs PGO geomean（r93 锚点 1.4189）；剩余差距仍是 Check 每操作常数、emit/print 剩余容器与检查器表示层。
- 测量窗口控制组 p95 27.20%（G0 ≤10% 未过），中位数只作方向；机器期间出现明显负载波动（个别 trace 权重整体放大 ~10×，只读相对占比）。
- 25 夹具 bytecheck 历史脚本/夹具集缺失，仍只有 10 夹具门禁。
- 打印器仍有若干 `List<Part>` 构造路径（BlockMembers/BlockBody/EmitSourceFile/Modifiers 容器版及部分 Nodes 发射器）未改 PartBlock；Check 关系缓存、符号表与 Dictionary 扩容仍有剩余分配与拷贝，但本轮未扩大改动面。
- 仅 Windows x64 NativeAOT + CoreCLR Release 验证；未运行外部 conformance 套件（reference/oracle 外仓不在位）。

## 5. 复现

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r96-final

cd ..
node csharp/tools/perf-verify.mjs --label r96-final-aot --binary built/r92-current --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
# 确定性分配（probe-run.mjs 复制官方夹具后执行 --checkers 1 --diagnostics，读取 CLR allocated bytes）
# 最终配对：manifest 见 built/perf-r95/manifest-final.json 与 manifest-r96-final.json
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-final.json \
  --manifest built/perf-r95/manifest-r96-final.json --samples 9 --server-gc \
  --filter '^(version|medium|medium-checkers-1|declarations|huge-file|tiny-files-noemit)$' \
  --directory built/perf-r95/AB-r96-vs-r95
```
