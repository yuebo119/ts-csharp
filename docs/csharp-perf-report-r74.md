# r74：数值字面量属性访问的多点（真实语义缺陷）

日期 2026-10-26。范围：属性访问在数值字面量上多加一个 `.`。该缺陷由 r73 §4 的残留归类标记为「真实缺陷，优先处理」。

## 1 结论

- **修复了一个产出非法 JavaScript 的缺陷**：const enum 内联后的成员访问（`B.BuiltIn.toString()`）本仓输出 `1 /* B.BuiltIn */..toString()`（两个点），参考实现输出 `1 /* B.BuiltIn */.toString()`。
- **VS Code 差异 17 → 16（固定 1 = `chatToolPicker.js`、新增 0）**。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r74-b == r74-c），新增回归样本 `comment-shapes/f16-numeric-dot.ts`（5 形态）；变异探针（修复前 AOT）仅 f11…f16 与已知 noembed 路径形态 DIFF。
- **safety** 95/96 ⊆ 基线，构建 0 警告 0 错误。

## 2 根因与修法

参考实现的属性访问多点判定（Go `printer.go:2532`）：

```go
shouldEmitDotDot := token.Kind != KindQuestionDotToken &&
    p.mayNeedDotDotForPropertyAccess(node.Expression) &&
    !p.writer.HasTrailingComment() &&
    !p.writer.HasTrailingWhitespace()
```

即：数值字面量需要第二个点（`1..toString()`），但**写入器刚发出注释或尾随空白时不加**。写入器的 `hasTrailingCommentState` 只由 `WriteComment` 置真、由任何普通写入/RawWrite/换行清假。

本仓的 `EmitTextWriter` 早已移植了该状态（`HasTrailingComment`），但属性访问的判定只看字面量文本，没有查写入器状态；而 const enum 内联器会给替换节点挂一条合成尾注释（`/* B.BuiltIn */`），于是两条规则叠加成 `..toString()`。

修法：判定拆成两段——`mayNeedDotDot` 仍在构部件时算（字面量形态），最终选 `.` 还是 `..` 移到**工作项排空时**（此时“刚写完的内容”已知）：

```csharp
else if (part.ConditionalDotDot)
    writer.Write(writer.HasTrailingComment || writer.HasTrailingWhitespace ? Utf8Literals.Dot : Utf8Literals.ParentDirectory);
```

`Part` 增加 `ConditionalDotDotFlag`（bit 10）。

## 3 验证

| 形态 | Go 输出 | 本仓（修复后） |
| --- | --- | --- |
| `B.BuiltIn.toString()`（const enum 内联 + 合成注释） | `1 /* B.BuiltIn */.toString()` | 同 |
| `(1).toString()` | `(1).toString()` | 同 |
| `1..toString()` | `1..toString()` | 同 |
| `1.5.toString()`（含小数点，不需第二个点） | `1.5.toString()` | 同 |
| `x.toString()`（标识符） | `x.toString()` | 同 |

| 项 | 结果 |
| --- | --- |
| 夹具 | `probe/comment-cases/enumdot`、`numdot` 与既有 12 个夹具全部与 Go 逐字节全等 |
| 门禁 | `r74-b == r74-c`；变异探针仅 f11…f16 DIFF |
| VS Code（10,818 文件） | 17 → 16（固定 1、新增 0） |
| safety | 95/96 ⊆ 基线 |

## 4 残留（16 项）

按 r73 §4 的分类继续：空字面量源码换行 4、反向闭括号 5（`}];` / `},]` 与 r73 相反方向）、函数体结尾行分割 2、少一行注释 1、其它 4。双点一项已在本轮修掉。