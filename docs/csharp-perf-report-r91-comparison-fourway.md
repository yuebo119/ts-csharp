# 四方性能对比表（Go 基准，r91 节点，2026-10-31 本机同窗实测）

> **元数据** ｜ 类型: report ｜ 日期: 2026-10-31 ｜ 轮次: r91-comparison-4way ｜ 主题: four-way-vs-go
> **口径**：同机同日三批配对（Ryzen 9 8945HX 16C/32T，31.3 GiB），每批 15 对、3 预热、交替执行、中位数加 bootstrap 95% CI，本地门控驱动（method.md §1，污染对计入）。每对产物逐字节断言（退出码、stdout、发射文件哈希），三批全部通过。
> **环境**：测量窗口 `Win32_Processor.LoadPercentage` 51% 起、58% 止，非静默窗口；外部进程 ZCode 每批占用 142~173 CPU 秒。同二进制控制组 p95 相对差：批次 A 0.336、批次 B 0.170、批次 B2 0.040、批次 C 0.348。绝对时间只作方向，跨批次不可比。
> **取代关系**：本表是 r63 四方表之后的新测量窗口，不改写 r63 的历史结论；跨窗口差异只作方向参考。

## 0. 实现与版本

| 实现 | `--version` | 源版本 | 构建形态 | 二进制 sha256 前 16 | 大小 |
| --- | --- | --- | --- | --- | ---: |
| Go 参考 | `Version 7.1.0-dev` | 文档口径 microsoft/TypeScript `6ed638d3a5`（r38 锚）；二进制 `go version -m` 只报 `(devel)` | go1.27.3（`go version -m` 读出），`-tags=noembed -trimpath`，GOGC=100，lib 外置 | `c54ed3e57d3b4f5f` | 34.8 MB |
| 本仓 r90-t22b | `Version 7.1.0-dev` | ts-csharp `dd007c2`（HEAD，含 T2-2 与 T3-1 开关） | NativeAOT Release，ServerGC，DATAS off，lib 外置 | `872a1261ec82c012` | 28.1 MB |
| tsc7-cs | `Version 7.1.0-dev` | hozuki/tsc7-cs `107ded1` | NativeAOT Release，lib 内嵌 | `f4e66120cee191e3` | 23.4 MB |
| tsrs | `Version 7.1.0-beta (tsrs 0.20.1-ts7.1.0-beta, microsoft/TypeScript@3e9236361fa9)` | oxc-project/tsrs 0.20.1 | cargo release（rustc 1.99.1），lib 内嵌 | `2bc76ab918aedd32` | 25.2 MB |

本仓二进制出处用字符串机械核对：`built/r86c/tsgo-cs.exe` 不含 `TSHARP_UNION_MAP` / `TSHARP_REL_PROBE` 标记，`built/r90-t22b/tsgo-cs.exe` 两者都在，因此本表用后者，对应源码 HEAD `dd007c2`。

形态差异披露：Go 与本仓为 noembed 加外置 lib，tsc7-cs 与 tsrs 为内嵌。method.md §4 实测内嵌形态使纯启动负载慢 3.5~4%，即 tsc7-cs 与 tsrs 的启动族读数略偏悲观。

## 1. 主表（中位墙钟 ms；比值为同批配对，Go = 1.000）

Go 列取自批次 A。tsc7-cs 与 tsrs 的比值来自各自批次的同批 Go，不跨批比较。

