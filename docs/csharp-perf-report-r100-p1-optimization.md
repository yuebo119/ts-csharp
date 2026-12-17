# r100：P1 低风险优化清单实施报告

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r100 ｜ 主题: P1-list
> 基线：r99-final2（工作树 r98/r99 改动未提交，r97 基线提交 `c995514`）；最终产物：`built/r100-final`。
> 全流程 8 阶段/49 细块见 `docs/csharp-perf-report-r97-tsrs-gap-analysis.md`；r98、r99 见对应 `docs/csharp-perf-report-r98-optimization.md`、`r99`。

## 1. 结论

1. **按 P1 清单逐项实施**（全部低风险、行为等价门禁覆盖）：
   - `Segments.cs` 的 header/range/footer 三处 `List<Part>` 改池化 `PartBlock`；新增 `AddPrologues(PartBlock, NodeList?)`。
   - 声明转换剩余 List/LINQ：`DeclarationTransformer.SourceAsync` 引用指令过滤改两遍精确数组与不分配闭包；`EnumAsync`/`ModuleAsync`/`ClassMembersAsync`/`ClassAsync`/`VariableAsync`、`JavaScript.RequireImport`/`CommonJsExportAsync`/`StripDeclare`/`ThisPropertiesAsync`、`Expandos` 的类型链与 LINQ 改手写循环；移除每节点/每文件多余的可枚举迭代器。
   - 解析器剩余 List：`ParseFileCore` JSON expressions、`ModifiersCore`、`SourceMetadata.CollectModuleReferences` 的 imports/augmentations、`Parser.Reparse.DocumentationSignature` 参数列表迁到 `NodeBuilder`；`ParseFileCore` 增加按源码字节长度估算 statements 初始容量的实验（`Math.Clamp(source.Text.Length / 64, 8, 32768)`，`NodeBuilder.RentNodeBuilder(int)`）。
   - 打印器剩余 u8 隐式复制：`PrinterOptions.NewLine`、`PrintAndPositionNode` 默认换行、`NewLines` 空格、`MetaProperty`、`ImportClause` phase 修饰符、`ImportAttributes` 改 `Utf8Literals` 静态量，去掉每次实例化/调用的隐式 `Utf8String.Copy`；`Utf8Literals` 新增 `AssertSpace`/`WithSpace`/`NewDot`/`ImportDot`/`DeferPrefix`。
   - `ExpressionContexts.TypeParameterQueryPossible` 从类/接口模式链改为 `SyntaxKind` switch；`ObjectLiterals.GrammarCoreAsync` 的 spread/computed/shorthand/属性种类/postfix/字面量/计算属性类型判断改 Kind 快速判定。
2. **确定性分配继续下降**（同口径 AOT，`--checkers 1 --diagnostics`，Types/Symbols/Instantiations 全等）：

| 夹具 | r99-final2 | r100-final | 变化 | 对 r93 回退基线 |
| --- | ---: | ---: | ---: | ---: |
| medium | 47,361,712 B | **47,306,448 B** | **−0.12%** | **−32.19%**（69,761,424 B） |
| huge-file | 258,568,672 B | **254,366,280 B** | **−1.63%** | **−25.02%**（339,260,648 B） |

   - medium 分项：Parse 24,568,344→24,062,688 B（−2.06%，容量预估实验生效）、Transform 13,074,320→12,953,056（−0.93%）、Print 15,416,584→15,400,408（−0.10%）、Emit 18,056,544→18,035,352（−0.12%）、Check 基本持平。
   - huge-file 分项：Print 72,236,216→63,815,760 B（**−11.66%**，`Segments` 分段打印改 `PartBlock` 直接命中）、Transform 130,347,936→124,145,072（−4.76%）、Emit 118,782,360→114,611,664（−3.51%）、Check 基本持平。
