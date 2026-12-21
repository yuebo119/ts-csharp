# TypeScript v7.1.2 对齐报告（2026-12-22 收口）

> 结论：C# 移植已按 TypeScript v7.1.2（参考提交 `715a8bf8d11b6ffac48be74167ea8caefa09e7a7`，Go 1.27.5）完成对齐。账本 379 项无待办；checker-corpus `--mode single --diagnostics` 14110/14110 配置逐项诊断一致（0 差分）；其余 oracle 差分、冻结数据与产品门禁全部通过。

## 1. 范围与判据

对齐定义见 [csharp-v712-alignment-plan.md](csharp-v712-alignment-plan.md) §1.3，提交级账本见 [.ai/v712-alignment-ledger.md](../.ai/v712-alignment-ledger.md)。

- 账本：261 项 `[x]` 已验证对齐、133 项 `[-]` 判定无需 C# 改动（逐条附理由）、0 项 `[~]`、0 项 `[ ]`，共 379 项。
- 资产：116 个内嵌 lib、2,247 条诊断、13 份本地化、AST 193 类、LSP 协议 55 requests / 7 responses / 687 schemas、API 协议 v10、生成客户端 497 文件均与 v7.1.2 对齐。
- 冻结数据：`csharp/data/{enum-values,go-casing,locales,normalization,regexp-properties}.json` 哈希与 `csharp/data/manifest.json` 一致；`TS_REFERENCE_ROOT=C:/dev/GitHub/TypeScript node csharp/oracle/refresh-data.mjs --go go --check` 输出 `Frozen data matches the pinned oracle.`。

## 2. 本轮收口修复（checker-corpus 最后 3 项 + 25 项详细诊断）

16 个产品/测试文件修改：

| 修复 | 文件 | 作用 |
| --- | --- | --- |
| canonical signature 缓存并先规范 target 再上下文实例化 source | `SignatureInstantiation.cs`、`SignatureAssignability.cs`、`Checker.cs` | 对齐 Go `createCanonicalSignature`，消除嵌套回调检查顺序多报 TS2719 |
| explain 重算结果参与错误路径判定 | `TypeRelations.cs`、`Checker.RelationMessages.cs`、`CheckerAssignabilityTests.cs` | 重算得到 True/Maybe 时不产生错误链（对齐 `checkTypeRelatedToEx`） |
| 关系消息白名单与 2375/2719 优先级、对象→primitive 保留原始类型 | `Checker.RelationMessages.cs` | 对齐 Go `reportRelationError` 的链和类型显示 |
| 重复诊断交由最终排序合并（去掉提前 `Distinct` 与 `reported` 拦截） | `Checker.cs`、`Checker.DiagnosticCodes.cs` | 对齐 Go `compactAndMergeRelatedInfos` 的 related info 合并与排序 |
| excess property 目标先归一化 | `Checker.Identifier.cs` | 修复 `Omit<DateTimeFormatOptions, "timeZone">` 显示 |
| 简单关键字类型字面量恢复每节点独立符号与绑定 | `TypeNodes.cs`、`Binder.cs`、`Binder.Flow.cs` | 对齐 Go 不跨字面量节点共享，修复大量相关声明位置差异 |
| JSDoc extends 原始表达式去前导 trivia | `Checker.Expandos.cs` | 修复 extendsTag9/12/13 参数空格 |
| `using` 诊断按 asyncDispose 可赋值追加 TS18116 链 | `Checker.Disposables.cs` | 对齐 Go `await using` 提示 |
| `import.source`/`import.defer` 的 import 属性祖先识别 | `Checker.Context.cs` | 修复 importSource17 的 `with` 类型 |
| 属性名分类：数字/负数字面量/字符串/私有名 | `Checker.TypeSyntax.cs` | 修复 `[-Infinity]` 与字符串键差异 |
| unique symbol 索引原因名使用全限定名 | `Checker.Index.cs` | 修复 `["./b".key]` 显示 |

## 3. Oracle 差分结果

