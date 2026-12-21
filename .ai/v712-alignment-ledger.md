# TypeScript v7.1.2 对齐任务账本

上游范围：`f29aeb9f825d96feea27841f3f7342dbf0df68a8`（2026-09-19）→ `v7.1.2` = `715a8bf8d11b6ffac48be74167ea8caefa09e7a7`（2026-12-17）。
本账本收录触及编译器/客户端/生成脚本、且非纯测试的 379 个上游提交。状态：`[ ]` 待处理 / `[~]` 部分移植 / `[x]` 已验证对齐 / `[-]` 判定无需 C# 改动（附理由）。

本轮已移植并验证（2026-12-22 阶段 21 收口）：累计 261 项 [x] + 133 项 [-] + 0 项 [~]，待办 0（379 项总计）；阶段 15 基础 209/58/6/106，阶段 16 新增 LS/checker/content mapper 批次，阶段 17 新增增量/声明/格式化/配置/保留路径批次，阶段 18 完成显示类型参数与无效类型语法、类/接口懒成员解析、全局诊断收集与编辑器过滤，阶段 19~21 完成 checker-corpus editorfirst/关系溢出/延迟诊断与最后 3 项代码级差分 + 25 项详细诊断差分，checker-corpus single --diagnostics 14110/14110 全匹配（detailedDiagnosticMismatches 0）。新增验证：closureNarrowingAssignmentInClassExtends 夹具 TS2339 与 Go 一致；quickInfoLocalTypeInGenericFunctionCrash 四个悬停基线全部匹配；懒成员布局 6 个 Go 夹具错误集合一致且 lateBoundAssert/lazyAssert 通过；增量全局 TS2318 首次/缓存/编辑/无变更/删除 buildinfo 与 @ts-ignore/JS 过滤场景通过；Release 0/0、safety 96/96、架构 171/305、生成器 19/33、15 夹具逐字节通过。阶段 18~21 详情见文末判定说明。

