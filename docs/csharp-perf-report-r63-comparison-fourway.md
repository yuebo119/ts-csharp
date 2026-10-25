# 四方性能对比表（Go 基准，r63 节点，2026-10-25 本机同日实测）

> **元数据** ｜ 类型: report ｜ 日期: 2026-10-25 ｜ 轮次: r63-comparison-4way ｜ 主题: four-way-vs-go
> 取代同日早版的 `csharp-perf-report-r63-comparison.md`（三方、tsrs 为文献口径）；本表 tsrs 为**本机实测**。
> **口径**：同机（Ryzen 9 8945HX 16C/32T）同日三批配对（每批 23 或 22 负载 × 15 对、交替执行、3 预热、中位数），本地门控驱动（method.md §1，污染对计入），**每对产物逐字节断言（退出码/stdout/发射文件哈希）全部通过**——含 tsrs（其 medium 夹具 128 个发射文件与 Go 逐字节全等）。
> **实现与构建**：Go 参考 = TypeScript `6ed638d3a5`（r38 锚），go1.27.1、`-tags=noembed -trimpath`，GOGC=100 出厂默认，sha256 `b14f5ce4…`；本仓 = r63（`8dff569`，NativeAOT+ServerGC+DATAS off）；tsc7-cs = hozuki `107ded1`（同形态）；tsrs = oxc-project/tsrs `0.19.0-ts7.1.0-beta`（跟 TypeScript@`3e9236361fa9`，cargo 1.99.1 release，rustc 1.99.1）。
> **已知口径项**：①help 负载对 tsrs 排除（其 `--help` 只打印 Usage 摘要，无完整帮助文本，stdout 不可比）；tsrs 版本行后缀 `(tsrs …)` 已按包装信息归一化（同性质于既有的 Version 映射）。②三批控制组 medianRatio 0.9994 / 0.9777 / 0.9697——tsrs 批存在约 3% 臂间偏置（不利于 tsrs 方向），其比值读数应视为下限。③tsrs 跟的是 7.1.0-beta（比 Go 参考新几个提交），medium/huge-file 夹具上产物与 Go 逐字节一致，语义面无观察差异。

## 0. 实现与版本（四个二进制均为各自仓库的默认生产/发布形态）

| 实现 | `--version` 输出 | 源版本 | 生产构建命令 | 优化形态 | libs 形态 | 二进制 |
| --- | --- | --- | --- | --- | --- | ---: |
| **Go 参考** | `Version 7.1.0-dev` | microsoft/TypeScript `6ed638d3a5`（r38 锚） | `CGO_ENABLED=0 GOAMD64=v1 go build -tags=noembed -trimpath`（go1.27.1） | go build 默认优化（Go 无 debug/release 之分，此即生产） | noembed，108 个 lib.d.ts 外置 exe 同目录 | 36.5 MB |
| **本仓 r63** | `Version 7.1.0-dev` | ts-csharp `8dff569`（r63） | `dotnet publish -c Release -r win-x64 -p:PublishAot=true -p:TypeScriptExecutableName=tsc -p:EmbedTypeScriptLibraries=false -p:UseSharedCompilation=false`（.NET 11 rc.2，README 生产发布命令） | NativeAOT Release | noembed（本仓发布矩阵默认），lib/ 外置 | 29.4 MB |
| **tsc7-cs** | `Version 7.1.0-dev` | hozuki/tsc7-cs `107ded1` | `dotnet publish src/tsc -c Release -r win-x64 -p:PublishAot=true`（其 README 生产命令，默认内嵌） | NativeAOT Release | **内嵌**（发布目录仅 exe+pdb） | 24.6 MB |
| **tsrs** | `Version 7.1.0-beta (tsrs 0.19.0-ts7.1.0-beta, microsoft/TypeScript@3e9236361fa9)` | oxc-project/tsrs `0.19.0-ts7.1.0-beta` | `cargo build --release -p tsrs_cli`（rustc 1.99.1，其 AGENTS.md 规定性能数字必须用 release） | cargo release | **内嵌**（发布目录仅 exe） | 26.2 MB |

**形态差异披露**：Go 与本仓为 noembed + 外置 lib 目录，tsc7-cs 与 tsrs 为内嵌。method.md §4 实测内嵌形态对纯启动负载约 −3.5~4%（多映射 ~5 MB 镜像），即**内嵌方在本表启动族读数上略吃亏**，方向不改变结论。tsrs 跟的 TypeScript 提交（`3e9236361fa9`，7.1.0-beta）比 Go 参考锚（`6ed638d3a5`，7.1.0-dev）略新，但本表全部夹具上四实现产物逐字节全等，语义面无观察差异。

## 1. 主表（中位墙钟 ms；括号内为对 Go 比值，Go=1.000，<1 快于 Go）

