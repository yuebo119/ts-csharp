# r128：全量对比性能测试（全部二进制从最新源码重建）

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-22 ｜ 轮次: r128 ｜ 主题: full-comparison-rebuild
> 测量协议：`docs/csharp-perf-method.md`；原始汇总在 `built/perf-r128/`；图表在 `docs/charts/r128/`（总览 `docs/charts/r128/index.html`）。

## 1. 结论

1. **三套被测二进制均从最新源码重新生成**（命令与哈希见 §2）：

   | 角色 | 源码 | 二进制 | bytes | sha256 |
   | --- | --- | --- | ---: | --- |
   | 本仓最新（C# NativeAOT 产品形态） | `main` HEAD `cd7f6093d4` | `built/r128-final/tsgo-cs.exe` | 31,460,864 | `d162e6c698bd18dab1f1bf7ad5fa0548050ce180096330c0c8642cbfa7288716` |
   | Go 参考实现（v7.1.2） | `TypeScript` `release-7.1` `715a8bf8d1` | `built/r128-refs/go/tsc.exe` | 27,141,632 | `ef959ebd003d362de450d9c53e52dd1680e0c0643ca185cb2ddc08f9caa924cc` |
   | tsrs（本地 PGO） | `tsrs` HEAD `96d1e75d6e`（pin TypeScript `715a8bf8d11b`） | `built/r128-refs/tsrs-pgo.exe` | 27,951,616 | `efc4b94172d401d3c240228d8d1992ed0fae67f04ea5146b27b72795a9bc6ac5` |

2. **全量配对结果（21 项 geomean，排除 `tiny-files-incremental-edit`，详见 §4/§5）**：
   - **C# ÷ tsrs PGO**：**1.2458**（15 对交替，控制组 p95 **26.75%**，未达 G0 ≤10%，耗时仅方向）。分组：启动 1.2792 / medium 族 1.2927 / tiny-files 族 1.0118 / project-references 1.2812 / 其它 1.3214。RSS 21 项几何 **1.6533×**；CPU 21 项几何 1.251×。
   - **C# ÷ Go v7.1.2**：**1.1699**（15 对交替，控制组 p95 **16.27%**，未达 G0，耗时仅方向）。分组：启动 1.2041 / medium 族 1.2062 / tiny-files 族 1.0096 / project-references 1.2815 / 其它 0.9552。RSS 21 项几何 **1.1886×**；CPU 21 项几何 1.089×。
   - 逐项配对断言全部通过：每一对的退出码、stdout、stderr 与发射文件哈希在两侧逐字节一致（驱动内 `assert.deepEqual`，任一对不一致会使整批失败）。
   - 本仓显著快于参考的负载（95% CI 不含 1）：对 Go 的 **huge-file 0.737** 与 **tiny-files-noemit 0.877**；对 tsrs 无显著更快项（tiny-files-noemit 0.982、tiny-files-noemit-on-error 1.015、tiny-files 1.039 的 CI 均含 1，属平手区）。最大差距项：对 tsrs 为 **medium-checkers-1 1.479**、**huge-file 1.307**；对 Go 为 **project-references-declaration 1.334**、**project-references-package 1.315**。
3. **确定性分配（CLR allocated bytes，`--checkers 1 --extendedDiagnostics`，5 次独立运行中位）**：
   - medium **27,706,944 B**、huge-file **110,122,584 B**、declarations **25,393,584 B**；相对对齐前 r127 历史值分别 **+7.85% / +42.25% / +8.85%**（夹具定义与符号计数一致：medium Symbols 20038、huge-file Symbols 134151；但当前为 v7.1.2 语义对齐后的代码，两轮不是同一语义工作负载，差值仅作观察线索，不直接归因）。
   - 本轮 huge-file 分配与端到端比值同时偏离 r127 历史（历史 C# ÷ tsrs huge-file 0.8832，本轮重建参考下为 1.307），建议后续单独排查对齐期引入在 huge-file 形状上的检查器开销。
4. **门禁全部通过**：
   - `dotnet build TypeScript.slnx -c Release`：0 警告 0 错误。
   - 15 夹具逐字节：`BYTECHECK-OK (opt3all == r128-final-bytecheck)`。
   - 增量夹具（4 轮编辑，`built/r128-inc`）：4 轮均 exit 0、各 128 产物、tsbuildinfo 12,725 B（历史对比标签已随构建清理删除，本轮记录为独立标签）。
   - safety 套件：**96/96 pass**、content-mappers exit 0、`SUITE-OK`。
   - 架构门禁：`ARCHITECTURE-OK (171 edges, 305 hand-written public types)`。

