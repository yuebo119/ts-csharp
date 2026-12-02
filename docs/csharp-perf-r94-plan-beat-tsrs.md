# r94：追平 tsrs 的优化方案

> **元数据** ｜ 类型: plan ｜ 日期: 2026-12-02 ｜ 轮次: r94-plan ｜ 主题: beat-tsrs
> 基线：r93 最终二进制，源码 `a66f05d`；对照 tsrs PGO 版；测量口径见 `docs/csharp-perf-method.md`。
> 目标不是继续堆微优化，而是先确认测量环境，再按“发射流水线、表示层、目标夹具”三条线推进。

## 1. 当前位置

r93 最终 21 负载对 tsrs PGO 的 geomean 为 **1.4189**，即本仓总体慢 **41.9%**；追平需要总体再降 **29.5%**。

| 分组 | 本仓/tsrs geomean | 主要差距 |
| --- | ---: | --- |
| 启动 3 项 | 1.2706 | 进程与镜像固定成本 |
| medium 7 项 | 1.5607 | 每文件检查与 emit 常数，checkers-1 最差 |
| tiny-files 3 项 | 1.1063 | 已接近，tiny-files-noemit CI 含 1.0 |
| project-references 6 项 | 1.4388 | 每工程固定成本 |
| 全部 21 项 | **1.4189** |  |

代表性数据：

| 负载 | 本仓 ms | tsrs ms | 本仓/tsrs | 本仓 RSS MiB | tsrs RSS MiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| version | 68.2 | 58.2 | 1.171 | 12.5 | 5.2 |
| medium | 153.6 | 109.8 | 1.399 | 89.0 | 28.4 |
| huge-file | 636.4 | 264.2 | 2.409，本仓更快 | 331.4 | 86.7 |
| medium-checkers-1 | 276.3 | 115.0 | 2.403 | 85.9 | 26.2 |
| project-references-clean | 197.8 | 156.8 | 1.262 | 27.1 | 16.2 |

结论：

1. 本仓在 `huge-file` 上明显领先，说明算法和 emit 结构不是全面落后。
2. 差距集中在单 checker、medium、project-references 和启动。
3. 峰值内存是 2～4 倍，表示层与每操作常数是主因。
4. r93 的五项优化只把对 r92 的 geomean 推到 0.9939，没有改变通用路径的每操作成本。

## 2. 根因排序

| 层 | 根因 | 证据 | 可行动性 |
| --- | --- | --- | --- |
| 表示层 | .NET 对象图、GC 引用、List/Dictionary 开销；tsrs 用 arena、紧凑节点、32 位句柄 | RSS 2～4 倍；tsrs 文档记录句柄减少 14%～15% 峰值内存 | 最高，但需原型 |
| emit 流水线 | print/write 仍占属主线程，checker-1 下串行常数大 | r91：Print 84 ms 对 tsrs 整个 Emit 24 ms | 高，C2 |
| 构建形态 | tsrs 有 PGO/BOLT，本仓 NativeAOT 无静态 PGO | PGO −13%～14% 指令，BOLT −2.7%～3.2% | 无法对等补齐 |
| 调度 | tsrs 动态 checker 数、import 局部性、重文件拆分 | ck1 2.403，ck2/4/8 逐级收敛 | 中，受既有否决约束 |
| 每操作常数 | 类型构造、关系比较、成员解析、联合归并 | r46/r49/r57 已定位关系族与每类型成本 | 中低，微优化边际小 |
| 启动 | 镜像、进程创建、lib 外置 | version 1.171 | 低，C7 已拿 6% |

## 3. 总体策略

采用三条线并行规划，但实施串行：

1. **先拿确定性收益**：C2 发射流水线，目标 ck1 和 medium。
2. **再做表示层原型**：只选一个类型子图，用 1～2 周证明能否拿到 10% 检查相位收益。
3. **最后补目标夹具**：C5/N5/N4 只有在对应重负载上证明命中率后才实施。

不做的事：

- 不再扫微优化清单。
- 不重开 N2、C1、C6、N8。
- 不通过增加 checker 数、GC 旋钮、work stealing 或静态 LPT 追短期数字。
- 不在没有原型数据前全仓 struct 化。