| 套件 | 命令/口径 | 结果 |
| --- | --- | --- |
| checker-corpus (`--mode single --diagnostics`) | `node csharp/tools/checker-corpus.mjs --no-build --mode single --tag v712-fix3 --reference-directory built/csharp/semantic-corpus-v712 --reuse-reference --diagnostics` | ready 14110；`graphAndCodeMatches 14110`、`detailedDiagnosticMatches 14110`、`candidateFailures 0`、`graphMismatches 0`、`diagnosticMismatches 0`、`detailedDiagnosticMismatches 0`；`differences.jsonl` 为空；compiler sha256 `e37303f9677b405437262df2c24c48a9e7323d78c95a0468b5b2bf7d47cd7453` |
| binding | `node csharp/tools/binding.mjs --managed` | 156/156，strictDifferences 0 |
| checker-names | `node csharp/tools/checker-names.mjs --managed` | 1512/1512，strictDifferences 0 |
| checker-symbols | `node csharp/tools/checker-symbols.mjs --managed` | 4083/4083 |
| checker-types | `node csharp/tools/checker-types.mjs --managed` | 2904/2904 |
| checker-program | `node csharp/tools/checker-program.mjs --managed` | 180/180 |
| mappers | `node csharp/tools/mappers.mjs --managed` | 774/774 |
| mapping | `node csharp/tools/mapping.mjs --managed` | 22469/22469 |
| resolution | `node csharp/tools/resolution.mjs --managed` | 16524/16524 |
| hosts | `node csharp/tools/hosts.mjs --managed` | 3056 中 3048 匹配、8 项 permitted corrections、failed 0、7 项上游未提取 fixture |
| syntax | `node csharp/tools/syntax.mjs` | `Passed 30 scanner cases and 356 records (NativeAOT); 0 documented strict differences` |
| 冻结数据 | `node csharp/oracle/refresh-data.mjs --go go --check`（`TS_REFERENCE_ROOT=C:/dev/GitHub/TypeScript`） | `Frozen data matches the pinned oracle.` |

checker-corpus 导出阶段 `exportedConfigurations 15896 = ready 14110 + referenceSkipped 1763 + referenceFailed 23`。23 个 `referenceFailed` 是 Go bridge 导出阶段异常（非 C# 候选差异，`candidateFailures 0`），因此 `fullSemanticCorpusGateComplete=false`；该数值是既有基线，所有可导出的 ready 配置已逐项全匹配。

## 4. 产品门禁

| 门禁 | 命令 | 结果 |
| --- | --- | --- |
| Release 构建 | `dotnet build TypeScript.slnx -c Release --no-restore` | 0 警告 0 错误；`TypeScript.Compiler.dll` sha256 与差分 `compilerSha256` 一致 |
| 架构 | `node csharp/tools/architecture-check.mjs` | `ARCHITECTURE-OK (171 edges, 305 hand-written public types)` |
| 安全套件 | `node csharp/tools/run-safety-suite.mjs` | `safety: 96/96 pass; failures: (none)`、`content-mappers: exit 0`、`SUITE-OK` |
| 15 夹具逐字节 | `node csharp/tools/perf-verify.mjs --label v712-stage22-all --binary csharp/src/TypeScript.CommandLine/bin/Release/net11.0 --compare v712-stage21-all --all --directory built/csharp/perf-fresh` | `BYTECHECK-OK (v712-stage21-all == v712-stage22-all)` |
| 生成器 | `TS_REFERENCE_ROOT=C:/dev/GitHub/TypeScript node csharp/tools/verify-generators.mjs` | 19 生成器 / 33 生成文件 / 497 客户端文件 |
| 客户端 API | 阶段 14 记录（本轮未改协议/客户端） | async 462/462、sync 451/451 |

## 5. 已知边界

- `referenceFailed 23` / `referenceSkipped 1763` 是 Go oracle 导出夹具的覆盖边界，不在 C# 差异清单内；`hosts` 7 项 `unextractedFixtures` 同样为上游测试形态未提取。
- M0/M4 平台项与 Go 内部性能/表示层重构由账本 `[-]` 记录，理由为 C# 使用独立架构或平台等价后端，无可观测行为差异。
