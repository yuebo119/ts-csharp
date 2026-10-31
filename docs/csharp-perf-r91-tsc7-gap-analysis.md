# tsc7-cs 相对本仓的性能优势：r91 差距归因（2026-10-31）

> **元数据** ｜ 类型: report ｜ 日期: 2026-10-31 ｜ 轮次: r91-gap-analysis ｜ 主题: tsc7-cs-gap
> 数据来源：`docs/csharp-perf-report-r91-comparison-fourway.md` 的同批配对，加上本轮针对性探针（`--extendedDiagnostics` 计数、`--generateTrace` checker 计数、受控夹具）。
> 结论口径：类型计数是确定性指标；墙钟与相位时间受本窗口负载 51%~58% 影响，只作方向。

## 0. 先修正问题范围

tsc7-cs 不是全面更快。r91 的 22 项（除 incremental-edit，tsrs 另除 help 的同一口径）里它赢 18 项，本仓赢 4 项：huge-file、tiny-files、tiny-files-noemit、tiny-files-noemit-on-error。incremental-edit 本仓快 57 秒，但按 r63 口径不计入 22 项，单列在表里。

| 本仓更快的负载 | 本仓 ms | tsc7-cs ms | 本仓快多少 |
| --- | ---: | ---: | ---: |
| huge-file | 499.9 | 826.2 | 326 ms |
| tiny-files-noemit | 106.1 | 156.8 | 51 ms |
| tiny-files-incremental-edit（不计入 22 项） | 342.6 | 57,659.3 | 57 秒 |
| tiny-files | 294.7 | 299.5 | 5 ms |

geomean 上 tsc7-cs 领先（1.065 对 1.205），是因为它在多数小负载上快 5~25 ms，不是因为它在大负载上更强。差距集中在启动、medium、checkers 与 project-references 四族。

## 1. 已定位的最大单项：本仓为声明诊断多建了一个 checker

`--checkers 1` 下用 `--generateTrace` 数 checker：

| 场景 | 本仓 checker 数 | tsc7-cs checker 数 | 实际检查文件的 checker |
| --- | ---: | ---: | --- |
| medium，`--noEmit` | 3 | 1 | 本仓仅 checker 1；checker 0/2 不检查任何文件 |
| medium，emit | 2 | 1 | 本仓 checker 1；另一个不检查文件 |
| 单文件，`--noEmit --declaration false` | 2 | 1 | 本仓 checker 1 |

代码路径：`csharp/src/TypeScript.Compiler/Incremental/IncrementalProgram.Diagnostics.cs:75-96`。当 `NoEmit == true && (Declaration == true || Composite == true)` 时，本仓仍会计算声明诊断，并在 `GetDeclarationDiagnosticsCoreAsync` 里 `Program.CreateCheckerAsync` 新建一个 `declarationChecker`。tsc7-cs 在同场景只有 1 个 checker，声明/emit 走同一个池 checker（trace 与源码 `Compiler/CheckerPool.cs` 的 `GetCheckerForFileNonExclusive` 一致）。

每个 checker 都有自己的 `TypeContext`，构造时重新初始化全局类型。两个不检查文件的 checker 因此产生纯开销。

### 1.1 确定性类型计数证据

medium 夹具，`--checkers 1 --noEmit`：

| 配置 | 本仓 Types | tsc7-cs Types | 差值 |
| --- | ---: | ---: | ---: |
| `declaration: true` | 4,880 | 3,212 | +1,668 |
| `declaration: false` | 3,273 | 3,212 | +61 |

声明相关路径贡献 1,607 个类型，占差值的 96%。关掉声明后，本仓只剩 +61 个类型。

同一夹具默认 4 checkers、`--noEmit`：

| 实现 | Types | Instantiations |
| --- | ---: | ---: |
| 本仓 | 5,790 | 16 |
| tsc7-cs | 3,632 | 8 |

### 1.2 墙钟表现与并行摊薄

r91 的 checkers 族配对：

| 负载 | 本仓 ms | tsc7-cs ms | 差值 |
| --- | ---: | ---: | ---: |
| medium-checkers-1 | 207.7 | 120.7 | +87.0 |
| medium-checkers-2 | 153.6 | 108.2 | +45.4 |
| medium-checkers-4 | 121.9 | 104.1 | +17.8 |
| medium-checkers-8 | 119.8 | 100.0 | +19.8 |

差值从 1 checker 的 87 ms 收敛到 4 checkers 的 18 ms。多出来的 checker 工作是可并行的，checker 池开大后被摊薄；剩下来的约 18~20 ms 接近启动与固定成本地板。

`--extendedDiagnostics` 的相位时间只作参考：本仓的 Check time 带探针膨胀（r90 §0.6 已记录 relationCompare 探针叠加），不能与 tsc7-cs 的 Check time 直接比。声明 checker 在 diagnostics Total 上约 18 ms（0.099 s 对 0.081 s），其余墙钟差需要按配对测量读。

## 2. 次因：程序初始化阶段的辅助 checker

