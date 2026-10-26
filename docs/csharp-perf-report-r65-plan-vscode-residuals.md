# r65 立项：VS Code 残留问题的归因与修复方案（三类注释缺陷 + 诊断根因族）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-25 |
| 状态 | §2（诊断根因族）**已实施发布**（提交 da4e450）：VS Code 诊断 298→49；§1 A1（数组元素 trailing 注释）**已实施发布**（提交 dddb36b）：VS Code 产物差异 371→288；§1 A2/A3 待实施 |

## 0.1 A1 实施结果（2026-10-25，提交 dddb36b）

三处改动（`SyntaxPrinter.Nodes.cs`）：①元素间注释移到换行**之前**输出（参考顺序：逗号、注释、换行）；②查询位置用元素的含 trivia `Pos`（**实证修正**：本仓节点 Pos 本就含前导 trivia，注释紧随其后，此前误判为"查询在逗号前扫不到"）；③列表末尾 trailing 注释按**尾逗号**分流（无尾逗号时参考实现把闭括号贴最后元素并丢弃该注释）。

| 指标 | 修复前 | 修复后 |
| --- | ---: | ---: |
| VS Code 产物逐文件差异 | 371 | **288** |
| `probe/comment-cases/arr2` 对 Go 差异点 | 4 处 | **0（逐字节全等）** |
| 门禁 | — | 9 夹具 BYTECHECK-OK（comment-shapes 新增 f8 数组注释形态，与 Go 20 产物逐字节核对后入库）、safety ⊆ 基线、隔离巨文件 1.005 |

未覆盖的相邻形态：`arrvar` 的 `2\n];`（无尾逗号闭括号换行，非注释类）与**对象/参数列表的同类 trailing 注释**（`SyntaxPrinter.Nodes.cs` 另有 3 处 ListComment 调用点）待同步。

## 0.2 后续两次单点尝试均恶化并回退（2026-10-25，代码已回退，树 = dddb36b）

| 尝试 | 改动 | VS Code 差异 | 处置 |
| --- | --- | ---: | --- |
| A3 双挂去重 | 三个注释入口的 position 加 `commentCursor` 下界（拦 trailing/leading 对同一注释的双输出） | 288 → **357** | 回退：下界在 leading 上拦掉了合法输出 |
| 闭括号贴元素 | 多行无尾逗号时跳过 `]` 前的换行（对齐 arrvar 观测） | 288 → **3664** | 回退：该形态在 VS Code 极常见且原行为与 Go 一致，arrvar 的贴合疑与"最后元素带行注释"耦合 |

**结论（两坑的共同机制）**：注释输出是"位置查询、抑制标志、游标推进"的**联合决策**（Go 里集中在 `getCommentRange` + `emitComments` 少数函数），本仓把这些决策散在多个入口，任何单入口推进/抑制都会在别的形态上反向恶化（A2 回退 371→1145、A3 357、bracket 3664 三个实测点）。**A2/A3 与 korean.js 类残例必须成组重构**（整函数对齐含抑制分支），不能单点修；A1 之所以成功，是因为它改的是列表路径内部的顺序与语义（局部、逐字节可证）。

## 0.3 map.js 的 computed key temp 位置（已实施，提交 4ecae6c）

`vs/base/common/map.js`：本仓曾输出 `[(_c = Symbol.toStringTag, Symbol.iterator)]()`，Go 为 `[Symbol.iterator]()`。**机制**：Go 同文件也生成 temp（`_a`/`_b`/`_c` 文件级编号），差异在**发给了哪个 computed key**：

| 位置 | 源码形态 | Go | 本仓（修复前） |
| --- | --- | --- | --- |
| `ResourceMap` 类 | 字段 `readonly [Symbol.toStringTag] = 'ResourceMap'` | 类体首个方法处 flush：`*[(_a = Symbol.toStringTag, Symbol.iterator)]()` | 同（一致） |
| `LinkedMap.keys()` 方法内 | **对象字面量** `{ [Symbol.iterator]() {...} }` | 无 temp | **错发 `_c`** |
| `LinkedMap` 类 | 字段 `[Symbol.toStringTag] = 'LinkedMap'` | 类体方法处 flush `_c` | **漏发**（对象字面量处已消耗） |

