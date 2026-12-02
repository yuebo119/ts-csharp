# r94 阶段 0 执行报告：测量复位未过门禁

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-03 ｜ 轮次: r94-stage0 ｜ 主题: beat-tsrs
> 依据方案 `docs/csharp-perf-r94-plan-beat-tsrs.md` §4 与 §10 的 G0。
> 本轮零产品代码改动；所有改动都在 `.ai/` 与 `docs/`。

## 1. 结论

阶段 0 的两项判定全部指向同一件事：**本机当前测量窗口不可用于判定 10% 级的优化收益**。

1. 两批同二进制 ck2/ck4 复测，控制组 p95 为 22.67% 与 33.45%，远高于方案 G0 的 10% 门槛。
2. r93 累计批出现的 `medium-checkers-2/4` 负向 CI，判为**环境噪声**，不是 N1 或任何产品改动引入的回退。判据：同一 r93 二进制、同一参数、同一窗口内，A/B 两臂理论上逐字节相同，仍能跑出 7.7%~8.0% 的"回退"。
3. C2 的相位配对控制组更差：`phase:emitTotal` 的 p95 差异 68.56%，`Print time (summed)` 差异 97.42%。连相位墙钟都被噪声吞噬。
4. 方案 §4 出口明确写"仍不可判，则先修测量环境，不进入表示层重写"。C2 的通过条件（ck1 emitTotal ≥10%、端到端两批 CI 排除 1.0）同样依赖墙钟/相位，因此在 G0 未过时不实施 C2 原型，也不留半成品代码。

## 2. 同二进制 ck2/ck4 复测

两批独立运行，均为 `performance-cli-local.mjs`，同一 manifest 同时作为 `--baseline-manifest` 与 `--manifest`（即两臂同一个 r93 二进制），15 对，`--server-gc`，只过滤 ck2/ck4。

| 批次 | 控制组 p95 | ck2 中位比 [CI] | ck4 中位比 [CI] |
| --- | ---: | --- | --- |
| 1 | 22.67% | 1.077 [0.995, 1.129] | 1.008 [0.887, 1.072] |
| 2 | 33.45% | 1.080 [0.829, 1.368] | 0.899 [0.802, 1.011] |

- 两批 ck2 都朝"回退"方向（1.077/1.080），但两臂是同一个二进制，只能是噪声。
- 两批 ck4 方向相反（1.008 对 0.899），进一步说明方向不稳定。
- 批 2 的机器活动报告显示 `AUEPMaster` 单进程 187 CPU 秒，另有 `AMDRSServ`、`2345PicWorker` 等后台进程。
- 原始证据：`.ai/scratch/r94-samebinary-ck24-batch{1,2}.log`，`built/perf-r94/AB-samebinary-ck24-batch{1,2}/summary.json`。

## 3. C2 相位基线

用 r93 二进制对 medium 夹具 ck1/2/4/8 各跑 3 遍全新副本（无 out/、无 tsbuildinfo），采集 `--extendedDiagnostics`。原始表 `.ai/scratch/r94-c2-baseline-phases.txt`。

ck1 三遍中位：

| 指标 | 中位 | 说明 |
| --- | ---: | --- |
| `Emit time (summed)` | 0.207 s | 逐文件墙钟求和，不是相位预算 |
| `Transform time (summed)` | 0.057 s | 用 checker 的部分 |
| `Print time (summed)` | 0.181 s | 占 emit 求和约 87%，C2 的攻击面 |
| `Check time (summed)` | 0.759 s | 远大于 emit |

Print 占 emit 求和的 85%~88%，与 r91 报告的 ck1 结论一致（print 84 ms 对 tsc7-cs 整个 emit 24 ms）。C2 的机制是让 print 与下一文件 transform 重叠，压缩相位关键路径；它不减少 Print 的总 CPU 工作。

## 4. 相位配对脚本与控制组噪声

r54 的相位配对脚本 `tsbench/r38/r54-emitphase-paired.mjs` 未入库、历史 scratch 已清，按 r54 报告 §4 协议重建为 `.ai/r94-phase-paired.mjs`：

