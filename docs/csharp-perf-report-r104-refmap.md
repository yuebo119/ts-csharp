# r104：RefMap 单数组条目与 AOT managed-bytes 双峰观察

> **元数据** ｜ 类型: report ｜ 日期: 2026-12-17 ｜ 轮次: r104 ｜ 主题: p2-refmap
> 基线：r103-final；产物：`built/r104-final`。

## 1. 结论

1. `RefMap<TKey,TValue>` 内部由 `keys[]` + `values[]` 两个数组改为单个 `Entry[]`（`Key`/`Value` 两个引用字段）：
   - 一次扩容只分配一个数组（少一个数组头与一次分配调用），键值位于同一槽位；`GetValueRefOrAddDefault` 在扩容前缓存哈希，扩容后不再重算。
   - `IdentityKeys.Hash` 增加 `AggressiveInlining`，哈希雪崩算法不变（顺序 Id 与线程块身份哈希的低位分布需求保持）。
2. 确定性分配（同轮交替 3 次中位；huge 另有 10 次复查）：
   - medium：r103 中位 46,949,000 → r104 中位 **46,913,840 B（−35,160 B，−0.075%）**。
   - huge-file：r103 5 次中位 251,847,656；r104 10 次中位 251,860,768（+13,112 B，+0.005%，噪声级）。
   - Types/Symbols/Instantiations 全等。
3. **AOT managed-bytes 双峰观察（P2 口径解释进展）**：
   - 同一 `r104-final` huge-file 的 10 次运行中，`CLR managed bytes` 8 次为约 **105.35 MB**（105,343,904～105,353,936），2 次为约 **85.03 MB**（85,028,168 / 85,032,072）；`r103-final` 5 次均为约 105.34 MB。
   - 低峰 85.03 MB 与早先同一托管构建 CoreCLR（`DOTNET_gcServer=1` 84,966,768 B / `=0` 84,952,808 B）几乎一致。
   - **二次 GC 探针**（临时 `built/r105-gcprobe`，已从源码撤除）：在 `Statistics` 采样前显式执行 `GC.Collect(2, Forced, blocking, compacting)` + `WaitForPendingFinalizers` + 再 `GC.Collect` 后分别读取 `GC.GetTotalMemory(true)`。AOT huge 8 次运行 `first == second` 全部成立：5 次约 105.33～105.35 MB，3 次 85,030,128～85,042,960 B；CoreCLR huge 为 `first=84,961,600 / second=84,961,272`。
   - 事实：差异不是可回收垃圾或终结器积压（二次强制紧凑收集读数不变），而是某些运行时刻约 20.3 MB 对象仍被根保留；推断：NativeAOT 与 CoreCLR 的根枚举差异（很可能 NativeAOT 线程栈/异步恢复点的残留根）使部分已死 AST/检查数据在采样时仍可达，具体根路径与触发条件尚未定位。仍以 RSS 与 `CLR allocated bytes` 为内存判据。
4. 峰值 RSS（harness 5 对，r103→r104）：medium 66.91→66.96 MiB（+0.076%）、huge 254.00→254.09（+0.035%）、declarations 61.63→61.73（+0.158%）、medium-checkers-1 64.02→64.03（+0.018%）、version 12.38→12.43（+0.442%），属小量级波动。控制组 p95 36.07%、中位比 0.9875，耗时不可宣告。
5. 门禁：Release 0/0；10 夹具 `BYTECHECK-OK (r93-base-fixed == r104-final)`；safety 95/96 + content-mappers exit 0；架构 169 边/305 类型。

## 2. 变更明细

| 项 | 文件 | 说明 |
| --- | --- | --- |
| RefMap 单数组 | `RefMap.cs` | 私有 `Entry` 结构 + `Entry[]? entries`；`TryGet`/`GetValueRefOrAddDefault`/`Remove`/`Grow` 单槽位寻址；删除 `keys`/`values` 双数组 |
| 扩容哈希复用 | `RefMap.cs` | `GetValueRefOrAddDefault` 在扩容前计算 `int hash = Hash(key)`，扩容后复用 |
| 哈希内联 | `RefMap.cs` | `IdentityKeys.Hash` 标记 `MethodImplOptions.AggressiveInlining` |

## 3. 验证与复现

| 门禁/测量 | 结果 |
| --- | --- |
| `dotnet build TypeScript.slnx -c Release` | 0 警告 0 错误 |
| 10 夹具逐字节（`r104-final` AOT） | `BYTECHECK-OK (r93-base-fixed == r104-final)` |
| safety 96 flags | 95/96 pass（`--npm-process-safety` ⊆ 基线），content-mappers exit 0 |
| 架构门禁 | `ARCHITECTURE-OK (169 edges, 305 hand-written public types)` |
| 确定性分配 3 次中位 | medium 46,949,000→46,913,840 B（−0.075%）；huge 251,847,656→251,860,768 B（+0.005%） |
| AOT managed bytes huge 10 次 | 8 次约 105.35 MB，2 次约 85.03 MB；与 CoreCLR 约 84.95 MB 对照 |
| 二次 GC 探针（AOT 8 次 / CoreCLR 1 次） | AOT `first == second` 全部成立，5 次约 105.34 MB、3 次约 85.03 MB；CoreCLR 84,961,600 / 84,961,272；排除未回收垃圾/终结器积压 |
| RSS 5 对 | 见 §1 第 4 条；控制组 p95 36.07% |

```sh
cd csharp
dotnet build TypeScript.slnx -c Release
dotnet publish src/TypeScript.CommandLine/TypeScript.CommandLine.csproj -c Release -r win-x64 \
  -p:PublishAot=true -p:IlcInstructionSet=native -p:EmbedTypeScriptLibraries=false \
  -p:UseSharedCompilation=false -o ../built/r104-final
cd ..
node csharp/tools/perf-verify.mjs --label r104-final --binary built/r104-final --compare r93-base-fixed
node csharp/tools/run-safety-suite.mjs
node csharp/tools/architecture-check.mjs
node csharp/tools/performance-cli-local.mjs \
  --baseline-manifest built/perf-r95/manifest-r103-final.json \
  --manifest built/perf-r95/manifest-r104-final.json \
  --samples 5 --server-gc --filter '^(version|medium|medium-checkers-1|declarations|huge-file)$' \
  --directory built/perf-r95/AB-r104-vs-r103
```

## 4. 剩余

- P2 克隆 census 与削减见 r105；AOT managed-bytes 双峰已排除未回收垃圾/终结器积压（二次强制 GC 读数不变），剩余差异定位到 NativeAOT 运行时刻的根保留（疑似线程栈/异步恢复点残留根），具体根路径待独立探针。
- P3/P0 不变。
