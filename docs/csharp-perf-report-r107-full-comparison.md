# r107：全量对比性能测试（全部二进制从源码重建）

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-18 ｜ 轮次: r107 ｜ 主题: full-comparison-rebuild
> 本仓源码：分支 `perf/r95-extreme` HEAD `79f9526`（r106 提交，未改动任何产品代码）；r93 基线源码：`5a2e0bc`；tsrs 源码：`built/refs/tsrs` `3779050`（`oxc-project/tsrs` main，2026-12-01）。
> 测量协议：`docs/csharp-perf-method.md`；原始汇总在 `built/perf-r107/` 各 `summary.json`；图表在 `docs/charts/r107/`。

## 1. 结论

1. **全部被测二进制从源码重新生成**：

   | 角色 | 二进制 | 源码 | bytes | sha256 |
   | --- | --- | --- | ---: | --- |
   | 本仓最新 | `built/r107-final/tsgo-cs.exe` | `79f9526` | 29,327,360 | `9913441c798d0ae5…` |
   | r93 基线 | `built/r93-base-rebuild/tsgo-cs.exe` | `5a2e0bc` | 29,500,416 | `304239306e7dd6f3…` |
   | tsrs Release（留档） | `built/perf-r107/pkgs/tsrs/lib/tsrs.exe` | `3779050` | 29,066,240 | `4f04961ef6d673ce…` |
   | tsrs PGO（主对比臂） | `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe` | `3779050` | 27,383,296 | `ae435e6fba68fa78…` |
   | tsrs 旧 PGO（等效性对照） | `built/perf-r107/pkgs/tsrs-pgo-old/lib/tsrs.exe` | `3779050` | 27,012,096 | `6c0599e6e1c91aa9…` |

   重建的 r93 基线与历史 `r93-base-all` 逐字节一致；重建的 tsrs PGO 与旧 PGO 在 8 负载配对中 new/old geomean **0.9982**（控制组 p95 20.13%），可视为等效，不引入对比偏差。
2. **21 负载对 tsrs PGO（主对比）**：两批 15 对交替分别测 21 项 geomean **1.3730** 与 **1.3647**（两批均值/几何平均 1.369；控制组 p95 **37.81% / 44.40%**）。较 r93 锚点 1.4189 改善约 **3.5%**，追平需总体再降约 **26.9%**。**G0 控制组噪声未达 ≤10%，墙钟仅作方向性结论**；两批每对退出码/stdout/stderr/发射文件哈希断言全部通过。
   - 分组 geomean（批 1 / 批 2）：启动 1.2352 / 1.2318、medium 族 1.4697 / 1.4477、tiny-files 族 1.1107 / 1.1022、project-references 1.3725 / 1.3738。
   - 本仓优势项：huge-file（2.239 / 2.223，本仓快约 2.2 倍）、tiny-files-noemit（0.998 / 1.001，CI 含 1，基本平手）。
   - 最大差距项：medium-checkers-1（2.099 / 2.111）、huge-file（2.239 / 2.223）、medium-checkers-2（1.617 / 1.607）、project-references-package（1.418 / 1.436）。
3. **对 r93 基线（同批 15 对）**：21 项 geomean **0.9645**（−3.55%，控制组 p95 24.46%）。确定性/显著改善项：huge-file 0.890（−11.0%）、medium-checkers-1 0.868（−13.2%）、medium-checkers-2 0.875（−12.5%）、medium-checkers-8 0.959（−4.1%）、medium-256m-heap-setting 0.919（−8.1%）、tiny-files-incremental-edit 0.859（−14.1%）、tiny-files 0.974（−2.6%）、medium 0.978（−2.2%）。project-references 族基本持平（0.987～1.006）。
4. **确定性分配（CLR allocated bytes，`--checkers 1`，3 次交替中位，不受机器负载影响）**：

   | 夹具 | r93 基线 B | r107 B | 变化 | r106 历史存储值 |
   | --- | ---: | ---: | ---: | ---: |
   | medium | 69,835,832 | **46,976,040** | **−32.734%** | 46,937,944（差 +0.08%） |
   | huge-file | 339,275,032 | **251,877,080** | **−25.760%** | 251,887,272（差 −0.004%） |
   | declarations | 56,335,720 | **41,180,408** | **−26.902%** | 41,144,472（差 +0.09%） |

   Types/Symbols/Instantiations 与历史一致（medium Types 3273）；本次读数与 r106 存储值差 ≤0.1%，属构建/运行微差。
