# 三方性能对比表（Go 基准，r63 节点，2026-10-25 本机同批）

> **元数据** ｜ 类型: report ｜ 日期: 2026-10-25 ｜ 轮次: r63-comparison ｜ 主题: three-way-vs-go
> 数据来源：`built/perf-cross/AB5a-go-vs-r63`（Go vs 本仓 r63）、`built/perf-cross/AB5b-go-vs-tsc7`（Go vs tsc7-cs），两批同日同 Go 二进制、本地门控驱动（method.md §1，污染对计入）、23 负载 × 15 对、逐对产物逐字节断言全过；控制组 medianRatio 0.9994 / 0.9777。
> **Go 参考**：TypeScript 仓 `6ed638d3a5`（r38 锚提交）worktree 重建，go1.27.1、`-tags=noembed -trimpath`、CGO_ENABLED=0、GOAMD64=v1，GOGC=100（出厂默认），sha256 `b14f5ce4da68…`。
> **本仓节点**：r63（git `8dff569`，NativeAOT + ServerGC + DATAS off，不内嵌 lib）。**tsc7-cs**：hozuki/tsc7-cs `107ded1`（同形态）。
> **tsrs 列为文献口径，非本批数据**：ts-rust（tsrs 前身，已并入 oxc-project/tsrs）2026-10-20 第三方同机配对（周杰DotNet 文章，hez2010 仓 harness，3 预热 5 样本中位）；Cloudflare 厂商口径（同 worker 数较 TS 7.0 快至多 8×/内存 −70%）为非 paired 宣称，不与下表混读。

## 1. 耗时比值（Go = 1.000，越小越快；>1 表示慢于 Go）

| 负载 | Go (ms，AB5a 批) | **本仓 r63** | **tsc7-cs** | tsrs（文献，第三方） |
| --- | ---: | ---: | ---: | ---: |
| version（启动） | 60.3 | 0.975 | 0.888 | 0.82 |
| help（启动） | 58.9 | 0.973 | 0.906 | — |
| empty-project | 58.1 | 1.044 | 0.923 | — |
| small-first-diagnostic | 62.4 | 1.101 | 0.964 | — |
| medium | 102.8 | 1.121 | **1.032** | 0.77 |
| declarations | 95.6 | 1.043 | **0.981** | 0.75 |
| huge-file | 391.4 | **1.309** | 2.108 | 0.97 |
| tiny-files | 245.4 | **1.217** | 1.251 | — |
| tiny-files-noemit | 128.2 | **0.852** | 1.264 | — |
| tiny-files-noemit-on-error | 251.5 | 1.195 | 1.189 | — |
| tiny-files-incremental-edit | 282.6 | 1.241 | 235.979（病态） | — |
| medium-checkers-1 | 114.0 | 1.876 | **1.057** | — |
| medium-checkers-2 | 107.1 | 1.464 | **1.034** | — |
| medium-checkers-4 | 104.7 | 1.242 | **1.015** | — |
| medium-checkers-8 | 102.7 | 1.126 | **1.004** | — |
| medium-256m-heap-setting | 103.8 | 1.141 | 1.100 | — |
| host-paths | 63.7 | 1.139 | **1.027** | — |
| project-references-clean | 67.0 | 1.305 | **0.935** | — |
| project-references-noop | 59.0 | 1.114 | **0.905** | — |
| project-references-implementation | 65.3 | 1.168 | **0.921** | — |
| project-references-declaration | 67.8 | 1.320 | **0.933** | — |
| project-references-config | 64.9 | 1.153 | **0.910** | — |
| project-references-package | 65.9 | 1.320 | **0.930** | — |

## 2. 汇总（geomean）

| 分组 | 本仓 r63 | tsc7-cs | tsrs（文献） |
| --- | ---: | ---: | ---: |
| **重负载 11 项**（medium 族 6 + tiny 族 3 + huge-file + declarations） | **1.212** | 1.156 | — |
| 全部 22 项（除 incremental-edit） | 1.176 | 1.037 | — |
| 有第三方 tsrs 数的 4 负载（version/medium/declarations/huge-file） | 1.088 | 1.280 | **0.83** |

## 3. 读表要点

- **对 r38 锚的推进**：重负载 11 项从 x1.384 降到 **x1.212**（−12.4%），主要由 r58 config 三因子（tiny 族、host-paths、medium 族）贡献；huge-file 1.369→1.309；ck1 1.973→1.876。W3 三期（r61~r63）分配 −1.24% 在墙钟上不可分辨，符合预期。
- **本仓反超面**：huge-file（1.309 vs 2.108）、tiny-files-noemit（**0.852 快于 Go**，tsc7-cs 为 1.264）、tiny-files（1.217 vs 1.251）。
- **tsc7-cs 的领先面**：checkers 族与 medium 平价于 Go（1.00~1.06）、pr 族快于 Go（0.90~0.94）、启动族 0.89~0.96；但其 huge-file 2.108 与 incremental 236× 病态是结构性弱点。
- **tsrs**：文献口径下 4 负载全部 ≤1.0（0.75~0.97），是唯一在 medium/declarations 上快于 Go 的实现；其优势经源码评估全部来自表示层（Rust 内存布局），算法与 Go 一致。Cloudflare 的"至多 8×"为厂商口径（不同负载/worker 配置），与本表不兼容，勿混读。
- 本表两批比值跨批不可互换绝对值；tsrs 列为 2026-10-20 不同机器不同样本数，只作方向参考。

## 4. 复现

```sh
# Go 参考（本机已部署于 built/perf-cross/pkgs/go-ref/lib，worktree 在 built/perf-cross/gowt）
cd csharp && node tools/performance-cli-local.mjs \
  --manifest built/perf-cross/manifests/ts-csharp-r63.json \
  --go-executable built/perf-cross/pkgs/go-ref/lib/tsc-go.exe \
  --samples 15 --server-gc --directory built/perf-cross/AB5a-go-vs-r63
# tsc7-cs 侧换 --manifest built/perf-cross/manifests/tsc7-cs.json
```
