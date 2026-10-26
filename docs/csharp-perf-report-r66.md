# r66：空块注释双挂（A3）修复 + VS Code 残留重测 + A2 定性

日期 2026-10-26。范围：注释发射路径的单点修复（A3 族），VS Code 真实工程差异重测，A2（被擦除声明注释错位）的最小复现与机制定性。

## 1 结论

- **A3 已修**：单行空语句块（`catch { /* ignore */ }` / `finally { /* ignore */ }`）不再双挂。根因是 `BuildList` 对 `{` 前缀列表无条件注入“空列表 trailing 注释”部件，与 `{` token 自身的 trailing 注释重复；参考实现的块语句列表格式（`LFSingleLineBlockStatements` / `LFMultiLineBlockStatements`）不含 `LFBraces`，从不发该注释。
- **VS Code 差异 287 → 204（−83 文件）**：以修复前 AOT 产物（`pkgs/ts-csharp-r66`）与修复后构建对同一 Go 产物（`probe/vscode-go-out`，10,818 文件）各跑一次真实工程编译，逐文件哈希对比。双挂形态在两侧归零（`*/ /*` 计数：Go 11 文件/12 行，本仓修复后同为 11 文件/12 行，无 ours-only）。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r66-catch2 == r66-catch3 == r66-catch4），safety 95/96（唯一失败 `--npm-process-safety` 属已基线化环境不稳定项），构建 0 警告 0 错误。
- **回归样本入库**：`comment-shapes` 新增 `f9-empty-block-comments.ts`（单行空 catch/finally + 多行空块 + 空函数体 + 空对象/数组/类型字面量 + 空箭头体）。变异探针：用修复前构建跑同一门禁 → 仅 `out/f9-empty-block-comments.js` 一项 DIFF，证明该样本能捕获本缺陷且不牵连其它夹具。
- **A2 未修（定性完成，修复留待专门轮）**：最小复现 `probe/comment-cases/a2-erased` 与四变体 `probe/comment-cases/a2-probe/{p1..p4}`。

## 2 A3 根因与修法

`SyntaxPrinter.BuildList` 原为：

```csharp
if (nodes is NodeList { Count: 0 } empty && before.Length != 0 && before[0] is (byte)'(' or (byte)'[' or (byte)'{')
    parts.Add(new(CommentPosition: empty.Pos, TrailingComment: true));
```

该部件对应参考实现里**自带括号**的列表（`LFObjectLiteralExpressionProperties` 等含 `LFBraces` 的格式）在空列表时的 `emitTrailingComments(children.Pos())`。块语句列表不属于此类：参考实现的 `{` / `}` 由 `emitToken` 写出，块内注释是**开括号的 trailing 注释**；块语句列表格式无括号位，`emitList` 的空分支不发注释。

因此在 `Braces` 链路增加 `emptyComments` 开关，块体单行路径传 `false`：

```csharp
if (!functionBody)
    return singleLine ? Braces(block.Statements, Utf8Literals.Space, true, emptyComments: false) : BlockMembers(block.Statements, endComments: true);
```

其余列表（对象/数组/类型字面量/参数等）保持原样。多行空块、空函数体走 `BlockMembers` 的 `endComments` 前置查询，本就单次输出，本次未动。

## 3 VS Code A/B 证据

| 侧 | 二进制 | 与 Go 逐文件差异 | 首类样本 |
| --- | --- | --- | --- |
| 修复前 | `pkgs/ts-csharp-r66/lib/tsc.exe`（AOT） | 287 / 10,818 | `bootstrap-esm.js:50` `catch { /* ignore */ /* ignore */ }` |
| 修复后 | `src/TypeScript.CommandLine/bin/Release/net11.0/tsgo-cs.exe` | 204 / 10,818 | `vs/base/browser/deviceAccess.js:5`（A2 族） |

两侧共用同一 Go 产物目录（不再重跑 Go，避免其 10,818 文件重编译成本）；修复后产物目录 `probe/vscode-r66-out`，修复前 `probe/vscode-r66pre-out`，计数脚本 `probe/vscode-count.mjs`（离线哈希对比 + 首个差异行分类，无编译）。

**注意到的一处脏数据**：首次记录的 `r66-gate` 门禁标签是被我污染的记录——在夹具源目录里留下了 3 路对比的临时产物（`cmp-*/`、`tsconfig-*.json`），门禁会把夹具源目录里除 `src/`、`tsconfig.json`、`run.log`、`run.err`、`tsbuildinfo` 之外的任何文件纳入哈希。重生成夹具（`node csharp/tools/perf-fixtures.mjs`，该脚本整目录重建）后以 `r66-catch2/3/4` 为准。**纪律**：夹具源目录只放生成器写出的内容，临时对比产物放到别处或用生成器重建。

## 4 A2 定性（被擦除声明的注释错位）

