# r124 优化报告：CheckerLinks/RefMap 紧凑化与装载密度调整（2026-12-19）

## 1. 结论

r124 先量化 medium/declarations 的 LinkStore 创建与字段利用，再做对象字段与 RefMap 容量紧凑化。

- **LinkStore 量化**（`--checkers 1`，medium/declarations）：
  - 总创建 20,148 / 20,148；构成为 `Values` **10,834 / 10,843**、`TypeNodes` **6,146 / 6,171**、`DeclaredTypes` 1,566 / 1,570、`SymbolNodes` 1,538 / 1,549、`Modules` 64 / 65，其余 `MappedSymbols`/`TypeAliases` 各数个。
  - 字段利用：`ValueSymbolLinks` 10,834 个中 `ResolvedType` 10,762、`Target` 4,645、`NameType` 0（declarations 3）、`extra` 37（declarations 40）；`TypeNodeLinks` 6,146 个中 `ResolvedType` 6,146、`OuterTypeParameters` 0（declarations 2）。
- **改动**：
  - `ValueSymbolLinks` 的 `NameType` 并入懒分配 `ValueSymbolLinksExtra`（48 B → 40 B）。
  - `TypeNodeLinks` 的 `OuterTypeParameters` 移入 `ConditionalWeakTable`（32 B → 24 B）。
  - `RefMap` 装载阈值从 2/3 调到 4/5，避免多张表在临界点翻倍（例如 `TypeNodes` 6,146 项由 16,384 槽降为 8,192 槽，并省去扩容复制），同时保留线性探测的快速位掩码索引。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−3.92%**、huge **−0.31%**、declarations **−3.48%**；对 r93 为 **−62.81% / −76.95% / −58.08%**。
- **确定性保留内存/相位**（5 轮交替中位）：`CLR managed` medium **−3.59%**、huge **−0.70%**、declarations **−3.53%**；各相位耗时基本持平（±1 ms，总耗时在噪声内）。
- **官方配对 vs r123-final**（15 对，控制组 p95 40.64%，耗时仅方向）：21 项 geomean **0.9970**；RSS 配对几何 **0.9945×**（huge 92.07→91.78 MiB，medium 47.50→46.93 MiB，declarations 45.47→45.05 MiB；`medium-checkers-1` 45.43→44.39 MiB）。
- **官方配对 vs tsrs PGO**：三批控制组 p95 分别为 54.32%、28.09%、58.91%，本轮未获得安静窗口 G0；第一/二/三批 geomean 1.2068 / 1.2096 / 1.2093，huge 0.9141 / 0.9124 / 0.9112，RSS 几何 1.6570× / 1.6561× / 1.6504×。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r124-b-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r124-b-inc)`；safety **96/96 pass**；架构 169 edges/305 types。
- **最终二进制**：`built/r124-final/tsgo-cs.exe` sha256 `1d9be14f8f75dd85e291bd890dc5e2cd54086a1a1ee7b3954e36b16d60bc3fa4`，29,896,192 B。

## 2. 改动与归因

### A. LinkStore 对象字段紧凑化

- `ValueSymbolLinks`：`ResolvedType`、`Target` 保留直接字段；`NameType` 与已有的 `WriteType`、`Mapper`、`ContainingType`、`FunctionOrConstructorChecked` 一起放入 `ValueSymbolLinksExtra`，仅在设置非 null 值时分配。探针显示 `NameType` 在 medium 为 0 次使用、declarations 仅 3 次，`extra` 仅约 40 个对象，移出后可让 1 万多个对象共享更小的 40 B 布局。
- `TypeNodeLinks`：`OuterTypeParameters` 在 medium 0 个、declarations 2 个非空，移入弱表 `OuterTypeParameterOverrides`；`ResolvedType` 仍是直接字段，常用读取路径没有额外分支。对象 32→24 B。
- 归因：medium/declarations 分别有 10,834/10,843 个 `ValueSymbolLinks` 和 6,146/6,171 个 `TypeNodeLinks`；字段缩减约 0.13 MB 对象分配，叠加下面的 RefMap 后总分配下降约 1 MB。

### B. RefMap 装载阈值 2/3 → 4/5

- `RefMap<TKey,TValue>` 扩容条件由 `(count+1)*3 > length*2` 改为 `(count+1)*5 > length*4`。容量仍为 2 的幂，索引继续用 `hash & (length-1)`，但表可在 0.8 装载度内运行。
- 量化效果：`TypeNodes` 6,146 项从 16,384 槽降到 8,192 槽（少 131 KB），`DeclaredTypes` 1,566 项和 `SymbolNodes` 1,538 项从 4,096 槽降到 2,048 槽（各少 32 KB）；同时免去避免多次扩容时的旧数组分配与复制。
- 试验：曾尝试 7/9（0.777）阈值，medium 分配只改善 −3.57%（4/5 为 −3.92%），说明另一张表也落在临界点；最终采用 4/5。
- 时间：确定性相位 check 在个别夹具 +1 ms，但总耗时变化在 ±2 ms 内；官方对 r123 的计时带宽很宽（控制组 p95 40.64%），未显示可确认的退化。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r124/alloc-r124.json`，3 次交替中位）

