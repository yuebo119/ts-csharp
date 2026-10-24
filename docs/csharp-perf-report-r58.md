# r58：config 相位三因子（glob 匹配零分配 / 展开后处理 O(n) / RealPath 链接感知）

| 项 | 值 |
| --- | --- |
| 日期 | 2026-10-24 |
| 轮次 | r58 |
| 主题 | config 相位（FindConfig + Parse + include 展开）三因子修复 |
| 提交 | 92e21e2（FilePattern）、da6d4e1（ConfigParser）、d97d935（FileMatcher） |
| 状态 | 已发布（BYTECHECK-OK + safety ⊆ 基线 + ARCHITECTURE-OK + AB2 4 项 CI 排除 1.0） |

## 1. 触发：外部同机横评暴露的测量盲区

对 hozuki/tsc7-cs（tsgo 的 1:1 结构镜像移植）做同机同批 23 负载配对横评（批 `built/perf-cross/AB1-cross`，双侧 NativeAOT + ServerGC + DATAS off，23 负载 × 15 对，逐对产物断言全过）显示本仓在 20 个负载中位更慢，其中 config 相位读数（`--extendedDiagnostics`，只比方向）异常醒目：

| 夹具 | 本仓 Config time | tsc7-cs Config time |
| --- | ---: | ---: |
| medium（64 文件） | ~7ms | ~1ms |
| tiny-files（512 文件） | ~53ms | ~3ms |
| host-paths（2 文件 + 10 层深树） | ~34ms | ~1ms |

host-paths 单变量分解（`probe/decomp.mjs`，无旗标配对）把 41.5ms 的差距钉开：显式 files 表替掉 include glob 后本仓 103.7→68.3ms（glob 贡献 ~35ms），浅路径替深路径后 103.7→70.1ms，换 ASCII 路径只省 5ms，去掉缺失导入不变。**差距主体 = glob 展开 × 目录深度**，与启动/substrate 无关——这修正了 r30 把 host-paths 归为「启动地板、不可修」的定性（表2 已加更正注记；tsc7-cs 同负载 57.0ms ≈ r28 批 Go 参考的 58ms）。

## 2. 三因子与源码落点

微探针 `probe/ConfigProbe.cs`（引用本仓 dll 分段计时，Debug-JIT，只取相对量）把 Parse 钉开，三因子各自对应一段机制：

| 因子 | 机制 | 落点 | Debug 探针效果 |
| --- | --- | --- | --- |
| a | `FilePattern.Matches` 每次调用重切整条路径、每路径组件分配 2 个 `bool[]`（NFA 活跃集），512 文件 × 多模式放大 | `Hosts/FilePattern.cs` | 匹配路径零分配 |
| b | 展开后处理 O(n²)：`wildcards`（List）每文件 `Contains` 线性扫 + `RemoveAll` 谓词内 `stem + e` 每存量元素分配 | `Configuration/ConfigParser.cs` | 512 文件 Parse 96.4 → **12.0ms** |
| c | `ReadDirectory` 每目录做 `RealPath` 进 visited，而 RealPath 在大小写不敏感分支**逐组件枚举父目录**做归一（实测 1.9ms/次） | `Hosts/FileMatcher.cs` | 深树 ReadDirectory 36.0 → **3.7ms** |

- **a（92e21e2）**：`Matches` 改为 span 组件枚举（`PathComponents` ref struct，根分量 + 非空分量，与原 `Components()` 逐位同形）+ 双缓冲 NFA（stackalloc，>1024 分量回退堆数组）。`**` 分支的空分量语义按原 `StartsWith(byte)` 的空串行为保真。
- **b（da6d4e1）**：`wildcardSet`（file→rank 字典）顶替 `List.Contains`；`wildcardStems` 作 `RemoveAll` 的 O(1) 早退门。**受害者判定证明**： Removal 条件是 `p == stem + e`（e 为组内更低优先级扩展名），而 p 若等于 stem+e，则 p 自身的 stem（p 减其最长匹配扩展名）与当前 stem 在 comparer 下相同——故 stem 从未登记过就不可能有受害者，跳过全表扫是安全的。命中 rare 分支时保留原谓词语义逐条回删并同步索引。
- **c（d97d935）**：visited 只对**符号链接/junction**（父目录枚举的 `SymbolicLinks` 回填）与根目录做 RealPath；普通目录的名字来自父目录枚举、拼写与磁盘一致，直接登记。`SymbolicLinks` 未回填的实现按未知处理、退回全量 RealPath 的旧行为（环检测语义不弱化）。

