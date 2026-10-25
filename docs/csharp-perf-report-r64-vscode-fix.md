# r64：VS Code 负载暴露问题的修复（emit 注释爆炸 + 游标单调化）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-25 |
| 提交 | f37a901（`Emission/SyntaxPrinter.Comments.cs`，46+/4−） |
| 状态 | 已发布；§3 三类残留差异与检查器诊断差异另立项 |

## 1. 问题与复现

VS Code 全量编译（10,814 文件）时本仓 emit 产物 5.85 GB（参考 174 MB），单文件膨胀到 92 万行：文件头版权注释被反复拼接进每个生成 token 之间（`(require/*版权*/("./b.js"))`）。

最小复现（`built/perf-cross/probe/vscode-repro/`，8 形态夹具）：**文件头注释块 + 空行 + import 声明**。触发链：

1. 注释块与首语句隔 ≥2 行 → `DetachedComments(0)` 输出注释并压入消费栈；
2. CJS/nodenext 变换生成的合成节点 **Pos=0**（`NodeFactory` 默认），其 token 层注释查询走 `LeadingComments(0)`；
3. detached 栈被弹出一次后不再消费，后续每个 pos=0 的合成 token 都从 0 重扫头注释并再输出一遍（28 次/文件，O(合成 token 数)）。

## 2. 修复（`SyntaxPrinter.Comments.cs`）

- **`headerCommentEnd`**：position 0 的注释查询不再重新从 0 扫，而是从该文件最后一次已输出的头注释末端继续（`ResumePosition`）。这样既消除重复，又保留头注释之后、首语句之上紧贴的行注释（初版"一发即拦"曾丢失 VS Code 的 `// Delete VSCODE_CWD…`，改为推进语义后恢复）。
- **`commentCursor`**：全文件单调注释游标，在唯一输出出口 `Comments()` 推进；trailing 与 leading 对同一区间的双查询不再重复输出。

## 3. 验证

| 项 | 结果 |
| --- | --- |
| 最小形态（8 种）与 Go 逐字节 | **8/8 BYTES-EQUAL** |
| 8 夹具逐字节门禁 | BYTECHECK-OK（无回归） |
| safety / architecture | 95/96 ⊆ 基线 / OK |
| VS Code 全量 emit（r64 AOT） | **174.37 MB**（Go 174.35 MB，爆炸消除）；路径结构、文件数 10,818 一致 |
| 与 Go 逐文件哈希 | 仍有 **371 文件差异**（三类注释定位缺陷，见下） |

### 残留差异三类（抽样已定位，另立项）

1. **数组元素 trailing 行注释丢失**（`'input', // Allow inputs…`；`// has been dropped from the w3c spec`）；
2. **变换后 leading 注释错位**（`export async function requestUsbDevice\n// https://wicg.github.io/webusb/\n(options)`，注释插入函数名与参数之间）；
3. **catch 块注释双挂**（`catch { /* ignore */ /* ignore */ }`，transform 同时挂 leading+trailing）。

三者同属"变换重建节点的注释归属/位置"缺陷族，需对 estransform 与 CommonJS 变换的节点重建补精确 CommentRange，属打印器注释子系统的独立轮次。

### 检查器面（未动，独立待办）

VS Code 全量诊断：Go/tsrs 73 行（逐字节相等）、tsc7-cs 75 行、本仓 298 行（含 TS2352 等特有报错）。逐条归因待后续轮。

## 4. 复现命令

```sh
node csharp/built/perf-cross/probe/vscode-repro/shapes.mjs   # 形态探测（爆炸）
node csharp/built/perf-cross/probe/vscode-repro/verify.mjs  # 8 形态 × Go/本仓逐字节
node csharp/built/perf-cross/probe/vscode-diff.mjs           # VS Code 全量产逐文件差集
```