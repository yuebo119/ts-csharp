# 四方性能对比表（Go 基准，r66f 节点，2026-10-26 本机实测）

> **元数据** ｜ 类型: report ｜ 日期: 2026-10-26 ｜ 轮次: r66-comparison-4way ｜ 主题: four-way-vs-go
> 本表取代 2026-10-25 的 `csharp-perf-report-r63-comparison-fourway.md` 作为最新对比；实现集与协议不变，本仓节点从 r63（`8dff569`）换为 **r66f**（`adc434c`，含 r64 注释爆炸修复、r65 A1/诊断修正、r66 A3/A2 注释修复）。
> **口径**：同机（Ryzen 9 8945HX 16C/32T）同日三批配对（每批 22 或 21 负载 × **15 对**、交替执行、3 预热、中位数、配对 bootstrap 95% CI），本地门控驱动 `csharp/tools/performance-cli-local.mjs`，**每对产物逐字节断言（退出码/stdout/发射文件哈希）全部通过**；本仓与 tsc7-cs 批次加 `--server-gc`（产品形态是 Server GC 编译期启用，驱动器默认注入 `DOTNET_gcServer=0`，见 §5 口径陷阱）。
> **实现与版本**：Go 参考 = microsoft/TypeScript `6ed638d3a5`（r38 锚，`7.1.0-dev`，go1.27.1，noembed）；本仓 r66f = `git adc434c`（`7.1.0-dev`，NativeAOT + ServerGC + DATAS off，noembed，`dotnet publish -c Release -r win-x64 -p:PublishAot=true -p:TypeScriptExecutableName=tsc -p:EmbedTypeScriptLibraries=false`）；tsc7-cs = hozuki `107ded1`（`7.1.0-dev`，NativeAOT 内嵌）；tsrs = oxc-project/tsrs `0.19.0-ts7.1.0-beta`（`7.1.0-beta`，cargo release，内嵌）。
> **排除项**：`tiny-files-incremental-edit` 三批均排除（出题口径 0.28s，tsc7-cs 在该负载 62s 病态，占满批次时长）；`help` 对 tsrs 排除（其帮助文本形态不同，驱动逐对断言会失败，与 r63 表一致）。

## 1 主表（22 负载，中位墙钟 ms；比值以各批自身 Go 臂为分母）

| 负载 | Go | 本仓 r66f | 比值 [95% CI] | tsc7-cs | 比值 | tsrs | 比值 |
| --- | ---: | ---: | --- | ---: | ---: | ---: | ---: |
| help | 56.4 | 59.1 | 1.049 [0.993, 1.094] | 51.7 | 0.915 | 排除 | 排除 |
| version | 54.8 | 55.5 | 1.013 [1.001, 1.081] | 49.6 | 0.892 | 44.7 | 0.789 |
| empty-project | 56.3 | 61.5 | 1.093 [1.016, 1.193] | 52.5 | 0.923 | 45.5 | 0.796 |
| small-first-diagnostic | 62.6 | 71.5 | 1.142 [1.098, 1.198] | 56.7 | 0.923 | 50.8 | 0.825 |
| medium | 102.6 | 129.3 | 1.260 [1.141, 1.316] | 105.1 | 1.034 | 87.0 | 0.836 |
| declarations | 95.9 | 103.6 | 1.080 [0.991, 1.156] | 96.4 | 1.012 | 81.1 | 0.812 |
| tiny-files | 244.0 | 297.6 | 1.220 [1.181, 1.254] | 322.4 | 1.288 | 284.8 | 1.056 |
| huge-file | 393.2 | 514.7 | 1.309 [1.300, 1.326] | 848.5 | 2.110 | 260.0 | **0.654** |
| host-paths | 61.6 | 73.1 | 1.186 [1.163, 1.229] | 59.2 | 0.938 | 53.4 | 0.833 |
| tiny-files-noemit | 129.9 | 115.2 | **0.887** [0.841, 0.904] | 163.7 | 1.287 | 114.9 | 0.894 |
| tiny-files-noemit-on-error | 253.7 | 308.0 | 1.214 [1.191, 1.248] | 328.7 | 1.225 | 264.4 | 1.037 |
| medium-checkers-1 | 113.8 | 214.1 | 1.880 [1.854, 1.935] | 125.3 | 1.096 | 101.6 | 0.829 |
| medium-checkers-2 | 104.5 | 156.9 | 1.501 [1.470, 1.576] | 114.8 | 1.068 | 93.2 | 0.867 |
| medium-checkers-4 | 100.8 | 126.6 | 1.256 [1.226, 1.394] | 109.6 | 1.045 | 83.5 | 0.818 |
| medium-checkers-8 | 100.7 | 116.8 | 1.160 [1.057, 1.218] | 110.9 | 1.023 | 87.9 | 0.838 |
| medium-256m-heap-setting | 104.7 | 125.9 | 1.202 [1.167, 1.246] | 117.2 | 1.121 | 86.1 | 0.822 |
| project-references-clean | 65.6 | 89.4 | 1.363 [1.324, 1.422] | 64.0 | 0.955 | 57.5 | 0.857 |
| project-references-noop | 57.2 | 65.5 | 1.145 [1.082, 1.171] | 56.1 | 0.961 | 45.3 | 0.788 |
| project-references-implementation | 63.9 | 76.5 | 1.199 [1.132, 1.234] | 61.2 | 0.918 | 53.5 | 0.830 |
| project-references-declaration | 66.6 | 89.7 | 1.346 [1.307, 1.417] | 66.3 | 0.952 | 58.9 | 0.858 |
| project-references-config | 66.5 | 75.4 | 1.135 [1.106, 1.228] | 61.0 | 0.945 | 53.3 | 0.843 |
| project-references-package | 64.0 | 86.1 | 1.346 [1.332, 1.364] | 62.6 | 0.935 | 53.8 | 0.846 |

