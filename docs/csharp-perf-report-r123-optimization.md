# r123 优化报告：Symbol 80 B 紧凑化与 CheckFlags 懒覆盖（2026-12-19）

## 1. 结论

r123 对比了两个候选方向后选择 `Symbol` 紧凑化：`Symbol` 从 96 B 降到 80 B（−16.7%），并把低频访问的 `CheckFlags` 改为弱表覆盖、成员/导出表改为懒分配。

- **方向选择**：用 scratch 探针对 medium/declarations/huge 量化：
  - 文本压缩候选（Identifier/Literal 的 `Utf8String`）每节点预计省 8 B，但源文本依赖 `Pos/End` 或新增 `SourceText` 引用；代码中存在直接修改节点 `Pos/End` 的路径（如 `Checker.SignatureSyntax` 将后代设为 -1），源切片会改变 `Text`，风险较高。
  - `Symbol` 候选：medium 实际约 19,843 个符号，其中 `members` 非空 3,357、`exports` 非空 65；`ValueDeclaration` 非空 14,523 且 14,492 等于首个声明；把 `members`/`exports` 移到 extras、`id` 缩为 int 后对象自然从 96 B 降到 80 B，且保持 `ValueDeclaration` 直接字段。选定该方向。
- **实现**：
  - `Symbol.idAndFlags` 单 int：低 31 位保存 `Id`，最高位表示 `CheckFlags` 是否存在于 `ConditionalWeakTable<Symbol, CheckFlagsBox>` 覆盖表中；`Id`、`GetHashCode` 与 `CheckFlags` 访问保持正确掩码。
  - `CheckFlags` 默认返回 `None` 且不查弱表；仅非零时才写入覆盖项。
  - `members`/`exports` 两个引用合并为懒分配 `SymbolTables` 对象（3,357 个符号触发，避免为约 1.65 万个符号分配）。
  - 第一版曾把 `ValueDeclaration` 也改为计算/弱表方案，但在 medium 基准出现约 +1% 的耗时噪声；改为保留 `ValueDeclaration` 直接字段、让步频更低的 `CheckFlags` 走弱表后，各相位耗时回到持平或改善。
- **确定性分配**（`--checkers 1 --extendedDiagnostics`，3 次交替中位）：medium **−1.05%**、huge **−0.71%**、declarations **−1.22%**；对 r93 为 **−61.29% / −76.87% / −56.59%**。
- **确定性保留内存/相位**：`CLR managed` medium **−2.13%**、huge **−1.47%**、declarations **−2.13%**；Parse/Bind/Check/Emit 基本持平，总耗时 medium 96→89 ms、huge 180→180 ms、declarations 80→78 ms。
- **官方配对 vs r122-final**（15 对，控制组 p95 44.55%，耗时仅方向）：21 项 geomean **1.0043**；RSS 配对几何 **0.9985×**（huge 92.51→92.05 MiB、medium 47.60→47.51 MiB、declarations 45.56→45.48 MiB）。
- **官方配对 vs tsrs PGO**：本轮三次配对控制组 p95 分别为 44.13%、24.93%、27.82%，均未达到 G0；第一批 21 项 geomean **1.2081**、huge **0.9071 [0.892,0.940]**、medium 1.1989、declarations 1.1890、RSS 1.6596×；第二批 geomean **1.2071**、huge **0.9143**、medium 1.1962、declarations 1.2132、RSS 1.6657×。
- **门禁**：Release 0 警告 0 错误；15 夹具 `BYTECHECK-OK (r93-base-all-rebuild == r123-c-all)`；增量 `INCREMENTAL-OK (r93-base-inc-rebuild == r123-c-inc)`；safety **96/96 pass**；架构 169 edges/305 types。
- **最终二进制**：`built/r123-final/tsgo-cs.exe` sha256 `cb7f312ac209858595666519e0878f2d25ae965d507c853c68fc66f52fe4b7e3`，29,893,120 B。

## 2. 改动与归因

### A. Symbol 布局：96 B → 80 B

- `Binding/Symbol.cs`：
  - `private readonly long id` 改为 `private int idAndFlags`：`Interlocked.Increment(ref nextId) & 0x7FFFFFFF`，`Id` 返回正 int 值，`GetHashCode` 使用相同低位；最高位复用为 `CheckFlagsOverride`。
  - `CheckFlags` 属性：高位未置位时返回 `CheckFlags.None`；置位时从 `CheckFlagOverrides` 弱表读取。setter 仅在非零时写弱表/开位，清零时移除。
  - `private SymbolTable? members, exports` 合并为 `private SymbolTables? tables`，`SymbolTables` 仅在首次访问 `MemberTable`/`ExportTable` 时分配；`Members`/`Exports` 读取使用 `tables?.Members`/`tables?.Exports`。
  - `ValueDeclaration` 保持直接自动属性，`Declarations`/`DeclarationList` 保持原语义。
- 归因：每符号省 16 B；medium 20k 符号约 320 KB 对象缩减，减去 3,357 个 `SymbolTables`（约 107 KB）后净约 210 KB；huge 35.8k 符号几乎无 extras，净约 570 KB；`CLR managed` 分别下降 2.13%/1.47%/2.13%。
- 修正：第一版把 `ValueDeclaration` 计算化并在 `DeclarationList` setter 中维护覆盖，medium 耗时出现噪声回退；最终改为 `CheckFlags` 懒覆盖（只有 92 处访问点，且非零较少），`ValueDeclaration` 保持低延迟字段读取。

