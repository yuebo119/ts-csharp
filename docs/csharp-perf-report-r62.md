# r62：W3-2（ArrayLiterals 闭包 + Symbol/LinkStore 融合设计裁决）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-25 |
| 轮次 | r62（W3-2a 发布 / W3-2b 裁决并入核心） |
| 提交 | 777a622 |
| 状态 | W3-2a 已发布（确定性分配）；W3-2b 维持待勘、并入 LiteralShape 核心 |

## 1. W3-2a：ArrayLiterals 闭包（已发布）

`ArrayLiterals.CheckAsync`（`ArrayLiterals.cs:29` 表达式体的 `CachedAsync(node, async () => …)`）提为 `EnterCachedAsync` 帧 + 显式参数方法 `CreateArrayLiteralAsync`，与 r61 的 ObjectLiterals 变换完全同型。

- 确定性分配（JIT ck1 medium，3 run）：进程 73,373,440 → **73,179,592（−193,848 B）**，与 1536 个数组字面量 ×（显示类 + 委托 ≈126 B）的预测吻合。
- W3 累计对基线（r58 前态）：own objectLiteral −27.1%，进程 **−0.94%**。
- 门禁：0/0；BYTECHECK-OK（对 r61-base，与 r61 全等传递有效）；safety 95/96 ⊆ 基线；ARCHITECTURE-OK；隔离巨文件 15 对 **0.989**；medium/ck1/declarations 墙钟 1.010/0.999/1.008 均在伪差地板内不宣告。

## 2. W3-2b：每属性 Symbol/LinkStore 融合设计裁决（并入核心，不独立实施）

读码结论（`Binding/Symbol.cs`、`Checking/Links.cs`、objectPropertyBook 1,383,720 B = 300 B/属性 ÷ 4608 属性）：

- **成分**：`new Symbol`（~96 B，sealed，8 字段 + id）+ `ValueSymbolLinks`（~72 B，7 字段）+ LinkStore 字典摊销 + `DeclarationList.AddRange` 数组（r32 表2 钉死不动）。三项都是**逃逸对象**（symbol 进成员表、links 进按 checker 存活的字典、后续被 symbolTypesGet 读取），无池化通道。
- **两条融合路径都不可控**：①Symbol 加 inline 字段（ResolvedType/Target/NameType）= 最热对象全体 +24 B 且触碰 r27 布局敏感面；②开密封出 `TransientPropertySymbol` 子类 = `Values.TryGet/Get` 的读点散布全 checker（SymbolTypes/Relations/HasResolvedProperty 等），每读点都要加分支，爆炸半径与收益不成比例。
- **裁决**：融合的正确载体是 **LiteralShape 核心**——对不逃逸的字面量根本不创建 transient Symbol 与 ValueSymbolLinks（栈形状直接对上下文类型做结构检查），届时该站点自然消失。独立做融合是在要被拆除的墙上抹灰。

## 3. W3 剩余结构与移交

| 项 | 状态 |
| --- | --- |
| 闭包显示类消除（ObjectLiterals + ArrayLiterals） | **已发布**（r61/r62） |
| seen 字典 LIFO 池 | **已发布**（r61） |
| 每属性 Symbol/LinkStore 融合 | **并入 LiteralShape 核心**（本报告 §2 裁决） |
| `AddRange` 站点 | r32 表2 约束，不动 |
| **LiteralShape 栈形状 + 逃逸判定**（objectType 0.64 MB 物化 + mutable 族 2.5 MB + 上述融合站点） | **唯一剩余主攻**，多会话；设计输入：census 表、本报告 §2 的逃逸对象清单、弹性锚 medium 1:4.2 |

弹性换算更新：已兑现 −0.94% 进程分配（外围），核心兑现后 medium 分配目标 −30% 不变。
