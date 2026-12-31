# BlueStar in Blood

Blood port of BlueStar, built slice by slice next to the .NET code. This
package currently holds the domain core, the CLI shell, JSON
storage (readers plus the byte-preserving `instance.json` completion
writer), the SQLite catalog (reader, local CLI commands and
the snapshot generator) and the download subsystem (queue, manifest
providers, HTTP transport, history, the direct-archive runner behind
`downloads start`, and the bounded Rust depot sidecar supervisor);
the GUI heads and services land in later slices. Anything not ported yet fails loudly (`not_ported`) instead of
pretending to work.

## Toolchain

Blood **0.0.28**, pinned in `package.blood` (`toolchain: "0.0.28"`).
Blood is pre-alpha and breaks syntax between releases, so do not build
this package with a different version and expect it to pass.

With the pinned toolchain installed:

```sh
cd blood
blood check
blood test
blood lint
blood build bluestar.main -o ./bluestar
./bluestar help
./bluestar version --json
./bluestar doctor
```

In the migration workspace the toolchain is not on `PATH`; use the pinned
binary with its cache and home redirected:

```sh
export TMPDIR=~/workspace/work/bluestar-blood/tmp
export BLOOD_TOOLCHAIN=local
export BLOOD_CACHE_DIR=~/workspace/work/bluestar-blood/cache
export BLOOD_HOME=~/workspace/work/bluestar-blood/toolchain
B=~/workspace/work/bluestar-blood/toolchain/bin/blood
$B check && $B test && $B lint
$B build bluestar.main -o /tmp/bluestar-blood-linux-x64
```

`blood-lint.json` disables only `unwired_export`: the domain modules are
library surface for heads that do not exist yet, so most exports are
reached by tests before production code. Remove the allow entry when the
GUI and service wiring land; every other lint rule stays on.

## Targets

Linux x64, Linux arm64 and Windows x64. Domain and CLI code carry no OS
or architecture assumptions; `src/platform.blood` is the only module that
knows the target. Cross-compiling emits IR for all three targets:

```sh
blood build bluestar.main --target linux-arm64 --emit ir -o /tmp/ir-linux-arm64
blood build bluestar.main --target windows-x64 --emit ir -o /tmp/ir-windows-x64
```

Linking those targets needs what any Blood cross build needs: a glibc
arm64 sysroot for Linux arm64 (via `BLOOD_CC`), and MSVC Build Tools plus
the Windows SDK for Windows x64. Without them codegen succeeds and the
link step fails; that is a host setup issue, not a code issue.

## Layout

One package, `bluestar`, sources under `src/`. Namespaces are declared in
each file; the directory tree mirrors them.

| File | Namespace | Contents |
|---|---|---|
| `src/main.blood` | `bluestar` | Entry point: environment facts in, CLI outcome out |
| `src/cli.blood` | `bluestar.cli` | Pure CLI dispatch, JSON envelope, exit codes |
| `src/platform.blood` | `bluestar.platform` | Target OS/arch, app-data paths |
| `src/core/instances.blood` | `bluestar.core.instances` | Instance status, job phases, install state machine, versioned store with subscribers |
| `src/core/blu.blood` | `bluestar.core.blu` | BLU states, membership gate, activation-code rules |
| `src/core/dlc.blood` | `bluestar.core.dlc` | Import DLCs naming, EN/ES disclaimer texts, disclaimer gate |
| `src/core/bigpicture.blood` | `bluestar.core.bigpicture` | Layouts, focus zones, gamepad/keyboard navigation, grid focus |
| `src/core/depotdownloader.blood` | `bluestar.core.depotdownloader` | Manifest size calculation, depot totals, argument construction as data |
| `src/services/mods.blood` | `bluestar.services.mods` | Mods service gate (BLU required, enforced in the service layer) |
| `src/storage/common.blood` | `bluestar.storage` | Storage error type, typed JSON field extraction, Guid/TimeSpan/DateTimeOffset wire formats |
| `src/storage/instances.blood` | `bluestar.storage` | `instance.json` reader and instances-directory listing |
| `src/storage/settings.blood` | `bluestar.storage` | `settings.json` reader with .NET defaults; secrets reduced to configured flags |
| `src/storage/mods.blood` | `bluestar.storage` | `mods.json` ledger reader (storage only; mods commands stay gated and unported) |
| `src/storage/fixtures.blood` | `bluestar.storage.fixtures` | Storage fixtures generated with the current .NET code, embedded for tests |
| `src/catalog/normalize.blood` | `bluestar.catalog` | Name normalizer/compact key, AppID parsing, taxonomy, release-date parsing |
| `src/catalog/catalog.blood` | `bluestar.catalog` | Read-only catalog.db reader (metadata, by-id, search candidates, faceted query) over `bsqlite` |
| `src/catalog/builder.blood` | `bluestar.catalog` | Price/date parsing, tag CSV, header-URL rules, sha256/manifest, zstd, community-stats deltas |
| `src/catalog/generator.blood` | `bluestar.catalog` | Schema create/migrate, upserts, metadata, snapshot packaging, community-stats JSON |
| `src/catalog_builder.blood` | `bluestar.catalog_builder` | CatalogBuilder tool entry point (same flags/assets as the .NET builder) |
| `src/downloads/queue.blood` | `bluestar.downloads.queue` | Download queue state machine: job states/phases, concurrency-1 gate, progress/speed/ETA, schedule window, bandwidth limiter, history |
| `src/downloads/manifests.blood` | `bluestar.downloads.manifests` | Manifest providers (local cache/ManifestHub/DepotBox/Hubcap): request builders, tolerant JSON/Lua parsers, manifest validation, registry circuit breaker |
| `src/downloads/transport.blood` | `bluestar.downloads.transport` | Real HTTP transport over `pkg/http`: buffered provider requests, streamed atomic file download with progress samples |
| `src/downloads/history.blood` | `bluestar.downloads.history` | `download_history.json` DTO reader/writer (PascalCase, numeric status, cap 100, atomic save) |
| `src/downloads/ingest_http.blood` | `bluestar.downloads.ingest_http` | HTTP-pure catalog ingest: GetAppList/GetItems/appdetails/community-stats/GitHub-release builders and parsers |
| `src/downloads/runner.blood` | `bluestar.downloads.runner` | Direct-archive and depot download runners: probe/Range resume, size+SHA-256 validation, Zip-Slip-safe extraction, queue/store/history settlement |
| `src/downloads/depot_sidecar.blood` | `bluestar.downloads.depot_sidecar` | Bounded Rust depot-engine sidecar: spawn with secret-free argv (0600 keys file), JSON-lines progress, stdin cancel, hard timeout, group kill, structured errors |
| `src/downloads/depot_ffi.blood` | `bluestar.downloads.depot_ffi` | In-process Rust depot engine over FFI (`ddm_download_json`): request JSON (CM or fixture form), callback progress normalized to the sidecar events, cancel-token cancellation, structured errors by return code |

