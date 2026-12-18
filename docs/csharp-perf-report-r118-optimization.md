# r118 优化报告：解析预检内联、变量声明检查内联与绑定快路（2026-12-19）

## 1. 结论

r118 针对 r117 留下的 `huge-file` parse+bind（~55 ms）与 check（~35 ms）继续压缩，并验证了 medium/declarations 的符号按需化上限：

- **巨大夹具最终相位**（`--extendedDiagnostics`）：Parse 39 → **33~35 ms**，Bind 16 → **15 ms**，Check 35 → **29~33 ms**，总时间 **190 → 171~184 ms**；按该口径 check 已与 tsrs 的 31 ms 同档。
- **官方配对 r118-final 对 r117-final**（控制组 p95 25.75%，0 污染）：21 项 geomean **1.0031**（噪声内），`huge-file` **0.9798 [0.959,0.990]**（205.03 → 200.90 ms，−2.0%）；`medium` 0.9884 [0.983,1.016]、`declarations` 1.0211 [0.992,1.037]；组内 `medium-checkers-4` 出现一次 1.1026 噪声尖峰，其余负载接近 1.0。RSS 配对几何 1.0025。
- **官方配对 r118-final 对 tsrs PGO**（控制组 p95 15.17%，0 污染）：21 项 geomean **1.2145**；分组 启动 1.2259 / medium 1.2510 / tiny 1.0386 / PR 1.2867 / 其它 1.1487；`huge-file` **0.9891 [0.982,1.008]**（199.64 vs 201.83 ms，中位略快于 tsrs）；`medium` 1.2008、`declarations` 1.2043、`medium-checkers-1` 1.4036、`tiny-files-noemit` 0.9775；RSS 对 tsrs 几何 **1.7034×**（huge 101.4 vs 81.0 MiB，medium 49.2 vs 28.4，decl 47.1 vs 26.4）。
- **确定性分配**（`--checkers 1`，3 次交替中位）：三夹具与 r117 持平（medium +0.02%、huge −0.01%、declarations +0.03%；对 r93 仍为 −58.66% / −74.02% / −53.35%）。本轮时间收益来自 CPU 路径缩短，不来自分配下降。
- **门禁**：Release 0 警告 0 错误；`BYTECHECK-OK (r93-base-all-rebuild == r118-final2-all)`；`INCREMENTAL-OK (r93-base-inc-rebuild == r118-final2-inc)`；架构 `169 edges / 305 hand-written public types`；safety 首轮 95/96（`--emit-foundations-safety` 已知偶发段错误，单测复跑 137 assertions 通过），第二次全量 **96/96 pass** + content-mappers exit 0 + `SUITE-OK`。最终二进制 `built/r118-final/tsgo-cs.exe` sha256 `6ff72c56c3a7bb57162d0e8efd90108de5d710600c06160f447274c3fa38fb10`，29,902,336 B。

## 2. 改动与归因

### A 解析器：原始字节预检内联与关键字快速分流

- `SkipSimpleTrivia`、`IsAsciiIdentifierStart/Part` 标记 `AggressiveInlining`。
- `LooksLikeSimpleObjectLiteral` 的关键字判断改为首字节分支的 `IsSimpleLiteralKeyword`；`LooksLikeSimpleTypeLiteral` 改为首字节分组的 `IsSimpleTypeKeyword`，避免每个属性多次 `SequenceEqual`。
- 保留 `TryParseSimpleTypeLiteral`/`TryParseSimpleObjectLiteral` 的同步直解与原始字节预检；预检保护 medium/declarations 不产生投机节点。
- `ParseStatementWorkerCore` 对 `preparsedModifiers + var/const/let` 增加同步快路，`Token == ExportKeyword` 直接进入 `ExportCore`；`ExportCore` 改为非 async 包装，只有 export-as / export= / export default / export type / export {} / export * 进入 async 慢路；`DeclarationWithExportCore`、`ModifiersCore` 保持同步包装。
- 结果：huge parse **39 → 33~35 ms**，parse 分配维持 34.86 MB 左右；medium/declarations 分配节奏未回退。

### B 检查器：变量声明链内联、变量检查同步化

