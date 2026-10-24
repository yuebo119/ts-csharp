# r63：W3-3（枚举器与物化瘦身）+ LiteralShape 核心设计定稿

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-25 |
| 轮次 | r63（W3-3 发布 + 核心设计文档） |
| 提交 | 8dff569（代码）+ 本报告与设计文档 |
| 状态 | W3-3 已发布；核心设计 `docs/csharp-perf-plan-r63-literalshape.md` 定稿待实施 |

## 1. W3-3：SymbolTable 结构枚举器 + ObjectAsync 双趟直填（已发布）

- **SymbolTable 模式化 struct 枚举器**：旧 `GetEnumerator()` 返回接口（Dictionary 路径装箱结构枚举器、小表路径跑编译器迭代器，每 foreach 一分配）。新普通 struct（async 循环跨 await 不能用 ref struct），Dictionary 路径内嵌其结构枚举器、小表路径索引循环；接口枚举转显式实现。16 处直类型 foreach 自动零分配。
- **ObjectAsync 双趟直填**：`List<Symbol>(count)` + `ToArray()`（≈128 B/字面量）改计数趟 + 直填趟（NamedAsync 是确定性旗标过滤，双调用安全），`Array.Sort` 沿用 TypeOrder 全序。
- 附带核查：census 的 `AddRange` 站点在现行代码上**已免费**（`SymbolDeclarations` 空表 + 单声明走 `Length==0 → return nodes` 的引用共享路径），从待办划掉。

## 2. 验证

| 项 | 结果 |
| --- | --- |
| 构建 / 逐字节 / safety / architecture | 0/0、BYTECHECK-OK（对 r61-base 链传递）、95/96 ⊆ 基线、OK |
| 确定性分配（JIT ck1 medium 3 run） | 进程 73,179,592 → **72,960,136（−219,456 B）**；own objectType 639,072 → **417,792（−34.6%）** |
| 隔离巨文件批次 | 15 对 **1.001**（无 r27 布局回退） |
| 墙钟（medium/ck1/declarations） | 0.984/0.997/0.996，噪声带内不宣告 |

## 3. LiteralShape 核心设计定稿（含一次关键自纠）

设计文档成稿过程中用分配算术自纠了一处会浪费整期的错误：**注解声明字面量在 assignability 检查时必然触发成员解析**（membersTable own 759,208 ÷ 1536 ≈ 490 B/个，逐字面量吻合），因此"延迟物化"对 medium 节省为零；真实收益路径是**形状直读 assignability**（表3 纪律下过隔离批次）。修正后的分期：期 A = 形状前置分派（带属性名节点引用保诊断字节等价）、期 B = 加宽/联合接线、期 C = 全形覆盖。三个钉子（过量属性节点、可选位、类型同源）已列入 §3.5。

## 4. W3 累计账

| 批次 | 进程分配（JIT ck1 medium） | 累计 |
| --- | ---: | ---: |
| 基线（r58 前） | 73,873,512 | — |
| r61（闭包+seen） | 73,373,440 | −0.68% |
| r62（ArrayLiterals 闭包） | 73,179,592 | −0.94% |
| r63（枚举器+物化瘦身） | 72,960,136 | **−1.24%** |

墙钟：全部在伪差地板内，不宣告（按弹性 1:4.2 折算累计约 −0.3%）。期 A 落地后进入可宣告区间（预期再 −3~4% 分配 ≈ −1% 墙钟）。
