# 全项超越 tsc7-cs 的改动计划（r91 基线，2026-10-31）

> **元数据** ｜ 类型: plan ｜ 日期: 2026-10-31 ｜ 轮次: r91-plan ｜ 主题: beat-tsc7-all-loads
> 基线：`docs/csharp-perf-report-r91-comparison-fourway.md`。本仓 22 项赢 4 项，输 18 项。
> 目标：22 项全部不慢于 tsc7-cs（比值 <= tsc7-cs 的同批比值）。本计划只做差距预算与改动定位，不含实施。

## 0. 差距预算（本仓减 tsc7-cs，ms）

| 负载族 | 负载 | 差距 | 可改的杠杆 |
| --- | --- | ---: | --- |
| 启动 | version / help / empty / small | +7.0 / +5.3 / +8.4 / +11.8 | 启动固定成本 7 ms |
| 小工程 | medium / declarations / host / heap | +7.7 / +6.4 / +13.7 / +14.8 | 声明 checker、辅助 checker、emit |
| checker 数 | checkers-1 / 2 / 4 / 8 | +87.0 / +45.4 / +17.8 / +19.8 | emit（ck1 占 74 ms）、声明 checker |
| 工程引用 | pr-clean / noop / impl / decl / config / package | +25.1 / +11.2 / +14.8 / +22.9 / +11.6 / +21.7 | 每工程固定成本，疑似同一组 checker |
| 已领先 | tiny / huge / noemit / noemit-error / incremental | -5 / -326 / -51 / -4 / -57 秒 | 保持 |

## 1. P0-1：checkers-1 的 emit 吞吐（最大单项）

同一夹具、`--checkers 1`、带 emit、`--extendedDiagnostics`：

| 指标 | 本仓 | tsc7-cs |
| --- | ---: | ---: |
| Emit 总耗时 | 102 ms | 24 ms |
| 其中 Transform | 32 ms | 未分项 |
| 其中 Print | 84 ms | 未分项 |
| Check | 56 ms | 24 ms |
| Total | 196 ms | 79 ms |

Transform 与 Print 有重叠，两项不可相加。`--declaration false` 后本仓 emit 仍有 58 ms，tsc7-cs 12 ms，说明差距不在声明，而在 JS 的 transform/print 每文件成本。ck1 的 87 ms 配对差里，约 78 ms 来自 emit。

改动点：
1. `csharp/src/TypeScript.Compiler/Programs/CompilerProgram.Emit.cs:125` 的 `FileEmitter.EmitAsync`，print 路径是主项。先给 `SyntaxPrinter` 与 `EmitTextWriter` 做分配与每 token 开销的专项剖析，目标是 print 吞吐提升 2 倍以上。
2. 串行分支已经借用池属主 checker（`Incremental/Emit.cs:154-175`），所以差距不是 checker 冷启动，别再往“换 checker”方向改。
3. 若 print 优化到 tsc7-cs 量级，ck1 差距从 87 ms 降到约 13 ms，再叠加 P0-2 与 P0-3 可以进 5 ms 内。

## 2. P0-2：声明诊断复用池 checker

`csharp/src/TypeScript.Compiler/Incremental/IncrementalProgram.Diagnostics.cs:88-96` 在 `GetDeclarationDiagnosticsCoreAsync` 里 `Program.CreateCheckerAsync` 新建 `declarationChecker`。

改动：改用已有的 `checkerPool`，按文件 `AcquireAsync(file.Syntax)` 取属主 checker，传给 `GetDeclarationDiagnosticsWithCheckerAsync`。这与同文件 `:35` 的全局诊断和 `Emit.cs:97` 的 emit 池复用方式一致。

证据：medium `--checkers 1 --noEmit`，`declaration: true` 时 Types 4,880 对 3,212；`declaration: false` 时 3,273 对 3,212。声明路径贡献 1,607 个类型，占差值的 96%。checkers-1 上声明 checker 的 diagnostics Total 约 18 ms。

预期：ck1 约 -18 ms，medium/declarations 约 -5~10 ms，pr 族每个子工程各减一份。

## 3. P0-3：去掉程序初始化的辅助 checker

`csharp/src/TypeScript.Compiler/Incremental/IncrementalProgram.cs:93` 为枚举 ambient modules 创建 checker。它只用 `checker.Symbols.Globals` 与 `checker.Symbols.PatternModules`，而 `Checker.Symbols => program.Symbols`，这两个表在程序绑定阶段已经存在。

