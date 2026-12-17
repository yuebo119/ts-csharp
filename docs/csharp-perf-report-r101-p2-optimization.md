# r101：P2 快速路径、小表增长与 P1 遗留清理报告

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r101 ｜ 主题: P2-fast-paths
> 基线：r100-final（工作树 r98/r99/r100 改动未提交，r97 基线提交 `c995514`）；最终产物：`built/r101-final`。
> 全流程拆解见 `docs/csharp-perf-report-r97-tsrs-gap-analysis.md`；r98/r99/r100 见对应报告。

## 1. 结论

1. **P2 第一批完成**：
   - `SyntaxPrinter.Parentheses.cs` 重写：`SkipPartial`、`Leftmost`、`ExpressionPrecedence`、`NeedsParentheses`、`TypePrecedence`、`TypeNeedsParentheses`、`InExtendsForChild` 全部改为 `SyntaxKind` 分派，去掉按类模式顺序匹配的 `CastHelpers`；保留 `IInitializedNode` 的接口兜底与所有条件守卫，不改变括号判定。
   - `SymbolTable` 小表首次增长从 1/2/4/8 改为 4/8，减少小表构造时的 `Array.Resize` 次数。
   - `DeclarationTransformer.VariablesAsync` 移除 `CopyNodeList` 调用，直接使用源 `NodeList`；10 夹具逐字节与 safety 通过。
   - P1 遗留：`Parser.Reparse` 的 `DocumentationTypeParameters` 与 `CloneDocumentationType` 的 properties 改 `NodeBuilder`；`SyntaxPrinter.Display.cs` 8 个角色字符串改静态字段并去 `OfType`；`DeclarationTransformer.Types.ParametersAsync` 改精确数组。
2. **确定性分配**（AOT 同口径 `--checkers 1 --diagnostics`，Types/Symbols/Instantiations 全等）：

| 夹具 | r100-final | r101-final | 变化 | 对 r93 回退基线 |
| --- | ---: | ---: | ---: | ---: |
| medium | 47,306,448 B | **47,202,776 B** | **−0.22%** | **−32.34%**（69,761,424 B） |
| huge-file | 254,366,280 B | **253,163,184 B** | **−0.47%** | **−25.38%**（339,260,648 B） |

   本轮阶段分配计数器出现较大重叠波动（例如 huge Print/Transform 归属变化与总量变化方向相反），按口径只用进程总量与 RSS，不引用单阶段差值。
3. **峰值 RSS**（官方 harness 5 对，`--server-gc`）：medium 67.32→67.23 MiB（−0.13%）、huge-file 256.43→255.30（−0.44%）、declarations 62.14→62.07（−0.11%）、medium-checkers-1 64.37→64.29（−0.12%）、version 12.45→12.42（−0.28%）。
4. **耗时不可宣告**：控制组 p95 25.47%、同二进制 medianRatio 1.0484；版中位比 version 0.921 [0.767,1.030]、medium 1.018 [0.937,1.034]、declarations 1.007 [0.916,1.080]、huge 0.977 [0.943,1.068]、ck1 0.885 [0.867,1.850]，均受噪声主导，不作为收益。
5. **门禁**：Release 0 警告 0 错误；AOT 10 夹具 `BYTECHECK-OK (r93-base-fixed == r101-final)`；safety 95/96（唯一失败 `--npm-process-safety` 属文档基线，r100 曾 96/96，本轮回到已知偶发项），content-mappers exit 0（`SUITE-OK`）；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。
6. **CLR managed bytes 口径核查结论**：同一 r100/r101 托管构建在 `DOTNET_gcServer=1` 与 `DOTNET_gcServer=0` 下 huge-file 均报约 84.95 MB（84,966,768 / 84,952,808 B），而 AOT 报 105.3 MB（105,348,928 B），说明差异不是 Server GC/工作站 GC 选择；是 NativeAOT 与 CoreCLR 运行时在 `GC.GetTotalMemory(forceFullCollection:true)` 口径或存活根保留上的差异。RSS 实际下降，故继续以 RSS + 进程分配 + 计数为门禁证据，AOT managed-bytes 差异保留为未解口径。
7. **仍未全面超越 tsrs**：21 负载对 tsrs PGO 的 geomean 仍未在安静窗口重测（r93 锚点 1.4189）；25 夹具与 G0 仍阻塞；r98/r99/r100/r101 改动尚未提交 git。

## 2. 本轮变更明细

