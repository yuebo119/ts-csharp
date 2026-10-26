# r69：数组闭括号的换行判定

日期 2026-10-26。范围：多行数组的闭括号是否与末元素同行。承接 r68 §4 的残留首类（行分割族）。

## 1 结论

- **数组路径闭括号的硬编码换行改为判定**：一致来源是参考实现的 `getClosingLineTerminatorCount`（Go `tsc/internal/printer/printer.go:604`）——数组的 `MultiLine` 标志（`[` 之后是否换行，解析器写入）为真时恒换行（`LFPreferNewLine`），否则按源码行决定（末元素与 `]` 同行则不断行）。
- **VS Code 差异 67 → 50（−17 文件，新增 0）**：差异集合与上一轮严格子集。`rangeMap.test.js` 类形态（`five, five, five, five, five]);`）与 `modelInjectedText.test.js` 的 `}]);` 等均对齐。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r69-c == r69-d），新增回归样本 `comment-shapes/f13-closing-bracket.ts`（覆盖 MultiLine 恒断行、无 MultiLine 同行、无 MultiLine 但 `]` 独立成行三种分支）；变异探针（修复前 AOT `gate-r66f`）仅 f11/f12/f13 与已知 noembed 路径形态 DIFF。
- **safety** 95/96 ⊆ 基线，构建 0 警告 0 错误。

## 2 根因与修法

数组发射器在多行分支里恒写换行：

```csharp
parts.Add(new(IndentationChange: -1, NewLine: true));
```

参考实现的判定（`printer.go:604`）：`format&LFPreserveLines` 或 `PreserveSourceNewlines` 时，若 `LFPreferNewLine`（数组 `MultiLine`）置位则换行；否则比较末元素结束位置与父节点结束位置所在行（注释感知的 `getEffectiveLines`），同行则不断行。数组的 `MultiLine` 由解析器在 `[` 之后立即取 `LineBreak` 得到（`Syntax/Parser.Expressions.cs:512`，与 Go 同源），因此 `[` 后不换行、`]` 与末元素同行的形态（VS Code 里大量存在）必须不断行。

修法：

```csharp
parts.Add(new(IndentationChange: -1,
    NewLine: array.MultiLine || ClosingLines(array, array.Elements?.LastOrDefault(), array.Elements?.End ?? -1, true) > 0));
```

对象字面量路径保持恒换行：实测参考实现在对象上即使源码 `b: 2 };` 也断成 `b: 2\n};`（`close1` 夹具），与本仓一致。

## 3 验证

| 项 | 结果 |
| --- | --- |
| 最小复现 | `probe/comment-cases/close3`（test 回调内 4 行数组、`]);` 与末元素同行）：修复前 `]` 独立成行，修复后逐字节全等；`close1`（三种闭括号形态 + 对象）与 `close2` 为对照，均全等 |
| 夹具回归 | `arr5`、`arr4`、`switch1`、`empty-lists` 等全部仍与 Go 全等（`ClosingLines` 用注释感知行数，不影响注释输出） |
| 门禁 | `r69-c == r69-d`；变异探针仅 f11/f12/f13 DIFF |
| VS Code | 差异 67 → 50（固定 17、新增 0） |
| safety | 95/96 ⊆ 基线 |

## 4 残留（50 项）

首类样本 `testUtils.js:5`：参考实现 `export function flakySuite(title, fn) {`，本仓 `export function flakySuite(title, fn) /* Suite */ {`（多出一条 `/* Suite */`）。该形态在 r67/r68/r69 之前即存在，属独立族（疑似参数列表内的注释归属或合成注释），下一轮单独归因。其余为 `path.test.js` 一类的数组/表格注释混合形态。

## 5 「`)` 之后同行注释」的单点尝试：实测为平局，已回退（2026-10-26）

按“函数签名的参数表 `)` 不查 trailing 注释”改 `TokenComments`（`K.CloseParenToken when node is IFunctionSignature => false`）后，`testUtils.js` 与 `paren1/paren2/paren3` 三组夹具（函数声明/箭头/方法/new/控制流/调用共 12 形态）全部与 Go 对齐，VS Code 差异却仍是 50：集合对比显示**固定 1、新增 1**——新增的是 `baseCellViewModel.js`，其构造函数参数表里有一整行被注释掉的参数：

```ts
constructor(
    private readonly _inlineChatSessionService: IInlineChatSessionService,
    // private readonly _keymapService: INotebookKeymapService
) {
```

参考实现由列表尾部的 `emitLeadingComments(childrenTextRange.End())` 发出该整行注释；本仓没有这条列表尾查询，实际是由 `)` token 的 **leading** 查询兼职发出（`Code()` 的 token 扫描）。因此“关 `)` 的查询”同时关掉了这条合法输出，左右互抵。

进一步的拆分尝试（只关 trailing、保留 leading）实测回归更大：VS Code 差异 50 → 606（新增 557），说明 `)` 的 leading 查询在真实工程里仍在承担大量列表尾注释，而且会在错误位置捞出注释。**结论：这条族不能单点修**。忠实做法是成套改造——把带括号列表的括号按参考实现那样当**标点**写出（不跑 token 注释查询），同时在列表尾显式加一条 leading 查询（对齐 `emitLeadingComments(childrenTextRange.End())`）；块的 `{`/`}` 必须保留 token 查询（A3 的 `catch { /* ignore */ }` 依赖它）。该改造需要独立一轮并过完整的门禁与集合对比，本轮按纪律回退，树停在 r69 状态（`r70-revert` 门禁 `BYTECHECK-OK` 对 `r69-c`）。
