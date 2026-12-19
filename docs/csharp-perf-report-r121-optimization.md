# r121 优化报告：PropertySignature/PropertyAssignment 可选字段 extras 化（2026-12-19）

## 1. 结论

r121 落地 hot AST 轻量表示层候选：把 `PropertySignatureDeclarationNode` 与 `PropertyAssignmentNode` 的 3 个大多为 null 的字段移入懒分配 `OptionalFields` 对象，节点从 96 B 降到 80 B。

- **表示层**：
  - `PropertySignatureDeclarationNode`：保留 `Name`、`Type` 内联；`Modifiers`、`PostfixToken`、`Initializer` 移入 `OptionalFields`。
  - `PropertyAssignmentNode`：保留 `Name`、`Initializer` 内联；`Modifiers`、`PostfixToken`、`Type` 移入 `OptionalFields`。
  - 实测对象尺寸：两者均 80 B（r120 为 96 B）；只有设置非 null 可选字段时才分配约 40 B 的 `OptionalFields`。medium/huge 的普通接口成员与对象属性三者均为 null，不分配 extras。
  - 同步更新 `csharp/tools/generate-ast.mjs`，对这两个类跳过内联属性声明并生成同样的 storage 代码；首版单独 partial 文件被 architecture-check 判为 hand-written public type，已把代码并回 generated 类内并删除独立文件。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−0.59%**、huge **−1.27%**、declarations **−0.57%**；对 r93 为 **−60.14% / −75.88% / −55.12%**。
- **getter 开销检查**：确定性相位中 parse/bind/check/emit 均持平或 ±1 ms 内，无回归；medium 总耗时 99→94 ms（噪声内改善），huge 182→178 ms，declarations 79→79 ms；`CLR managed` medium **−1.11%**、huge **−2.50%**、declarations **−1.02%**。
- **官方配对 vs r120-final**（15 对，控制组 p95 24.76%，耗时仅方向）：21 项 geomean **0.9993**；huge 1.0029 [0.907,1.040]（188.44 vs 187.89 ms），medium 1.0122，declarations 0.9936；RSS 配对几何 **0.9968×**（huge 96.27→95.24 MiB，medium 48.35→48.16 MiB，declarations 46.25→46.12 MiB）。
- **对 tsrs PGO**：本轮 4 次配对控制组 p95 分别为 47.83%、47.39%、32.09%、19.69%，均未达到 G0，机器噪声大；最低噪声批 geomean 1.2156，huge **0.9308 [0.917,0.954]**，medium 1.1945，declarations 1.2976；RSS 约 **1.672~1.678×**。未获得新的安静窗口 G0 批次，沿用 r120 安静批 9.84% 作为最近 G0 证据。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r121-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r121-final-inc)`；safety 首轮 95/96（已知 `--emit-foundations-safety` 偶发失败），单独复跑通过，全量重跑 **96/96 pass**；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
- **最终二进制**：`built/r121-final/tsgo-cs.exe` sha256 `7901dc4433a8cc2eaeed599ec3da1427eccb6d618ff7565d2394947b509ee630`，29,868,544 B。

## 2. 改动与归因

### A. 可选字段 extras 化

- `Ast/Nodes.generated.cs` 中两个 hot class 的字段实现：
  - `PropertySignatureDeclarationNode`：`Name`、`Type` 直接字段，其余可选字段由 `private OptionalFields? optional` 承载；getter 为 `optional?.Field`，setter 对 null 做早退，仅在非 null 时 `optional ??= new OptionalFields()`。
  - `PropertyAssignmentNode`：`Name`、`Initializer` 直接字段，其余同上。
- 归因：medium 有 4,839 个 PropertySignature 与 4,608 个 PropertyAssignment，huge 各有 32,768 个；这批成员的可选三字段在 fixture 中基本为 null。每个节点省 16 B，同时不会为未使用字段触发对象分配。getter 多一次空条件读取，确定性相位未观察到可测回退。
- generator 同步：`generate-ast.mjs` 新增 `compactedProperties` 映射，跳过这三个内联属性声明并在类内生成 `OptionalFields` 与属性实现。独立 `PropertyNodeStorage.cs` 因 architecture-check 将 hand-written public partial 判为新公开类型，已合并进 `Nodes.generated.cs` 并移除。

### B. 失败与未采用

- 独立 public partial storage 文件被 `architecture-check.mjs` 拒绝（新公开类型无跨程序集使用），已合并到 generated 文件修复，未改变公开 API。
- `BindingId`/`BindingFlags` 固定字段压缩仍需保留任意 `NodeFlags` 契约，本轮未采用；NodeList 2/3 元素 inline 在 r119 已证明 medium 回退，未重试。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r121/alloc-r121.json`，3 次交替中位）

