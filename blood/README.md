# BlueStar in Blood

Blood port of BlueStar, built slice by slice next to the .NET code. This
package currently holds the domain core, the CLI shell and read-only
JSON storage; the GUI heads, download engine and services land in later
slices. Anything not ported yet fails loudly (`not_ported`) instead of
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

## Not ported yet

- Every other grouped CLI command (instance mutations, `downloads`,
  `catalog`, `emulator`, `refix`, `dlc status/install/uninstall`,
  `mods`, `workshop`, `blu`, `shortcuts`, `settings set`, `updates`,
  `engine`, `prerequisites`) answers `not_ported` with exit code 1. The
  interactive REPL and the hosted `--depotdownloader` engine do the
  same.
- `doctor` reports version, OS, architecture, app-data path and real
  instance counts; Steam detection and BLU state are `null` with a
  `ported` map until those services land.
- No storage writing, networking, Steam protocol, GUI, gamepad reading
  or process execution anywhere in this package yet. A storage writer
  needs proven byte-compatible round-trips first.