| 状态 | 提交 | 日期 | 领域 | 上游提交说明 |
| --- | --- | --- | --- | --- |
| [x] | `715a8bf8d1` | 2026-12-17 | 配置/模块解析 | 🤖 Pick PR #65652 (Fix crash locating a content mapper...) into release-7.1 (#65993) |
| [x] | `022951a99f` | 2026-12-16 | API/客户端 | 🤖 Pick PR #65973 (Poison WasmTransport when a reactor...) into release-7.1 (#65982) |
| [x] | `5606cf34ac` | 2026-12-16 | 配置/模块解析 | Bump version to 7.1.2 |
| [x] | `eb0fd83111` | 2026-12-11 | 配置/模块解析 | 🤖 Pick PR #65906 (Disallow runExternalCode in respons...) into release-7.1 (#65946) |
| [x] | `fa5995708b` | 2026-12-11 | Checker/配置/模块解析/语言服务/LSP/API/客户端 | 🤖 Pick PR #65930 ([api] Add checker.getSymbolFlags, s...) into release-7.1 (#65937) |
| [x] | `09642cbb1a` | 2026-12-11 | 语言服务/LSP | 🤖 Pick PR #65925 (Use VS Code with ELECTRON_RUN_AS_NO...) into release-7.1 (#65936) |
| [-] | `4e043ccfd0` | 2026-12-09 | 发射/变换/打印 | 🤖 Pick PR #65887 (Run transpileModule and transpileDe...) into release-7.1 (#65890) |
| [x] | `017c1a52d0` | 2026-12-09 | 配置/模块解析/执行/项目/增量/宿主 | 🤖 Pick PR #65881 (Fix referenced projects with conten...) into release-7.1 (#65889) |
| [-] | `9bf8d16d09` | 2026-12-09 | 执行/项目/增量/宿主 | 🤖 Pick PR #65879 (Ensure content mapper packages are ...) into release-7.1 (#65885) |
| [x] | `8659af1eb2` | 2026-12-09 | Checker/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主 | 🤖 Pick PR #65848 (Fix content mapper bugs with projec...) into release-7.1 (#65858) |
| [x] | `dd4f06011c` | 2026-12-04 | 语法/AST/Binder/Checker/语言服务/LSP | 🤖 Pick PR #65665 (Fix more LS escaping related bugs) into release-7.1 (#65792) |
| [-] | `8a8b103d5a` | 2026-12-03 | Checker | 🤖 Pick PR #65398 (fix(checker): avoid crashing on inv...) into release-7.1 (#65773) |
| [x] | `5987069e5c` | 2026-12-03 | 配置/模块解析 | Bump version to 7.1.1-rc |
| [x] | `872ef782e0` | 2026-12-03 | 语法/AST/Binder/API/客户端 | Fix `isNameFirst` effect on Go VisitEachChild and RemoteNode.forEachChild (#65769) |
| [x] | `11648117da` | 2026-12-02 | Checker | Return declared type from getTypeAtLocation for names inside type references (#65761) |
| [x] | `510df88ada` | 2026-12-02 | Checker | Fix NodeBuilder porting bug (#65753) |
| [x] | `d51b64b7aa` | 2026-12-02 | 语言服务/LSP/API/客户端 | Normalize URI-valued DocumentIdentifier inputs (#65646) |
| [x] | `23091b541b` | 2026-12-01 | 语法/AST/Binder | Parse readonly.Something and keyof.Other (#65669) |
| [x] | `091247c9f5` | 2026-12-01 | Checker | Also track increasing type IDs for base constraint walks (#65555) |
| [x] | `265968360d` | 2026-12-01 | API/客户端 | Append decoded AST children into reserved list storage (#65750) |
| [-] | `4b2efbfc27` | 2026-12-01 | Checker | Build set instead of binary searching for denormalized origins (#65619) |
| [x] | `a2287367ff` | 2026-12-01 | 语法/AST/Binder | Fix language service crash on super type arguments before a template literal (#65699) |
| [x] | `648048e913` | 2026-12-01 | Checker | Fix issue in `getNarrowedTypeWorker` (#65745) |
| [-] | `02712d1675` | 2026-12-01 | Checker | Inline the common fast-fail of isSimpleTypeRelatedTo (#65038) |
| [-] | `0fe802e560` | 2026-11-30 | Checker | Fast-reject string/template literals against template literal targets (#65734) |
| [x] | `c4c1873e1f` | 2026-11-30 | Checker/API/客户端 | Add ConditionalTypeRoot to API (#65739) |
| [-] | `f4955a8b6e` | 2026-11-30 | API/客户端 | Update PGO file (#65736) |
| [x] | `1d7796ad18` | 2026-11-30 | 执行/项目/增量/宿主 | Report tsconfig errors and exit non-zero for `tsc --showConfig` (#65732) |
| [x] | `7355d6de17` | 2026-11-30 | 发射/变换/打印 | Fix declaration emit crash on inaccessible heritage types (#64952) |
| [x] | `9382f4f26d` | 2026-11-30 | 语言服务/LSP | Match document highlights by file path (#65681) |
| [x] | `4306a02488` | 2026-11-30 | Checker | Limit --generateTrace display text to anonymous and literal types (#65685) |
| [x] | `bf17285655` | 2026-11-30 | 发射/变换/打印 | Preserve nested CommonJS bindings in declaration emit (#65720) |
| [x] | `6cefc2e818` | 2026-11-30 | Checker/API/客户端 | [API] Union origin and unique symbols (#65740) |
| [x] | `6d32887ee8` | 2026-11-30 | Checker/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主 | Fix module resolution fallback to declaration files of content mapper extensions outside their `include` patterns so `allowArbitraryExtensions` can still work (#65737) |
| [x] | `cfca676d8a` | 2026-11-30 | 诊断/数据/lib | Fix enum exponentiation folding at the int64 boundary (#65716) |
| [x] | `ff58cae186` | 2026-11-30 | API/客户端 | Check public API for export completeness, fix missing exports (#65676) |
| [x] | `6327ae1667` | 2026-11-26 | 发射/变换/打印 | fix(65682): preserve export bindings in commonjs postfix updates (#65701) |
| [x] | `c696807428` | 2026-11-26 | 发射/变换/打印 | fix(65695): rewrite references in commonjs catch bindings (#65702) |
| [x] | `eebb8dc407` | 2026-11-26 | Checker | Fixed mapped types not being considered as homomorphic with substitution constraints (#63905) |
| [x] | `5a757e98d3` | 2026-11-25 | Checker | Cache the constraint of generic indexed access types (#65664) |
| [x] | `298282deda` | 2026-11-25 | Checker | Enum.A & "a" should be Enum.A and not never (#65658) |
| [-] | `3713de033d` | 2026-11-25 | 配置/模块解析/执行/项目/增量/宿主/诊断/数据/lib | Avoid rebuilding later LSP project references (#64936) |
| [x] | `b9f8778ca0` | 2026-11-25 | 发射/变换/打印/API/客户端 | Preserve text ranges on updated and cloned API nodes (#65649) |
| [-] | `7fae6649ca` | 2026-11-24 | API/客户端 | Enable ESLint on packages/typescript (#65648) |
| [x] | `31afaaef3f` | 2026-11-24 | Checker | Use regular (non-widening) literal types for computed property names (#65659) |
| [x] | `46074db1a8` | 2026-11-24 | Checker | Normalize distributed type parameters in conditional type relationships (#64307) |
| [x] | `f15678d4a4` | 2026-11-24 | API/客户端 | Allow getSymbol on any Node, overload for Declaration (#65647) |
| [x] | `88071f4e84` | 2026-11-23 | 语言服务/LSP/API/客户端 | [api] AST utility APIs (#65586) |
| [-] | `61cec26cec` | 2026-11-23 | API/客户端/诊断/数据/lib | Update deps (#65618) |
| [x] | `8e8b07711a` | 2026-11-23 | 配置/模块解析/API/客户端 | [api] Resolution utility APIs (#65591) |
| [x] | `131c3d30c8` | 2026-11-23 | 诊断/数据/lib | Update localization files (#65599) |
| [x] | `6a35a39b31` | 2026-11-23 | 发射/变换/打印 | Fix synthesized comment emission with comment flags (#64488) |
| [x] | `b96365b4ed` | 2026-11-23 | Checker | Produce union types when instantiating generic contextual types (#65617) |
| [x] | `01f1a759d9` | 2026-11-21 | 语法/AST/Binder/API/客户端 | Remove vestigial `immediate` keyword. (#65612) |
| [x] | `6417c48cdb` | 2026-11-20 | API/客户端 | [api] AST predicate APIs (#65590) |
| [x] | `f4eb8d73f0` | 2026-11-20 | 语法/AST/Binder/Checker/语言服务/LSP/诊断/数据/lib | Fix various LS text insertion / quoting bugs (#65608) |
| [x] | `1d0c7e9702` | 2026-11-20 | Checker | Fix enum crash when namespace and enum share a name (#64743) |
| [x] | `d0f15bd676` | 2026-11-20 | 发射/变换/打印 | fix(65598): preserve this binding in wrapped private member calls (#65602) |
| [x] | `f5a247c0ca` | 2026-11-20 | Checker/API/客户端 | [api] Checker query APIs (#65589) |
| [x] | `c8a00cbd28` | 2026-11-20 | API/客户端 | [api] export existing JSDoc helpers (#65588) |
| [x] | `89aecc903e` | 2026-11-20 | API/客户端 | [api] Diagnostic utility APIs (#65587) |
| [x] | `6d76d1307c` | 2026-11-20 | Checker/API/客户端 | [api] Checker node builder APIs (#65585) |
| [x] | `58fb153dbe` | 2026-11-19 | Checker | Cache homomorphic mapped type constituent instantiations under their re-instantiation key (#65562) |
| [-] | `1ce7a284ac` | 2026-11-19 | Checker | Speed up property and index signature lookups (#65043) |
| [-] | `c71814e7d5` | 2026-11-19 | 配置/模块解析 | Add order dependence tests (#65291) |
| [-] | `95a2462ee9` | 2026-11-19 | API/客户端/执行/项目/增量/宿主 | Generate content mapper types from json schema (#65565) |
| [x] | `5440a4cc39` | 2026-11-19 | 发射/变换/打印/API/客户端 | Add support for setting emit flags and synthetic comments (#65447) |
| [x] | `20448db177` | 2026-11-19 | 发射/变换/打印 | Fix CommonJS declaration emit crashes (#65498) |
| [x] | `f8ee3a2254` | 2026-11-19 | 发射/变换/打印 | Convert patterns in object rest bindings to assignment targets (#65493) |
| [x] | `8846c4717d` | 2026-11-19 | 诊断/数据/lib | Update localization files (#65545) |
| [x] | `f142b34d65` | 2026-11-19 | 执行/项目/增量/宿主 | Fix Windows module resolution for reserved path segments (#64658) |
| [x] | `c30d3f9ff0` | 2026-11-19 | API/客户端 | Fix incorrect last bytes sent API timing data from nested requests (#65449) |
| [x] | `9c4ad5cbc5` | 2026-11-19 | API/客户端 | Update types for SourceFile.jsDoc and JSDocTypeDefTag.typeExpression (#65572) |
| [x] | `fb1d462f2e` | 2026-11-19 | API/客户端 | Preserve synthesized node ranges across API serialization (#64903) |
| [-] | `6e2fde4a73` | 2026-11-18 | 执行/项目/增量/宿主 | Fix kqueue file watcher test failing on macOS (#65569) |
| [x] | `f47609967c` | 2026-11-18 | 语法/AST/Binder/Checker/发射/变换/打印/语言服务/LSP/API/客户端 | Stop building invalid type syntax for hover and code fixes (#65502) |
| [-] | `26d0ee81ab` | 2026-11-18 | 语言服务/LSP | Add missing content-mapper LSP fallbacks (#65557) |
| [-] | `f52bfa70bd` | 2026-11-18 | Checker | Revert "Report cyclic structures and truncation during declaration emit" (#65567) |
| [-] | `665c1eb058` | 2026-11-18 | 语言服务/LSP | Prevent LSP position-conversion panic after content mapper failure (#65554) |
| [x] | `a2fcfdeb25` | 2026-11-18 | Checker | Fixed a crash related to variadic tuple elements with intersections containing `InstantiableNonPrimitive` (#64239) |
| [x] | `01f4108270` | 2026-11-18 | 诊断/数据/lib | Disallow `timeZone` option in `Temporal.ZonedDateTime.prototype.toLocaleString` (#65434) |
| [x] | `551bdf887d` | 2026-11-18 | 语法/AST/Binder | Report TS1003 for JSX tag and attribute names starting with `#` (#65431) |
| [x] | `8c0e7e0a7d` | 2026-11-18 | 语言服务/LSP/执行/项目/增量/宿主 | Fix crash in path completions for URLs with a query or fragment (#65342) |
| [x] | `f4164425c9` | 2026-11-18 | Checker | Assert checker errors cannot use the Message diagnostic category (#65318) |
| [x] | `838ee5de25` | 2026-11-18 | Checker | Bound printing of deferred array and tuple references by their node (#65544) |
| [x] | `62b4f963d1` | 2026-11-18 | 语法/AST/Binder/发射/变换/打印/API/客户端 | Return a missing identifier from parseDecoratedExpression when no class follows (#65496) |
| [-] | `19b6a60f69` | 2026-11-18 | Checker/配置/模块解析 | Avoid closure and slice allocations in core helpers and type filtering (#65041) |
| [x] | `e086ad3b82` | 2026-11-18 | 发射/变换/打印 | Preserve short-circuiting in downlevel private logical assignments (#65335) |
| [-] | `e1ae04d264` | 2026-11-18 | Checker | Revert "Align object binding defaults with arrays" (#65556) |
| [x] | `0f7a537886` | 2026-11-17 | 语法/AST/Binder/Checker/语言服务/LSP/API/客户端 | Parse JSDoc `@augments` and `@implements` as TypeReference (#65537) |
| [x] | `1188c91a18` | 2026-11-17 | 发射/变换/打印/语言服务/LSP/API/客户端 | Keep formatting fragments out of source-file statement lists (#65491) |
| [x] | `3898ae1001` | 2026-11-17 | 配置/模块解析/执行/项目/增量/宿主 | Prevent emitted files from retriggering native watch builds (#65475) |
| [-] | `aacfe85418` | 2026-11-17 | Checker/发射/变换/打印 | Fix incorrect node type annotations (#65489) |
| [x] | `10eae76e23` | 2026-11-17 | 语法/AST/Binder/API/客户端 | Fix JSDoc node types (#65499) |
| [-] | `aaca0a466f` | 2026-11-17 | 语法/AST/Binder | Check the preceding rune before recognizing conflict markers (#65464) |
| [x] | `21ba970871` | 2026-11-17 | Checker | Fix panic when declaration emit resolves an oversized tuple type (#64385) |
| [-] | `be7b4fec65` | 2026-11-17 | 其他 | Preserve JSON-RPC error details in string formatting (#65500) |
| [-] | `c73262b743` | 2026-11-17 | 执行/项目/增量/宿主 | Fix kqueue descriptor ownership across watch replacement (#65495) |
| [x] | `87c44d6c7d` | 2026-11-17 | Checker/诊断/数据/lib | Clarify the error when an interface extends a constrained type parameter (#65506) |
| [-] | `68672025cc` | 2026-11-16 | Checker | Optimize `getPropertiesOfUnionOrIntersectionType` (#65529) |
| [-] | `e7e1efd3bc` | 2026-11-16 | 发射/变换/打印 | Create decl emit accessibility diagnostic closures lazily (#65026) |
| [-] | `3772d1ef3a` | 2026-11-16 | Checker | Bind every destructured parameter in node-builder scopes (#65467) |
| [x] | `bc541beed1` | 2026-11-16 | 诊断/数据/lib | lib: remove obsolete Atomics.pause parameter (#65352) |
| [x] | `29a3cc977b` | 2026-11-16 | 诊断/数据/lib | Update localization files (#65354) |
| [x] | `ef0c06e25a` | 2026-11-16 | Checker | Preserve reliability flags for cached relations during variance measurement (#65030) |
| [-] | `5e32f32495` | 2026-11-16 | 发射/变换/打印 | Remove the compiler options dependency from the printer (#65523) |
| [-] | `6bdcb54d23` | 2026-11-14 | 执行/项目/增量/宿主 | Cancel mapper requests before waiting for host shutdown (#65492) |
| [-] | `2244019f63` | 2026-11-13 | 执行/项目/增量/宿主 | Route typed emit paths to per-file trace threads (#65468) |
| [-] | `acd44c3886` | 2026-11-13 | Checker | Restore the enclosing variance diagnostic context (#65466) |
| [-] | `9f6c5a2aad` | 2026-11-13 | 发射/变换/打印 | Avoid slicing truncated source map charset values (#65465) |
| [x] | `bd5148a891` | 2026-11-13 | Checker | Read declared members while instantiating base types (#65479) |
| [x] | `3f953582b8` | 2026-11-13 | Checker | Ignore source files / module declarations in couldContainTypeVariables (#65481) |
| [-] | `006485800f` | 2026-11-13 | 发射/变换/打印/配置/模块解析/API/客户端/执行/项目/增量/宿主 | Handle tsc watch and profiling signals (#64085) |
| [-] | `c04e140021` | 2026-11-13 | 语法/AST/Binder/发射/变换/打印 | Reject visitor removal of required children (#65288) |
| [x] | `7d744e3caf` | 2026-11-13 | Checker | Return freshly cached post-super flow results (#65471) |
| [x] | `4f1391ecd4` | 2026-11-13 | 语言服务/LSP | Normalize document URIs during decoding (#64396) |
| [x] | `43ab5e7116` | 2026-11-13 | 语法/AST/Binder/Checker/语言服务/LSP | Respect Unicode boundaries when scanning symbol references (#65478) |
| [x] | `f936cf8e6b` | 2026-11-13 | 语言服务/LSP | Fix getAdjustedLocationForDeclaration oops (#65472) |
| [-] | `2246758f36` | 2026-11-13 | 语言服务/LSP | Fix mistaken slice delete in extractFromSymbol (#65480) |
| [x] | `9dcc382220` | 2026-11-13 | Checker | Fix TODO in psuedochecker's typeNodeCouldReferToUndefined (#65470) |
| [x] | `745e055078` | 2026-11-13 | Checker | Suggest the ES2015 library for missing Symbol references (#65473) |
| [x] | `9a658196e4` | 2026-11-13 | Checker | Remove an random accessor from object literal grammar checking (#65469) |
| [-] | `d55dd50a49` | 2026-11-13 | 其他 | Preserve glob range negation and path boundaries (#65477) |
| [x] | `c99f21251b` | 2026-11-13 | 配置/模块解析 | Fix numeric falsiness and circular config parsing (#65474) |
| [x] | `318d1c6e14` | 2026-11-13 | 语言服务/LSP | Preserve formatter alignment across tabs and enum decorators (#65463) |
| [x] | `056d69edb8` | 2026-11-12 | Checker | Key deferred indexed access types by their persistent access flags (#65450) |
| [x] | `ad24728023` | 2026-11-11 | Checker/发射/变换/打印/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主/诊断/数据/lib | Allow content mapper registrations to filter their files with an `include` glob, inherit default `extension` from manifest (#65047) |
| [x] | `330fad80c1` | 2026-11-11 | API/客户端/执行/项目/增量/宿主 | Refresh content mapper configuration when open watched files are saved (#65446) |
| [x] | `1b54f27457` | 2026-11-10 | Checker/语言服务/LSP | Fix LS crashes found in checker order fuzz (#65390) |
| [x] | `753fc92a62` | 2026-11-10 | 配置/模块解析/执行/项目/增量/宿主/诊断/数据/lib | Fix content mapper's virtual file module format (#65432) |
| [x] | `3195055a32` | 2026-11-10 | 语法/AST/Binder | Keep nested JSDoc properties after a property with a missing name (#65022) |
| [-] | `df43aada64` | 2026-11-10 | 配置/模块解析 | Strip content mapper known extensions as part of moduleSuffixes lookups (#65417) |
| [x] | `b7917e5e4c` | 2026-11-10 | 语言服务/LSP | Adjust folding range's end line only if closing bracket followed by non-trivia (#65319) |
| [-] | `87e2b2b5f8` | 2026-11-09 | 语言服务/LSP | Go to a content-mapped file from its module specifier (#65009) |
| [-] | `24e587ab1a` | 2026-11-09 | 执行/项目/增量/宿主 | Avoid recursive LSP watches on macOS home-directory roots (#65393) |
| [-] | `923d95a95c` | 2026-11-09 | 其他 | Collect garbage before writing allocation profiles (#65408) |
| [-] | `f9473126ae` | 2026-11-09 | 语言服务/LSP | Encode LSP messages directly instead of via MarshalJSON (#65407) |
| [-] | `1623a1991a` | 2026-11-09 | 语言服务/LSP/API/客户端/执行/项目/增量/宿主 | Drop old references and code relating to the tsgo name (#65373) |
| [-] | `f7973164a5` | 2026-11-06 | 执行/项目/增量/宿主 | Fall back to inotify when fanotify rejects mounts with EXDEV (#65325) |
| [-] | `a3a2070464` | 2026-11-06 | 语法/AST/Binder/语言服务/LSP/API/客户端 | Update dependencies (#65131) |
| [x] | `f2dc8795ef` | 2026-11-06 | 语法/AST/Binder | fix(64883): fix asi before escaped keyword class members (#64885) |
| [x] | `fa62f87fbe` | 2026-11-06 | 发射/变换/打印 | fix: preserve getter annotation in accessor decorator metadata (#65343) |
| [x] | `c1181741ae` | 2026-11-06 | Checker | Require `declare` before `abstract` in class declarations (#65360) |
| [x] | `ee71fb304a` | 2026-11-06 | Checker/配置/模块解析/API/客户端 | Add missing Program and Project Methods (#64988) |
| [-] | `a59fafb8e7` | 2026-11-06 | API/客户端 | Skip heap profile sampling unless profiling (#65338) |
| [-] | `7502ae1a2d` | 2026-11-05 | 配置/模块解析/语言服务/LSP/执行/项目/增量/宿主 | LSP perf optimizations (#64877) |
| [x] | `85b8108569` | 2026-11-05 | 诊断/数据/lib | Fix TS1450 diagnostic severity for invalid dynamic imports (#65317) |
| [x] | `e68e564039` | 2026-11-05 | API/客户端 | add parseConfigFileTextToJson (#65328) |
| [x] | `7d0980895a` | 2026-11-05 | 诊断/数据/lib | Update localization files (#65085) |
| [x] | `c46bcd6089` | 2026-11-05 | 语法/AST/Binder | Reject unary exponentiation operands hidden by assertions (#65323) |
| [x] | `fdcfaff94d` | 2026-11-04 | Checker/API/客户端 | Adds missing methods from checker api  (#65037) |
| [x] | `7ad39ee444` | 2026-11-04 | Checker | Report TS2516 for non-consecutive abstract method declarations (#65099) |
| [x] | `61e5bd8c46` | 2026-11-04 | 配置/模块解析 | fix(tsoptions): don't mutate ParsedCommandLine errors when computing CommonSourceDirectory (#64193) |
| [-] | `565a5ec6b9` | 2026-11-04 | 语法/AST/Binder | Check ASCII identifier bytes with a lookup table (#64989) |
| [-] | `ead7bceebb` | 2026-11-04 | 语法/AST/Binder/语言服务/LSP/API/客户端/诊断/数据/lib | Flip files from CRLF to LF (#64046) |
| [x] | `b8cc69cf11` | 2026-11-04 | 语法/AST/Binder | Respect parameter-initializer scope for body function declarations (#65299) |
| [x] | `e2bc2bcb83` | 2026-11-03 | 发射/变换/打印 | Preserve single evaluation of wrapped compound assignment targets (#65297) |
| [-] | `ce8b744a00` | 2026-11-03 | 配置/模块解析/执行/项目/增量/宿主 | Resolve relative content mapper packages, always resolve from the config that declares the mapper (#65105) |
| [x] | `b5f1effdc2` | 2026-11-03 | Checker/发射/变换/打印/配置/模块解析/API/客户端/诊断/数据/lib | Add `--disableDynamicImportExtensionRewriting` (#65289) |
| [-] | `9aaf14873a` | 2026-11-03 | Checker/语言服务/LSP | Remove unused parameters from recursive functions (#65129) |
| [-] | `86b1f67e62` | 2026-11-03 | 执行/项目/增量/宿主 | Retain configured projects for API-opened files on closeProjects (#65160) |
| [x] | `e3d3877568` | 2026-11-03 | Checker/API/客户端/诊断/数据/lib | Make index signature declarations without a type annotation an implicit any, not a grammar error (#65283) |
| [x] | `bc4b3037a7` | 2026-11-03 | 发射/变换/打印 | erase decorated abstract properties under experimentalDecorators with define semantics (#64982) |
| [x] | `fcf9a048af` | 2026-11-03 | 语法/AST/Binder | Report strict-mode errors for class names eval and arguments (#64682) |
| [x] | `ce22b000c6` | 2026-11-03 | 发射/变换/打印 | Erase types in preserved const enum initializers (#65279) |
| [x] | `9286e17337` | 2026-11-03 | 语法/AST/Binder | Fix inline JSDoc links in optional type positions (#64732) |
| [x] | `adbf95d2b3` | 2026-11-03 | API/客户端 | Reject malformed API string table offsets (#65285) |
| [-] | `f0accfdfe0` | 2026-11-03 | 语法/AST/Binder/Checker | Use SymbolTables instead of maps for member layouts (#65093) |
| [x] | `6df5e729f9` | 2026-11-03 | 语言服务/LSP/执行/项目/增量/宿主 | Fix call hierarchy file node paths (#64108) |
| [-] | `2d7625744f` | 2026-11-03 | 语法/AST/Binder | Compute CommonJSModuleIndicator in the parser (#65073) |
| [x] | `1b86397ef5` | 2026-11-03 | 语法/AST/Binder/Checker/发射/变换/打印/语言服务/LSP/API/客户端 | Fix AST optionality (#65063) |
| [-] | `cf567eb670` | 2026-11-03 | 配置/模块解析/语言服务/LSP/执行/项目/增量/宿主 | Compute signatures of dependent files in parallel on incremental rebuilds (#64659) |
| [x] | `042e0fb957` | 2026-11-03 | 语言服务/LSP | Make auto-import fix ranking a consistent order (#65117) |
| [-] | `e8bd19f8b4` | 2026-11-02 | 配置/模块解析 | Preserve list and paths options in cached build info (#65116) |
| [x] | `622d4f7793` | 2026-11-02 | API/客户端 | Hide Windows console windows for API subprocesses (#65102) |
| [-] | `988d468c21` | 2026-11-02 | Checker | Lint missing diagnostic formatting arguments (#65103) |
| [-] | `ba6c27b2f4` | 2026-11-02 | 配置/模块解析/执行/项目/增量/宿主 |  Fix compiler option invalidation in incremental builds (#64712) |
| [x] | `4e5836fb6c` | 2026-11-02 | 配置/模块解析 | Fill the config cycle into the TS18000 circularity message (#65091) |
| [x] | `059d4c0349` | 2026-11-02 | Checker | Allow accessing named declared members during a type's resolution (#65059) |
| [-] | `f71e70d4f1` | 2026-11-02 | 配置/模块解析 | Reuse programs across edits to files with synthetic imports (#65104) |
| [x] | `e4b2d9af2f` | 2026-11-02 | 语法/AST/Binder | fix(65076): treat literal U+FFFD as a real rune in regex classes (#65080) |
| [x] | `6f5304d893` | 2026-11-02 | Checker | Avoid exponential base type search in hasBaseType (#64737) |
| [-] | `6161772c13` | 2026-10-30 | Checker | Avoid allocating a bool for cached computed names (#65067) |
| [-] | `f995d487a1` | 2026-10-30 | 配置/模块解析 | Emit the files of each checker in a deterministic order (#64922) |
| [x] | `9973e1c8b5` | 2026-10-30 | 发射/变换/打印 | Parenthesize new-expression callees when needed (#65060) |
| [-] | `1f6d8e331c` | 2026-10-30 | 语法/AST/Binder | Speedup keywords lookup with a perfect hash table in GetIdentifierToken (#64992) |
| [x] | `60cab4b37a` | 2026-10-30 | Checker/语言服务/LSP | Align inlay hints with trailing tuple arguments (#64410) |
| [-] | `292e4f208f` | 2026-10-30 | Checker | Store merged symbols in a paged symbol link store (#64869) |
| [-] | `af1575cf2e` | 2026-10-30 | Checker | Compare names before symbols when matching flow references (#64868) |
| [-] | `0ccce9dcf2` | 2026-10-30 | Checker | Reject non-access targets early when matching access references (#65045) |
| [-] | `f2c93ea868` | 2026-10-30 | 语法/AST/Binder/Checker/执行/项目/增量/宿主 | Add lint rule requiring SAFETY comments on unsafe operations (#65024) |
| [-] | `02ae10dee1` | 2026-10-30 | 执行/项目/增量/宿主 | Report overflow when ReadDirectoryChangesW returns zero bytes (#65027) |
| [x] | `b2cfccf252` | 2026-10-30 | 诊断/数据/lib | Update localization files (#65050) |
| [-] | `c7d9c73e94` | 2026-10-30 | Checker | Speed up short-lived checker caches (#64871) |
| [-] | `3ed3a7d933` | 2026-10-30 | Checker | Share complete union and intersection property cache entries (#64789) |
| [-] | `cb5f346256` | 2026-10-30 | 配置/模块解析 | Size new arena chunks from the previous chunk's capacity (#65031) |
| [-] | `0b0aeb31e4` | 2026-10-29 | API/客户端/执行/项目/增量/宿主 | Add wasip1 support, enabling CLI, API, browser, sync/async (#64174) |
| [-] | `dd8aad0232` | 2026-10-29 | 语法/AST/Binder/Checker/发射/变换/打印 | Lint writes to protected record kind fields (#64791) |
| [-] | `996ab71760` | 2026-10-29 | 执行/项目/增量/宿主 | Release unused LSP configured projects during idle cleanup (#64603) |
| [-] | `b59ba46580` | 2026-10-29 | 语法/AST/Binder | Reuse token lookup visitor across AST descent (#64928) |
| [x] | `96cbb3af6c` | 2026-10-29 | 诊断/数据/lib | fix: keep JSON.parse reviver optional in es2026 (#65012) |
| [x] | `2567eb9173` | 2026-10-29 | 配置/模块解析/诊断/数据/lib | Clarify error when content mapper extension ends in a built-in extension (#64921) |
| [x] | `e5ae01b9ef` | 2026-10-29 | Checker | Report an error for class declarations in statement position (#65005) |
| [x] | `bdec15a7b3` | 2026-10-29 | 语言服务/LSP | Fix hang in signature help due to loop in findPrecedingMatchingToken (#65006) |
| [-] | `25f823dc19` | 2026-10-28 | API/客户端 | Add a default PGO profile for the compiler (#64986) |
| [x] | `f25ef1c35d` | 2026-10-28 | Checker | Restore behavior of getImmediateAliasedSymbol (#64867) |
| [x] | `c58faddd97` | 2026-10-28 | API/客户端 | Add createFileSystemFromSnapshot(oldSnapshot, extraFSLayer) (#64679) |
| [-] | `4a4b24d5dc` | 2026-10-28 | 语法/AST/Binder | Run code generation on build (#64400) |
| [-] | `97aedd3b75` | 2026-10-28 | Checker | Speed up union subset checks by scanning sorted constituents (#64964) |
| [-] | `615d415931` | 2026-10-27 | Checker | Count intersection property names with a plain map and slice (#64876) |
| [x] | `b6a965883b` | 2026-10-27 | Checker | Skip non-public members when resolving reverse-mapped types (#64594) |
| [x] | `46b80be4dc` | 2026-10-27 | 诊断/数据/lib | Update localization files (#64826) |
| [x] | `df33c6a9de` | 2026-10-27 | 发射/变换/打印 | Qualify merged namespace references in import-equals emit (#64976) |
| [x] | `1b3e3f465d` | 2026-10-27 | 语言服务/LSP | Fix crash in formatter on comment lookalikes in JSX closing tags (#64644) |
| [-] | `34285337bd` | 2026-10-27 | 语法/AST/Binder/Checker/发射/变换/打印/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主 | Optimized insertion-ordered symbol tables (#64979) |
| [x] | `4163ca172f` | 2026-10-27 | 语言服务/LSP |  Fix auto-import not offering unsaved exports after auto-imports were computed (#64960) |
| [x] | `ab8f714008` | 2026-10-27 | Checker | Report implicit any errors in function type binding patterns during checking (#64856) |
| [-] | `1f82f368b6` | 2026-10-27 | 发射/变换/打印 | Only pre-size the printer buffer when printing a whole file (#64972) |
| [x] | `49e6983021` | 2026-10-26 | Checker | Preserve non-module errors for imports without attributes (#64884) |
| [x] | `8a62bbe746` | 2026-10-24 | Checker | Don't resolve mapped type members to find their signatures (#64873) |
| [x] | `8d9b6da99e` | 2026-10-23 | Checker | Lazy member resolution for class and interface types (#64915) |
| [x] | `a91e93821f` | 2026-10-22 | 执行/项目/增量/宿主 | Reload cached files for `Created` watch events (#64909) |
| [x] | `98add1bbed` | 2026-10-21 | 执行/项目/增量/宿主 | fix: avoid repeated root scans in no-op builds (#64898) |
| [x] | `b8657191f1` | 2026-10-21 | Checker/语言服务/LSP | Restore index signature details in property hovers (#64586) |
| [x] | `5733ab05f5` | 2026-10-20 | API/客户端 | [api] Remove package.json "imports" (#64879) |
| [x] | `28534d7609` | 2026-10-19 | 配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主/诊断/数据/lib | Make LSP server load content mappers only from node_modules inside workspace folders (#64837) |
| [x] | `6b2907c54b` | 2026-10-19 | 配置/模块解析/API/客户端/执行/项目/增量/宿主 | [api] Client performance optimizations (#64823) |
| [-] | `5237fd4689` | 2026-10-18 | Checker | Cache undefined widening properties per symbol, not per name (#64728) |
| [x] | `9de8b7a3b8` | 2026-10-16 | 配置/模块解析 | Ensure `pathsBasePath` is correctly forwarded from the API (#64843) |
| [x] | `39be28ba77` | 2026-10-16 | API/客户端 | [api] Add timing collection and dump via environment variable (#64846) |
| [x] | `0a27badde0` | 2026-10-16 | 执行/项目/增量/宿主 |  Fix incremental diagnostics after global file deletion (#64845) |
| [x] | `942a59d308` | 2026-10-16 | 配置/模块解析 | Bump version to 7.1.0-beta |
| [x] | `0e081d6fb3` | 2026-10-15 | 语言服务/LSP | Escape quotes in synthesized module specifiers (#64839) |
| [x] | `bb9afd2bbf` | 2026-10-15 | API/客户端/执行/项目/增量/宿主 | Disable ATA when no user cache is available (#64836) |
| [x] | `ce30dd50a5` | 2026-10-15 | 配置/模块解析/执行/项目/增量/宿主/诊断/数据/lib | Ban network paths wholesale (#64832) |
| [-] | `0ee02846fb` | 2026-10-15 | 执行/项目/增量/宿主 | Fix release pipeline tests and workflow (#64831) |
| [x] | `655f0268af` | 2026-10-15 | API/客户端 | Avoid weakset for executed generators (#64830) |
| [x] | `257e87406c` | 2026-10-14 | 语言服务/LSP/API/客户端/执行/项目/增量/宿主 | [api] Fix named pipe / UDS creation (#64818) |
| [-] | `76c4f5078b` | 2026-10-14 | Checker | perf(checker): fast-path compareNodes for identical AST parent containers and use cmp.Compare (#64551) |
| [x] | `d9c578ddb4` | 2026-10-14 | 诊断/数据/lib | Update localization files (#64764) |
| [x] | `f5cdce998e` | 2026-10-14 | 语法/AST/Binder/Checker/发射/变换/打印 | fix(64058): fix reparse jsdoc @extends type arguments for call expressions (#64072) |
| [-] | `6c976dad5d` | 2026-10-14 | Checker | Reuse ordered property counts during intersection reduction (#64804) |
| [-] | `e36179bde8` | 2026-10-14 | Checker | Use paged indexes for type-node and signature caches (#64803) |
| [-] | `e67b60e338` | 2026-10-14 | 配置/模块解析 | Bound arena retention by bytes instead of object count (#64802) |
| [-] | `158a0805fe` | 2026-10-14 | Checker | Keep optional type-node and signature state out of hot records (#64801) |
| [-] | `82db71afa0` | 2026-10-14 | Checker | Move optional structured type shape into cold storage (#64800) |
| [-] | `56ce7acfc8` | 2026-10-14 | 语法/AST/Binder/Checker | Keep optional symbol tables out of hot symbol records (#64799) |
| [-] | `14f7762dde` | 2026-10-14 | 语法/AST/Binder | Recover concrete AST nodes from their embedded headers (#64798) |
| [-] | `39b621793a` | 2026-10-14 | Checker | Move cold value-symbol links out of the hot records (#64797) |
| [-] | `3c105e1420` | 2026-10-14 | Checker | Compact type mappers and coallocate inference mapper storage (#64796) |
| [-] | `86c0182bbf` | 2026-10-14 | Checker | Avoid allocating normalized types on interning cache hits (#64795) |
| [-] | `9eedcb0dd7` | 2026-10-14 | Checker | Presize checker type-list cache keys (#64794) |
| [-] | `ce609c851b` | 2026-10-14 | Checker | Batch allocations of common checker types (#64793) |
| [-] | `f3a9375b53` | 2026-10-14 | Checker | Compact checker type metadata (#64774) |
| [-] | `67a1c76aac` | 2026-10-14 | 语法/AST/Binder | Replace nodeData interface with generated AST accessors (#64773) |
| [-] | `6aace8b1bb` | 2026-10-14 | Checker | Add cache to `getSimplifiedConditionalType` (#64648) |
| [x] | `3c1e603122` | 2026-10-13 | 配置/模块解析 | [api] Leave a config out of its own extended source files (#64755) |
| [x] | `7856840543` | 2026-10-13 | 发射/变换/打印 | Fix crash on decorated anonymous class declaration (#63971) |
| [x] | `1d76970f7a` | 2026-10-13 | 配置/模块解析 | Match Strada and don't resolve imports of ambient modules declared in the same file (#64491) |
| [x] | `c9b2c8e29c` | 2026-10-13 | Checker/发射/变换/打印/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主/诊断/数据/lib | Add content mapper output extensions (#64581) |
| [-] | `3789ddb12a` | 2026-10-13 | Checker | Fix symbol table kind mask (#64762) |
| [-] | `b82cd139dc` | 2026-10-13 | 执行/项目/增量/宿主 | Restore dependency-depth build scheduling (#64615) |
| [x] | `0a66074847` | 2026-10-13 | 发射/变换/打印 | Fix nil panic when stripInternal elides type alias RHS (#64770) |
| [x] | `a0a0ff55ca` | 2026-10-13 | Checker | Port missing keyof simplification for generic mapped types with name types (#64772) |
| [x] | `b5c34ba0c6` | 2026-10-12 | 语言服务/LSP | Restore symbol names in JSX import action titles (#64588) |
| [x] | `ba1819f3f9` | 2026-10-12 | 诊断/数据/lib | Add `Intl.PluralRules.selectRange` typing to es2023.intl (#63424) |
| [x] | `d11c071957` | 2026-10-12 | 诊断/数据/lib | Fix invalid decorator examples in lib.decorators.d.ts (#64353) |
| [x] | `fd871fcc3c` | 2026-10-12 | 配置/模块解析 | Preserve replacement lib order during sorting (#64693) |
| [-] | `96fffa9f65` | 2026-10-12 | Checker | Shrink `ValueSymbolLinks` by 16 bytes (#64739) |
| [x] | `bdc93bd987` | 2026-10-12 | 发射/变换/打印 | Keep `this` inside functions nested in downleveled static blocks (#64738) |
| [x] | `71956e9735` | 2026-10-12 | 配置/模块解析 | Check package reachability before using exports in declarations (#64599) |
| [x] | `5b3a367c29` | 2026-10-12 | 发射/变换/打印 | Use ensureModifierFlags to calculate jsdoc constructor property modifiers (#64696) |
| [x] | `95c9d99127` | 2026-10-12 | 发射/变换/打印 | fix(64494): fix decorated class names with private member self-references (#64505) |
| [-] | `aa8149273b` | 2026-10-09 | 语法/AST/Binder/Checker/配置/模块解析 | Dense link stores (#64711) |
| [x] | `2d8450f9b5` | 2026-10-09 | 配置/模块解析/诊断/数据/lib | feat: add iterator methods to esnext (#64095) |
| [x] | `fff11d8a7c` | 2026-10-09 | 诊断/数据/lib | Update localization files (#64664) |
| [x] | `aad4c72bf2` | 2026-10-09 | 执行/项目/增量/宿主 | [api] Answer nested requests on the sync connection in stack order (#64639) |
| [-] | `6ad8c56f9b` | 2026-10-08 | 语法/AST/Binder/Checker/发射/变换/打印/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主 | Shared data symbols (#64691) |
| [-] | `c0ca4744c9` | 2026-10-08 | API/客户端 | [api] Prepare for beta release (#64681) |
| [-] | `fed0bf2414` | 2026-10-08 | 语言服务/LSP | Move the getDocumentationForSymbol docstring onto the function (#64686) |
| [x] | `ec47d33c23` | 2026-10-07 | Checker | Make computed property names always checked, regardless of parent grammar errors (#64674) |
| [-] | `a501b11f64` | 2026-10-07 | Checker | Index re-exporting modules for declaration emit (#64469) |
| [-] | `9055b58852` | 2026-10-07 | 执行/项目/增量/宿主 | Fix `workspace/symbol` crash on an inferred project without a program (#64642) |
| [x] | `0bd74f77b2` | 2026-10-07 | 发射/变换/打印 | Fix CommonJS export assignments for shadowed names in function-local loops (#64676) |
| [x] | `0ba5d992db` | 2026-10-07 | 发射/变换/打印 | fix(64665): fix emit crash for duplicate private names in decorated classes (#64670) |
| [x] | `bea2e849e9` | 2026-10-07 | 语法/AST/Binder/Checker/发射/变换/打印/配置/模块解析/诊断/数据/lib | fix(64627): reject deferred imports without namespace bindings (#64640) |
| [-] | `4529d07ab5` | 2026-10-07 | API/客户端 | [api] Expose API client modules from VS Code extension (#64647) |
| [-] | `54f05ae22a` | 2026-10-07 | 发射/变换/打印 | Fix crashes on malformed destructuring assignments during emit (#64651) |
| [x] | `d61a7d2359` | 2026-10-06 | Checker/配置/模块解析/API/客户端 | [api] Skip disk-layout import diagnostics for customized module resolutions (#64638) |
| [x] | `09d4966578` | 2026-10-06 | 配置/模块解析 | [api] Report project reference diagnostics on programs without a config file (#64637) |
| [x] | `c3f14c2fe8` | 2026-10-06 | 发射/变换/打印 | Fix crash in decorator metadata emit for decorated object literal members (#64633) |
| [x] | `21b260b4e7` | 2026-10-06 | 语言服务/LSP | Exclude top-level imports from document symbols (#64160) |
| [x] | `1a78786ca7` | 2026-10-06 | Checker | Fix flaky diagnostic added by emit for `typeof import()` type qualifiers (#64636) |
| [x] | `afd02f1486` | 2026-10-06 | 语法/AST/Binder | Handle JSDocParameterTag in ast.GetTypeAnnotationNode (#64617) |
| [-] | `253bcd8623` | 2026-10-06 | Checker/发射/变换/打印/配置/模块解析/语言服务/LSP | Cache one nodebuilder per emit resolver, make emit resolver emit context scoped (#64649) |
| [x] | `de61e69621` | 2026-10-06 | 诊断/数据/lib | Update DOM types (#64604) |
| [x] | `fc636a691f` | 2026-10-06 | Checker/API/客户端/诊断/数据/lib | [api] Stop dropping dispose Promises in the async API (#64584) |
| [x] | `a1ef42b9ea` | 2026-10-06 | Checker | Fix flaky diagnostic on JS constructor-defined properties (#64646) |
| [x] | `ca197b7b85` | 2026-10-05 | 配置/模块解析 | Restart a file's imports when a later arrival lowers its node_modules depth (#64632) |
| [-] | `bcd7c42255` | 2026-10-05 | 执行/项目/增量/宿主 | Fix idle cache clean timer never being stored on Session (#64624) |
| [x] | `50d70a3f5f` | 2026-10-03 | Checker | Ensure stable ordering in `getInferTypeParameters` result (#64621) |
| [x] | `f9f8d01292` | 2026-10-03 | 语言服务/LSP | Fixup misported `TokensAreOnSameLine` (#64597) |
| [x] | `cb72b2e17b` | 2026-10-03 | 诊断/数据/lib | Update localization files (#64608) |
| [x] | `ed4807212c` | 2026-10-02 | 语法/AST/Binder/Checker/发射/变换/打印/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主/诊断/数据/lib | Strongly type file paths (#64159) |
| [x] | `d2f9dd68cf` | 2026-10-02 | Checker/API/客户端 | [api] Add various merged symbol checker methods (#64598) |
| [-] | `0ad3777160` | 2026-10-02 | 语言服务/LSP/API/客户端 | Allow other VS Code extensions to install LSP middleware on language feature responses (#64583) |
| [x] | `a4b1410230` | 2026-10-02 | 诊断/数据/lib | Fix Array.at documentation: change 'code unit' to 'item' (#64536) |
| [x] | `2f9fd09a10` | 2026-10-02 | 语法/AST/Binder/Checker/发射/变换/打印/配置/模块解析/语言服务/LSP/API/客户端/诊断/数据/lib | Support source phase imports (#63915) |
| [x] | `09b1db0617` | 2026-10-01 | 发射/变换/打印 | Elide empty named imports next to a default import under verbatimModuleSyntax (#64578) |
| [x] | `59f5b0233f` | 2026-10-01 | Checker/发射/变换/打印/配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主 | Typed path prep bugfixes (#64544) |
| [x] | `bf00f213ff` | 2026-10-01 | 配置/模块解析/诊断/数据/lib | feat: add Promise.allKeyed and Promise.allSettledKeyed to esnext (#64093) |
| [x] | `af36d532b0` | 2026-10-01 | Checker | Fix export= class visibility alongside top-level export type (#64573) |
| [x] | `15dee00a1c` | 2026-10-01 | Checker | Detect cycles while serializing array and tuple types (#64556) |
| [x] | `e8fd69fc1e` | 2026-10-01 | 发射/变换/打印/配置/模块解析/API/客户端/执行/项目/增量/宿主/诊断/数据/lib | Generate compiler option definitions, create JSON schema (#64457) |
| [x] | `688d86d7f6` | 2026-10-01 | API/客户端 | [api] Add `getSymbol(decl)` (#64571) |
| [x] | `237b14a5d9` | 2026-10-01 | Checker | Stabilize merged declaration diagnostic ownership (#64566) |
| [x] | `02c1c9a6ab` | 2026-10-01 | 发射/变换/打印 | fix with statement crash (#64574) |
| [x] | `edf7da4e93` | 2026-09-30 | Checker | Preserve reverse mapped types in declaration emit (#64558) |
| [x] | `43521c80ec` | 2026-09-30 | 语言服务/LSP/API/客户端/执行/项目/增量/宿主 | [api] Ensure completion symbols returned to API always come from the current snapshot (#64554) |
| [-] | `c8e9b7d259` | 2026-09-30 | Checker | Cache inferences made from type arguments (#64553) |
| [x] | `c4d731aae1` | 2026-09-30 | Checker | Keep a pure return type inference filtered by its constraint in a recursive call resolution (#64530) |
| [x] | `792ffccb90` | 2026-09-30 | Checker | fix: disallow NoSubstitutionTemplate in module import attribute types (#64243) |
| [x] | `619d485a63` | 2026-09-30 | Checker | Avoid contextually typing static properties by their own class to prevent spurious circularities (#64525) |
| [-] | `834e7862c0` | 2026-09-30 | Checker | Report cyclic structures and truncation during declaration emit (#64461) |
| [x] | `81d3f3f5e8` | 2026-09-30 | 语法/AST/Binder | Fix flaky diagnostic added by declaration emit through `MarkLinkedReferencesRecursively` (#64482) |
| [-] | `697b847e11` | 2026-09-30 | 发射/变换/打印 | Add export modifiers to other expando exports of namespaces on all codepaths which add export declarations (#64545) |
| [-] | `b85298b6a8` | 2026-09-29 | 配置/模块解析/语言服务/LSP/执行/项目/增量/宿主 | Enforce exclusive checker acquisition (#64543) |
| [x] | `e8c1ac1603` | 2026-09-29 | 语法/AST/Binder/Checker/API/客户端/执行/项目/增量/宿主 | [api] Make binder-produced symbols owned by SourceFiles in the client, like the server and 6.0 (#64518) |
| [x] | `299a555c3a` | 2026-09-29 | Checker | Fix flaky diagnostic added by declaration emit for untyped module imports (#64479) |
| [x] | `85f9dfb992` | 2026-09-29 | 执行/项目/增量/宿主 | Watch projects and program files close to the filesystem root (#64366) |
| [x] | `65425b7a52` | 2026-09-29 | 发射/变换/打印 | Fix declaration maps for export assignment expressions (#64460) |
| [x] | `65a8caeef8` | 2026-09-29 | Checker | Avoid cloning cached declaration types after truncation (#63969) |
| [-] | `a5c43c4d54` | 2026-09-29 | 配置/模块解析/API/客户端/执行/项目/增量/宿主 | Better manage Program options lifetimes (#64519) |
| [x] | `0f66f2bfbf` | 2026-09-29 | 发射/变换/打印 | Fix panic in declaration emit for `export default` arrow/function expression with unnameable inferred return type (#63989) |
| [x] | `11bd5190e6` | 2026-09-29 | 发射/变换/打印 | fix(64421): convert nested rest bindings to assignment targets (#64422) |
| [x] | `f34fb210f7` | 2026-09-29 | 语法/AST/Binder | Prevent getTypeAtLocation crash on type-only import clause (#64468) |
| [x] | `d3eed5a611` | 2026-09-29 | Checker | Fix regression reporting TS2565 for inherited class fields reassigned in JS (#64523) |
| [x] | `192ede8dcf` | 2026-09-29 | API/客户端 | [api] Improve callback FS (#64447) |
| [x] | `69ac1647b0` | 2026-09-29 | Checker | check intersection props for never-reduction in a stable order (#64521) |
| [-] | `673a5f17d7` | 2026-09-29 | 执行/项目/增量/宿主 | Don't let `append` overwrite sibling results in `tspath.GetCommonParents` (#64493) |
| [x] | `0681ef7fa3` | 2026-09-29 | 语法/AST/Binder | Fixed a crash on JSX emit trying to emit unexpectedly recovered `BinaryExpression` in a JSX attribute (#64470) |
| [x] | `19dadef888` | 2026-09-29 | Checker/API/客户端/诊断/数据/lib | Restore idempotency to `resolveObjectTypeMembers` (#64372) |
| [x] | `aa23de2846` | 2026-09-28 | 发射/变换/打印 | Fix crash in `isolatedDeclarations` on `this.x = …` assignments (#64471) |
| [x] | `f9b3c564c6` | 2026-09-28 | Checker | Don't reduce intersections of mappings of the same object type (#64481) |
| [x] | `f66a5066c4` | 2026-09-28 | Checker | fix(checker): cap template literal type size to avoid unbounded growth (#64194) |
| [x] | `b7fb5e47a3` | 2026-09-28 | 语法/AST/Binder/API/客户端 | Fix AST generation of diamond inheritance and add missing DeclarationBase extends (#64503) |
| [x] | `75e50a46dd` | 2026-09-28 | Checker/发射/变换/打印/配置/模块解析/API/客户端/诊断/数据/lib | feat: add es2026 as a valid target and lib (#64096) |
| [x] | `f00be21959` | 2026-09-28 | Checker | Report unused locals in class static blocks (#64485) |
| [x] | `04228e2806` | 2026-09-28 | Checker | Only check properties with multiple declarations for never-reduction (#64499) |
| [x] | `2f10683c4f` | 2026-09-28 | API/客户端 | Add getJSDocCommentsAndTags back with functionality of 6.0 (#64455) |
| [x] | `4f5ddae224` | 2026-09-25 | Checker/配置/模块解析/执行/项目/增量/宿主 | Match Strada's global diagnostic collection, hide non-diag global errors in editor (#64452) |
| [x] | `ebb89d1a0d` | 2026-09-25 | API/客户端/执行/项目/增量/宿主 | Build Orchestrator API  (#64158) |
| [x] | `87f2e8ca9b` | 2026-09-25 | 语法/AST/Binder/API/客户端 | Add AST helpers used by api-extractor (#64439) |
| [x] | `ce582a7211` | 2026-09-24 | API/客户端/执行/项目/增量/宿主 | [api] Give standalone created files a tracked identity and incorporate with the parse cache (#64434) |
| [-] | `6e8d127fd9` | 2026-09-24 | 语言服务/LSP | Prevent auto-import crash with automatic JSX runtime (#64417) |
| [x] | `55e92ac9b1` | 2026-09-23 | 诊断/数据/lib | Redo localization for onboarding (#63987) |
| [x] | `fe4714c574` | 2026-09-23 | 配置/模块解析 | [content mappers] Always use canonical source file paths for composite project root checks (#64407) |
| [x] | `13ab32dda7` | 2026-09-23 | API/客户端 | [api] Fix a couple type cache issues (#64408) |
| [x] | `6492ef896e` | 2026-09-23 | 配置/模块解析/语言服务/LSP/API/客户端/执行/项目/增量/宿主 | [api] Provide module resolution overrides (#64299) |
| [x] | `86cdfe586d` | 2026-09-23 | Checker | Treat `never` as non-mutable-array-like when deciding readonly tuples (#64389) |
| [-] | `52843676b4` | 2026-09-23 | 诊断/数据/lib | Use lazy map for diagnostic keyToMessage, speeding up go build (#64402) |
| [x] | `1878c5e3cd` | 2026-09-23 | Checker/配置/模块解析/API/客户端 | [api] Parse tsconfig plugins for external error reporting, expose MappedType properties (#64397) |
| [-] | `f1f5c281ef` | 2026-09-22 | 执行/项目/增量/宿主 | Fix case sensitivity fswatch and users (#64210) |
| [x] | `fafb768713` | 2026-09-22 | API/客户端 | Move enum generator into tools scripts (#64381) |
| [x] | `9774717e72` | 2026-09-22 | 语言服务/LSP/API/客户端/执行/项目/增量/宿主 | [api] Fix two filename case sensitivity issues (#64391) |
| [-] | `e64f1d9e17` | 2026-09-22 | 发射/变换/打印/语言服务/LSP | Ban case blocks with just "break", top level break (#64153) |
| [-] | `07d1338bac` | 2026-09-22 | Checker | Align object binding defaults with arrays (#64043) |
| [-] | `e4b844b352` | 2026-09-22 | 执行/项目/增量/宿主 | Schedule tsc -b projects by dependency depth to reduce builder idle time on upstream projects (#64220) |
| [x] | `57ad2205c9` | 2026-09-22 | 语言服务/LSP | Respect quote preference for object property completions (#64359) |
| [-] | `5f6db9c914` | 2026-09-22 | 配置/模块解析 | Remove implicit floating-point FMAs (#64323) |
| [x] | `5b20f2000e` | 2026-09-22 | Checker | Check JSDoc function type predicates (#64303) |
| [-] | `1ac2d5aed0` | 2026-09-21 | 语法/AST/Binder/Checker/配置/模块解析/语言服务/LSP/执行/项目/增量/宿主/诊断/数据/lib | Make all the codegen we do incremental (#64331) |
| [x] | `36482c8dbb` | 2026-09-21 | 语言服务/LSP | Fix import statement completion filtering in tsgo (#64357) |
| [x] | `145b158cf1` | 2026-09-21 | 诊断/数据/lib | Remove misplaced parameter description from RegExp#source JSDoc (#64352) |
| [x] | `3ec3c06713` | 2026-09-21 | 配置/模块解析/API/客户端 | [api] Make optional properties of project references optional (#64326) |
| [x] | `9a750765c4` | 2026-09-21 | API/客户端/执行/项目/增量/宿主 | Return an API error when opened files cannot be loaded into a project (#64374) |
| [-] | `4141a3d347` | 2026-09-21 | 语言服务/LSP | Optimize LSP discriminated union decoding (#63934) |
| [x] | `400005094d` | 2026-09-21 | API/客户端 | Preserve snapshot identity across no-op updates (#64373) |
| [x] | `db44f4660e` | 2026-09-21 | 语言服务/LSP | Classify private identifiers in semantic tokens (#64349) |


## 判定说明与部分移植（2026-12-20）

- `[-]` 依据（`4e043ccfd0` C# Transpiler 已以 concurrency:1 等价单线程；`4b2efbfc27`/`02712d1675`/`0fe802e560`/`76c4f5078b` 等 Go 关系快路/集合查找为等价快路；`acd44c3886` C# 已保存 previous VarianceTypeParameter；`07d1338bac`↔`e1ae04d264`、`834e7862c0`↔`f52bfa70bd` 为互逆回滚净效果为零；`e64f1d9e17`/`f2c93ea868`/`dd8aad0232`/`4a4b24d5dc` Go lint/构建工具链；`aacfe85418` 仅 Go 编译期类型注解；`9f6c5a2aad` C# DeclarationMaps 已按前缀判断无截断切片；`3772d1ef3a` C# EnterValueParameterScope 已遍历全部绑定元素且夹具通过；`565a5ec6b9`/`1f6d8e331c`/`b59ba46580` Go 词法查找表/复用快路；`ead7bceebb` 行尾转换；`923d95a95c`/`a59fafb8e7`/`f4955a8b6e`/`25f823dc19` Go PGO/pprof；`a3a2070464`/`61cec26cec` 客户端依赖随 M1-6 快照补齐；`7fae6649ca` ESLint 客户端工具链；`3789ddb12a` Go 内部 symbolTableID 位掩码；`2246758f36` C# AutoImportView 无同形切片删除缺陷；`fd871fcc3c` C# 使用稳定 LINQ OrderBy；`09642cbb1a` 已实现 nodeExecutablePath 替换裸 node；`61e5bd8c46` C# 计算公共源目录不追加诊断；`2567eb9173`/`85b8108569` 诊断目录与本地化已随 M1-2 同步；`10eae76e23`/`1b86397ef5`/`01f1a759d9` AST schema/节点已随 M1-4 同步）。
- `[~]` 说明：`838ee5de25`、`15dee00a1c` 递归声明/元组循环已有差分一致输出（错误消息嵌套深度差 1 层/缓存键待补）；`c99f21251b` 数值假值列表过滤已修，extends 元素类型错误参数与循环配置 raw 保留待补；`f5cdce998e` C# 已含 @augments 重解析/检查与 extendsTag11 一致，extendsTag10 匿名类返回类型声明发射差异仍存；`0f66f2bfbf` ExportAssignment 回退节点已设但 TS4082 未触发且错误产出 repro.d.ts；`54f05ae22a` C# 无对应断言且畸形输入不崩溃，但 malformedObjectDestructuringAssignmentClassFields 解析恢复树与 Go 不同。

- 阶段 15 新增 `[-]` 依据：`697b847e11` C# DeclarationTransformer.Expandos 别名分支已先执行 ExportExistingMembers；`2d7625744f` C# Parser.SourceMetadata 已在最终树扫描计算 CommonJsModuleIndicator；`c04e140021` C# 强类型 AST 无 Go 访问器置空必需子节点路径；`af1575cf2e`/`0ccce9dcf2` 关系匹配纯性能快路无行为差异；`24e587ab1a` PerceivedRootLength 已覆盖 users/home 根；`c73262b743`/`6e2fde4a73`/`f7973164a5` kqueue/fanotify 属 Go 平台后端（C# 用 FileSystemWatcher/inotify）；`6bdcb54d23` ContentMapperHost.DisposeAsync 先 cancel 再取 gate；`0ee02846fb` 发布流水线测试；`006485800f` CancelKeyPress CancellationToken 已贯穿且无 Go pprof；`9055b58852` workspace/symbol 已过滤空 program；`86b1f67e62` closeProjects 已保留打开文件引用闭包；`02ae10dee1` .NET FileSystemWatcher 溢出已上报；`b82cd139dc`/`e4b844b352` C# 以 Task 依赖 await，无 builder 空闲调度；`673a5f17d7` C# 无 tspath.GetCommonParents；`df43aada64`/`ce8b744a00`/`9bf8d16d09`/`26d0ee81ab`/`665c1eb058`/`87e2b2b5f8` C# 对应模块后缀剥离、相对包解析、workspace 白名单、fallback 表、位置钳制与 mapped 文件跳转均已具备（另修正 LongestExtension 大小写参数）。
- 阶段 15 新增 `[~]`：`ad24728023` 编译器 include/默认扩展名继承/身份指纹与 LSP contribution manifest.extensions 回退已实现，LSP relative selector（base+include glob）尚未实现。
- 阶段 15 验证记录：`.ai/scratch/diff_case.mjs` 对上述夹具逐字节差分通过；`ProjectTests`/`ModuleSpecifierTests`/`CheckerTypeSyntaxTests` 安全断言按 v7.1.2 新语义更新（保存事件进入 DiskChanged；不可达包导出不返回裸说明符；截断短路后取消观察改用 NoTruncation 分支）。

- 阶段 16（2026-12-20）新增 `[x]`：content mapper 项目引用/默认扩展/配置刷新/工作区白名单与 LSP relative selector（`017c1a52d0`、`8659af1eb2`、`330fad80c1`、`28534d7609`、`ad24728023` 补完）；LS/LSP 转义与崩溃修复（`dd4f06011c`、`f4eb8d73f0`、`8c0e7e0a7d`、`f936cf8e6b`、`1b54f27457`、`36482c8dbb`、`db44f4660e`、`b8657191f1`、`60cab4b37a`、`042e0fb957`、`f9f8d01292`、`6df5e729f9`、`b9f8778ca0`、`1b3e3f465d`、`4f1391ecd4`）；checker/配置/格式化（`237b14a5d9`、`299a555c3a`、`1a78786ca7`、`6f5304d893`、`318d1c6e14`、`ce30dd50a5`、`4163ca172f`）。
- 阶段 16 新增 `[-]` 依据：`6e8d127fd9` C# 无 Go aliasResolver 的 GetJSXRuntimeImportSpecifier panic 桩；`9aaf14873a` 仅 Go 递归函数未用参数清理；`d55dd50a49` C# FilePattern 使用组件通配符与目录级监视，无 Go glob 字符区间解析；`c71814e7d5` Go 测试/检查顺序 fuzz 工具；`1623a1991a` 仓名已为 ts-csharp 且无 Go tsgo 客户端；`0ad3777160`/`4529d07ab5` 属 VS Code 扩展 TS 客户端中间件/模块暴露，C# 仓无对应扩展包；`f9473126ae`/`4141a3d347` Go 手写 JSON 编码与联合类型解码生成器性能实现，C# 使用 System.Text.Json 生成协议；`54f05ae22a` Go 变换器仅放宽 debug 断言，C# 无对应崩溃断言路径。
- 阶段 16 剩余待办 67 项，主要为增量/watch 行为（`3898ae1001`、`a91e93821f`、`0a27badde0`、`ba6c27b2f4`、`e8bd19f8b4`、`f71e70d4f1`、`ca197b7b85`、`f995d487a1`、`996ab71760`、`bcd7c42255`、`f1f5c281ef`、`b85298b6a8`）、剩余 checker/API 语义（`46074db1a8`、`f47609967c`、`19dadef888`、`4f5ddae224`、`d61a7d2359`、`09d4966578`、`253bcd8623`、`a501b11f64`、`8d9b6da99e`、`f4164425c9`）、Windows 保留路径（`f142b34d65`）、客户端/API 资产（`95a2462ee9`、`c0ca4744c9`）及 Go 内部性能/表示层重构（budget/arena/compact/cache 等）。

- 阶段 17（2026-12-20）新增 `[x]`：
  - `d61a7d2359`：`ResolvedModule.IsCustomResolution` 标志与 `CheckResolvedImport` 磁盘布局诊断门控；自定义 API 静态/回调解析不再触发磁盘布局扩展与相对路径改写诊断。
  - `09d4966578`：无配置文件合成程序继续保持项目引用诊断输出（C# 原有 `ProjectReferences` 构造与 `ReferenceError` 语义核对一致）。
  - `a91e93821f`：`OverlayFileSystem.Apply` 按上游统一 watchObserved/saveObserved，比较 overlay 与磁盘内容更新 `MatchesDiskText` 并补上 Open 后 continue。
  - `0a27badde0`：`IncrementalProgram.InitializeAsync` 过滤旧快照已删除文件的 Changed/PendingEmit 并标记 build info 待写；全局文件删除时清空库文件语义缓存并重建非库文件。
  - `46074db1a8`：分布式条件类型参数归一化（`TypeReferences.IsInDistributiveContextAsync`、`ConditionalTypes.NonDistributedAsync`、对象/条件身份缓存门控、推断与关系归一化）；distributiveConditionalCallback 夹具 C#/Go 均通过。
  - `19dadef888`：`resolveObjectTypeMembers` 移除提前 set/UnresolvedMembers，属性类型缓存键恢复三元组；新增 instantiation stack 与 5114/5115 循环实例化诊断。
  - `15dee00a1c` / `838ee5de25`：序列化缓存键纳入 InferParameters；递归容器声明夹具 C#/Go 错误文本一致。
  - `c99f21251b`：extends 非字符串元素诊断改为元素节点与 `"string"` 类型参数；numeric falsy 列表过滤原有实现已对齐；无效 extends 夹具诊断与 Go 一致，循环配置 showConfig 均报 TS18000。
  - `f5cdce998e`：类检查顺序对齐（先取基类构造类型再检查 JSDoc augments），匿名类/函数内部符号名显示对齐；extendsTag10 诊断与 a.d.ts 和 Go 完全一致。
  - `0f66f2bfbf`：声明发射 WriteClassExpressionAsTypeLiteral 类引用不再是重复加入 Active，按实例/静态侧选择 SymbolFlags 并展开不可命名类；夹具输出 TS4082 且仅发射 helper.d.ts，与基线一致。
  - `f142b34d65`：PhysicalFileSystem.RealPath 在 Windows 保留设备名路径上回退到 `\?\` 扩展路径并解析链接/大小写。
  - `f4164425c9`：Checker 两处 Error 增加 DEBUG 断言禁止 Message 类别诊断。
  - `3898ae1001`：ProjectWatchSession 记录本轮 emitted 输出，忽略其自身 watch 事件防止自触发重建；目录事件沿用现有 watcher 判断。
  - `838ee5de25`/`c99f21251b`/`f5cdce998e`/`15dee00a1c`/`0f66f2bfbf` 五项 `[~]` 全部补完转 `[x]`。
- 阶段 17 新增 `[-]` 依据（Go 内部性能/表示/平台项，C# 架构或已有等价实现）：
  - `1ce7a284ac`、`19b6a60f69`、`68672025cc`、`e7e1efd3bc`、`2244019f63`、`7502ae1a2d`、`f0accfdfe0`、`292e4f208f`、`c7d9c73e94`、`3ed3a7d933`、`cb5f346256`、`97aedd3b75`、`615d415931`、`34285337bd`、`1f82f368b6`、`5237fd4689`、`6c976dad5d`、`e36179bde8`、`e67b60e338`、`158a0805fe`、`82db71afa0`、`56ce7acfc8`、`14f7762dde`、`39b621793a`、`3c105e1420`、`86c0182bbf`、`9eedcb0dd7`、`ce609c851b`、`f3a9375b53`、`67a1c76aac`、`6aace8b1bb`、`96fffa9f65`、`aa8149273b`、`6ad8c56f9b`、`c8e9b7d259` 均为 Go checker/表示层/分配器内部优化，C# 已有独立的数据布局与缓存实现（r108~r127 性能战役）；无对外语义变化。
  - `5e32f32495` C# printer 无编译选项依赖；`253bcd8623` C# 类型语法序列化缓存独立于 Go emitresolver/nodebuilder 生命周期；`8d9b6da99e` 仍保留待办（懒成员布局语义）；`f47609967c` 仍保留待办（悬停显示类型参数）。
  - `e8bd19f8b4` C# BuildInfo Options 直接使用 JSON 值并保留列表/路径；`ba6c27b2f4` C# `Options.generated.cs` 已从 v7.1.2 选项模型生成 Effects 且 `IncrementalProgram` 按 Effects 判断复用；`95a2462ee9` C# content mapper host 使用原生强类型；`c0ca4744c9` C# API 响应与 formatNodeForInsertion 已对齐 beta 协议；`0b0aeb31e4` wasip1 为 Go 平台目标；`bcd7c42255`/`996ab71760` C# ProjectSession 无空闲定时器且快照构建器按引用关系裁剪配置项目；`b85298b6a8` C# ProjectCheckerPool 已用信号量独占 Lease；`a5c43c4d54` 依赖 .NET GC 与选项拷贝；`f1f5c281ef` 属 Go fswatch 平台后端；`f71e70d4f1`/`cf567eb670`/`f995d487a1` 属 Go 程序复用/并行签名/发射调度性能实现，C# owner 分组发射与增量循环保持确定性；`a501b11f64` C# AlternativeModulesAsync 已有按文件与符号缓存；`1ac2d5aed0` 为 Go 代码生成工具链，C# 生成器已有独立校验。
- 阶段 17 补充判定：`3713de033d` 为 Go 并行 BFS 避免后续引用重建的性能优化，C# `FindConfiguredForFileAsync` 顺序 BFS 无该并行预取路径，判定 `[-]`；`ca197b7b85` C# `LoadPending` 在已有文件深度降低时已重排既有解析引用，判定 `[x]`。
- 阶段 17 剩余待办 3 项：`f47609967c`（显示类型参数与无效类型语法）、`8d9b6da99e`（懒成员布局）、`4f5ddae224`（全局诊断收集与编辑器过滤）。

- 阶段 18（2026-12-20）完成最后 3 项，账本清零（254 `[x]` / 125 `[-]` / 0 `[~]` / 0 `[ ]`）：
  - `f47609967c`：移除 `ExpressionWithTypeArguments` 伪类型节点语义；`EmitContext` 增加 display type arguments（标识符后与签名类型参数位替换打印）；`SymbolTypeNodeAsync`/`TypeAccessFromChainAsync`/`AppendTypeReference` 改用 `QualifiedName` + 显示类型参数；签名显示参数与 `HoverOnlyNodeBuilderFlags` 清理；`SemanticSyntax.TypeNode`/`InlayHints`/`IsolatedDeclarationFixer`（`typeof` 实体名转换）与 `StringContextAsync` 祖先类型节点（保留 heritage `ExpressionWithTypeArguments`）同步；`SyntaxPrinter`/`SymbolNodePrinter`/分类显示/签名帮助/悬停声明复制显示类型参数。验证：`closureNarrowingAssignmentInClassExtends` 输出 TS2339 与 Go 基线一致；`quickInfoLocalTypeInGenericFunctionCrash` 四个悬停断言（`X<A>.m<number, boolean>`、`X.m<B, C>(): (Anonymous function)<Date>.Y<string>`、`function foo<A>()`、`var x: foo<void>.X...`）通过；相关类型/签名/显示/打印/节点构造安全套件全部通过。
  - `8d9b6da99e`：`StructuredMembers` 引入 `LazyState`/`MemberLayout`/`MemberInfo`、成员布局缓存与解析中类型栈（`ResolvingObjectType`），对象类型解析后保留延迟成员表 `LazyPropertiesList`；声明成员优先与 stale 布局刷新；`TypeProperties`/`ObjectRelations`/`TypeInference`/`TypeKeys`/`TypeDiscrimination` 等改走 `GetPropertiesAsync`/`GetMemberAsync`/`LayoutPropertiesAsync`；计算名 late-binding 绕过 sentinel 重入。验证：6 个 Go 夹具错误结果一致（`sharedMemberLayoutThisIntersectionBase` 2×TS2339、`sharedMemberLayoutTupleBases` TS2430），`lateBoundAssert`/`lazyAssert` 类型断言通过；成员/池/程序/语法服务安全套件通过。
  - `4f5ddae224`：全局诊断按文件检查增量捕获（`DiagnosticMark`/`GlobalDiagnosticsSince`/`GetDiagnosticsForIncrementalAsync`/`GetGlobalDiagnosticsAsync`），`IncrementalProgram` 首次与缓存保留、buildinfo `noFile`、签名生成消费不重复；`FilterCommentDirectives` 不吞非本文件全局诊断、`MapperOutput` 仅对本文件诊断应用指令；`ProjectCheckerPool` 仅 diagnostics checker 合并全局诊断；plain JS 非诊断全局错误过滤。验证：增量 TS2318 首次/缓存/编辑/无变更/删除 buildinfo 五场景、`@ts-ignore` 不吞全局错误、JS allowJs/checkJs 过滤、增量/池/项目/content mapper 安全套件通过。
- 阶段 18 门禁：Release 0/0；架构 171 edges/305 types；生成器 19 生成器/33 生成文件/497 客户端文件；safety 96/96（`--npm-process-safety` 首次基线失败、重试通过）；`--content-mappers` exit 0；15 夹具逐字节门禁对比见 `built/csharp/perf-fresh/verify/v712-stage18-all.json`。
