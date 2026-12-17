# r99：小列表去拷贝、打印器容量懒分配与检查器类型分派

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r99 ｜ 主题: small-list / capacity / dispatch
> 基线：r98-final3（本工作树未提交，r97 基线提交 `c995514`）；最终产物：`built/r99-final2`。
> 全流程 8 阶段/49 细块的拆解见 `docs/csharp-perf-report-r97-tsrs-gap-analysis.md`，r98 更新见 `docs/csharp-perf-report-r98-optimization.md`。

## 1. 结论

1. **r99 实施 4 组低风险优化**：
   - `NodeBuilder.Detach` 对 `count <= 8` 的小列表改逐元素复制与置空，避免每次列表收尾调用 `Array.Copy`/`Array.Clear`；r98a 采样中 `NodeBuilder.Detach` 的 `Array.Copy` 曾占 15.7% 权重，r99a 采样中该链从热点表消失（仅余 `ListCore`/`InterfaceCore` 0.05%）。
   - `SyntaxPrinter` 的 `PartStack` 改为首次 `Reserve` 时才按初始容量分配；`FileEmitter` 的 JS 与声明 printer 都按 `3 * statementCount + PendingCapacityMargin` 预估容量。这样 medium 这类非分段文件避免扩容，huge-file 的分段打印外层 printer 不再提前分配大数组。
   - `CheckedFunctionTypeWorkerAsync` 将 23 类类型节点的顺序 `is` 判定改为 `SyntaxKind` 分派；r98a 采样里 `CheckedFunctionTypeWorkerAsync` 的 `CastHelpers` 链（0.80%）在 r99a 前 30 热点中消失。
   - `EmitContext.Environments` 的 `variableScopes`/`lexicalScopes`/`scopePool` 预置容量（8/8/16），减少 `StartVariableEnvironment` 的 `Stack.PushWithResize`。
2. **确定性分配继续下降**（AOT 同口径 `--checkers 1 --diagnostics`，Types/Symbols/Instantiations 全等）：

| 夹具 | r98-final3 | r99-final2 | 变化 | 对 r93 回退基线 |
| --- | ---: | ---: | ---: | ---: |
| medium | 48,120,952 B | **47,361,712 B** | **−1.58%** | **−32.11%**（69,761,424 B） |
| huge-file | 259,108,200 B | **258,568,672 B** | **−0.21%** | **−23.79%**（339,260,648 B） |

   medium 分项：Print 15,814,536→15,416,584 B（−2.52%）、Transform 13,173,640→13,074,320（−0.75%）、Emit 18,831,504→18,056,544（−4.12%）、Check 15,939,992→15,949,928（+0.06%）；Parse 24,843,368→24,568,344（−1.11%）。huge 的 Transform −0.19%、Emit −0.45%，Print 基本持平。
3. **峰值 RSS**（官方 harness 5 对，`--server-gc`）：medium 68.16→67.52 MiB（−0.95%）、declarations 62.70→62.30（−0.63%）、medium-checkers-1 65.23→64.50（−1.11%）、huge-file 259.84→259.72（−0.05%）、version 12.40→12.46（+0.50%，小额波动）。
4. **耗时本轮仍不可宣告**：控制组 p95 24.69%、同二进制控制组 medianRatio 1.2187，噪声覆盖配对信号；版中位比为 version 1.009、medium 0.992、declarations 1.078（CI [1.002,1.103]）、huge 1.010、ck1 1.010。declarations 的 CI 虽排除 1.0，但同批控制组自身漂移 +21.9%，需在安静窗口复测确认，不能作为回退或收益结论。
5. **门禁全绿**：Release 0 警告 0 错误；AOT 10 夹具 `BYTECHECK-OK (r93-base-fixed == r99-final2)`；safety 95/96（唯一 `--npm-process-safety` ⊆ 基线）且 content-mappers exit 0（`SUITE-OK`）；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
6. **仍未全面超越 tsrs**：21 负载对 tsrs PGO 的 geomean 仍未在安静窗口重测（r93 锚点 1.4189）；25 夹具 bytecheck、G0 控制组门槛与 r98/r99 的 git 提交仍待处理。

## 2. 触及分块与状态更新