**形态**（VS Code 首要残留类）：源文件里被擦除的声明（如 `interface`）上方的注释，被本仓输出到**别处**——常见落点是合成前导语句的 token 之间，例如

```
Object
// https://wicg.github.io/webusb/
.defineProperty(exports, "__esModule", { value: true });
```

参考实现直接**丢弃**该注释（注释归属被擦除节点，按 elided 语义不输出）。

**最小复现**（`probe/comment-cases/a2-probe/p3`，无擦除声明也有本缺陷）：

```ts
/*! 4 行 banner */

// a

// b
const x = 1;
```

Go：`"use strict";` → banner → `Object.defineProperty(...)` → `// a` → `// b` → `const x = 1;`
本仓：`"use strict";` → banner → `Object` → `// a` → `.defineProperty(...)` → `// b` → `const x = 1;`

`p1`（注释紧贴代码，无空行）与 `p2`（注释紧贴被擦除声明）两侧一致；只有**注释与后续代码之间隔空行**（被归为 detached）时错位。`p4`（无 banner）两侧一致。

**已测事实**（`TS_COMMENT_TRACE` 探针，已回退）：

1. 错位的注释由 `DetachedComments` 发出，入口位置 `requested == 0`。
2. 该调用来自 `EmitSourceFile`（`SyntaxPrinter.cs` 文件路径）注入的 `DetachedPosition: file.Statements?.Pos ?? 0`；CJS 变换后的文件其语句列表是合成的、`Pos == 0`，于是命中 `ResumePosition(0) = headerCommentEnd` 的续扫（r64 为压制 banner 爆炸加的机制），把 banner 之后的 detached 注释扫出来并在当前书写位置写出。
3. 参考实现的同类调用带真实语句列表位置（变换保留 `Loc`），且合成语句列表位置为 -1（合成位置直接跳过查询）。
4. **未解悬点**：追踪显示“`DetachedPosition` 为 0 的部件”每次运行只创建一次（探针打在部件构造函数上，计数 1），但 `DetachedComments(0)` 观测到两次进入、且第二次的当前节点是合成的 `PropertyAccessExpression`。部件创建与 drain 次数的这一矛盾未解释，因此本轮**不上推测性修改**——r65 记录的三次单点尝试（改范围回退 / 加游标下界 / 括号贴元素）都在此处恶化，盲目再改风险高。

**下一轮的入手点**：先解决上述矛盾——给 `pending` 的部件展开/drain 加序号与归属标记，确认 `EmitSourceFile` 的部件组是否在某些路径上被重复展开（或 `DetachedComments` 是否被 `Helpers` 的嵌套打印重入），再决定修法是“合成语句列表位置回填真实位置”（对齐参考实现保留 `Loc`）还是“合成位置一律跳过注释查询”。

## 5 残留分类（修复后 204 项）

| 类 | 数量 | 说明 |
| --- | --- | --- |
| A2 被擦除声明注释错位（本文件首个差异行即此类） | 约 199（首行分类为 structural，含该族绝大多数） | 见 §4；`deviceAccess.js` 为代表 |
| 注释缩进/归属 | 5 | `korean.js`（`// ㅎ`：本仓输出、Go 丢弃，与 arr2 的“末元素无尾逗号时丢弃”同族）、`path.test.js`、`extHostFileSystemEventService.js`、`agentHostChatDebugProvider.js`、`terminalTypeAheadAddon.js`（缩进量差异） |

首行分类脚本把“本仓插入了 Go 没有的注释行”记为 structural，因此 199 是上界，不是精确族计数。

## 6 验证清单

| 项 | 命令 | 结果 |
| --- | --- | --- |
| 构建 | `dotnet build csharp/src/TypeScript.CommandLine -c Release` | 0 警告 0 错误 |
| 逐字节门禁 | `node csharp/tools/perf-verify.mjs --label r66-catch4 --binary <net11.0> --compare r66-catch2` | BYTECHECK-OK |
| 门禁敏感度 | 修复前构建 + 新样本 → `--compare r66-catch2` | 1 处 DIFF（`f9-empty-block-comments.js`） |
| safety | `node csharp/tools/run-safety-suite.mjs` | 96 旗标 95/96，失败集合 ⊆ 基线 |
| 新夹具 vs Go | `empty-lists`（14 形态）、`catch-korean/ck2` | 逐字节全等 |
| VS Code | `probe/vscode-diff3.mjs` + `probe/vscode-count.mjs` | 287 → 204 |

## 7 未决与下一步

1. A2 修复（§4 悬点先解），预期收益最大：204 项里绝大多数属此族。
2. 注释缩进 5 项（korean.js 类双输出/丢弃 + 4 处缩进量）。
3. `arrvar` 的 `];` 闭括号换行（非注释，独立小项）。
4. 诊断族：族 1 `never`（11，需真实文件裁剪）、自引用初始化 12、mock 变体 16。