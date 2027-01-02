# BlueStar CLI

BlueStar ships a command line interface in the same executable as the GUI.
It exists so scripts and AI agents can do everything the GUI can do for
library management, without clicking through windows.

```
BlueStar                   open the GUI (same as --gui)
BlueStar cli <group> <command> [options] [--json]
BlueStar cli                 start the interactive REPL
BlueStar --cli ...           same as `cli`
```

On Windows, run it from a terminal. Whether the Blood binary attaches to
the parent console in CLI mode and behaves as a GUI-subsystem (`WinExe`)
binary is still pending verification on real Windows (see
`docs/WINDOWS_TEST_CHECKLIST.md`); until then, pipe stdout in PowerShell (for example
`BlueStar.exe cli doctor --json | Out-String` or `| ConvertFrom-Json`) so the
shell waits for the command to finish and captures `$LASTEXITCODE`. Internal
download engine output and logs are isolated from stdout, so `--json` remains
100% machine-parseable even during `downloads start --wait --progress --json`
(progress lines go to stderr).

## Output and exit codes

Every command accepts `--json`. With it, stdout carries one JSON document:

```json
{ "ok": true, "command": "instances list", "data": { "count": 2, "instances": [ ] } }
```

Errors go to stderr in the same shape:

```json
{ "ok": false, "command": "instances show", "error": { "code": "instance_not_found", "message": "...", "details": null } }
```

Exit codes: `0` success, `1` error, `2` usage error or confirmation
required, `3` not found or ambiguous reference.

Without `--json` the same commands print short human-readable text.

## Safety rules

- Mutating commands accept `--dry-run` and change nothing when it is set.
- Destructive commands (`instances delete`, `emulator uninstall`,
  `mods uninstall`, `dlc install`, `dlc uninstall`,
  `refix update-outdated`, `refix suite-uninstall`, `updates install`,
  `fixes uninstall`, `modpack delete`) require `--yes`. Without it they fail with
  `confirmation_required` and change nothing.
- Secrets are never accepted as arguments and never printed. The BLU code
  is read from stdin or the `BLUESTAR_BLU_CODE` environment variable.
  `settings show` reports whether an API key is configured, not its value,
  and `settings set` cannot change secrets.
- Mods commands require an active BLU membership, same as the GUI. Without
  one they fail with `blu_required`.

## Instance references

Where a command takes `<ref>`, it accepts the instance id, the exact name,
or a unique case-insensitive substring of the name. An ambiguous substring
fails with the list of candidates.

## Commands

### Meta

| Command | Description |
|---|---|
| `help` | Print the command list. |
| `version` | BlueStar version and CLI version. |
| `doctor` | OS, app data path, Steam detection, library counts, BLU state. |

### Instances

| Command | Description |
|---|---|
| `instances list [--search <text>] [--status <status>]` | List instances, optionally filtered. |
| `instances show <ref>` | Full instance details. |
| `instances launch <ref> [--profile <id>] [--wait] [--allow-multiple] [--dry-run]` | Launch a game. `--profile` activates that ReFix profile (save swap) after the launch plan validates and before spawn; an unknown profile fails before anything is touched. Without `--wait` the command returns at once and playtime is only tracked while a BlueStar process waits; use `--wait` for scripts. `--allow-multiple` is accepted but currently decorative: the
  already-running check is not wired yet, so it does not reliably start
  another copy of a running game. |
| `instances clone <ref> --name <new name> [--dry-run]` | Clone an instance entry. |
| `instances delete <ref> --yes [--delete-files] [--dry-run]` | Remove from the library. Files stay unless `--delete-files` is set; that refuses to delete the home directory or a filesystem root. |
| `instances import <folder> [--name <n>] [--app-id <id>] [--exe <path>] [--dry-run]` | Import an existing game folder. |
| `instances create --app-id <id> [--name <n>] [--install-dir <path>] [--dry-run]` | Create an instance for a Steam app and resolve its depots through the manifest providers (ManifestHub Lua, then DepotBox, then Hubcap), best-effort: offline it still creates with `depotsResolved:false`, and re-running create heals an existing entry that has no depots. If the app is already in the library, the existing instance is returned. |
| `instances update <ref> [--name <n>] [--launch-args <args>] [--exe <path>] [--dry-run]` | Change name, launch arguments, or executable. |
| `instances kill <ref>` | Stop a game this process launched. A game started by another BlueStar process cannot be killed from here. |

