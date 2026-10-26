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