改动：把 `checker.Symbols` 换成 `Program.Symbols`，删除这次 `CreateCheckerAsync`。trace 里该 checker 不检查任何文件，却初始化自己的 TypeContext。

预期：所有负载固定 -5~10 ms，pr 族按子工程数叠加。

## 4. P1-1：启动固定成本

`--version` 的本仓进程里，Main 内只有约 5 ms；配对实际耗时 55.3 对 48.3，差 7 ms 在进程创建、镜像映射与运行时初始化。镜像 28.1 MB 对 23.4 MB。

改动方向：裁剪未用功能与静态数据、评估 `IlcOptimizationPreference=Size` 对启动和稳态的净效果。没有测量前不要承诺能全部关掉。

影响：version / help / empty / small 四项只能靠这一项追平，其余负载各减 7 ms。

## 5. P1-2：project-references 每工程固定成本

pr-clean 86.0 对 60.9，差 25.1 ms；pr-decl 85.9 对 63.0，差 22.9 ms。`--build` 不产 `--generateTrace`，本轮未分解。

[推断] 每个子工程都会走一遍 P0-2 与 P0-3 的 checker 创建，因此这两项落地后 pr 族应同步收窄。落地后复测；若仍差 10 ms 以上，再给 build 路径加每工程相位探针。

## 6. P1-3：检查器每操作成本

P0 落地后重测。若 medium/ck1 的 check 仍慢，按 r90 的探针数据定位：
- `objectLiteral` 8.3 MB、`objectMutable` 7.4 MB、`objectProperty` 6.6 MB（medium 1,536 个字面量）。
- `relationCompare` 1.7 MB、`checkerRelated` 1.7 MB。
优先做分配削减与关系比较的命中率，不重开 r90 已否决的表示层重写。

## 7. 验证协议

1. 每项改动单独一批配对，15 对、交替、逐字节断言，CI 必须排除 1.0 才宣告收益。
2. 全项验收跑 r91 的同一 22 负载；每个负载的比值要 <= tsc7-cs 的同批比值。
3. 回归门禁：build 0/0、safety 96 旗标、25 夹具 bytecheck、架构 177 边/328 公开类型。
4. 若某项改动 CI 含 1.0，回退该项，不进入下一项。

## 8. 顺序与预期

| 顺序 | 改动 | 预期差距变化 | 风险 |
| --- | --- | --- | --- |
| 1 | P0-2 声明 checker 复用 | ck1 -18 ms，medium/declarations -5~10 ms，pr 族按工程数减 | 低，接口现成 |
| 2 | P0-3 辅助 checker 删除 | 全负载 -5~10 ms | 低，`Program.Symbols` 已有 |
| 3 | P0-1 print/transform 吞吐 | ck1 -40~60 ms，ck2/ck4/ck8 同步 | 中，需专项剖析 |
| 4 | P1-1 启动 | 全负载 -7 ms | 中，镜像裁剪不确定 |
| 5 | P1-2 pr 每工程 | pr 族 -10~20 ms | 低，先测后改 |
| 6 | P1-3 check 每操作 | 剩余差距 | 高，需新剖析 |

前两项是小改动，落地并测完就能确认 ck1 与 pr 族的可压缩量。第三项决定“全项超越”是否成立：print 吞吐若只能提升 1.5 倍，ck1 仍会差 20 ms 左右。

## 9. P0-2 / P0-3 实测：中性，已回退（2026-11-01）

实施内容：
1. `IncrementalProgram.InitializeAsync` 在干净非增量构建（`previous == null`、非 incremental、非 tracing/diagnostics 会话）跳过辅助 checker，`ReferencesAsync` 同步跳过。
2. `GetDeclarationDiagnosticsCoreAsync` 优先从 `checkerPool` 取文件属主 checker，池不存在时回退单 checker。

门禁：build 0/0；同目录换二进制 `BYTECHECK-OK`（10 夹具）；safety 95/96，失败集合等于文档基线；架构 177 边/328 公开类型。

配对 A/B（旧 r90-t22b 对 新二进制，23 负载 × 15 对，control p95 0.207）：

