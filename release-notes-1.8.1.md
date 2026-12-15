## What's New in BlueStar v1.8.1

### Agent-Native CLI (`BlueStar cli`)
- **Full Command-Line Interface & REPL**: Control library management, Steam catalog exploration, downloads, ReFix/emulator deployment, Import DLCs, shortcuts, prerequisites, BLU membership, and settings directly from the terminal with `BlueStar cli ...` (or interactive REPL via `BlueStar cli`).
- **Machine-Parseable `--json` Output**: Structured JSON envelopes on stdout with isolated engine logs (`DepotDownloaderMod` output never pollutes stdout), progress reporting on stderr via `--progress`, explicit `--yes` / `--dry-run` safety guards, and complete documentation in `docs/CLI.md`.

### Download Manager & Multi-Drive Storage Forecast
- **Exact Manifest Sizes & Phase Sync**: Calculates exact installed/download sizes directly from `.manifest` files before downloading, acquires missing manifests automatically, and synchronizes download/verification/installation phases across Home, Downloads, Instance Detail, and CLI.
- **Multi-Drive Visual Storage Forecast**: Displays every active and fixed drive with a 4-segment stacked usage bar and legend showing **Available**, **Remaining** (after active queue), **Occupied by BlueStar**, and **Reserved** for queued downloads.
- **Downloads UI & Localization Fixes**: Fixed rounded corner clipping on the active download hero banner, localized all download/install phase labels across English and Spanish, and wired the Download Limits button to open Settings directly with **Downloads & Staging Cleanup** expanded.

### Non-Steam Shortcut Playtime Tracking
- **Steam Shortcut Routing & Launcher Handoffs**: Non-Steam Steam shortcuts now route through `BlueStar --launch <id> --via-steam-shortcut` while preserving existing shortcut AppIDs, accumulated playtime, grid artwork, and surviving multi-process/launcher handoffs.

### ReFix v2.7.3 & Import DLCs Morph Redesign
- **Genuine ReFix v2.7.3 Suite**: Bundled the authentic ReFix v2.7.3 binaries (fixing Unreal Engine 5 `RPC_E_CHANGED_MODE` startup exits caused by an older v2.6.5 DLL), removed shortcut script deployment and UAC elevation prompts, and added SHA-256 binary integrity verification against `refix_version.json`.
- **Morph-Style Import DLCs Tab & Ownership Disclaimer**: Redesigned the DLCs tab into a clean two-column Morph layout with a mandatory first-time legal ownership disclaimer gate (stating that users may only declare DLCs they legally own and BlueStar does not promote piracy).
- **Installer Defaults**: DLCs and Import DLCs methods are now deselected by default in the Installer modal, with an inline first-time disclaimer confirmation when enabled.

### Settings, Explore & Data Hygiene
- **Native Hardware Requirements Comparison**: Promoted Hardware Requirements Comparison out of Experimental Features so it is always enabled natively in Explore.
- **Clean Data Reset Options**: Added two confirmation-gated tools under **Application Cache & Storage**: **Delete All User Data** and **Wipe All BlueStar Data (Clean Reset)** to resolve stale depotkeys, deprecated configs, or corrupted caches from older versions without deleting installed game folders.
