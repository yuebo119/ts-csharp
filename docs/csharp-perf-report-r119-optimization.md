# r119 优化报告：AST 节点/NodeList 紧凑化、const 导出变量绑定快路修正（2026-12-19）

## 1. 结论

r119 针对 medium/declarations 的 RSS 与 AST 布局，以及 huge-file 的 parse/bind 做了三类改动，并修正了 r117/r118 遗留的一个 `const` 快路条件错误：

- **AST/NodeList 紧凑化**：`NodeList` 单元素列表内联到 `storage` 槽（不再为单元素列表分配 `SyntaxNode[]` 包装），并移除 `SyntaxNode.identityHash` 字段（改为 `RuntimeHelpers.GetHashCode`），基础节点布局从 56 B 降到 48 B；2 元素内联因对象增大 16 B 导致 medium managed 多出约 160 KB，已回退。
- **huge bind 15→11 ms**：根因是 `NodeFlags.AwaitUsing = Const | Using`，r117/r118 的 `(listFlags & (NodeFlags.Using | NodeFlags.AwaitUsing)) != 0` 把 `const` 误判为 await using，导致 huge 夹具的 16,384 个 `export const` 从未进入导出变量快路。改为检查 `NodeFlags.Using` 后，huge bind 从 **15 ms 降到 11 ms**；同时补充顶层简单导出变量语句的整体快路、`SymbolTable` 两表预留写入和源文件符号/本地表/导出表缓存。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−1.85%**、huge **−3.39%**、declarations **−2.06%**；对 r93 为 **−59.42% / −74.90% / −54.31%**。
- **峰值 RSS**（官方配对中位）：对 r118-final 几何 **0.9942×**（huge 101.4→98.4 MiB，medium 49.3→48.8 MiB，decl 47.1→46.6 MiB）；对 tsrs PGO 几何 **1.6893×**（r118 为 1.7034×），medium/decl 仍为 1.715×/1.762×。
- **官方配对（噪声大，耗时仅方向）**：对 r118-final 21 项 geomean **0.9947**，控制组 p95 29.14%；对 tsrs PGO 21 项 geomean **1.2147**，控制组 p95 27.31%，未达 G0（≤10%）。确定性分配与 RSS 是本轮强证据。
- **失败试验（已回退）**：移除 `LooksLikeSimpleObjectLiteral`/`LooksLikeSimpleTypeLiteral` 原始字节预检、改为投机解析单趟尝试，huge parse 仅省约 1 ms、12.5 KB parse 分配，却让 medium/declarations 复杂字面量在回滚前分配 AST，总分配回升 +1.49%/+1.67%，因此恢复预检；试图像 `BindingFlags` 压缩进 `identityHash` 高 7 位，因 `NodeBinding.Flags` 任意 `NodeFlags` 契约被 `--program-safety` 拒绝，已回退并恢复完整 `BindingFlags` 字段。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r119-final2-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r119-final2-inc)`；safety **96/96 pass** + content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
- **最终二进制**：`built/r119-final/tsgo-cs.exe` sha256 `c1e565f421e0fecabe86eaa825019c2c959e8218ddc03ddcf9053ef312da7a7d`，29,876,224 B。

## 2. 改动与归因

### A. NodeList 单元素内联

- `Ast/SyntaxNode.cs`：`NodeList.storage` 从 `SyntaxNode[]?` 改为 `object?`，`count == 1` 时直接存节点引用；新增 `NodeList(SyntaxNode first, ...)` 构造；`this[]`、`IndexOf`、`AsSpan`、集合枚举、`Map` 均支持单节点形态；`AsSpan` 用 `Unsafe.As` 将槽直接视作 `SyntaxNode` 引用，避免再分配单元素数组。
- `Syntax/Parser.Stack.cs`：`NodeBuilder.ToNodeList(start,end)` 在 `Count == 1` 时直接交出单个节点，0 个保持共享空数组，≥2 个交给 `Detach` 的精确数组；解析器各列表构造点改用 `ToNodeList`。
- `Binding/SemanticSyntax.cs`：`HasModifier` 改为索引循环，避免为单元素列表走 `AsSpan`。
- 结果：r118→r119 确定性分配最初下降约 0.27%/0.62%/0.29%（medium/huge/declarations），无时间回退。2 元素内联版本使 `NodeList` 对象大 16 B，medium managed 多约 160 KB，已回退。

### B. 移除 `SyntaxNode.identityHash` 缓存字段

- `Ast/SyntaxNode.cs`：删除 `identityHash` 及线程本地 ID 分配器，`GetHashCode()` 与 `CachedIdentityHash()` 改走 `RuntimeHelpers.GetHashCode(this)`；`ShallowClone` 不再重算身份哈希。
- 紧凑化效果：基础节点数据字段从 36 B 降到 32 B，受 8 B 对齐约束，节点对象从 56 B 降到 48 B；`Alloc parse` 在 medium/huge/declarations 分别下降 **3.08% / 7.82% / 7.08%**，总分配下降 **1.94% / 3.40% / 2.06%**；`CachedIdentityHash` 唯一调用点是 `RefMap`，仍保持对象同一性哈希语义。
- 失败试验：把 binder 的 7 个 `NodeFlags` 位塞入 `identityHash` 高 7 位以去掉 `BindingFlags` 字段，`--program-safety` 在 `ProgramGraphTests.cs:176` 失败（测试写入 `NodeFlags.Synthesized` 与 `ThisNodeHasError`，7 位映射丢弃了它们），证明 `NodeBinding.Flags` 必须保留任意 `NodeFlags`，已恢复独立字段与 `BoundSourceFile.Data` 的 `BindingFlags = node.Flags` 初始化。

### C. Binder：修正 `const` 导出变量快路并压缩符号表写入

- 根因：`NodeFlags.AwaitUsing` 是 `Const | Using` 的组合掩码，原判断 `(listFlags & (NodeFlags.Using | NodeFlags.AwaitUsing)) != 0` 对所有 `const` 都为真，导致 r117/r118 的 `TryFastExportedVariable` 只对 `let` 生效。改为 `(listFlags & NodeFlags.Using) != 0` 后，`const/let` 均进入快路，using/await using 被正确排除。
- 顶层简单导出变量整体快路 `TryFastExportedVariableStatement`：在文件为 TS/TSX 模块、无解析错误、顶层、单声明且类型/初始化器可被 binder 跳过时，直接完成符号创建、`Data(statement).Flow`、名字 Flow、`CheckIdentifier` 和 `Initialized`，跳过 VariableStatement → VariableDeclarationList → VariableDeclaration → Identifier 的多层 `Visit`/`EachChild`。
- 符号表：`TryFastExportedVariable` 通过 `TryCreateFastExportedVariable` 共享核心，缓存源文件符号/本地表/导出表；改用 `SymbolTable.GetValueRefOrAddDefault` 一次预留本地/导出槽，冲突时用新增的 `SymbolTable.Remove` 回滚，避免先 `ContainsKey` 再索引赋值的重复哈希查找。
- 结果：huge-deterministic bind 从 **15 ms 降到 11 ms**（9 次交替中位，0.015→0.011 s）；huge 总耗时约 195→194 ms，parse 33→32 ms；medium/declarations bind 保持 5 ms。`allocBind` 基本持平（huge +0.04%，属于符号表结构不变下的测量噪声）。
- 说明：缓存、预留写入与语句快路作为组合一起测量，未把每个子项单独做隔离 A/B；r119 的 bind 收益主要来自修正 `const` 快路条件。

### D. parse 单趟预检试验（失败并回退）

- 尝试删除 `ExpressionCore`/`TypeCore` 前的 `LooksLikeSimpleObjectLiteral`/`LooksLikeSimpleTypeLiteral` 原始字节预检，直接调用 `TryParseSimpleObjectLiteral`/`TryParseSimpleTypeLiteral` 投机解析，失败时 `RestoreState` 回退，以减少重复字节扫描。
- 结果：huge 的 `Alloc parse` 仅少约 12.5 KB、parse 约 −1 ms；但 medium/declarations 中“首个属性简单、后续表达式复杂”的对象字面量在回退前已经构造并丢弃属性节点，确定性总分配分别回升 **+1.49% / +1.67%**。该方向判定为负收益，已恢复原始字节预检；r119 的 parse 收益来自 AST 字段紧凑化，而非预检合并。

### E. 门禁与复验

- `dotnet build TypeScript.slnx -c Release`：0 警告 0 错误。
- 逐字节夹具：`BYTECHECK-OK (r93-base-all-rebuild == r119-final2-all)`。
- 增量：`INCREMENTAL-OK (r93-base-inc-rebuild == r119-final2-inc)`。
- safety：最终全量 **96/96 pass**，content-mappers exit 0，`SUITE-OK`；中间一次 r119 候选运行出现过已知 `--emit-foundations-safety` 偶发失败，单独复跑通过，恢复预检后的最终全量运行 96/96。
- 架构：`ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。