## 2. 重建的二进制与构建配置

主机：Windows 10 Pro for Workstations，AMD Ryzen 9 8945HX，32 逻辑处理器，32 GiB。

| 项 | 构建配置 / 来源 |
| --- | --- |
| C# Release | `cd csharp && dotnet build TypeScript.slnx -c Release` → 0 警告 0 错误（`built/r128-logs/csharp-build.log`，.NET SDK 11.0.101） |
| C# NativeAOT | `dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false -p:UseSharedCompilation=false -o ../built/r128-final` |
| Go 参考 | `cd /c/dev/GitHub/TypeScript/tsc && CGO_ENABLED=0 GOOS=windows GOARCH=amd64 GOAMD64=v1 go build -trimpath -ldflags="-s -w -X github.com/microsoft/TypeScript/tsc/internal/core.version=7.1.2" -tags=noembed -o .../built/r128-refs/go/tsc.exe ./cmd/tsc`；`lib*.d.ts` 从 `tsc/internal/bundled/libs` 复制到同目录 |
| tsrs PGO | 从 `tsrs` 仓库 `git archive HEAD` 的干净源码（HEAD `96d1e75d6e6b707953bf807b38afcb1eb1410a16`，工作树的 2 处 `TSRSDBG` 调试打印未纳入）；`RUSTFLAGS="-Cprofile-generate=.../built/r128-pgo/raw -Clto=thin"` 构建 → 6 夹具 × 2 份干净副本 = 12 次训练（`built/r128-pgo/train.mjs`）→ `llvm-profdata merge`（12 个 profraw，merged.profdata 12,970,424 B，526,907 blocks）→ `RUSTFLAGS="-Cprofile-use=.../built/r128-pgo/merged.profdata -Clto=thin"` 构建（rustc 1.100.1，离线 `--locked`） |
| 驱动 | `csharp/tools/performance-cli-local.mjs`，15 样本 + 3 预热、`--server-gc`、`--filter '^(?!help$).*'`；公共层 `performance-common-local.mjs`；指标 `performance-metrics.ps1`；本地分支仅把输入活动门控由拒绝改为记录 |

## 3. 测量协议与噪声

- 同批 A/B 交替执行，取中位数与 4000 次配对 bootstrap 95% CI；每对断言退出码、stdout、stderr 与全部发射文件（`.js/.d.ts/.map` 哈希）一致，不一致即整批失败。
- 两侧运行环境：`DOTNET_gcServer=1` / `COMPlus_gcServer=1`（`--server-gc`）；版本头归一化 `Version 7.1.2 → Version 7.1.0-dev`，tsrs 的 ` (tsrs …)` 后缀被剥离；夹具 tsbuildinfo 不参与发射产物哈希。
- **控制组 p95**（同批同二进制空转配对差异）：对 tsrs 批 **26.75%**，对 Go 批 **16.27%**；均高于 G0 ≤10% 门槛（外部 CPU 主要有 ZCode/magpie/TGitCache/VBCSCompiler 等，详见汇总 `machineActivity.externalCpu`）。**所有墙钟比值只作方向性结论，强证据为确定性分配与逐字节门禁。**
- Go 批的 `project-references-package` 有 14/15 对记录为 input-contaminated（本地驱动按设计仍计入）；该行比值需额外谨慎。

## 4. 结果：C# r128-final vs tsrs PGO

原始数据：`built/perf-r128/AB-csharp-vs-tsrs-pgo/summary.json`；图表：`ratio-vs-tsrs.svg`、`duration-vs-tsrs.svg`、`rss-vs-tsrs.svg`。比值 = C# ÷ tsrs，>1 表示本仓更慢；**粗体** = 95% CI 不含 1。带 * 项不计入 21 项 geomean。

