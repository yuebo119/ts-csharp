# r68：case 块列表末端注释的缩进

日期 2026-10-26。范围：switch 子句列表尾部的注释缩进。承接 r67 §5 的残留首类（5 个文件的注释缩进差 4 空格）。

## 1 结论

- **一处改动修掉全部 5 个注释缩进文件**：`Emit(CaseBlockNode)` 原先没有把子句列表的末端注释交给列表查询，注释于是落到 `}` token 的 leading 查询上；该查询在缩进已经减少之后运行，因此比参考实现少一级缩进。
- **VS Code 差异 72 → 67**：差异集合与上一轮严格子集，固定的 5 个文件为 `sseParser.js`、`capiWireCodec.js`、`extHostFileSystemEventService.js`、`agentHostChatDebugProvider.js`、`terminalTypeAheadAddon.js`，新增 0。注释类（首差分为注释行且内容相同）清零，67 项全部是行分割类。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r68-a == r68-b），新增回归样本 `comment-shapes/f12-switch-tail-comments.ts`（含带块子句与 if 函数体两个对照形态）；变异探针（修复前 AOT `gate-r66f`）仅 f11/f12 与已知 noembed 路径形态 DIFF。
- **safety** 95/96（唯一失败 `--npm-process-safety` 属已基线化环境项），构建 0 警告 0 错误。

## 2 根因与修法

参考实现的子句列表形如 `{ … }` 的列表体：尾块在**减少缩进之前**发出列表末端的注释（`emitLeadingComments(commentsPos)` 在 `decreaseIndent()` 之前），所以注释与子句同层。本仓 `BlockMembers` 已有 `endComments` 参数，在 `IndentationChange: -1` 之前插入 `CommentPosition: nodes.End` 的列表末端查询，但 `Emit(CaseBlockNode)` 调用时没有开启它：

```csharp
private void Emit(CaseBlockNode block) =>
    Push(BlockMembers(block.Clauses, endComments: true));   // 原为 BlockMembers(block.Clauses)
```

探针证据（`TS_COMMENT_TRACE`，已回退）：修复前该注释由 `site=leading`、`indent=1`、`owner=CaseBlock` 发出（4 空格），修复后与 Go 同为 8 空格；同一文件中函数体的同类注释（`owner=Block`）本来就在正确层。

## 3 验证

| 项 | 结果 |
| --- | --- |
| 最小复现 | `probe/comment-cases/switch1`（switch + 带块 case + if 函数体）：修复前 2 处缩进差，修复后逐字节全等 |
| 门禁 | `r68-a == r68-b`；变异探针仅 f11/f12 DIFF |
| VS Code | 差异 72 → 67（固定 5、新增 0），注释类清零 |
| safety | 95/96 ⊆ 基线 |

## 4 残留（67 项，全部行分割类）

首类样本 `rangeMap.test.js`：参考实现输出 `five, five, five, five, five]);`（闭括号与末元素同行），本仓在 `]);` 前换行。属数组 `MultiLine` 判定差异，非注释；修复前后一致。下一轮从该形态入手，先统计 67 项的首差分签名分布再决定是否同一成因。
