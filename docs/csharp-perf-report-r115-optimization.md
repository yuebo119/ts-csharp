# r115 优化报告：Scanner/Parser 快路、检查器/发射器去异步与同步化、文件系统目录缓存与 IdenticalShape 顶层短路

> 分支 `main`（r115 改动在工作树期间经自动记录逐文件提交；最终二进制 `built/r115-g/tsgo-cs.exe` sha256 `784f942cfc416854dbb87920e8ae0396a4c8831e41ef154c5c12a1c0abedf764`，29,739,520 B）；对照 `built/r114-final/tsgo-cs.exe`（sha256 `449d7933…`，29,501,440 B）与 tsrs PGO `built/perf-r107/pkgs/tsrs-pgo/lib/tsrs.exe`（sha256 `ae435e6fba…`）。
> 测量协议：`docs/csharp-perf-method.md`；原始数据在 `built/perf-r115/`；图表在 `docs/charts/r115/index.html`。上一轮报告：`docs/csharp-perf-report-r114-optimization.md`。

## 1. 结论

1. **确定性分配继续下降（强证据）**：`--checkers 1 --extendedDiagnostics` 的 `CLR allocated bytes` 3 夹具 3 轮交替中位：
   - medium：r114 29,891,248 → **r115 28,833,456 B**，对 r114 **−3.54%**，对 r93 69,820,880 **−58.70%**；
   - huge-file：r114 116,744,272 → **r115 111,200,792 B**，对 r114 **−4.75%**，对 r93 339,276,120 **−67.22%**；
   - declarations：r114 27,155,992 → **r115 26,242,312 B**，对 r114 **−3.36%**，对 r93 56,343,288 **−53.42%**。
