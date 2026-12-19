# r125 优化报告：BindingFlags 无覆盖快路径（2026-12-19）

## 1. 结论

r125 从候选方向中选择 `BindingFlags` 弱表无覆盖快路径：把 `Kind`、`BindingId` 与覆盖标记压缩进同一个 32 位字，常规读取直接跳过 `ConditionalWeakTable` 探测；`Symbol Parent/ExportSymbol` 拆分布局因导出符号占比高、会引入更多 extras 对象而放弃。

- **改动**：
  - `SyntaxNode.kindAndBinding` 重划为：0..8 位 `SyntaxKind`（9 位）、9..30 位 `BindingId`（22 位）、第 31 位 `BindingFlagsOverrideBit`。
  - `BindingFlags` getter 在最高位为 0 时直接返回 `Flags`，不触碰弱表；setter 仅在值不同时写入 `BindingFlagsBox` 并置位。
  - `ClearBindingState` 清覆盖位与弱表；`BindingId` 溢出继续走 `OverflowBindingIds` 弱表兜底（22 位正常范围 4,194,302 个 BoundSourceFile）。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：本轮不引入新对象，medium **+0.10%**、huge **−0.02%**、declarations **+0.11%**（均为测量噪声内，基本持平）；对 r93 为 **−62.78% / −76.95% / −58.05%**。
- **确定性相位**（7 轮交替中位）：huge 总耗时 **179→174 ms**（Bind 11→10 ms、Emit 62→60 ms、Parse/Check 持平），medium 89→88 ms，declarations 79→81 ms（+2 ms 噪声）；medium/huge/declarations 的 `CLR managed` 变化在 ±0.04% 内。
- **官方配对 vs r124-final**（15 对，控制组 p95 20.19%，耗时仅方向）：21 项 geomean **0.9984**；huge **0.9549 [0.923,1.011]**（186.37 vs 195.18 ms），medium 0.9844 [0.955,1.001]，declarations 1.0091 [0.984,1.111]；RSS 配对几何 **1.0000**。
- **官方配对 vs tsrs PGO**：两批控制组 p95 分别为 49.90% 与 50.50%，均未达到 G0，机器噪声大；第一批 geomean **1.2122**、huge **0.9083 [0.887,0.947]**、medium 1.2485、declarations 1.2000、RSS **1.6518×**；第二批 geomean **1.2163**、huge 0.9176、medium 1.1993、declarations 1.2155、RSS **1.6585×**。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r125-a-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r125-a-inc)`；safety **96/96 pass**；架构 169 edges/305 types。
- **最终二进制**：`built/r125-final/tsgo-cs.exe` sha256 `76b15e9b08516fe75e4d5fc50a6b92742a98db1c6c1d1518752ecdc8d6428a29`，29,896,192 B。

## 2. 候选选择

- **Symbol Parent/ExportSymbol 布局**：探针显示 medium `Parent` 非空 13,038/19,843（66%）、`ExportSymbol` 3,072（15%）；huge 导出变量使 `ExportSymbol` 达 16,384/35,847（46%）。把 `ExportSymbol` 移入已有的 `SymbolTables` extras 会让 medium 新增约 150 KB、huge 新增约 655 KB 的 extras，高于每符号 8 B 的缩减，判为负收益。
- **BindingFlags 无覆盖快路径**：不增加节点尺寸，常见节点读取少一次弱表查询；r124 门禁后节点仍为 40 B，可直接复用 `kindAndBinding` 的空闲位。选定该方向。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r125/alloc-r125.json`，3 次交替中位）

| 夹具 | r93 基线 | r124-final | r125-final | 对 r124 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 25,962,184 B | **25,987,000 B** | **+0.10%** | **−62.78%** |
| huge-file | 339,276,120 B | 78,214,592 B | **78,198,768 B** | **−0.02%** | **−76.95%** |
| declarations | 56,343,288 B | 23,609,640 B | **23,636,184 B** | **+0.11%** | **−58.05%** |

### 3.2 确定性相位（7 轮交替中位）

| 夹具 | 指标 | r124-final | r125-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check / Emit | 10 / 5 / 34 / 15 ms | 10 / 5 / 34 / 15 ms | 0 |
| medium | Total | 89 ms | 88 ms | −1 ms |
| huge-file | Parse / Bind / Check / Emit | 31 / 11 / 29 / 62 ms | 31 / 10 / 29 / 60 ms | 0 / −1 / 0 / −2 ms |
| huge-file | Total | 179 ms | 174 ms | **−5 ms** |
| declarations | Parse / Bind / Check / Emit | 10 / 5 / 35 / 9 ms | 10 / 5 / 35 / 9 ms | 0 |
| declarations | Total | 79 ms | 81 ms | +2 ms |

### 3.3 官方配对：r125-final vs r124-final（15 对，控制组 p95 20.19%，耗时仅方向）

- 21 项 geomean **0.9984**；分组 启动 0.9974 / medium 1.0034 / tiny 0.9924 / PR 1.0031 / 其它 0.9781。
- huge **0.9549 [0.923,1.011]**（186.37 vs 195.18 ms）；medium 0.9844 [0.955,1.001]；declarations 1.0091 [0.984,1.111]；medium-checkers-1 1.0220。
- RSS 配对几何 **1.0000**（huge 91.79→91.79 MiB、medium 46.86→46.89、declarations 45.01→45.00）。

### 3.4 官方配对：r125-final vs tsrs PGO（15 对，两批均未达 G0）

| 批次 | 控制组 p95 | geomean | huge | medium | declarations | RSS 几何 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| AB-final | 49.90% | 1.2122 | 0.9083 [0.887,0.947] | 1.2485 | 1.2000 | 1.6518× |
| AB-final2 | 50.50% | 1.2163 | 0.9176 | 1.1993 | 1.2155 | 1.6585× |

- 第一批：huge 184.69 vs 203.33 ms；medium RSS 1.652×、declarations 1.702×。
- 本轮机器噪声持续偏高，未取得 ≤10% 的安静批；r122 安静批 5.78% 仍是最近 G0 记录。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r125-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r125-a-all --binary built/r125-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r125-a-inc --binary built/r125-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r125/pkg.mjs r125-final built/r125-final
node built/perf-r125/alloc-r125.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r124/manifest-r124-final.json \
  --manifest built/perf-r125/manifest-r125-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r125/AB-final-vs-r124-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r125-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r125/AB-final-vs-tsrs-pgo
node built/perf-r125/charts.mjs
```

## 5. 限制与下一步

- 本轮分配基本持平，RSS 几何 1.000×；BindingFlags 读取减少弱表探测带来 mostly noise-level 的时间变化，huge 确定性 Total 179→174 ms 与官方 huge 0.9549 方向一致但置信区间宽。
- 下一步候选：`TypeNodeLinks` 对象消除（改为句柄结构 + RefMap 直接存 `Type`，预计 medium 约 147 KB）、Identifier/Literal 独立不可变 source slice、`Symbol` 剩余 `Parent`/`ExportSymbol` 布局的按需 extras、`ValueSymbolLinks` 进一步内联。
- 本轮两批 tsrs 控制组噪声 49.90~50.50%，G0 需稳定环境复测。
