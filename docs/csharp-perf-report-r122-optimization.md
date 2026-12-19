# r122 优化报告：SyntaxNode 打包 Kind/BindingId 与 BindingFlags 懒覆盖（2026-12-19）

## 1. 结论

r122 针对 hot AST 的固定绑定字段做表示层改造：把 `SyntaxNode.Kind` 与 `BindingId` 打包进一个 word，并把 `BindingFlags` 移出每个节点，只有发生 flag 覆盖时才写入弱引用表。

- **基础节点从 48 B 降到 40 B**（实测：`TokenNode` 40 B、`KeywordTypeNode` 40 B、`IdentifierNode` 64 B、`NumericLiteralNode` 64 B、`PropertySignature`/`PropertyAssignment` 72 B），全部 AST 节点统一省 8 B。
- **实现**：
  - `SyntaxNode` 使用 `kindAndBinding` 单字段：低 9 位 `SyntaxKind`（当前最大 350），高 23 位 `BindingId`；溢出 id 走 `ConditionalWeakTable<SyntaxNode, OverflowBindingId>` 弱表兜底，不改变对外语义。
  - `BindingFlags` 不再是每个节点的字段：getter 无覆盖时返回 `node.Flags`，setter 仅在与 `node.Flags` 不同时写入 `ConditionalWeakTable<SyntaxNode, BindingFlagsBox>`；`ClearBindingState` 清理覆盖。`ProgramGraphTests` 的任意 `NodeFlags.Synthesized | ThisNodeHasError` 改写通过弱表保持。
  - `BoundSourceFile.Data` 不再为每个绑定节点复制 flags；`NodeBinding.Flags` 与测试/AstEncoder 的直接 `node.BindingFlags` 读取走同一覆盖语义。
  - 首版 CWT 写入使用捕获 lambda 导致 medium/declarations 分配回升约 +1%；改为 `TryGetValue` + `Add` 的无闭包写法后恢复并达到最终收益。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−1.92%**、huge **−3.44%**、declarations **−2.12%**；对 r93 为 **−60.89% / −76.71% / −56.07%**。
- **确定性保留内存/相位**：`CLR managed` medium **−3.51%**、huge **−6.25%**、declarations **−3.49%**；各相位 Parse/Bind/Check/Emit 持平或 ±1 ms，总耗时 medium 99→95 ms、huge 180→180 ms、declarations 85→79 ms。
- **官方配对 vs r121-final**（15 对，控制组 p95 34.67%，耗时仅方向）：21 项 geomean **0.9975**；RSS 配对几何 **0.9950×**（huge 95.23→92.50 MiB，medium 48.14→47.60 MiB，declarations 46.08→45.53 MiB）。
- **官方配对 vs tsrs PGO**（15 对，控制组 p95 **5.78% ≤ 10%，达到 G0**）：21 项 geomean **1.2200**；huge **0.9251 [0.907,0.949]**（187.47 vs 202.65 ms），medium 1.2113 [1.184,1.230]，declarations 1.3365 [1.173,1.533]（宽区间异常点），tiny-files-noemit 0.9933；RSS 几何 **1.6628×**（huge 1.065×，medium 1.681×，declarations 1.722×）。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r122-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r122-final-inc)`；safety **96/96 pass**；架构 169 edges/305 types。
- **最终二进制**：`built/r122-final/tsgo-cs.exe` sha256 `2fe5c7babca5a6bb2af94f27900e66d63ba633b1cc1eb776507618212a1f17d9`，29,892,608 B。

## 2. 改动与归因

### A. Kind/BindingId 单 word 打包

- `SyntaxNode` 移除 `public SyntaxKind Kind { get; }` 自动属性 backing 与 `int BindingId` 字段，改为 `private uint kindAndBinding`：
  - `Kind => (SyntaxKind)(kindAndBinding & 0x1FF)`，构造时校验当前 351 个 SyntaxKind 均在 9 位内。
  - `BindingId => (int)(kindAndBinding >> 9)`；正常 id 范围 1..8,388,606；达到 23 位上限时以保留值标记并通过 `OverflowBindingIds` 弱表保存完整 id，`CheckBindingId` 路径保持兼容。
- 归因：`Kind` 和 `BindingId` 原本占 8 B，而 Kind 实际只需 9 bit；打包后节点数据从 32 B 变为 28 B，再移除 `BindingFlags` 字段后为 24 B，对象尺寸从 48 B 变成 40 B。

### B. BindingFlags 懒覆盖弱表

- `SyntaxNode.BindingFlags` 改为属性：默认直接返回 `Flags`；覆盖值保存在 `ConditionalWeakTable<SyntaxNode, BindingFlagsBox>`，键为弱引用，不阻止 AST 回收。
- 热点参考：medium 的 `Data(node)` 约 3.1 万个节点；原先每个节点都为 `BindingFlags` 复制一份 parser flags，而实际发生改写的节点只占很小比例（包导出/容器 reachability/错误传播）。懒覆盖既省 4 B/节点，又避免为未改写节点分配任何侧对象。
- 修正：首版 `GetValue(this, _ => new BindingFlagsBox(value))` 每次创建捕获闭包，导致额外分配；改成 `TryGetValue/Add` 后关闭该项开销。
- `ClearBindingState` 清理覆盖项，克隆/重绑定语义保持；`NodeBinding.Flags`、`AstEncoder`、`BindingSyntax` 测试直接读取均通过。

### C. 与 r121 extras 的组合

- r121 已将 `PropertySignature`/`PropertyAssignment` 的可选字段移入 `OptionalFields`；本轮的 8 B 基础节点缩减叠加在上面：四类高频成员节点最终尺寸为 `PropertySignature` 72 B、`PropertyAssignment` 72 B、`Identifier` 64 B、字面量 64 B。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r122/alloc-r122.json`，3 次交替中位）

