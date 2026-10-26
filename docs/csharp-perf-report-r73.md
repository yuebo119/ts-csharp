# r73：数组闭括号判定的父链归一化

日期 2026-10-26。范围：`ClosingLines` 里“末元素是否属于该父节点”的判定改为沿 original 链比较。承接 r72 之后对残留 49 项的批量归类（最大族：37 项“闭括号该同行却被断行”）。

## 1 结论

- **一处判定修正修掉 32 个文件**：`ClosingLines` 用引用比较 `last.Parent == parent`，而变换会克隆节点，末元素的 `Parent` 常指向克隆前的数组节点；比较失败后走“恒断行”的兜底，于是 `[` 后不换行、`]` 与末元素同行的数组被错误断成 `\n];`。
- **VS Code 差异 49 → 17（固定 32、新增 0）**：差异集合与 r72 严格子集。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r73-b == r73-c），新增回归样本 `comment-shapes/f15-array-close-origin.ts`（展开元素 + 对象元素混合、纯展开、纯对象三形态）；变异探针（修复前 AOT `gate-r66f`）仅 f11…f15 与已知 noembed 路径形态 DIFF。
- **safety** 95/96 ⊆ 基线，构建 0 警告 0 错误。

## 2 根因与修法

r69 引入的数组闭括号判定：

```csharp
NewLine: array.MultiLine || ClosingLines(array, array.Elements?.LastOrDefault(), array.Elements?.End ?? -1, true) > 0
```

`ClosingLines` 的源码分支要求 `last.Parent is null || last.Parent == parent`。探针（`TS_COMMENT_TRACE`，已回退）显示失败样本里两侧 Kind@Pos 完全相同但**引用不同**：

```
#CLREF same=False lastParentHash=15706106 parentHash=65386252 mostOriginalSame=True
```

即末元素的父链指向克隆前的数组节点（`satisfies` 表达式/其它变换会产生克隆），于是判定失败、回退到 `multiLine ? 1 : 0`（传 true）→ 恒断行。修法是在比较前走 original 链，与本文件内兄弟节点的判定（`SeparatingLines` 用 `context.MostOriginal(previous).Parent`）保持一致：

```csharp
if (sourceFile is not null && parent.Pos >= 0 && Positioned(last)
    && (last.Parent is null || ReferenceEquals(context.MostOriginal(last.Parent), context.MostOriginal(parent))))
```

## 3 验证

| 项 | 结果 |
| --- | --- |
| 最小复现 | `probe/comment-cases/arr6`（`return [...a, {…},\n...b] satisfies C[]`）：修复前 `\n    ];`，修复后与 Go 同为 `…];` |
| 夹具 | `arr4/arr5/arr6`、`close1-3`、`paren1-4`、`switch1`、`empty-lists` 全部与 Go 逐字节全等 |
| 门禁 | `r73-b == r73-c`；变异探针仅 f11…f15 DIFF |
| VS Code（10,818 文件） | 49 → **17**（固定 32、新增 0） |
| safety | 95/96 ⊆ 基线 |

## 4 残留（17 项，按形态归类）

| 类 | 数量 | 样本与说明 |
| --- | --- | --- |
| 空字面量的源码换行 | 4 | `notebookDiffService.test.js`、`scmHistoryViewPane.js`、`extensionsRegistry.js`、`chatEditingModifiedNotebookEntry.test.js`：源码是 `[\n]` 或 `{\n}`，Go 保留换行，本仓输出 `[]` / `{}` |
| 反向闭括号 | 5 | `emptyTextEditorHint.js`（`}];` vs `}`）、`terminal.initialHint.contribution.js`、`searchHelpers.test.js`、`copilotAgentSession.js`（`},]` vs `},`）、`terminal.links.contribution.js`：与 r73 相反方向，需逐文件看源码行结构 |
| const enum 内联后的双点 | 1 | `chatToolPicker.js`：本仓输出 `1 /* BucketOrdinal.BuiltIn */..toString()`（多一个 `.`），Go 为 `.toString()`。这是**真实缺陷**（不只是注释），优先处理 |
| 函数体结尾行分割 | 2 | `suggestWidget.js`、`simpleSuggestWidget.js`：`}` 的位置与 Go 差一行 |
| 少一行注释 | 1 | `extHostDiagnostics.js`：Go 有 `// no limits because…`，本仓没有 |
| 其它 | 4 | `viewLinesGpu.js`、`extHostApiCommands.js`、`agentHostCopilotCliSettingsContribution.test.js` 等，首个差异行内容相同但列位置不同 |

下一步优先级：先修双点缺陷（真实语义问题，且与 const enum 内联注释相关），再处理空字面量换行（4 项同源）、最后逐文件看反向闭括号与行分割。
