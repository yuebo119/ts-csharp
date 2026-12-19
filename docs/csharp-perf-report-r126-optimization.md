# r126 优化报告：TypeNodeLinks/SymbolNodeLinks/DeclaredTypeLinks 句柄化（2026-12-19）

## 1. 结论

r126 落地三类单值 LinkStore 的包装对象消除：把 `TypeNodeLinks`、`SymbolNodeLinks`、`DeclaredTypeLinks` 从每项一个对象改为轻量句柄结构，值直接存入 RefMap。

- **改动**：
  - `TypeNodeLinks` 改为 readonly struct 句柄（`store` + `node`），`ResolvedType` 直接存于 `RefMap<SyntaxNode, Type>`；稀有 `OuterTypeParameters` 放入每个 `TypeNodeLinkStore` 实例持有的 `ConditionalWeakTable<SyntaxNode, OuterTypeParametersBox>`。
  - `DeclaredTypeLinks` 与 `SymbolNodeLinks` 改为句柄结构 + 通用 `SingleLinkStore<TKey,TValue>`，值直接存 `RefMap<Symbol, Type>` / `RefMap<SyntaxNode, Symbol>`。
  - 为句柄结构补充 `==`/`!=`/`Equals`/`GetHashCode`，保留已有测试的 store 隔离比较语义。
- **修正**：首版把 `OuterTypeParameterOverrides` 写成静态 CWT 以 `SyntaxNode` 为键，跨 checker 共享了外层类型参数，`mapped1` 与 `inc512` 出现 “Types from different checker contexts cannot be combined” 与输出差异；改为每个 `TypeNodeLinkStore` 实例字段后，15 夹具字节码通过。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−0.98%**、declarations **−0.92%**、huge **−0.33%**；对 r93 为 **−63.12% / −58.45% / −77.03%**（按 medium / declarations / huge 顺序）。
- **确定性保留内存/相位**（7 轮交替中位）：`CLR managed` medium **−1.76%**、huge **−1.05%**、declarations **−1.78%**；Parse/Bind/Emit 持平或小幅改善，Check medium +1 ms（噪声内），总耗时 medium 97→97、huge 181→177 ms、declarations 79→78 ms。
- **官方配对 vs r125-final**（15 对，控制组 p95 32.24%，耗时仅方向）：21 项 geomean **1.0029**；huge 1.0202 [0.938,1.064]，medium 0.9970，declarations 0.9945；RSS 配对几何 **0.9996**（huge 91.79→91.56 MiB、medium 46.89→46.73 MiB、declarations 44.99→44.90 MiB）。
- **官方配对 vs tsrs PGO**：两批控制组 p95 分别为 35.02% 与 31.05%，均未达 G0；第一批 geomean **1.2170**、huge **0.9307 [0.904,0.976]**、medium 1.2140、declarations 1.2620、RSS **1.6559×**；第二批 geomean **1.2154**、huge **0.9070**、medium 1.2022、declarations 1.2373、RSS **1.6527×**。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r126-c-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r126-c-inc)`；safety **96/96 pass**；架构 169 edges/305 types。
- **最终二进制**：`built/r126-final/tsgo-cs.exe` sha256 `ba5655013996a037b837f3ba43d1822d4576ced9bbdf942b58491bb6ac1cbf68`，29,901,824 B。

## 2. 改动与归因

### A. 三类 LinkStore 句柄化

- r124 量化 medium 的 LinkStore 创建分布：`TypeNodes` 6,146、`DeclaredTypes` 1,568、`SymbolNodes` 1,538；每项原本各占一个 24 B 包装对象。改为：
  - `TypeNodeLinkStore`：`RefMap<SyntaxNode, Type>` 直接保存已解析类型；句柄 `TypeNodeLinks` 只含 store 与节点引用；外层类型参数放逐 store 的弱表。
  - `DeclaredTypeLinkStore`：`SingleLinkStore<Symbol, Type>`；`DeclaredTypeLinks.DeclaredType` 属性读写直接走 map。
  - `SymbolNodeLinkStore`：`SingleLinkStore<SyntaxNode, Symbol>`；`SymbolNodeLinks.ResolvedSymbol` 属性读写直接走 map。
- 归因：medium/declarations 分别消除约 9,250 / 9,270 个 24 B 包装对象，总分配各降约 230 KB（−0.92~0.98%），`CLR managed` 降约 1.8%；huge 消除约 11k 个包装对象，分配降 0.33%。
- 语义：原 `LinkStore.Get` 会立即创建空包装对象，新句柄按需在首次设置 non-null 值时建项；`TryGet`/`Has` 仍按有效值判断。测试 `SymbolNodes.Get(use) != otherLinks.SymbolNodes.Get(use)` 由句柄 `store` 引用比较支持。
- 修正：`OuterTypeParameterOverrides` 必须按 checker 的 `TypeNodeLinkStore` 隔离，不能静态共享；否则并发 checker 会拿到另一 TypeContext 的外层参数。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r126/alloc-r126.json`，3 次交替中位）