## 3. 数据

### 3.1 确定性相位（`--extendedDiagnostics --checkers 1`，交替中位；huge 9 轮，其余 5 轮）

| 夹具 | 指标 | r118-final | r119-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse | 10 ms | 10 ms | 0 |
| medium | Bind | 5 ms | 5 ms | 0 |
| medium | Check | 34 ms | 34 ms | 0 |
| medium | Alloc parse | 21,116,200 B | 20,466,464 B | −3.08% |
| medium | Alloc bind | 9,237,552 B | 8,865,304 B | −4.03% |
| medium | Alloc total | 28,842,408 B | 28,283,624 B | −1.94% |
| huge-file | Parse | 33 ms | 32 ms | −1 ms |
| huge-file | Bind | 15 ms | 11 ms | −4 ms |
| huge-file | Check | 30 ms | 31 ms | +1 ms（噪声） |
| huge-file | Alloc parse | 34,878,184 B | 32,150,440 B | −7.82% |
| huge-file | Alloc total | 88,121,952 B | 85,121,416 B | −3.40% |
| declarations | Parse | 10 ms | 10 ms | 0 |
| declarations | Bind | 5 ms | 5 ms | 0 |
| declarations | Alloc parse | 22,219,048 B | 20,645,248 B | −7.08% |
| declarations | Alloc total | 26,250,992 B | 25,711,008 B | −2.06% |