2. **同批配对耗时（r115-final ÷ r114-final，15 对，`--server-gc`）**：21 项 geomean **0.9894（−1.06%）**；分组 启动 1.0212 / medium 0.9868 / tiny 0.9243 / PR 1.0198 / 其它 0.9633；RSS 配对几何 **0.9922**。其中 `tiny-files` 0.8432 [0.815, 0.986]、`huge-file` **0.9124 [0.894, 0.936]**、`tiny-files-noemit-on-error` 0.9361、`medium-checkers-1` 0.9629。本批控制组 p95 46.19%（未过 G0，噪声较大），PR 族约 +2.0% 可能主要来自启动/二进布局与测量噪声，未单独根因。
3. **r115-final 对 tsrs PGO（15 对，`--server-gc`，控制组 p95 5.70%，0 个污染 pair）**：21 项 geomean **1.2280**；分组 启动 1.2193 / medium 1.2502 / tiny 1.0519 / PR 1.2869 / 其它 1.2781；`huge-file` 1.212 [1.197, 1.260]、`medium` 1.198、`declarations` 1.217、`medium-checkers-1` 1.379、`tiny-files` 1.074、`tiny-files-noemit` **0.984**；**RSS 对 tsrs 几何 1.7110×**（huge 123.2 vs 80.9、medium 48.9 vs 28.4、declarations 46.9 vs 26.5）。本批控制组 p95 5.70%（≤10%）且无污染，首次满足 G0 洁净窗口要求（上一批 r114 为 1.2813 但控制组 p95 47.94%，跨批不可直接比较；同批改进以 r115 vs r114 为准）。
4. **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r115-g-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r115-g-inc)`；safety **95/96 pass**（失败 `--npm-process-safety`，文档基线内；另一次整轮运行曾出现 `--emit-foundations-safety` 一次性段错误，直接重跑 11/11 通过，见 §6）；content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。

## 2. 先定位：基准夹具的真实耗时结构

用干净进程内计时（`TSHARP_STARTUP_TRACE` 的 in-main，按 CLI 标志组合拆分：`--noEmit --noCheck --declaration false` 为 parse+bind，`--noEmit --declaration false` 追加 check，全量为 emit+decl）和 AOT 临时 `TSHARP_EMIT_TRACE`（测量后已移除）得到：

| 夹具 | parse+bind | check | emit+decl | r114 合计 in-main | tsrs 参考（同批） |
|---|---:|---:|---:|---:|---|
| medium | 18.6 ms | 4.5 ms | 24.4 ms | 47.5 ms | medium 总 wall 93.9 ms（含 ~53 ms 启动） |
| huge-file | 90.6 ms | 73.5 ms | 70.7 ms | 234.8 ms | 总 wall 216.9 ms；Check 31 ms、Emit 102 ms |
| declarations | 19.3 ms | ~0 ms | 17.4 ms | 36.4 ms | 总 wall 78.2 ms |

发射相位拆分（AOT 实测，clean）：declarations 64 文件的 `DeclarationTransformer` 12.8 ms CPU、打印 7.4 ms CPU、文件写入 57.6 ms CPU（并发和）；medium 128 个输出文件的 JS 转换 6.8 ms、声明转换 8.0 ms、打印 12.1 ms、文件写入 151 ms CPU（并发和）。**文件写入（含 Windows Defender/文件系统开销）占据 medium/declarations emit 的 70~85% CPU 时间**，这是短文件负载的主要地板；同时 Scanner/Parser 与检查器对象字面量路径是算法侧的主要成本。

## 3. 优化轮 A～G（逐轮改动、收益与原因）

时间列为进程内 in-main 配对（r115 内部同一会话，9~11 对交替、全新夹具副本、中位；不含启动），用于轮次归因；官方配对见 §5。

| 轮次 | 改动 | 确定性分配结果（相对上一轮） | 时间结果与原因 |
|---|---|---|---|
| **A** | ① `Scanner.Scan`：ASCII 空格/制表符连跑跳过、`\n/\r` 快速推进，常见单字节标点直达（`{ } ( ) [ ] ; , : ~ @ .`）；`ScanNumber` 对 ≤15 位无前导零的十进制整数直接把源码切片作为规范值，跳过 `double.TryParse + "R" Format + Copy`；② `TokenFacts.IdentifierKind` 对非小写 ASCII 首字节快速拒绝；③ `Checker.ContextualDeprecationsAsync` 增加上一上下文类型缓存，避免同一规范化目标类型 16k 次重走 `ContextualTypeCannotHaveDeprecatedMembers`。 | medium −0.99%、huge −0.49%、decl −0.71% | 巨大夹具 parse-only 91.3→87.8 ms（−3.8%），全量 237.9→229.3 ms（−3.6%）；medium 全量基本持平（解析体量小）。原因是巨大夹具 16,384 个数字字面量与 32k 个关键字类型/标识符大幅减少扫描分支与数字格式化分配；Medium 修复量小。 |
| **B** | ① `Scanner.ScanIdentifier` 增加全 ASCII 紧致字节循环，并让 `Scan` 对 ASCII 标识符首字节直接进入 `ScanIdentifier`；② `Parser.Types` 把 `UnionConstituentCore(false)` 中的单层交叉类型解析内联，去掉 `UnionTypeCore(true)→UnionConstituentCore(true)` 两级 async 帧；③ 数值字面量检查不再二次解析文本：`LiteralGrammar` 对 ≤15 位纯数字跳过 `JsNumber.FromString`（`ExceedsMaxSafeInteger`），`ExpressionTypes` 新增 `NumericValue` 整数快路；④ `Checker.ObjectElementContextWithApparentAsync` 对 Identifier 属性名直接使用 AST 文本，跳过绑定符号查找与链接探测；⑤ `SyntaxPrinter.WriteHelpers` 用 `IReadOnlyList` 空/单元素快路+稳定插入排序替代 LINQ `OrderBy/ThenBy`。 | medium −0.18%、huge +0.01%、decl −0.12% | 巨大 parse-only 88.4→85.6 ms（−3.2%）、全量 229.5→223.6 ms（−2.6%）；medium 全量 52.3→48.5 ms（−7.3%，pairs 噪声大）；decl −1.1%。Scanner 紧致循环与类型层内联直接削减解析 CPU，数字检查快路削减每属性两次解析；说明：分配端 B 几乎中性，收益主要来自 CPU。 |
| **C** | ① `DeclarationSymbolTracker` 的 `Func` 诊断选择器改为 `DiagnosticContext` 记录结构（节点+nameOnly 或自定义选择器），消除每个可诊断节点（PropertySignature/VariableDeclaration 等）的闭包/委托分配；② `SyntaxRewriter.VisitAsync`/`VisitRawAsync` 改为同步完成快路包装（仅慢路进入 async 状态机），`TypeEraser.VisitNodeAsync` 与 `DeclarationTransformer.InvisibleAsync` 同样同步包装；③ `ExpressionContexts.WidenLiteralAsync` 对“字面量遇到非字面量原语上下文”直接返回 `number/string/bigint/boolean` 单例，跳过 `LiteralAsync→widening.LiteralAsync→RegularTypeAsync` 四层调用；④ `ObjectLiterals` 重复属性检测改用可池化 `DuplicateSeen`（4 个内联槽 + 溢出字典），小字面量零哈希/零字典访问。 | medium **−2.38%**、huge **−2.37%**、decl **−2.51%** | 同批时间：huge 全量 226.8→224.9 ms（−0.8%）、declarations 36.6→36.1 ms（−1.4%）、medium 基本持平。分配下降主要来自每节点委托/闭包与异步包装的消除（巨大/medium 各约 0.6~0.7 MB/夹具），Wall 收益小于分配收益符合 r90 结论：中等负载下 GC 被并行遮蔽，只有巨大负载转换一部分。 |
| **D** | ① `SymbolTypes.GetAsync` 对已缓存的 `Variable/Property` 解析类型增加前置快路（仅非诊断模式，避免改变探测口径），跳过栈守卫+探测帧+异步派发；② `RelationDiagnostics.CheckAsync` 同步完成快路 + `Checker.CheckLiteralAssignableAsync` 直接透传 `ValueTask<bool>`（去掉多余 async 包装，接口改 `ValueTask<bool>`）；③ `CheckDisposableInitializerAsync`、`CheckMergedExportsAsync`、`VariableGrammarAsync` 拆同步快路，避免每变量/每声明进入无实际 await 的异步状态机；④ `PhysicalFileSystem.WriteFile` 缓存已创建目录（并发字典 + `DirectoryNotFoundException` 重建重试），避免 64~128 个输出文件逐个 `Directory.CreateDirectory`。 | medium −0.04%、huge −0.02%、decl −0.11% | medium 48.7→45.1 ms（**−7.4%**）、huge 227.6→223.4 ms（−1.85%）、decl 36.5→35.1 ms（−3.8%）。同时 AOT emit trace 显示写文件 CPU（并发和）decl 57.6→45.2 ms（−21%）、medium 151→131 ms（−13%）；说明：D 的收益几乎全是墙钟/CPU（目录创建与多余异步帧），分配很小，印证 emit 写文件路径是短文件负载的主要成本。 |
| **E（尝试并回退）** | 试验：在 `TypeCore` 用“先 `scanner.Scan()` 预看下一个 token 是否终止符”的关键字快路，并把 `UnionTypeCore` 的首个 constituent 解析整体内联（复刻交叉类型逻辑）。 | — | 实测 medium 0.998 / huge 1.0076 / decl 1.0228（退化），**整体回退**。原因：预看导致简单关键字也额外扫描一次 token；UnionTypeCore 复制大段分支增大方法/状态机与代码体积，抵消省下的 async 帧。 |
| **F** | 保留并改写为“无预看”的 `TypeCore` 关键字快路：先按原路径消费关键字（`Peek(Next != DotToken)`），仅当下一个 token 明确是类型终止符（`; , } ) ] { = => > : EOF`）时直接返回关键字节点；否则恢复扫描器/解析器状态走原路径。 | 中性（+0.01%/+0.20% 噪声内） | medium 46.5→46.2 ms（−0.65%）、huge 221.9→219.5 ms（−1.08%）、decl 35.5→35.4 ms（−0.28%）。无预看消除了 E 的主要退化源，保留了省去 Union/UnionConstituent/Postfix 三层 async 帧的收益；结果较小但方向一致。 |
| **G（final）** | 在 `Checker.CheckLiteralAssignableAsync` 顶部对“fresh object literal 源类型 + 非 `TypeReference` 目标 ObjectType”执行与关系引擎同源的 `TryIdenticalShape` 短路（仅 `context.TraceRecorder is null`，保留 tracing 输出不变）：形状完全一致（成员表已解析、属性名/可选性/检查位/ResolvedType 引用同一）直接返回 `true`，跳过关系键构造、Session 租借、Operation 与实际关系缓存写入。 | medium −0.06%、huge **−1.96%**、decl −0.13%（对 r114 累计：−3.54% / −4.75% / −3.36%） | huge 219.5→217.2 ms（−1.05%）；medium/decl 噪声内。分配下降 2.2 MB（huge）来自字面量关系不再写入 `PackedMap` 关系缓存（16k 个唯一 fresh 类型的关系结果从不复用）；时间收益为消除 16k 次关系入口链（约 0.1~0.2 µs/次）。 |

**未起作用的尝试（已放弃，不进产品）**：
- GC 相关：`DOTNET_GCHeapHardLimit`（32/64/80/96 MiB）、`DOTNET_GCConserveMemory=5/9`、`DOTNET_gcConcurrent=0`、工作站 GC；RSS 测量受 OS 工作集/内存压力波动大（同一 `huge` base 一次 80.4 MiB、另一次 126.7 MiB），且硬限制/工作站均导致明显耗时退化；不使用。
- emit pipeline 深度（`TSHARP_EMIT_PIPELINE_MAX_WORKERS=8` + workers 8/16）：medium 116.6/114.7 ms vs base 112.1 ms，无墙钟收益（写入吞吐是系统级地板，额外调度只增开销）。
- 保留的全局写法：`Scanner` 关键字拒绝、纯数字快路、ASCII 标识符循环、同步包装、目录缓存（并发字典实例级，删除目录后 `DirectoryNotFoundException` 重建，保留原有写失败诊断路径）。

## 4. 确定性分配与优化曲线

### 4.1 正式分配（`--checkers 1`，3 次交替中位）

| 夹具 | r93 基线 | r114-final | **r115-final** | 对 r114 | 对 r93 |
|---|---:|---:|---:|---:|---:|
| medium | 69,820,880 | 29,891,248 | **28,833,456** | **−3.54%** | **−58.70%** |
| huge-file | 339,276,120 | 116,744,272 | **111,200,792** | **−4.75%** | **−67.22%** |
| declarations | 56,343,288 | 27,155,992 | **26,242,312** | **−3.36%** | **−53.42%** |

原始：`built/perf-r115/alloc-r115.json`；逐轮曲线数据：`built/perf-r115/curve-alloc-r115.json`。

### 4.2 逐轮曲线（MB，图见 `docs/charts/r115/optimization-curve.svg`）

| 轮次 | medium | huge-file | declarations | 相对上一轮（medium / huge / decl） |
|---|---:|---:|---:|---|
| r114-final | 29.891 | 116.744 | 27.156 | — |
| A | 29.596 | 116.173 | 26.962 | −0.99% / −0.49% / −0.71% |
| B | 29.541 | 116.186 | 26.929 | −0.18% / +0.01% / −0.12% |
| C | 28.838 | 113.430 | 26.253 | **−2.38% / −2.37% / −2.51%** |
| D | 28.826 | 113.412 | 26.225 | −0.04% / −0.02% / −0.11% |
| F | 28.850 | 113.426 | 26.278 | +0.08% / +0.01% / +0.20% |
| **G(final)** | **28.833** | **111.201** | **26.242** | −0.06% / **−1.96%** / −0.13% |

## 5. 配对结果（`--server-gc`，15 对交替）

### 5.1 r115-final 对 r114-final（控制组 p95 46.19%，噪声较大，0 污染 pair）

原始：`built/perf-r115/AB-final-vs-r114-final/summary.json`。比值 = r115 ÷ r114（<1 本仓更快）。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **0.9894（−1.06%）** |
| 分组 geomean | 启动 1.0212 / medium 0.9868 / tiny 0.9243 / PR 1.0198 / 其它 0.9633 |
| 峰值 RSS 配对几何 | **0.9922** |
| 代表负载 | tiny-files 0.8432 [0.815, 0.986]；huge-file 0.9124 [0.894, 0.936]；tiny-files-noemit-on-error 0.9361；medium-checkers-1 0.9629；medium 0.9963；declarations 0.9977；tiny-files-noemit 1.0003 |
| 说明 | PR 族约 +2.0%（1.02~1.05）与版本启动 +1.8 ms 同向，可能与二进制体积/启动页布局或批次噪声有关；核心 medium/huge/tiny 均方向正确，确定性分配为强证据 |

### 5.2 r115-final 对 tsrs PGO（控制组 p95 **5.70%**，0 污染 pair，G0 ≤10% 满足）

原始：`built/perf-r115/AB-final-vs-tsrs-pgo/summary.json`。比值 = 本仓 ÷ tsrs。

| 指标 | 数值 |
|---|---:|
| 21 项 geomean | **1.2280** |
| 分组 geomean | 启动 1.2193 / medium 1.2502 / tiny 1.0519 / PR 1.2869 / 其它 1.2781 |
| huge-file | **1.212 [1.197, 1.260]**（286.70 vs 236.61 ms；RSS 123.2 vs 80.9 MiB） |
| medium | 1.198（107.66 vs 89.83 ms；48.9 vs 28.4 MiB） |
| declarations | 1.217（100.61 vs 82.68 ms；46.9 vs 26.5 MiB） |
| medium-checkers-1 | 1.379（129.09 vs 93.59 ms） |
| tiny-files | 1.074（277.99 vs 258.79 ms） |
| tiny-files-noemit | **0.984**（112.11 vs 113.89 ms） |
| 峰值 RSS 对 tsrs 几何 | **1.7110×** |
| 控制组 p95 | **5.70%**（首次满足 G0 洁净窗口；r114 上批 1.2813 时为 47.94%，跨批不作直接比较） |

## 6. 限制与下一步

1. **RSS 仍是 1.71×（巨大 123.2 vs 80.9 MiB）**：r115 只把该比值从 1.733× 降到 1.711×。存活堆（GC managed bytes：huge 70.2 MB、medium 16.6 MB）主要来自 AST 节点（约 30 万节点）、符号/链接与类型图；要继续压需要表示层/布局级改造（紧凑节点、结构体化/unsafe slab、符号链接内联、对象字面量临时符号归池），超出本轮风险预算。GC 硬限制/工作站/并发开关实测无净收益或有墙钟退化。
2. **剩余墙钟差距**：huge check 约 70 ms vs tsrs 31 ms，parse+bind 约 83 ms vs tsrs 29 ms；medium/declarations 的 emit 被文件写入系统地板主导（128/64 个小文件并发写，独立 C# 微基准 128 文件并行 ~14-17 ms），继续压短文件 emit 需减少写文件次数/异步化写队列或改变输出形态，不能只靠打印机优化。
3. **PR 族 +2.0% / 启动 +1.8 ms**：与 r114 同批对比出现的小幅回退未完全归因，怀疑与二进制从 29.50 增至 29.74 MB 的启动页/布局或批次噪声有关；下一轮应固定二进制体积目标或做单变量启动页实验。
4. **G0**：本轮 tsrs 批控制组 p95 5.70% 达标；对 r114 批 46.19% 仍未达标，仍受外部机器/输入波动影响，需要后续在安静窗口复测 r115。
5. **Safety 抖动**：本轮完整 safety 套件 95/96（`--npm-process-safety` 文档基线，已知环境不稳定类）；另一次运行曾出现 `--emit-foundations-safety` 一次性段错误（depth 20000 深递归测试），单独复跑 11/11 通过，需后续排查是否为既有浅栈边界问题或包装层栈帧差异。
6. 工作树中 r115 改动与报告/图表尚未整体提交推送（自动记录钩子产生了逐文件提交）。

## 7. 门禁与验证

| 门禁 | 结果 |
|---|---|
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 15 夹具逐字节（r115-g） | `BYTECHECK-OK (r93-base-all-rebuild == r115-g-all)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc-rebuild == r115-g-inc)` |
| safety 套件 | **95/96 pass**（失败 `--npm-process-safety` 文档基线）+ content-mappers exit 0 + `SUITE-OK`；`--emit-foundations-safety` 单测复跑 11/11 通过（见 §6.5） |
| 架构检查 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 最终二进制 | `built/r115-g/tsgo-cs.exe` sha256 `784f942cfc416854dbb87920e8ae0396a4c8831e41ef154c5c12a1c0abedf764`，29,739,520 B |

## 8. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r115-g
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r115-g-all --binary built/r115-g --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r115-g-inc --binary built/r115-g --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r115/alloc-r115.mjs
# 包与 manifest（等价于 built/perf-r115/pkg.mjs）
node built/perf-r115/pkg.mjs r115-g built/r115-g
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r114/manifest-r114-final.json \
  --manifest built/perf-r115/manifest-r115-g.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r115/AB-final-vs-r114-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r115-g/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r115/AB-final-vs-tsrs-pgo
node built/perf-r115/charts.mjs
```

## 9. 图表

- [index.html](charts/r115/index.html)
- [optimization-curve.svg](charts/r115/optimization-curve.svg)
- [alloc-vs-r93.svg](charts/r115/alloc-vs-r93.svg)
- [ratio-vs-tsrs.svg](charts/r115/ratio-vs-tsrs.svg)
- [duration-vs-tsrs.svg](charts/r115/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r115/geomean-history.svg)
- [vs-r114.svg](charts/r115/vs-r114.svg)
- [rss-vs-tsrs.svg](charts/r115/rss-vs-tsrs.svg)
