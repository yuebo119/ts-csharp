# TypeScript v7.1.2 对齐方案与任务清单

> 结论先行：**与 TypeScript v7.1.2 对齐已完成并收口**。379 个账本提交中 261 项已验证 `[x]`、133 项判定无需 C# 改动 `[-]`，待办 0；v7.1.2 checker-corpus `--mode single --diagnostics` 14110/14110 配置全部详细诊断一致（0 差分），其余 oracle 差分、冻结数据、Release/架构/安全/逐字节/生成器等门禁全部通过。唯一保留项是 Go oracle 导出阶段 23 个 `reference-failed` 配置（Go bridge 导出异常，非 C# 候选差异，详见 M5-2）。
>
> 完整提交级账本见 [.ai/v712-alignment-ledger.md](../.ai/v712-alignment-ledger.md)。

## 1. 差距量化（基线审计，2026-12-19）

### 1.1 上游范围

| 项目 | 当前固定点 | 目标参考 |
| --- | --- | --- |
| 提交 | `f29aeb9f825d96feea27841f3f7342dbf0df68a8` | `715a8bf8d11b6ffac48be74167ea8caefa09e7a7`（tag `v7.1.2`） |
| 日期 | 2026-09-19 | 2026-12-17 |
| 版本号 | `7.1.0-dev` | `7.1.2` |
| 区间提交 | — | 456 个（全部），`tsc/internal` 371 个 |
| 非测试源码提交 | — | 379 个（含 cmd / tools 生成脚本 / 客户端，`tsc/internal` 362 个） |
| 核心 Go 源码改动 | — | 231 文件，+25,379 / −17,558（不含测试、fourlash、本地化、lib） |

按子系统（`tsc/internal` 非测试，排除生成与本地面化资源）：

| 子系统 | 文件 | 行变化 | 触及提交 |
| --- | ---: | ---: | ---: |
| 检查器 `checker` | 26 | +4,920 / −2,967 | 96（含交叉领域） |
| 语法/绑定/AST/变换/打印/源映射 | 58 | +8,167 / −1,797 | 22（语法/AST/Binder） + 36（发射类，有交叉） |
| 模块解析/配置/核心/输出路径 | 54 | +7,794 / −4,685 | 24 |
| 语言服务/LSP/API/客户端 | 79 | +7,976 / −8,040 | 25 + 29（有交叉） |
| 执行/项目/增量/宿主/content mapper | 107 | +7,810 / −3,410 | 24 |

### 1.2 直接可观测的差距

| 资产 | 当前 C# | v7.1.2 | 差异 |
| --- | --- | --- | --- |
| 版本输出 | `7.1.0-dev` | `7.1.2` | 版本常量、README 示例落后 |
| 诊断消息目录 | 2,213 条 | 2,247 条 | 净增 34 条（上游 `diagnosticMessages.json` 2137→2247，旧 `extraDiagnosticMessages.json` 已并入） |
| 内嵌 lib | 108 个 | 116 个 | 新增 `es2026.*` 9 个、`esnext.iterator/modulesource/promise` 3 个；删除 `esnext.array/collection/error/typedarrays` 4 个；100 个既有文件修改（DOM、decorators、iterator 等） |
| 编译器选项 | 旧 `declscompiler.go` 驱动 | `tools/scripts/tsc/options.ts` 生成 | 新增 `disableDynamicImportExtensionRewriting`、`plugins`（类型化为 `PluginImport[]`）；选项/shcema/声明/帮助全部由新模型生成 |
| AST schema | 192 节点 / 380 kind | 193 节点 / 380 kind | 新增 `SourceKeyword`、撤销 `ImmediateKeyword`；`CaseOrDefaultClause` 拆为 `CaseClause` / `DefaultClause`；多处字段 optionality 与基类继承修正 |
| LSP 协议 | 旧 `lsp_generated.go` | 重新生成 | 生成协议变化 + content mapper fallback 覆盖、URI 规范化、`workspace/symbol` 崩溃修复等 |
| API 协议 | v9 AST / 旧 dispatch | v10 协议夹具 + 新方法族 | `proto.go` 大幅改动：项目/节点 handle、checker 查询、node builder、AST/Resolution utility、build orchestrator、module resolver、WASM reactor 等 |
| 客户端 | `packages/typescript` 旧快照 | 新版 | `enums/` 目录迁移、移除 `imports`、VSCode/WASM transport、`protocol.generated.ts`、客户端性能协议 |
| content mapper | 旧实现 | 新子系统面 | manifest schema、`include` glob、`extension`、输出扩展名、workspace 信任边界、project/引用映射、LSP fallback、`nodeExecutablePath` |
| 验证工具 | 绑定旧固定点与仓内 `tsc/` 路径 | 需外部参考树 | `common.mjs` 固定 `f29aeb9`；生成器/`freeze-reference` 假定上游树在仓库根内（拆分后已不存在） |

### 1.3 对齐定义（完成判据）