| 负载 | Go (ms) | 本仓 (ms) | 本仓比值 [95% CI] | tsc7-cs (ms) | tsc7-cs 比值 [95% CI] | tsrs (ms) | tsrs 比值 [95% CI] |
| --- | ---: | ---: | --- | ---: | --- | ---: | --- |
| version（启动） | 54.7 | 55.3 | 1.010 [0.969, 1.030] | 48.3 | 0.905 [0.893, 0.917] | 44.7 | 0.825 [0.806, 0.886] |
| help（启动） | 56.5 | 57.3 | 1.015 [0.951, 1.056] | 52.0 | 0.951 [0.918, 1.155] | 排除 | 排除 |
| empty-project | 55.4 | 60.0 | 1.082 [1.034, 1.144] | 51.6 | 0.959 [0.911, 0.970] | 45.8 | 0.836 [0.799, 0.850] |
| small-first-diagnostic | 59.4 | 67.6 | 1.139 [1.098, 1.176] | 55.8 | 0.956 [0.932, 0.973] | 48.4 | 0.834 [0.824, 0.847] |
| medium | 97.7 | 112.4 | 1.150 [1.121, 1.227] | 104.7 | 1.058 [1.040, 1.085] | 82.7 | 0.836 [0.817, 0.851] |
| declarations | 90.3 | 98.6 | 1.091 [1.069, 1.102] | 92.2 | 1.014 [0.992, 1.030] | 78.8 | 0.835 [0.780, 0.905] |
| tiny-files | 240.9 | 294.7 | 1.223 [1.193, 1.242] | 299.5 | 1.250 [1.198, 1.295] | 245.4 | 1.030 [1.010, 1.054] |
| huge-file | 381.8 | 499.9 | 1.309 [1.290, 1.326] | 826.2 | 2.160 [2.121, 2.196] | 246.9 | 0.658 [0.644, 0.670] |
| host-paths | 60.7 | 71.1 | 1.173 [1.116, 1.231] | 57.4 | 0.967 [0.910, 0.978] | 50.7 | 0.847 [0.828, 0.886] |
| tiny-files-noemit | 124.2 | 106.1 | 0.854 [0.810, 0.930] | 156.8 | 1.287 [1.223, 1.310] | 106.5 | 0.854 [0.813, 0.894] |
| tiny-files-noemit-on-error | 245.4 | 299.3 | 1.220 [1.197, 1.256] | 303.0 | 1.245 [1.205, 1.270] | 250.3 | 1.031 [1.006, 1.055] |
| tiny-files-incremental-edit | 265.2 | 342.6 | 1.292 [1.254, 1.342] | 57,659.3 | 203.000 [203.000, 208.914] | 269.0 | 1.038 [1.025, 1.078] |
| medium-checkers-1 | 112.7 | 207.7 | 1.843 [1.775, 1.881] | 120.7 | 1.099 [1.084, 1.138] | 86.4 | 0.793 [0.771, 0.801] |
| medium-checkers-2 | 103.0 | 153.6 | 1.492 [1.378, 1.540] | 108.2 | 1.047 [1.026, 1.094] | 84.8 | 0.807 [0.793, 0.844] |
| medium-checkers-4 | 99.0 | 121.9 | 1.231 [1.206, 1.268] | 104.1 | 1.052 [1.014, 1.178] | 83.1 | 0.839 [0.812, 0.859] |
| medium-checkers-8 | 98.3 | 119.8 | 1.219 [1.131, 1.270] | 100.0 | 1.025 [0.970, 1.134] | 83.4 | 0.861 [0.831, 0.879] |
| medium-256m-heap-setting | 99.5 | 125.9 | 1.265 [1.217, 1.320] | 111.1 | 1.126 [1.040, 1.185] | 83.4 | 0.849 [0.833, 0.875] |
| project-references-clean | 64.2 | 86.0 | 1.340 [1.325, 1.412] | 60.9 | 0.966 [0.957, 1.155] | 54.5 | 0.839 [0.826, 0.979] |
| project-references-noop | 55.4 | 63.7 | 1.149 [1.127, 1.185] | 52.5 | 0.956 [0.941, 0.963] | 45.7 | 0.825 [0.817, 0.843] |
| project-references-implementation | 62.7 | 74.5 | 1.188 [1.158, 1.237] | 59.7 | 0.953 [0.791, 0.966] | 52.1 | 0.851 [0.839, 0.904] |
| project-references-declaration | 64.0 | 85.9 | 1.342 [1.324, 1.416] | 63.0 | 0.961 [0.831, 1.060] | 55.7 | 0.868 [0.859, 0.890] |
| project-references-config | 61.4 | 73.4 | 1.195 [1.163, 1.218] | 61.8 | 0.996 [0.939, 1.146] | 54.2 | 0.840 [0.766, 0.904] |
| project-references-package | 64.9 | 83.1 | 1.279 [1.255, 1.339] | 61.4 | 0.954 [0.853, 0.984] | 53.2 | 0.842 [0.806, 0.876] |