| 负载 | Go 7.1.0-dev (ms) | 本仓 r63（7.1.0-dev） | tsc7-cs（7.1.0-dev） | tsrs（7.1.0-beta） |
| --- | ---: | ---: | ---: | ---: |
| version（启动） | 60.3 | 58.8（0.975）| 51.0（0.888） | 42.7（0.756） |
| empty-project | 58.1 | 60.6（1.044）| 53.0（0.923） | 44.4（0.792） |
| small-first-diagnostic | 62.4 | 68.7（1.101）| 60.5（0.964） | 48.1（0.809） |
| medium | 102.8 | 115.3（1.121）| 107.5（1.032） | 84.5（0.846） |
| declarations | 95.6 | 99.7（1.043）| 97.7（0.981） | 74.1（0.788） |
| tiny-files | 245.4 | 298.7（1.217）| 312.4（1.251） | 268.9（1.026） |
| huge-file | 391.4 | 512.3（1.309）| 839.5（2.108） | 256.7（**0.649**） |
| host-paths | 63.7 | 72.6（1.139）| 68.7（1.027） | 53.8（0.828） |
| tiny-files-noemit | 128.2 | 109.1（**0.852**）| 167.4（1.264） | 118.0（0.891） |
| tiny-files-noemit-on-error | 251.5 | 300.6（1.195）| 330.1（1.189） | 262.7（1.023） |
| tiny-files-incremental-edit | 282.6 | 350.8（1.241）| 62114.5（235.979，病态） | 284.5（1.032） |
| medium-checkers-1 | 114.0 | 213.9（1.876）| 114.8（1.057） | 88.5（0.782） |
| medium-checkers-2 | 107.1 | 156.8（1.464）| 102.4（1.034） | 86.4（0.814） |
| medium-checkers-4 | 104.7 | 130.0（1.242）| 97.8（1.015） | 86.1（0.832） |
| medium-checkers-8 | 102.7 | 115.7（1.126）| 99.7（1.004） | 85.8（0.847） |
| medium-256m-heap-setting | 103.8 | 118.5（1.141）| 108.3（1.100） | 85.3（0.812） |
| project-references-clean | 67.0 | 87.4（1.305）| 59.3（0.935） | 56.8（0.851） |
| project-references-noop | 59.0 | 65.7（1.114）| 51.2（0.905） | 45.7（0.772） |
| project-references-implementation | 65.3 | 76.3（1.168）| 57.8（0.921） | 54.2（0.837） |
| project-references-declaration | 67.8 | 89.5（1.320）| 60.6（0.933） | 60.4（0.893） |
| project-references-config | 64.9 | 74.8（1.153）| 57.3（0.910） | 53.8（0.816） |
| project-references-package | 65.9 | 87.0（1.320）| 58.2（0.930） | 56.9（0.858） |

（help 负载：Go 58.9 / 本仓 57.3（0.973）/ tsc7-cs 52.3（0.906）/ tsrs 排除——无完整帮助文本）

## 2. 汇总（geomean 比值）

| 分组 | 本仓 r63 | tsc7-cs | tsrs |
| --- | ---: | ---: | ---: |
| **重负载 11 项** | 1.212 | 1.156 | **0.840** |
| 全部负载（除 incremental-edit；tsrs 另除 help） | 1.176 | 1.037 | **0.831** |

## 3. 读表

- **tsrs 是唯一整体快于 Go 的实现**（重负载 −16%，即便计入 3% 臂偏置仍显著）：除 tiny-files 族三项平价（1.02~1.03）外全部 <0.9；huge-file 0.649 全场最快。与 2026-10-20 第三方文章的方向（0.75~0.97）一致，本表为同机同夹具严格口径。
- **本仓 r63**：重负载 1.212（较 r38 锚 1.384 推进 12.4%）。两个单项领先：huge-file（1.309，四表中仅次于 tsrs）、tiny-files-noemit（**0.852，四表最快**，且胜过 tsrs 的 0.891）。
- **tsc7-cs**：medium/checkers 族平价 Go、pr 族与启动族快于 Go（0.89~0.96），但 huge-file 2.108 与 incremental 236× 是两个结构性弱点。
- 每个数字的同批 95% CI 与 RSS 见批次 summary.json（`built/perf-cross/AB5a|b|c-*/summary.json`）。

## 4. 复现

```sh
cd csharp
node tools/performance-cli-local.mjs --manifest built/perf-cross/manifests/ts-csharp-r63.json \
  --go-executable built/perf-cross/pkgs/go-ref/lib/tsc-go.exe --samples 15 --server-gc \
  --directory built/perf-cross/AB5a-go-vs-r63          # tsc7-cs / tsrs 换 --manifest
# tsrs 需 --filter "^(?!help$)"；tsrs 二进制 built/perf-cross/pkgs/tsrs/lib/tsc.exe（源 C:\dev\GitHub\tsrs，cargo build --release -p tsrs_cli）
```
