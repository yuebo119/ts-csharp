# C# TypeScript backend

This directory implements the C# backend in [the rewrite plan](../docs/csharp-rewrite-plan.md). It contains the compiler library, a development command-line executable, and compatibility harnesses. The repository build now selects this backend by default. Go is retained only as an explicit pinned oracle; product builds and packages do not invoke it. See [phase 9](../docs/csharp-phase-9-progress.md) and [the oracle archive](oracle/README.md).

Phases 2 and 3 are implemented and validated on Windows x64. The [phase-2 report](../docs/csharp-phase-2-results.md) covers syntax and foundation hosts; the [phase-3 report](../docs/csharp-phase-3-results.md) covers resolution, program graphs and reuse, project references, content mappers, binding, NativeAOT gates, and the strict-difference audit.

Phase 4 is complete. The [checker completion report](../docs/csharp-phase-4-progress.md) records full semantic corpus parity, checker/query/emit-resolver coverage, provisional workload measurements, and warning-free NativeAOT publishing. The full semantic and API matrices use Release CoreCLR; historical NativeAOT artifacts also execute safety, host, resolution, mapper, and workload checks.

Phase 5 is complete on Windows x64. It implements JavaScript and declaration emission, source maps, transforms and helpers, declaration signatures, output callbacks and single-file transpilation. The [emit and transpilation report](../docs/csharp-phase-5-progress.md) records differential comparisons, independent JavaScript execution probes, reviewed reference corrections and regression controls. Use `CompilerProgram.EmitAsync` for a program, or `Transpiler.TranspileModuleAsync` and `Transpiler.TranspileDeclarationAsync` for one source file. Performance tuning resumed in phase 8.

Phase 6 is implemented and validated on Windows x64. It adds persistent build-info interoperability, incremental diagnostics and emit, project builds and cleanup, watch sessions, and native filesystem watches. Phase 6 introduced `tsgo-cs`, from `src/TypeScript.CommandLine`; the default product build now names it `tsc`. The [build and watch report](../docs/csharp-phase-6-progress.md) records the transition comparisons, Windows watch tests, reference corrections, and remaining platform and profiling gates.

Phase 7 is implemented and validated on Windows x64. It adds project snapshots and checker leases, language services, the `--lsp` server, and synchronous MessagePack and asynchronous JSON-RPC `--api` transports. The [project, language-server and API report](../docs/csharp-phase-7-progress.md) records original-client comparisons, editor/session replays, content mapping, cancellation, ownership, telemetry and profiling contracts. The final semantic corpus passes all 13,446 active configurations in both concurrency modes; both NativeAOT publishes have zero warnings/errors and were not executed. At that milestone, cross-platform distribution, release integration and performance tuning remained later work.

The [Server GC and Satori comparison](../docs/csharp-phase-4-gc-performance.md) measures self-contained Release builds against Go using the current SDK and invariant globalization.

Phase 8 is implemented and validated within the agreed Windows x64 scope. It adds the optional `@typescript/csharp-preview` distribution, its byte-coordinate JavaScript clients, CLI statistics and trace/profile consumers, and the existing VS Code extension's SDK selection route. The [phase-8 report](../docs/csharp-phase-8-progress.md) records package installation, integration, 55 benchmark groups and the two-hour retention run. Release CoreCLR benchmarks have resumed; NativeAOT remains publish-only. Current CoreCLR startup and several service workloads are substantially slower than Go. At phase 8, signing, native execution/performance, a distributable CPU baseline and other platforms remained release gates. Phase 9 now enables the retained platforms by static review and defaults to each target's portable CPU baseline.

Run `npx hereby csharp:build` for the Release solution, `npx hereby csharp:test-package` to create and exercise an isolated managed validation package, or `npx hereby csharp:package` to publish NativeAOT npm tarballs and a standalone ZIP without executing the native artifact. These commands write under `built/csharp`; they do not publish to npm. The default packages are `typescript` and its OS/architecture/libc-specific optional packages, with the `tsc` launcher. The active matrix is `distribution/platforms.mjs`; C# is the default for every retained target. See the phase-9 report for current build and package validation; phase 8 records the earlier opt-in distribution.

The earlier [performance pass with tiered compilation](../docs/csharp-phase-4-tiered-performance.md) profiles construction and checking, removes repeated allocations, and compares those builds with Go and their saved baseline. Benchmark runs enable tiered compilation and retain runtime-default dynamic PGO.

