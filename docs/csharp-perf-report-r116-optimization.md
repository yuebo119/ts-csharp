# r116 优化报告：对象字面量检查快路、解析/绑定同步化与 RSS 紧凑化（2026-12-19）

## 1. 结论

r116 针对 r115 遗留的两个最大缺口推进：巨大夹具 **check 相位（~97 ms → ~47 ms）** 与 **parse+bind（~75 ms → ~68 ms）**，并通过消除 16,384 个 fresh object literal 类型及其瞬态属性符号把 **存活 managed 堆 64.8 MB → 53.7 MB**、**巨大夹具峰值 RSS 123.3 → 111.7 MiB（−9.4%）**。

- **确定性分配**（`--checkers 1`，3 次交替中位）：巨大 **−10.93%**（111.16 → 99.01 MB，对 r93 **−70.82%**）；medium +0.56%、declarations +0.60%（解析快路回退分支的少量投机节点分配，见 §5）。
- **官方配对 r116-final 对 r115-final**：21 项 geomean **0.9922**；`huge-file` **0.8780 [0.855, 0.888]**（278.85 → 244.84 ms，−12.2%）；控制组 p95 48.92%（噪声大，耗时仅方向），0 污染；RSS 几何 0.9954（巨大 123.3 → 111.7 MiB）。
- **官方配对 r116-final 对 tsrs PGO**：21 项 geomean **1.2156**（r115 为 1.2280）；分组 启动 1.2246 / medium 1.2401 / tiny 1.0425 / PR 1.2813 / 其它 1.2050；`huge-file` **1.0990 [1.081, 1.114]**（224.11 vs 246.30 ms）；`medium` 1.2123、`declarations` 1.1975、`medium-checkers-1` 1.3943、`tiny-files-noemit` 0.9656；RSS 几何 **1.7083×**（巨大 111.7 vs 82.0 MiB = 1.362×）。本批控制组 p95 53.83%（噪声大，耗时仅方向；G0 ≤10% 本批未达标，确定性分配/RSS/逐字节门禁为强证据）。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r116-final2-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r116-final2-inc)`；safety **95/96 pass**（唯一失败 `--npm-process-safety` 属文档基线）+ content-mappers exit 0 + `SUITE-OK`；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。最终二进制 `built/r116-final/tsgo-cs.exe` sha256 `5f3c06e59b5df55b48205393fd4a3cf71e8670fa6d6db78f9bfe04b264240ca2`，29,837,824 B。

## 2. 先定位：r115 遗留耗时的真实结构

用临时 AOT 探针（`TSHARP_CHECK_TRACE`，测量后已删除）和 `--extendedDiagnostics` 得到巨大夹具的相位拆分：

| 口径 | r115-g | r116-final | 说明 |
|---|---:|---:|---|
| Parse time (summed) | 48~49 ms | 41~43 ms | 约 −13%；scanner + parser + AST 分配 |
| Bind time (summed) | 27 ms | 26 ms | 85k 符号创建/表插入为主，`Children` 同步化收益有限 |
| Check time (summed) | 97 ms | 47~49 ms | **−51%**；对象字面量检查与变量类型解析快路 |
| CLR allocated bytes | 89.10 MB | 77.55 MB | `Alloc check` 18.13 → 6.59 MB（−63.7%） |
| CLR managed bytes | 64.81 MB | 53.70 MB | 少 11.1 MB 存活堆 |
| Types | 33,197 | 431 | 16,384 fresh object literal 类型与 16k fresh 类型被消除 |
| peak RSS（huge，rss 协议） | 123.5 MiB | 112.0 MiB | **−9.3%**（同条件独立测量） |

检查相位内部（临时探针归因，单位 ms/16,384 次）：

- r115-g：`varAsync` 48.0，其中对象字面量 `objTotal` 30.0（属性循环 16.0、`MutableAsync` 8.5、`TypeCreate` 4.3、`Relation` 2.0）、`varAnn` 4.5、`varValue` 5.5、`varExpr` 11.7。
- r116：对象字面量 `objTotal` **6.8~7.3**（直接走快路，无 grammar/瞬态符号/新类型/关系会话）；`varAsync` 23~25；`varAnn` 0（简单关键字类型字面量不再重复走 `CheckedFunctionTypeAsync`）。
- 解析侧栈采样显示三个重复扫描点：`IsMappedType` 对每个 `{` 预看首成员、`ListCore(typeMembers)` 对每个成员 `ScanTypeMemberStart` 预看后再重扫、`TypeCore`/`TypeMemberCore`/`ObjectPropertyCore`/`ExpressionCore` 的多层 async 帧。

## 3. 优化轮次（改动、收益与原因）

| 轮次 | 改动 | 确定性分配结果 | 时间/内存结果与原因 |
|---|---|---|---|
| **A** | 检查器简单对象字面量快路：`ObjectLiterals.CheckCoreAsync` 先取 contextual 类型，若目标是已解析的普通 `ObjectType`（非 union/intersection/reference/mapped、无 call/construct/index），成员顺序与目标属性表完全一致、全部为 `Identifier: 原语字面量` 且值类型等于目标属性原语单例、非 const/非解构/非 JS/非 trace，则直接返回目标类型，跳过 grammar 重复检测、`TransientPropertySymbol` 书、`SymbolTable`、fresh object literal 类型创建和关系检查；`CheckLiteralAssignableAsync` 对 `source == target` 且非 fresh 直接返回 `true`；目标属性类型优先从 `links.Values` 已缓存字段读取。 | huge 存活堆 −11.1 MB、`Alloc check` −11.5 MB | huge check 97 → ~47 ms（**−51%**）；Types 33,197 → 431；峰值 RSS 123.5 → 112.0 MiB。原因：巨大夹具 16,384 个 `const v: {count:number;text:string} = {count:N,text:'…'}` 每个字面量少建 1 个对象类型、2 个瞬态属性符号、1 个符号表及 1 次关系缓存写入。 |
| **B** | 检查器同步完成快路（消除无实际 await 的 async 状态机/包装）：`FunctionDeclarations.VariableAsync` 对简单关键字类型字面量注解跳过重复 `CheckedFunctionTypeAsync`（实际类型由 `values.GetAsync` 解析）；`Checker.Function.CheckedFunctionTypeAsync`、`VariableTypes.GetAsync`（变量简单字面量注解）、`Checker.Member.VariableAsync`、`SymbolTypes.GetAsync`（变量简单字面量注解首次解析）、`TypeWidening.GetAsync`（无需宽化直接返回）、`WideningDiagnostics.ReportAsync`（无宽化直接 CompletedTask）、`CachedExpressionAsync`、`FlowTypes.StableAsync`、`CheckVariableListAsync`、`ExpressionTypes.WorkerAsync` 对象字面量直派、`CheckSourceElementAsync` 仅对可执行节点调用 `CheckUnreachableAsync`、栈守卫 await 改用条件 yield。 | 与 A 一起计入 | `varAnn` 4.5 → 0、`varExpr` 包装层与 `varValue` 降低约 2~3 ms；medium/decl 保持中性（官方配对 medium 0.9658、decl 1.0018）。原因：这些路径在巨大夹具上 16k~49k 次调用全部同步完成，async 方法的状态机/包装层是纯开销。 |
| **C** | 解析器同步快路与原始字节预看：`TypeCore` 抽出 `TryKeywordTypeCore` 同步关键字快路（不启动异步、不进行失败投机）；`AnnotationCore`/`InitializerCore`/`VariableDeclarationsCore`/`VariableDeclarationCore`/`BindingNameCore` 同步完成包装；`ExpressionCore` 对原语字面量快路（仅在 `minimum > 1` 时把逗号视为分隔符，保留 `(0,1)` 逗号运算）；`TypeMemberCore` 对 `Identifier: keywordType` 简单属性签名直建；`ObjectPropertyCore` 对 `Identifier: literal` 属性直建；`IsMappedType` 与 `ListCore(typeMembers)` 用 `NextSignificantByte()` 跳过明确不是映射类型/成员的情况。 | medium +0.56%、decl +0.60% | parse 48~49 → 41~43 ms（**−13%**）；huge 全量 in-main 配对（r115-g→r116-a）0.8466（全流程含 emit，−15.3%）。原因：去掉每个类型关键字/成员/属性/字面量的多层 async 帧及重复 token 扫描。medium/decl 分配小幅上升来自 `ObjectPropertyCore`/`ExpressionCore` 快路在字面量后不是分隔符时已创建一个节点然后 `RestoreState` 重扫（见 §5）。 |
| **D** | Binder 同步完成快路：`Binder.Children` 改为非 async 包装，对 `SourceFile`、`VariableDeclaration` 和默认子节点 `EachChild` 同步完成时直接返回，仅控制流特殊节点走 `ChildrenCoreAsync`；`VisitChildren` 对 `ObjectLiteralExpressionNode` 直接执行容器保存/恢复+`Children` 同步路径，避免 `VisitContainer` async 帧。 | 与 A/B 一起 | bind 27 → 26 ms（约 −3%）；收益小于 check，说明 bind 26 ms 主要仍是 85k 个 `Symbol` 的创建、`SymbolTable` 插入与声明列表维护，不在 async 包装层。 |
| **E（RSS 紧凑化试验）** | 不引入新数据结构，先用 A 的“不创建被丢弃的 fresh object literal 类型/瞬态符号”验证存活堆紧凑化收益：16,384 个对象字面量类型、32,768 个 `TransientPropertySymbol` 及其 `ValueSymbolLinks`/声明列表、符号表不再分配；`CheckLiteralAssignable` 不再为每个 fresh 字面量写关系缓存。 | huge 峰值 RSS −9.3%，managed 堆 −11.1 MB | 证明在巨大重复形状负载上“删掉用完即弃的语义对象”比把现有对象压小更划算；tsrs 差距下阶段转向 binder 属性符号与 AST 节点布局（见 §7）。 |

**临时工装（未进产品）**：r116 期间使用 `CheckProbe` 环境变量计数器和 `StackSampler` 顶层采样做归因，所有探针文件/插桩在最终构建前已删除，`StackSampler` 已恢复 r115 基线（`Interval=9973`、全帧统计），Parser/Binder 中的采样调用已移除。

## 4. 确定性分配曲线（CLR allocated bytes，`--checkers 1`，3 次交替中位）

| 夹具 | r93 基线 | r115-final | r116-final | 对 r115 | 对 r93 |
|---|---:|---:|---:|---:|---:|
| medium | 69,820,880 | 28,808,648 | 28,970,856 | +0.56% | −58.51% |
| huge-file | 339,276,120 | 111,156,560 | 99,008,832 | **−10.93%** | **−70.82%** |
| declarations | 56,343,288 | 26,211,560 | 26,368,568 | +0.60% | −53.20% |

数据：`built/perf-r116/alloc-r116.json`，曲线数据 `built/perf-r116/curve-alloc-r116.json`。`huge-file` 的下降与 `Alloc check` 18.13 → 6.59 MB、`Types` 33,197 → 431 一致；medium/decl 的小幅增加在噪声边缘（样本差约 15 万字节，相对于 2,600~2,900 万字节），来自 C 轮解析快路回退时丢弃的投机字面量节点，不影响逐字节产出。

## 5. 官方配对结果

### 5.1 r116-final 对 r115-final（同批 15 对，Server GC，控制组 p95 48.92%，0 污染）

| 指标 | 数值 |
|---|---:|
| 21 项 geomean（after/before） | **0.9922** |
| 分组：启动 / medium / tiny / PR / 其它 | 0.9951 / 1.0001 / 1.0046 / 0.9952 / 0.9349 |
| huge-file | **0.8780 [0.855, 0.888]**（278.85 → 244.84 ms） |
| medium | 0.9658 [0.955, 1.000]（108.22 → 104.51 ms） |
| declarations | 1.0018 [0.964, 1.037] |
| tiny-files / host-paths | 1.0001 / 0.9955 |
| RSS 几何（after/before） | 0.9954；huge 123.3 → 111.7 MiB |

控制组 p95 48.92% 说明该批机器噪声大，除 huge 的方向与 CI 明显离开 1.0 外，其余负载只宜视为中性；确定性分配（强证据）和逐字节门禁补足了结论。

### 5.2 r116-final 对 tsrs PGO（同批 15 对，控制组 p95 53.83%，0 污染）

| 指标 | 数值 |
|---|---:|
| 21 项 geomean（本仓 ÷ tsrs） | **1.2156**（r115 为 1.2280） |
| 分组：启动 / medium / tiny / PR / 其它 | 1.2246 / 1.2401 / 1.0425 / 1.2813 / 1.2050 |
| huge-file | **1.0990 [1.081, 1.114]**（224.11 vs 246.30 ms；r115 为 1.212） |
| medium / declarations | 1.2123 / 1.1975 |
| medium-checkers-1 / tiny-files-noemit | 1.3943 / 0.9656 |
| RSS 几何（本仓 ÷ tsrs） | **1.7083×**；huge 111.7 vs 82.0 MiB = 1.362×（r115 为 1.523×），medium 49.2 vs 28.4 = 1.733×，decl 47.1 vs 26.5 = 1.782× |

控制组 p95 53.83%（>10%），本批不满足 G0；由于同一批内巨大夹具相对 tsrs 的 CI 明显低于 1.15，且确定性分配、存活堆、RSS 与逐字节门禁均为强证据，结论可采信为方向性改善。

## 6. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r116-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r116-final2-all --binary built/r116-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r116-final2-inc --binary built/r116-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r116/alloc-r116.mjs
node built/perf-r116/pkg.mjs r116-final built/r116-final
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r115/manifest-r115-g.json \
  --manifest built/perf-r116/manifest-r116-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r116/AB-final-vs-r115-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r116-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r116/AB-final-vs-tsrs-pgo
node built/perf-r116/charts.mjs
```

## 7. 限制与下一步

- 巨大夹具 check 仍约 47 ms vs tsrs 31 ms：剩余对象字面量快路 ~6.8 ms（`ApparentAsync`/`ConstAsync`/目标属性取值）、`varValue`/`varExpr` 的缓存查询、49k 个 `CheckSourceElementAsync` 帧的进入/退出成本。下一步可让 `TrySimpleContextualLiteral` 完全同步化、`CheckSourceElementAsync` 对变量声明链走无 async 帧的专用路径。
- parse+bind 仍约 68 ms（parse 42 + bind 26）vs tsrs 29 ms：scanner 仍占一部分，AST 节点分配（`SyntaxNode` + `NodeList` 双分配）和 85k 符号创建是主要量级；下一步验证 `NodeList` 小列表内联/无数组化，以及对象字面量属性绑定符号延迟化（需先证明公开符号面与诊断路径可等价）。
- RSS 仍 1.71×（huge 1.36×）：剩余差距主要是 binder 为每个对象字面量属性创建符号与 AST 节点对象布局；在不解锁新的表示层前提下，继续寻找“用完即弃语义对象”的消除点。
- medium/declarations 发射受 128/64 个小文件写入系统地板支配（r115 已实测 ~14-17 ms 并行写）；PR +2% 与启动 +1.8 ms 在本批噪声内未复现；`--emit-foundations-safety` 深递归一次性段错误本轮 safety 全量未复现，仍保留观察项。
- 门禁小注：medium/declarations 确定性分配 +0.5~0.6%（约 15 万字节），源头是解析快路回退分支的投机节点分配；若后续要求三夹具同向，可先加原始字节分隔符预检再进字面量快路。

## 8. 图表

- [index.html](charts/r116/index.html)
- [optimization-curve.svg](charts/r116/optimization-curve.svg)
- [alloc-vs-r93.svg](charts/r116/alloc-vs-r93.svg)
- [ratio-vs-tsrs.svg](charts/r116/ratio-vs-tsrs.svg)
- [duration-vs-tsrs.svg](charts/r116/duration-vs-tsrs.svg)
- [geomean-history.svg](charts/r116/geomean-history.svg)
- [vs-r115.svg](charts/r116/vs-r115.svg)
- [rss-vs-tsrs.svg](charts/r116/rss-vs-tsrs.svg)