| 项 | 文件 | 说明 |
| --- | --- | --- |
| 括号判定 Kind 化 | `SyntaxPrinter.Parentheses.cs` | `NeedsParentheses` 的外层 `switch (parent)` 改为 `switch (parent.Kind)`，为每个父节点 Kind 做一次强转；`CallExpression`/`NewExpression` 同时处理 expression 与 arguments 两分支；`ExpressionPrecedence`/`Leftmost`/`SkipPartial`/`TypePrecedence`/`TypeNeedsParentheses`/`InExtendsForChild` 全部 Kind switch；保留 `IInitializedNode` 默认分支与所有原始条件判断 |
| 小表增长 | `Binding/SymbolTable.cs` | 小表首次 `Array.Resize` 容量由 `max(count*2,1)` 改为 `max(count*2,4)`，避免 0→1→2→4 的多轮分配/复制 |
| VariablesAsync 去复制 | `DeclarationTransformer.Declarations.cs` | 直接 `VisitListAsync(sourceDeclarations)`，保留 CJS 拆分路径不变；`CopyNodeList` 调用移除（私有旧方法暂留未删） |
| Reparse 剩余列表 | `Parser.Reparse.cs` | `DocumentationTypeParameters` 与 `CloneDocumentationType` properties 改 `NodeBuilder`；模板/属性枚举由 `OfType` 改为索引循环；保持位置与克隆语义 |
| Display 角色常量 | `SyntaxPrinter.Display.cs` | 8 个角色字符串改 `static readonly Utf8String`；`OfType<IdentifierNode>` 改遍历判断；仅影响显示打印路径 |
| 参数列表精确数组 | `DeclarationTransformer.Types.cs` | `ParametersAsync` 由 `List` + `ToArray` 改预分配 `SyntaxNode[parameters.Count]` 一次直填 |

## 3. 验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r101-final` AOT） | `BYTECHECK-OK (r93-base-fixed == r101-final)` |
| safety 96 flags | 95/96 pass（唯一 `--npm-process-safety` ⊆ 基线），content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（AOT `--checkers 1 --diagnostics`） | medium 47,306,448→47,202,776 B（−0.22%，对 r93 −32.34%）；huge 254,366,280→253,163,184 B（−0.47%，对 r93 −25.38%）；Types/Symbols/Instantiations 全等（medium 3273/20038/2，huge 65682/134151/0） |
| harness 5 对（`--server-gc`） | 控制组 p95 25.47%；RSS 见 §1 第 3 条；耗时不宣告 |

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r101-final
cd ..
node csharp/tools/perf-verify.mjs --label r101-final --binary built/r101-final --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/probe-run.mjs medium ../built/r101-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node .ai/scratch/probe-run.mjs huge-file ../built/r101-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r100-final.json \
  --manifest built/perf-r95/manifest-r101-final.json \
  --samples 5 --server-gc --filter '^(version|medium|medium-checkers-1|declarations|huge-file)$' \
  --directory built/perf-r95/AB-r101-vs-r100
```

## 4. 剩余事项（更新）

### P1 遗留（仍未做）
- `DeclarationTransformer.Declarations.cs`：`ClassMembersAsync` 的 `properties/result` List 与 `result.ToArray`；`VariableAsync` 的 `results` List 与首段 `DescendantsAndSelf().Any`；`ReplaceLateAsync` 的 `results` List；`VariablesAsync` CommonJS 分支与 `visitedImports.ToArray()`。
- `DeclarationTransformer.Types.cs` 的 `retained`/`parameters` 局部 List；`DeclarationTransformer.JavaScript.cs` 的 `specifiers/stripped` 局部 List（本轮只把 LINQ 改循环）。
- `Parser.Reparse` 其余 `parameters`（`DocumentationSignature` 已迁移）；`Parser.SourceMetadata` 的 `ambient` List（值类型不适用 NodeBuilder）。
- `Parser.Stack` 的 `reparsedStatements` 池保留 List（跨 await/重解析语义）；`Parser.Reparse` 的 `reparsedClones`。

### P2（本轮完成/部分完成）
- 已完成：`NeedsParentheses`/`InExtendsForChild`/`TypePrecedence`/`ExpressionPrecedence`/`Leftmost` Kind 化；`SymbolTable` 小表初始 4；`VariablesAsync.CopyNodeList` 去掉并经 10 夹具/safety 验证；`CLR managed bytes` 口径已定位到 NativeAOT 与 CoreCLR 差异（非 GC 模式）。
- 未做：`RefMap`/`IdentityKeys` 的哈希/扩容（例如 `IdentityKeys.Hash` 类型判定与 `SymbolTable` 字典化后剩余）尚无新采样证据；`MemberwiseClone` 克隆次数削减仍需先做克隆计数 census；`VariablesAsync` 仍需在恢复 25 夹具后复核注释/位置边界。

### P3/P0（不变）
- P3：C2 跨文件 print/write 流水线与 C5/N5/N4/C8 目标夹具；表示层单子图原型与 NativeAOT 构建形态需用户裁决。
- P0：25 夹具 bytecheck 历史脚本/夹具集缺失；G0 控制组 p95 22%～25% 未过；21 负载对 tsrs PGO geomean 未重测（r93 锚点 1.4189）；端到端增量门禁本轮仅靠 10 夹具/safety 覆盖，未单独跑 `perf-verify-incremental`（本轮未触碰增量源码但触碰声明转换/打印路径，恢复后建议补跑）。
