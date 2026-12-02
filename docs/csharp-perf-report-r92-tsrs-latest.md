# r92：最新 tsrs 对照与剩余优化空间盘点

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-02 ｜ 轮次: r92 ｜ 主题: beat-tsrs-design-space
> 当前 C# 源码：`63139e9`；tsrs 源码：`oxc-project/tsrs@3779050`（上游 main，2026-12-01）；最新发布标签：`v7.1.0-beta.tsrs7`（`01c2f95`）。
> 本轮只做源码更新、构建、测量与分析，不修改产品代码。

## 1. 结论

1. **当前目标不能写成“再做一个 print 优化就能超越 tsrs”。** 本机 21 负载同批配对中，本仓对最新 tsrs PGO 版的 geomean 比值为 **1.4550**，即本仓慢 **45.5%**；要追平，需要总体实际耗时下降 **31.3%**。20/21 项 tsrs 更快且配对 CI 排除 1.0，另外一项不显著。
2. **差距集中在 medium、checkers-1、project-references 和启动。** 分组 geomean（本仓/tsrs）分别为：medium 族 1.6069、project-references 1.4593、启动 1.2610、tiny-files 族 1.1510。huge-file 是本仓优势项，同批比值为 2.399，不应为了追平其他负载而牺牲它。
3. **最高杠杆仍是 emit。** r91 的 medium-checkers-1 分解中，本仓 Emit 102 ms、Print 84 ms，tsrs 整个 Emit 24 ms。最新 tsrs 又把 print/write 移到 worker pool，并消除声明 emit 的死工作；本仓尚未吸收这两类机制。
4. **最新 tsrs 新增了可吸收的检查器算法，但收益不是全面的。** primitive-union membership mask 在 lobehub 上下降 49~66%，在其 32 个真实工程对照中多数低于 1%；OrderedArray mapper 与 tuple spread 批量拷贝则直接针对查找和拷贝常数。
5. **已关闭方向不重开。** r91 的声明 checker 复用、辅助 checker 删除已实测中性并回退；GC 旋钮、跨 checker 类型共享、infer/union/flow memo、静态 LPT、work stealing、单工程 lib 预绑定、NativeAOT 静态 PGO 均有否定证据。
6. **“所有空间”的边界是当前证据可枚举的空间。** 本报告列出 17 个候选族和 14 个关闭族；未测负载、未 profiler 归因的路径不冒充已定位空间。真正能否超越 tsrs，要按第 6 节的分阶段门禁逐项验证。

## 2. tsrs 源码更新

| 项 | 状态 |
| --- | --- |
| 旧基准 | `v0.20.1`，二进制 sha256 `2bc76ab918aedd32…`，25.2 MB |
| 最新发布标签 | `v7.1.0-beta.tsrs7`，`01c2f95b5dae841cd39be5257d92fbb9d3b3562e`，2026-12-01 |
| 上游 main | `37790500e5114adcc1718124f882396d6d1cf806`，2026-12-01 |
| main 相对标签 | 仅 Linux arm64 39 位地址空间修复及文档；Windows 编译路径无对应行为变化 |
| 源码位置 | `built/refs/tsrs`（`built/` 已忽略，不进入主仓提交） |
| 普通 Release | `cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc`，29.05 MB，sha256 `de5d2de586212e21…` |
| 本地 PGO | 插桩构建 + 6 夹具 12 次训练 + `llvm-profdata merge` + profile-use 构建，27.01 MB，sha256 `6c0599e6e1c91aa9…` |
| 工具链 | cargo/rustc 1.99.1；仓库 `rust-version = 1.100`，cargo 自动使用 1.100.1 工具链 |

版本间共 204 个提交。严格以 `perf(parser)`、`perf(printer)`、`perf(compiler)` 为标题的提交为零；性能相关主线是 checker、emit、build、incremental，而不是新解析器或新打印机算法。

## 3. 同机对照：当前 C# vs 最新 tsrs PGO 版

### 3.1 口径