- `Checker.Source.CheckSourceElementAsync` 在 `VariableDeclarationListNode` 分支内直接处理普通变量声明（无 capture、无 JSDoc、无错误时）：设置 `CurrentSourceNode`、调用 `BeforeSourceElement`、依次同步完成 `VariableGrammarAsync`、`CheckDeclarationName`、`FunctionDeclarations.VariableAsync`、`CheckDisposableInitializerAsync`、`CheckMergedExportsAsync`，跳过 16,384 次递归的 `CheckSourceElementAsync` async 帧；ProbesEnabled/JSDoc 情形走原路径保持诊断口径。
- `FunctionDeclarations.VariableAsync` 增加同步快路：变量声明为 `Identifier`、注解为简单关键字类型字面量、有初始化器、非 ForIn、符号 `ValueDeclaration` 指向自身且非 Alias 时，直接完成声明标志检查、`values.GetAsync`、`CachedExpressionAsync`、`CheckLiteralAssignableAsync` 与 shadowing 检查；任一 ValueTask 未同步完成时交给对应异步续体，避免无谓的 async 状态机。
- 结果：huge check **35 → 29~33 ms**；medium/declarations 无耗时回退（官方配对 0.9884 / 1.0211，噪声内）。

### C Binder：导出变量直接建符号与无操作子节点跳过

- `TryFastExportedVariable`：对 TS/TSX 模块顶层的 `export const|let`、模块级容器、无冲突同名符号的变量声明，直接按泛化 `ModuleMember -> Declare` 的最终形态创建两个符号并写入 `locals`/`exports` 表（局部符号 `ExportValue`、导出符号 `BlockScopedVariable` 且以源文件符号为 Parent），跳过 Generic `Declare` 的名称解析、冲突扫描与两次表插入路径；存在同名或非标准场景回退原路径。
- `EachChild` 跳过不可见子节点的 `Visit` 调用：简单关键字类型字面量（Visit 本身返回 default）与可整体跳过的简单对象字面量（Visit 本身返回 default），减少巨大夹具每行 2 次 binder 递归调用。
- 结果：huge bind 16 → **15 ms**；`Symbols` 35,847 保持 r117 延迟合成后的水平；symbol 内存不变。

### D 失败试验：广义对象字面量符号延迟绑定（已回退）

- 试验把“对象字面量符号延迟合成”从“纯字面量值”扩大到任意 `Identifier: 任意表达式` 属性：binder 跳过对象字面量/属性符号创建但仍遍历初始化表达式；checker 在 `CheckerSymbols.Declaration` 按需合成。
- 结果：binder `Symbols` 指标 medium 20,038 → 13,894、declarations 20,057 → 13,913，但 checker 泛型字面量路径立即按需合成回同一批符号，**managed 堆/RSS/确定性总分配不变**（medium 16.30 → 16.30 MB，alloc 28.86 → 28.86 MB），且增加绑定/合成双路径复杂度。该扩大条件已回退到 r117 的简单字面量条件，仅保留 `EachChild` 对简单字面量的跳过。
- 结论：medium/declarations 的 RSS 差距主要是 AST/NodeList 基础布局与保留语义对象，不是对象字面量符号延迟本身；需要表示层/AST 级进一步工作。

## 3. 确定性分配曲线

| 夹具 | r93 基线 | r117-final | r118-final | 对 r117 | 对 r93 |
|---|---:|---:|---:|---:|---:|
| medium | 69,820,880 | 28,860,880 | 28,865,488 | +0.02% | −58.66% |
| huge-file | 339,276,120 | 88,147,904 | 88,142,896 | −0.01% | −74.02% |
| declarations | 56,343,288 | 26,274,496 | 26,283,272 | +0.03% | −53.35% |

数据：`built/perf-r118/alloc-r118.json`；曲线：`built/perf-r118/curve-alloc-r118.json`。本轮确定性分配持平，符合“工时收益来自同步包装/预检内联/检查帧消除，而非少分配”的归因。

## 4. 官方配对结果

### 4.1 r118-final 对 r117-final（15 对，Server GC，控制组 p95 25.75%，0 污染）

