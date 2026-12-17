# r103：声明转换 P1 尾项列表与迭代遍历清理

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r103 ｜ 主题: p1-tail-lists
> 基线：r102-final；产物：`built/r103-final`。

## 1. 结论

1. 补齐 P1 尾项：
   - `VariableAsync`：去掉 `DescendantsAndSelf().Any` 与 `List` 结果；用 `ArrayPool<SyntaxNode>` 显式栈做两遍前序遍历（同时判初始化器与统计候选数），第二次遍历按可见性填精确数组。
   - `EnumAsync`：`node.Members` 上界一次数组，按 `StripInternal`/枚举值取值填充并截断。
   - `ImportAsync`：`NamedImports` 可见元素一次上界数组，不再 `List` + `ToArray`。
   - `Types.AccessorParametersAsync`：按 `this` 与 setter 参数一次精确数组。
   - `JavaScript.CommonJsExportAsync`：`SyntaxListNode` 子节点一次精确数组 `StripDeclare`。
   - `JavaScript.ThisPropertiesAsync`：`ArrayPool<SyntaxNode>` 显式栈替代成员 `DescendantsAndSelf`，属性结果按需扩容后截断，去掉 `List`/LINQ。
   - `DeclarationTransformer.SourceAsync`：CommonJS assignment/exports 用 `PartCount`/`CopyParts` 精确合并，删除 `Parts()` 迭代器；`Expandos` 替换数组精确构造并去掉 `Parts` 遍历；`References` 用上界数组；删除未用 `CopyNodeList`。
2. 确定性分配（AOT `--checkers 1 --diagnostics`，3 次重复中位，同轮交替）：
   - medium：r102 中位 46,946,456 → r103 中位 **46,949,000 B**（+2,544 B，+0.005%，属约 ±1 万字节运行噪声）。
   - huge-file：r102 中位 251,850,952 → r103 中位 **251,836,808 B**（−14,144 B，−0.006%）。
   - 说明：这些 P1 尾项在官方 medium/huge 夹具中命中率低，未产生可分辨总分配变化；单次读数会随并行相位波动 1～2 万字节，因此采用 3 次中位。Types/Symbols/Instantiations 全等。
3. 峰值 RSS（harness 5 对，r102→r103）：medium 66.92→66.89 MiB（−0.041%）、huge 254.07→254.01（−0.023%）、declarations 61.78→61.74（−0.063%）、medium-checkers-1 64.09→64.04（−0.079%）、version 12.46→12.43（−0.251%）。控制组 p95 43.66%、中位比 0.9136，耗时不可宣告。
4. 门禁：Release 0/0；10 夹具 `BYTECHECK-OK (r93-base-fixed == r103-final)`；safety 95/96 + content-mappers exit 0；架构 169 边/305 类型；自定义变量注释夹具（含解构初始化器与注释）与 CommonJS 夹具在补 `rootDir` 后 exit 0，r100 对 r103 声明产物逐字节无差异。

## 2. 变更明细

| 项 | 文件 | 说明 |
| --- | --- | --- |
| 变量声明解构 | `Emission/DeclarationTransformer.Declarations.cs` | 显式栈遍历两遍；无初始化器时仍走原克隆路径；有初始化器时按可见绑定元素精确数组输出 |
| 枚举成员 | `Emission/DeclarationTransformer.Declarations.cs` | 上界数组 + 计数截断 |
| 命名导入 | `Emission/DeclarationTransformer.Declarations.cs` | 可见元素上界数组，克隆后 `Elements = new(elements)` |
| 访问器参数 | `Emission/DeclarationTransformer.Types.cs` | 一次精确数组，顺序保持 this → value |
| CJS 导出/展开 | `Emission/DeclarationTransformer.JavaScript.cs`、`.Expandos.cs`、`DeclarationTransformer.cs` | 去掉 `List`、`Parts` 迭代器；删除 `CopyNodeList`；`References` 上界数组 |

## 3. 验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r103-final` AOT） | `BYTECHECK-OK (r93-base-fixed == r103-final)` |
| safety 96 flags | 95/96 pass（`--npm-process-safety` ⊆ 基线），content-mappers exit 0 |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配 3 次中位 | medium 46,946,456→46,949,000 B；huge 251,850,952→251,836,808 B |
| 自定义注释/CJS 夹具 | `VC-DIFF-NONE`、`CJS-DIFF-NONE`（r100 对 r103，exit 0） |
| RSS 5 对 | 见 §1 第 3 条；控制组 p95 43.66% |

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r103-final
cd ..
node csharp/tools/perf-verify.mjs --label r103-final --binary built/r103-final --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node .ai/scratch/probe-run.mjs medium ../built/r103-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node .ai/scratch/probe-run.mjs huge-file ../built/r103-final/tsgo-cs.exe --project . --pretty false --checkers 1 --diagnostics
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r102-final.json \
  --manifest built/perf-r95/manifest-r103-final.json \
  --samples 5 --server-gc --filter '^(version|medium|medium-checkers-1|declarations|huge-file)$' \
  --directory built/perf-r95/AB-r103-vs-r102
```

## 4. 剩余

- P2：RefMap/IdentityKeys 哈希与扩容（r104）；MemberwiseClone 克隆 census 与削减（r105）；AOT managed-bytes 口径（r104 观察到双峰读数）。
- P3/P0 不变；25 夹具、安静窗口与 21 负载重测仍阻塞。
