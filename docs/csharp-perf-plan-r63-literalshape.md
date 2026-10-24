# LiteralShape 核心设计（W3 主攻，r63 版）

> 状态：设计定稿待实施。输入：r35 方案 §W3、r62 §2 融合裁决、r63 逃逸分析。本文是 W3 核心的开工契约。

## 1. 目标与不变量

把「对象字面量检查 → 新鲜 ObjectType 物化 → 关系检查读成员」中的物化与逐属性簿记替换为栈形状 `LiteralShape`，仅当形状逃逸才物化。**不变量（全部硬约束）**：

- 产物逐字节等价（8 夹具门禁 + 全量 AB 逐对断言）；
- 诊断顺序与内容不变（errdense 5000 行在门禁内）；
- 关系调用链冻结（ledger 表3）：不改 `Relations`/`TypeRelations` 既有方法的签名与调用链；
- 隔离巨文件批次强制（r27）。

## 2. 逃逸矩阵（r63 读码结论，实施前复核）

新鲜字面量类型的去向，按调用上下文（`ObjectLiterals.CheckAsync` 的返回值流向）：

| 上下文 | 新鲜类型去向 | 形状可否不物化 |
| --- | --- | --- |
| 带注解声明 `const v: T = {...}` | CheckLiteralAssignableAsync(literal, T) 后被丢弃 | **可**（检查后即垃圾） |
| 无注解声明 `const v = {...}` | MutableAsync 加宽 → 加宽型进变量类型 | 加宽路径本身要读成员；物化不可避免但可延迟到加宽点 |
| 属性初始化器（带注解） | assignability 后丢弃 | **可** |
| 数组元素 / 实参 / return / spread | 进 union/签名检查/spread 合并 | 逃逸（进类型代数） |
| 上下文敏感推断（IntraExpressionSites） | 进推断上下文 | 逃逸 |
| 解构模式（patterns 字典） | 登记 | 逃逸 |
| `regular` 正则化（RegularAsync） | 缓存 | 逃逸 |
| 错误路径（spreadType==Error） | 返回 ErrorType | 无物化已发生（早退在物化前） |

关键观察（r63 修正，实施前必读）：**assignability 检查读成员走 `StructuredMembers.SetCoreAsync` → `ResolveAsync`，medium 夹具的每个注解声明字面量都会触发成员解析（membersTable own 759,208 ÷ 1536 字面量 ≈ 490 B/个，算术吻合）**。因此"延迟物化"对 medium 节省为零——物化只是被搬到第一次成员读。**唯一的真实收益路径是让 assignability 的读路径直接消费形状**（关系链表3 冻结区：新增前置分派属"触碰关系调用链"，须过隔离巨文件批次，非禁区的绝对禁止）。

## 3. 设计

### 3.1 形状与延迟物化（不新增关系链入口）

```csharp
// Checking/LiteralShapes.cs（新文件，per-checker 服务，仿 ObjectLiterals 构造注入）
internal sealed class LiteralShapes
{
    // 池化：names/types/flags 三缓冲按 checker 实例 LIFO（重入 = 嵌套字面量），容量 ≤16 栈上、更大堆租
    internal LiteralShapeRef Build(ObjectLiteralExpressionNode node, ...);  // 走属性检查循环，只填缓冲
}
```

新鲜类型仍由 `CreateAsync` 创建（ObjectType 壳 + Members=null + `LiteralShape` 引用字段），**属性 Symbol/ValueSymbolLinks/SymbolTable 只在第一次成员解析时物化**（`StructuredMembers.ResolveAsync` 的形状分支：遍历形状 → 调 NamedAsync → 填 RentLists → Properties 数组）。这与 r62 §2 裁决一致：逃逸对象不是被"融合"而是被"推迟到确有消费者"。

### 3.2 逐上下文接线（改动面收敛在 4 个文件）

