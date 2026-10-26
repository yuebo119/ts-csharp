# r72：列表括号标点化与列表尾注释查询

日期 2026-10-26。范围：把带括号列表的**闭括号**改成参考实现的标点语义（不跑 token 注释查询），并在列表尾显式补一条 leading 查询。承接 r70 的负结果（该族不能单点修）。

## 1 结论

- **成套改造落地**：`BuildList` 的闭括号文本标记为「标点、不查 token 注释」，同时在闭括号前插入列表尾 leading 查询；两处合起来等价于参考实现的 `writePunctuation(getClosingBracket)` + 尾块 `emitLeadingComments(childrenTextRange.End())`。
- **VS Code 差异 50 → 49**：差异集合与 r69 严格子集，**固定 1（`testUtils.js` 的 `/* Suite */`）、新增 0**。这一次没有出现 r70 的互抵（那次只关查询、没有补尾查询）。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r72-b == r72-c），新增回归样本 `comment-shapes/f14-bracket-punctuation.ts`（5 个形态：`)` 后同行丢弃、`)` 前整行保留、尾逗号后整行丢弃、`if (...)` 与 `new` 的同行注释保留）；变异探针（修复前 AOT `gate-r66f`）仅 f11…f14 与已知 noembed 路径形态 DIFF。
- **safety** 96/96，构建 0 警告 0 错误。

## 2 机制与修法

参考实现里列表的括号是**标点**（`writePunctuation`），不做 token 注释查询；注释由两处承担：

1. 每个元素自己的注释查询；
2. 尾块 `emitLeadingComments(commentsPos)`，`commentsPos` 在有尾逗号时为列表末端、否则为末元素 End。

本仓把列表括号当文本写出（`Code()`），于是 token 扫描会对括号做 leading/trailing 查询——这既是 r65/r66 多个缺陷的来源（错误位置捞注释），又是某些合法注释的唯一出口（r70 实测：`baseCellViewModel.js` 参数表内的整行注释靠 `)` 的 leading 查询发出）。

本轮做法（`Emission/SyntaxPrinter.cs`）：

- `Part` 增加 `NoTokenCommentsFlag`（bit 9），`Code(text, noTokenComments)` 在该位为真时跳过 token 的 leading 与 trailing 查询（文本与 source map 不变）。
- `BuildList`：闭括号文本用该标记；闭括号前插入列表尾 leading 查询——有尾逗号时位于 `list.End`，否则位于 `nodes[^1].End`（与参考实现的 `childrenTextRange.End()` / `previousSibling.End()` 选择一致）。
- 开括号保持原样：块的 `{` trailing 查询是 A3 的 `catch { /* ignore */ }` 唯一出口，`BlockMembers` 的多行块括号也不受影响（它们不经 `BuildList`）。

## 3 验证

| 项 | 结果 |
| --- | --- |
| 夹具 | `paren1`（函数/箭头/方法共 4 形态）、`paren2`（控制流/调用/数组/对象/索引/catch 共 9 形态）、`paren3`（函数类型/new/泛型参数）、`paren4`（参数表整行注释 + 尾逗号对照）、`close1-3`、`switch1`、`arr4/5`、`empty-lists`、`catch-korean` 全部与 Go 逐字节全等 |
| 门禁 | `r72-b == r72-c`；变异探针仅 f11…f14 DIFF |
| VS Code（10,818 文件） | 50 → 49（固定 1、新增 0） |
| safety | 96/96 |

## 4 残留（49 项）

`testUtils.js` 已修。剩余首类仍是 `path.test.js` 一类“数组元素 + 表格注释”混合形态，以及若干行分割差异；均需按文件单独归因。诊断多报 39 条（三族已归因）为独立线。