tsc7-cs 的 incremental-edit 只跑了 3 对（单次约 58 秒，15 对需约 29 分钟），CI 宽度因此不可与其余行比较。

## 2. 汇总（geomean 比值，Go = 1.000）

| 分组 | 项数 | 本仓 | tsc7-cs | tsrs |
| --- | ---: | ---: | ---: | ---: |
| 启动 4 项 | 4 / 4 / 3 | 1.060 | 0.943 | 0.831 |
| medium 族 7 项 | 7 | 1.308 | 1.060 | 0.831 |
| tiny-files 族 3 项 | 3 | 1.084 | 1.260 | 0.968 |
| project-references 6 项 | 6 | 1.246 | 0.964 | 0.844 |
| 重负载 11 项（r63 同口径） | 11 | 1.279 | 1.155 | 0.848 |
| 全部 22 项（除 incremental；tsrs 另除 help） | 22 / 22 / 21 | 1.205 | 1.065 | 0.845 |

## 3. 峰值 RSS（MiB，代表性负载）

| 负载 | Go | 本仓 | tsc7-cs | tsrs |
| --- | ---: | ---: | ---: | ---: |
| medium | 60 | 92 | 86 | 31 |
| huge-file | 172 | 331 | 878 | 85 |
| tiny-files | 51 | 108 | 81 | 40 |
| tiny-files-noemit | 40 | 41 | 46 | 22 |
| medium-checkers-1 | 57 | 89 | 85 | 29 |
| project-references-clean | 22 | 29 | 22 | 17 |

tsrs 的峰值 RSS 在所有负载上都低于 Go，huge-file 只有 Go 的 49%、本仓的 26%。本仓 huge-file 的 331 MiB 是 Go 的 1.9 倍。

## 4. 读表

- **tsrs 是唯一整体快于 Go 的实现**：全部 22 项 geomean 0.845（快 15.5%），重负载 11 项 0.848。除 tiny-files 族三项（1.03 上下）外，其余 19 项全部低于 0.87。huge-file 0.658 为全场最快。
- **本仓 r90-t22b**：全部 22 项 1.205，重负载 11 项 1.279。两个单项领先：tiny-files-noemit 0.854（与 tsrs 同值，四表最快并列），huge-file 1.309（快于 tsc7-cs 的 2.160，慢于 Go 与 tsrs）。最差项是 medium-checkers-1 1.843、project-references-clean 1.340、project-references-declaration 1.342、huge-file 1.309。
- **tsc7-cs**：全部 22 项 1.065，启动族、medium 族与 project-references 族接近 Go（0.94~1.06），但 huge-file 2.160 与 incremental-edit 203 倍是两个结构性弱点。它的 tiny-files 族 1.260 也明显慢于 Go。
- **三实现共同的相对位置**：tsrs 快于 Go，tsc7-cs 略慢于 Go，本仓慢约 20%。这与 r63 四方表的方向一致。

## 5. 与 r63 四方表的对照（跨窗口，方向性）