### Downloads and depots

| Command | Description |
|---|---|
| `downloads list` | Active and queued jobs, with phase, percentage, and bytes. |
| `downloads history` | Finished jobs. |
| `downloads start <ref> [--depots <id,id>] [--branch <name>] [--wait] [--progress] [--dry-run]` | Start a download. `--depots` downloads only the listed depots instead of all of them. `--branch` pins the branch for this job (default: `BLUESTAR_DEPOT_BRANCH`, then the instance branch, then `public`); both engines carry it, and a protected branch reads its password from `BLUESTAR_DEPOT_BRANCH_PASSWORD` (never an argument, never stored). `--progress` prints one line per second to stderr: `[Phase] pct% label downloaded/total`. `--wait` blocks until the job ends and fails if the job failed. Installed-manifest pins are acquired through the providers for the sidecar, and a pending GUI install plan runs its post-steps (emulator, Import DLCs, fixes, shortcuts, prerequisites) on completion, reported in `postSteps`. |
| `downloads pause\|resume\|retry\|cancel <ref> [--dry-run]` | Control a job. |
| `downloads clear-completed [--dry-run]` | Drop finished jobs from the list. |
| `downloads clear-history [--dry-run]` | Clear the persisted download history. |
| `depots list <ref>` | Depots of the instance: id, manifest id, installed size, download size, and whether the GUI preselects it (`preselected`). |

Download progress is reported per operation phase: `Preparing`,
`Manifests`, `Downloading`, `Validating`, `Installing` (plus
`Authenticating` when the engine logs in). The percentage
always belongs to the current phase, the same value the GUI bars show.
Sizes come from the depot manifests themselves, so the total does not
change mid-download. Pinned manifests (the installed-manifest map, or a single-depot
override) are fetched through the providers before the download
starts; latest/public downloads resolve over Steam CM in the engine.

Depot and Workshop downloads are anonymous by default. Configure a
Steam account with `steam login <username>` (or the `steam-account`
setting, or `BLUESTAR_STEAM_ACCOUNT`) and the engine logs in as that
account; BlueStar stores only the username, never a password. The
engine owns authentication: `steam login` delegates to its
`-login-only` mode, which verifies the session (saved refresh
token, or the password from `DDM_PASSWORD`/`DDM_PASSWORD_FILE`
plus `DDM_GUARD_CODE` when Steam asks; no tty prompt in sidecar
mode) and saves the refresh token before BlueStar persists the
account. `steam logout` delegates to `-logout`, deleting the
saved refresh token and guard data, and `steam status` combines
the local config with `-auth-status` (local session-store read,
no network). Without an engine program, or with an old engine
rejecting those modes, login/logout answer honest errors and
never claim authentication or token deletion. Authentication
failure is exit 5 in the engine with its own message here. QR
login is supported through the engine (`steam login --qr`, see
the command table below): the challenge streams live (begin/poll
in the engine, vía AV) and the account is learned from the
engine's confirmation; the same login is available from the GUI
Settings Steam account panel (vía AY). An old engine without QR
answers exit 4 honestly. Login captcha cannot be answered by
design of the protocol; it exits 5 suggesting QR instead of
retrying.

### Catalog

| Command | Description |
|---|---|
| `catalog search <query...> [--limit <n>]` | Search the local catalog (`catalog.db`, offline). `search <query...>` works as a shortcut. |
| `catalog show <appId>` | Full local catalog detail for an app. |
| `catalog explore [query...] [--sort <sort>] [--limit <n>] [--offset <n>] [--type games\|software\|all]` | Browse the local catalog with filters (`--tag`, `--min-rating`, `--max-price-cents`, `--discounted`, `--windows`/`--mac`/`--linux`, and more). |
| `catalog suggest <term...>` | Title suggestions for a partial term, from the local catalog. |
| `catalog metadata <appId>` | Store metadata for an app: live Steam appdetails enriched with the local catalog record (`source` says which answered). |
| `catalog dlc <appId>` | DLC list for an app, from Steam appdetails with local names. |
| `catalog events` | Current featured Steam store sections (specials, new releases, top sellers, coming soon). |
| `catalog tags [--group <text>]` | Tag catalog: local app counts joined with Steam's tag dictionary. `--group` filters tag names containing the text. |

