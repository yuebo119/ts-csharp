# VS Code 真实工程四方编译对比（r63 节点，2026-10-25 本机实测）

> **元数据** ｜ 类型: report ｜ 日期: 2026-10-25 ｜ 主题: real-world-vscode-4way
> **负载**：VS Code 源码 `C:\dev\GitHub\vscode`（main 检出），`src/` 共 **10,814 个 TS 文件 / 222 MB**，使用其自带 `src/tsconfig.json`（strict、ES2024、nodenext、无 noEmit、outDir `../out/vs`）。
> **依赖就位**：`@webgpu/types`、`trusted-types`、`@types/{mocha,semver,sinon,winreg,wicg-file-system-access}`（npm --no-save 安装）+ electron `43.8.3` 的 `electron.d.ts`（27,438 行，unpkg 拉取置于 `.build/typings/`，按其 `.npmrc` pin 版本）。四个编译器跑**同一目录同一配置**。
> **编译器**：与四方表（`csharp-perf-report-r63-comparison-fourway.md` §0）完全相同的四个生产二进制——Go 参考（`7.1.0-dev`，`6ed638d3a5`，noembed）、本仓 r63（`7.1.0-dev`，`8dff569`，AOT）、tsc7-cs（`7.1.0-dev`，`107ded1`，AOT 内嵌）、tsrs（`7.1.0-beta`，`0.19.0-ts7.1.0-beta`，cargo release）。
> **口径**：主口径 = `--noEmit` 全量类型检查（配对交替 7 对取中位，共享 src，无状态文件）；辅口径 = 默认完整编译（emit 10,818 文件，顺序单次）。本机 Ryzen 9 8945HX 16C/32T。

## 1. 主表：noEmit 全量类型检查（配对 7 对中位墙钟）

| 编译器 | 版本 | 墙钟 (ms) | 对 Go 比值 | 峰值 RSS (MB) | 诊断输出 |
| --- | --- | ---: | ---: | ---: | --- |
| **Go 参考** | 7.1.0-dev | 12,542 ~ 13,590（三批基准臂） | 1.000 | 9,116 | 73 行错误（基准集合） |
| **本仓 r63** | 7.1.0-dev | 33,286 | **2.654** | 14,423 | **298 行**（集合差异，见 §3） |
| **tsc7-cs** | 7.1.0-dev | 20,703 | **1.530** | 13,754 | 75 行（与 Go 差 2 行） |
| **tsrs** | 7.1.0-beta | 2,436 | **0.182（5.5× 快于 Go）** | **3,302** | 73 行，与 Go **逐字节相等** |

## 2. 辅表：默认完整编译（emit，顺序单次）

| 编译器 | 墙钟 (ms) | emit 产物 | 产物与 Go 对比 |
| --- | ---: | --- | --- |
| Go 参考 | 15,371~18,199 | 10,818 文件 / 174.3 MB | 基准（digest `d87d3d7a…`） |
| 本仓 r63 | 48,050 | 10,818 文件 / **5.85 GB** | **不等：路径双重嵌套（`out/vs/vs/…`）+ 注释爆炸（单文件 94 MB / 92 万行），见 §3** |
| tsc7-cs | 26,961 | 10,818 文件 / 174.3 MB | **逐字节全等** |
| tsrs | 3,539 | 10,818 文件 / 174.3 MB | **逐字节全等** |

（r63 的 48s 墙钟含写 5.85 GB 的 IO，其检查相位真实成本以 §1 的 33.3s 为准。）

## 3. 本仓 r63 在 VS Code 负载上暴露的两个缺陷（新发现，待立项）

1. **emit 注释爆炸 + 输出路径双重嵌套**：对挂多个 leading 注释（版权头）的 import 声明，打印器把注释在 `import /*…*/` 内反复拼接（`agentService.test.js` 92 万行 / 94 MB）；且输出落在 `out/vs/vs/…`（rootDir 未显式设置 + include 含 `./vs/**` 的组合形态，合成夹具 25 个未覆盖）。诊断输出另有 298 行 vs Go 73 行的集合差异（含 TS2352 等本仓特有报错，逐条归因待后续轮）。
2. 上述均为**正确性/兼容性问题**，与性能并列呈现：性能数字真实，但本仓在该负载上尚不能产出与参考一致的编译结果。

## 4. 结论

- **tsrs 断层级领先**：比 Go 快 5.5 倍、峰值内存仅其 36%（3.3 GB vs 9.1 GB，与 Cloudflare「内存 −70%」宣称方向一致），且产物与诊断与 Go 逐字节全等。Rust 表示层的优势在万文件真实工程上比合成夹具（重负载 0.840）进一步放大。
- **两个 C# 移植均慢于 Go**：tsc7-cs 1.53×、本仓 r63 2.65×。合成夹具上的相对关系（tsc7-cs 略快于本仓）在真实工程上放大到 1.73×（20.7s vs 33.3s）：万文件负载把每文件常数（config、增量簿记、emit 分发）与检查扩展性差异成倍放大，与本仓已知待勘项（ck1 每文件常数、pr 编排）方向一致。
- 本仓 r63 的正确性短板（§3）在合成夹具上不可见——真实工程负载的价值即在于此，两个缺陷建议随 LiteralShape 期 A 之后的轮次一并立项修复。

## 5. 复现

```sh
# 依赖就位（一次性）：见元数据段；四个二进制见四方表 §0
node csharp/built/perf-cross/probe/vscode-pair.mjs r63,tsc7,tsrs 7   # noEmit 配对
node csharp/built/perf-cross/probe/vscode-smoke.mjs                  # emit 口径 + 产物 digest
node csharp/built/perf-cross/probe/vscode-rss.mjs                    # 峰值 RSS 轮询
```