| 指标 | r63（2026-10-25） | r91（2026-10-31） | 变化 |
| --- | ---: | ---: | ---: |
| 本仓全部 22 项 | 1.176 | 1.205 | +2.5% |
| tsc7-cs 全部 22 项 | 1.037 | 1.065 | +2.7% |
| tsrs 全部 22 项 | 0.831 | 0.845 | +1.7% |
| 本仓 huge-file | 1.309 | 1.309 | 0 |
| tsc7-cs huge-file | 2.108 | 2.160 | +2.5% |
| tsrs huge-file | 0.649 | 0.658 | +1.4% |

三个挑战者相对 Go 的比值同时上移约 2%，方向一致，更像测量窗口的批次偏置而不是某一实现的退化（[推断]，依据是三侧同向移动且各自幅度接近）。这个窗口有两个变量同时变了：Go 锚从 r63 的 go1.27.1（sha `b14f5ce4…`）换成 go1.27.3 重建（sha `c54ed3e5…`），机器负载从 r63 的静默窗口升到 51%~58%。两者都可能造成 2% 量级的整体位移，本表不区分它们的贡献。

## 6. 复现

```sh
cd csharp
node tools/performance-cli-local.mjs --manifest ../built/perf-r91/manifests/ts-csharp.json \
  --go-executable ../built/perf-go/tsc-go.exe --samples 15 --server-gc \
  --directory ../built/perf-r91/AB-A-go-vs-csharp
node tools/performance-cli-local.mjs --manifest ../built/perf-r91/manifests/tsc7-cs.json \
  --go-executable ../built/perf-go/tsc-go.exe --samples 15 --server-gc \
  --filter '^(?!tiny-files-incremental-edit$).*' --directory ../built/perf-r91/AB-B-go-vs-tsc7
node tools/performance-cli-local.mjs --manifest ../built/perf-r91/manifests/tsc7-cs.json \
  --go-executable ../built/perf-go/tsc-go.exe --samples 3 --server-gc \
  --filter '^tiny-files-incremental-edit$' --directory ../built/perf-r91/AB-B2-incremental
node tools/performance-cli-local.mjs --manifest ../built/perf-r91/manifests/tsrs.json \
  --go-executable ../built/perf-go/tsc-go.exe --samples 15 --server-gc \
  --filter '^(?!help$).*' --directory ../built/perf-r91/AB-C-go-vs-tsrs
```

批次原始数据：`built/perf-r91/AB-A-go-vs-csharp/summary.json`、`AB-B-go-vs-tsc7/summary.json`、`AB-B2-incremental/summary.json`、`AB-C-go-vs-tsrs/summary.json`。聚合脚本：`built/perf-r91/aggregate.mjs`。

## 7. 口径与局限

1. 机器负载 51%~58%，外部进程 ZCode 每批 142~173 CPU 秒。控制组 p95 相对差 0.040~0.348，远高于 method.md §2 的 1.1% 噪声地板。低于约 5% 的单负载差异不应视为真实效应，判读以每行 CI 为准。
2. 绝对值禁止跨批次比较。主表 Go 列取自批次 A，tsc7-cs 与 tsrs 的比值来自各自批次的同批 Go。
3. tsrs 跟 TypeScript@`3e9236361fa9`（7.1.0-beta），比 Go 锚 `6ed638d3a5`（7.1.0-dev）新若干提交。全部已测负载上，候选侧与同批 Go 的退出码、stdout、发射文件哈希逐对一致（本仓 23 项、tsc7-cs 22 项加 incremental 3 对、tsrs 21 项），未观察到语义差异。
4. 形态差异：Go 与本仓 lib 外置，tsc7-cs 与 tsrs 内嵌。内嵌使启动族偏慢 3.5~4%，方向不利于 tsc7-cs 与 tsrs。
5. tsc7-cs 的 incremental-edit 只有 3 对，其余负载 15 对；tsrs 的 help 无完整帮助文本，按 r63 同规则排除。
6. 本仓二进制为 `built/r90-t22b`（源码 `dd007c2`），不是 `built/r86c`。后者不含 T2-2 标记，若误用会低估本仓。