1. 参考固定点、版本号、生成资产全部指向 `715a8bf8` / `7.1.2`，且 `verify-generators` 在外部参考检出下可重复通过。
2. `tsc/internal` / `tsc/cmd` / `packages/typescript` 在区间内所有**可观测行为变化**已移植到 C#；纯 Go 内部重构（arena、record 布局、Go 性能优化）经判定不影响 C# 行为者记入账本并说明理由。
3. 以 v7.1.2 Go 参考二进制为 oracle 的差分套件通过：诊断/类型/符号、JS/声明/源映射发射、API 协议、LSP、build-info/增量、content mapper。
4. 现有产品门禁通过：`dotnet build TypeScript.slnx -c Release` 0 警告 0 错误；safety 套件；逐字节产物门禁；架构边界；生成器新鲜度。

## 2. 对齐方案

分五个里程碑串行推进，每个里程碑有独立验收，避免在 362 个提交上一次性重写后再统一排错。

### M0 基线与工具链（0.5 天）

| 任务 | 内容 | 验收 |
| --- | --- | --- |
| M0-1 | 引入可配置外部参考根：`common.mjs` 导出 `referenceRoot`（`TS_REFERENCE_ROOT`，默认 `root`），所有 `generate-*.mjs` 读输入改走 `referenceRoot`，输出仍写 `root` | `TS_REFERENCE_ROOT=C:\dev\GitHub\TypeScript node csharp/tools/verify-generators.mjs`（生成器 `--check` 部分）可跑通 |
| M0-2 | 固定点/版本同步：`common.mjs`、`csharp/data/manifest.json`、`version.txt`、`csproj` 默认值、README 版本说明；`contracts.generated.json` 等冻结文件在 M5 统一重录 | `--version` 输出 `Version 7.1.2` |
| M0-3 | 构建参考 oracle：从 `C:\dev\GitHub\TypeScript\tsc` 构建 v7.1.2 Go `tsc.exe` 到 `built/v712/`，并记录 `go version`、源码 SHA | 可执行且 `--version` 为 7.1.2 |
| M0-4 | 建立差分脚手架：对 3 个最小夹具（语法、诊断、emit）跑 C# vs Go v7.1.2，记录基线差异数 | 差异报告落盘到 `built/v712/` |

### M1 数据与生成资产（2~3 天）

| 任务 | 内容 | 验收 |
| --- | --- | --- |
| M1-1 | 同步内嵌 lib：按 v7.1.2 全量替换 116 个 `csharp/external/tsc/internal/bundled/libs/*.d.ts` | lib 列表与上游逐名一致；`embed`/非 `embed` 构建均通过 |
| M1-2 | 重新生成诊断：`DiagnosticCode.generated.cs`、`Messages.generated.cs`（2,247 条），并同步本地化诊断资源 | 条数与上游一致；新增诊断在代码中按上游位置接入 |
| M1-3 | 选项模型迁移：重写 `generate-options.mjs` 以 `tools/scripts/tsc/options.ts` / 新生成 Go 文件为源；输出 `Options.generated.cs`、`Options.FieldOrder.generated.cs`、`CompilerOptions.Typed.generated.cs`；接入 `disableDynamicImportExtensionRewriting`、`plugins` | `Options.generated.cs` 与上游声明逐项一致；CLI 接受新选项且行为正确 |
| M1-4 | AST schema 同步：更新 `tools/scripts/tsc/ast.json`；重生成 `Nodes.generated.cs`、`ScalarProperties.generated.cs`、`BindingSyntax.generated.cs`、`AstWireSchema.generated.cs` 及发射生成文件；完成 `CaseClause`/`DefaultClause` 拆分、`SourceKeyword`/`DeferKeyword`、`ImmediateKeyword` 移除 | Release 0/0；AST wire schema 与 v7.1.2 encoder 对齐 |
| M1-5 | LSP 协议重生成 `LspProtocol.generated.cs` 及 `LspProtocol.cs` 适配 | 协议编译通过；LSP 冒烟用例通过 |
| M1-6 | API 协议 v10 与客户端生成：`Protocol/`、`Api/` 新方法清单、项目/节点 handle、`packages/typescript` 客户端快照（`generate-client.mjs` / `generate-client-enums.mjs` 路径与源更新） | 新旧客户端生成可复现；协议方法清单与 v7.1.2 一致 |
| M1-7 | 数据快照与冻结元数据：`csharp/data/*.json` 对照 v7.1.2 源数据校验/更新，`manifest.json` 更新 referenceRevision 与快照哈希；确定 oracle 移除后的刷新方式 | `verify-generators` 快照校验通过 |

### M2 核心语言语义（8~12 天）

按上游提交的依赖与影响面分批，每批必须通过 `Release` 构建 + 对应差分用例。

