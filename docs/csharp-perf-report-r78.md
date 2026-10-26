# r78：嵌套局部类的参数属性赋值被丢弃

日期 2026-10-26。范围：构造器体内嵌套类的参数属性。承接 r76 §4 的残留（`suggestWidget` 两处少语句）。

## 1 结论

- **修掉一处丢代码的真实缺陷**：外围类有字段初始化器时，其构造器会被降级重建；构造器体内**嵌套的局部类**的参数属性赋值（`this.x = x`）全部消失。VS Code 的 `suggestWidget.js` / `simpleSuggestWidget.js` 里局部 `ResizeState` 类丢掉 4 条赋值，`this.persistedSize` 等在产物中零命中。
- **VS Code 差异 4 → 2（固定 2、新增 0）**。
- **门禁**：9 夹具逐字节 `BYTECHECK-OK`（r78-b == r78-c），新增回归样本 `comment-shapes/f19-local-class-parameter-properties.ts`；变异探针对该样本**无差异**（见 §4 的准确说明）。
- **safety** 95/96 ⊆ 基线，构建 0 警告 0 错误。

## 2 根因

`ClassFieldsTransformer.ConstructorAsync` 的降级门槛只有一个标志：

```csharp
if (environment?.HoistInitializers != true) return node is null ? null : await VisitEachChildAsync(node);
```

`HoistInitializers` 描述“本类有需要提升的字段初始化器”。嵌套类 `ResizeState` 自身没有字段初始化器（只有参数属性），在 `useDefineForClassFields` 解析为真（`target ≥ ES2022` 且未显式关闭）的配置下该标志为假 → 构造器走通用访问 → **参数属性从不降级**。顶层类不受影响，因为它们的参数属性由另一条路径（类型注解处理）产生；嵌套类在构造器重建期间才被访问，那条路径已经不覆盖它。

## 3 修法（`Emission/ClassFieldsTransformer.cs`、`…Fields.cs`）

1. 环境增加独立标志 `ParameterProperties`（不复用 `HoistInitializers`，后者还驱动访问器降级等语义）；
2. `ConstructorAsync` 的门槛并入该标志；
3. 降级路径里**字段初始化器序言**仍只在 `HoistInitializers == true` 时发出（否则字段保持原生声明，避免重复定义）；
4. 参数属性在“仅因参数属性而降级”时用**赋值形态**（`this.x = x`），与参考实现一致；参考实现在 `useDefine` 为真、字段保持原生时同样输出赋值而非 `Object.defineProperty`。

前三处必须成套：只放开门槛（第 2 条）会把字段初始化器也写进构造器并改用 `defineProperty` 形态，实测在 f19 上与 Go 不一致（12 行 vs 1 行）；四条齐备后 f19 逐字节全等。

## 4 验证与一处需要说清的地方

| 项 | 结果 |
| --- | --- |
| 真实文件复现 | VS Code `suggestWidget.js` 修复前 `this.persistedSize`/`currentSize`/`persistHeight`/`persistWidth` 四条赋值零命中，修复后与 Go 逐字节全等 |
| 回归样本 f19 | 修复前、修复后都与 Go 全等 —— 该样本**不构成丢赋值缺陷的复现**（简化后的形态另有路径兜住），它的作用是守住上述第 3、4 条形态约束（曾用只放开门槛的版本实测出 `defineProperty` 偏差） |
| 变异探针 | 对 f19 无差异，属预期；f11…f18 与已知 noembed 路径形态照旧 |
| 夹具组 | `localclass` 与既有 16 个夹具全部与 Go 逐字节全等 |
| 门禁 | `r78-b == r78-c`（42 个 comment-shapes 产物） |
| VS Code（10,818 文件） | 4 → 2（固定 2、新增 0） |
| safety | 95/96 ⊆ 基线 |

## 5 残留（2 项）

| 文件 | 首差分 | 说明 |
| --- | --- | --- |
| `extHostDiagnostics.js:302` | Go 有 `// no limits because this collection is just a mirror of "sanitized" data`，本仓没有 | 少一行注释，待归因（注释归属类） |
| `agentHostCopilotCliSettingsContribution.test.js:60` | Go 在 60 行有 `this.policyData = policyData;`，本仓出现在更后 | 参数属性赋值**位置**差异（顺序类），与 r78 同源但触发条件不同 |

诊断多报 39 条（三族已归因）仍是独立线。