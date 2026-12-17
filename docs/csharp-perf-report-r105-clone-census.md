# r105：MemberwiseClone 克隆 census 与 TypeEraser 按需克隆削减

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r105 ｜ 主题: p2-clone-census
> 基线：r104-final；产物：`built/r105-final`。

## 1. 结论

1. **克隆 census（临时探针，已从产品源码撤除）**：
   - 官方 medium 夹具（67 文件）：`ShallowClone` 总计 **15,488** 次；前几位：`PropertySignature` 4,608、`VariableStatement` 3,072、`VariableDeclaration` 3,072、`VariableDeclarationList` 3,072、`InterfaceDeclaration` 1,536、`SourceFile` 128（67×2 文件变换）。
   - 官方 huge-file 夹具（4 文件）：总计 **147,458** 次；`PropertySignature` 32,768、`VariableStatement` 32,768、`VariableDeclaration` 32,768、`VariableDeclarationList` 32,768、`TypeLiteral` 16,384、`SourceFile` 2。
   - 合成调用密集夹具（2,000 个函数、每函数 4 次调用 + 类参数属性；1 个源文件 + 63 个库文件，42,797 符号）：改前总计 **44,047** 次，其中 `Parameter` 8,005、`CallExpression` 8,002、`VariableDeclaration` 8,002、`FunctionDeclaration` 6,005、`VariableStatement` 4,002、`VariableDeclarationList` 4,002、`Block` 2,003、`ReturnStatement` 2,002、`BinaryExpression` 2,000。官方夹具不含调用表达式与无类型局部变量的路径，低估了 TypeEraser 的无条件克隆。
2. **削减**（`TypeEraser`）：
   - 对 `ExpressionWithTypeArguments`、`PropertyDeclaration`、构造器/方法/访问器、`VariableDeclaration`、类/函数声明与表达式、`ParameterDeclaration`、`CallExpression`/`NewExpression`/`TaggedTemplateExpression`、JSX 开闭元素、Import/Export 名称列表：只有在确有字段要擦除，或子节点需要访问时才克隆；否则直接 `VisitEachChildAsync(node)`（子节点不变时生成代码返回原节点）。
   - `ParameterDeclaration` 的修饰符 `List` 仅在有修饰符时建立，并按精确容量收集保留修饰符/访问后的装饰器。
   - 合成夹具克隆次数：44,047 → **14,034（−30,013，−68.13%）**；剩余主要为 `Parameter` 8,005 与 `FunctionDeclaration` 6,004（类型擦除/声明转换本身必须改写的节点）。输出与 r104/r100 逐字节一致。
   - 合成夹具 AOT 确定性分配（3 次中位）：97,210,448 → **91,999,528 B（−5,210,920 B，−5.360%）**。
3. **官方夹具确定性分配**（3 次交替中位，r101-final 对 r105-final）：
   - medium：47,227,856 → **46,924,688 B（−303,168 B，−0.642%）**；对 r101 报告存储值 47,202,776 单次差 −278,088 B（−0.589%）。
   - huge-file：253,181,248 → **251,858,392 B（−1,322,856 B，−0.522%）**。
   - 相对 r93 回退基线（medium 69,761,424 / huge 339,260,648）：累计 **−32.74% / −25.76%**。Types/Symbols/Instantiations 全等。
   - 说明：官方 medium/huge 夹具没有无类型参数的调用表达式与无类型局部变量，TypeEraser 守卫在官方夹具命中很少，官方分配差主要来自 r102 声明转换精确数组化；合成夹具证明 TypeEraser 削减对真实调用密集代码有效。
4. 峰值 RSS（harness 5 对，r104→r105）：medium 66.98→66.96 MiB（−0.023%）、huge 254.09→254.07（−0.006%）、declarations 61.75→61.73（−0.032%）、medium-checkers-1 64.05→64.11（+0.085%）、version 12.44→12.40（−0.314%）。控制组 p95 18.86%、中位比 1.0486，耗时不可宣告。
5. 门禁：Release 0/0；10 夹具 `BYTECHECK-OK (r93-base-fixed == r105-final)`；safety 95/96 + content-mappers exit 0；架构 169 边/305 类型；增量门禁 `INCREMENTAL-OK (r93-base-inc == r105-inc)`；自定义注释/CJS/调用密集三夹具 r100 对 r105 全部逐字节无差异（exit 0）。

## 2. 变更明细

| 项 | 文件 | 说明 |
| --- | --- | --- |
| 按需克隆 | `Emission/TypeEraser.cs` | 11 组节点分支在无字段可擦除时直接 `VisitEachChildAsync`，避免预克隆与重复克隆 |
| 参数修饰符 | `Emission/TypeEraser.cs` | `ParameterDeclaration` 无修饰符且无问号/类型时直走子访问；有修饰符时避免空 `List` 分配 |
| 签名判定 | `Emission/TypeEraser.cs` | 新增 `HasSignatureTypes` 判定 `TypeParameters`/`Type`/`FullSignature` |
| Import/Export | `Emission/TypeEraser.cs` | `ImportDeclaration`/`ImportClause`/`NamedImports`/`NamedExports` 子节点未变时返回原节点 |

## 3. 验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r105-final` AOT） | `BYTECHECK-OK (r93-base-fixed == r105-final)` |
| 增量门禁 | `INCREMENTAL-OK (r93-base-inc == r105-inc)`（4 轮 128 产物 + buildinfo 12695 B） |
| safety 96 flags | 95/96 pass（`--npm-process-safety` ⊆ 基线），content-mappers exit 0 |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配（官方 3 次中位） | medium 47,227,856→46,924,688 B（−0.642%）；huge 253,181,248→251,858,392 B（−0.522%） |
| 克隆 census（探针） | medium 15,488；huge 147,458；合成调用密集 44,047 → 14,034（−68.13%） |
| 合成夹具 AOT 分配 3 次中位 | 97,210,448 → 91,999,528 B（−5.360%），产物 diff 无差异 |
| 自定义三夹具（r100 对 r105） | 变量注释/CJS/调用密集 exit 0，`VC-DIFF-NONE`/`CJS-DIFF-NONE`/`CH-DIFF-NONE` |
| RSS 5 对 | 见 §1 第 4 条；控制组 p95 18.86% |

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r105-final
cd ..
node csharp/tools/perf-verify.mjs --label r105-final --binary built/r105-final --compare r93-base-fixed
node csharp/tools/perf-verify-incremental.mjs --label r105-inc --binary built/r105-final --compare r93-base-inc
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r104-final.json \
  --manifest built/perf-r95/manifest-r105-final.json \
  --samples 5 --server-gc --filter '^(version|medium|medium-checkers-1|declarations|huge-file)$' \
  --directory built/perf-r95/AB-r105-vs-r104
```

## 4. 剩余

- P2：AOT managed-bytes 双峰（85.03 / 105.35 MB）已用二次强制 GC 探针排除未回收垃圾/终结器积压，剩余为 NativeAOT 根保留路径待定位；随后若要求全面超越 tsrs，仍需 G0 安静窗口与 21 负载重测。
- P3：C2 print/write 流水线、C5/N5/N4/C8 目标夹具、表示层单子图原型、构建形态——均需夹具或用户裁决。
- P0：25 夹具历史脚本/夹具集缺失；G0 控制组 p95 13.36%～43.66%（>10%）；21 负载对 tsrs PGO geomean 未重测（r93 锚点 1.4189）。增量门禁已补跑通过。