Tests are inline `test` blocks in each file; `blood test` runs all of
them.

## Ported

- Instance lifecycle: `InstanceStatus` with persisted codes, job phases
  (Preparing/Manifests/Downloading/Validating/Installing), and an install
  state machine over a versioned store. Completion moves the record to
  Ready and notifies subscribers in the same step; stale snapshots cannot
  overwrite newer state; a cancelled new install is NotInstalled and a
  failed one is Error, never Ready without depots.
- BLU: membership states (None/Active/Expired/WrongDevice/Invalid/
  ClockWrong), the `blu_required` gate enforced in the mods service layer,
  and activation-code validation (stdin or `BLUESTAR_BLU_CODE`, never an
  argument).
- Import DLCs / Importar DLCs naming with the exact EN/ES disclaimer
  texts and the first-time ownership gate.
- BigPicture layouts (horizon/steam/inline/spotlight/dock) with their
  capability flags, focus zones, input mapping for gamepad and keyboard,
  and grid focus movement with wrap/clamp.
- Manifest size calculation (installed vs download bytes, file/chunk
  counts), depot totals, size formatting, and `--depotdownloader`
  argument construction as data.
- CLI shell: `help`, `version` and `doctor` with the documented `--json`
  envelope and exit codes (0/1/2/3). All 52 grouped commands are
  recognized, aliases included.
- Storage reading: `instance.json`, `settings.json` and `mods.json` in
  the current .NET wire format (camelCase, numeric enums, Guid/TimeSpan/
  DateTimeOffset strings, unknown fields ignored, absent fields at the
  .NET model defaults). Depot keys and API keys are never kept, only
  whether they are configured. Corrupt instance files are skipped with
  a warning, corrupt settings read as defaults, and a corrupt mod
  ledger reads as empty — the same recovery the .NET services apply,
  minus their file rewrites: this layer never writes.
- CLI reading commands over that storage: `instances list` (with
  `--search`/`--status`), `instances show`, `depots list`, `dlc list`
  and `settings show` (secrets redacted), plus real instance counts in
  `doctor`. App data resolves like the .NET heads
  (`%APPDATA%\BlueStar`, `$XDG_CONFIG_HOME/BlueStar` or
  `~/.config/BlueStar`); `BLUESTAR_DATA_DIR` overrides it, a Blood-only
  convenience with the default unchanged.

- Catalog: the production `catalog.db` (42-column `apps`, FTS5
  external-content `unicode61 remove_diacritics 2`, triggers,
  `user_version` 3) read read-only through the `bsqlite` dependency:
  metadata, get-by-id, the three-stage search (AppID, exact
  normalized/compact/raw, FTS, LIKE prefix) and the faceted query with
  its filters and sorts. Two engine substitutions, both verified
  against the .NET repository on a generated fixture: FTS `rank`
  becomes `bm25(apps_fts)` (bsqlite rejects `rank`), and the
  `bs_released` UDF becomes an equivalent Blood-side filter. CLI:
  `catalog search` (same contract/shape as the .NET command, answered
  locally), plus local-only `catalog show` and `catalog explore`;
  `doctor` reports catalog count and snapshot version.