**真因**：对象字面量成员同样以 `MethodDeclaration` 形态被 class-fields walk 访问（`classElement` 被设成该成员），`ComputedNameAsync` 的 flush 只做身份比较，于是 pending 求值表达式内联进了方法体内对象字面量的 computed name。**修法**：flush 需同时满足 `name 的父 == classElement` 且 `classElement 的父是 Class(Declaration|Expression)`。

**验证**：`probe/computed-keys`（扩展为真实 map.ts 形态）与 Go 逐字节全等；VS Code 同批对比 **286→285**（唯一固定项即 map.js，零回归）；两次并行 emit 输出逐字节相同（确定性复核）；9 夹具 BYTECHECK-OK、safety ⊆ 基线、隔离巨文件批次 15 对 1.003。

> 计数口径注：286/287 的读数差来自比较目录不同批（不同时间生成的 Go/C# 输出目录），同批对比（`det-a1` vs `det-a`，同一 Go 输出）的 286→285 是唯一有效读数。

## 0.6 注释成组重构的第三轮尝试（2026-10-25，三个负结果，全部回退）

本轮对注释成组重构做了三组实验，全部实测后回退，树保持在 4ecae6c（map 修复）：

| 尝试 | 内容 | 实测 | 处置 |
| --- | --- | --- | --- |
| getCommentRange 三条件 | NoComments 抑制 + synthesized 沿 original 回退 + 显式 range 优先 | A3 catch 双挂**未修**（双挂不经 range 查询）；jsdoc-param 出现 JSDoc 重复（参数声明与生成的赋值语句双重输出） | 回退 |
| 静态字段降级门控 | 仅初始化器含 this/super 才生成静态块 | **前提被同配置复核推翻**：Go 在 useDefineForClassFields:false 下对静态字段**一律**降级为静态块；早先"Go 保留原生字段"的读数来自旧配置产物（夹具目录污染重演） | 回退 |
| 参数属性语句 NoComments | 生成的 `this.x = x` 语句设 NoComments | JSDoc 重复仍在（源头不在此语句） | 回退 |

**下一步的正道（修正后的方案）**：注释成组重构必须"注入点 + 查询"成套对齐——先在 transform 侧枚举 Go 与本仓的 `EmitFlags.NoComments`/`SetCommentRange` 注入点差异（Go 的 class-fields/ES transforms 对生成语句普遍设 NoComments，本仓多处缺失），再同步对齐 `getCommentRange` 的三条件；两者缺一都会在另一侧形态上恶化（本轮 1145/357/3664/357 与 A3 未修共五个实测点）。

**夹具沉淀（`built/perf-cross/probe/comment-cases/`，均同配置双编译器生成）**：`arr2`（A1 正样本，全等）、`catch-korean`（A3 双挂稳定复现，两种 catch 形态）、`jsdoc-param`（参数属性 JSDoc 重复，需 useDefineForClassFields:false）、`computed-keys`（map 修复正样本，全等）。四者可直接作为下一轮的行为差分基准；入 gate 前需逐字节与 Go 全等。

- **arrays.js 的 JSDoc 重复已随 A1 修复消失**：A1 之后该文件与 Go 逐字节全等（三向 `diff` 复核：并行 vs Go、ck1 vs Go、并行 vs ck1 全部为 0）。
- **撤回"并发污染"假设**：曾观察到 arrays.js 在单线程/ck1 下与 Go 全等、并行下差异，据此提出"多 checker 并行 emit 跨文件污染"。复核发现比较基准 `vscode-r64-out` 是**被回退实验版（bracket 3664 那次）的旧产物**，目录未刷新；用当前二进制重跑后 `concurrent-only = 0`，286 处差异全部"单/并行同现"。**教训**：行为差分脚本的输出目录必须每次重跑或带版本标签。
- **真实文件裁剪的交叉证据**：把 `arrays.ts` 整文件（949 行）+ 4 个依赖桩拷入夹具（`probe/arrays-real`），单文件下与 Go 全等，与上一条相互印证。
- **当前 286 处差异的地形**：全部为单文件逻辑类。已定位：`map.js`（§0.3）、`deviceAccess.js`（A2 变换后注释归属）；未定位：`mainImpl.js`（首差在 `perf.mark` 段落）、`korean.js`（`// ㅎ` 双输出，A3 族）。

