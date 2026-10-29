# r81 交接：大工程性能战役的现状与下一步（2026-10-28）

> 用途：给下一次会话的接手起点。当前 HEAD `11b6992`，工作树干净，构建 0 警告 0 错误；门禁末次实跑 safety `SUITE-OK`、架构 `ARCHITECTURE-OK`（177 边 / 328 类型）、逐字节 `BYTECHECK-OK`。
> 权威文档：`docs/csharp-perf-r81-closeout-decision.md`（收尾裁决、结案与待授权项）、`docs/csharp-perf-plan-r81-large-project.md`（方案与全部论证）、`docs/csharp-perf-report-r81-vscode-baseline.md`（测量，§24 到 §31 为最后一次战役的归因与结论）、`.ai/perf-ledger.md`（防重开清单，二十八条）。

## 1 一句话结论

差距主体是「必要工作的每操作常数」，不是重复劳动也不是浪费。万文件负载上本仓 noEmit 为 Go 的 2.4~3.0 倍、tsrs 的 14~18 倍；可回收的分配质量在四族归属测量后判定为「不存在 ≥2 GB 的块」，因此分配目标 `-2 GB` 已正式撤回，改为防回潮线。

## 2 已落地（十项提交，均有门禁或测量证据）

| 提交 | 内容 | 关键数字 |
| --- | --- | --- |
| `91ef551` | types 解析缺口（真实缺陷）：合成包含文件用配置目录而非 cwd | 修前 1 条诊断（检查被跳过），修后 49 条 |
| `541afaf` | checker 数按文件数分级（≥5,000 走 8~16） | 配对三轮中位比 0.910（实际耗时 −9.0%，3/3 同向）；峰值 RSS +9~20%（裁决 A 已追认） |
| `649f8fc` | 图排序段 reasons 合并换 HashSet | O(n×m)→O(n+m)，该块原 813 ms |
| `1b09a46` | `--extendedDiagnostics` 增 `Slowest check` 前十 | 单文件极值：`mapSessionEvents.test.ts` 13.57 s（占检查约 47%） |
| `c6dfd2c` | 同上增 `Slowest emit` 前十 | 最贵单文件发射 1.413 s，emit 求和 88.2 s / 16 属主 |
| `f33c1e5` | `perf-measure` 防伪快断言（Check time ≤0 拒绝出报告） | — |
| `47abef3` | `bigapp` 万文件夹具（10,750 个 .ts、500 个合成包） | Program 17.587 s、分配 4.35 GB、check 3.539 s |
| `81377b5` | 过量属性形状判定路径 + 影子等价验证 | 23 次比对零不一致（专用夹具 4、VS Code 19） |
| `cf62102` | 推断重入去重：类型 Id 组合键 + 去掉每对闭包 | 复现夹具 d149 中位 −26.4%（3/3）；VS Code 中位 −2.1%、极值单文件 −2.9%；门禁全绿 |
| `615a642` | AOT 采样归属观测件 `TSHARP_STACK_SAMPLE=1`（`DiagnosticMethodInfo`） | d149 取 3,332 个样本，关闭时开销中性；解锁 r27 记的「EventPipe 不可用」阻塞 |

## 3 已关账（有数据或裁决依据，勿重开）

- **P1 DFS 段**：五个候选逐一证伪（重复弹出 54 ms、读取 551 ms、RealPath 缓存无实际耗时收益、Message 11 ms、大小写分支 0 命中），残余归到 DFS 自身数据结构的分配与首次触达。
- **P2-3 成员解析**：62.7M 次调用、97.3% 早退、重复率 0%、3.27 KB/次 = 268 字节/成员。
- **P2-4 单文件切分**：语句循环 2.9 ms，延迟通道 10.56 s → 语句级切分证伪。
- **P4 打印侧**：1.01 亿部件 / 174 MB 输出，295 ns/部件；字段压缩无杠杆、纯文本合并上限约 8%（噪声带内）。
- **P3**：裁决 B 不启动（RSS 叠加与特性已移除）。
- **P5**：材料留档 `docs/csharp-perf-p5-representation-decision.md`（check 相位新增存活堆 7.7 GB 占 71%）。
- **P2 分配线**：四族归属测量后撤回（物化路径 114 MB = 0.24%；`relationRelated` 82.8% 是 `CompareAsync` 本体；`variableType` 94% 在推断路径）。

## 4 关键测量锚（同机同负载，可复跑）