### B. 未采用

- Identifier/Literal 源文本切片压缩：会依赖 `Pos/End`，而编译器多处会移动或设为 -1，语义风险高于预估的 8 B/节点收益；留待后续引入独立不可变 source slice（offset/length 与源引用分离）方案。
- `NodeList` inline 扩展：2 元素版本已在 r119 证明 medium 回退，未重试。
- `BindingFlags` CWT 无覆盖快路径尚未实现，当前 r122 已验证无回归。

## 3. 数据

### 3.1 确定性分配曲线（`built/perf-r123/alloc-r123.json`，3 次交替中位）

| 夹具 | r93 基线 | r122-final | r123-final | 对 r122 | 对 r93 |
| --- | ---: | ---: | ---: | ---: | ---: |
| medium | 69,820,880 B | 27,312,280 B | **27,024,720 B** | **−1.05%** | **−61.29%** |
| huge-file | 339,276,120 B | 79,020,400 B | **78,461,720 B** | **−0.71%** | **−76.87%** |
| declarations | 56,343,288 B | 24,759,816 B | **24,457,888 B** | **−1.22%** | **−56.59%** |

### 3.2 确定性相位与保留内存（5 轮交替中位）

| 夹具 | 指标 | r122-final | r123-final | 变化 |
| --- | --- | ---: | ---: | ---: |
| medium | Parse / Bind / Check / Emit | 10 / 5 / 35 / 15 ms | 10 / 5 / 34 / 15 ms | 0 / 0 / −1 / 0 ms |
| medium | Total | 96 ms | 89 ms | −7 ms |
| medium | CLR managed | 13,112,776 B | 12,833,744 B | −2.13% |
| huge-file | Parse / Bind / Check / Emit | 31 / 10 / 29 / 64 ms | 31 / 10 / 29 / 63 ms | 0 / 0 / 0 / −1 ms |
| huge-file | Total | 180 ms | 180 ms | 0 |
| huge-file | CLR managed | 38,228,552 B | 37,667,736 B | −1.47% |
| declarations | Parse / Bind / Check / Emit | 10 / 5 / 35 / 9 ms | 10 / 5 / 35 / 9 ms | 0 |
| declarations | Total | 80 ms | 78 ms | −2 ms |
| declarations | CLR managed | 13,142,872 B | 12,863,312 B | −2.13% |

### 3.3 官方配对：r123-final vs r122-final（15 对，控制组 p95 44.55%，耗时仅方向）

- 21 项 geomean **1.0043**；huge **0.9921 [0.963,1.068]**（184.43 vs 185.89 ms）；medium 1.0058 [0.993,1.021]；declarations 1.0070 [0.973,1.028]。
- RSS 配对几何 **0.9985**；huge 92.51→92.05 MiB（−0.46），medium 47.60→47.51 MiB（−0.09），declarations 45.56→45.48 MiB（−0.08）。
- 控制组噪声大，耗时只作方向；确定性分配与 managed/RSS 改善一致。

### 3.4 官方配对：r123-final vs tsrs PGO（15 对，三批均未达 G0）

| 批次 | 控制组 p95 | geomean | huge | medium | declarations | RSS 几何 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| AB-final | 44.13% | 1.2081 | 0.9071 [0.892,0.940] | 1.1989 | 1.1890 | 1.6596× |
| AB-final2 | 24.93% | 1.2071 | 0.9143 | 1.1962 | 1.2132 | 1.6657× |

- 第一批详值：huge 185.61 vs 204.61 ms；RSS huge 1.053×、medium 1.673×、declarations 1.716×。
- 第二批：declarations 93.17 vs 76.80 ms，RSS 1.714×；medium RSS 1.674×。
- 第三批控制组 p95 27.82%，亦未达 G0。本轮机器噪声偏高，未取得 ≤10% 的安静批；r122 安静批 5.78% 仍是最近 G0 记录。

## 4. 复现

```sh
cd /c/ai/projects/typescript-csharp/csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r123-final
cd /c/ai/projects/typescript-csharp
node csharp/tools/perf-verify.mjs --label r123-c-all --binary built/r123-final --compare r93-base-all-rebuild --all
node csharp/tools/perf-verify-incremental.mjs --label r123-c-inc --binary built/r123-final --compare r93-base-inc-rebuild
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node built/perf-r123/pkg.mjs r123-final built/r123-final
node built/perf-r123/alloc-r123.mjs
node csharp/tools/performance-cli-local.mjs --baseline-manifest built/perf-r122/manifest-r122-final.json \
  --manifest built/perf-r123/manifest-r123-final.json --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r123/AB-final-vs-r122-final
node csharp/tools/performance-cli-local.mjs --manifest built/perf-r107/manifest-tsrs-pgo.json \
  --go-executable built/r123-final/tsgo-cs.exe --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory built/perf-r123/AB-final-vs-tsrs-pgo
node built/perf-r123/charts.mjs
```

## 5. 限制与下一步

- medium/declarations RSS 约 1.673×/1.716×（r122 为 1.681×/1.722×），改善幅度仍有限；Symbol 已到 80 B，下一步候选为 `CheckerLinks`/RefMap 紧凑化、`Symbol` 的 `Parent`/`ExportSymbol` 进一步布局、以及 Identifier/Literal 独立不可变 source slice 方案。
- 本轮两次 tsrs 配对噪声较高，未获得安静窗口 G0；需继续在稳定环境复测。