## 0. 实施结果（2026-10-25，提交 da4e450）

**§2 诊断根因族已修复**：按本文件 §2 的"两步分层"实现——①`MappedMembers.cs` 映射成员继承 `original.ValueDeclaration + Parent`（access-modifier 查询要求两者齐备才读声明修饰符）；②`IsReadonly`（`Checker.Property.cs:115`）对 `CheckFlags.Mapped` 成员跳过声明分支（readonly 在成员创建时已烘焙进 `CheckFlags.Readonly`；等价于 Go 中 VD=null 使声明分支自然落空）。

| 指标 | 修复前 | 修复后 | Go 基准 |
| --- | ---: | ---: | ---: |
| VS Code noEmit 诊断总数 | 298 | **49** | 10 |
| 多报（超集） | 288 | **39** | — |
| 漏报 | 0 | **0** | — |
| TS2352 / TS2345 / TS2540 | 12 / 73 / 244 | **0 / 20 / 1** | 0/7/0 |

门禁：0/0、9 夹具 BYTECHECK-OK（产物逐字节不变）、safety 96 旗标 ⊆ 基线（关系相关旗标不越界）、ARCHITECTURE-OK、隔离巨文件批次 15 对 **1.006**（表3 纪律）。最小复现 `probe/partial` 两编译器一致。

**剩余 39 条超集（已三族归因，另立项）**：

| 族 | 条数 | 样本（本仓独有） | 形态结论 |
| --- | ---: | --- | --- |
| never 收敛 | 11 | `commandDetectionCapability.ts` TS2339/TS2322/TS2358：`Property 'preHandleResize' does not exist on type 'never'`、`'UnixPtyHeuristics' is not assignable to 'never'` | 形态收窄至 `this._h = register(new Holder(new Unix()))` 的多层推断链（字段声明 `Holder<IPtyHeuristics>` + 构造器赋值）；简化复现（单/双泛型 + 字段初始化器 `new Mutable<T>()`）两边一致未复现，需真实文件链继续裁剪 |
| 自引用初始化 | 12 | TS7022/7023/7024/7006：`'response' implicitly has type 'any' … referenced directly or indirectly in its own initializer`（pullRequestQueryService.ts:273/540、chatWidget.ts:567/3452） | 本仓对自引用初始化推断的循环检测提前收敛为 any；Go 能收敛 |
| mock 变体关系 | 16 | TS2345×13（chat test 的 mock 参数）、TS2741（`SinonSpiedInstance` 缺属性）、TS2420（`Partial<AbstractProblemCollector>` 不实现） | test 文件 mock 对象的关系判定 |

### A2 实测修正（2026-10-25，代码已回退）

按"`GetCommentRange` 沿 Original 链回退"实施后（`EmitContext.cs` 临时改动）：arr2 最小案例无改善，**VS Code 差异从 371 恶化到 1145**（新差异样本 `arrays.js` JSDoc 重复出现在方法体内）。原因：本仓的注释抑制（EmitFlags.NoComments/NoLeadingComments）与 Go 的 `getCommentRange` 是**同一个函数的完整语义**（Go 的实现在 synthesized/NoComments/original 三个条件下联合决策），单独补 original 回退绕过了抑制条件、放大了输出。

**修正后的 A2 方案**：整函数对齐 Go 的 `getCommentRange`（含 `EmitFlags.NoComments` 抑制分支与 synthesized 判定），而不是只加回退；实施前先补 `arrays.js` 形态（JSDoc + 匿名类方法）进 comment-shapes 夹具作为回归样本。

## 0. 本轮已完成（提交 695bd6a）