- 同一二进制，环境变量选臂；
- 每轮全新夹具副本，不复制 out/ 与 tsbuildinfo；
- 逐对交替，读 `phase:emitTotal` 墙钟；
- 拒绝 `Check time = 0` 的"检查被跳过"假样本（对齐 r81 P0-4 防伪快断言）。

同二进制控制组（`--env-a` 与 `--env-b` 都为空），12 对，结果：

| 指标 | A 中位 | B 中位 | 比值 [CI] | p95 逐对差异 |
| --- | ---: | ---: | --- | ---: |
| `phase:emitTotal` | 0.2290 s | 0.2460 s | 1.074 [0.882, 1.686] | 68.56% |
| `Print time (summed)` | 0.2000 s | 0.2170 s | 1.085 [0.895, 1.974] | 97.42% |
| `Total time` | 1.3580 s | 1.4770 s | 1.088 [0.815, 1.387] | 38.68% |

同一二进制、同一参数，相位墙钟中位差 7.4%，逐对 p95 差 68.56%。C2 目标阈值是 10%，低于本窗口的噪声地板，15 对 CI 无法区分真实收益与噪声。

## 5. C2 前置探针（线程安全）

独立只读调查的结论：print 在结构上可以安全放到 worker 线程，与另一个文件的 checker transform 并行。四条硬约束：

1. 每个 print job 独占自己的 `EmitContext`、`SyntaxPrinter`、`EmitTextWriter`、`SourceMapGenerator`（当前 `FileEmitter` 已满足）。
2. 诊断在投递前快照；同一 `FileEmitter` 内不要让多个 print job 并发读写同一个 `diagnostics` List。
3. 结果由主线程按原 index 串行合并，worker 不直接写外层聚合 List。
4. `program.fileSystem.WriteFile` 是宿主回调，线程安全不由本仓库保证；worker 只做纯 print 计算，`WriteAsync` 留在主线程。

补充事实：printer 完全不访问 `Checker` 实例 / `CheckerLinks` / `TypeContext`；`IncludeReasons` 与 `SpanMap` 发布后不可变；`CompilationCapture.Current` 是 AsyncLocal 且计数器用 Interlocked，worker 上 `Measure("print")` 安全。

这条探针说明 C2 在架构上可做，但不说明在本窗口可验证。

## 6. 门禁判定与下一步

G0（测量环境可用，控制组 p95 ≤10%）判定：**未过**。实测 p95 区间 22.67%~68.56%。

按方案 §4 出口与 §12 建议，本轮不做 C2 原型、不做表示层原型、不做全仓 struct 化。下一步不是换一个更灵敏的统计量，而是修测量环境：

1. 暂停/避开 `AUEPMaster` 等后台负载，重跑两批同二进制控制组，确认 p95 稳定 ≤10%。
2. G0 通过后，先实施 C2 原型（`TSHARP_PRINT_PIPELINE=inline|worker` 同二进制开关），用相位配对脚本验 ck1 emitTotal ≥10%，再跑端到端两批 CI。
3. C2 通过后，才进入表示层单子图原型，判定门槛仍是 ≥10% 检查相位收益。

## 7. 本轮产物

| 文件 | 用途 |
| --- | --- |
| `.ai/scratch/r94-samebinary-ck24-batch{1,2}.log` | 两批同二进制复测日志 |
| `built/perf-r94/AB-samebinary-ck24-batch{1,2}/summary.json` | 两批完整配对数据 |
| `.ai/scratch/r94-c2-baseline-phases.txt` | ck1/2/4/8 相位基线 |
| `.ai/r94-phase-paired.mjs` | 相位配对测量脚本（可复用） |
| `.ai/scratch/r94-phase-control/summary.json` | 相位噪声地板证据 |
| `.ai/perf-ledger.md` | r94 阶段 0 条目 |
| `.ai/state.md` | 状态置为 blocked，记录恢复条件 |