| 负载 | C# r128 ms | tsrs ms | C# ÷ tsrs [95% CI] | RSS C# / tsrs MiB | RSS 倍数 | CPU 倍数 |
| --- | ---: | ---: | --- | ---: | ---: | ---: |
| version | 74.28 | 62.29 | **1.193** [1.11, 1.25] | 13.0 / 5.5 | 2.34× | 2.00× |
| empty-project | 87.61 | 66.03 | **1.327** [1.24, 1.42] | 17.5 / 9.2 | 1.91× | 1.50× |
| small-first-diagnostic | 85.18 | 64.39 | **1.323** [1.26, 1.45] | 23.2 / 13.1 | 1.77× | 1.50× |
| medium | 129.55 | 102.02 | **1.270** [1.18, 1.31] | 49.2 / 28.8 | 1.71× | 1.43× |
| declarations | 118.12 | 93.44 | **1.264** [1.23, 1.33] | 47.4 / 26.9 | 1.76× | 0.89× |
| tiny-files | 336.94 | 324.33 | 1.039 [0.97, 1.11] | 50.3 / 37.1 | 1.36× | 0.77× |
| huge-file | 320.65 | 245.24 | **1.307** [1.30, 1.33] | 123.1 / 81.8 | 1.50× | 1.79× |
| host-paths | 87.27 | 65.35 | **1.336** [1.31, 1.39] | 24.5 / 13.6 | 1.79× | 1.50× |
| tiny-files-noemit | 130.15 | 132.50 | 0.982 [0.95, 1.04] | 40.7 / 20.2 | 2.01× | 0.83× |
| tiny-files-noemit-on-error | 375.27 | 369.76 | 1.015 [0.94, 1.13] | 56.6 / 37.5 | 1.51× | 0.86× |
| tiny-files-incremental-edit * | 359.53 | 338.47 | **1.062** [1.00, 1.12] | 53.7 / 38.7 | 1.39× | 0.89× |
| medium-checkers-1 | 178.93 | 120.94 | **1.479** [1.37, 1.56] | 47.0 / 26.9 | 1.75× | 1.08× |
| medium-checkers-2 | 149.38 | 115.57 | **1.293** [1.25, 1.36] | 47.5 / 28.1 | 1.69× | 0.87× |
| medium-checkers-4 | 135.68 | 108.62 | **1.249** [1.15, 1.33] | 47.6 / 28.8 | 1.65× | 1.22× |
| medium-checkers-8 | 136.03 | 108.11 | **1.258** [1.21, 1.35] | 49.3 / 30.8 | 1.60× | 1.10× |
| medium-256m-heap-setting | 127.88 | 102.30 | **1.250** [1.23, 1.30] | 50.2 / 28.7 | 1.75× | 1.73× |
| project-references-clean | 97.86 | 71.53 | **1.368** [1.31, 1.40] | 26.6 / 15.7 | 1.70× | 2.00× |
| project-references-noop | 79.74 | 72.54 | **1.099** [1.08, 1.13] | 16.2 / 15.9 | 1.02× | 0.67× |
| project-references-implementation | 86.15 | 68.93 | **1.250** [1.21, 1.30] | 24.1 / 15.9 | 1.52× | 1.50× |
| project-references-declaration | 96.95 | 68.98 | **1.405** [1.37, 1.53] | 27.0 / 15.9 | 1.69× | 1.50× |
| project-references-config | 85.70 | 69.50 | **1.233** [1.20, 1.28] | 24.0 / 16.0 | 1.50× | 1.50× |
| project-references-package | 100.91 | 74.32 | **1.358** [1.32, 1.36] | 25.3 / 15.9 | 1.59× | 1.33× |

- 21 项 geomean **1.2458**；分组：启动 1.2792、medium 族 1.2927、tiny-files 族 1.0118、project-references 1.2812、其它 1.3214。
- 峰值 RSS 几何 **1.653×**；CPU 几何 1.251×。

## 5. 结果：C# r128-final vs Go v7.1.2

原始数据：`built/perf-r128/AB-csharp-vs-go/summary.json`；图表：`ratio-vs-go.svg`、`duration-vs-go.svg`、`rss-vs-go.svg`。比值 = C# ÷ Go。

