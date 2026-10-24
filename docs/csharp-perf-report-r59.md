# r59：每文件常数项归因关闭轮（bind 记账伪差证伪 + 剩余差距定界）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-24 |
| 轮次 | r59 |
| 主题 | r58 横评遗留的每文件/每进程常数项（bind 分配、单文件管线、lib 管线、config 选项机制） |
| 状态 | 关闭（零产品改动；方法纪律落 method.md §7.1c；候选检查完毕无可实施项） |

## 1. 触发与假设

r58 后对 tsc7-cs 的剩余差距集中在每文件/每进程常数：medium 族 noemit 残差 ~17ms、工程引用族 ~39.5ms（≈两个项目的常数和）、单文件负载 small-first-diagnostic ~22ms。当时最强线索是 tiny512 的 `Alloc bind (summed) 31~35MB`（≈60~66KB/文件，为 parse 的 8 倍），假设 binder 每文件构造有固定大头，立项排查。

## 2. 关键证伪：bind"66KB/文件"是记账伪差

每文件数回归（1/2/4/…/512 个单行文件，`probe/gen-regression.mjs` + `regression-probe.mjs`）确认 `Alloc bind (summed)` 随文件数线性（34.97MB @512 ≈ 66KB/文件），但临时探针 `TSHARP_BIND_PROBE`（`BindAsync` 内 ctor/visit/finish 三检查点，量后回退）实测：

| 对象 | ctor | visit | finish | 合计 |
| --- | ---: | ---: | ---: | ---: |
| 单行源文件 | 912 B | 2,280 B | 32 B | **3.2 KB** |
| lib.es5.d.ts（每进程一次） | 656 B | 520,248 B | 6,776 B | 527 KB |
| lib.decorators.d.ts | 656 B | 30,496 B | 328 B | 31 KB |

根因：相位分配桶用**进程级** `GC.GetTotalAllocatedBytes()` 差分（`CompilationCapture.cs` 作用域构造），parse+bind 四槽并行时多个作用域重叠打开，同一段进程分配被每个打开的作用域各记一次，**虚增 ~16×**。r23 已记录 check 相位的同类假象（「多 checker 分配 ×3.3」），parse/bind 同病。per-thread 计数不可行的原因（相位作用域跨 await 线程跳跃，`ParseStack` 的 ForceYielding 路径会漏计）已写入 **method.md §7.1c**：并行相位的相位 Alloc 数字禁止用于跨实现对比或立项。

未据伪差动手修 binder 是本轮最重要的结果——S1 基线 + 临时探针（r40/r41 模式）在实施前拦下了它。

## 3. 剩余差距定界（对 tsc7-cs，全部低于发布判据）

empty 夹具（0 源文件，不触碰 lib）相位分解：本仓 Config 5ms vs 对方 1ms，其余全零；单文件回归显示 bind 真实成本可忽略。剩余差距逐项：

| 项 | 量级 | 判定 |
| --- | ---: | --- |
| 启动常数（镜像 29.4 vs 24.6MB） | ~6ms | r54 §5 已定性环境性，非代码目标 |
| config 选项机制（5 vs 1ms） | ~4ms | 单独 < 2.4% 伪差地板，动选项生成机制风险不成比例 |
| lib parse+bind（源文件存在时） | ~2-4ms | 每进程一次；L4 已由 r53 §1/§2 关闭 |
| check/emit 每文件仪式 | 单位 ms | r39 §11 仲裁（可共享面为零）+ r53 §3 定价（真实工程 ≤3%）覆盖 |
| tiny-files RSS 188 vs 86M | 无墙钟案例 | 留观察：ServerGC 分段行为，无分配侧证据（CLR allocated 86.9MB 总量正常） |

单项全部不可测或已被既有裁决覆盖，**无可实施项**。这与 r43 的结构性结论一致：本仓检查相位成本是必要工作的常数问题；r58 后 config 相位已清，剩余常数项不构成下一轮的立项面。

## 4. 产物与卫生

- 产品代码零改动（临时探针已 `git checkout` 回退，树 = d97d935）。
- method.md §7.1c（并行相位分配记账纪律）、ledger 待勘区 r59 条目。
- 探针与回归夹具留档：`built/perf-cross/probe/`（gen-regression.mjs、regression-probe.mjs、fix-eol.mjs 及回归夹具族）。
- 门禁：构建 0/0（回退后验证）。

## 5. 下一步

无本仓代码行动项。可做的事在仓外：①空闲机重跑 Go 参考批次重锚（tiny 族改善后重负载均值预计从 x1.384 下移）；②若未来出现新负载类型（大增量编辑、万级文件、错误密集型）再按触发条件重开对应待勘项。
