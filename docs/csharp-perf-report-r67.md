# r67：列表分隔符后的注释归属（三处失配）修复

日期 2026-10-26。范围：数组/对象字面量列表尾部的注释发射，对齐参考实现的列表算法。承接 r66 §5/§7 的残留两族，另修出同族的一处少输出缺陷。

## 1 结论

- **三处失配全部对齐**：开括号同行注释不再多输出（`[  // c`），合成末元素（const enum 内联）后的同行注释按参考实现丢弃，列表末尾的整行注释块不再被丢掉。
- **VS Code 差异 124 → 72（−52 文件，新增 0）**：以修复前产物目录（`probe/vscode-r66final-out`）与修复后（`probe/vscode-r67c-out`）对同一 Go 产物逐文件哈希对比，差异集合是严格子集。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r67-e == r67-f），新增回归样本 `comment-shapes/f11-list-separator-comments.ts`（含 4 个失配点与 4 个必须保留的对照形态），变异探针用修复前 AOT 节点（`gate-r66f`）跑同一门禁 → 仅 f11 与已知的 noembed 路径形态 DIFF。
- **safety** 96/96，构建 0 警告 0 错误。

## 2 参考实现的列表算法（本轮对齐基准，`tsc/internal/printer/printer.go:4870-5040`）

1. **元素之间的注释**：写分隔符后，若下一个元素非合成，按 `emitTrailingCommentsOfPosition(child.CommentRange.Pos(), …)` 查询；**首个元素另起一行时不查**（`leadingLineTerminatorCount > 0` 使 `shouldEmitInterveningComments` 为假）。
2. **末元素同行注释**：来自**逗号 token 自身**。参考实现用 `emitToken(Comma, previousSibling.End(), …, previousSibling)` 写尾逗号，token 的 trailing 查询因此落在元素行上；末元素被替换为合成节点时其 End 为 -1，token 查询的 state 为 nil，整条跳过。
3. **闭括号前的整行注释块**：尾块 `emitLeadingComments(commentsPos)`，`commentsPos` 在尾逗号存在时取**列表末端**（`childrenTextRange.End()`），否则取末元素 End；该查询只要求位置真实，与末元素是否合成无关。

本仓的对应差别：数组/对象字面量原先用「单条 trailing 查询 + 以末元素范围作门」，于是第 2 条会把注释挂在错误的条件上、第 3 条整条缺失（korean.js 的 `// HF: Hangul Filler` 41 行注释块即此）。

## 3 修法（`Emission/SyntaxPrinter.Nodes.cs`）

数组路径（对象路径同构，含推送顺序）：

```csharp
bool trailingComma = HasTrailingComma(array.Elements) && arrayElements.End > 0;
if (trailingComma && arrayElements[^1].End >= 0)          // 逗号 token 的 trailing 注释
    parts.Add(new(CommentPosition: arrayElements.End, TrailingComment: true));
if (trailingComma)                                        // 列表末端的整行注释块
    parts.Add(new(CommentPosition: arrayElements.End));
else if (arrayElements[^1].End >= 0)
    parts.Add(new(CommentPosition: arrayElements[^1].End));
```

首个元素的 intervening 查询加行判定（对齐第 1 条）：

```csharp
else if ((context.GetFlags(elements[i]) & EmitFlags.NoLeadingComments) == 0
    && elements[i].Pos >= 0 && array.Pos >= 0 && LineOf(array.Pos) == LineOf(SkipTrivia(elements[i].Pos)))
    parts.Add(new(CommentPosition: context.GetCommentRange(elements[i]).Pos, TrailingComment: true));
```

**两个查询不会重复输出**：本打印器的 trailing 扫描遇到换行即停，leading 扫描只在换行之后才开始收集（`ScanCommentRanges` 的 `collecting = trailing || position == 0` 语义），二者覆盖的注释集合不相交。这也是本轮一次失败尝试的原因：把列表末尾的单条查询改成 leading，会丢掉「同行的 `// keep1`」（对照形态见 f11）。

## 4 验证

| 项 | 结果 |
| --- | --- |
| 夹具对 Go 逐字节 | `arr5`（14 形态：开括号同行、普通末元素、内联末元素、对象内联、首元素另起一行、列表末端整行块、对象末端整行块、内联末元素 + 整行块）、`arr4`（const enum 内联 + 普通数组）、`arr2`、`jsdoc-param`、`empty-lists`、`catch-korean`、`a2-erased`、`a2-probe/{p1..p4}`、`comment-shapes` 全部全等 |
| 失配点的正反样本 | `arr5` 的 `bracketComment`（Go 丢弃）、`inlined`（Go 丢弃）、`objInlined`（Go 保留，曾因误加门控被我改坏，现为对照）、`plain`（Go 保留，曾是失败尝试的反例） |
| 门禁 | `r67-e == r67-f`（确定性）；变异探针（`gate-r66f` 修复前 AOT）仅 f11 DIFF |
| VS Code（10,818 文件） | 差异 124 → **72**，其中固定 52、新增 0；剩余族见 r66 §5（缩进 5 处、`rangeMap.test.js` 类行分割差异等，均与注释归属无关，且修复前后一致） |
| safety | 96/96 |

## 5 残留与下一步

72 项里已不含本轮三族。剩余首类样本为 `rangeMap.test.js`（数组 `MultiLine` 判定导致 `]);` 换行位置不同，非注释）与 5 处注释缩进量，均为既有差异、修复前后一致。下一轮可先做缩进类（同一行的注释缩进差 4 空格，形态集中在 `sseParser.js`/`capiWireCodec.js`/`extHostFileSystemEventService.js`/`terminalTypeAheadAddon.js`/`path.test.js`），再做 `rangeMap.test.js` 的 `MultiLine` 判定。