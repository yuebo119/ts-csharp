# r127 优化报告：ValueSymbolLinks 内联与 SoA 槽表（2026-12-19）

## 1. 结论

r127 将 `ValueSymbolLinks` 从每符号一个对象改为句柄 + 紧凑存储：符号到槽位使用 SoA keys/indices 表，槽位数据用 256 项分块的 `ValueLinkData` 结构保存。

- **改动**：
  - `SymbolValueLinks` 内部移除 `RefMap<Symbol, ValueSymbolLinks>`，改为 `Symbol?[] keys` + `int[] indices` 的 SoA 开放寻址表；槽位数据按 256 项分块存放 `ValueLinkData { ResolvedType, Target, Extra }`（24 B），无逐符号包装对象。
  - `ValueSymbolLinks` 改为 readonly struct 句柄（owner + slot），属性直接访问分块槽位；`ResolvedType`/`Target` 在槽位头部，`NameType`/`WriteType`/`Mapper`/`ContainingType`/`FunctionOrConstructorChecked` 仍走稀有 `ValueSymbolLinksExtra`。
  - 移除 `TransientPropertySymbol.OwnedLinks`，临时属性符号与普通符号统一进入同一内联槽表；保留 `GetOwned` API 兼容原调用点。
  - 句柄补 `==`/`!=`/`Equals`/`GetHashCode`，满足跨 store 隔离比较测试。
- **修正**：首版用 `MapEntry { Symbol?, int }` 16 B 数组，容量翻倍到 16,384 时历史数组分配导致 medium/declarations `CLR allocated bytes` 反而 +0.26%/+0.35%；改为 keys+indices 两个数组（12 B/槽）后转正。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−0.23%**、huge **−0.67%**、declarations **−0.33%**；对 r93 为 **−63.20% / −77.18% / −58.60%**。
- **确定性保留内存/相位**（5 轮交替中位）：`CLR managed` medium **−1.15%**、huge **−1.03%**、declarations **−1.16%**；Parse/Bind/Check/Emit 持平（±1 ms），总耗时 medium 105→105 ms、huge 193→198 ms（噪声）、declarations 86→82 ms。
- **官方配对 vs r126-final**（15 对，控制组 p95 37.51%，耗时仅方向）：21 项 geomean **0.9960**；huge 0.9936 [0.955,1.026]（202.37 vs 203.67 ms），medium 1.0023，declarations 1.0073；RSS 配对几何 **0.9976**（huge 91.59→91.06 MiB、medium 46.71→46.39 MiB、declarations 44.88→44.57 MiB）。
- **官方配对 vs tsrs PGO**：两批控制组 p95 分别为 40.21% 与 27.77%，均未达到 G0；第一批 geomean **1.2055**、huge **0.8832 [0.855,0.900]**、medium 1.2149、declarations 1.2057、RSS **1.6532×**；第二批 geomean **1.2078**、huge **0.8750**、medium 1.2268、declarations 1.2488、RSS **1.6542×**。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r127-b-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r127-b-inc)`；safety **96/96 pass**；架构 169 edges/305 types。
- **最终二进制**：`built/r127-final/tsgo-cs.exe` sha256 `894cf91d94abfd23fb0837162814bb98ba4ca2ef8c5f40977cf8e20de8011df9`，29,919,232 B。

## 2. 改动与归因

### A. ValueSymbolLinks 内联存储

- 背景：r124 量化 medium 有 10,834 个 `ValueSymbolLinks`，每对象约 40 B（ResolvedType/Target/extra 三引用）；虽然 r124 把 NameType 移入 extras，对象本身仍占约 430 KB。
- 实现：
  - SoA map 的 keys 数组保存 `Symbol?`，indices 保存 `int` 槽号；按 4/5 装载阈值扩容并后向移位删除。
  - `ValueLinkData` 块按 `slot >> 8`、`slot & 255` 定位，增长不复制历史槽数据；删除槽进入 free list 复用。
  - 每槽省去单独对象头（原 40 B → 24 B 数据 + 12 B/槽 index 表；略高的表容量由更低单槽开销抵消）。
- 归因：medium 保留堆下降约 120 KB（1.15%），huge 分配下降约 522 KB（0.67%）；`TransientPropertySymbol` 的 `OwnedLinks` 字段同时消失，临时属性符号不再产生独立链接对象。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r127/alloc-r127.json`，3 次交替中位）