| 指标 | 结果 |
| --- | --- |
| geomean（after/before） | 1.015 |
| after 更快且 CI 排除 1.0 | 0 项 |
| after 更慢且 CI 排除 1.0 | 4 项（pr-impl 1.021、ck2 1.023、pr-package 1.024、pr-noop 1.030） |
| 其余 | 19 项 CI 含 1.0 |

结论：两项改动在基准上没有可宣告的收益，按预注册规则回退，源码回到 `dd007c2`。ck1 的 87 ms 差距不由声明 checker 或辅助 checker 主导；同一夹具的 emit 仍是 102 ms 对 24 ms，下一项应直接做 print/transform。

另外记录一个门禁副作用：去掉辅助 checker 会让 `--tracing-safety` 的断言数从 10974 降到 10641（`TracingTests` 对每条 trace 事件逐条断言）。实施时用 `CompilationCapture.Current is not null` 门控可保留 tracing 会话的 checker，safety 恢复 95/96。

## 10. print 容量实验：分配 −35.8%，实际耗时落在构建噪声内，已回退（2026-11-01）

改动：`CompilerProgram.Emit.cs:174` 的 `SyntaxPrinter` 工作栈容量从 `tree.Statements.Count + 1024` 改为 `+ 64`。`Part` 约 64 字节，512 个小文件原来每个预分配 1024 个 Part，合计约 33 MB。

确定性结果（tiny-files，`--checkers 1 --extendedDiagnostics`）：

| 指标 | 旧 | 新 | 变化 |
| --- | ---: | ---: | ---: |
| `CLR allocated bytes` | 87,986,448 | 56,508,312 | −31.5 MB（−35.8%） |
| `Print time` | 327 ms | 321 ms | −6 ms |
| `Emit time` | 356 ms | 343 ms | −13 ms |

配对 A/B（15 对 × 23 负载，control p95 0.28）：

| 方向 | geomean | CI 排除 1.0 |
| --- | ---: | --- |
| 正向（旧 before → 新 after） | 1.0116 | 0 项更快，6 项更慢 |
| 反向（新 before → 旧 after） | 0.9898 | 5 项旧更快，0 项旧更慢 |

两个方向一致：新二进制慢约 1%。这是同码不同构建的本底差，与 r90 控制组（r86c 对 r90-head，1.4%/2.2%）同量级，不是容量改动本身。分配收益真实，实际耗时效应低于构建噪声，按协议回退。

方法学结论：当前窗口每次重新发布 AOT 二进制的构建噪声就是 1~2%，与要追的微优化同量级。后续改动必须满足其一：用同一二进制的环境变量开关做 A/B；或追求 >5% 的结构性效应。否则测不出来。

下一项仍是 emit print/transform：ck1 的 print 84 ms 对 tsc7-cs 的整个 emit 24 ms，差距是结构性的。建议先给 print 路径加同一二进制的开关（例如 `TSHARP_PRINT_MODE=legacy|new`），再做 printer/writer 跨文件复用与扁平 Part 栈的实现，用同二进制 A/B 验证。

## 11. print 容量默认切换：tiny-files −4.35%（同二进制 A/B，2026-11-01）

同一二进制、`TSHARP_PRINT_CAPACITY=large|small`、21 对交替、3 预热：

| 负载 | large ms | small ms | 比值 | small 更快的对数 |
| --- | ---: | ---: | ---: | ---: |
| tiny-files ck1 | 542.8 | 519.2 | 0.9565 | 16/21 |
| medium ck1 | 210.9 | 211.2 | 1.0016 | 11/21 |
| medium ck4 | 106.8 | 108.9 | 1.0192 | 9/21，配对 0.713~1.389，噪声 |

结论：容量改动对 tiny-files 有 4.35% 的真实收益，medium 中性。此前“新二进制慢 1%”确认是构建噪声，不是改动。默认切换为 small；`TSHARP_PRINT_CAPACITY=large` 保留回退与后续 A/B。

门禁：bytecheck 同目录 `BYTECHECK-OK`（10 夹具）、safety 95/96 落在基线、架构 177 边/328 公开类型。

边界：这 4.35% 落在已经领先的 tiny-files 上，不改变 checkers-1/2 与 project-references 的差距。ck1 的 print 84 ms 对 tsc7-cs 整个 emit 24 ms 仍是结构性问题，需要 printer/writer 跨文件复用或 transform/print 两阶段拆分，并配 `TSHARP_PRINT_MODE` 同二进制开关验证。