## 3. 门禁与验证

| 门禁 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| `perf-verify.mjs` 8 夹具逐字节（exit code + stdout 哈希 + 发射文件哈希，含 errdense 5000 行诊断与 noEmit 文件列表） | **BYTECHECK-OK**（r58-base == r58-new，对修改前二进制） |
| `run-safety-suite.mjs` 96 旗标 | 95/96，唯一失败 `--npm-process-safety` = 文档基线内（环境不稳定项） |
| `architecture-check.mjs` | ARCHITECTURE-OK（177 边 / 328 手写 public 类型，无新增） |
| S3 反向验证 | 因子 b 回退：12.0→94.1ms；因子 c 回退：3.7→43.0ms。两因子必要性确认 |
| 批次控制组 | AB2 同二进制对照 medianRatio 0.982（1.8% 系统偏置，远小于受影响负载幅度） |

## 4. AB2 全量配对（修改前 AOT vs 修改后 AOT，23 负载 × 15 对，产品配置）

显著变快（bootstrap 95% CI 排除 1.0）：

| 负载 | before | after | ratio | CI |
| --- | ---: | ---: | ---: | --- |
| tiny-files-noemit | 161.5 | 112.7 | **0.698** | [0.659, 0.728] |
| host-paths | 104.2 | 75.8 | **0.728** | [0.698, 0.734] |
| tiny-files | 397.1 | 325.7 | **0.820** | [0.787, 0.923] |
| tiny-files-noemit-on-error | 381.5 | 341.3 | **0.895** | [0.784, 0.974] |

受影响 9 负载 geomean **0.882**（tiny 族 4 + host-paths + medium + declarations + empty/small + incremental-edit）；全部 22 负载（除 incremental-edit）geomean 0.961。huge-file、checkers 族、启动族、工程引用族 CI 均含 1.0（中性），与机制预期一致——本轮只动 config 相位，不动 check/emit/启动。

## 5. 对外部定位的更新（跨批方向性，禁当精确值）

对 tsc7-cs（同机，AB1 与 AB2 跨批）：tiny-files 325.7 vs 309.2、tiny-files-noemit **112.7 vs 160.1（本仓反超）**、tiny-files-noemit-on-error 341.3 vs 326.8（基本抹平）、host-paths 75.8 vs 57.0（比值从 0.584 收敛到 ~0.75）。剩余已知差距：启动常数 ~6ms（镜像 29.4 vs 24.6MB，r54 §5 判环境性）、medium 族的 check/emit 每文件簿记（r39 §11 已仲裁的重复派生族，可共享面为零，不重开）、ck1 emit 每文件 1.2ms vs 0.3ms（同族）。

对 Go：锚点不重写（Go 参考二进制不在本机）。tiny 族（重负载 11 项中占 3）改善预计使重负载均值从 r38 的 x1.384 下移，待空闲机重跑 Go 参考批次后更新 perf-budgets 锚带。

## 6. 边界与移交

- 本轮只动 config 相位三个文件，未触碰关系调用链（r27 表3 约束不适用）；产物逐字节等价已由 8 夹具门禁断言。
- 横评沉淀：`built/perf-cross/` 下 AB1-cross/AB2-r58 批次（summary.json 全量 CI/RSS）、manifests、probe/ 四支脚本（decomp.mjs / phase-probe.mjs / inc-probe.mjs / ConfigProbe.cs），复跑命令见各脚本头注释。
- tsc7-cs 侧两个独立发现留档（非本仓行动项）：其 `incremental: true` 固定 40~50s 病态（空转重跑 42s，本仓 161ms）；其 tsbuildinfo 与本仓差异仅在 lib 年代哈希（TSGO main 的 libs，PR #63608 后少 2 行）。