## 4. 阶段 0：测量复位（1～2 天）

### 目标

确认 r93 累计批中的 `medium-checkers-2/4` 负向 CI 是环境噪声还是真实回退，并建立安静窗口基线。

### 动作

1. 记录机器负载、外部进程 CPU 秒、控制组 p95。
2. 同二进制重跑 `medium-checkers-2/4`，15 对，两批独立。
3. 若控制组 p95 > 10%，只报告确定性计数，不判实际耗时。
4. 重新记录 r94 基线：Release、NativeAOT、10 夹具 bytecheck、96 flags safety、176 边、21 负载。

### 出口

- 控制组 p95 ≤ 10%，且 ck2/ck4 方向稳定，进入阶段 1。
- 仍不可判，则先修测量环境，不进入表示层重写。

## 5. 阶段 1：C2 跨文件 print 流水线（1～2 周）

### 目标

把已 transform 完成的 print/write 从属主 checker 线程移出，让属主继续处理下一文件。

### 设计

1. `FileEmitter` 拆成 transform 与 print 两段。
2. JS transform 完成后立即投递 print job。
3. declaration transform 完成后投递声明 print job，保持每文件 JS write 到声明 write 的顺序。
4. 有界 in-flight，限制队列长度和内存。
5. 每个 job 捕获诊断快照，不能执行时读取共享 `diagnostics`。
6. 所有 job flush 后按原 index 合并 `EmitResult` 与增量状态。
7. 取消或异常时等待已投递 job 退出，再回滚 snapshot。

### 开关与探针

- `TSHARP_PRINT_PIPELINE=inline|worker`。
- 统计 transform、print、write、队列等待、in-flight 峰值、RSS。
- 分别跑 ck1/2/4/8、medium、declarations、tiny-files、project-references。

### 通过条件

- ck1 的 `phase:emitTotal` 下降 ≥10%。
- 端到端两批 CI 排除 1.0。
- bytecheck、safety、增量 128 产物全过。
- 不增加峰值 RSS 超过 5%。

### 失败处置

- 只保留相位收益，不默认开启。
- 若诊断顺序或写入顺序无法稳定，停止该项，不做半成品。

## 6. 阶段 2：表示层原型（1～2 周）

### 目标

用最小可证伪原型回答：紧凑表示能否把检查相位实际耗时降 ≥10%。

### 候选子图

按优先级：

1. union/intersection 成员数组。
2. tuple 元素类型与 ElementInfo。
3. 关系缓存键与类型引用表。
4. AST 叶节点或打印器 Part 栈。

不建议第一步动 `Type` 基类，因为身份、惰性状态和诊断归属会同时变化。

### 原型形态

- 保持现有 `Type` 对象作为 facade，内部用 `TypeId` 或紧凑索引表。
- 每个 checker 独立 arena 或分段存储，不跨 checker 共享可变状态。
- 用 `Span`、`CollectionsMarshal`、`InlineArray`、`ArrayPool`，必要时 `Unsafe`，但不先上 32 位句柄。
- 旧实现保留 shadow，逐操作比较结果与顺序。

### 通过条件

- 目标子图的检查相位实际耗时下降 ≥10%，或确定性分配下降 ≥15% 且 RSS 不升。
- shadow 零不一致。
- 10 夹具逐字节、96 flags safety、架构公开面不增长。

### 失败处置

- 子图收益 <5%：停止该子图，换下一个。
- 连续两个子图失败：判定当前架构下表示层局部改造无空间，转完整设计评审，不再做零散 struct 化。

## 7. 阶段 3：完整表示层重写（条件启动，4～8 周）

只有阶段 2 至少一个子图达到 10% 才启动。

### 设计原则

1. 内部类型图改为紧凑节点表，公共 API 保留 facade。
2. 引用改为索引或句柄，所有权按 checker 隔离。
3. 关系缓存、联合缓存、诊断归属使用稳定身份。
4. 生命周期按 checker 或 program 作用域管理，不引入跨 checker 可变共享。
5. 先同步热路径，不强行把 async 调用链改成 `ref struct`。

### 分步