1. `ObjectLiterals.CreateLiteralAsync`：属性循环不再建 transient Symbol；产出 `ObjectType{ Shape }`。诊断位（patternContext 检查、spread override）需要的属性级信息在循环内即时判定（这些检查原本就读初始化器类型，不依赖 Symbol）。
2. `StructuredMembers.SetCoreAsync/ResolveAsync`：入口处 `if (type.Shape is { } shape) return ResolveShapeAsync(...)`（形状 → 属性数组，物化即回填 Members 并清 Shape，一次性）。
3. `TypeWidening/contexts.MutableAsync`：加宽新鲜字面量时强制物化（矩阵第 2 行）。
4. `TypeAlgebra.UnionAsync/spreads`：进联合/spread 合并前强制物化（矩阵逃逸行）。

### 3.3 风险与消解

| 风险 | 消解 |
| --- | --- |
| 形状成员与物化成员顺序/去重不一致 | 两处都走同一条 NamedAsync + TypeOrder 全序（r63 已把 ObjectAsync 收敛为双趟直填，形状分支复用同一骨架） |
| 别名/内部名（`InternalPrefix`）属性 | NamedAsync 已统一过滤，形状分支同源调用 |
| 嵌套字面量重入（属性值又是字面量） | 池三缓冲 LIFO（r61 seenScratch 同型） |
| 加宽/联合忘物化点漏一类 | 门禁抓字节差异；矩阵 2/逃逸行各只有 1-2 个入口点，逐个接线并在 safety 套件加一条"字面量进 union"用例 |
| AOT 布局扰动 | 隔离巨文件批次 + 分期发布（形状只覆盖 PropertyAssignment 无 spread/computed 的常见形先行） |

### 3.4 分期（r63 修正版）

- **期 A（真正的第一期）**：形状直读 assignability。形状缓冲加第三元（属性名节点引用，供过量属性/赋值错误的诊断定位），在 fresh 字面量进 `CheckLiteralAssignableAsync` 的单一入口前置形状比较分支：按插入序遍历 (name, type, optional)，逐属性对目标成员做关系判定（复用既有 `relations` 逐属性方法，不新增关系入口），全过后免物化。仅覆盖 `PropertyAssignment` 无 spread/computed 的形。命中的是 medium 的主路径（注解声明 + 属性初始化器），预期 own objectPropertyBook 1.38MB + membersTable 0.76MB + objectType 0.42MB 的大部分消失（≈ medium 进程 −3~4%）。**门禁前置：隔离巨文件批次（触碰关系调用链的表3 纪律）+ errdense 字节等价（诊断参数里的节点引用）**。
- **期 B**：无注解声明（加宽点强制物化或形状加宽）、数组元素进 union 的强制物化；`IntraExpressionSites` 逃逸接线。
- **期 C**：spread/computed/pattern 全形覆盖，删除旧循环；`regular`/`patterns` 字典逃逸点复核。

### 3.5 诊断字节等价的三个钉子（期 A 实施时逐一验证）

1. 过量属性错误（TS2322/TS2353）引用属性名节点 → 形状须带节点；
2. 可选性传播（destructuring/patternContext 的 Optional 位）在形状缓冲 flags 内；
3. 属性类型必须与物化路径算出的完全一致（同一 PropertyAsync 结果，形状只搬运不重算）。

## 4. 表3 关系链纪律（r63 修正）

期 A 在 `CheckLiteralAssignableAsync` 入口加形状前置分派属"触碰关系调用链"：按 ledger 表3，**每一步都必须过隔离巨文件批次**；不修改 `Relations`/`TypeRelations` 既有方法的签名与调用链（新增的是字面量入口的前置分支）。若期 B 发现联合内部需要形状直读，先做布局归因量具（r27 前置）再动 `Relations` 本体。延迟物化（§3.1/3.2 接线点 2）独立于关系链，可先行落地服务逃逸形。

## 5. 验收

- 确定性：medium ck1 进程分配每期 −3% 以上才发布（弹性 1:4.2 折算墙钟 −0.7%×期数）；
- 全量 AB 逐对字节断言 + errdense + safety ⊆ 基线 + 隔离巨文件批次；
- S3：回退形状分支（env 闸门或 stash）确认分配回升。