`comment-shapes` 夹具入逐字节门禁族（`perf-fixtures.mjs` 生成 + `perf-verify.mjs` specs），覆盖 r64 爆炸形态（文件头注释 + 空行 + import、双头、30 import、JSDoc、行注释、import 间注释、bare/type import）。基线 label `r64-gate`，与 Go 参考产物 18 文件逐字节核对全等后入库。

## 1. 残留 A：三类注释缺陷（371/10,818 文件，全部为位置语义差异）

### A1 数组元素 trailing 行注释（最小复现：`probe/comment-cases/arr2`）

| 源 | Go 输出 | 本仓输出 |
| --- | --- | --- |
| `'input', // Allow inputs…` | 注释在逗号后同行 | **丢失** |
| `1, // one` | 同行 | 掉到下一行（`1,\n // one`） |
| `[0,1,'IntlHash',0], // …` | 同行 | 丢失 |

**取证**（TSHARP_TRACE_TRAILING 探针）：66 次 `TrailingComments` 调用中 60 次 `pos=-1`（变换重建节点的 CommentRange 未传播）；仅有的真实位置调用（如内层数组 pos=80）也扫不到注释——本仓的查询位置在**逗号之前**，`ScanCommentRanges(trailing)` 遇 `,` 即 break，而 Go 在逗号**之后**查询。字面量元素走 token 层打印（不建 node state），没有 trailing 查询通道。

**方案**：对齐 Go printer.go `emitTrailingCommentsOfPosition` 的调用时序（列表项打印 = 元素 → 逗号 → trailing 查询），并让 token 层可携带 trailing 查询位置（`Part.CommentPosition` 已具备字段，缺的是字面量打印路径的挂接）。

### A2 变换后 leading 注释错位（样本 `deviceAccess.js`）

`export async function requestUsbDevice\n// https://wicg.github.io/webusb/\n(options)`：注释应在函数声明前，实际插到函数名与参数之间。

**取证**：同族根因——estransform 重建的函数声明节点与参数列表的 CommentRange 未传播（`EmitContext.Clone` 虽保留 Pos/End，但**新建**节点走 `Factory.New*` 无位置、且 `SyntaxRewriter.generated.cs` 中 `Context.Clone` 路径 0 处调用 `SetOriginal`），注释查询命中错误 token。

**方案**：在 `SyntaxRewriter` 的更新出口统一 `SetOriginal(clone, node)`，`EmitContext.GetCommentRange/GetSourceMapRange` 对无显式范围的节点沿 Original 链回退取范围（Go 的 `setTextRange/setOriginalNode` 契约的集中实现）；个别新建节点由变换显式 `CopyRange`。

### A3 catch 块注释双挂（样本 `bootstrap-esm.js`：`catch { /* ignore */ /* ignore */ }`）

走 `context.LeadingComments(node)` / `TrailingComments(node)` 的 SyntheticComment 路径，不经 `Comments()` 游标，故 `commentCursor` 无法去重。

**方案**：找到把同一 `/* ignore */` 同时挂到 catch 块 leading 与 trailing 的变换点（预期在 estransform 的 downlevel/块搬运），按 Go 仅挂一侧；或在 `SyntheticComment` 输出前置同节点双挂去重。

### A 验收

每类修后：`vscode-diff.mjs` 差异文件数下降（当前 371）；`perf-verify` 全绿；三类最小形态加入 comment-shapes 夹具。

## 2. 残留 B：诊断差异（本仓 114 条 vs Go 10 条，noEmit 口径）

**归因结论：单一根因族 = 映射类型（Partial/Required）成员的 private/protected 修饰符判定丢失。**

- 量化：本仓是 Go 的**严格超集**（多报 104、漏报 0）；分布 TS2345 73 / TS2352 12 / TS2322 5 / TS7022-24 9 / 其他 5；**集中于 test 文件**（mocha 类型场景）与非测试个位数。
- **最小复现**（`probe/partial`）：
  ```ts
  class C { private _x = 1; }
  declare const t: C;
  const p: Partial<C> = t;   // Go: 无错误；本仓: TS2322 "Property '_x' is private in type 'C' but not in 'Partial<C>'"
  const q = t as Partial<C>; // 同上 TS2352
  ```