| 步骤 | 内容 | 通过条件 |
| --- | --- | --- |
| R1 | Type 元数据表与身份映射 | 类型计数、关系键、诊断顺序全等 |
| R2 | union/intersection/tuple 成员表 | 检查相位 ≥10%，shadow 零不一致 |
| R3 | Symbol 与成员表 | 成员解析、关系族不回退 |
| R4 | AST 热节点或打印部件 | emit 逐字节、RSS 不升 |
| R5 | 全量切换 | 21 负载 geomean ≤1.15，safety/bytecheck 全过 |

### 明确边界

- 不把 `Type` 直接改成 struct 继承体系，C# 不支持。
- 不把整个 checker 改成 `ref struct`，async 跨 await 不允许。
- 不引入跨 checker 共享可变类型层，r39/r40 与 tsrs 自己的 shared-type-layer 评估均已否决。
- 不接受只省对象头、却增加拷贝和间接寻址的“伪紧凑化”。

## 8. 阶段 4：目标夹具与剩余项（2～3 周）

| 项 | 先补夹具 | 实施条件 |
| --- | --- | --- |
| C5 module-specifier exports memo | exports-heavy 工程，重复 specifier 高 | 重复率 ≥20%，且 key 覆盖 conditions/mode |
| N5 声明 emit 死工作 | declaration-heavy，含 maps | 子项 profile ≥3% |
| N4 key-property 剪枝 | discriminant-heavy union | 候选属性解析占比 ≥10% |
| C8 clean 空诊断快路径 | clean/errdense 双胞胎 | clean 侧 ≥1 ms |

这些项合计预期个位数百分比，不能替代 C2 和表示层。

## 9. 阶段 5：收尾与复测（1 周）

1. 21 负载两批独立复测，控制组 p95 ≤10%。
2. 对 tsrs PGO 同批对照，记录分组 geomean。
3. 10 夹具 bytecheck、96 flags safety、架构、增量 128 产物。
4. 更新 r94 报告、perf-ledger、state。
5. 未达项逐条标注回退原因，不把未测项写成收益。

## 10. 目标与判定

| 节点 | 目标 | 判定 |
| --- | --- | --- |
| G0 | 测量环境可用 | 控制组 p95 ≤10% |
| G1 | C2 成立 | ck1 emit 相位 ≥10%，两批端到端 CI 排除 1.0 |
| G2 | 表示层原型成立 | 子图检查相位 ≥10%，shadow 零不一致 |
| G3 | 完整表示层成立 | 21 负载 geomean ≤1.15 |
| G4 | 追平 tsrs | 21 负载 geomean ≤1.05，关键分组 ≤1.0 |

现实预期：

- C2 单独可拿 1%～3% 总体，ck1 5%～10%。
- 表示层原型可拿 2%～5% 总体。
- 完整表示层是唯一有机会把 1.4189 拉到 1.05 附近的路径，但不保证成功。
- NativeAOT 无静态 PGO，tsrs 的构建优势无法对等补齐，必须由表示层收益覆盖。

## 11. 风险

| 风险 | 影响 | 对策 |
| --- | --- | --- |
| 表示层重写改变类型身份 | 诊断、缓存、关系结果漂移 | shadow、逐字节、161 代数断言、safety |
| async 与 ref struct 冲突 | 只能改同步段，收益打折 | 先做同步子图，不强行全链 |
| 诊断/写入顺序变化 | 增量状态和产物不等价 | job 捕获快照，按 index 合并，取消回滚 |
| 大图 RSS 上升 | 失去现有优势 | 每阶段记录 RSS，超 5% 回退 |
| 控制组噪声 | 误判收益 | 安静窗口、两批复现、CI 排除 1.0 |
| 25 夹具缺失 | 验收强度不足 | 恢复历史门禁前不宣称 full gate |

## 12. 最终建议

先做阶段 0 和阶段 1，不要直接开表示层全量重写。C2 是低歧义、可回退的结构改动；表示层必须先用一个子图证明 10% 检查相位收益。若原型失败，接受 tsrs 在表示层和构建形态上的结构性优势，不再用零散 struct/unsafe 改造消耗轮次。

一句话：**近期靠 C2，决定性靠表示层原型，追平靠完整紧凑类型图；局部 struct 化和 unsafe 不是答案。**