| 批次 | 范围 | 代表提交 | 验收 |
| --- | --- | --- | --- |
| M2-1 语法/绑定 | source phase imports；`readonly.Something`/`keyof.Other`；JSX `#`；装饰表达式恢复；JSDoc `@augments/@implements`；Unicode 转义关键字；解构/rest 转换；case 块与顶层 break | `2f9fd09a10` `23091b541b` `551bdf887d` `62b4f963d1` `0f7a537886` `aacfe85418` `e64f1d9e17` | 解析/绑定差分无回归；新语法用例通过 |
| M2-2 类型代数与关系 | enum 运算/边界；mapped/conditional 同态与分布式参数；inference 约束与缓存；union/intersection 归约与属性查找；模板字面量规模上限；可访问性/声明可见性 | `298282deda` `cfca676d8a` `eebb8dc407` `46074db1a8` `c4d731aae1` `58fb153dbe` `f66a5066c4` `1ce7a284ac` | checker 差分用例通过；类型/符号基线不变 |
| M2-3 流程与控制流 | `getNarrowedTypeWorker`；post-super 缓存；downlevel static block `this`；flow 引用匹配；闭包/switch 收窄 | `648048e913` `7d744e3caf` `bdc93bd987` `af1575cf2e` | 流程相关诊断与类型差分通过 |
| M2-4 声明/JS/变换/打印 | 声明发射崩溃与 visibility/CommonJS/export assignment/import equals；synthetic comments/emit flags；装饰器元数据与私有名；object rest；source map；打印器预分配与 required children 校验 | `7355d6de17` `20448db177` `65425b7a52` `6a35a39b31` `5440a4cc39` `c3f14c2fe8` `9f6c5a2aad` `c04e140021` | 10/15 夹具逐字节一致；发射差分通过 |
| M2-5 模块解析/选项/CLI | es2026 target/lib；`--disableDynamicImportExtensionRewriting`；plugins；`pathsBasePath`；Windows 保留路径段；配置循环消息；增量选项失效；CommonSourceDirectory 不变性 | `75e50a46dd` `b5f1effdc2` `9de8b7a3b8` `f142b34d65` `4e5836fb6c` `ba6c27b2f4` | 模块解析/CLI/config 差分通过 |

### M3 语言服务 / API / LSP / 客户端（5~8 天）

| 任务 | 内容 | 验收 |
| --- | --- | --- |
| M3-1 LS 修复 | 补全/插入转义、重命名与引用搜索、document highlights、自动导入快照、格式化、inlay hints、hover 类型语法、`getTypeAtLocation`、导入修复 | LS 回归套件与 fourslash 差分通过 |
| M3-2 LSP | content mapper fallbacks 扩展、workspace 信任与 `nodeExecutablePath`、URI 解码规范化、`workspace/symbol` 空 program、`--showConfig` 错误退出、`DocumentIdentifier` 规范化 | LSP 协议/服务测试通过 |
| M3-3 API | 协议版本升级与方法补齐：project/node handle 性能协议、sync 嵌套请求栈序、dispose Promise、callbackfs、module resolution overrides、checker/node builder/AST/resolution utility 方法、union origin/unique symbol、`ConditionalTypeRoot`、文本范围保持、transpile 单线程化 | API 方法清单与 v7.1.2 一致；MessagePack/JSON-RPC 测试通过 |
| M3-4 客户端 | `packages/typescript` 同步（enums 目录、移除 imports、vscode/wasm/protocol.generated.ts、transport/reactor）；更新 `generate-client*.mjs` 与生成校验 | 客户端可独立生成且可构建；客户端测试通过 |

### M4 执行 / 项目 / 增量 / 宿主 / content mapper（3~5 天）

| 任务 | 内容 | 验收 |
| --- | --- | --- |
| M4-1 content mapper 子系统 | manifest schema 生成、`include` glob、`extension` 继承、输出扩展名、workspace 包含/realpath 校验、相对包解析、project/引用映射、`runExternalCode` 响应文件禁用、`nodeExecutablePath`、LSP 全量 fallback | content mapper 差分与四斜杠用例通过 |
| M4-2 构建/监听/增量 | 依赖深度调度、no-op 根扫描复用、Created 事件重载、输出不触发原生 watch、信号处理、配置循环、全局删除后的增量诊断、模块解析深度重试、项目引用重建 | build/watch/incremental 差分通过 |
| M4-3 宿主/路径/ATA | 无缓存禁用 ATA、网络路径禁用、typed path 预处理修复、Windows 保留段、URI 与大小写、kqueue/fswatch、根目录 watch | host/mapper/build-info 测试通过 |

### M5 验证与收口（2~3 天）

| 任务 | 内容 | 验收 |
| --- | --- | --- |
| M5-1 冻结元数据重录 | `contracts.generated.json`、`skips.generated.json`、四类 `*-corrections.json` 按 v7.1.2 审查并更新；`referenceRevision` 全仓统一 | 无旧固定点残留（历史文档除外） |
| M5-2 oracle 差分套件 | 用 v7.1.2 Go 二进制跑 checker corpus、emit、binding、module、build-info、API/LSP、content mapper；移植/新增对应上游测试 | 差异清单归零或全部归入有证据的 corrections |
| M5-3 产品门禁 | Release 0/0；safety 套件；逐字节夹具与增量门禁；架构门禁；`verify-generators`；客户端生成复现 | 全部通过，记录命令与结果 |
| M5-4 文档与账本 | README/`csharp/README.md` 版本与边界；对齐报告；账本逐提交收口 | 账本状态无 `[ ]` 遗留（剩余项须有判定理由） |

## 3. 风险与控制

