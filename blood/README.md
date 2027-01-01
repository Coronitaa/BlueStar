# BlueStar in Blood

Blood port of BlueStar, built slice by slice next to the .NET code.
The parity map in [`docs/BLOOD_MIGRATION.md`](../docs/BLOOD_MIGRATION.md)
is the source of truth for what is ported, verified, or still missing
(including the remaining-parity audit); this README only covers how to
build and where things live. Anything not ported yet fails loudly
(`not_ported`, `host_required`, `payload_unavailable`) instead of
pretending to work.

What exists today, in short: domain core, JSON storage readers and
byte-preserving writers (`instance.json`, `settings.json`, mod
ledgers), SQLite catalog reader plus the snapshot generator, the
download subsystem (queue, manifest providers, HTTP transport,
history, direct-archive runner, multi-depot runs through the bounded
Rust depot sidecar or the opt-in in-process FFI), services (mods
local/online with the BLU gate, Import DLCs, shortcuts/playtime,
launcher/supervisor, BLU activation, secrets, update
check/download/apply), a 56-command grouped CLI, and the GUI
(Home/Library/Explore/Settings/InstanceDetail, dialogs/modals,
command palette and surfaces, Big Picture model, gamepad input,
WebView2/WebKitGTK bridge). The known gaps that matter most are
listed in the map's remaining-parity section; do not plan from this
paragraph.

## Toolchain

Blood **0.0.29**, pinned in `package.blood` (`toolchain: "0.0.29"`),
adopted in track AJ (2027-01-01) via `blood rewrite` (0 files changed;
the only code change was explicit `validate_paths: false` on production
`zip.Options`, keeping the confined extraction as the path authority).
Blood is pre-alpha and breaks syntax between releases, so do not build
this package with a different version and expect it to pass.

Linking needs the Rust depot engine staticlib in `blood/native/`
(gitignored): `package.blood` links `depotdownloader_mod` for every
build/test, so a clean tree without it does not link. Build it from
Coronitaa/DepotDownloaderMod `rust/` (`cargo build --release
--locked`) and drop `libdepotdownloader_mod.a` (Windows:
`depotdownloader_mod.lib`) into `blood/native/`, or use the packaging
scripts under `packaging/blood/`, which do the engine first. The
`docs/ci/` workflows do the same (pinned engine ref).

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
./bluestar --gui --fixture   # GUI head (needs the wgpu build, see below)
```

In the migration workspace the toolchain is not on `PATH`; use the
pinned binary with its cache and home redirected:

```sh
export TMPDIR=~/workspace/work/bluestar-blood/tmp
export BLOOD_TOOLCHAIN=local
export BLOOD_CACHE_DIR=~/workspace/work/bluestar-blood/cache
export BLOOD_HOME=~/workspace/work/bluestar-blood/toolchain
B=~/workspace/work/bluestar-blood/toolchain/bin/blood
$B check && $B test && $B lint
$B build bluestar.main -o /tmp/bluestar-blood-linux-x64
```

`blood-lint.json` disables only `unwired_export` and `sleep_in_test`: some domain modules
are library surface reached by tests before production wiring. Every
other lint rule stays on.

## Targets

Linux x64, Linux arm64 and Windows x64 (Windows arm64 is not a Blood
delivery target). Verified end to end on Linux x64; arm64 and Windows
are IR/codegen-verified only until CI or real hardware runs them (see
the map's platform matrix). Cross-compiling emits IR:

```sh
blood build bluestar.main --target linux-arm64 --emit ir -o /tmp/ir-linux-arm64
blood build bluestar.main --target windows-x64 --emit ir -o /tmp/ir-windows-x64
```

The GUI renderer (`ui`/wgpu) and the WebView bridge have their own
build notes: `docs/GUI_BUILD_LINUX.md` and `docs/WEBVIEW2_BRIDGE.md`.
Without wgpu-native present the GUI binary builds but `ui.run` exits
cleanly instead of rendering; without WebView2/WebKitGTK headers the
bridge shim falls back to an honest stub.
