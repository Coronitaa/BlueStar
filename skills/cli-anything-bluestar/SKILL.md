---
name: "cli-anything-bluestar"
description: "Command-line interface for BlueStar, the Steam game launcher with ReFix multiplayer. List, inspect, launch, clone and delete game instances, search the Steam catalog, inspect ReFix config and create shortcuts — all with --json output for agents, no GUI needed."
---

# cli-anything-bluestar

BlueStar ships a native agent CLI: the same binary as the GUI, started with the
`cli` verb. It calls the same services as the GUI (instance manager, launcher,
Steam catalog, ReFix manager), so results always match what the user sees.
Built following the CLI-Anything harness principles
(https://github.com/HKUDS/CLI-Anything).

## Prerequisites

- BlueStar installed (Windows `BlueStar.exe`, Linux `BlueStar` / AppImage).
  No extra runtime, no Python package.
- A library with instances for instance commands; network only for `catalog`.

## Usage

```bash
BlueStar cli help                      # command list
BlueStar cli                           # interactive REPL (help / json on / exit)
BlueStar cli doctor --json             # environment, Steam, library summary
BlueStar cli instances list --json
BlueStar cli instances show hades --json
BlueStar cli instances launch hades --wait --json
BlueStar cli catalog search "hades" --limit 5 --json
```

On Windows use `BlueStar.exe cli ...` (pipe stdout in PowerShell, e.g.
`BlueStar.exe cli doctor --json | Out-String`, so PowerShell waits for the
`WinExe` process and sets `$LASTEXITCODE`). stdout carries only command output
(download engine logs are isolated from stdout so `--json` stays parseable);
logs go to `%AppData%\BlueStar\logs\` (Linux: `~/.config/BlueStar/logs/`).

## Agent guidance

- **Always pass `--json`.** Success: `{"ok": true, "command": "...", "data": {...}}`
  on stdout. Failure: `{"ok": false, "command": "...", "error": {"code", "message",
  "details"}}` on stderr, with a non-zero exit code.
- **Exit codes:** `0` ok · `1` error · `2` usage or confirmation required ·
  `3` not found / ambiguous.
- **Instance refs:** an instance id (GUID), an exact name, or a unique
  case-insensitive name substring. Ambiguous refs fail with
  `ambiguous_instance` and list `details.candidates` — pick an id and retry.
- **Inspect before mutating:** `doctor` → `instances list` → `instances show`.
- **Preview mutations with `--dry-run`** (launch, clone, delete, shortcuts):
  returns what would happen and changes nothing.
- **Delete needs `--yes`.** Without it the command fails with
  `confirmation_required` and deletes nothing. Deletion removes the instance
  from the library and keeps the game files.
- **Launch tracking:** `instances launch` returns as soon as the game starts;
  add `--wait` to stay attached until it exits (required for playtime tracking
  and for Steam "playing" status when launched through a shortcut).

## Command groups

### Meta

| Command | Description |
|---|---|
| `help` | Command list |
| `version` | BlueStar and CLI version |
| `doctor` | OS, app-data path, Steam detection, instance counts |
| *(no command)* | REPL; `json on/off`, `help`, `exit` inside |

### Instances

| Command | Description |
|---|---|
| `instances list [--search <text>] [--status <status>]` | Library, optionally filtered. Statuses: NotInstalled, Downloading, Ready, Error, Updating, Running |
| `instances show <ref>` | Full detail incl. install path, emulator, playtime, running state |
| `instances launch <ref> [--wait] [--dry-run]` | Launch a game |
| `instances clone <ref> --name <new name> [--dry-run]` | Zero-copy clone with its own SteamID/ports |
| `instances delete <ref> --yes [--dry-run]` | Remove from library, keep files |
| `instances import <folder> [--name <n>] [--app-id <id>] [--exe <path>] [--dry-run]` | Import a game folder |
| `instances create --app-id <id> [--name <n>] [--install-dir <path>] [--dry-run]` | Add a catalog game to the library (depots resolve in the GUI download flow; `downloads start` errors `no_depots` until then) |
| `instances update <ref> [--name <n>] [--launch-args <args>] [--exe <path>] [--dry-run]` | Edit instance fields |
| `instances kill <ref>` | Stop a game this process launched |

### Downloads

Downloads run inside the CLI process: use `--wait` on `start` for long jobs,
or the GUI queue. `pause/resume/retry/cancel` act on jobs in this process's queue.

| Command | Description |
|---|---|
| `downloads list` / `downloads history` | Queue and history |
| `downloads start <ref> [--wait] [--dry-run]` | Start (or update) a download |
| `downloads pause\|resume\|retry\|cancel <ref> [--dry-run]` | Control a job |
| `downloads clear-completed [--dry-run]` | Clear finished jobs |

### Catalog (Steam store, needs network)

| Command | Description |
|---|---|
| `catalog search <query...> [--limit <1-50>]` | Faceted store search |
| `catalog suggest <term...>` | Title autocomplete (prefix matching) |
| `catalog metadata <appId>` | Store metadata for a game |
| `catalog dlc <appId>` | DLC list for a game |
| `catalog events` | Store events/sales running now |
| `catalog tags [--group <key>]` | Steam tag catalog |

### ReFix, shortcuts, settings

| Command | Description |
|---|---|
| `refix show <ref>` | Per-instance ReFix config (appId, account, port, overlay) |
| `shortcuts add <ref> [--steam] [--desktop] [--start-menu] [--dry-run]` | Create shortcuts; Steam is the default destination |
| `settings show` | Settings whitelist; secrets are never printed, only `apiKeyConfigured` |
| `settings set <key> <value>` | Whitelisted keys only: language, download-dir, delete-depots-after-install, show-nsfw, show-drm, explore-grid-view. Secrets are GUI-only |
| `emulator options <ref>` | Ranked emulator options (ReFix modes etc.) with community scores |
| `emulator deploy <ref> --option <id> [--dry-run]` | Deploy/update an emulator option |
| `emulator uninstall <ref> --yes [--dry-run]` | Remove the emulator, preserving DLC unlocker |
| `refix check-update` / `refix releases` | Installed vs latest ReFix |
| `refix update-outdated --yes [--dry-run]` | Update ReFix on outdated instances |
| `updates check` | BlueStar app update check |
| `mods list <ref>` | Installed mods + manager info. **Mods are a BLU membership feature**: without active BLU every `mods` command fails with `blu_required`, same as the GUI's locked Mods tab |
| `blu status` | BLU membership state (also in `doctor`) |
| `prerequisites check [<ref>]` | Linux runtime requirements / Windows prerequisites |
| `mods install <ref> <file> [--dry-run]` | Install a mod archive/file |
| `mods uninstall <ref> <modId> --yes [--dry-run]` | Remove a mod |
| `mods toggle <ref> <modId> --on\|--off` | Enable/disable a mod |
| `workshop info <publishedFileId>` | Workshop item details |
| `workshop support <appId>` | Whether a game has Workshop support |
| `engine detect <ref>` | Detected engine + primary executable |
| `dlc list <ref>` | DLC recorded on the instance + unlocker state |

## Examples

Audit the library and launch a game safely:

```bash
BlueStar cli doctor --json
BlueStar cli instances list --status Ready --json
BlueStar cli instances launch "Hades" --dry-run --json   # preview
BlueStar cli instances launch "Hades" --wait --json      # real launch, tracked
```

Clean up with the confirmation guard:

```bash
BlueStar cli instances delete "Old Game" --json
# -> exit 2, error.code = "confirmation_required", nothing deleted
BlueStar cli instances delete "Old Game" --yes --json
```

Full command reference: `docs/CLI.md` in the BlueStar repository.
