# r120 优化报告：AST 虚绑定槽按需裁剪与安静窗口 G0 复测（2026-12-19）

## 1. 结论

r120 对 medium/declarations/huge 的 hot AST 节点做表示层改造：按 binder 实际会写入的槽位裁剪 `BindingLocalSymbol`、`BindingFlow` 与 `BindingLocals` 字段，并同步 AST generator 规则。

- **裁剪范围**：42 个 AST 类移除 `BindingLocalSymbol`（非模块可导出声明），88 个类移除 `BindingFlow`（binder 从不写非空 flow 的类），`ObjectLiteralExpressionNode` 与 `TypeLiteralNode` 额外移除 `BindingLocals`；`BindingElementNode` 在 `--syntax-services-safety` 暴露 `export const` 绑定元素确实会写 LocalSymbol 后恢复该槽。剩余热节点尺寸明显下降，例如 `PropertySignature`/`PropertyAssignment` 112→96 B，`ObjectLiteral` 96→72 B，`TypeLiteral` 88→64 B，`StringLiteral`/`NumericLiteral` 80→72 B。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−1.26%**、huge **−2.69%**、declarations **−1.31%**；对 r93 为 **−59.93% / −75.58% / −54.91%**。
- **确定性耗时/保留内存**：huge `Total time` **207→193 ms（−14 ms）**，`CLR managed bytes` **48.16→41.82 MB（−13.15%）**，Parse 33→32 ms，Emit 72→68 ms；medium/declarations 总耗时约 −1/−4 ms，managed **−2.30% / −2.29%**。
- **安静窗口 G0**：第三次对 tsrs PGO 的 15 对配对中控制组 p95 **9.84% ≤ 10%**，首次满足 G0；21 项 geomean **1.2158**，huge **0.9280 [0.916,0.940]**（188.54 vs 203.16 ms）、medium **1.1914**、tiny-files-noemit 0.9799；declarations 本批 1.2941 [1.200,1.485] 为宽区间异常点（前两批约 1.20~1.25）。
- **RSS**：对 r119-final 几何 **0.9977×**（huge 98.43→96.28 MiB，medium 48.77→48.37 MiB，declarations 46.68→46.29 MiB）；对 tsrs 几何 **1.6847×**（r119 1.6893×），medium 1.707×，declarations 1.751×（r119 1.715×/1.762×）。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r120-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r120-final-inc)`；safety **96/96 pass** + content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
- **最终二进制**：`built/r120-final/tsgo-cs.exe` sha256 `30d10063751b1a1ab513f168d912ccfb992eec88729f1cdcc33e57f0dd6ca73a`，29,863,936 B。

## 2. 改动与归因

### A. AST 绑定槽按写入集合裁剪

- `csharp/src/TypeScript.Compiler/Ast/Nodes.generated.cs`：从 132 个类删除从未被 binder 写入的虚绑定 slot 字段及其 `ClearBindingState` 清理语句，共删除 420 行。
  - `BindingLocalSymbol` 仅保留在可进入 `ModuleMember` 导出本地分支的 12 个类：VariableDeclaration、FunctionDeclaration、ClassDeclaration、InterfaceDeclaration、TypeAliasDeclaration、EnumDeclaration、ModuleDeclaration、ImportClause、ImportEqualsDeclaration、NamespaceImport、ImportSpecifier、ExportSpecifier，以及后续 safety 暴露的 BindingElement。
  - `BindingFlow` 仅保留 binder 真正写非空的 29 个类：Identifier、KeywordExpression、QualifiedName、FunctionExpression、ArrowFunction、MetaProperty、17 种 statement 节点（含 polymorphic ForInOrOfStatement）、MethodDeclaration、GetAccessor、SetAccessor、BindingElement、PropertyAccessExpression、ElementAccessExpression、NonNullExpression。
  - `BindingLocals` 仅额外从 ObjectLiteralExpressionNode 与 TypeLiteralNode 移除；binder 对它们的成员走 `MemberTable`，不创建 node locals，且 checker 读取空表视图语义一致。
- 归因：这些字段位于每个节点对象内，且多数 AST 节点（medium 约 62,651 个节点中约 27k 个甚至没有 Data 绑定记录）从不使用对应槽。裁剪直接减少每次 parse 的对象大小，同时降低 GC 存活与清扫压力。huge 的 managed 下降 6.3 MB、总耗时下降 14 ms，说明收益不止对象尺寸本身，还来自 GC 堆与复制成本。
- 失败/修正：首版裁剪误删 `BindingElementNode.BindingLocalSymbol`，`--syntax-services-safety` 在 `Binder.ModuleMember` 抛出 “BindingElement has no LocalSymbol binding slot”；确认顶层 `export const` 解构绑定元素会走模块成员本地符号分支后恢复该槽，随后全套 safety 96/96。
- 同步更新 `csharp/tools/generate-ast.mjs` 的 `bindingFields` 规则，按 className 集合生成同样的 slot，避免再生时漂移。

### B. 未采用的进一步表示层方向

- 尝试把 `BindingFlags` 压缩进 `identityHash` 或直接写入 `node.Flags`：前者被 r119 `--program-safety` 否决（要求任意 NodeFlags），后者会破坏 parser flags、克隆清空与重复绑定的隔离语义，未采用。
- NodeList 保持 r119 的单元素内联（40 B 对象；2 元素内联会增加所有列表对象尺寸，r119 已实测 medium 回退）；本轮未再试验更激进的 inline 变体。
- `PropertySignature`/`PropertyAssignment` 的三个可选子字段（Modifiers/Postfix/Type）改成 extras 对象可再省约 16 B/节点，但属性 getter 需要额外分支并影响 emit/check 热路径，且需要更大范围生成器改动；保留为后续候选。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r120/alloc-r120.json`，3 次交替中位）