3. **峰值 RSS**（官方 harness 5 对，`--server-gc`）：medium 67.13→66.99 MiB（−0.21%）、huge-file 259.44→256.11（−1.28%）、medium-checkers-1 64.25→64.02（−0.37%）、declarations 61.95→61.80（−0.24%）、version 12.16→12.16（持平）。
4. **耗时本轮仍不可宣告**：控制组 p95 22.39%、同二进制 medianRatio 0.9465；版中位比为 version 0.976 [0.941,1.142]、medium 1.019 [0.939,1.188]、declarations 1.019 [1.007,1.055]、huge 0.967 [0.964,1.026]、ck1 0.993 [0.930,1.011]。declarations 的 CI 排除 1.0，但控制组 p95 22.39% 属高噪声窗口，标为待安静窗口复测确认，不当作回退或收益结论。
5. **门禁**：Release 0 警告 0 错误；AOT 10 夹具 `BYTECHECK-OK (r93-base-fixed == r100-final)`；safety **96/96 pass**（本轮连 `--npm-process-safety` 也通过），content-mappers exit 0（`SUITE-OK`）；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
6. **仍未全面超越 tsrs**：21 负载对 tsrs PGO 的 geomean 仍未在安静窗口重测（r93 锚点 1.4189）；25 夹具 bytecheck 与 G0 控制组门槛仍未解决；r98/r99/r100 的源码改动尚未提交 git。

## 2. P1 清单完成情况

| P1 项 | 状态 | 落点与证据 |
| --- | --- | --- |
| `Segments.cs` PartBlock | 完成 | `SyntaxPrinter.Segments.cs` 三处 List<Part> 改 `RentPartBlock`，`RunParts` 接受 `PartBlock`；`Helpers.cs` 增加 `AddPrologues(PartBlock, NodeList?)`。huge-file Print 分配 −11.66% |
| DeclarationTransformer 剩余 List/LINQ | 大部分完成 | `DeclarationTransformer.cs` 引用指令过滤/注释扫描；`Declarations.cs` Enum/Module/ClassMembers/Class/Variable；`JavaScript.cs` RequireImport/CommonJsExportAsync/StripDeclare/ThisPropertiesAsync；`Expandos.cs` expando 成员与修饰符循环。仍保留的 List/LINQ：`ClassMembersAsync` 的 `properties/result` List、`VariableAsync` 的 `results` List 与首段 `DescendantsAndSelf().Any`、`ReplaceLateAsync` 的 `results` List、`Types.cs` 与 `JavaScript.cs` 少数局部 List/Select（见 §4） |
| 解析器剩余 List 迁 NodeBuilder | 大部分完成 | `Parser.cs` JSON expressions 与 `ModifiersCore`；`Parser.SourceMetadata.cs` imports/augmentations；`Parser.Reparse.cs` `DocumentationSignature` parameters。尚未迁：`Reparse` 的 template parameters 与 JSDoc type literal properties、`Parser.SourceMetadata` 内少量 List（ambient）、`Parser` 的 `reparsedStatements` 池仍为 List（其能重解析语义保留） |
| 打印器剩余 u8 字面量 | 完成主要项 | `PrinterOptions.NewLine`、`SyntaxPrinter.Positions` 默认换行、`NewLines` 空格、`Nodes` MetaProperty/ImportClause/ImportAttributes 已静态化；`SyntaxPrinter.Display.cs` 的调试/语言服务显示路径仍有 8 个 u8 赋值未改（非 CLI 热路径） |
| ExpressionContexts/ObjectLiterals CastHelpers | 完成 | `TypeParameterQueryPossible` 改 13 个 IFunctionSignature Kind + 4 个类/别名 Kind + 11 个直接放行 Kind 的 switch；`GrammarCoreAsync` spread/computed/shorthand/属性种类/后缀 token/数值与 BigInt/计算属性名判断改 Kind |
| NodeBuilder.Add 语句列表扩容预估实验 | 完成并保留 | `Parser.Stack.cs` 新增 `RentNodeBuilder(int initialCapacity)`；`ParseFileCore` 按 `source.Text.Length / 64` 截断到 [8, 32768] 预估。medium Parse 分配 −2.06%，huge Parse 基本持平；单测/夹具无回归 |