| 负载 | C# r128 ms | Go ms | C# ÷ Go [95% CI] | RSS C# / Go MiB | RSS 倍数 | CPU 倍数 |
| --- | ---: | ---: | --- | ---: | ---: | ---: |
| version | 76.44 | 67.64 | **1.130** [1.06, 1.20] | 13.0 / 10.0 | 1.30× | 2.00× |
| empty-project | 83.83 | 68.61 | **1.222** [1.14, 1.27] | 17.5 / 11.6 | 1.51× | 1.00× |
| small-first-diagnostic | 95.29 | 75.37 | **1.264** [1.23, 1.33] | 23.1 / 17.5 | 1.32× | 1.50× |
| medium | 125.16 | 106.83 | **1.172** [1.14, 1.23] | 49.2 / 43.6 | 1.13× | 0.86× |
| declarations | 117.81 | 103.68 | **1.136** [1.05, 1.17] | 47.3 / 40.0 | 1.18× | 1.08× |
| tiny-files | 335.55 | 321.67 | 1.043 [0.97, 1.22] | 50.1 / 47.2 | 1.06× | 0.55× |
| huge-file | 340.54 | 462.19 | **0.737** [0.73, 0.76] | 123.1 / 126.8 | 0.97× | 0.59× |
| host-paths | 104.11 | 84.07 | **1.238** [1.16, 1.41] | 24.4 / 18.6 | 1.31× | 2.00× |
| tiny-files-noemit | 142.83 | 162.85 | **0.877** [0.84, 0.93] | 40.6 / 37.5 | 1.08× | 0.43× |
| tiny-files-noemit-on-error | 365.54 | 325.03 | **1.125** [1.03, 1.28] | 56.5 / 49.3 | 1.15× | 0.65× |
| tiny-files-incremental-edit * | 360.60 | 340.50 | 1.059 [0.90, 1.15] | 53.6 / 62.9 | 0.85× | 0.55× |
| medium-checkers-1 | 165.32 | 124.94 | **1.323** [1.24, 1.37] | 46.9 / 41.0 | 1.15× | 0.87× |
| medium-checkers-2 | 148.86 | 117.54 | **1.266** [1.19, 1.32] | 47.5 / 42.7 | 1.11× | 0.87× |
| medium-checkers-4 | 137.92 | 114.30 | **1.207** [1.10, 1.27] | 47.6 / 43.5 | 1.09× | 0.76× |
| medium-checkers-8 | 135.40 | 117.01 | **1.157** [1.10, 1.24] | 49.3 / 45.2 | 1.09× | 0.65× |
| medium-256m-heap-setting | 129.43 | 108.55 | **1.192** [1.16, 1.24] | 50.1 / 43.6 | 1.15× | 0.88× |
| project-references-clean | 93.85 | 70.81 | **1.325** [1.29, 1.38] | 26.6 / 20.9 | 1.27× | 1.50× |
| project-references-noop | 73.15 | 61.31 | **1.193** [1.13, 1.23] | 16.2 / 13.1 | 1.24× | 2.00× |
| project-references-implementation | 91.93 | 75.85 | **1.212** [1.15, 1.36] | 24.1 / 20.2 | 1.19× | 1.50× |
| project-references-declaration | 102.64 | 76.94 | **1.334** [1.28, 1.38] | 27.0 / 21.2 | 1.27× | 2.00× |
| project-references-config | 100.62 | 76.35 | **1.318** [1.21, 1.36] | 24.0 / 20.0 | 1.20× | 2.00× |
| project-references-package | 97.38 | 74.08 | **1.315** [1.26, 1.38] | 25.3 / 19.5 | 1.30× | 2.00× |

- 21 项 geomean **1.1699**；分组：启动 1.2041、medium 族 1.2062、tiny-files 族 1.0096、project-references 1.2815、其它 0.9552。
- 峰值 RSS 几何 **1.189×**；CPU 几何 1.089×。

## 6. 确定性分配与保留内存

夹具为公开夹具定义（与 performance-cli-local 同源：64 文件中型工程 / 16384 行巨文件 / declaration-only 中型工程），`--checkers 1 --extendedDiagnostics`，每次使用全新副本，5 次独立运行取中位；环境与协议默认 C# 配置一致（工作站 GC、gen0 4 MiB、LOH 1 MiB）。分配字节数 5 次运行极差 ≤0.05%。原始数据：`built/perf-r128/alloc-r128.json`；图表：`alloc.svg`。

| 夹具 | r127 历史 allocated B（对齐前） | r128 allocated B | 对 r127 | r128 CLR managed B | Parse/Bind/Check/Emit ms | Total ms | Types / Symbols / Instantiations |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| medium | 25,691,328 | 27,706,944 | +7.85% | 13,174,504 | 27 / 6 / 50 / 31 | 135 | 3242 / 20038 / 2 |
| huge-file | 77,417,072 | 110,122,584 | +42.25% | 67,638,240 | 51 / 74 / 170 / 102 | 482 | 49295 / 134151 / 0 |
| declarations | 23,328,392 | 25,393,584 | +8.85% | 13,200,880 | 32 / 7 / 52 / 28 | 130 | 3271 / 20059 / 38 |

## 7. 门禁验证

| 门禁 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（`perf-verify.mjs`） | `BYTECHECK-OK (opt3all == r128-final-bytecheck)` |
| 增量夹具（`perf-verify-incremental.mjs`） | `r128-inc`：4 轮 exit 0、128 产物、buildinfo 12,725 B |
| safety 套件（`run-safety-suite.mjs`） | 96/96 pass；content-mappers exit 0；`SUITE-OK` |
| 架构（`architecture-check.mjs`） | `ARCHITECTURE-OK (171 edges, 305 hand-written public types)` |
| 逐对产物等价 | 全部配对断言通过（退出码 / stdout / stderr / 发射文件哈希） |