- 15 对交替、3 预热，win-x64 NativeAOT/Rust Release，同机同批。
- 每对断言退出码、stdout、stderr、发射文件哈希一致；整批通过。
- 输入哈希与 r91 相同：`b1fd524ccfb8aa10567240837be2f91b253b897e6f8663039eb01157f6521095`。
- 同二进制控制组 p95 相对差 **21.75%**，机器处于高负载窗口；只解读每行配对 CI，不跨批比较绝对耗时。
- 本仓 lib 外置，tsrs lib 内嵌。该形态差异不利于 tsrs 的启动族，但不足以解释 medium/checkers 的差距。
- tsrs 此臂为本地 PGO 构建：27.01 MB，sha256 `6c0599e6e1c91aa9…`。训练集为本轮 6 个夹具的 12 次运行，不是上游完整 conformance + bench 训练；因此它是发布形态的本地近似，不冒充官方二进制。
- 普通 Release 臂另跑同一 21 负载，geomean 1.3752。该批与 PGO 批控制组分别为 24.13%/21.75%，两批只用于说明构建形态敏感性，主结论以 PGO 批为准。

### 3.2 主表

比值为“本仓 ÷ tsrs”，大于 1 表示本仓更慢。

| 负载 | 本仓 ms | tsrs ms | 比值 [95% CI] |
| --- | ---: | ---: | ---: |
| version | 73.99 | 63.51 | 1.165 [0.785, 0.895] |
| empty-project | 79.72 | 61.69 | 1.292 [0.751, 0.796] |
| small-first-diagnostic | 85.24 | 63.99 | 1.332 [0.697, 0.809] |
| medium | 135.53 | 96.65 | 1.402 [0.677, 0.745] |
| declarations | 133.17 | 92.11 | 1.446 [0.668, 0.740] |
| tiny-files | 426.90 | 328.87 | 1.298 [0.665, 0.885] |
| huge-file | 633.43 | 264.04 | 2.399 [0.403, 0.448] |
| host-paths | 100.98 | 75.24 | 1.342 [0.686, 0.794] |
| tiny-files-noemit | 133.16 | 130.60 | 1.020 [0.902, 1.151] |
| tiny-files-noemit-on-error | 375.67 | 326.03 | 1.152 [0.808, 0.918] |
| tiny-files-incremental-edit | 442.12 | 357.15 | 1.238 [0.741, 0.829] |
| medium-checkers-1 | 299.98 | 120.55 | 2.489 [0.389, 0.425] |
| medium-checkers-2 | 207.81 | 109.12 | 1.904 [0.484, 0.552] |
| medium-checkers-4 | 168.39 | 114.79 | 1.467 [0.627, 0.702] |
| medium-checkers-8 | 154.78 | 107.44 | 1.441 [0.666, 0.768] |
| medium-256m-heap-setting | 175.16 | 128.53 | 1.363 [0.694, 0.780] |
| project-references-clean | 133.24 | 86.82 | 1.535 [0.616, 0.687] |
| project-references-noop | 94.08 | 68.53 | 1.373 [0.665, 0.757] |
| project-references-implementation | 101.84 | 73.97 | 1.377 [0.621, 0.759] |
| project-references-declaration | 123.32 | 79.95 | 1.543 [0.614, 0.716] |
| project-references-config | 94.80 | 68.39 | 1.386 [0.683, 0.739] |
| project-references-package | 107.28 | 68.90 | 1.557 [0.611, 0.674] |

`help` 按 r63/r91 同规则排除；incremental-edit 单列，不计入 21 项 geomean。

### 3.3 分组与内存

| 分组 | 项数 | 本仓/tsrs geomean |
| --- | ---: | ---: |
| 启动 | 3 | 1.2610 |
| medium 族 | 7 | 1.6069 |
| tiny-files 族 | 3 | 1.1510 |
| project-references | 6 | 1.4593 |
| 全部（除 incremental/help） | 21 | **1.4550** |

| 负载 | 本仓峰值 RSS MiB | tsrs 峰值 RSS MiB |
| --- | ---: | ---: |
| version | 13.6 | 5.2 |
| medium | 88.8 | 28.4 |
| huge-file | 331.4 | 81.1 |
| tiny-files | 78.3 | 37.1 |
| medium-checkers-1 | 85.8 | 26.1 |
| project-references-clean | 29.0 | 16.1 |

### 3.3.1 旧官方版与最新 PGO 版

7 个代表负载、7 对交替。控制组 p95 18.47%，训练集不同，不能把差异全部归因于源码。