| 夹具 | r93 基线 | r119-final | r120-final | 对 r119 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 28,334,904 B | **27,978,552 B** | **−1.26%** | **−59.93%** |
| huge-file | 339,276,120 B | 85,147,696 B | **82,859,272 B** | **−2.69%** | **−75.58%** |
| declarations | 56,343,288 B | 25,744,728 B | **25,407,248 B** | **−1.31%** | **−54.91%** |

### 3.2 确定性相位与保留内存（`--extendedDiagnostics --checkers 1`，5/7 轮交替中位）

| 夹具 | 指标 | r119-final | r120-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check | 10 / 5 / 34 ms | 10 / 5 / 34 ms | 0 |
| medium | Total | 96 ms | 95 ms | −1 ms |
| medium | CLR allocated | 28,285,840 B | 27,960,464 B | −1.15% |
| medium | CLR managed | 14,067,872 B | 13,744,664 B | −2.30% |
| huge-file | Parse | 33 ms | 32 ms | −1 ms |
| huge-file | Bind / Check | 11 / 31 ms | 11 / 32 ms | 0 / +1 ms（噪声） |
| huge-file | Emit | 72 ms | 68 ms | −4 ms |
| huge-file | Total | 207 ms | **193 ms** | **−14 ms** |
| huge-file | CLR allocated | 85,120,632 B | 82,852,944 B | −2.66% |
| huge-file | CLR managed | 48,159,776 B | **41,824,968 B** | **−13.15%** |
| declarations | Parse / Bind / Check | 10 / 5 / 35 ms | 10 / 5 / 35 ms | 0 |
| declarations | Total | 85 ms | 81 ms | −4 ms |
| declarations | CLR allocated | 25,707,216 B | 25,398,880 B | −1.20% |
| declarations | CLR managed | 14,092,536 B | 13,770,216 B | −2.29% |

### 3.3 官方配对：安静窗口 r120-final vs tsrs PGO（15 对，控制组 p95 9.84%，达到 G0）

- 21 项 geomean **1.2158**；分组：启动 1.2188 / medium 1.2657 / tiny 1.0422 / PR 1.2878 / 其它 1.1152。
- huge **0.9280 [0.916, 0.940]**（188.54 vs 203.16 ms）；medium **1.1914 [1.169, 1.210]**；declarations 1.2941 [1.200, 1.485]（宽区间异常点）；medium-checkers-1 1.4000；tiny-files-noemit 0.9799 [0.943, 0.993]；host-paths 1.3400。
- RSS 几何 **1.6847×**；huge 96.32 vs 81.36 MiB（1.184×），medium 48.36 vs 28.32 MiB（1.707×），declarations 46.29 vs 26.44 MiB（1.751×）。
- 说明：本批前两次对 tsrs 运行控制组 p95 为 53.18% 与 17.13%，未达 G0；第三次 9.84% 作为安静窗口结果记录。declarations 的宽区间与高比值在该批次出现波动，确定性分配与 RSS 不受影响。

### 3.4 官方配对：r120-final vs r119-final（15 对，控制组 p95 22.87%，耗时仅方向）

- 21 项 geomean **0.9933**；分组：启动 1.0026 / medium 0.9907 / tiny 1.0042 / PR 0.9977 / 其它 0.9595。
- huge **0.9115 [0.880, 0.952]**（208.04→189.62 ms）；medium 0.9954 [0.979, 1.012]；declarations 0.9749 [0.878, 0.998]；medium-checkers-1 0.9899；tiny-files-noemit 1.0082。
- RSS 配对几何 **0.9977**；huge 98.43→96.28 MiB（−2.15 MiB），medium 48.77→48.37 MiB（−0.40 MiB），declarations 46.68→46.29 MiB（−0.39 MiB）。
- 该批控制组噪声较大，huge 的收益与确定性 207→193 ms、managed −13.15% 及分配 −2.69% 相互印证。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r120-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r120-final-all --binary built/r120-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r120-final-inc --binary built/r120-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r120/pkg.mjs r120-final built/r120-final
node built/perf-r120/alloc-r120.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r119/manifest-r119-final.json \
  --manifest built/perf-r120/manifest-r120-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r120/AB-final2-vs-r119-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r120-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r120/AB-final2-vs-tsrs-pgo
node built/perf-r120/charts.mjs
```

## 5. 限制与下一步

- medium/declarations RSS 仍为 1.707×/1.751×；本轮裁剪只回收约 0.4 MiB RSS 与 1.2~1.3% 分配，剩余差距包括 NativeAOT 固定运行时基线（version 12.4 vs tsrs 5.2 MiB）、约 14 MB live managed 之外的 GC 堆驻留，以及 checker/symbol/type 表示层。
- 下一步表示层候选：把 `PropertySignature`/`PropertyAssignment` 等热点类的 Nullable 子字段建成 extras 对象（预计再省 16 B/节点，但需验证 getter 开销）、减少每个节点固定的 `BindingId`/`BindingFlags` 字段（需要保留任意 NodeFlags 契约的侧表设计）、以及 checker 保留图/符号表紧凑化。
- huge 已到 188.5 ms vs tsrs 203.2 ms（安静批），但 medium/PR/startup 仍落后；G0 只在第三次安静批达到 9.84%，其余批次控制组噪声 17~53%，需要稳定环境复测。