`--checkers 1` 的 medium trace 里，本仓的 checker 0 在第二个 `createProgram` 之后、池 checker 之前创建，不检查任何文件，但初始化了自己的 TypeContext。对应路径很可能是 `Incremental/IncrementalProgram.cs:93`：`InitializeAsync` 为了枚举 ambient modules 与计算文件哈希创建一个 checker（[推断]，依据是 trace 顺序与该方法的调用位置）。该 checker 的类型产出较小（trace 文件 9 KB，池 checker 913 KB，声明 checker 407 KB），但固定成本存在。

## 3. 固定成本：启动与 program/config

| 负载 | 本仓 ms | tsc7-cs ms | 差值 |
| --- | ---: | ---: | ---: |
| version | 55.3 | 48.3 | +7.0 |
| empty-project | 60.0 | 51.6 | +8.4 |
| small-first-diagnostic | 67.6 | 55.8 | +11.8 |

启动差约 7 ms。本仓二进制 28.1 MB，tsc7-cs 23.4 MB 且 lib 内嵌；`version` 不加载 lib，所以差距来自镜像与静态初始化（[推断]，未做 ILC 层面对比）。

project-references 族差 11~25 ms：

| 负载 | 本仓 ms | tsc7-cs ms | 差值 |
| --- | ---: | ---: | ---: |
| project-references-clean | 86.0 | 60.9 | +25.1 |
| project-references-noop | 63.7 | 52.5 | +11.2 |
| project-references-declaration | 85.9 | 63.0 | +22.9 |
| project-references-package | 83.1 | 61.4 | +21.7 |

`--build` 模式不产出 `--generateTrace`，本轮未分解。按第 1 节的机制推测是每个子工程重复创建辅助 checker 或 program 的固定成本（[推断]，待测）。

## 4. tsc7-cs 更慢的两项

| 负载 | 本仓 ms | tsc7-cs ms | 比值 |
| --- | ---: | ---: | ---: |
| huge-file | 499.9 | 826.2 | tsc7 慢 65% |
| tiny-files-incremental-edit | 342.6 | 57,659.3 | tsc7 慢 168 倍 |
| tiny-files-noemit | 106.1 | 156.8 | tsc7 慢 48% |

huge-file 的差距在 emit 路径，本仓的 emit 属主派发与打印路径明显更优。incremental-edit 是 tsc7-cs 的已知病态（r58 已记录其 `incremental: true` 固定 40~50 秒）。这两项与第 1 节的 checker 机制无关。

## 5. 归因结论

| 差距来源 | 证据强度 | 对总差距的贡献 |
| --- | --- | --- |
| 声明诊断多建 checker（含 TypeContext 重初始化） | 强，确定性类型计数 + trace checker 数 | 类型差值 96%；checkers-1 墙钟直接可测 18 ms（87 ms 的 21%） |
| 程序初始化辅助 checker | 中，trace 顺序与代码路径 | 固定小项 |
| 启动镜像与静态初始化 | 中，配对墙钟 7 ms | 所有负载的固定项 |
| project-references 固定成本 | 弱，未分解 | 11~25 ms，机制待测 |
| 本仓在大负载上的 emit/增量优势 | 强，配对墙钟 | 抵消项，使 geomean 差距小于多数小负载的差距 |

checkers-1 的 87 ms 里，声明 checker 直接可测 18 ms，启动约 7 ms，剩余约 60 ms 未逐项分离。候选是辅助 checker 0、每类型成本、config/program 固定成本，本轮没有足够证据把其中任何一项定为主因。

可执行的改进方向（未实施，需另立轮次）：声明诊断与 emit 复用池的属主 checker；`--noEmit` 下按 tsc7-cs 行为跳过声明诊断；程序初始化的 ambient module checker 改为惰性；启动镜像与静态初始化单独定价。

## 6. 复现

```sh
# 类型计数（确定性）
cd built/perf-r91/AB-A-go-vs-csharp/medium/csharp
<binary> --project . --checkers 1 --noEmit --extendedDiagnostics --pretty false
<binary> --project . --checkers 1 --noEmit --declaration false --extendedDiagnostics --pretty false

# checker 数与类型分布
<binary> --project . --checkers 1 --noEmit --generateTrace <dir> --pretty false
# 读 <dir>/legend.json 的 checker 数与 types_*.json 的文件大小
```

本轮探针夹具：`built/perf-r91/probe/{v-base,v-nodecl,num*,obj*,literal-only,iface-only,typed-literal}`；trace：`built/perf-r91/trace-*`。

## 7. 局限

1. 类型计数是确定性指标，跨实现可比；墙钟、Check time、Alloc 相位受本窗口负载与探针影响，只作方向。
2. `--extendedDiagnostics` 的 Check time 在本仓带探针膨胀，禁止跨实现直接比（method.md §7.1b 与 r90 §0.6）。
3. `--build` 模式的 checker 数未测，project-references 的机制归因标 [推断]。
4. 声明 checker 的 18 ms 是 diagnostics Total 口径，不是配对墙钟；checkers-1 的 87 ms 配对差里还有启动、config 与每类型成本未逐项分离。
