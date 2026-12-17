# r102：声明转换剩余拷贝的精确数组化

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r102 ｜ 主题: p1-declaration-arrays
> 基线：r101-final（工作树 r98/r99/r100/r101 改动未提交）；产物：`built/r102-final`。

## 1. 结论

1. `DeclarationTransformer` 五处剩余动态列表改为两遍精确数组：`ReplaceLateAsync` 替换节点展开、`ClassMembersAsync` 参数属性与成员汇总、`VariablesAsync` CommonJS 拆分、`RequireImport` 解构 import 说明符、`Types.HeritageClause` 可见基类保留。
2. 确定性分配（AOT `--checkers 1 --diagnostics`，同口径单次）：
   - medium：47,202,776 → **46,947,640 B（−255,136 B，−0.541%）**。
   - huge-file：253,163,184 → **251,853,832 B（−1,309,352 B，−0.517%）**。
   - Types/Symbols/Instantiations 全等（medium 3273/20038/2，huge 65682/134151/0）。
3. 峰值 RSS（harness 5 对，`--server-gc`，r101→r102）：medium 67.21→66.91 MiB（−0.448%）、huge 255.39→254.10（−0.505%）、declarations 62.05→61.74（−0.497%）、medium-checkers-1 64.33→64.08（−0.395%）、version 12.46→12.46（−0.031%）。
4. 耗时不可宣告：控制组 p95 13.36%、同二进制中位比 1.0126，各负载实际耗时中位比在 0.937～1.059 之间波动。
5. 门禁：Release 0 警告 0 错误；10 夹具 `BYTECHECK-OK (r93-base-fixed == r102-final)`；safety 95/96（唯一 `--npm-process-safety` ⊆ 基线）+ content-mappers exit 0；架构 `ARCHITECTURE-OK (169 edges, 305 hand-written public types)`。

## 2. 变更明细

| 项 | 文件 | 说明 |
| --- | --- | --- |
| 晚替换展开 | `Emission/DeclarationTransformer.cs` | `ReplaceLateAsync` 先统计 `PartCount`（`SyntaxListNode` 取子节点数）再填 `SyntaxNode[outputCount]`；保留 `needsScopeMarker`/`hasModuleIndicator` 更新；空结果返回空 `NodeList` |
| 类成员汇总 | `Emission/DeclarationTransformer.Declarations.cs` | `ClassMembersAsync` 参数属性两遍精确数组；最终按私有名/索引/属性/JS this 属性/成员五段一次精确数组填充，不再用 `List` + `ToArray` |
| 变量 CommonJS 拆分 | `Emission/DeclarationTransformer.Declarations.cs` | 先统计 import/ordinary，再填精确数组；`visitedImports` 以 `AsSpan().ToArray()` 结束（无 LINQ）；非 CJS 仍直传源 `NodeList` |
| require 解构 | `Emission/DeclarationTransformer.JavaScript.cs` | `RequireImport` 的 `pattern.Elements` 两遍计数后精确 `SyntaxNode[specifierCount]` |
| 继承子句保留 | `Emission/DeclarationTransformer.Types.cs` | `HeritageClauseNode` 的可见类型列表改两遍精确数组；`heritage.Types` 为 null 时先返回 null |

## 3. 验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r102-final` AOT） | `BYTECHECK-OK (r93-base-fixed == r102-final)` |
| safety 96 flags | 95/96 pass（`--npm-process-safety` ⊆ 基线），content-mappers exit 0 → `SUITE-OK` |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（AOT `--checkers 1 --diagnostics`） | 见 §1 第 2 条 |
| RSS 5 对（`--server-gc`） | 见 §1 第 3 条；控制组 p95 13.36%，耗时不宣告 |
| 自定义注释/CJS 夹具（r100 对 r102） | 声明产物逐字节无差异（首版缺 `rootDir` 带 TS5011 仍无差异，r103 补 `rootDir` 后复测 exit 0） |

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r102-final
cd ..
node csharp/tools/perf-verify.mjs --label r102-final --binary built/r102-final --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/probe-run.mjs medium ../built/r102-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node .ai/scratch/probe-run.mjs huge-file ../built/r102-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r101-final.json \
  --manifest built/perf-r95/manifest-r102-final.json \
  --samples 5 --server-gc --filter '^(version|medium|medium-checkers-1|declarations|huge-file)$' \
  --directory built/perf-r95/AB-r102-vs-r101
```

## 4. 剩余

- P1 尾项在 r103 继续：`VariableAsync` 结果列表与首段 `DescendantsAndSelf().Any`、`Types.AccessorParametersAsync`、`JavaScript.CommonJsExportAsync`/`ThisPropertiesAsync`、`EnumAsync`/`ImportAsync`/`Expandos`/`References` 的局部列表。
- P2/P3/P0 未变：RefMap/IdentityKeys、MemberwiseClone census、AOT managed-bytes、25 夹具缺失、G0 控制组噪声、21 负载 geomean 未重测。