- **上游内部重构与 C# 性能布局冲突**：Go 侧 arena、record 紧凑化、paged link store 等不改变语义的提交不逐行照搬；判定标准是“是否改变可观测行为（诊断/类型/输出/协议/性能语义）”，并在账本逐条记录理由。
- **生成器依赖迁移**：v7.1.2 将选项定义改为 `tools/scripts/tsc/options.ts` 单源并删除旧 `decls*.go`；若直接照搬旧生成器会静默陈旧。M1-3 必须先迁移生成器再生成。
- **AST 拆分破坏面大**：`CaseOrDefaultClause` 拆成两个节点会影响 parser、binder、checker、发射、LS 与协议；必须一次完成并靠全量构建兜底。
- **协议与客户端版本**：API 协议 v10 与客户端目录重排属于对外契约变化，需同步 `csharp/compatibility/contracts.md` 与客户端生成；避免只改服务端导致 SDK 不兼容。
- **差分 oracle 依赖**：当前 `freeze-reference`/生成工具假设参考树在仓内，且 `csharp/oracle` 已移除；M0 先建立外部参考根与 v7.1.2 Go 二进制，否则 M5 无法机械验收。
- **工作区保护**：当前工作树存在 `csharp/oracle/` 的暂存删除（96 文件），属既有决定，不在本轮恢复；所有对齐改动按逻辑批次提交，不触碰该删除。

## 4. 任务清单（执行顺序，2026-12-19 进度）