| 负载 | 旧 0.20.1 ms | 最新 PGO ms | 旧/新 [95% CI] |
| --- | ---: | ---: | ---: |
| version | 65.27 | 61.45 | 1.062 [0.849, 1.079] |
| empty-project | 68.04 | 68.57 | 0.992 [0.945, 1.123] |
| medium | 118.23 | 115.80 | 1.021 [0.958, 1.055] |
| tiny-files | 296.22 | 297.45 | 0.996 [0.914, 1.155] |
| huge-file | 337.92 | 290.94 | 1.161 [0.751, 0.929] |
| medium-checkers-1 | 123.95 | 122.19 | 1.014 [0.903, 1.050] |
| project-references-clean | 68.55 | 71.00 | 0.965 [0.967, 1.047] |

未观察到旧版更快且 CI 排除 1.0 的负载；huge-file 上新版更快 16.1%。这只能证明本轮构建没有可测回退，不能把 16.1% 全部归因于 0.20.1 后的源码改动。

### 3.4 单 checker 相位取证（普通 Release 臂）

medium、`--checkers 1 --extendedDiagnostics` 各跑一次，只作结构定位，不作跨实现耗时结论：

| 指标 | 本仓 | tsrs |
| --- | ---: | ---: |
| Types | 3273 | 3212 |
| Instantiations | 2 | 2 |
| Check time | 0.073 s（summed，带探针） | 0.010 s |
| Emit time | 0.147 s（summed，带探针） | 0.026 s |
| Total time | 0.275 s（含统计设施） | 0.059 s |
| CLR allocated bytes | 69,780,128 | 不适用 |

类型计数已接近，分配与 emit 常数仍悬殊。`Alloc transform/print` 是并行作用域的进程级重叠计数，不能相加，也不能用于跨实现立项。

## 4. 已有实测支撑的剩余缺口

| 缺口 | 证据 | 可削减成本 | 结论 |
| --- | --- | --- | --- |
| JS print 节点级部件 | r81：约 1.0103 亿个 Part；`SyntaxPrinter.cs:307-311` 每节点压入 `EndNode` Part | Print 84 ms 是硬上限；需先证明部件数下降能转化为吞吐 | 第一优先级 |
| print/write 占用属主 transform 线程 | `CompilerProgram.Emit.cs:127-184`；medium 仅 48 条语句，低于 512 阈值 | ck1 可重叠部分约 20~35 ms | 与打印器改造同批评估 |
| project-references 重复 config | `ProjectBuilder.cs:159-170` 已解析；`ProjectReferences.cs:45-70` 再解析 | r60 图阶段 7.7~8.6 ms/build | 低风险候选 |
| build 内重复 lib parse/bind | `CompilerProgram.cs:873-881,932`；已有 `ProjectParseCache` 范式 | 两工程形态约 10 ms，大图按工程数放大 | 只做 build 内实时复用，不重开单工程 L4 |
| 声明 emit 与 module-specifier 死工作 | tsrs `notes/perf-emit.md:53-89`；本仓 `ModuleSpecifierGenerator.cs:44-58` | 本仓未测；tsrs 外部证据为 declaration transform 12.7→8.1 s | 需本仓探针 |
| 启动 Main 内对象仪式 | `Program.cs:14-25` 先构造文件系统和 CompilerCommand | Main 内约 5 ms，现实预期 1~2 ms | 小额但确定可测 |
| VS Code 分配与 GC | r90 clean 分配约 37.25 GB，GC 暂停 6.1~9.4 s | 只能通过减少分配/CPU，不能靠 GC 旋钮 | 作为大负载验收项 |

## 5. 全部候选空间与处置

### 5.1 新增可吸收：最新 tsrs 带来的算法与结构

