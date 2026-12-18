# r117 优化报告：检查器延迟/同步化、解析字面量直解与对象字面量符号延迟合成（2026-12-19）

## 1. 结论

r117 继续压缩 r116 的剩余缺口，并把 `huge-file` 拉进与 tsrs 基本同一档：

- **巨大夹具全流程**：官方配对 246.16 → **220.17 ms（0.8944 [0.877,0.906]）**；同批对 tsrs PGO **1.0023 [0.975,1.022]**（220.17 vs 221.81 ms），已进入统计噪声内追平区间；若按同批中位，`huge-file` 与 tsrs 的差距从 r116 的约 1.10× 降到约 1.00×。
- **相位**（`--extendedDiagnostics`，huge）：check **~47 → 35 ms**；bind **26 → 16 ms**；parse **42~44 → 39 ms**（直解后一度 33~35 ms，加入原始字节预检以保护 medium/decl 分配后为 39 ms）；总时间 216~225 → **190 ms**。
- **符号与内存**：huge `Symbols` **84,999 → 35,847**（少 49,152 个对象字面量/属性绑定符号）；`managed` 53.7 → **46.5 MB**；峰值 RSS `huge-file` 111.7 → **101.3 MiB（−9.3%）**；对 tsrs RSS 几何 **1.693×**（huge 1.157×，medium 1.729×，declarations 1.780×）。
- **确定性分配**（`--checkers 1`，3 次交替中位）：huge **−11.00%**（99.02 → 88.13 MB，对 r93 **−74.03%**）；medium −0.36%、declarations −0.36%，三夹具同向改善。`Alloc bind` 15.99 → 9.40 MB（−41%）、`Alloc parse` 38.99 → 34.86 MB。
- **官方配对 r117-final 对 r116-final**：21 项 geomean **0.9903**；分组 启动 1.0034 / medium 0.9885 / tiny 1.0028 / PR 0.9944 / 其它 0.9476；`huge-file` **0.8944 [0.877,0.906]**、`medium` 0.9454 [0.871,1.027]（噪声大）、`declarations` 0.9823 [0.940,1.005]；控制组 p95 36.17%，0 污染；RSS 配对几何 0.9938（`huge-file` 111.7 → 101.3 MiB）。
- **官方配对 r117-final 对 tsrs PGO**：21 项 geomean **1.2099**（r116 1.2156）；分组 启动 1.2233 / medium 1.2380 / tiny 1.0378 / PR 1.2857 / 其它 1.1521；`huge-file` **1.0023 [0.975,1.022]**；控制组 p95 31.11%，0 污染（本批噪声大，耗时只作方向；确定性分配、符号数、managed 堆、RSS 与逐字节门禁为强证据）。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r117-final-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r117-final-inc)`；safety **95/96 pass**（唯一 `--npm-process-safety` 文档基线，另一轮预演 96/96）+ content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。最终二进制 `built/r117-final/tsgo-cs.exe` sha256 `1befc6ecfa6f76c5bba963d67c33844a9959cac3e58ab96640bf420464436b51`，29,860,352 B。

## 2. 巨大夹具相位与资源对照

| 口径（`--extendedDiagnostics`，huge） | r116-final | r117-final | 说明 |
|---|---:|---:|---|
| Parse time (summed) | 0.042~0.044 s | **0.039 s**（直解无预检时 0.033~0.035 s） | 字面量/类型字面量直解；原始字节预检保护大小夹具分配 |
| Bind time (summed) | 0.026 s | **0.016 s** | 对象字面量/属性绑定符号延迟合成，少遍历 3 层子树 |
| Check time (summed) | 0.047~0.049 s | **0.035 s** | 跳过无 @deprecated 目标的 DeferExpression/ContextualDeprecations、同步 Const/上下文快路、线性可达性快路 |
| Symbols | 84,999 | **35,847** | 少 16,384 字面量符号 + 32,768 属性符号 |
| Types | 431 | 431 | 快路仍直返注解类型 |
| CLR managed bytes | 53.70 MB | **46.55 MB** | −7.15 MB |
| CLR allocated bytes | 77.55 MB | **66.11 MB** | −11.44 MB |
| Alloc parse / bind / check | 38.99 / 15.99 / 6.59 MB | **34.86 / 9.40 / 5.64 MB** | 解析、绑定、检查三相位都下降 |
| peak RSS（rss 协议） | 111.7 MiB | **101.3 MiB** | −9.3% |

## 3. 优化轮次（改动、收益与原因）

| 轮次 | 改动 | 收益与原因 |
|---|---|---|
| **A** | 检查器同步化与延迟项消除：① `ExpressionContexts.GetAsync` 对“已注解变量的初始化表达式”直接返回注解类型（跳过 `GetSlowAsync`/`DeclarationAsync` 两层）；② `ConstAsync` 增加非 async 快路 `TryConstNonGeneric`/`ConstAssertionChain`，无 const 类型参数可能时不进入异步状态机；③ `ObjectLiterals.TrySimpleContextualLiteral` 同步化、只读 `links.Values` 已缓存目标属性类型；④ 快路命中且目标结构可证明无 `@deprecated` 成员（`Checker.ContextualDeprecationsImpossible`）时不调用 `DeferExpression`，省去 16k 次 HashSet/列表插入、文件末尾 16k 次 `CheckDeferredSourceAsync` 与 `ContextualDeprecationsAsync`；⑤ `ObjectLiterals.CheckCoreAsync` 把 `symbols.Declaration(node)` 从快路前移到回退路径，快路对象字面量不再查询绑定；⑥ `FlowReachability.ReachableAsync` 对仅由 Assignment/Condition/ArrayMutation 组成的线性 flow 链同步走到终点并保留 lastFlow 缓存（首版漏掉链中缓存检查曾使 16k 有状态流变成 O(n²) 0.8 s，修复为每次访问缓存命中）。 | check 47~49 → 35 ms；`managed` 与检查分配继续下降；`varAsync` 中 `ConstAsync`/`ApparentAsync` 包装与延迟集合往返消失。原因：巨大夹具 16k 个对象字面量在 r116 里除快路外还要在文件末尾重新进入 16k 次延迟检查，已无必要。 |
| **B** | 解析器同步包装与字面量直解：① `ParseStatementCore`、`ModifiersCore`（对 `const enum` 做原始字节预判避免每声明 `NextIs` 扫下一个 token）、`DeclarationWithExportCore` 同步完成包装；② `TypeCore` 增加 `TryParseSimpleTypeLiteral`，`ExpressionCore` 增加 `TryParseSimpleObjectLiteral`，在一个同步循环里构建 `PropertySignatureDeclaration`/`PropertyAssignment`/`NodeList`，按原解析路径一致的 Pos/End/Flags/父指针与 `MultiLine` 处理，失败 `RestoreState` 回退通用路径；③ 为两种直解加 `LooksLikeSimpleTypeLiteral`/`LooksLikeSimpleObjectLiteral` 原始字节预检，避免 medium/declarations 中大量非简单字面量先建节点再回退的投机分配（这也是 r116 遗留的 +0.5~0.6% 分配回归来源）。 | parse 42~44 → 39 ms（直解本体约 33~35 ms，预检增加约 4~5 ms）；parse 分配 38.99 → 34.86 MB；medium/declarations 分配从 r116 的 +0.56%/+0.60% 变为 **−0.36%/−0.36%**（同向改善）。原因：16k 类型字面量 + 16k 对象字面量不再走 `ListCore/DelimitedCore` 的 delegate/async 帧。 |
| **C** | Binder 延迟合成对象字面量符号与绑定微优化：① `Binder.CanSkipSimpleObjectLiteral` 识别“父变量声明带简单关键字类型字面量注解、成员全为 `Identifier: 字面量`、无修饰符/无 JS 错误”的对象字面量；`Binder.Visit` 对其整棵子树直接返回，不创建对象字面量符号、属性符号、符号表，也不遍历属性/字面量 token；② `CheckerSymbols.Declaration` 在真正需要符号时（快路未命中的回退/诊断/API）调用 `SynthesizeSimpleObjectLiteral` 按 binder 原语义（同名属性合并声明、`Parent/ValueDeclaration/DeclarationList`、`MemberTable`）一次性合成并写回节点绑定；③ 其余 `PropertyAssignment` 走 `FastObjectProperty` 快速插入符号表，对象字面量符号直接创建；④ Binder token 访问对非特殊 token 早期返回，属性名标识符跳过无用的 Flow/CheckIdentifier 写入；⑤ `SyntaxNode.BindingId`/`BoundSourceFile.Id` 从 `long` 改为 `int`，缩小每个 AST 节点的基类布局（约 −0.4 MB managed）。 | bind 26 → 16 ms（−38%）；`Symbols` 84,999 → 35,847；`Alloc bind` 15.99 → 9.40 MB；`managed` 53.70 → 46.55 MB；峰值 RSS 111.7 → 101.3 MiB。原因：巨大夹具 16,384 个对象字面量此前各建 1 个字面量符号 + 2 个属性符号 + 1 个 `SymbolTable.Entry[2]`，而 r116 快路检查根本不读这些符号。 |

**未进入产品的探针**：本轮未向源码加入环境变量探针；阶段拆分依据 `--extendedDiagnostics` 与独立 `rss` 协议；`StackSampler` 保持 r116 恢复后的基线。

## 4. 确定性分配曲线（CLR allocated bytes，`--checkers 1`，3 次交替中位）

| 夹具 | r93 基线 | r116-final | r117-final | 对 r116 | 对 r93 |
|---|---:|---:|---:|---:|---:|
| medium | 69,820,880 | 28,958,008 | 28,854,512 | −0.36% | −58.67% |
| huge-file | 339,276,120 | 99,021,944 | 88,126,648 | **−11.00%** | **−74.03%** |
| declarations | 56,343,288 | 26,371,840 | 26,276,976 | −0.36% | −53.36% |

数据：`built/perf-r117/alloc-r117.json`，曲线：`built/perf-r117/curve-alloc-r117.json`。三夹具同向下降；巨大夹具的下降来自 bind 相位 −6.6 MB 与 parse/check 相位继续下降。

## 5. 官方配对结果

### 5.1 r117-final 对 r116-final（15 对，Server GC，控制组 p95 36.17%，0 污染）

| 指标 | 数值 |
|---|---:|
| 21 项 geomean（after/before） | **0.9903** |
| 分组：启动 / medium / tiny / PR / 其它 | 1.0034 / 0.9885 / 1.0028 / 0.9944 / 0.9476 |
| huge-file | **0.8944 [0.877, 0.906]**（246.16 → 220.17 ms） |
| medium | 0.9454 [0.871, 1.027]（112.76 → 106.61 ms，CI 噪声大） |
| declarations | 0.9823 [0.940, 1.005]（97.19 → 95.48 ms） |
| RSS 配对几何（after/before） | 0.9938；huge 111.7 → 101.3 MiB |
| 确定性分配（强证据） | huge −11.00%；medium/declarations −0.36%/−0.36% |

### 5.2 r117-final 对 tsrs PGO（15 对，控制组 p95 31.11%，0 污染）

| 指标 | 数值 |
|---|---:|
| 21 项 geomean（本仓 ÷ tsrs） | **1.2099**（r116 为 1.2156） |
| 分组：启动 / medium / tiny / PR / 其它 | 1.2233 / 1.2380 / 1.0378 / 1.2857 / 1.1521 |
| huge-file | **1.0023 [0.975, 1.022]**（222.32 vs 221.81 ms；r116 为 1.0990） |
| medium / declarations | 1.1936 / 1.2108 |
| medium-checkers-1 / tiny-files-noemit | 1.3807 / 0.9541 |
| RSS 几何（本仓 ÷ tsrs） | **1.6930×**；huge 101.3 vs 87.6 MiB = 1.157×（r116 为 1.362×），medium 49.1 vs 28.4 = 1.729×，decl 47.0 vs 26.4 = 1.780× |

两批控制组 p95 均 >10%，不满足 G0 的安静窗口门槛；但同批巨大夹具的 CI 与确定性分配/RSS/符号数/逐字节门禁方向一致，可作为强证据。`huge-file` 的绝对耗时已进入与 tsrs 同档的区间，后续应优先处理整体 geomean 中的 medium/PR 族与 RSS。

## 6. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r117-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r117-final-all --binary built/r117-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r117-final-inc --binary built/r117-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r117/alloc-r117.mjs
node built/perf-r117/pkg.mjs r117-final built/r117-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r116/manifest-r116-final.json \
  --manifest built/perf-r117/manifest-r117-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r117/AB-final-vs-r116-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r117-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r117/AB-final-vs-tsrs-pgo
node built/perf-r117/charts.mjs
```