- [x] **M0-1** 外部参考根接入（`common.mjs` 导出 `referenceRoot`，14 个生成器读输入改走 `TS_REFERENCE_ROOT` 并全部 `--check` 通过）
- [x] **M0-2** 固定点与版本同步到 `715a8bf8` / `7.1.2`（`common.mjs`、`manifest.json`、`version.txt`、`csproj`、README；`--version` 与 Go oracle 均输出 `Version 7.1.2`）
- [x] **M0-3** 构建 v7.1.2 Go oracle：`built/v712/tsc-go.exe`（43,116,032 B，`--version` = 7.1.2）
- [x] **M0-4** 差分脚手架已建成并扩展到全量套件：最小冒烟差异（`built/v712/smoke/`）与 `--help`/`--version`/JSX `#`/`showConfig` 退出码/枚举字面量交集逐项核对；自动化由 `checker-corpus.mjs`、`binding.mjs`、`hosts.mjs`、`mappers.mjs`、`mapping.mjs`、`resolution.mjs`、`syntax.mjs`、`compare-*.mjs` 等覆盖
- [x] **M1-1** 同步 116 个内嵌 lib（新增 `es2026.*` 9 个与 `esnext.iterator/modulesource/promise`，删除 4 个旧 `esnext.*`）
- [x] **M1-2** 重生成 2,247 条诊断（`DiagnosticCode.generated.cs`、`Messages.generated.cs`）并同步 13 份本地化 `.json.gz`
- [x] **M1-3** 迁移选项生成器到 `tools/scripts/tsc/options.ts` 模型；生成 167 条声明、133 个类型化字段；接入 `disableDynamicImportExtensionRewriting`、`plugins`；移除上游已删除的 watch 选项；帮助输出与 Go v7.1.2 一致
- [x] **M1-4** 更新 AST schema 与生成节点（193 类；`CaseClause`/`DefaultClause` 拆分、`SourceKeyword`、移除 `ImmediateKeyword`）；完成 parser/binder/checker/emitter/LS 引用点迁移
- [x] **M1-5** 重生成 LSP 协议（55 requests / 7 responses / 687 schemas）并适配新版 discriminated union 解码器
- [x] **M1-6** API 协议 v10、方法清单与客户端生成迁移：212/212 声明方法已分派；`generate-client.mjs` 从 `TS_REFERENCE_ROOT/packages/typescript` 生成协议 v10/UTF-16 客户端并在 `built/csharp/client-deps` 管理 typescript/typescript7/tinyexec/dprint 依赖；`generate-client-enums.mjs` 走 v7.1.2 `generate-enums.ts`；`verify-generators` 通过（19 生成器、33 生成文件、497 客户端文件，两次独立生成哈希一致）；完整客户端测试 async 462/462、sync 451/451 通过（仅可执行路径适配）
- [x] **M1-7** 数据快照与 manifest 已对齐 v7.1.2：`csharp/data/*.json` 五个快照 SHA256 与 `manifest.json` 一致，`TS_REFERENCE_ROOT=C:/dev/GitHub/TypeScript node csharp/oracle/refresh-data.mjs --go go --check` 输出 `Frozen data matches the pinned oracle.`；`goVersion: go1.27.5`、`localeModule: golang.org/x/text@v0.44.0`；刷新工具 `csharp/oracle/refresh-data.mjs` 已重建
- [x] **M2-1** 语法/绑定批次前半：已完成 AST schema 拆分、`readonly.Something`/`keyof.Other` 解析、JSX `#` TS1003、`parseDecoratedExpression` 缺失标识符、JSDoc `@augments/@implements` TypeReference 化、索引签名无类型注解改为隐式 any、source phase imports（`import source`/`import.source`，与 Go v7.1.2 基本与错误用例差分一致）、断言遮蔽的一元幂运算左操作数诊断、转义关键字前 ASI 处理；阶段 11~12 补充正则 U+FFFD 字符类扫描、参数初始化器作用域内函数声明解析（`b8cc69cf11`）、类名 `eval`/`arguments` 严格模式诊断（`fcf9a048af`）、`super<T>` 后接模板字面量的非重叠恢复（`a2287367ff`）
- [x] **M2-2** 类型代数已完成并收口：枚举/字面量交集、幂运算边界、TS2884、Symbol 缺失建议、计算属性名非拓宽字面量、命名空间/枚举同名判定、泛型上下文实例化联合与 never、缺失约束按 unknown、declare/abstract 与 TS2516、TS1156、隔离声明交叉类型 undefined；stage 18 账本清零后所有 Checker 提交均为 `[x]` 或附理由 `[-]`，并补充分布式条件类型归一化（`46074db1a8`）、成员解析幂等与循环实例化诊断（`19dadef888`）、懒成员布局（`8d9b6da99e`）等；checker 差分套件全通过。
- [x] **M2-3** 流程与控制流已完成并收口：静态属性自身类上下文守卫、JS 继承字段 TS2565 嵌套条件、类静态块未使用局部变量、JS 构造器属性类型同步求值、交集 never 归约稳定顺序等已移植；全局诊断增量捕获（`4f5ddae224`）补齐编辑器/增量路径；checker 差分套件全通过。
- [x] **M2-4** 发射/变换已完成并收口：`disableDynamicImportExtensionRewriting`、NoSubstitutionTemplateLiteral、嵌套 rest、CommonJS 嵌套 catch、new 表达式括号，以及阶段 15 的 CommonJS 声明/映射/JSX/格式化 SourceFile/反向映射限深/类型截断短路/超限元组，阶段 17~18 的默认导出声明、extends 元素诊断、递归容器序列化、显示类型参数与声明边界修复；15 夹具逐字节与 oracle 差分通过。
- [x] **M2-5** 选项/CLI 已完成并收口：es2026 target/lib、选项模型迁移、`--showConfig` 错误输出与非零退出、模块解析/配置诊断、Windows 保留路径、配置循环 TS18000、增量选项失效与 CommonSourceDirectory 不变性；hosts/mappers/mapping/resolution/syntax 差分通过（3056 中 3048 匹配、8 项 permitted corrections）。
- [x] **M3-1** 语言服务已完成并收口：document highlights 规范化路径、JSDocParam 补全、顶层 import 排除、对象属性引号偏好、JSX 导入标题、模块说明符转义、类型导入子句判定、函数/类表达式名非表达式上下文、签名帮助/折叠/URI/悬停显示与格式化修复；checker-corpus editorfirst 查询序列 14110 全匹配，LSP/API 客户端测试通过。
- [x] **M3-2** LSP 修复与协议已完成并收口：协议表按 v7.1.2 重生成（55 requests / 7 responses / 687 schemas）、content mapper contribution `manifest.extensions` 回退与 `outputExtensions` 校验、relative selector、URI 规范化、workspace/symbol 空 program、`--showConfig` 退出码、DocumentIdentifier 规范化等；hosts/mappers/syntax 与 LSP 安全套件通过。
- [x] **M3-3** API 协议与方法补齐批次：协议 v10 全方法分派；本次补齐并复测 snapshot filesystem kind/rebase、同步 MessagePack 嵌套回调与批量 AST 方法响应、请求文件系统回调 sentinel/kind 协议、module resolver 重建复用、build orchestrator 清理上次构建配置、动态 URI 编解码、源文件/符号/类型快照行为；完整客户端测试 async 462/462、sync 451/451
- [x] **M3-4** JavaScript/VS Code/WASM 客户端同步：生成客户端与 v7.1.2 `packages/typescript` 对齐（enums 目录、protocol v10、transport/reactor 源码随参考快照），客户端编码/编码器测试通过；API 客户端测试仅注入可执行路径选择与环境区域适配，保留协议 v10 UTF-16 断言
- [x] **M4-1** content mapper 子系统已完成并收口：manifest schema/`include` glob/`extension`/输出扩展名生成、workspace 包含与 realpath 校验、相对包解析、项目/引用映射、配置刷新、`runExternalCode` 响应文件禁用、`nodeExecutablePath`、LSP 全量 fallback、relative selector 与动态 mapper 路由；mappers 774/774、mapping 22469/22469、resolution 16524/16524 通过。
- [x] **M4-2** 构建/监听/增量已完成并收口：依赖深度调度、no-op 根扫描复用、Created 事件重载、输出不触发原生 watch、信号处理、配置循环、全局删除后的增量诊断、模块解析深度重试、项目引用重建与增量全局诊断收集（`4f5ddae224`）；hosts 3056 中 3048 匹配、8 项 permitted corrections，failed 0；增量门禁通过。
- [x] **M4-3** 宿主/路径/ATA 已完成并收口：无缓存禁用 ATA、网络路径拦截、Windows 保留段 realpath（`f142b34d65`）、URI 与大小写、根目录 watch、平台后端等价实现（kqueue/fswatch 判定为 Go 平台项）；`refresh-data --check` 校验冻结数据一致，hosts 差分 failed 0。
- [x] **M5-1** 冻结元数据与 corrections 重录完成：`csharp/compatibility` 全部活动文件的 `referenceRevision` 已为 `715a8bf8d1`（v7.1.2）；`csharp/data/manifest.json` 记录 `goVersion: go1.27.5`、`localeModule: golang.org/x/text@v0.44.0`
- [x] **M5-2** v7.1.2 oracle 差分收口：`checker-corpus --mode single --tag v712-fix3 --reference-directory built/csharp/semantic-corpus-v712 --reuse-reference --diagnostics` 结果 `readyConfigurations 14110 / graphAndCodeMatches 14110 / detailedDiagnosticMatches 14110 / candidateFailures 0 / graphMismatches 0 / diagnosticMismatches 0 / detailedDiagnosticMismatches 0`（`built/csharp/semantic-corpus-v712-fix3/single/summary.json`，compilerSha256 `e37303f9677b405437262df2c24c48a9e7323d78c95a0468b5b2bf7d47cd7453`）；导出阶段 `referenceFailed 23`、`referenceSkipped 1763` 属 Go bridge 导出异常的既有基线（`exportedConfigurations 15896 = 14110 + 1763 + 23`），故 `fullSemanticCorpusGateComplete=false`，不影响 14110 个 ready 配置逐项全匹配。其余套件：binding 156/156、checker-names 1512/1512、checker-program 180/180、checker-symbols 4083/4083、checker-types 2904/2904、mappers 774/774、mapping 22469/22469、resolution 16524/16524 全通过（2026-12-22 全量重跑）；hosts 3056 中 3048 匹配、8 项 permitted corrections、failed 0；syntax `Passed 30 scanner cases and 356 records (NativeAOT); 0 documented strict differences`；`refresh-data --check` 通过。
- [x] **M5-3** 产品门禁全部通过并记录：`dotnet build TypeScript.slnx -c Release --no-restore` 0 警告 0 错误（Compiler.dll sha256 与全量差分 `compilerSha256` 一致）；`node csharp/tools/architecture-check.mjs` → `ARCHITECTURE-OK (171 edges, 305 hand-written public types)`；`node csharp/tools/run-safety-suite.mjs` → `safety: 96/96 pass; failures: (none)`、`content-mappers: exit 0`、`SUITE-OK`；15 夹具逐字节 `node csharp/tools/perf-verify.mjs --label v712-stage22-all --binary csharp/src/TypeScript.CommandLine/bin/Release/net11.0 --compare v712-stage21-all --all --directory built/csharp/perf-fresh` → `BYTECHECK-OK (v712-stage21-all == v712-stage22-all)`；`TS_REFERENCE_ROOT=C:/dev/GitHub/TypeScript node csharp/tools/verify-generators.mjs` → `{"generators":19,"generatedFiles":33,"clientFiles":497,...}`；客户端 API 测试 async 462/462、sync 451/451 沿用阶段 14 记录。
- [x] **M5-4** 文档与账本收口：README/`csharp/README.md` 版本为 7.1.2 并写明 Go 1.27.5 仅用于显式 oracle 调查；对齐报告见 `docs/csharp-v712-alignment-report.md`；账本 261 `[x]` / 133 `[-]` / 0 `[~]` / 0 待办（379 项），逐提交理由见阶段 17~18 判定说明。