| ID | 候选 | 本仓位置 | 机制与边界 | 优先级 |
| --- | --- | --- | --- | --- |
| N1 | primitive-union membership mask | `Checking/TypeAlgebra.Intersections.cs:251-298` | 每成员 `u64` 记录所属 union，再归并有序 run；U≤64、全序、特殊 `undefined/any/unknown` 回退。本仓已有 HashSet/原地 Insert，缺 mask。tsrs lobehub −49~66%，普通工程多数 <1% | 高，先测族占比 |
| N2 | OrderedArray TypeMapper | `Checking/TypeMapper.cs:182-211` | sources≥32 且 ID 严格递增时二分并确认对象；乱序/重复回退线性。type-fest 默认 −29.1%、fast −42.8% | 高，风险低 |
| N3 | 全必填 tuple spread 批量拷贝 | `Checking/TupleTypes.cs:192-218` | Required 且末元素 Required 时 AddRange types/infos；保留 strictNullChecks、optional/rest/variadic 行为 | 中高 |
| N4 | key-property 跳过非 unit 属性解析 | `Checking/DiscriminantRelations.cs:51-83`、`TypeAlgebra.cs:424-457` | 纯 method 直接排除；instantiated/mapped 先看未实例化来源；generic tuple/mapped primitive 是例外 | 中 |
| N5 | 声明 emit 死工作消除 | `Checking/Checker.TypeSyntax.cs`、`Emission/SourceMap.cs`、`Programs/CompilerProgram.EmitMaps.cs` | 可见性 yes/no 不格式化名称、不存无用映射、复用 resolution mode、写完释放 raw map、声明诊断按 owner 并行 | 高，风险中高 |
| N6 | 条件分支惰性化 + tuple 索引直取 | `Checking/ConditionalTypes.cs:80`、`IndexedTypes.cs:139` | false-first，仅可能时实例化 true；全必填 tuple 字面量/`length` 直取。会改 TS2589 计数，mapped/reverse-mapped 不得跳 | 研究项，默认关闭 |
| N7 | 跨 tuple target 共享元素参数/索引名 | `Checking/TupleTypes.cs:68-84` | 每 checker 每 index 共享 TypeParameter/name；元素 symbol/this/ElementInfo 仍每 target。type-fest 类型数 510 万→52 万 | 研究项，符号所有权风险高 |
| N8 | NonNullableUnion facts 摘要 | `Checking/TypeContext.cs:287`、`TypeFactQueries.cs:98` | union 构造 OR 最终成员 flags；仅 nullability mask 直返；过滤后重算。Compiler-Unions 指令 −1.10% | 中低 |
| N9 | tsbuildinfo interface 文件标记 | `Incremental/IncrementalProgram.AffectedFiles.cs:69` | tsrs 用于 canonical check-slot 刷新；本仓按依赖+签名失效，无同构历史依赖 | 当前不适用 |

### 5.2 本仓自身剩余结构候选

| ID | 候选 | 本仓位置 | 最小探针与验收 | 优先级 |
| --- | --- | --- | --- | --- |
| C1 | 去除节点级 `EndNode` Part | `Emission/SyntaxPrinter.cs:244-313` | 同二进制 `TSHARP_PRINT_MODE=legacy|direct`；部件数、Print 字节吞吐、分配；tiny/medium-ck1/huge 逐字节 | 最高 |
| C2 | print/write worker 化 | `Programs/CompilerProgram.Emit.cs:127-184`、`Incremental/IncrementalProgram.Emit.cs:117-136` | 同二进制 `TSHARP_PRINT_PIPELINE`；限制 in-flight；ck1/2/4/8 相位、RSS、产物顺序 | 最高 |
| C3 | build 图 config 复用 | `Execution/ProjectBuilder.cs:159-170`、`Programs/ProjectReferences.cs:45-70` | 统计每 path 解析次数；`--showConfig`、诊断、工程序逐字节 | 高 |
| C4 | build 内 lib parse/bind 复用 | `Programs/CompilerProgram.cs:873-881,932`、`Projects/ProjectParseCache.cs:23-43` | 共享弱引用缓存；验证无 program-specific 状态写入；测 lib 次数/RSS | 高 |
| C5 | module-specifier exports memo | `Resolution/ModuleSpecifierGenerator.cs:44-58`、`ModuleSpecifierPackages.cs:22-43,106-138` | 按 target/package/conditions/options 统计重复率与 alias 占比；同二进制 A/B | 中 |
| C6 | transform 子树事实/多遍融合 | `Emission/ScriptTransformer.cs:37-88`、`SourceFeatures.cs:43-73`、`TypeEraser.cs:15-27` | 逐 pass 统计节点访问与重复事实查询；先证重复占比 | 中 |
| C7 | NativeAOT Size/启动快路径 | `Directory.Build.props:7-15`、`TypeScript.CommandLine/Program.cs:14-25` | map/Speed/Size 三臂；version/help/empty/small/medium/huge；记录页缺页 | 中 |
| C8 | clean 工程空诊断快路径 | `Checking/CheckerPool.cs:91-115`、`Incremental/IncrementalProgram.Diagnostics.cs:60-76` | clean/errdense 两侧 List/Lookup 分配与 gate 次数；clean ≥1 ms 才立项 | 低 |