### Emulator and ReFix

| Command | Description |
|---|---|
| `emulator options <ref>` | Ranked emulator options for the instance, with ids such as `refix_valve`, `refix_goldberg`, `refix_goldberg_offline`. Ranking uses community ratings: the local `emulator_ratings.json` merged with the cached weekly `community_stats.json` snapshot for the instance's app (score percentage, then positive and total votes, Mixed wins ties; `isRecommended` only at 10+ total votes). JSON also carries `positiveVotes`/`negativeVotes`, last-week counts, `ratingsPorted: true` and `ratingsAvailable` — `false` when neither ratings file exists yet, in which case every option honestly reports zero votes instead of an invented ranking. There is no CLI vote command; voting is the GUI's works/doesn't-work prompt. |
| `emulator deploy <ref> --option <id> [--dry-run]` | Install or switch the emulator. Switching replaces the previous deployment. |
| `emulator uninstall <ref> --yes [--dry-run]` | Remove the emulator and restore original files. |
| `refix show <ref>` | ReFix configuration of the instance, read from `ReFix.ini`. |
| `refix check-update` | Installed and latest ReFix version. |
| `refix releases` | Available ReFix releases. |
| `refix update-outdated --yes [--dry-run]` | Update every instance running an old ReFix. Without `--yes` it lists them and stops. |
| `refix profiles <ref>` | ReFix profiles for the instance: game/importable split, active profile, save entries and per-profile `sync.ini` metadata (`lastHash`, `lastSync`, `lastRemoteHash`, `lastRemoteTag`; Steam ids redacted). Root is the `ReFix` sibling of the BlueStar app-data dir, as in .NET. |
| `refix profile-create --name <name> [--dry-run]` | Create a ReFix profile. |
| `refix profile-rename <profileId> --name <name> [--dry-run]` | Rename a ReFix profile (only `Name` in `profile.ini`; id, saves and pointers untouched, active profile included). Same surface as the GUI rename in the Emulator tab. |
| `refix profile-delete <profileId> --yes [--dry-run]` | Delete a ReFix profile and its stashed saves (`Profiles/<id>` whole). `--yes` confirms; refused while `profiles.ini`/`saves.ini` still reference the id (active/default/live saves) -- activate another profile first. Same surface as the GUI delete in the Emulator tab. |
| `refix profile-activate <ref> <profileId> [--dry-run]` | Activate a profile with a transactional save swap. |
| `refix profile-import <ref> <profileId> [--dry-run]` | Assign an existing profile to the instance. |
| `refix profile-progress <ref> <profileId> [--spanish]` | Achievement/progress summary of one profile for the instance: `Profiles/<id>/Stats/<appid>/stats.ini` merged with the cached `Achievements/<appid>/` schema (Spanish first with `--spanish`), playtime, stat count and the profile's `sync.ini` metadata. Read-only, as in .NET (ReFix writes `stats.ini`/`sync.ini`); no Steam id is emitted. |
| `refix suite-deploy <ref> --option <id> [--dry-run]` | Full SuitePlan executor over the provisioned suite tree: deploy, or switch when a previous suite deployment recorded its install manifest. Filesystem steps run transactionally with the recovery journal under the ReFix profile root (`suite-journal/`); a successful run records the install manifest there for later switch/uninstall. External Windows steps (SteamStub unpacking, Unity IL patching, firewall rules, Goldberg interface generation) are declarative only: fatal ones block before any mutation (`blocked_external`), warning ones are reported in `pendingExternal`, none are executed or claimed. The payload manifest is self-pinned by hashing the local tree at plan time (no publisher manifest exists; the JSON `warnings` say so). Shipped game mods (`refix_mods/`) deploy only with active BLU. A legacy/reduced deployment with no recorded manifest is refused (`suite_manifest_missing`) until `emulator uninstall` clears it. |
| `refix suite-uninstall <ref> --yes [--dry-run]` | Manifest-driven uninstall of a recorded suite deployment: removes exactly the recorded files (hash-checked), restores the recorded backups, preserves `saves/`, `steam_settings/` and `BepInEx/`, and deletes the install manifest. Without a recorded manifest it refuses (`suite_manifest_missing`) and points at `emulator uninstall`. Firewall rule removal stays declarative (`pendingExternal`). |

