# r60：吸收轮归因（ck1 emit / pr 编排 / 均匀乘数定位）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-24 深夜 |
| 轮次 | r60 |
| 主题 | AB3b 三大残余差距的 AOT 口径探针与 tsc7-cs 吸收可行性判定 |
| 状态 | 关闭（零产品改动；探针量后回退；均匀乘数定位到分配/表示形态，正解为已放行的 W3 方案） |

## 1. 背景

AB3b（本地门控驱动，geomean 0.884）后仍落后 tsc7-cs 的三块：medium-checkers-1（0.594）、project-references 族（0.70~0.84）、启动族（0.88~0.91）。本轮用 AOT 口径探针逐块定界，并评估"吸收 tsc7-cs 代码"的可行性。

## 2. medium-checkers-1：100ms emit 是纯串行数学，无闸门异常

怀疑（r60 开局）：`CompilerProgram.Emit.cs:150-157` 的 JS/声明重叠在 ck1 被禁用。证伪：重叠分支的真正闸门是 `ParallelTransformMinStatements = 512`（`CompilerProgram.Emit.cs:123`），medium 每文件 ~48 语句，**任何 checker 数下都不触发重叠**——ck4 的 31ms 墙钟是 4 属主并行掩盖，ck1 的 100ms = 64 × 1.56ms 纯串行。

每文件 emit 串行分解（TSHARP_PRINT_PROBE，量后回退；print 桶 84ms 占 emit 84%）：

| 项 | 每 output | 说明 |
| --- | ---: | --- |
| 打印走查 | ~0.4-0.5ms | 稳态（去首跑初始化），128 outputs = 64 js + 64 d.ts |
| 写盘 | ~0.2ms | WriteAsync 薄（委托 fileSystem.WriteFile） |
| 变换（双 pass 合计） | ~0.25ms/文件 | TypeEraser 6ms + Module 4ms + 脚手架 |

对照：tsc7-cs 全流程 0.39ms/文件。**差距是全组件均匀 ~3 倍，无单点。**

## 3. project-references 族分解（AOT 稳态，TSHARP_BUILDER_PROBE）

| 段 | 本仓 | 说明 |
| --- | ---: | --- |
| graph（3 份 tsconfig） | 7.7-8.6ms | config 地板 ~2.5ms/份（empty 夹具同读数 5ms 含首个 Lazy） |
| lib 项目 program | 7.3ms | 含 lib.es5 parse+bind |
| app 项目 program | 12.4ms | **再次完整 parse+bind lib.es5（~5ms ×2 每进程）** |
| lib/app emit | 3.5 + 1.2ms | |
| incremental + diag | ~1.5ms | |
| 工具内合计 | ~34ms | 进程 110ms − 启动 ~60ms + 编排杂项 |

对照：tsc7-cs 整个 -b 编排 ~2ms（含 3 份 config 与两个 program）。**每项目独立 parse+bind lib.es5**（~5ms ×2）是本仓独有的可缓存面，但 parse 树跨 program 共享触碰 bind-on-node 的所有权设计（绑定状态写在语法节点上，`BoundSourceFile.Data` 的 BindingId 守卫依赖每文件单一属主），需要先做所有权设计评估（与 r37 L1 同族约束）。

## 4. 系统性结论：均匀乘数，不是可单点吸收的代码

三组独立探针给出同一形状：config 2.5 vs 0.7ms/份、check 0.47 vs 0.20ms/文件、emit 1.56 vs 0.39ms/文件。**2~3 倍每操作乘数横跨 config/check/emit 全相位**，而双方算法等价、表示层内存通道已由 r57 定价、async 残差已由 r34 测得 0.22%。tsc7-cs 是 1:1 Go 移植，其代码形状与本仓等价，均匀更便宜的原因指向**分配/表示形态**（本仓少而大的分配 vs 对方多而小的分配，tsc7-cs medium-ck1 分配次数 6960 万）。这正是 ledger 已放行的 **W3 字面量形状结构体化**（r35 §7 移交①，弹性已放行、逐站点普查在方案 §4.W3 表，预期 medium 分配 −30% ≈ 墙钟 −7%）所针对的成因。

**吸收判定：tsc7-cs 没有留下可单点搬运的优势代码。** r58 已吸收其算法层优势（glob/tsoptions 重写思路）；剩余差距的吸收路径是本仓自己的 W3 结构体化方案，属多会话立项，需用户裁决开工。

## 5. 测量陷阱（本轮新样本，method.md §4 的实证）

pr 族首次探针读出 graph 67ms / program 145ms / 进程 800ms 的假信号：**拿 JIT 开发二进制（bin/Release 的 tsgo-cs.exe，带探针）对比 AOT 产品**。短命进程 JIT 编译整个编译器 ≈ 800ms 常数，7~9× 假差异。method.md §4（构建形态易错点）的新样本：探针轮次若需 AOT 口径结论，必须发布带探针的 AOT（本轮 `pkgs/r60-probe`，量后即弃）。

## 6. 产物

- 产品代码零改动（三组临时探针全部回退，树 = ece7502 内容态）。
- ledger 待勘区 r60 条目；新登记两条低于判据的线索（config 地板 ~2.5ms/份、per-project lib 重 parse ~5ms×2，均标注所有权/规模约束）。
- 探针数据：`/tmp/printp.txt`、`/tmp/bp60-*.txt`（临时）；回归夹具族与脚本在 `built/perf-cross/probe/`。

## 7. 下一步

1. **W3 结构体化立项裁决**（用户）：已放行弹性 + 普查在案，是唯一对"均匀乘数"有杠杆的路径，预期 medium 族墙钟 −7%、ck1 口径成比例受益。
2. per-project lib parse 缓存：与 W3 同轮顺手评估（所有权设计先行）。
3. 空闲机 Go 参考批次重锚（沿用 r58 的登记）。