> 提交级任务见 [.ai/v712-alignment-ledger.md](../.ai/v712-alignment-ledger.md)，执行过程中逐条更新状态。

## 5. 本轮已落地提交（对应账本 `[x]`）

`75e50a46dd`（es2026 target/lib）、`e3d3877568`（索引签名隐式 any）、`23091b541b`（readonly/keyof 后点号限定名）、`0f7a537886`（JSDoc `@augments/@implements` TypeReference）、`551bdf887d`（JSX `#` TS1003）、`62b4f963d1`（parseDecoratedExpression 缺失标识符）、`cfca676d8a`（幂运算 int64 边界）、`298282deda`（枚举/普通字面量交集）、`b5f1effdc2`（disableDynamicImportExtensionRewriting）、`1d7796ad18`（showConfig 错误非零退出）、`9382f4f26d`（document highlights 路径匹配）、`2f9fd09a10`（source phase imports）、`87c44d6c7d`（接口继承类型参数 TS2884）、`745e055078`（缺失 Symbol 的 ES2015 建议）、`31afaaef3f`（计算属性名非拓宽字面量类型）、`1d0c7e9702`（命名空间/枚举同名安全判断）、`11bd5190e6` + `f8ee3a2254`（嵌套 rest 绑定转换）、`b96365b4ed`（泛型上下文类型实例化联合/never）、`648048e913`（收窄缺失约束按 unknown）、`c696807428`（CommonJS 嵌套 catch 绑定访问）、`c1181741ae`（declare 必须先于 abstract）、`7ad39ee444`（非连续抽象方法 TS2516）、`e5ae01b9ef`（语句位置类声明 TS1156）、`c46bcd6089`（断言遮蔽的一元幂运算诊断）、`f2dc8795ef`（转义关键字前 ASI）、`5b20f2000e`（JSDoc 函数类型谓词源元素检查）、`9dcc382220`（隔离声明交叉类型 undefined 判定）、`9973e1c8b5`（new 表达式被调用链起始时加括号）；阶段 8~12 追加：`eebb8dc407`、`056d69edb8`、`5a757e98d3`、`58fb153dbe`、`838ee5de25`（部分）、`15dee00a1c`（部分）、`a2fcfdeb25`、`11648117da`、`7355d6de17`、`7d744e3caf`、`3f953582b8`、`d0f15bd676`、`e4b2d9af2f`、`aaca0a466f`（无需改动）、`b8cc69cf11`、`fcf9a048af`、`a2287367ff`；以及资产/工具链类提交（`e8fd69fc1e` 选项模型等）。


## 6. 进度更新（2026-12-20）

本轮在阶段 12 基础上继续移植并差分验证 36 个行为/资产提交（累计 `[x]` 约 113 项，`[-]` 判定 32 项，`[~]` 5 项，待办约 232 项）。主要批次：