| 夹具 | r93 基线 | r120-final | r121-final | 对 r120 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 27,997,016 B | **27,831,056 B** | **−0.59%** | **−60.14%** |
| huge-file | 339,276,120 B | 82,876,752 B | **81,821,256 B** | **−1.27%** | **−75.88%** |
| declarations | 56,343,288 B | 25,431,744 B | **25,286,984 B** | **−0.57%** | **−55.12%** |

### 3.2 确定性相位与 getter 开销（5/7 轮交替中位）

| 夹具 | 指标 | r120-final | r121-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check / Emit | 10 / 5 / 34 / 15 ms | 10 / 5 / 34 / 15 ms | 0 |
| medium | Total | 99 ms | 94 ms | −5 ms（噪声内） |
| medium | CLR managed | 13,733,096 B | 13,580,352 B | −1.11% |
| huge-file | Parse / Bind / Check / Emit | 32 / 10 / 30 / 63 ms | 32 / 10 / 29 / 62 ms | 0 / 0 / −1 / −1 ms |
| huge-file | Total | 182 ms | 178 ms | −4 ms |
| huge-file | CLR managed | 41,824,832 B | 40,777,680 B | −2.50% |
| declarations | Parse / Bind / Check / Emit | 10 / 5 / 34 / 9 ms | 10 / 5 / 34 / 9 ms | 0 |
| declarations | Total | 79 ms | 79 ms | 0 |
| declarations | CLR managed | 13,761,528 B | 13,621,088 B | −1.02% |

### 3.3 官方配对：r121-final vs r120-final（15 对，控制组 p95 24.76%，耗时仅方向）

- 21 项 geomean **0.9993**；huge **1.0029 [0.907,1.040]**（188.44 vs 187.89 ms），medium 1.0122，declarations 0.9936。
- RSS 配对几何 **0.9968**；huge 96.27→95.24 MiB（−1.03），medium 48.35→48.16 MiB（−0.19），declarations 46.25→46.12 MiB（−0.13）。
- 控制组噪声大，时间仅作方向；确定性分配与 managed/RSS 改善一致。

### 3.4 官方配对：r121-final vs tsrs PGO（15 对，4 批均未达 G0）

| 批次 | 控制组 p95 | geomean | huge | medium | declarations | RSS 几何 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| AB-final | 47.83% | 1.2114 | 0.9374 | 1.2009 | 1.2641 | 1.6776× |
| AB-final2 | 47.39% | 1.2180 | 0.9272 | 1.2034 | 1.2550 | 1.6798× |
| AB-final3 | 32.09% | — | — | — | — | — |
| AB-final4 | 19.69% | 1.2156 | 0.9308 | 1.1945 | 1.2976 | 1.6715× |

本轮机器噪声较高，无 ≤10% 的安静批；huge 在各批均保持约 0.93 的优势，medium 约 1.19~1.20，declarations 约 1.25~1.30 波动，RSS 约 1.67~1.68×。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r121-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r121-final-all --binary built/r121-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r121-final-inc --binary built/r121-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r121/pkg.mjs r121-final built/r121-final
node built/perf-r121/alloc-r121.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r120/manifest-r120-final.json \
  --manifest built/perf-r121/manifest-r121-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r121/AB-final-vs-r120-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r121-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r121/AB-final-vs-tsrs-pgo
node built/perf-r121/charts.mjs
```

## 5. 限制与下一步

- medium/declarations RSS 约 1.70×/1.74×，本轮只回收约 0.2/0.13 MiB RSS；hot AST 仍有 `BindingId`/`BindingFlags` 固定字段、Identifier 72 B、Literal 72 B 等对象，以及 checker 保留图/符号表。
- 下一步候选：把 `BindingId`/`BindingFlags` 移入兼容任意 `NodeFlags` 的紧凑侧表、Identifier/Literal 文本表示压缩、checker `links`/符号图紧凑化；NodeList 保持 r119 单元素内联。
- tsrs 安静窗口本轮未拿到 ≤10% 控制组批次（4 批 19.69~47.83%），G0 需继续在稳定环境复测；r120 的 9.84% 仍是最近达标记录。