| 细块 | 变更 | 证据 | 剩余空间 |
| --- | --- | --- | --- |
| C4 解析列表构建 | `NodeBuilder.Detach` 小列表（≤8）手写复制/清空 | r99a 采样中 Detach 的 `Array.Copy` 链从 15.7% 级降到 <0.1%；r98→r99 medium Parse 分配 −1.11% | r99a 采样中 `NodeBuilder.Add` 的 `Array.Copy`（来自 `ParseFileCore` statements 列表扩容）占 4.36%；可评估按源文件长度/语句数预估初始容量或分块构建，需内存对照 |
| E3 符号/类型检查 | `CheckedFunctionTypeWorkerAsync` 改 `SyntaxKind` switch（23 个类型 Kind 组） | r98a 中 `CastHelpers <- CheckedFunctionTypeWorkerAsync` 0.80% 链在 r99a 前 30 热点中消失；r99a CastHelpers 剩余主链为 `SyntaxPrinter.NeedsParentheses/InExtendsForChild`、`ExpressionContexts.TypeParameterQueryPossible`、`FunctionDeclarations.VariableAsync` 等 | `ExpressionContexts.ConstAsync/MutableAsync` 的 `CastHelpers` 约 0.4～0.6%；`ObjectLiterals.GrammarCoreAsync` 的类型链；`NeedsParentheses`/`InExtendsForChild`/`TypePrecedence` 合计约 1.5% |
| G1 打印工作栈 | `PartStack` 懒分配；JS/声明 printer 容量按 3×语句数+余量预置；`EmitContext` 环境栈预置容量 | medium Print 分配 −2.52%；huge Print 基本持平（外层分段 printer 不再预分配）；r99a 打印器 `PartStack.Reserve` 扩容链不再是主要热点 | `PartBlock.EnsureCapacity`/`PartBlock` 池容量跳动仍约 0.22% 采样；`Segments.cs` 三处 `List<Part>` 尚未迁移；旧死方法 `BlockBody`/`BlockMembers` 待清理 |
| E9 表达式/字面量 | 无直接改动 | 仍为 `ObjectLiterals.CreateLiteralAsync`、`ExpressionContexts` 等局部热点 | 需热点轮次逐个替换类型链/闭包，避免一次性大改 |

其余分块（启动/配置、Program 图、绑定、关系引擎、memo 缓存、增量/收尾）本轮未触碰；已关闭家族列表见 r97 §3.9，未重开任何一项。

## 3. 本轮验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r99-final2` AOT） | `BYTECHECK-OK (r93-base-fixed == r99-final2)` |
| safety 96 flags | 95/96 pass（唯一 `--npm-process-safety` ⊆ 基线），content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（AOT `--checkers 1 --diagnostics`） | medium 48,120,952→47,361,712 B（−1.58%，对 r93 −32.11%）；huge 259,108,200→258,568,672 B（−0.21%，对 r93 −23.79%）；Types/Symbols/Instantiations 全等（medium 3273/20038/2，huge 65682/134151/0） |
| harness 5 对（`--server-gc`） | 控制组 p95 24.69%；RSS 见 §1 第 3 条；耗时中位比见 §1 第 4 条，不作收益宣告 |

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r99-final2
cd ..
node csharp/tools/perf-verify.mjs --label r99-final2 --binary built/r99-final2 --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/probe-run.mjs medium ../built/r99-final2/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node .ai/scratch/probe-run.mjs huge-file ../built/r99-final2/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r98-final3.json \
  --manifest built/perf-r95/manifest-r99-final2.json \
  --samples 5 --server-gc --filter '^(version|medium|medium-checkers-1|declarations|huge-file)$' \
  --directory built/perf-r95/AB-r99-vs-r98
```

原始数据：`built/perf-r95/AB-r99-vs-r98/summary.json`；探针输出 `.ai/scratch/r99f2-ab-*.txt`、`.ai/scratch/r99-ab-*.txt`；采样 `.ai/scratch/trace-managed-med4-r99a.speedscope.json`；门禁 `.ai/scratch/r99-final2-safety.log`、`.ai/scratch/r99-final2-publish.log`。

## 4. 记录更新与下一步

- **新增已优化**：r99 小列表 Detach 去 `Array.Copy/Array.Clear`、PartStack 懒分配与 3×语句容量、CheckedFunctionTypeWorkerAsync Kind switch、EmitContext 环境栈预容量。
- **仍未做/可继续**：
  1. `NodeBuilder.Add` 的 statements 列表扩容复制（r99a 4.36% 采样），先评估源长度/语句数预估或分块 builder；需要中性与大文件内存对照。
  2. 打印器 `Segments.cs` 3 处 `List<Part>`、`PartBlock.EnsureCapacity` 扩容、死方法清理。
  3. 打印器 `NeedsParentheses`/`InExtendsForChild`/`TypePrecedence` 与 `ExpressionContexts.TypeParameterQueryPossible` 的 `CastHelpers`，逐个按 Kind/flag 快路径处理。
  4. Checker `MemberwiseClone`（约 4.5% 采样）和 `RefMap` 扩容/哈希、`ModuleExports` 字典枚举拷贝。
  5. 解析器剩余 List：JSON expressions、`ModifiersCore`、`SourceMetadata`、`Reparse`。
  6. C2 print worker、25 夹具、G0 安静窗口、21 负载对 tsrs geomean 复测。
- **git 状态**：r98 与 r99 改动都仍在工作树中未提交（r97 的 4 个提交 `9663599..c995514` 已落在 `perf/r95-extreme`，未推送）。