## 2 汇总（geomean 比值，Go = 1.000）

| 分组 | 负载数 | 本仓 r66f | tsc7-cs | tsrs |
| --- | ---: | ---: | ---: | ---: |
| 启动/小项目 | 7 | 1.150 | 0.934 | 0.818 |
| 重检查 | 12 | 1.244 | 1.159 | 0.852 |
| 全部（除 incremental/help） | 22 | 1.213 | 1.050 | 0.841 |

对照上表（2026-10-25 r63 节点）：重检查 1.212 / 1.156 / 0.840，全部 1.176 / 1.037 / 0.831。本仓重检查组在换节点后读数 1.244 与 1.212 的差在今日噪声带内（见 §5），逐负载锚点复现情况：huge-file 1.309（r63 记 1.309）、tiny-files 1.220（1.217）、medium-checkers-1 1.880（1.876）。

## 3 峰值 RSS（中位，MB）

| 负载 | Go | 本仓 r66f | tsc7-cs | tsrs |
| --- | ---: | ---: | ---: | ---: |
| huge-file | 173 | 332 | 876 | 89 |
| medium | 59 | 89 | 86 | 33 |
| tiny-files | 51 | 106 | 82 | 47 |

## 4 VS Code 真实工程（`C:\dev\GitHub\vscode`，10,818 文件 / 222 MB）

### 4.1 主口径：`--noEmit` 全量类型检查（配对 5 对，交替执行，中位）

| 编译器 | 墙钟 (ms) | 对 Go 比值 | 峰值 RSS (MB) | 诊断（条目 / 输出行） |
| --- | ---: | ---: | ---: | --- |
| Go 参考 | 12,732（另一批 13,629） | 1.000 | 9,128 | 10 条 / 73 行 |
| **本仓 r66f** | 35,401 | **2.781** | **12,522** | 49 条 / 132 行（多报 39 条、漏报 0） |
| tsc7-cs | 21,090 | 1.616 | 12,624 | 与 Go 集合不同（未逐条归因） |
| tsrs | 2,444 | **0.179（5.6× 快于 Go）** | **3,304** | 与 Go 逐字节相等 |

对照 r63（2026-10-25）：本仓 2.654 / 14,423 MB、tsc7-cs 1.530 / 13,754 MB、tsrs 0.182 / 3,302 MB、Go 12,542~13,590 / 9,116 MB。本仓比值从 2.654 到 2.781、RSS 从 14.4 GB 到 12.5 GB，方向与 r64（注释爆炸修复）和 r65（诊断修正）的改动一致；比值的小幅上行与今日三臂共同的前进 4~6%（含 Go 臂自身区间）同量级，不足以判定真实退化。