### DLCs

Import DLCs only imports DLCs you own. BlueStar's developers are not
responsible for misuse of this tool.

| Command | Description |
|---|---|
| `dlc list <ref>` | DLCs recorded for the instance. |
| `dlc status <ref>` | Whether Import DLCs is installed, plus the disclaimer. |
| `dlc install <ref> --yes [--dlcs all\|none\|<id,id>] [--dry-run]` | Install Import DLCs, optionally with an exact DLC selection (`none` uninstalls). `dlc list`/`status` report the effective selection. |
| `dlc uninstall <ref> --yes [--dry-run]` | Remove it and restore the original Steam API library. |

### Mods and workshop

Mods require BLU, same as the GUI. Local mod files install directly, and
the unified browser surface is available too: search and install/update
across Thunderstore, CurseForge, Nexus and Workshop, plus modpack
management. Thunderstore installs resolve the package's pinned
dependencies against the community catalog and install them first
(already-installed pins are skipped; the JSON outcome reports
`dependenciesInstalled`). Provider API keys resolve personal (secure storage) >
environment (`BLUESTAR_CURSEFORGE_API_KEY`, `BLUESTAR_NEXUSMODS_API_KEY`,
`BLUESTAR_STEAM_API_KEY`) > bundled; keys travel as headers only and are
never printed. A Nexus `nxm://` link carries a token, so `mods manual`
reads it from stdin or `BLUESTAR_NXM_LINK`, never as an argument.
That is CLI-only: `nxm://`/`vortex://`/`nxm-protocol://`/`bluestar://`
links clicked in a browser are handled by the app entry point through
the OS protocol registration (Windows Setup registers all four
schemes and a GUI start refreshes them under HKCU; on Linux a GUI
start writes the user `.desktop` declaring the four
`x-scheme-handler/*` types and asks `xdg-mime` for the default), not
by a CLI command. With the GUI already running, the link is forwarded
to that instance over the single-instance IPC instead of opening a
second window or installing headless in parallel.