### 3.2 确定性分配曲线（`built/perf-r119/alloc-r119.json`，3 次交替中位）

| 夹具 | r93 基线 | r118-final | r119-final | 对 r118 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 28,863,040 B | **28,330,416 B** | **−1.85%** | **−59.42%** |
| huge-file | 339,276,120 B | 88,142,360 B | **85,150,184 B** | **−3.39%** | **−74.90%** |
| declarations | 56,343,288 B | 26,283,128 B | **25,742,224 B** | **−2.06%** | **−54.31%** |

### 3.3 官方配对 vs r118-final（15 对，控制组 p95 29.14%，未达 G0，耗时仅方向）

- 21 项 geomean **0.9947**；分组：启动 0.9833 / medium 1.0027 / tiny 0.9898 / PR 0.9938 / 其它 0.9938。
- huge **0.9934 [0.973, 1.058]**（202.12→200.78 ms）；medium 0.9868 [0.963, 1.005]；declarations 1.0032 [0.975, 1.018]。
- RSS 配对几何 **0.9942**；huge 101.4→98.4 MiB（−3.0%），medium 49.3→48.8 MiB，declarations 47.1→46.6 MiB。

### 3.4 官方配对 vs tsrs PGO（15 对，控制组 p95 27.31%，未达 G0，耗时仅方向）

- 21 项 geomean **1.2147**；分组：启动 1.2033 / medium 1.2459 / tiny 1.0396 / PR 1.2938 / 其它 1.1786。
- huge **1.0284 [0.983, 1.083]**（207.73 vs 202.00 ms，置信区间跨 1）；medium 1.2018；declarations 1.2035；medium-checkers-1 1.3850；tiny-files-noemit 0.9922。
- RSS 对 tsrs 几何 **1.6893×**（r118 1.7034×）；huge 98.4 vs 81.1 MiB（1.214×），medium 48.7 vs 28.4 MiB（1.715×），declarations 46.6 vs 26.5 MiB（1.762×）。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r119-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r119-final2-all --binary built/r119-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r119-final2-inc --binary built/r119-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r119/pkg.mjs r119-final built/r119-final
node built/perf-r119/alloc-r119.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r118/manifest-r118-final.json \
  --manifest built/perf-r119/manifest-r119-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r119/AB-final-vs-r118-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r119-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r119/AB-final-vs-tsrs-pgo
node built/perf-r119/charts.mjs
```

## 5. 限制与下一步

- huge bind 已从 15 ms 降到 11 ms，剩余时间主要在 35,847 个 Symbol 对象、两棵 16k 项符号表（`Dictionary<Utf8String, Symbol>` 的重复 XxHash3）以及每变量一个 FlowNode；下一步可评估符号表专用哈希缓存或紧凑开放寻址表，需先测行为等价。
- huge parse 32 ms vs tsrs 29 ms，原始字节预检仍占约 4~5 ms 且与词法扫描重复；单趟投机解析在 medium/declarations 造成回退，若要合并必须做到回退前不分配节点（例如字节级验证后直接构造，或从 scanner token 流复制状态）。
- medium/declarations RSS 仍为 1.715×/1.762×。本轮 AST 基础节点 56→48 B 与单元素 NodeList 内联只收回约 1.5~2.1% 分配；剩余差距主要来自每个 hot AST 节点携带的多个虚绑定槽（PropertyAssignment/PropertySignature 各约 112 B、Identifier 约 72 B）以及 checker 保留的符号/类型图，需要更大范围的表示层改造。
- G0：两批控制组 p95 29.14%/27.31% 均未达到 ≤10%，耗时对比仅作方向；需在安静窗口复测。`--emit-foundations-safety` 中间出现过一次已知偶发抖动，最终全量 96/96 通过。
