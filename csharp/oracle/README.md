# Archived Go oracle

The reference backend is pinned to `715a8bf8d11b6ffac48be74167ea8caefa09e7a7` (v7.1.2) and Go 1.27.5. It is retained for explicit compatibility investigations. Product builds, tests, packages and CI do not run it or fall back to it.

`build/` preserves the former Go build and workflow definitions as historical reference. `validate.mjs` extracts the pinned Git revision from `TS_REFERENCE_ROOT` (default: this repository root; for the v7.1.2 alignment point it at the upstream checkout such as `C:\dev\GitHub\TypeScript`) into a fresh directory under `built/csharp/archived-oracle/`, records its archive hash, and runs its Go tests with automatic toolchain downloads disabled:

```powershell
$env:TS_REFERENCE_ROOT = 'C:\dev\GitHub\TypeScript'
node csharp/oracle/validate.mjs --go go
node csharp/oracle/refresh-data.mjs --go go --check
```

The second command verifies `csharp/data/` against the pinned Unicode, normalization, regexp, locale and enum implementations. Omitting `--check` explicitly refreshes those snapshots. Review snapshot changes, update `csharp/data/manifest.json`, regenerate the product tables, and rerun compatibility comparisons together when changing the pin. The extraction requires the pinned Git object to exist in `TS_REFERENCE_ROOT`.

The `tsc/` and `tools/` trees still contain reference implementation text, shared schemas, standard libraries, fixtures, licenses and historical baselines. Node generators read the shared data without a Go compiler. This preserves provenance and existing test inputs while keeping the Go toolchain outside the product dependency graph.