| 夹具 | r93 基线 | r121-final | r122-final | 对 r121 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 27,845,488 B | **27,310,016 B** | **−1.92%** | **−60.89%** |
| huge-file | 339,276,120 B | 81,820,976 B | **79,002,952 B** | **−3.44%** | **−76.71%** |
| declarations | 56,343,288 B | 25,287,664 B | **24,751,456 B** | **−2.12%** | **−56.07%** |

### 3.2 确定性相位与保留内存（5/3 轮交替中位）

| 夹具 | 指标 | r121-final | r122-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check / Emit | 10 / 5 / 33 / 15 ms | 10 / 5 / 34 / 16 ms | 0 / 0 / +1 / +1 ms |
| medium | Total | 99 ms | 95 ms | −4 ms |
| medium | CLR managed | 13,583,160 B | 13,105,840 B | −3.51% |
| huge-file | Parse / Bind / Check / Emit | 32 / 10 / 30 / 63 ms | 31 / 11 / 31 / 64 ms | −1 / +1 / +1 / +1 ms |
| huge-file | Total | 180 ms | 180 ms | 0 |
| huge-file | CLR managed | 40,777,352 B | 38,229,592 B | −6.25% |
| declarations | Parse / Bind / Check / Emit | 10 / 5 / 35 / 9 ms | 10 / 5 / 34 / 9 ms | 0 / 0 / −1 / 0 ms |
| declarations | Total | 85 ms | 79 ms | −6 ms |
| declarations | CLR managed | 13,621,016 B | 13,146,072 B | −3.49% |

### 3.3 官方配对：r122-final vs r121-final（15 对，控制组 p95 34.67%，耗时仅方向）

- 21 项 geomean **0.9975**；分组 启动 0.9912 / medium 0.9994 / tiny 0.9970 / PR 0.9986 / 其它 0.9979。
- huge **0.9980 [0.988,1.008]**（185.69 vs 186.05 ms），medium 0.9910 [0.981,1.019]，declarations 0.9921 [0.981,1.024]。
- RSS 配对几何 **0.9950**；huge 95.23→92.50 MiB（−2.73 MiB），medium 48.14→47.60 MiB（−0.54 MiB），declarations 46.08→45.53 MiB（−0.55 MiB）。

### 3.4 官方配对：r122-final vs tsrs PGO（15 对，控制组 p95 5.78%，达到 G0）

- 21 项 geomean **1.2200**；分组 启动 1.2316 / medium 1.2712 / tiny 1.0391 / PR 1.2943 / 其它 1.1100。
- huge **0.9251 [0.907,0.949]**（187.47 vs 202.65 ms）；medium 1.2113 [1.184,1.230]；declarations 1.3365 [1.173,1.533]（宽区间异常点）；medium-checkers-1 1.4013；tiny-files-noemit 0.9933。
- RSS 几何 **1.6628×**（r121 约 1.678×，r120 安静批 1.6847×）；huge 92.50 vs 86.82 MiB（1.065×），medium 47.71 vs 28.39 MiB（1.681×），declarations 45.55 vs 26.46 MiB（1.722×）。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r122-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r122-final-all --binary built/r122-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r122-final-inc --binary built/r122-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r122/pkg.mjs r122-final built/r122-final
node built/perf-r122/alloc-r122.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r121/manifest-r121-final.json \
  --manifest built/perf-r122/manifest-r122-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r122/AB-final-vs-r121-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r122-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r122/AB-final-vs-tsrs-pgo
node built/perf-r122/charts.mjs
```

## 5. 限制与下一步

- medium/declarations RSS 仍为 1.681×/1.722×；r122 把基础节点压到 40 B（理论下限受 Parent 8 B + 4 个标量字段 16 B 约束），剩余差距主要是 NativeAOT 固定基线、GC 堆驻留与 checker/symbol/type 图。
- 下一步候选：Identifier/Literal 的文本表示压缩（需要 SourceText 引用或压缩 offset/length 方案，且 Text 访问很热需先证明速度）、`Symbol` 96 B 结构的成员/导出表懒 extras 化、`CheckerLinks`/符号表紧凑化。
- 确认过 `BindingId` 23 位正常范围（8,388,606 个 BoundSourceFile）带溢出弱表兜底；CWT 弱表只在 flag 覆盖时分配，但每次 `NodeBinding.Flags` 读取仍需一次弱表查询，后续若 profiling 显示需要可为热路径增加无覆盖快路径。
