# r66：注释发射两处修复（A3 空块双挂 / A2 合成语句错位）+ VS Code 残留重测

日期 2026-10-26。范围：注释发射路径的两个单点修复，VS Code 真实工程差异重测。

## 1 结论

- **A3 已修**：单行空语句块（`catch { /* ignore */ }` / `finally { /* ignore */ }`）不再双挂。根因是 `BuildList` 对 `{` 前缀列表无条件注入“空列表 trailing 注释”部件，与 `{` token 自身的 trailing 注释重复；参考实现的块语句列表格式（`LFSingleLineBlockStatements` / `LFMultiLineBlockStatements`）不含 `LFBraces`，从不发该注释。
- **A2 已修**：值初始化的工作项（`default(Part)`）被当成“查询位置 0”的注释查询，导致被擦除声明上方的注释被输出到别处（常见落点：合成前导语句 `Object.defineProperty(...)` 的 token 之间）；参考实现直接丢弃该注释、并把语句列表的 detached 注释放在 prologue 之后。
- **VS Code 差异 287 → 204 → 124（10,818 文件，对同一 Go 产物逐文件哈希）**：287 为 A3 修复前（AOT `pkgs/ts-csharp-r66`），204 为 A3 修复后，124 为 A2 修复后。两处修复后 `*/ /*` 形态两侧归零。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r66-catch2/3/4、r66-a2d/e），safety 96/96 与 95/96（唯一失败 `--npm-process-safety` 属已基线化的环境不稳定项）两次均 ⊆ 基线，构建 0 警告 0 错误。
- **回归样本入库**：`comment-shapes` 新增 `f9-empty-block-comments.ts`（A3 族）与 `f10-detached-comments.ts`（A2 族）。两者都过变异探针：修复前构建各自使对应样本 DIFF、其余夹具不动。

## 2 A3 根因与修法

`BuildList` 原为：

```csharp
if (nodes is NodeList { Count: 0 } empty && before.Length != 0 && before[0] is (byte)'(' or (byte)'[' or (byte)'{')
    parts.Add(new(CommentPosition: empty.Pos, TrailingComment: true));
```

该部件对应参考实现里**自带括号**的列表（`LFObjectLiteralExpressionProperties` 等含 `LFBraces` 的格式）在空列表时的 `emitTrailingComments(children.Pos())`。块语句列表不属于此类：参考实现的 `{` / `}` 由 `emitToken` 写出，块内注释是**开括号的 trailing 注释**（`Code()` 的 token 扫描路径已承担），块语句列表格式无括号位，`emitList` 的空分支不发注释。

修法：`Braces` / `List` / `BuildList` 增加 `emptyComments` 开关，块体单行路径关闭：

```csharp
if (!functionBody)
    return singleLine ? Braces(block.Statements, Utf8Literals.Space, true, emptyComments: false) : BlockMembers(block.Statements, endComments: true);
```

其余列表（对象/数组/类型字面量/参数等）保持原样。多行空块与空函数体走 `BlockMembers` 的 `endComments` 前置查询，本就单次输出，未动。

## 3 A2 根因与修法

**形态**：被擦除声明的注释、以及与代码隔空行的 detached 注释，被输出到合成前导语句内部：

```
Object
// https://wicg.github.io/webusb/
.defineProperty(exports, "__esModule", { value: true });
```

**根因**：工作项 `Part` 用 `-1` 作 `CommentPosition` / `DetachedPosition` 的“未设置”哨兵，属性写成 `field < 0 ? null : field`。而值初始化 `default(Part)` 的字段全为 0，于是**每一个 `default(Part)` 工作项都被读成“在位置 0 发起一次 detached 注释查询”**，命中 r64 为压制 banner 爆炸加的 `ResumePosition(0) = headerCommentEnd` 续扫，把 banner 之后的注释在当前书写位置（合成 prologue 的 token 之间）写出来。`List(...)`/`Modifiers(...)` 在“无节点”分支返回 `default`，因此这类空工作项在真实工程里很常见。

探针证据（`TS_COMMENT_TRACE`，已回退）：打在 `Part` 构造函数上显示每次运行只有 1 个“真正构造出来的 `DetachedPosition: 0` 部件”，而 `DetachedComments(0)` 被进入多次；给部件加序号后，那些多出来的进入全部是 `tag=0`（未构造）的部件——即 `default(Part)`。这解释了 r65 遗留的“部件创建 1 次 vs 查询多次”矛盾。

修法：`Part` 的 `flags` 增加 `InitializedFlag = 1 << 8`，构造函数设置；drain 侧两个哨兵分支都要求 `part.Initialized`：

```csharp
else if (part.Initialized && part.DetachedPosition is { } detachedPosition)
    DetachedComments(detachedPosition);
...
else if (part.Initialized && part.CommentPosition is { } position)
```

未初始化的工作项由此变成纯粹的空操作（落到 `Text` 分支，`Text` 未设置时为 null，直接跳过），不再发起任何注释查询。参考实现对应位置用合成位置（-1）跳过查询并单次调用 `emitDetachedCommentsBeforeStatementList(node, Statements.Loc)`，与修后行为一致。

## 4 验证证据

### 4.1 夹具（全部与 Go 逐字节对比）

| 夹具 | 形态数 | 结果 |
| --- | --- | --- |
| `probe/comment-cases/empty-lists` | 14（单行/多行空块、空函数体、空对象/数组/接口/类型/箭头/类/枚举/switch、finally、函数表达式） | 全等 |
| `probe/comment-cases/catch-korean` | catch 双形态 + 尾注释 | 全等 |
| `probe/comment-cases/a2-erased` | banner + 注释 + 擦除 interface + 函数（原缺陷形态） | 全等 |
| `probe/comment-cases/a2-probe/{p1..p4}` | 注释紧贴/空行隔开/双注释/无 banner | 全等 |
| `probe/comment-cases/arr2`、`jsdoc-param` | 列表尾注释、参数属性 JSDoc | 全等 |
| `probe/comment-cases/arrvar` | 数组闭括号换行 | 仍差（独立非注释项） |