| Command | Description |
|---|---|
| `mods list <ref>` | Installed mods. |
| `mods install <ref> <file> [--dry-run] [--allow-low-confidence]` | Install a local mod file. |
| `mods update <ref> <file> [--dry-run] [--allow-low-confidence]` | Update an already-installed local mod from a new copy of its source; refuses when the mod is not installed. |
| `mods validate-key --provider curseforge\|nexus\|steam` | Validate the configured API key (personal override or environment) against the provider. The key never appears in the output. |
| `fixes list <ref>` | Installed fix layers on the instance. |
| `fixes uninstall <ref> <layerId> --yes [--dry-run]` | Remove one fix layer: restores backed-up originals and deletes files the layer added. |
| `mods uninstall <ref> <modId> --yes [--dry-run]` | Remove a mod. |
| `mods toggle <ref> <modId> --on\|--off` | Enable or disable a mod. |
| `mods search <ref\|community> [query...] [--limit <n>]` | Search Thunderstore. The first argument is an instance reference or a community id. |
| `mods search <ref> [query...] --provider thunderstore\|curseforge\|nexus\|workshop [--page <n>] [--sort <s>] [--tag <t>] [--category <c>] [--limit <n>]` | Unified browser search, same providers and paging as the GUI. |
| `mods install-online <ref> --provider <id> --ref <installRef> [--file-id <id>] [--name <n>] [--version <v>] [--dry-run] [--allow-low-confidence]` | Install or update a browser result (`installRef` is the `id` from search). |
| `mods manual <ref> --provider nexus\|workshop [id-or-url]` | Manual download. Nexus links come from stdin/`BLUESTAR_NXM_LINK`; Workshop takes a published file id or URL. |
| `mods communities [--search <text>] [--limit <n>]` | List Thunderstore communities. |
| `modpack list <ref>` | Modpacks of the instance, with the active one marked. |
| `modpack create <ref> --name <n> [--mods id,id] [--dry-run]` | Create a modpack. Without `--mods` it captures the currently enabled mods. |
| `modpack apply <ref> <name> [--dry-run]` | Apply a modpack: enable its mods, disable other managed mods, report missing ones. |
| `modpack default <ref> [--dry-run]` | Clear the active modpack marker (does not re-enable anything). |
| `modpack delete <ref> <name> --yes [--dry-run]` | Delete a modpack. |
| `modpack import <ref> <zip> [--dry-run]` | Import a modpack ZIP. `--dry-run` parses and validates the ZIP and reports the pack it would import. |
| `modpack export <ref> <name> --out <zip> [--overwrite] [--dry-run]` | Export a modpack ZIP. |
| `mods loader-releases <ref> --loader bepinex\|ue4ss [--prereleases]` | Loader releases installable for the instance (builtin fallback offline). |
| `mods loader-install <ref> --loader bepinex\|ue4ss [--version <v>] [--prereleases] [--dry-run]` | Install/update the mod loader, preserving existing mods and config. SHA-256 is verified when GitHub publishes a digest; otherwise the result declares `digestVerified: false`. |
| `mods loader-uninstall <ref> --loader bepinex\|ue4ss --yes [--delete-mods] [--dry-run]` | Remove exactly the loader manifest files; mods/config stay unless `--delete-mods`. |
| `mods loader-status <ref> --loader bepinex\|ue4ss` | Installed/enabled state and installed version: from the BlueStar loader manifest, or a corroborated pre-existing install (`source: "preexisting"`, version empty/unknown). A bare proxy DLL without loader files is reported not installed with `entrypointPresent: true`. |
| `mods loader-toggle <ref> --loader bepinex\|ue4ss --on\|--off [--dry-run]` | Enable/disable without uninstalling: renames only the entrypoint proxy (`winhttp.dll` / `dwmapi.dll`) to/from `<entrypoint>.disabled`; mods and config stay untouched. Idempotent; refuses when both names exist. |
| `workshop info <publishedFileId>` | Workshop item details. No BLU required. |
| `workshop support <appId>` | Whether the app has workshop support. No BLU required. |
| `steam login <username> [--remember] [--dry-run]` | Authenticate through the depot engine (`-login-only -username <username>`): the engine verifies the session (saved refresh token, or `DDM_PASSWORD`/`DDM_PASSWORD_FILE` plus `DDM_GUARD_CODE`; password never in argv/logs/settings) and saves its refresh token; only then BlueStar persists the username/remember choice. Without an engine program or with an old engine rejecting the mode, an honest error and nothing is persisted. `steam login --qr [--remember] [--dry-run]` instead scans with the Steam app: the QR challenge (ASCII + URL) prints live to stderr (a `qr_challenge` JSON line there in `--json` mode), the account is learned from the engine's confirmation, and only then persisted. The challenge URL is a short-lived secret: shown, never logged or persisted. `--dry-run` executes and writes nothing. |
| `steam logout [--dry-run]` | Clear the configured account and ask the engine (`-logout -username <account>`) to delete its saved refresh token and guard data; downloads go back to anonymous. If the engine is missing or rejects/fails, the local account still clears but the answer is a declared partial logout (exit 1, token not deleted). Nothing is revoked on Steam's side. |
| `steam status` | Configured account (or anonymous), remember choice, engine presence, and the engine session store state (`-auth-status`, local, no network: saved-token/guard presence and SteamID, never values). Token presence is local only, not validated against Steam; without a usable engine the local config still answers with the reason. |

Workshop installs without a direct file URL download through the
depot engine (`-pubfile`, BLU membership required, same account
rules as depots); without an engine program they answer
`not_ported` instead of pretending.

### BLU membership

| Command | Description |
|---|---|
| `blu status` | Membership state: `None`, `Active`, `Expired`, `WrongDevice`, `Invalid`, or `ClockWrong`, with the expiry date when active. |
| `blu activate` | Activate with a code read from stdin or `BLUESTAR_BLU_CODE`. Activating on a third PC displaces the oldest one. A failed activation changes nothing. |
| `blu verify` | Check the local licence against the server. Never takes another slot. |

```
echo "YOUR-CODE" | BlueStar cli blu activate --json
```

### Shortcuts, settings, misc