- 配置/CLI/内容映射器诊断：`715a8bf8d1`（继承配置的 mapper option 诊断无位置）、`eb0fd83111`（响应文件禁用 runExternalCode）、`4e5836fb6c`（TS18000 循环链路）、`61e5bd8c46`、`c99f21251b`（数值假值列表过滤；extends/raw 待补）、`3c1e603122`、`1d76970f7a`（同文件环境模块 import 不解析）、`fd871fcc3c`。
- 检查器语义：`f25ef1c35d`（immediate alias 不递归）、`b6a965883b`（反向映射跳过非公开成员）、`49e6983021`（无属性 import 的非模块错误）、`ef0c06e25a`（缓存关系可靠性）、`a0a0ff55ca`（泛型映射 keyof 简化）、`f66a5066c4`（模板字面量类型 50MB/100k 上限与 TS2589）、`50d70a3f5f`（infer 参数排序）、`f9b3c564c6`（同一对象映射交集不归约）、`86cdfe586d`（never 非可变数组）、`c4d731aae1`（递归返回推断约束过滤）、`ab8f714008`（函数类型绑定模式隐式 any）、`8a62bbe746`（映射类型签名不解析成员）、`792ffccb90`（import 属性类型拒绝模板字面量）、`059d4c0349`/`bd5148a891`（解析中声明成员访问/索引签名类型判定）、`43ab5e7116`（符号引用 Unicode 边界）、`ec47d33c23`（枚举计算名检查）、`091247c9f5`（基础约束类型 ID 队标）、`9a658196e4`（含简写属性打印修复）。
- 发射/变换：`e086ad3b82`（私有逻辑赋值短路与注释）、`e2bc2bcb83`（类型包装复合赋值单次求值）、`bc4b3037a7`/`ce22b000c6`（类型擦除 abstract 装饰属性/const enum 初始化器）、`fa62f87fbe`（访问器 getter 注解元数据）、`df33c6a9de`（import-equals 合并命名空间限定）、`09b1db0617`（verbatim 空 named import 省略）、`7856840543`（匿名装饰类名）、`0a66074847`（stripInternal 类型别名 RHS any 回退）、`02c1c9a6ab`（with 空语句）、`5b3a367c29`（JSDoc 构造属性修饰符）、`95c9d99127`（装饰类名私有自引用）、`6327ae1667`（CommonJS 后缀导出绑定与临时变量提升）、`bdc93bd987`、`0bd74f77b2`、`0ba5d992db`、`c3f14c2fe8`、`6a35a39b31`。
- 解析/JSDoc：`3195055a32`、`9286e17337`（C# 既有路径已对齐）。
- 语言服务/LSP/API 细节：URI 规范化（`d51b64b7aa`，含 file 单斜杠/opaque/无 scheme/转义与 LSP DocumentUri 校验）、`bdec15a7b3`（签名帮助前向匹配切片）、`b7917e5e4c`（折叠结束行仅在闭合括号后跟非空白时调整）、`09642cbb1a`（LSP nodeExecutablePath 替换裸 node）、`4306a02488`（trace 仅匿名/字面量类型显示文本）。
- 资产/生成：lib 116/116 与本地化 13/13 与参考树逐字节一致（15 个资产提交及版本提交入账）；AST schema 类提交（`10eae76e23`/`1b86397ef5`/`01f1a759d9`）已由 M1-4 覆盖；Go PGO/pprof/lint/查找表/行尾等 16 项判定无 C# 行为影响。
- 2026-12-20 续批：M1-6/M3-3/M3-4 已完成——212/212 API 方法分派；客户端生成器改为外部参考根与 v7.1.2 依赖（typescript@6.0.3/typescript7@7.1.2/tinyexec/dprint），`verify-generators` 通过（19 生成器、33 生成文件、497 客户端文件，两次独立生成哈希一致）；完整客户端测试 async 462/462、sync 451/451 通过；额外修复 snapshot filesystem kind/rebase、同步 MessagePack 嵌套回调、批量 AST 方法 base64 包装、module resolver 重建复用、build orchestrator 清理上次构建配置、动态 URI 编解码、内容映射器进程退出、非泛型类型别名与格式化 UTF-16 位置等。
- 仍待完成（重点）：M4 content mapper（LSP relative selector、项目引用动态 mapper 路由、配置刷新等）；M2 其余 checker/声明发射与 M3 LS/LSP 批次；M5 冻结元数据/corrections 重录与 oracle 全量差分及账本逐项收口。

## 7. 阶段 15 进度（2026-12-20）

本轮继续移植并差分验证 43 项提交，判定 29 项无需 C# 改动，`ad24728023` 部分移植；账本累计 209 `[x]` + 58 `[-]` + 6 `[~]`，待办 106。