### 4.2 门禁与变异探针

| 项 | 记录 | 结果 |
| --- | --- | --- |
| 逐字节（A3 后） | `r66-catch2 / r66-catch3 / r66-catch4` | 三者相等，含 f9 |
| 逐字节（A2 后） | `r66-a2d / r66-a2e` | 两者相等，含 f10 |
| f9 变异探针 | 修复前构建 + `comment-shapes` → `--compare r66-catch2` | 仅 `out/f9-empty-block-comments.js` DIFF |
| f10 变异探针 | 修复前构建的 f10 产物哈希 `2da9d030991afaff…` vs 基线记录（== Go `1daa4edadd951613…`） | 不同；修复前产物含 `Object\n// c1` |
| safety | `run-safety-suite.mjs`（两次） | 96/96 与 95/96，失败集合 ⊆ 基线 |

### 4.3 VS Code 真实工程（10,818 文件）

| 侧 | 二进制 | 差异 |
| --- | --- | --- |
| A3 修复前 | `pkgs/ts-csharp-r66/lib/tsc.exe`（AOT） | 287 |
| A3 修复后 | `tsgo-cs.exe`（JIT 构建） | 204 |
| A2 修复后（最终） | 同上 | **124** |

两侧共用同一 Go 产物（`probe/vscode-go-out`），不重跑 Go。产物目录 `probe/vscode-r66pre-out`、`vscode-r66-out`、`vscode-r66final-out`；计数脚本 `probe/vscode-count.mjs`（离线哈希 + 首个差异行分类）、编译脚本 `probe/vscode-diff3.mjs`。

## 5 残留分类（124 项）

| 类 | 数量 | 说明 |
| --- | --- | --- |
| 非空列表开括号的 trailing 注释被保留 | 首行分类记入 structural | 例：`ipc.net.test.js` 的 `const frames = [  // contains "Hello"`——Go 丢弃 `[` 后的同行注释，本仓把它单独成行输出（该文件 11 vs Go 10 命中，且此差异在 A3/A2 修复前后一致，非本轮引入） |
| const enum 内联元素的末元素 trailing 注释被保留 | 3（`korean.js` 内三处） | 最小复现 `probe/comment-cases/arr4`：`const enum A { g = 103, z = 122 }` + `Object.freeze([A.z, A.g, // tail-hangul])` → Go 输出 `103 /* A.g */,`，本仓输出 `103 /* A.g */, // tail-hangul`。机制：被内联的元素在参考实现里是合成节点（无位置 → 节点级注释查询整条跳过），而参考实现对**非空**带括号列表的闭括号不做前导注释查询（`if isEmpty && !isNil` 才查），所以最后一个元素之后的注释只能由该元素自身的 trailing 查询发出，合成后即消失；本仓 r65 A1 在 `BuildList` 的尾逗号分支加了 `CommentPosition: list.End, TrailingComment: true`，把该注释补了出来。非末元素的同行注释两侧都保留（由下一元素的前导查询承担）。同一文件里 `korean.js` 的 4 处 `ㅎ` 只有 3 处是元素注释（另 1 处在 JSDoc 表格内，两侧一致） |
| 注释缩进量 | 5 | `sseParser.js`、`capiWireCodec.js`、`extHostFileSystemEventService.js`、`terminalTypeAheadAddon.js`、`path.test.js`（首行分类为 comment-placement，行内容相同、缩进差 4 空格） |

首行分类脚本把“本仓插入了 Go 没有的注释行”记为 structural，故 117 是该族的上界。

## 6 本轮流程事故与纪律

1. **夹具源目录污染（两次）**：`perf-verify.mjs` 会把夹具源目录里 `src/`、`tsconfig.json`、`run.log`、`run.err`、`tsbuildinfo` 之外的**一切**文件与目录纳入哈希。我把 3 路对比产物写进 `fixtures/comment-shapes/` 后，门禁报出 71 处假 DIFF，另一轮把 artifacts 从 22 冲到 74。修法：对比产物一律写到夹具目录之外（或改用 `--outDir <绝对路径>` 覆盖）；污染后用 `node csharp/tools/perf-fixtures.mjs`（整目录重建）恢复，被污染的门禁记录作废、换标签重记。
2. **Bash 持久 CWD 锁目录**：工具的 Bash 工作目录在调用间持久。曾 `cd` 进夹具树后，生成器的 `rmSync(fixtures)` 报 `EPERM`（Windows 目录句柄），且失败时会留下半删状态。删目录/重建夹具前先 `cd` 到仓库根。

## 7 未决与下一步

1. 残留两类注释项（§5 前两行）——形态与最小复现均已就位：`arr4`（const enum 内联元素）与 `ipc.net.test.js` 形态（开括号同行注释）。**注意**：两类的现行为都源自 r65 A1 加入的查询（`BuildList` 尾逗号分支的 `list.End` trailing、空列表注释部件），而该区域在 r65 已有三次单点回退记录（288→1145/357/3664），因此下一轮应先做**带探针的对照**（固定 `arr4` + `arr2` + `ipc` 三形态，逐查询站点打印归属），再决定是否把闭括号前的查询限制到“末元素仍持有源节点”的情形，而不是直接改查询。
2. `arrvar` 的 `];` 闭括号换行（非注释）。
3. 诊断族：族 1 `never`（11，需真实文件裁剪）、自引用初始化 12、mock 变体 16。