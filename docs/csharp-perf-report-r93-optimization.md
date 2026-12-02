# r93：全面优化实施与收口报告

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-02 ｜ 轮次: r93 ｜ 主题: comprehensive-optimization
> 基线：r92 报告 `docs/csharp-perf-report-r92-tsrs-latest.md`；分支 `perf/r92-tsrs-analysis`；最终源码 `5a2e0bc`。
> 原则：每项独立提交、同二进制优先、逐字节产物等价、safety 与架构门禁同过；没有净收益的改动回退。

## 1. 结论

1. **五项优化落地**：必填 tuple spread 批量拷贝、build 图 config 复用、build 内 lib parse/bind 复用、原始联合交集 membership mask、版本命令启动快路径。
2. **四项经实测回退**：OrderedArray TypeMapper、打印器 nodeEndDepths、transform 单次特性扫描、NonNullableUnion facts 摘要。
3. **两项暂缓**：跨文件 print worker、module-specifier exports memo；另有 N5/N4/C8 因缺少目标负载或收益证据不实施。
4. **最终 21 负载对 r92 基线 geomean 0.9939**，约 −0.6%，多数负载 CI 含 1.0。确定性的收益集中在大构建图、联合交集密集负载和 version 命令，不在通用 21 负载。
5. **对 tsrs PGO 的最终同批 geomean 为 1.4189**，追平需总体再降 **29.5%**。该批控制组 p95 39.87%，与 r92 的 1.4550 只作方向比较，不作跨批精确结论。
6. **25 夹具 bytecheck 仍阻塞**：历史脚本与夹具集未留存，当前 `perf-verify.mjs` 实际为 10 夹具。本轮没有把 10 夹具结果标成 25/25。

## 2. 已落地

| 项 | 提交 | 机制 | 证据 |
| --- | --- | --- | --- |
| N3 tuple spread | `4f4bfb1` | 全必填 spread 用 AddRange，更新 lastRequired | 定向 51 对中位比 0.9837；分配 36.55→36.28 MB（−0.71%）；标准负载 CI 含 1.0 |
| C3 build config | `03198f5` | ProjectBuilder 已解析 config 注入 ProjectReferences | 20 工程构图 31 对中位比 **0.4421**，31/31 更快；两工程标准负载 CI 含 1.0 |
| C4 build lib cache | `8e94b36` | build 生命周期内复用 library parse+bind | 20 工程构图 31 对中位比 **0.7834**，31/31 更快；标准 pr 族 CI 含 1.0 |
| N1 union mask | `60fc4d7` | 每成员 u64 记录所属 union，归并有序 run | 300×256 交集负载 31 对中位比 **0.6366**，31/31 更快；分配 128.65→120.11 MB（−6.6%） |
| C7 version fast path | `5a2e0bc` | 精确 `--version`/`-v` 在构造命令前返回 | 31 对中位比 **1.062**，CI [0.919,0.985]；其余负载 CI 含 1.0 |

辅助提交：

- `877dba3`：基准驱动支持 `--reference-env` / `--candidate-env`，可对同一二进制做环境变量 A/B。
- `eb9e6f1`：bytecheck 归一化二进制库目录，修复不同构建目录下 `--listFiles` 假差异。

## 3. 回退与暂缓

### 3.1 已回退

| 项 | 结果 | 回退原因 |
| --- | --- | --- |
| N2 OrderedArray TypeMapper | 800 次创建/1200 次查找的定向负载，101 对中位比 0.9994 | 无净收益；二分未跑赢线性查找，保留会增加分支与开关成本 |
| C1 打印器 nodeEndDepths | tiny-files 51 对中位比 1.0191；medium/huge CI 含 1.0；分配略升 | 部件减少未转化为吞吐，额外深度栈抵消收益 |
| C6 transform 单次扫描 | huge-file 中位比 0.997，其余 CI 含 1.0 | 只影响达到 512 语句阈值的文件，无可测净收益 |
| N8 NonNullableUnion facts | 定向 51 对中位比 0.9992，分配在噪声内 | 不为无收益路径占用 ObjectFlags 位并增加摘要维护 |

### 3.2 暂缓

| 项 | 暂缓原因 |
| --- | --- |
| C2 跨文件 print worker | 现有串行路径已重叠文件内 JS print 与 declaration transform；跨文件收益需拆分 FileEmitter，重做诊断快照、写入顺序和取消回滚。重叠上限约 20~35 ms，当前控制组噪声 30% 左右，风险收益不成比例 |
| C5 module-specifier exports memo | 当前 21 负载没有 exports-heavy 场景；memo key 必须覆盖 package root、target、最终 mode 与 conditions，缺目标负载时无法验证 |
| N5 声明 emit 死工作 | 需按可见性查询、映射释放、resolution mode、owner 并行拆成多个子项，本仓尚无对应 profile；不能用 tsrs 外部数字代替 |
| N4 key-property 剪枝 | 需要 ITupleTypeHost/TypeAlgebra host 增加 unit-property 查询，且当前无 discriminant-heavy 夹具证明命中率 |
| C8 clean 工程空诊断快路径 | 预期低于 1 ms；未测到 clean 侧 ≥1 ms 前不立项 |
| N6 条件惰性化、N7 tuple 参数共享 | 按计划只保留隔离原型，不进入默认实施；会改变 TS2589 计数或符号身份 |

## 4. 最终 21 负载累计变化

15 对交替，最终二进制对 r92 基线。控制组 p95 41.30%，机器负载高，只按每行 CI 判读。