5. **峰值 RSS**：相对 r93 基线显著下降（medium 88.9→67.0 MiB −24.6%、huge-file 331.4→254.1 MiB −23.3%、tiny-files 78.4→52.2 MiB −33.4%、declarations 76.3→61.7 MiB −19.1%、medium-256m-heap-setting 97.4→63.1 MiB −35.2%）；对 tsrs 仍明显偏高（medium 67.0 vs 28.4、huge-file 254.1 vs 81.4），属 NativeAOT/GC 堆形态差异。
6. **门禁全过**：`dotnet build TypeScript.slnx -c Release` 0 警告 0 错误；15 夹具逐字节 `BYTECHECK-OK (r93-base-all-rebuild == r107-final-all)`，且 `r93-base-all == r93-rebuild-vs-hist`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r107-inc)`（4 轮 128 产物，buildinfo 12695 B）；safety **96/96 pass** + content-mappers exit 0；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。

## 2. 重建的二进制与构建配置

| 项 | 值 |
| --- | --- |
| 主机 | Windows 10 Pro for Workstations，AMD Ryzen 9 8945HX，32 逻辑处理器，32 GiB |
| 本仓最新 | `built/r107-final`（AOT publish：`-c Release -r win-x64 -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false -p:UseSharedCompilation=false`），manifest `built/perf-r107/manifest-r107-final.json` |
| r93 基线 | git worktree 检出 `5a2e0bc` 后同一 AOT 发布命令 → `built/r93-base-rebuild`，manifest `built/perf-r107/manifest-r93-base.json` |
| tsrs PGO 重建 | 插桩构建 `RUSTFLAGS='-Cprofile-generate=…/pgo/raw -Clto=thin' CFLAGS='-fno-profile-generate' CARGO_TARGET_DIR=…/target-pgo-gen`；训练 6 夹具 × 2 份干净副本 = 12 次（medium、declarations、tiny-files、huge-file、host-paths、build）；`llvm-profdata merge`（rustc 1.100.1 仓库要求工具链，merge 用 stable 工具链 LLVM 工具）；profile-use 构建 `RUSTFLAGS='-Cprofile-use=…/pgo/merged.profdata -Clto=thin'` 到新 target 目录 `target-pgo-use-r107`，manifest `built/perf-r107/manifest-tsrs-pgo.json` |
| tsrs Release 重建 | `cargo clean --release -p tsrs_cli` 后 `cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc`（cargo/rustc 1.100.1） |
| PGO 新旧对照 | 8 负载 × 9 对：new/old geomean 0.9982；除 huge-file 1.024 [1.012, 1.069] 略慢外，其余 CI 均含 1.0；原始 `built/perf-r107/AB-tsrs-pgo-new-vs-old/summary.json` |
| tsrs 普通 Release | 只重建留档，本轮未跑 21 负载（r92 报告已记录构建形态敏感性） |

## 3. 21 负载对 tsrs PGO（两批 15 对，`--server-gc`）

比值为「本仓 ÷ tsrs」，>1 表示本仓更慢。批 1：`built/perf-r107/AB-r107-vs-tsrs-pgo/summary.json`；批 2（复测）：`built/perf-r107/AB-r107-vs-tsrs-pgo-2/summary.json`。CI 为批 1 配对 bootstrap 95%（将 summary 的 tsrs/本仓 倒数反转）。

| 负载 | 批1 本仓 ms | 批1 tsrs ms | 批1 本仓/tsrs [95% CI] | 批2 本仓/tsrs | RSS 本仓/tsrs MiB |
| --- | ---: | ---: | --- | ---: | ---: |
| version | 61.55 | 54.45 | 1.130 [1.086, 1.235] | 1.170 | 12.5 / 5.3 |
| empty-project | 64.43 | 50.95 | 1.265 [1.221, 1.274] | 1.221 | 16.7 / 8.8 |
| small-first-diagnostic | 70.19 | 53.24 | 1.318 [1.307, 1.352] | 1.308 | 22.6 / 12.9 |
| medium | 113.16 | 86.38 | 1.310 [1.286, 1.426] | 1.285 | 67.0 / 28.4 |
| declarations | 101.52 | 76.84 | 1.321 [1.284, 1.456] | 1.283 | 61.8 / 26.5 |
| tiny-files | 291.13 | 247.49 | 1.176 [1.130, 1.205] | 1.153 | 52.2 / 37.1 |
| huge-file | 452.56 | 202.10 | 2.239 [2.197, 2.254] | 2.223 | 254.1 / 81.4 |
| host-paths | 74.02 | 54.46 | 1.359 [1.340, 1.374] | 1.374 | 23.7 / 13.4 |
| tiny-files-noemit | 106.93 | 107.16 | 0.998 [0.988, 1.008] | 1.001 | 40.3 / 20.1 |
| tiny-files-noemit-on-error | 292.40 | 250.47 | 1.167 [1.128, 1.219] | 1.159 | 59.1 / 37.3 |
| tiny-files-incremental-edit* | 299.68 | 273.92 | 1.094 [1.062, 1.134] | 1.068 | 56.3 / 39.0 |
| medium-checkers-1 | 186.19 | 88.69 | 2.099 [2.084, 2.133] | 2.111 | 64.0 / 26.3 |
| medium-checkers-2 | 140.61 | 86.97 | 1.617 [1.607, 1.649] | 1.607 | 64.4 / 27.5 |
| medium-checkers-4 | 119.92 | 85.41 | 1.404 [1.379, 1.442] | 1.394 | 65.3 / 28.4 |
| medium-checkers-8 | 116.18 | 86.51 | 1.343 [1.302, 1.536] | 1.314 | 67.0 / 30.3 |
| medium-256m-heap-setting | 112.90 | 84.41 | 1.337 [1.305, 1.501] | 1.302 | 67.0 / 28.4 |
| project-references-clean | 82.67 | 59.09 | 1.399 [1.380, 1.420] | 1.371 | 26.0 / 16.0 |
| project-references-noop | 66.73 | 50.07 | 1.333 [1.315, 1.352] | 1.323 | 15.6 / 6.7 |
| project-references-implementation | 76.66 | 57.19 | 1.341 [1.329, 1.351] | 1.353 | 23.8 / 15.5 |
| project-references-declaration | 83.63 | 59.74 | 1.400 [1.382, 1.416] | 1.403 | 26.8 / 16.5 |
| project-references-config | 76.66 | 56.89 | 1.347 [1.325, 1.367] | 1.359 | 23.4 / 15.2 |
| project-references-package | 81.95 | 57.80 | 1.418 [1.400, 1.445] | 1.436 | 24.6 / 15.1 |

*历史口径的 21 项 geomean 不含 `tiny-files-incremental-edit`（沿用 r92 起口径）。

| 分组 | 批1 geomean | 批2 geomean |
| --- | ---: | ---: |
| 启动 3 项 | 1.2352 | 1.2318 |
| medium 族 7 项 | 1.4697 | 1.4477 |
| tiny-files 族 3 项 | 1.1107 | 1.1022 |
| project-references 6 项 | 1.3725 | 1.3738 |
| **全部 21 项** | **1.3730** | **1.3647** |

- 两批均值约 1.369，与 r106 方向性记录 1.3676 一致；较 r93 锚点 1.4189 改善约 3.5%，追平仍需再降约 26.9%。
- 控制组 p95：批 1 37.81%、批 2 44.40%（同批同二进制 `--version` 参考噪声），外部 CPU 主要为 TGitCache（约 31 s/批）与 ZCode（约 28 s/批）。**G0 未过（>10%），只能按方向解读**，不作跨批精确比较。
- 逐对断言：退出码、stdout、stderr 与发射文件哈希在两侧完全一致（驱动内 `assert.deepEqual`，任一对不一致会使整批失败；本批正常完成）。

## 4. r107 对 r93 基线（15 对，`--server-gc`）

原始：`built/perf-r107/AB-r107-vs-r93/summary.json`；控制组 p95 24.46%。比值为「after(r107) ÷ before(r93)」，<1 表示本仓更快。

| 负载 | r93 ms | r107 ms | r107/r93 [95% CI] | RSS r93→r107 MiB |
| --- | ---: | ---: | --- | ---: |
| version | 57.66 | 56.72 | 0.984 [0.943, 1.011] | 12.5→12.5 |
| empty-project | 63.43 | 63.32 | 0.998 [0.958, 1.034] | 16.9→16.7 |
| small-first-diagnostic | 70.68 | 70.46 | 0.997 [0.982, 1.035] | 23.0→22.6 |
| medium | 115.96 | 113.39 | 0.978 [0.912, 0.997] | 88.9→67.0 |
| declarations | 104.37 | 100.40 | 0.962 [0.880, 1.006] | 76.3→61.7 |
| tiny-files | 292.70 | 285.12 | 0.974 [0.944, 0.992] | 78.4→52.2 |
| huge-file | 505.99 | 450.44 | **0.890 [0.883, 0.896]** | 331.4→254.1 |
| host-paths | 74.41 | 74.25 | 0.998 [0.986, 1.008] | 24.4→23.7 |
| tiny-files-noemit | 108.76 | 107.84 | 0.992 [0.980, 1.003] | 41.4→40.3 |
| tiny-files-noemit-on-error | 294.89 | 288.13 | 0.977 [0.939, 1.005] | 86.0→59.1 |
| tiny-files-incremental-edit | 340.73 | 292.64 | **0.859 [0.840, 0.866]** | 82.6→56.3 |
| medium-checkers-1 | 213.45 | 185.27 | **0.868 [0.861, 0.881]** | 85.8→64.0 |
| medium-checkers-2 | 160.51 | 140.52 | **0.875 [0.864, 0.894]** | 86.2→64.4 |
| medium-checkers-4 | 126.21 | 117.62 | 0.932 [0.908, 1.056] | 86.9→65.3 |
| medium-checkers-8 | 116.41 | 111.63 | 0.959 [0.933, 0.994] | 88.9→67.0 |
| medium-256m-heap-setting | 127.78 | 117.38 | 0.919 [0.901, 0.966] | 97.4→63.1 |
| project-references-clean | 82.88 | 82.53 | 0.996 [0.987, 1.015] | 27.1→26.0 |
| project-references-noop | 67.49 | 67.51 | 1.000 [0.992, 1.016] | 15.6→15.6 |
| project-references-implementation | 77.42 | 76.62 | 0.990 [0.983, 0.999] | 24.6→23.8 |
| project-references-declaration | 85.06 | 84.48 | 0.993 [0.980, 1.013] | 28.1→26.8 |
| project-references-config | 77.16 | 77.60 | 1.006 [0.994, 1.042] | 24.0→23.4 |
| project-references-package | 82.58 | 81.52 | 0.987 [0.876, 1.008] | 25.6→24.6 |

21 项 geomean（不含 `tiny-files-incremental-edit`）：**0.9645（−3.55%）**。

## 5. 确定性分配与门禁验证

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r107-final） | `BYTECHECK-OK (r93-base-all-rebuild == r107-final-all)` |
| 重建 r93 基线对历史基线 | `BYTECHECK-OK (r93-base-all == r93-rebuild-vs-hist)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r107-inc)`（4 轮 128 产物，buildinfo 12695 B） |
| safety 96 flags | **96/96 pass**，content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（3 次交替中位） | medium **−32.734%**、huge-file **−25.760%**、declarations **−26.902%**（见 §1 第 4 条） |
| 新增/旧 tsrs PGO 等效性 | 8 负载 geomean new/old **0.9982**（控制组 p95 20.13%） |

## 6. 测量限制

- **G0 未过**：本轮两批主对比控制组 p95 37.81% / 44.40%，r93 对比批 24.46%，PGO 等效性批 20.13%；外部 CPU 主要来自 TGitCache、ZCode 渲染/代理、QQPCTray 等。按 r106 状态，G0 门槛 ≤10% 仍未满足，**所有墙钟数值只作方向性结论**；确定性分配（字节级）与逐字节门禁为强证据。
- 21 项 geomean 按 r92 起历史口径排除 `tiny-files-incremental-edit`；表格保留全部 22 项。
- tsrs PGO 为本地重建（6 夹具 × 2 次训练），不是上游官方发布二进制；它与旧 PGO（6c0599e6…）在 8 负载配对上等效（0.9982），但两者并非字节相同（27.38 MB vs 27.01 MB）。
- 峰值 RSS 与绝对耗时不可跨批直接比较；同批内比值与确定性分配可比较。
- 25 夹具历史脚本/夹具集仍缺失（本轮以 15/15 全夹具门禁替代，不声称 25/25）。

## 7. 图表

图表位于 `docs/charts/r107/`（SVG 矢量图，可在浏览器查看；总览页 `docs/charts/r107/index.html`）：

- [ratio-vs-tsrs.svg](charts/r107/ratio-vs-tsrs.svg)：22 负载本仓 ÷ tsrs PGO 比值（按分组着色，含 1.0 与 1.15 参考线）
- [duration-vs-tsrs.svg](charts/r107/duration-vs-tsrs.svg)：22 负载绝对耗时（本仓 vs tsrs）并列条形
- [geomean-history.svg](charts/r107/geomean-history.svg)：r92 → r93 → r105/r106 → r107 的 21 项 geomean 趋势
- [vs-r93-ratio.svg](charts/r107/vs-r93-ratio.svg)：22 负载 r107 ÷ r93 比值与 95% CI
- [rss-vs-tsrs.svg](charts/r107/rss-vs-tsrs.svg)：峰值 RSS 对比
- [alloc.svg](charts/r107/alloc.svg)：确定性分配（medium / huge-file / declarations）r93 与 r107 对比

图 1/2/5 基于批 1；批 2 复测 geomean 1.3647 见正文。

## 8. 复现

```sh
# 1) 本仓最新源码 Release + AOT
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r107-final
mkdir -p ../built/r107-final-pkg && cp -r ../built/r107-final ../built/r107-final-pkg/lib

