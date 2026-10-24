# r61：W3 首期（对象字面量外围双站点）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-25 |
| 轮次 | r61（W3-1） |
| 主题 | 字面量形状结构体化第一期：census 表前两个外围站点 |
| 提交 | f535a7f（ObjectLiterals + ExpressionContexts，-w 真实变更 52+/3−） |
| 状态 | 已发布（确定性分配证据；墙钟不宣告） |

## 1. 立项与选点

用户裁决 W3 立项（r60 §7）。W3 契约（r35 §7 移交① + 方案 §4.W3 census 表）：`LiteralShape` 栈形状 + 逃逸判定 + 闭包显示类消除 + 每属性 Symbol/LinkStore 融合；隔离巨文件批次强制（r27 纪律）。

首期选 census 表中风险最低的两个外围站点（核心 LiteralShape 与 Symbol/LinkStore 融合留后续期）：

| 站点 | census 记载 | 实施 |
| --- | --- | --- |
| `CheckCoreAsync` 的 `CachedAsync(node, async () => …)` 闭包 | 显示类 + 委托，每字面量 2 对象 | `ExpressionContexts.EnterCachedAsync` 帧结构（非委托形式的 CachedAsync，`await using` 保持同一 LIFO 弹栈语义）+ lambda 体提为显式参数方法 `CreateLiteralAsync`（零捕获） |
| `GrammarAsync` 的 `seen` 字典 | 每字面量 1 字典 | 实例级 `seenScratch` LIFO 池（计算属性名表达式会重入 checker，嵌套字面量各自租用；抛异常路径不归还即自愈） |

`CachedFrame` 为 `readonly struct : IAsyncDisposable`（约束调用无装箱），`DisposeAsync` 弹栈与原 `finally` 逐字等价。ArrayLiterals 的同型闭包（`ArrayLiterals.cs:29`）未动，留下一期。

## 2. 验证

| 门禁 | 结果 |
| --- | --- |
| Release 构建 | 0 警告 0 错误 |
| 逐字节（8 夹具，含 errdense 5000 行诊断与 noEmit 文件列表） | BYTECHECK-OK（r61-base == r61-new3） |
| safety 96 旗标 | 95/96 ⊆ 基线（唯一失败为基线内 npm-process） |
| architecture-check | OK（177 边 / 328 public） |
| **隔离巨文件批次**（r27 纪律） | huge-file 15 对 **0.990**（无布局回退） |
| 墙钟配对（AOT 15 对） | medium 0.967 / ck1 0.987 / declarations 1.001，均在 2.4% 伪差地板内，**不宣告** |

## 3. 确定性分配（JIT 同形态 ck1 medium，3 run 带宽 <0.07%）

| 指标 | base | W3-1 | Δ |
| --- | ---: | ---: | ---: |
| own objectLiteral | 1,856,000 | **1,352,488** | **−27.1%** |
| CLR 进程总量 | 73,873,512 | **73,373,440** | **−0.68%** |

S3 因子隔离（单因子回退实测）：seen 池单独 **−401,320 B**（≈261 B/字面量），闭包修复单独 **−102,192 B**（≈67 B/字面量），各自独立可测、必要性双向确认。

## 4. 下一期（W3-2 候选，按普查序）

1. **每属性 Symbol/LinkStore 融合**（own objectPropertyBook 1,383,720 = 300 B/属性，census"每属性 2 对象"）：需要 Symbol 布局或 LinkStore 读路径的单点改造，r27 布局敏感先例强制隔离批次。
2. **ArrayLiterals 同型闭包**（`ArrayLiterals.cs:29`）：直接复用 `EnterCachedAsync`。
3. **LiteralShape 核心与逃逸判定**（own objectType 639,072 物化 + mutable 族）：多会话主攻。
4. `AddRange` 站点受 r32 表2「NodeList 双分配是设计下限」约束，不动。

## 5. 边界

真实工程侧字面量族占比 7.7%（r35 普查），本批收益集中在 medium/huge-file 夹具族；对 tsc7-cs 横评比值的影响预计 <0.5%，待 AB4 全量批次落盘后核对。