## 7. 限制与下一步

- huge 剩余：check ~35 vs tsrs 31 ms（差约 4 ms）；parse+bind ~55 ms（parse 39 含约 4~5 ms 原始字节预检、bind 16）vs tsrs 29；下一步可把字面量直解的原始字节预检与解析合并为一次词法验证，或对 `CheckSourceElementAsync` 的变量声明链做无 async 帧的专用批处理。
- RSS 整体 1.693×：`huge-file` 已降至 1.157×，剩余主要是 `medium`（1.729×）与 `declarations`（1.780×）的 AST/符号/类型图与 AOT 运行时基线；对象字面量符号延迟合成证明了“按需合成”的收益，下一步可评估非注解/非字面量符号的按需化与 AST 节点/列表布局。
- medium/PR 族时间：medium 对照 r116 0.9454 但 CI 噪声大，PR 组 0.9944 基本中性；下一轮应优先处理 medium 的 emit 写文件系统地板之外的 check/parse 结构，以及 PR 族启动开销。
- `--emit-foundations-safety` 深递归抖动本轮未复现；`--npm-process-safety` 仍为环境基线；G0 需要在安静窗口复测。

## 8. 图表

- [index.html](charts/r117/index.html)
- [optimization-curve.svg](charts/r117/optimization-curve.svg)
- [alloc-vs-r93.svg](charts/r117/alloc-vs-r93.svg)
- [ratio-vs-tsrs.svg](charts/r117/ratio-vs-tsrs.svg)
- [duration-vs-tsrs.svg](charts/r117/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r117/geomean-history.svg)
- [vs-r116.svg](charts/r117/vs-r116.svg)
- [rss-vs-tsrs.svg](charts/r117/rss-vs-tsrs.svg)
