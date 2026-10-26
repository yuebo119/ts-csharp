# r75：空括号列表的成对注释查询

日期 2026-10-26。范围：空对象/数组/参数表内的注释。承接 r74 §4 的残留首类（空字面量相关 4 项）。

## 1 结论

- **空括号列表补齐第二条查询**：参考实现对空列表同时发 trailing（列表起始处）与 leading（列表末端）两条注释查询；本仓只有前者，因此**在 `{` / `[` 内单独成行**的注释被静默丢弃。
- **VS Code 差异 16 → 11（固定 5、新增 0）**：`scmHistoryViewPane.js`（空对象内被注释掉的配置项）、`extensionsRegistry.js`、`notebookDiffService.test.js`、`chatEditingModifiedNotebookEntry.test.js`、`extHostApiCommands.js`。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r75-b == r75-c），新增回归样本 `comment-shapes/f17-empty-list-comments.ts`（8 形态：对象/数组的整行与同行注释、空字面量、空数组调用实参、空对象调用实参）；变异探针（修复前 AOT）仅 f11…f17 与已知 noembed 路径形态 DIFF。
- **safety** 96/96，构建 0 警告 0 错误。

## 2 机制与修法

参考实现 `emitListRange` 的空列表分支（Go `printer.go:4765/4793`）：

```go
if format&LFBracketsMask != 0 {
    p.writePunctuation(getOpeningBracket(format))
    if isEmpty && !isNil { p.emitTrailingComments(children.Pos(), commentSeparatorBefore) }
}
// … 空列表写换行/空格 …
if format&LFBracketsMask != 0 {
    if isEmpty && !isNil { p.emitLeadingComments(children.End(), false) }
    p.writePunctuation(getClosingBracket(format))
}
```

本仓 `BuildList` 只有第一条（`CommentPosition: empty.Pos, TrailingComment: true`）。同行注释由 trailing 查询覆盖（r66 的 A3 依赖它），**整行注释只有 leading 查询能找到**（本仓 leading 扫描遇换行后才开始收集），因此 `{\n // c \n}` 里的注释被丢。

修法（`Emission/SyntaxPrinter.cs`）：在闭括号前补第二条，位置取空列表末端：

```csharp
else if (bracketList && nodes is NodeList { Count: 0 } emptyEnd && emptyEnd.End > 0)
    parts.Add(new(CommentPosition: emptyEnd.End));
```

两条查询在本仓扫描语义下不重叠（trailing 遇换行即停、leading 只在换行后收集），因此不会双发。

## 3 验证

| 形态 | Go | 本仓（修复后） |
| --- | --- | --- |
| `{\n // own line\n}` / `[\n // own line\n]` | 保留注释（顶格输出） | 同 |
| `{ /* same line */ }` / `[ /* same line */ ]` | 保留 | 同 |
| `{}` / `[]`（无注释） | `{}` / `[]` | 同 |
| `g({\n // own line\n})`（调用实参） | 保留 | 同 |
| `h([\n])`（空数组实参） | `h([])` | 同 |

| 项 | 结果 |
| --- | --- |
| 夹具 | `probe/comment-cases/empty1`、`empty2` 与既有 12 个夹具全部与 Go 逐字节全等 |
| 门禁 | `r75-b == r75-c`；变异探针仅 f11…f17 DIFF |
| VS Code（10,818 文件） | 16 → 11（固定 5、新增 0） |
| safety | 96/96 |

## 4 残留（11 项）

新发现的同族对照：**省略元素数组** `[,\n]` 本仓塌成 `[,]`（`probe/comment-cases/empty1` 的 `arrWithHoles`），Go 保留换行——属本仓省略元素节点的定位/闭括号判定，与 r69 同族但另有触发条件，需单独归因。

其余按形态：反向闭括号（`}];` / `},]`）与函数体结尾行分割，以及少一行注释、若干列位置差异。诊断多报 39 条（三族已归因）仍是独立线。