- 定位：`ObjectRelations.cs:265-267` 以 `CheckFlags.ContainsPrivate` 判定；映射成员（`MappedMembers.cs:242`）不带该位、无 ValueDeclaration（Go 参考同样不设），差异在两处判定语义：
  - Go `getDeclarationModifierFlagsFromSymbolEx`（`utilities.go:760`）对无声明符号返回 `ModifierFlagsNone`，本仓 `AccessFlags`（`Checker.Property.cs:145`）返回 **publicFlag**；
  - Go 的关系侧 private 判定走 ModifierFlags 语义，本仓走 CheckFlags 位（Go 仅在 union/intersection 合成时设该位，`checker.go:21858`）。

**候选修法（按风险排序）**：①映射成员继承 `original.ValueDeclaration/Parent`（一行级，使 AccessFlags 走声明分支，与 source 同声明 → 与 Go 行为一致）；②`AccessFlags` 对齐 Go 的"无声明 → 无修饰符"语义；③关系判定改 ModifierFlags。①先试，逐条对照最小复现与 VS Code 差异数。

### B 验收

最小复现两编译器输出一致；VS Code 全量诊断条数与 Go 同量级（10±2）；`perf-verify`/safety 全绿；`checker-algebra`/关系相关 safety 旗标不越界（触碰关系链路，按表3 过隔离巨文件批次）。

### B 实验矩阵（2026-10-25 实测，代码已回退，树 = r64-gate）

| 变体（`MappedMembers.cs` original 块） | 最小复现 | VS Code noEmit 分布 |
| --- | --- | --- |
| 无（原状） | TS2322 报 | TS2352 12 / TS2345 73 / TS2540 **0** |
| 继承 `ValueDeclaration` | 仍报 | TS2352 11 / TS2345 77 / TS2540 **244** |
| 继承 `Parent` | 仍报 | —（最小复现未过） |
| **继承两者** | **不报（与 Go 一致）** | TS2352 **0** / TS2345 20 / TS2540 **244** |

判据：**Go 与 tsrs 在 VS Code noEmit 下 TS2540 均为 0**（tsrs 诊断 10 条与 Go 逐字节同集）→ 244 条 TS2540 是本仓特有错误，继承 VD 是错误方向。

机制结论（下一步实现的精确靶点）：本仓把**两种判定混在一处**——
1. `AccessFlags`（`Checker.Property.cs:145-153`）在 `ValueDeclaration != null && Parent is Class` 时读**声明修饰符**（private/protected）；映射成员要判对 private 就必须两者都继承（上表第三、四行）。
2. `IsReadonly`（`Checker.Property.cs:115-126`）第 2 分支同样读 `ValueDeclaration` 的 `readonly` 修饰符——继承 VD 后映射成员**被误判 readonly**（244 条 TS2540）。
3. Go 参考把两者分开：access modifier 走 `getDeclarationModifierFlagsFromSymbol`（relater.go:4306 消费），readonly 只走 `CheckFlags.Readonly`（映射成员在创建时经 `isReadonlySymbol(modifiersProp)` 就已定好，`Checker.Property.cs` 的映射创建路径 `MappedMembers.cs:236-237` 同样如此）。

**正确修法（替代一行级方案）**：让 `IsReadonly` 对 `CheckFlags.Mapped` 的成员**只读 CheckFlags.Readonly 位**（不落声明分支），`AccessFlags` 保持声明路径并为映射成员继承 VD+Parent——即两条路径按 Go 的语义分层。实施顺序：先加 `IsReadonly` 的 Mapped 早退（消 244 条），再加 AccessFlags 侧的继承（消 104 条）；两步各自单独过最小复现 + `perf-verify` + VS Code 计数。

## 3. 复现命令

```sh
# 三类注释
node csharp/built/perf-cross/probe/vscode-repro/shapes.mjs      # 爆炸形态回归
node csharp/built/perf-cross/probe/vscode-diff.mjs              # VS Code 全量产逐文件差集（当前 371）
# 诊断（导出在 probe/vscode-diags/）
cd C:/dev/GitHub/vscode && <bin> -p src --pretty false --noEmit > <out>
```