| 夹具 | r93 基线 | r126-final | r127-final | 对 r126 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 25,749,368 B | **25,691,328 B** | **−0.23%** | **−63.20%** |
| huge-file | 339,276,120 B | 77,939,152 B | **77,417,072 B** | **−0.67%** | **−77.18%** |
| declarations | 56,343,288 B | 23,406,608 B | **23,328,392 B** | **−0.33%** | **−58.60%** |

### 3.2 确定性相位与保留内存（5 轮交替中位）

| 夹具 | 指标 | r126-final | r127-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check / Emit | 11 / 6 / 37 / 18 ms | 12 / 6 / 38 / 18 ms | +1 / 0 / +1 / 0 ms（噪声） |
| medium | Total | 105 ms | 105 ms | 0 |
| medium | CLR managed | 12,142,992 B | 12,003,200 B | −1.15% |
| huge-file | Parse / Bind / Check / Emit | 33 / 12 / 33 / 69 ms | 33 / 12 / 33 / 69 ms | 0 |
| huge-file | Total | 193 ms | 198 ms | +5 ms（噪声） |
| huge-file | CLR managed | 37,005,904 B | 36,623,120 B | −1.03% |
| declarations | Parse / Bind / Check / Emit | 10 / 5 / 37 / 11 ms | 10 / 6 / 36 / 10 ms | 0 / +1 / −1 / −1 ms |
| declarations | Total | 86 ms | 82 ms | −4 ms |
| declarations | CLR managed | 12,176,648 B | 12,035,480 B | −1.16% |

### 3.3 官方配对：r127-final vs r126-final（15 对，控制组 p95 37.51%，耗时仅方向）

- 21 项 geomean **0.9960**；分组 启动 0.9755 / medium 0.9970 / tiny 0.9935 / PR 1.0035 / 其它 1.0046。
- huge **0.9936 [0.955,1.026]**（202.37 vs 203.67 ms）；medium 1.0023 [0.989,1.063]；declarations 1.0073 [0.985,1.042]；medium-checkers-1 1.0053。
- RSS 配对几何 **0.9976**；huge 91.59→91.06 MiB（−0.53），medium 46.71→46.39 MiB（−0.32），declarations 44.88→44.57 MiB（−0.31）；medium-checkers-1 44.28→44.14 MiB。

### 3.4 官方配对：r127-final vs tsrs PGO（15 对，两批均未达 G0）

| 批次 | 控制组 p95 | geomean | huge | medium | declarations | RSS 几何 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| AB-final | 40.21% | 1.2055 | 0.8832 [0.855,0.900] | 1.2149 | 1.2057 | 1.6532× |
| AB-final2 | 27.77% | 1.2078 | 0.8750 | 1.2268 | 1.2488 | 1.6542× |

- 第一批 RSS 明细：huge 91.09 vs 81.02 MiB（1.124×）、medium 46.41 vs 28.39 MiB（1.635×）、declarations 44.73 vs 26.48 MiB（1.689×）。
- 本轮机器噪声持续偏高，未取得 ≤10% 的安静批；r122 安静批 5.78% 仍是最近 G0 记录。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r127-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r127-b-all --binary built/r127-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r127-b-inc --binary built/r127-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r127/pkg.mjs r127-final built/r127-final
node built/perf-r127/alloc-r127.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r126/manifest-r126-final.json \
  --manifest built/perf-r127/manifest-r127-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r127/AB-final-vs-r126-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r127-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r127/AB-final-vs-tsrs-pgo
node built/perf-r127/charts.mjs
```

## 5. 限制与下一步

- medium/declarations RSS 约 1.635×/1.689×（r126 约 1.647×/1.697×）；本轮 RSS 回收约 0.3~0.5 MiB，分配回收约 0.2~0.7%。
- 下一步候选：Identifier/Literal 独立不可变 source slice（需要独立偏移/长度与源引用，规避 Pos/End 可变问题）、`Symbol` 剩余 `Parent`/`ExportSymbol` 按需存储、Continue 检查 `ValueSymbolLinks` SoA 表进一步压缩 keys/indices 或避免临时检查表增长。
- 本轮两批 tsrs 控制组噪声 27.77~40.21%，未达 G0；需稳定环境复测。