- Catalog generator: `blood build bluestar.catalog_builder.main`
  produces the same release assets as the .NET CatalogBuilder
  (`catalog.sqlite`, `catalog.sqlite.zst`, `catalog-manifest.json`,
  `community-stats.json`) with the same flags. Verified on a fixture
  seed: `--from-existing --no-enrich` output is logically identical
  to the .NET builder's (schema, rows, tags, metadata, manifest
  fields), passes `quick_check`, is readable by the .NET repository,
  and the zstd frames decompress cross-implementation both ways
  (Blood has no compression level, so the `.zst` is slightly larger
  than the .NET level-19 one). Updated workflow copies live in
  `docs/ci/catalog-sync.yml` and `docs/ci/community-stats-sync.yml`.

- Downloads: `downloads start` runs direct-archive instances
  (`sourceKind` DirectArchive) end to end — HEAD/Range probe,
  single-stream download with `.part` resume (pause/cancel through
  the runner callback, retry after failure), size and SHA-256
  validation, Zip-Slip-safe extraction or plain-file install,
  progress/speed/ETA through the queue machine, terminal history
  persisted, the instance store landing on Ready in the same step,
  and that Ready completion persisted back to `instance.json`
  (byte-preserving patch, atomic tmp+rename; the CLI reports
  `instancePersisted`). TLS is `tls.awslc` (AWS-LC via FFI, verified
  fail-closed on linux-x64), never the unaudited pure-Blood backend.
  The CLI runs it synchronously in-process (`--wait` only
  changes the reported shape; `--progress` prints the .NET progress
  lines to stderr). Steam depot instances run through the bounded
  Rust sidecar (`depot_sidecar`) when `BLUESTAR_DEPOT_ENGINE` is
  configured or the `DepotDownloaderMod[.exe]` sidecar staged
  beside the executable exists (the env var wins): public depots resolve over the engine's anonymous
  Steam CM session (PICS, depot key, manifest request code, CDN
  discovery), while `BLUESTAR_DEPOT_MANIFEST_FILE`, `DDM_CDN_BASE`
  and `DDM_DEPOT_KEY` (into a 0600 keys file, never argv) remain
  optional overrides for fixture/LanCache runs. Engine progress
  feeds the same queue, cancel goes over stdin with a group kill
  after the grace, a hard timeout is configurable, and completion
  persists Ready the same way. Without an engine program depot
  instances still answer `not_ported`; account auth (login/QR) and
  Workshop are not ported yet. Not yet: the .NET 4-connection
  segmented path for large archives.
  `BLUESTAR_DEPOT_FFI=1` opts into the same engine in-process
  (`depot_ffi`, `libdepotdownloader_mod` linked from the
  gitignored `blood/native/`; the packaging step builds it per
  target from DepotDownloaderMod `rust/` before `blood build` /
  `blood test`, so a clean tree without it does not link). No
  child process and no spawn; the request — including
  `BLUESTAR_DEPOT_BRANCH_PASSWORD` and the depot key — travels as
  JSON in this process's memory only, and
  `BLUESTAR_DEPOT_BRANCH` / `BLUESTAR_DEPOT_MANIFEST_ID` refine
  CM resolution. The trade is isolation: cancel and timeout are
  cooperative through the engine's cancel token, with no kill
  behind them if the engine wedges, and a native crash takes the
  host down. That is why the sidecar stays the default.

## Not ported yet

- The online `catalog suggest/metadata/dlc/events/tags` commands
  (the .NET `catalog` group talks to Steam, not SQLite; the local
  commands above are reconciled with it in the HTTP slice) and every
  other grouped CLI command (instance mutations,
  `emulator`, `refix`, `dlc status/install/uninstall`,
  `mods`, `workshop`, `blu`, `shortcuts`, `settings set`, `updates`,
  `engine`, `prerequisites`) answers `not_ported` with exit code 1. The
  interactive REPL and the hosted `--depotdownloader` engine do the
  same.
- `doctor` reports version, OS, architecture, app-data path and real
  instance counts; Steam detection and BLU state are `null` with a
  `ported` map until those services land.
- Catalog ingestion/enrichment that needs the network: Steam
  GetAppList (API key), Store Browse metadata, PICS/SteamKit2 specs
  and community-stats fetching. The generator declares those modes
  and exits 1 instead of publishing an incomplete snapshot, so the
  `docs/ci/` workflows must not replace the live ones until the
  HTTP/Steam slice lands.
- No general JSON storage writing yet (download history and the
  `instance.json` completion patch excepted; `settings set` and
  instance mutations still need their writers), Steam
  protocol, GUI, gamepad reading or process execution anywhere in
  this package yet. Further storage writers need the same proven
  byte-compatible round-trip the `instance.json` completion patch has.
- `package.lock` pins 8 dependencies (including `tls.awslc` with
  `allow_ffi`); the first build per target downloads the AWS-LC
  prebuilt and verifies its pinned SHA-256, so CI should cache the
  package cache or pre-fetch before building offline.