C1/C2 与 N5 同属 emit，但分别解决“打印本身贵”和“打印没有与 transform 重叠”，不可互相替代。

### 5.3 已关闭或不应重开

| 方向 | 处置依据 |
| --- | --- |
| 声明 checker 复用、删除辅助 checker | r91 23 负载 × 15 对 geomean 1.015，0 项更快、4 项更慢，已回退 |
| GC 区域、延迟模式、ServerGC/堆数/DATAS/gen0/LOH 调参 | 多轮无墙钟收益或明确退化；VS Code 只能减少分配 |
| 紧凑类型对象、TypeStore、arena、压缩句柄、成员表 SoA | r90 底座 +2.7%、切片 +1.5%、实例化表 +0.9%；全量重写 d149 +33% |
| 跨 checker 共享只读类型/派生层 | 本仓 L1 无可共享面；tsrs 最新共享 checker 评估同样 no-go |
| infer memo、union front cache、flow walk memo | r40/r42：纯净重复 0%、union cache checkPool +9%、flow 重访 23.3% |
| 联合成员二分、整数集合、关系 flags 预筛 | 二分 +5.7%；整数集合中性；flags 仅覆盖 0.007% |
| 同步化重写、async 帧消除 | Runtime Async V2 后残差约 0.22%，低于噪声 |
| work stealing、语句级 splitcheck、静态 LPT、校准权重 | r39/r40/r52 已回退或中性；单文件极值无法靠调度消除 |
| 单工程 L4 lib 预解析/预绑定 | 单工程 Program 约 37 ms，反序列化成本吃掉收益；只保留 C4 |
| NativeAOT 静态 PGO、R2R+PGO、BOLT、mimalloc | 本仓无静态 PGO 支持；R2R+PGO 慢 2~2.6×；其余无直接 .NET 对应物 |
| 字符串驻留、扁平符号表、512 MB checker 栈 | tsrs 自己拒绝或本仓已证明无收益 |
| emit 输出缓冲 ArrayPool | `DetachText` 所有权可能跨 WriteFile/内存文件系统，归还池会悬垂 |
| 打印器 `Part[]` 旧案、字段压缩、纯文本合并 | 旧案已否决；只允许 C1 的节点 enter/exit 削减 |
| 诊断 params span | host-paths 主因已是启动/config 地板，专项收益不成立 |

## 6. 实施顺序与门禁

| 阶段 | 工作 | 预设通过条件 | 失败处置 |
| --- | --- | --- | --- |
| 0 | 同二进制 print/transform 探针 | 部件数、节点访问数、每文件相位可重复 | 探针无法区分即不动产品 |
| 1 | C1 + C2 | medium-ck1 Emit 至少下降 30%；端到端两批 CI 排除 1.0；bytecheck/safety 全过 | 拆分两项，各自回退 |
| 2 | C3 + C4 | pr 族每工程固定成本下降 ≥5 ms；大图不增加 RSS | 保留单项确定性收益 |
| 3 | N1 + N2 + N3 | 目标族确定性比较/查找/拷贝计数下降；端到端不退化 | 按族关闭，不打包掩盖 |
| 4 | N5 + C5 + C6 | declaration/transform 相位下降；普通 JS emit 不回退 | 按子机制拆分 |
| 5 | N4 + N8 | key-property 解析数或 union fact 查询数下降；shadow 0 不一致 | 低优先级，随热点轮次做 |
| 6 | N6 + N7 | 独立设计评审；TS2589、符号身份、diagnostic 顺序全部对拍 | 默认关闭，不作默认发布 |
| 7 | C7 + C8 | 启动实际耗时下降；稳态不退化；clean 侧 ≥1 ms | 达不到即关闭 |