## 3. 验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r100-final` AOT） | `BYTECHECK-OK (r93-base-fixed == r100-final)` |
| safety 96 flags | **96/96 pass**，content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（AOT `--checkers 1 --diagnostics`） | medium 47,361,712→47,306,448 B（−0.12%，对 r93 −32.19%）；huge 258,568,672→254,366,280 B（−1.63%，对 r93 −25.02%）；Types/Symbols/Instantiations 全等（medium 3273/20038/2，huge 65682/134151/0） |
| harness 5 对（`--server-gc`） | 控制组 p95 22.39%；RSS 见 §1 第 3 条；耗时见 §1 第 4 条，不作收益宣告 |

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r100-final
cd ..
node csharp/tools/perf-verify.mjs --label r100-final --binary built/r100-final --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/probe-run.mjs medium ../built/r100-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node .ai/scratch/probe-run.mjs huge-file ../built/r100-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r99-final2.json \
  --manifest built/perf-r95/manifest-r100-final.json \
  --samples 5 --server-gc --filter '^(version|medium|medium-checkers-1|declarations|huge-file)$' \
  --directory built/perf-r95/AB-r100-vs-r99
```

原始数据：`built/perf-r95/AB-r100-vs-r99/summary.json`；探针输出 `.ai/scratch/r100-ab-*.txt`；门禁 `.ai/scratch/r100-final-safety.log`、`r100-final-publish.log`。

## 4. P1 后剩余清单

### 4.1 仍未做/未完成（按证据）

| 项 | 现状 | 下一步 |
| --- | --- | --- |
| 解析器 `NodeBuilder.Add` 其它列表与剩余 List | `ParseFileCore` 容量预估已把 medium Parse 分配降到 −2.06%；`Reparse` template params/properties 等仍为 List | 按需迁移，先看新 trace 热点 |
| 声明转换剩余 List/LINQ | `ClassMembersAsync` properties/result List、`VariableAsync` results List 与 `.Any` 迭代器、`ReplaceLateAsync` results List、`Types.cs`/`JavaScript.cs` 局部 List/Select | 下一批可继续数组化；`VariablesAsync.CopyNodeList` 是否可省去仍属 P2 风险项（涉及 NodeList 位置/注释语义） |
| 打印器 u8 字面量剩余 | `SyntaxPrinter.Display.cs` 的 8 个角色字符串（仅显示/LS 路径） | 低优先，静态化即可 |
| `Segments` 分段候选 | `Segments.cs` 已改 PartBlock，huge Print 分配 −11.66%；但 `CanSegment` 分段数量/候选路径未单独优化 | 后续检查分段阈值与长文件行为，需要逐字节覆盖 |
| `ExpressionContexts`/`ObjectLiterals` 其他 CastHelpers | 本轮去掉了 TypeParameterQueryPossible 与 GrammarCore 主模式链；`ConstAsync`/`MutableAsync` 以及 `ObjectLiterals` 其它方法仍有局部 `CastHelpers` 采样 | P2 继续按采样逐项做 Kind/flag 快路径 |
| `CLR managed bytes` 口径 | huge-file AOT 仍报约 105 MB，而 RSS 下降；CoreCLR 与 AOT 口径不一致 | P2 口径核查，暂不作门禁依据 |

### 4.2 P2/P3 保留

- **P2**：`NeedsParentheses`/`InExtendsForChild`/`TypePrecedence` 快路径（r99a 合计约 1.5% 自占比）；`RefMap`/`IdentityKeys`/`SymbolTable` 小表与哈希（SymbolTable 扩容 0.81% 链）；`MemberwiseClone` 克隆次数削减（约 4.5% 自占比）；`VariablesAsync` 的 `CopyNodeList` 安全省去评估；`CLR managed bytes` 口径核查。
- **P3**：C2 跨文件 print/write 流水线与 C5/N5/N4/C8 目标夹具；表示层单子图原型与 NativeAOT 构建形态需用户裁决；P0 门禁仍需恢复 25 夹具、安静窗口重测 21 负载对照 tsrs PGO、补跑端到端增量门禁。
- 本轮未重开任何已关闭家族（GC 旋钮、TypeStore/表示层重写、缓存族、调度/work stealing、PGO/BOLT/mimalloc、打印器旧 Part[] 等）。