Compiler text uses `Utf8String`, backed by `ReadOnlyMemory<byte>`, throughout scanning, the AST, binding, checking, hosts, and diagnostics. Slices and source ranges count bytes. Unescaped tokens borrow source memory; decoded escapes and generated text own UTF-8/WTF-8 buffers. The [UTF-8 migration report](../docs/csharp-utf8-migration.md) records its validation and performance, superseding the UTF-16 representation measured in the earlier [source-backed text report](../docs/csharp-phase-4-span-text.md).

Use an installed .NET 11 SDK; the SDK version is not pinned. The current validation uses `11.0.100-rtm.26473.115`, with C# 15, `OptimizationPreference=Speed`, NativeAOT/trimming analysis, warning errors, and ordinary NuGet package versions. `NuGet.Config` adds the public `dotnet11` feed for matching nightly packs. The final target is .NET 11 GA; upgrades require refreshing and revalidating the evidence. Node 24 is required for client generation and tests. Go 1.27.1 is needed only for explicit oracle investigations. The generated v7.1.2 JavaScript client uses UTF-16 API coordinates and protocol 10; compiler internals remain UTF-8.

Normal Release builds use CoreCLR settings. NativeAOT publishing is explicit: add `-p:PublishAot=true` to `dotnet publish`. NuGet lockfiles are removed. Package references use ordinary version attributes, and SDK-owned build tools follow whichever SDK you select. Product publishing restores the target graph once and publishes without restoring again. The compiler library remains managed IL for the publishing executable to compile. See [the current performance results](../docs/csharp-phase-8-progress.md#performance-and-remaining-release-gates).

Tools accept `--dotnet` where supported and otherwise use `DOTNET_ROOT` or `dotnet` from `PATH`. `InvariantGlobalization` removes the native globalization dependency. `--locale` validation uses registered language subtags generated from the frozen registry in `csharp/data/` by `generate-locales.mjs`; localized diagnostic resources remain available. Source text owns its original bytes, including malformed sequences. WTF-8 preserves JavaScript lone surrogates, and BCL span, SIMD, numeric-formatting, and rune APIs handle byte operations. Conversion to `System.String` is explicit at .NET boundaries such as Windows paths and process arguments; there is no UTF-16 compiler facade or position map.

Content mappers must negotiate `utf-8` positions. JSON strings and property names preserve lone-surrogate escapes. `JsonStrings` uses three .NET 11 `UnsafeAccessor` bindings for raw `JsonElement` bytes and writing escaped property names; SDK upgrades must revalidate these bindings in both CoreCLR and NativeAOT.

Diagnostic identifiers use the generated `DiagnosticCode` enum throughout the C# compiler, including `Diagnostic.Code`, message lookup, checker callbacks and diagnostic collections. For example, compare against `DiagnosticCode.CannotFindName0` instead of `2304`. Enum members and messages are generated together from the pinned diagnostic catalog by `generate-foundations.mjs`; `generate-checker.mjs` generates the JavaScript diagnostic policy from those names. Both generators support `--check`.

JSON and other external representations retain the original integer codes. Content-mapper identifiers are converted explicitly at the boundary and may contain values outside the TypeScript catalog. `DiagnosticCode.None` and `DiagnosticCode.Custom` preserve the existing zero and negative-one sentinels.

From the repository root (PowerShell example):

```powershell
$go = 'D:\go1.27.1-20260904.9.windows-amd64\go\bin\go.exe'
$env:DOTNET_ROOT = 'D:\dotnet-sdk-11.0.100-rtm.26473.115-win-x64'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
npx hereby csharp:build
node csharp/tools/verify-generators.mjs
npx hereby csharp:test-package
node csharp/tools/vscode-integration.mjs
npx hereby csharp:package
node csharp/tools/verify-package.mjs
```

NativeAOT's default x64 baseline does not enable AVX; host-native measurement builds pass `/p:IlcInstructionSet=native` and record `OptimizationPreference=Speed`. Retained CPU compatibility remains a release-packaging gate. Shared source uses portable SIMD-backed BCL count/search/UTF-8/hash operations; it has no x86-specific intrinsic dependency.

Do not run builds, repository suites or profiling alongside measurement. Refresh checked-in evidence and the phase report after reviewing new results.

To check C# formatting:

```powershell
Push-Location csharp
& $dotnet format TypeScript.slnx --verify-no-changes --no-restore
Pop-Location
```

See [contracts](compatibility/contracts.md) and the historical [phase-1 report](../docs/csharp-phase-0-1-results.md) for scope. The full compiler uses typed classes and UTF-8/WTF-8 text throughout. The older representation experiments are not measurements of the current compiler.