| Command | Description |
|---|---|
| `shortcuts add <ref> [--steam] [--desktop] [--start-menu] [--dry-run]` | Create shortcuts. Steam is the default. Steam shortcuts launch through BlueStar so playtime is tracked on the shortcut, and artwork resolves per slot through one orchestration shared with the GUI executor and the install post-step: existing custom files (grid banner, banner, icon) win, then the canonical per-instance cache (`instances/<id>/artworks/`), then the legacy app-data cache (migrated into the canonical dir), then a PICS/CDN download into the canonical cache -- rel paths and the `clienticon` icon hash from `api.steamcmd.net` (the unauthenticated mirror .NET uses, no SteamCMD binary), five Steam CDN hosts in .NET order, `_2x` variants before 1x, header/main-capsule families and the community icon URLs. JSON reports `artworkSources` (`slot:custom|cache|legacy-cache|pics|cdn`), `artworkSkipped` and `artworkPicsFetched`; slots Steam does not serve stay skipped, never faked. `--desktop`/`--start-menu` are not wired in the CLI yet (`lnk_not_ported`); the GUI creates those. |
| `settings show` | Current settings, secrets redacted. |
| `settings get <key>` | One setting, secrets redacted. |
| `settings set <key> <value> [--dry-run]` | Set one of: `language`, `download-dir`, `delete-depots-after-install`, `show-nsfw`, `show-drm`, `explore-grid-view`, `steam-account` (username only; blank/`none` clears to anonymous). Booleans accept `true/on/yes/1` and `false/off/no/0`. |
| `updates check` | Check for a BlueStar update. |
| `updates install --yes [--dry-run]` | Download the update, verify its SHA-256, and apply it for the detected channel (Setup, portable, AppImage; packaged installs are refused). |
| `engine detect <ref>` | Detect the game engine and primary executable. |
| `prerequisites check [<ref>]` | System prerequisites (Steam, Proton, Vulkan, and so on). With a reference, also the game's own prerequisites on Windows. |

## REPL

`BlueStar cli` with no command starts an interactive session. Commands are
the same as above, without the `cli` prefix. Extra REPL commands: `help`,
`json on`, `json off`, `exit`, `quit`. Quoted arguments work as in a shell.

## Examples

```bash
# What is in the library?
BlueStar cli instances list --json

# Download a game, only the preselected depots, and follow progress
BlueStar cli depots list "Lethal Company" --json
BlueStar cli downloads start "Lethal Company" --depots 1966721,1966722 --wait --progress

# Switch a game to LAN offline mode and add a Steam shortcut
BlueStar cli emulator deploy "Lethal Company" --option refix_goldberg_offline
BlueStar cli shortcuts add "Lethal Company" --steam

# Preview a destructive action
BlueStar cli instances delete "Old Game" --delete-files --dry-run --json
```

## Limitations

- Depot resolution for a fresh entry goes through the manifest
  providers; with no provider coverage or offline, `instances create`
  still makes the entry with `depotsResolved:false` and
  `downloads start` reports `no_depots` until a later create heals it.
  Contents-only listings carry no platform metadata, so their depots
  are not preselected.
- Mod loader install/uninstall, status/version and enable/disable
  toggle are available in the CLI and the GUI Mods tab (BLU);
  release choice is newest stable or `--version`.
- ReFix profiles can be listed/created/activated/imported from the
  CLI and selected at launch with `instances launch --profile <id>`;
  the GUI Detail Emulator tab has the same section (active profile,
  achievement progress, create/activate/import/rename; activation is
  refused while the game is running).
- `catalog search`/`suggest`/`explore` answer from the local catalog
  (offline); `metadata`/`dlc`/`events`/`tags` query Steam live.
- Depot downloads need the Rust engine sidecar beside the executable
  (or `BLUESTAR_DEPOT_ENGINE`, or `BLUESTAR_DEPOT_FFI=1`); without it
  they answer `not_ported`. Account auth delegates to the engine
  program's `-login-only`/`-logout`/`-auth-status` modes (the FFI
  opt-in exposes none of them); QR login (`steam login --qr`) streams
  the challenge from the engine program.
- The REPL works from a startup snapshot and does not refresh it;
  restart it to see instances created by another process.
- Aliases: `instance`/`games` for `instances list|show|launch`,
  `instances remove` for `delete`, `shortcut add`, `--help`, `--version`.
