# r79–r80：参数属性赋值顺序修复与战役收官

日期 2026-10-27。范围：`override` 参数属性的赋值顺序；注释/产物形态战役的收官盘点与最后一项的定性。

## 1 r79 修复（提交 8fe7791）

**缺陷**：`constructor(override policyData)` 这类参数属性的赋值位置错了。参考实现的参数属性修饰符集合是 `ModifierFlagsParameterPropertyModifier = 可访问性 | readonly | override`（Go `internal/ast/modifierflags.go:45`），本仓 `ClassFieldsTransformer.ParameterProperty` 的列表缺 `override`，于是该参数被归入「字段初始化器组」，派生类构造器把它排在所有字段初始化之后；Go 排在 `super()` 之后第一位。

**修法**：`ClassFieldsTransformer.Fields.cs` 的判定补 `K.OverrideKeyword`。emit 侧另两处（`RuntimeSyntaxTransformer`、`TypeEraser`）本就含 `override`，这是补齐第三处；`Binder`/`Checker.SignatureSyntax` 两处语义侧判定未动（属诊断线）。

**效果**：VS Code 差异 **2 → 1**（固定 1、新增 0）。门禁 `r79-d == r79-e == r79-f`（44 产物、exit 0）；safety 96/96；回归样本 `comment-shapes/f20-parameter-property-order.ts`（`override` + 派生类、plain + 派生类、基类三形态），变异探针用 stash 取修复前构建实测 DIFF（赋值位置差 2 行）。

## 2 最后一项：参考实现的重复发射（未修，已定性）

唯一剩余差异是 `extHostDiagnostics.js`：同一行注释在参考实现输出里出现两次。

**最小复现**（`probe/comment-cases/argcomma`，两形态）：

```ts
f(1, 2, 3, 4, // no limits because this is a mirror
x => x, 5);
```

Go：

```js
f(1, 2, 3, 4, // no limits because this is a mirror
// no limits because this is a mirror
x => x, 5);
```

本仓只输出第一处。

**已测事实**（`TS_COMMENT_TRACE` 探针，已回退）：下一实参 `x => x` 的 `CommentRange.Pos` 位于逗号之后的行内（本仓实测 `nodePos=cr=146`，注释在 147），该位置上的 **trailing 查询**命中注释并在换行前写出（`forceNoNewline` 语义）——这一处两边一致；参考实现的第二处在缩进层单独成行输出，按参考实现自身的扫描语义（`iterateCommentRanges` 的 `collecting` 初始为假、遇换行才置真）该位置上的 leading 查询不应命中，因此**第二处的来源未能从两侧源码对齐出来**。

**处置**：不逆向硬凑。逐字节门禁的目标是与参考实现一致，但此处参考实现的行为与它自己的查询语义不自洽（多出一条重复注释），复现它需要先解释清楚机制；1/10,818 文件（0.009%）的代价与风险不成比例。归档为已知分歧，详见 `probe/comment-cases/argcomma`。若要继续，建议先给 Go 侧的 `emitLeadingComments` 加日志构建一个可观测的 Go 二进制，再判断是否值得对齐。

## 3 战役收官盘点（2026-10-26 起）

| 轮次 | 提交 | 根因 | VS Code 差异 |
| --- | --- | --- | --- |
| A3 | d4de2ea | `BuildList` 对 `{` 前缀列表无条件发空列表 trailing 注释 | 287 → 204 |
| A2 | adc434c | `default(Part)` 字段 0 被 `-1` 哨兵误判为位置 0 查询 | 204 → 124 |
| r67 | 167ea1b | 列表分隔符注释三处失配（逗号 token trailing + 列表尾 leading 拆两条 + 首元素行判定） | 124 → 72 |
| r68 | b25064b | `Emit(CaseBlockNode)` 未开 `endComments`，子句末注释在缩进减少后发出 | 72 → 67 |
| r69 | e760b0e | 数组闭括号硬编码换行（`MultiLine` + `ClosingLines`） | 67 → 50 |
| r72 | 280b193 | 括号标点化 + 列表尾显式查询（`NoTokenCommentsFlag`） | 50 → 49 |
| r73 | 60699d4 | `ClosingLines` 的 Parent 引用比较未走 original 链 | 49 → 17 |
| r74 | 097d490 | 数值多点未查 `HasTrailingComment`（真实语义缺陷：`..toString()`） | 17 → 16 |
| r75 | 186b10e | 空括号列表缺闭侧 leading 查询（整行注释被丢） | 16 → 11 |
| r76 | 304657a | 单元素数组闭括号判定被选项短路 + 兜底参数写死 | 11 → 4 |
| r78 | 4678a64 | 嵌套局部类参数属性未降级（真实缺陷：丢 `this.x = x`） | 4 → 2 |
| r79 | 8fe7791 | `override` 未计入参数属性修饰符（赋值位置） | 2 → 1 |
| r70 | 2cdb394 | （负结果归档）`)` 后同行注释族的单点尝试净效果为零 | — |

**终态**：VS Code `C:\dev\GitHub\vscode` 全量编译 10,818 个发射文件，与 Go 参考逐字节差异 **1**（99.99% 一致；tsc7-cs 与 tsrs 为 0）。门禁夹具族扩到 21 个文件（comment-shapes 44 产物，含 f0…f20 二十个回归样本），每轮 `BYTECHECK-OK` 与变异探针留档；safety 95~96/96 ⊆ 基线。

**仍开放的两条独立线**：(1) 上述 extHostDiagnostics 重复发射；(2) 诊断多报 39 条（三族已归因，未实施）。