| 夹具 | r93 基线 | r123-final | r124-final | 对 r123 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 27,028,680 B | **25,968,112 B** | **−3.92%** | **−62.81%** |
| huge-file | 339,276,120 B | 78,453,896 B | **78,207,608 B** | **−0.31%** | **−76.95%** |
| declarations | 56,343,288 B | 24,473,016 B | **23,621,248 B** | **−3.48%** | **−58.08%** |

### 3.2 确定性相位与保留内存（5 轮交替中位）

| 夹具 | 指标 | r123-final | r124-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check / Emit | 10 / 5 / 34 / 16 ms | 10 / 5 / 35 / 15 ms | 0 / 0 / +1 / −1 ms |
| medium | Total | 92 ms | 90 ms | −2 ms |
| medium | CLR managed | 12,823,464 B | 12,362,832 B | −3.59% |
| huge-file | Parse / Bind / Check / Emit | 31 / 10 / 29 / 62 ms | 31 / 11 / 30 / 62 ms | 0 / +1 / +1 / 0 ms |
| huge-file | Total | 177 ms | 179 ms | +2 ms |
| huge-file | CLR managed | 37,663,904 B | 37,400,896 B | −0.70% |
| declarations | Parse / Bind / Check / Emit | 10 / 5 / 35 / 9 ms | 10 / 5 / 36 / 9 ms | 0 / 0 / +1 / 0 ms |
| declarations | Total | 79 ms | 80 ms | +1 ms |
| declarations | CLR managed | 12,857,264 B | 12,403,264 B | −3.53% |

### 3.3 官方配对：r124-final vs r123-final（15 对，控制组 p95 40.64%，耗时仅方向）

- 21 项 geomean **0.9970**；分组 启动 0.9911 / medium 0.9924 / tiny 1.0080 / PR 1.0033 / 其它 0.9862。
- huge **0.9710 [0.935,1.004]**（184.94 vs 190.46 ms）；medium 0.9936 [0.976,1.002]；declarations 0.9876 [0.967,1.086]；medium-checkers-1 0.9949。
- RSS 配对几何 **0.9945**；huge 92.07→91.78 MiB（−0.29），medium 47.50→46.93 MiB（−0.57），declarations 45.47→45.05 MiB（−0.42）；medium-checkers-1 45.43→44.39 MiB（−1.04）。

### 3.4 官方配对：r124-final vs tsrs PGO（15 对，三批均未达 G0）

| 批次 | 控制组 p95 | geomean | huge | medium | declarations | RSS 几何 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| AB-final | 54.32% | 1.2068 | 0.9141 | 1.2176 | 1.1887 | 1.6570× |
| AB-final2 | 28.09% | 1.2096 | 0.9124 | 1.1909 | 1.2162 | 1.6561× |
| AB-final3 | 58.91% | 1.2093 | 0.9112 | 1.2119 | 1.2044 | 1.6504× |

- 第一批 RSS 明细：huge 91.80 vs 81.01 MiB（1.133×），medium 46.89 vs 28.38 MiB（1.652×），declarations 45.00 vs 26.46 MiB（1.701×）。
- 本轮机器噪声持续偏高（控制组 p95 28.09~58.91%），未取得安静窗口 G0 批；r122 安静批 5.78% 仍是最近记录。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r124-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r124-b-all --binary built/r124-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r124-b-inc --binary built/r124-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r124/pkg.mjs r124-final built/r124-final
node built/perf-r124/alloc-r124.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r123/manifest-r123-final.json \
  --manifest built/perf-r124/manifest-r124-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r124/AB-final-vs-r123-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r124-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r124/AB-final-vs-tsrs-pgo
node built/perf-r124/charts.mjs
```

## 5. 限制与下一步

- medium/declarations RSS 约 1.652×/1.701×（r123 约 1.673×/1.716×），本轮回收约 0.4~0.6 MiB；下一步候选 `Symbol` 的 `Parent`/`ExportSymbol` 进一步布局、Identifier/Literal 独立不可变 source slice、`BindingFlags` CWT 无覆盖快路径，以及进一步降低 ValueSymbolLinks 对象数。
- 本轮未取得 ≤10% 控制组批，G0 需在稳定环境复测；确定性分配与 managed/RSS 是主要证据。