| 负载 | r92 ms | 最终 ms | 基线/最终 [95% CI] |
| --- | ---: | ---: | ---: |
| version | 75.92 | 75.85 | 1.001 [0.898, 1.067] |
| empty-project | 82.13 | 82.92 | 0.990 [0.911, 1.095] |
| small-first-diagnostic | 98.35 | 97.27 | 1.011 [0.943, 1.072] |
| medium | 146.25 | 137.94 | 1.060 [0.809, 1.008] |
| declarations | 125.77 | 123.76 | 1.016 [0.938, 1.026] |
| tiny-files | 359.23 | 367.89 | 0.976 [0.958, 1.045] |
| huge-file | 568.69 | 557.83 | 1.019 [0.951, 1.022] |
| host-paths | 87.60 | 87.81 | 0.998 [0.969, 1.035] |
| tiny-files-noemit | 124.03 | 125.19 | 0.991 [0.933, 1.034] |
| tiny-files-noemit-on-error | 453.78 | 418.71 | 1.084 [0.895, 1.010] |
| tiny-files-incremental-edit | 475.04 | 462.90 | 1.026 [0.876, 1.054] |
| medium-checkers-1 | 293.32 | 304.62 | 0.963 [0.934, 1.143] |
| medium-checkers-2 | 198.52 | 218.63 | 0.908 [1.018, 1.148] |
| medium-checkers-4 | 150.66 | 163.05 | 0.924 [1.002, 1.152] |
| medium-checkers-8 | 147.62 | 143.28 | 1.030 [0.886, 1.096] |
| medium-256m-heap-setting | 175.88 | 172.92 | 1.017 [0.898, 1.087] |
| project-references-clean | 100.13 | 94.95 | 1.055 [0.912, 0.975] |
| project-references-noop | 90.21 | 85.94 | 1.050 [0.912, 1.070] |
| project-references-implementation | 95.71 | 96.26 | 0.994 [0.983, 1.047] |
| project-references-declaration | 111.73 | 109.25 | 1.023 [0.898, 1.089] |
| project-references-config | 93.22 | 93.84 | 0.993 [0.863, 1.076] |
| project-references-package | 103.65 | 99.37 | 1.043 [0.915, 0.991] |

- 21 项 geomean（最终/基线）：**0.9939**。
- CI 排除 1.0 的正向项：project-references-clean、project-references-package。
- CI 排除 1.0 的负向项：medium-checkers-2、medium-checkers-4。N1 隔离批控制组 301%，无法判读；需在安静窗口复测后再定性，不能现在归因于 N1。
- project-references 两个正向项与 C3/C4 的定向大图收益方向一致，但标准两工程图仍不足以单独宣告。

## 5. 对 tsrs PGO 的最终差距

15 对交替，同批 tsrs PGO 版。控制组 p95 39.87%。

| 分组 | 本仓/tsrs geomean |
| --- | ---: |
| 启动 3 项 | 1.2706 |
| medium 7 项 | 1.5607 |
| tiny-files 3 项 | 1.1063 |
| project-references 6 项 | 1.4388 |
| 全部 21 项 | **1.4189** |

- 追平需总体再降 **29.5%**。
- huge-file 本仓仍快 2.409 倍；tiny-files-noemit 比值 0.988，CI 含 1.0。
- 与 r92 的 1.4550 相比方向改善，但两批控制组分别为 39.87%/21.75%，不能作精确跨批结论。

## 6. 验证与门禁

每项产品改动均执行：

1. `dotnet build TypeScript.slnx -c Release`：0 警告 0 错误。
2. 对应 focused safety/corpus：emit、program-emit、incremental、project、watch、checker algebra、checker instantiation。
3. `perf-verify.mjs --compare r93-base-fixed`：当前 10 夹具逐字节一致。
4. 触碰增量时 `perf-verify-incremental.mjs --compare r93-base-inc`：4 轮、128 产物、buildinfo 一致。
5. `run-safety-suite.mjs`：96 flags，失败集合不越界。
6. `architecture-check.mjs`：176 边、328 公开类型。
7. N1 额外用 `TSHARP_UNION_SHADOW=1` 跑 bytecheck 与 safety，mask 与 legacy 逐结果一致；代数断言从 153 增至 161。

25 夹具 full gate 未执行，原因见 §1 与 r92 报告 §9。不能把当前 10 夹具写成 25/25。

## 7. 下一步

1. 在安静窗口复测 medium-checkers-2/4，确认累计批中的负向 CI 是否环境噪声。
2. 若要继续追 tsrs，优先做 C2 的完整跨文件 print 流水线原型，并配诊断快照与取消回滚门禁。
3. C5/N5/N4 需要先补目标夹具：exports-heavy、declaration-heavy、discriminant-heavy，再按探针决定。
4. 表示层重写仍是追平大头的结构性路径，但继续受 r90 用户裁决约束。

## 8. 复现

```sh
cd csharp
node tools/performance-cli-local.mjs \
  --baseline-manifest ../built/perf-r92/manifest-csharp.json \
  --manifest ../built/perf-r93/manifest-final.json \
  --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory ../built/perf-r93/AB-final-vs-r92

node tools/performance-cli-local.mjs \
  --manifest ../built/perf-r92/manifest-tsrs-pgo.json \
  --go-executable ../built/perf-r93/pkgs/final/lib/tsgo-cs.exe \
  --samples 15 --server-gc --filter '^(?!help$).*' \
  --directory ../built/perf-r93/AB-final-vs-tsrs-pgo
```

定向脚本与原始结果保存在 `.ai/scratch/r93-*.mjs|json` 与 `built/perf-r93/`。
