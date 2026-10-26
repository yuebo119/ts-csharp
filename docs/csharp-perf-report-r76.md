# r76：单元素数组的闭括号判定与省略元素数组

日期 2026-10-26。范围：单元素数组的闭括号行、省略元素数组 `[,\n]`。承接 r75 §4 的新登记项。

## 1 结论

- **数组单行路径的准入条件补上闭括号判定**：本仓数组发射器在多元素且有源码换行时才走多行路径，其余走单行 `List`；但单行 `List` 的闭括号判定受 `options.PreserveSourceNewlines` 短路（本仓 CLI 该选项为假），于是**单元素数组的闭括号从不看源码行**。参考实现的数组列表格式自带 `LFPreserveLines`（`LFArrayLiteralExpressionElements`，且不含 `LFMultiLine`），闭括号判定始终生效。
- **VS Code 差异 11 → 4（固定 7、新增 0）**。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r76-b == r76-c），新增回归样本 `comment-shapes/f18-array-close-single-element.ts`（4 形态）；变异探针（修复前 AOT）仅 f11…f18 与已知 noembed 路径形态 DIFF。
- **safety** 95/96 ⊆ 基线，构建 0 警告 0 错误。

## 2 根因与修法

参考实现（Go `printer.go:604`）的闭括号判定的兜底分支只看 `format&LFMultiLine`，而数组的格式是 `LFPreserveLines | LFCommaDelimited | … | LFSquareBrackets`（**不含 `LFMultiLine`**），`LFPreferNewLine` 仅在 `node.MultiLine` 时追加。因此：

- `[{\n}];`（`]` 与末元素同行）→ 判定 0，不断行；
- `[{\n}\n];`（`]` 独立成行）→ 判定 1，断行；
- 末元素为合成节点（如 CJS 变换后的 `exports.five`）→ 落到兜底，因格式无 `LFMultiLine` 而返回 0（不断行）。

本仓两处偏差：单行 `List` 路径的判定被 `options.PreserveSourceNewlines` 短路；多行路径把 `ClosingLines` 的兜底参数写死为 `true`（等价于声称格式含 `LFMultiLine`）。

修法（`Emission/SyntaxPrinter.Nodes.cs`）：

```csharp
// 单行路径只在闭括号与末元素同行时使用
if (!array.MultiLine && !preserveLines && ClosingLines(array, array.Elements?.LastOrDefault(), array.Elements?.End ?? -1) == 0)
{ … early single-line list … }
// 多行路径的闭括号判定同样使用格式的真实兜底（false），MultiLine 由外层 || 承担
NewLine: array.MultiLine || ClosingLines(array, array.Elements?.LastOrDefault(), array.Elements?.End ?? -1) > 0
```

省略元素数组 `[,\n]` 随同修复：其 `]` 独立成行 → 判定 1 → 走多行路径并断行，与 Go 一致。

## 3 验证

| 形态 | Go | 本仓（修复后） |
| --- | --- | --- |
| `[{\n    p\n}\n];`（`[` 与元素同行、`]` 独立成行） | 断行 | 同 |
| `[{\n    p\n}];`（`]` 与 `}` 同行） | 不断行 | 同 |
| `[\n    {\n        p\n    }\n];`（多行） | 断行 | 同 |
| `[,\n];`（省略元素） | `[,\n];` | 同 |
| 15 元素跨 3 行、末元素带 `]`（close2 的 `t()`） | 折成一行 | 同 |

| 项 | 结果 |
| --- | --- |
| 夹具 | `probe/comment-cases/close1-4`、`empty1-2`、`arr4-6`、`paren1-4`、`switch1`、`enumdot`、`numdot` 共 16 个夹具全部与 Go 逐字节全等 |
| 门禁 | `r76-b == r76-c`；变异探针仅 f11…f18 DIFF |
| VS Code（10,818 文件） | 11 → 4（固定 7、新增 0） |
| safety | 95/96 ⊆ 基线 |

## 4 残留（4 项）

| 文件 | 首差分 | 说明 |
| --- | --- | --- |
| `suggestWidget.js:123`、`simpleSuggestWidget.js:122` | Go `this.persistedSize = persistedSize;`，本仓 `}` | 函数体结尾行分割 |
| `extHostDiagnostics.js:302` | Go 有 `// no limits because…`，本仓没有 | 少一行注释 |
| `agentHostCopilotCliSettingsContribution.test.js:60` | 首个差异行不同语句 | 待单独归因 |

诊断多报 39 条（三族已归因）仍是独立线。