# 2) r93 基线 worktree 重建
git worktree add --detach built/worktrees/r93-base 5a2e0bc
cd built/worktrees/r93-base/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../../../r93-base-rebuild

# 3) tsrs PGO 重建（关键步骤）
cd built/refs/tsrs
cargo clean --release -p tsrs_cli --target x86_64-pc-windows-msvc
cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc   # 普通 Release 留档
RUSTFLAGS='-Cprofile-generate=C:/ai/projects/typescript-csharp/built/perf-r92/pgo/raw -Clto=thin' \
CFLAGS='-fno-profile-generate' CARGO_TARGET_DIR='C:/ai/projects/typescript-csharp/built/refs/tsrs/target-pgo-gen' \
  cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc
node .ai/scratch/r107-pgo-train.mjs && node .ai/scratch/r107-pgo-train-build.mjs   # 6 夹具 × 2 次训练
# llvm-profdata merge（rustup stable 工具链工具）→ built/perf-r92/pgo/merged.profdata
RUSTFLAGS='-Cprofile-use=C:/ai/projects/typescript-csharp/built/perf-r92/pgo/merged.profdata -Clto=thin' \
CARGO_TARGET_DIR='C:/ai/projects/typescript-csharp/built/refs/tsrs/target-pgo-use-r107' \
  cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc

# 4) 门禁
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r93-base-all-rebuild --binary built/r93-base-rebuild --all
node csharp/tools/perf-verify.mjs --label r107-final-all --binary built/r107-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r93-base-inc-rebuild --binary built/r93-base-rebuild
node csharp/tools/perf-verify-incremental.mjs --label r107-inc --binary built/r107-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs

# 5) 确定性分配
node .ai/scratch/r107-alloc.mjs

# 6) 21 负载配对（两批）
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r107-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r107/AB-r107-vs-tsrs-pgo
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r107/manifest-r93-base.json \
  --manifest built/perf-r107/manifest-r107-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r107/AB-r107-vs-r93

# 7) 新旧 PGO 等效性对照
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r107/manifest-tsrs-pgo-old.json \
  --manifest built/perf-r107/manifest-tsrs-pgo.json --samples 9 --server-gc \
  --filter '^(version|medium|declarations|tiny-files|huge-file|host-paths|medium-checkers-1|project-references-clean)$' \
  --directory built/perf-r107/AB-tsrs-pgo-new-vs-old

# 8) 图表
node .ai/scratch/r107-charts.mjs
```