| 夹具 | r93 基线 | r125-final | r126-final | 对 r125 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 26,006,248 B | **25,750,912 B** | **−0.98%** | **−63.12%** |
| declarations | 56,343,288 B | 23,627,816 B | **23,410,800 B** | **−0.92%** | **−58.45%** |
| huge-file | 339,276,120 B | 78,204,376 B | **77,944,408 B** | **−0.33%** | **−77.03%** |

### 3.2 确定性相位与保留内存（7 轮交替中位）

| 夹具 | 指标 | r125-final | r126-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check / Emit | 10 / 5 / 34 / 15 ms | 10 / 5 / 35 / 15 ms | 0 / 0 / +1 / 0 ms |
| medium | Total | 97 ms | 97 ms | 0 |
| medium | CLR managed | 12,364,960 B | 12,146,744 B | −1.76% |
| huge-file | Parse / Bind / Check / Emit | 31 / 11 / 31 / 64 ms | 31 / 10 / 31 / 62 ms | 0 / −1 / 0 / −2 ms |
| huge-file | Total | 181 ms | 177 ms | −4 ms |
| huge-file | CLR managed | 37,405,616 B | 37,013,600 B | −1.05% |
| declarations | Parse / Bind / Check / Emit | 10 / 5 / 35 / 9 ms | 10 / 5 / 35 / 9 ms | 0 |
| declarations | Total | 79 ms | 78 ms | −1 ms |
| declarations | CLR managed | 12,397,168 B | 12,176,320 B | −1.78% |

### 3.3 官方配对：r126-final vs r125-final（15 对，控制组 p95 32.24%，耗时仅方向）

- 21 项 geomean **1.0029**；分组 启动 0.9985 / medium 1.0023 / tiny 1.0020 / PR 1.0048 / 其它 1.0069。
- huge 1.0202 [0.938,1.064]（189.66 vs 185.90 ms）；medium 0.9970 [0.976,1.016]；declarations 0.9945 [0.952,1.007]；medium-checkers-1 1.0132。
- RSS 配对几何 **0.9996**；huge 91.79→91.56 MiB（−0.23），medium 46.89→46.73 MiB（−0.16），declarations 44.99→44.90 MiB（−0.09）；medium-checkers-1 44.40→44.25 MiB。

### 3.4 官方配对：r126-final vs tsrs PGO（15 对，两批均未达 G0）

| 批次 | 控制组 p95 | geomean | huge | medium | declarations | RSS 几何 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| AB-final | 35.02% | 1.2170 | 0.9307 [0.904,0.976] | 1.2140 | 1.2620 | 1.6559× |
| AB-final2 | 31.05% | 1.2154 | 0.9070 | 1.2022 | 1.2373 | 1.6527× |

- 第一批 RSS 明细：huge 1.131×、medium 1.647×、declarations 1.697×。
- 本轮机器噪声仍偏高，未取得 ≤10% 的安静批；r122 安静批 5.78% 仍是最近 G0 记录。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r126-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r126-c-all --binary built/r126-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r126-c-inc --binary built/r126-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r126/pkg.mjs r126-final built/r126-final
node built/perf-r126/alloc-r126.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r125/manifest-r125-final.json \
  --manifest built/perf-r126/manifest-r126-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r126/AB-final-vs-r125-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r126-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r126/AB-final-vs-tsrs-pgo
node built/perf-r126/charts.mjs
```

## 5. 限制与下一步

- medium/declarations RSS 约 1.647×/1.697×（r125 约 1.652×/1.702×）；本轮回收约 0.1~0.2 MiB RSS 与 0.9~1.0% 分配，`TypeNodeLinks` 等对象消除收益已在分配/受管堆上体现，RSS 受 GC 堆粒度影响较小。
- 下一步候选：`ValueSymbolLinks` 进一步内联或消除对象（约 10.8k 个/夹具）、Identifier/Literal 独立不可变 source slice、`Symbol` 剩余 Parent/ExportSymbol 按需存储。
- 本轮两批 tsrs 控制组噪声 31.05~35.02%，未达 G0；需稳定环境复测。