| 口径 | 读数 |
| --- | --- |
| VS Code noEmit（16 checker） | 29.6~32.7 s，Go 12.45 s、tsrs 2.05 s |
| 进程分配 / 存活堆 | **47.87 GB** / 11.47 GB |
| 相位 | Config 0.22 s；Program 8.5~9.2 s；check summed 155~171 s；emit summed 88.2 s；GC 停顿 6.7~7.4 s |
| 打印吞吐 | 4.1 MB/s（174 MB ÷ 42.2 s） |
| 单文件检查极值 | 13.57 s（47%）；第二名 6.04 s |

## 5 路径状态（三条全部有终局结论）

- `a` **已归档**（r81 §17 关闭）。分配防回潮线 ≤47.9 GB，四族 Own 分配不得上升。
- `b` **已证伪关闭**（plan §18.1）。自建成员表与 `symbol.Exports` 逐项对拍：465,261 次里一致仅 4.6%、大小不一致 95.4%，延迟物化不能靠「不置 `MembersResolved`」；收益上限也只有 114 MB（0.24%）。不再等待授权。
- `c` **定价四步已全部完成**（`docs/csharp-perf-c-main-path-decision.md`）。第 1 步：帧级耗时在 AOT 上可读（`huge` 上 `relationCompare` 0.814 s、`checkerRelated` 0.803 s、`relRecurse` 0.735 s、`recStamp` 0.714 s）。第 2 步：`RelationOperation` 两个引用型构造参数声明顺序对调，10 对同批两臂中位比 1.0038、两臂各 5 对 → **纯字段换序中性**。第 3 至 4 步：**r27 的布局扰动税不是普遍规律**，不基于布局立项；重构收益只能来自算法层原型（`CompareAsync` 本体或 `objectCheckExpr`），需独立开工、独立门禁。
- **动手前置（三条缺一不可）**：一个明确的算法层假设、该假设的帧级分配与耗时表、一次隔离巨文件批次的两臂读数。
- **两项收尾裁决已答复并闭环（2026-10-28）**：分配 −2 GB 维持撤回、检查器主路径重构不立项，答复见 `docs/csharp-perf-r81-closeout-decision.md` §0。改走「授权新战役」只有两条路：用户直接授权，或该文档 §2 的重开触发器第一条（有界改动的原型拿到 ≥5% 端到端）被满足。
- **本案已结案（同一文档 §4）**：noEmit ≤24 s（末次中位 28.72 s）与 Program ≤4.5 s（8.5 s）两条承诺记为未达成，r81 名下不再有未决项；重启第一动作 = 用 `615a642` 采样件在多热入口布点归因。
- **结案的用户侧依据仍缺（2026-10-30）**：该结案为执行方单方记录，会话中从未出现用户对「接受结案」或「授权整层重写」的原话；2026-10-30 以二选一形式征询一次，未获答复。处理方式：维持不启动整层重写、维持两条承诺为未达成、不对外宣告本案完成。同日修掉裁决记录 §0.1 与 §0.4 的一处自相矛盾（第三行「授权重写」勾选状态与 §0.4「不启动」冲突，已在行内注明该授权随分轮形态用尽）。下一会话不要重复向用户索要同一句裁决超过一次。
- **对齐计划已终止（`docs/csharp-perf-inference-parity-plan.md`）**：阶段 0 基线锁定、阶段 1 上限探针 −0.2% 关闭、阶段 2 读码确认结构等价、3 至 4 前提缺失，累计 0%。月计整层重写由裁决记录 §0.4 裁决不启动；推翻需附原型或书面授权，第一步仍是先补归因手段。

## 6 环境与产物

- 对比二进制：`built/perf-head-r80/`（r80 HEAD）、`built/r81b`（含 checker 分级）、`built/r81z`（含形状判定）、`built/perf-go/`（Go 参考，go1.27.3 重建）、`built/perf-tsc7cs/`。
- 门禁基线标签：`r81-slowest`、`r81-emit`、`r81-shape`、`r81-shape2`（`built/csharp/perf-fresh/verify/`）。
- 测量脚本与原始输出：`.ai/scratch/vscode-scale/`（`measured.md`、`run-bench.ps1`、`bench-rounds.sh`、`bench-emit.sh`、`compare-emit.mjs` 与各轮 txt）。
- 夹具重建会作废旧 verify 标签，恢复用 `node csharp/tools/perf-fixtures.mjs`（整目录重建）。