| 指标 | 数值 |
|---|---:|
| 21 项 geomean（after/before） | **1.0031** |
| 分组：启动 / medium / tiny / PR / 其它 | 0.9852 / 1.0176 / 0.9966 / 1.0037 / 0.9882 |
| huge-file | **0.9798 [0.959, 0.990]**（205.03 → 200.90 ms） |
| medium / declarations | 0.9884 [0.983,1.016] / 1.0211 [0.992,1.037] |
| tiny-files / host-paths | 0.9987 / 0.9966 |
| RSS 配对几何（after/before） | 1.0025；huge 101.3 → 101.4 MiB |

该批控制组 p95 25.75%，噪声导致 `medium-checkers-4` 单点 1.1026、`medium-checkers-2` 1.0143，整体 geomean 落在 1.0 附近；huge 的方向（CI 上界 0.990）与确定性分配持平共同说明主要收益在 huge 的 CPU 路径。

### 4.2 r118-final 对 tsrs PGO（15 对，控制组 p95 15.17%，0 污染）

| 指标 | 数值 |
|---|---:|
| 21 项 geomean（本仓 ÷ tsrs） | **1.2145** |
| 分组：启动 / medium / tiny / PR / 其它 | 1.2259 / 1.2510 / 1.0386 / 1.2867 / 1.1487 |
| huge-file | **0.9891 [0.982, 1.008]**（199.64 vs 201.83 ms） |
| medium / declarations | 1.2008 / 1.2043 |
| medium-checkers-1 / tiny-files-noemit | 1.4036 / 0.9775 |
| RSS 几何（本仓 ÷ tsrs） | **1.7034×**；huge 101.4 vs 81.0 MiB（1.252×），medium 49.2 vs 28.4（1.732×），decl 47.1 vs 26.4（1.784×） |

控制组 p95 15.17%，未达到 G0 的 ≤10% 门槛，耗时只作方向；huge 的 CI 上界 1.008 表明本仓在巨大负载上已与 tsrs 处于统计同档。medium/declarations 的 RSS 仍为 1.73/1.78×，未因本轮符号试验改善。

## 5. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r118-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r118-final2-all --binary built/r118-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r118-final2-inc --binary built/r118-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r118/alloc-r118.mjs
node built/perf-r118/pkg.mjs r118-final built/r118-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r117/manifest-r117-final.json \
  --manifest built/perf-r118/manifest-r118-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r118/AB-final-vs-r117-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r118-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r118/AB-final-vs-tsrs-pgo
node built/perf-r118/charts.mjs
```

## 6. 限制与下一步

- huge 剩余：parse ~33~35 ms vs tsrs 29 ms（其中原始字节预检仍占约数毫秒；可把预检与解析合并成单趟词法校验）；check 29~33 已与 tsrs 31 同档；bind 15 ms 仍主要是 32,768 个变量/导出符号的创建与表插入。
- medium/declarations RSS 1.73/1.78× 尚未改善：广义延迟符号试验证明按需合成会补回全部符号；下一步需针对 AST 节点/NodeList 布局（小列表内联、节点字段紧凑化）或减少保留类型/符号图结构，属于表示层级改造。
- 两批官方配对控制组 p95 25.75%/15.17%，噪声仍大，G0 需安静窗口复测；`--emit-foundations-safety` 在首轮全量复现一次偶发失败，单测与次轮全量通过；PR/startup 本批噪声内。
- 25 夹具历史脚本/夹具集缺失仍待处理；r118 报告/图表/ledger/state 未推送。

## 7. 图表

- [index.html](charts/r118/index.html)
- [optimization-curve.svg](charts/r118/optimization-curve.svg)
- [alloc-vs-r93.svg](charts/r118/alloc-vs-r93.svg)
- [ratio-vs-tsrs.svg](charts/r118/ratio-vs-tsrs.svg)
- [duration-vs-tsrs.svg](charts/r118/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r118/geomean-history.svg)
- [vs-r117.svg](charts/r118/vs-r117.svg)
- [rss-vs-tsrs.svg](charts/r118/rss-vs-tsrs.svg)