### 4.2 辅口径：默认完整编译（emit 10,818 文件，顺序单次）

| 编译器 | 墙钟 (ms) | 产物字节 | 与 Go 产物对比 |
| --- | ---: | ---: | --- |
| Go 参考 | 16,295 | 174,346,692 | 基准 |
| 本仓 r66f | 46,237 | 174,337,153 | 逐文件哈希：10,694 相同 / **124 不同**（0.005% 体积差） |
| tsc7-cs | 28,368 | 174,346,692 | 逐字节全等 |
| tsrs | 4,970 | 174,346,692 | 逐字节全等 |

r63 时本仓该口径为 48,050 ms / **5.85 GB**（注释爆炸 + 路径双重嵌套）；现为 46,237 ms / 174.3 MB，两个缺陷均已修复，剩余差异是 124 个文件的注释归属（族分类见 `csharp-perf-report-r66.md` §5）。

## 5 有效性说明与口径陷阱

1. **Server GC 必须显式开启**：本地驱动默认注入 `DOTNET_gcServer=0`，会关掉产品形态的 Server GC。首轮未加 `--server-gc` 时 huge-file 读到 815 ms（比值 1.98），加回后 514.7 ms（1.309），与 r63 记录一致。**任何与本表比较的复跑都必须带 `--server-gc`**（Go 臂不受影响）。
2. **节点替换的性能中性已同会话验证**：`AB6d`（r66f vs r66，5 对）huge-file 746.28 vs 746.01、medium 136.96 vs 138.04；`AB6e`（r66 vs r63）huge-file 762.95 vs 755.44。r64/r65/r66 的注释与诊断改动在合成负载上无墙钟影响。
3. **噪声带**：三批控制组（同一二进制交替）中位比值 0.9885 / 0.9979 / 0.9892，但 p95 逐对相对差 0.245 / 0.266 / 0.211，明显高于 r63 会话。中位锚点复现良好（§2），但 CI 相应偏宽；`medium` 一项 CI [1.141, 1.316] 是本次最宽的一条，其读数不应细读。
4. **口径单位**：§1 是本机官方驱动口径（`csharp/tools/performance-cli-local.mjs`），与本仓 `perf-budgets.md` 的官方 harness 口径不同表；§4.2 是顺序单次（含写 174 MB 的 IO），仅供量级参考，不作为配对结论。

## 6 正确性（与本表同节点）

| 项 | 结果 |
| --- | --- |
| 门禁夹具（9 个，含 comment-shapes 24 产物） | 新 AOT 节点与 Go **逐字节全等**；仅 tiny512/small3 的 `--listFiles` stdout 因 noembed 的 lib 路径形态不同（两侧同为 noembed 时归一化后 0 行差异） |
| VS Code emit | 124 / 10,818 文件不同（tsc7-cs、tsrs 为 0） |
| VS Code noEmit 诊断 | 本仓 49 条 vs Go 10 条，多报 39、漏报 0（r65 修复保持） |
| safety 套件 | 96/96 |

## 7 复现

```sh
# 节点发布（与 r63 同命令）
dotnet publish csharp/src/TypeScript.CommandLine -c Release -r win-x64 -p:PublishAot=true \
  -p:TypeScriptExecutableName=tsc -p:EmbedTypeScriptLibraries=false -p:UseSharedCompilation=false \
  -o csharp/built/perf-cross/pkgs/ts-csharp-r66f/lib
# 合成四方（每批 15 对；tsrs 批次加 --filter "^(?!.*(incremental|help))"）
node csharp/tools/performance-cli-local.mjs --manifest <node>.json --go-executable <go-ref exe> \
  --server-gc --samples 15 --filter "^(?!.*incremental)" --directory <fresh dir>
# VS Code
node csharp/built/perf-cross/probe/vscode-pair2.mjs r66f,tsc7,tsrs 5   # noEmit 配对
node csharp/built/perf-cross/probe/vscode-rss2.mjs                    # 峰值 RSS
node csharp/built/perf-cross/probe/vscode-diff3.mjs r66final          # emit 口径 + 差异计数
```