所有阶段共同门禁：Release 0 警告 0 错误；25 夹具逐字节；safety 96 flags 且失败集合不越界；架构 177 边/328 公开类型；同二进制优先，跨二进制需控制组与双向 A/B。

**停止条件：** 连续两轮候选都落在已关闭家族，停止人肉扫描，把该模式做成探针或门禁。任何一项 CI 含 1.0 不宣告端到端收益。

## 7. 目标可行性判断

- **可验证的近期目标：** 先追平 r91 的 tsc7-cs，再缩小与 tsrs 的差距。C1/C2 若兑现，medium-checkers-1 是最大收益点；C3/C4 能系统性改善 project-references。
- **不能承诺的目标：** 仅凭当前 17 个候选就保证 21 项全部超过 tsrs。N1/N2/N3 的外部收益集中在特定负载，C1/C2 的本仓收益尚未实测，N6/N7 有语义风险。
- **结构性前提：** 若阶段 1~4 全部兑现后仍落后，剩余差距将重新落到每类型/每节点常数与表示层。此时必须重新裁决 r90 表示层方案，不能靠重复扫描微优化宣布超越。
- **红队反驳：** 把 tsrs 的 lobehub/type-fest 数字直接搬到本仓会高估收益；把普通 Release 与官方 PGO 二进制直接比较会低估 tsrs。两者都会让路线图失真，因此本报告把“外部证据”“本仓实测”“待探针”分开。

## 8. 复现

```sh
# 源码更新
git clone --branch v7.1.0-beta.tsrs7 --depth 1 https://github.com/oxc-project/tsrs.git built/refs/tsrs
git -C built/refs/tsrs fetch --depth 1 origin main
git -C built/refs/tsrs checkout --detach FETCH_HEAD

# 构建
cd built/refs/tsrs
cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc

# C# 产品构建与发布
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r92-current

# PGO 插桩构建（Windows 必须带 --target，避免 host build script 应用 LTO）
RUSTFLAGS='-Cprofile-generate=C:/ai/projects/typescript-csharp/built/perf-r92/pgo/raw -Clto=thin' \
CFLAGS='-fno-profile-generate' \
CARGO_TARGET_DIR='C:/ai/projects/typescript-csharp/built/refs/tsrs/target-pgo-gen' \
  cargo build --release --locked -p tsrs_cli --target x86_64-pc-windows-msvc
# 用夹具训练后，以 llvm-profdata merge，再用 -Cprofile-use=<merged.profdata> 构建 target-pgo-use。

# 配对基准（清单位于 built/perf-r92/）
node tools/performance-cli-local.mjs --manifest ../built/perf-r92/manifest-tsrs-pgo.json \
  --go-executable ../built/perf-r92/pkgs/csharp/lib/tsgo-cs.exe --samples 15 --server-gc \
  --filter '^(?!help$).*' --directory ../built/perf-r92/AB-csharp-vs-tsrs-pgo
```

原始结果：`built/perf-r92/AB-csharp-vs-tsrs-pgo/summary.json`；普通 Release 对照：`AB-csharp-vs-tsrs/summary.json`；新旧 tsrs：`AB-tsrs-old-vs-pgo/summary.json`；相位取证：`.ai/scratch/r92-{csharp,tsrs}-medium-ck1-diag.txt`。

## 9. 进度与未决

| 项 | 状态 |
| --- | --- |
| tsrs 源码更新至 main | 已完成 |
| tsrs 普通 Release 构建 | 已完成 |
| tsrs 本地 PGO 构建 | 已完成 |
| C# Release 构建 | 已完成，0 警告 0 错误 |
| C# NativeAOT 发布 | 已完成 |
| 21 负载同批对照 | 已完成，逐对产物全等 |
| 旧官方 tsrs vs 最新 PGO | 已完成，7 负载无显著回退 |
| 25 夹具 bytecheck | **阻塞**：历史脚本与夹具集未留存，当前 `perf-verify.mjs` 只有 10 个夹具；未把 10 夹具结果标成 25/25 |
| 产品优化实施 | 未开始，本轮仅分析 |
| r90 表示层方案裁决 | 仍未决 |
| 改名方案 | 仍未决 |