- 发射/声明：`bf17285655`、`20448db177`（CommonJS require 嵌套/动态/rest/计算的声明发射与模板导出名）、`65425b7a52`、`0681ef7fa3`、`1188c91a18`、`edf7da4e93`、`65a8caeef8`、`21ba970871`；`aa23de2846`、`697b847e11` 验证对齐。
- LS/LSP：`21b260b4e7`、`57ad2205c9`、`b5c34ba0c6`、`0e081d6fb3`、`afd02f1486`、`f34fb210f7`、`81d3f3f5e8`；LSP content mapper contributions 解析 manifest.extensions 回退与 outputExtensions。
- Checker：`619d485a63`、`d3eed5a611`、`f00be21959`、`a1ef42b9ea`、`04228e2806`、`69ac1647b0`、`af36d532b0`；阶段 6 已移植条目补记 `[x]`（`f9b3c564c6`/`50d70a3f5f`/`ab8f714008`/`8a62bbe746`/`86cdfe586d`/`c4d731aae1`）。
- 配置/模块解析/content mapper：`c9b2c8e29c`、`6d32887ee8`、`753fc92a62`、`fe4714c574`、`71956e9735`、`ad24728023`（部分）；`ce8b744a00`/`9bf8d16d09`/`df43aada64`/`26d0ee81ab`/`665c1eb058`/`87e2b2b5f8` 判定已具备。
- Watch/宿主：`85f9dfb992`、`98add1bbed`、`bb9afd2bbf`；平台/Go 内部项 13 项判定 `[-]`。
- 验证：新增 `.ai/scratch/diff_case.mjs` 差分夹具全部逐字节一致；Release 0/0；安全套件 96/96；架构 171 edges/305 types；`verify-generators` 19/33/497；安全断言按 v7.1.2 新语义更新 3 处。

## 8. 阶段 17 进度（2026-12-20）

- 账本：251 `[x]` + 125 `[-]` + 0 `[~]`，待办 3。
- 行为补齐：自定义模块解析诊断门控（`d61a7d2359`）、无配置项目引用诊断核对（`09d4966578`）、overlay Created 磁盘比较（`a91e93821f`）、全局文件删除增量诊断（`0a27badde0`）、分布式条件类型归一化（`46074db1a8`）、成员解析幂等与循环实例化诊断（`19dadef888`）、递归容器序列化（`15dee00a1c`、`838ee5de25`）、数值假值与 extends 诊断（`c99f21251b`）、JSDoc @extends/匿名类显示（`f5cdce998e`）、默认导出声明发射（`0f66f2bfbf`）、Windows 保留路径（`f142b34d65`）、Message 类别断言（`f4164425c9`）、watch 输出事件过滤（`3898ae1001`）。
- 判定 `[-]`：Go 内部性能/表示层/平台项 53 项（详见账本阶段 17 依据）。
- 差分验证：distributiveConditionalCallback 夹具 C#/Go 通过；recursiveContainerDeclarationSerialization 错误逐字节一致；extendsTag10 诊断与 a.d.ts 逐字节一致；无效 extends 4 条 TS5024 逐字节一致；循环配置 showConfig 均报 TS18000；默认导出夹具输出 TS4082 且仅发射 helper.d.ts。
- 剩余 3 项：`f47609967c`、`8d9b6da99e`、`4f5ddae224`。

## 9. 阶段 18 进度（2026-12-20）

- 账本：254 `[x]` + 125 `[-]` + 0 `[~]`，待办 0。
- `f47609967c`：移除 `ExpressionWithTypeArguments` 伪类型节点语义；`EmitContext`/`SyntaxPrinter`/`SymbolNodePrinter` 显示类型参数；`SymbolTypeNodeAsync`/`TypeAccessFromChainAsync`/`AppendTypeReference` 改用 QualifiedName + 显示参数；`SemanticSyntax.TypeNode`/`InlayHints`/`IsolatedDeclarationFixer`/`StringContextAsync` 同步；分类显示、签名帮助、悬停声明复制显示参数。验证：`closureNarrowingAssignmentInClassExtends` 输出 TS2339 与 Go 基线一致；`quickInfoLocalTypeInGenericFunctionCrash` 四个悬停基线断言通过。
- `8d9b6da99e`：`StructuredMembers` 懒成员解析（`LazyState`/`MemberLayout`/`MemberInfo`/`LazyPropertiesList`、解析中类型栈、stale 布局刷新、late-binding 计算名绕过重入）；成员/关系/推断/键/判别等路径改走 `GetPropertiesAsync`/`GetMemberAsync`/`LayoutPropertiesAsync`。验证：6 个 Go 夹具错误集合一致，`lateBoundAssert`/`lazyAssert` 通过。
- `4f5ddae224`：全局诊断增量收集（`DiagnosticMark`/`GlobalDiagnosticsSince`/`GetDiagnosticsForIncrementalAsync`/`GetGlobalDiagnosticsAsync`）、`IncrementalProgram` 首次/缓存/buildinfo `noFile`/签名消费不重复、`FilterCommentDirectives` 与 `MapperOutput` 仅对本文件诊断应用指令、plain JS 非诊断全局错误过滤、`ProjectCheckerPool` 仅 diagnostics checker 合并全局诊断。验证：增量 TS2318 五场景、`@ts-ignore` 不吞全局错误、JS allowJs/checkJs 场景通过。
- 门禁：Release 0/0；架构 171 edges/305 types；生成器 19/33/497；safety 96/96（`--npm-process-safety` 首次基线失败、重试通过）；`--content-mappers` exit 0；15 夹具 bytecheck 对比 r127 基线的差异均为对齐期预期（sourceRoot 移除、lib 文件清单变化），记录于 `built/csharp/perf-fresh/verify/v712-stage18-all.json`。
- 未收口：M5 冻结元数据/corrections 重录与 v7.1.2 oracle 全量差分（本机 Go 1.27.5 与 `freeze-reference.mjs` 要求 1.27.1 不一致）。