## 8. 限制与下一步

- 两批控制组 p95 均 >10%（26.75% / 16.27%），**G0 未过**；端到端比值仅方向性参考。确定性分配与逐字节门禁不受该噪声影响。
- 本轮重建的 tsrs 来自较新提交（`96d1e75d6e6b707953bf807b38afcb1eb1410a16`，pin TypeScript `715a8bf8d11b`）而 r127 历史对比使用 `3779050`，且 C# 源码已对齐到 v7.1.2 语义；**r128 与历史 r127 的端到端数字不可直接相减归因**。
- 观察线索（待独立立项验证）：huge-file 确定性分配较 r127 历史 +42.2%，且对 tsrs 的端到端比值从历史 0.8832 变为 1.307；同夹具符号计数未变（Symbols 134151），值得用 r40/r41 探针对齐期新增检查/缓存路径做一次归因。
- 全部图表位于 `docs/charts/r128/`：`geomean-groups.svg`、`alloc.svg`、`ratio-vs-tsrs.svg`、`duration-vs-tsrs.svg`、`rss-vs-tsrs.svg`、`ratio-vs-go.svg`、`duration-vs-go.svg`、`rss-vs-go.svg`，总览页 `index.html`。

## 9. 复现

```sh
# 1) C# 门禁 + NativeAOT 发布
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r128-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r128-final-bytecheck --binary built/r128-final --compare opt3all --all
node csharp/tools/perf-verify-incremental.mjs --label r128-inc --binary built/r128-final
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs

# 2) Go v7.1.2 参考（noembed）
cd /c/dev/GitHub/TypeScript/tsc
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 GOAMD64=v1 go build -trimpath \
  -ldflags="-s -w -X github.com/microsoft/TypeScript/tsc/internal/core.version=7.1.2" \
  -tags=noembed -o C:/ai/projects/typescript-csharp/built/r128-refs/go/tsc.exe ./cmd/tsc
cp internal/bundled/libs/lib*.d.ts C:/ai/projects/typescript-csharp/built/r128-refs/go/

# 3) tsrs PGO（干净 HEAD 归档 + 12 次训练 + merged.profdata）
cd /c/ai/projects/typescript-csharp
mkdir -p built/r128-tsrs-src && (cd /c/dev/GitHub/tsrs && git archive HEAD) | tar -x -C built/r128-tsrs-src
cd built/r128-tsrs-src
RUSTFLAGS="-Cprofile-generate=C:/ai/projects/typescript-csharp/built/r128-pgo/raw -Clto=thin" \
CFLAGS="-fno-profile-generate" CARGO_TARGET_DIR="C:/ai/projects/typescript-csharp/built/r128-tsrs-target-gen" \
  cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc
cd /c/ai/projects/typescript-csharp
node built/r128-pgo/train.mjs
/c/Users/Andy/.rustup/toolchains/stable-x86_64-pc-windows-msvc/lib/rustlib/x86_64-pc-windows-msvc/bin/llvm-profdata.exe merge \
  -o built/r128-pgo/merged.profdata built/r128-pgo/raw/*.profraw
cd built/r128-tsrs-src
RUSTFLAGS="-Cprofile-use=C:/ai/projects/typescript-csharp/built/r128-pgo/merged.profdata -Clto=thin" \
CFLAGS="-fno-profile-generate" CARGO_TARGET_DIR="C:/ai/projects/typescript-csharp/built/r128-tsrs-target-use" \
  cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc

# 4) 全量配对测量
cd /c/ai/projects/typescript-csharp
node built/perf-r128/make-manifests.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r128/manifest-tsrs-pgo.json \
  --manifest built/perf-r128/manifest-csharp.json --samples 15 --server-gc \
  --filter '^(?!help$).*' --directory built/perf-r128/AB-csharp-vs-tsrs-pgo
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r128/manifest-go.json \
  --manifest built/perf-r128/manifest-csharp.json --samples 15 --server-gc \
  --filter '^(?!help$).*' --directory built/perf-r128/AB-csharp-vs-go

# 5) 确定性分配 + 图表 + 报告
node built/perf-r128/alloc-measure.mjs 5
node built/perf-r128/charts.mjs
node built/perf-r128/report.mjs
```
