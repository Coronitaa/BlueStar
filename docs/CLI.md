# BlueStar CLI

BlueStar ships a command line interface in the same executable as the GUI.
It exists so scripts and AI agents can do everything the GUI can do for
library management, without clicking through windows.

```
BlueStar cli <group> <command> [options] [--json]
BlueStar cli                 start the interactive REPL
BlueStar --cli ...           same as `cli`
```

On Windows, run it from a terminal; the GUI executable attaches to the
parent console in CLI mode. Because `BlueStar.exe` is a Windows GUI-subsystem
binary (`WinExe`), pipe stdout in PowerShell (for example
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
  `refix update-outdated`) require `--yes`. Without it they fail with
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
| `instances launch <ref> [--wait] [--allow-multiple] [--dry-run]` | Launch a game. Without `--wait` the command returns at once and playtime is only tracked while a BlueStar process waits; use `--wait` for scripts. `--allow-multiple` starts another copy of a running game. |
| `instances clone <ref> --name <new name> [--dry-run]` | Clone an instance entry. |
| `instances delete <ref> --yes [--delete-files] [--dry-run]` | Remove from the library. Files stay unless `--delete-files` is set; that refuses to delete the home directory or a filesystem root. |
| `instances import <folder> [--name <n>] [--app-id <id>] [--exe <path>] [--dry-run]` | Import an existing game folder. |
| `instances create --app-id <id> [--name <n>] [--install-dir <path>] [--dry-run]` | Create an instance for a Steam app. If the app is already in the library, the existing instance is returned. Depot resolution still happens in the GUI catalog flow; see Limitations. |
| `instances update <ref> [--name <n>] [--launch-args <args>] [--exe <path>] [--dry-run]` | Change name, launch arguments, or executable. |
| `instances kill <ref>` | Stop a game this process launched. A game started by another BlueStar process cannot be killed from here. |

### Downloads and depots

| Command | Description |
|---|---|
| `downloads list` | Active and queued jobs, with phase, percentage, and bytes. |
| `downloads history` | Finished jobs. |
| `downloads start <ref> [--depots <id,id>] [--wait] [--progress] [--dry-run]` | Start a download. `--depots` downloads only the listed depots instead of all of them. `--progress` prints one line per second to stderr: `[Phase] pct% label downloaded/total`. `--wait` blocks until the job ends and fails if the job failed. |
| `downloads pause\|resume\|retry\|cancel <ref> [--dry-run]` | Control a job. |
| `downloads clear-completed [--dry-run]` | Drop finished jobs from the list. |
| `depots list <ref>` | Depots of the instance: id, manifest id, installed size, download size, and whether the GUI preselects it (`preselected`). |

Download progress is reported per operation phase: `Preparing`,
`Manifests`, `Downloading`, `Validating`, `Installing`. The percentage
always belongs to the current phase, the same value the GUI bars show.
Sizes come from the depot manifests themselves, so the total does not
change mid-download. Missing manifests are fetched before the download
starts.

### Catalog

| Command | Description |
|---|---|
| `catalog search <query...> [--limit <n>]` | Search the Steam store. `search <query...>` works as a shortcut. |
| `catalog suggest <term...>` | Title suggestions for a partial term. |
| `catalog metadata <appId>` | Store metadata for an app. |
| `catalog dlc <appId>` | DLC list for an app. |
| `catalog events` | Current Steam store events. |
| `catalog tags [--group <key>]` | Tag catalog, optionally one group. |

### Emulator and ReFix

| Command | Description |
|---|---|
| `emulator options <ref>` | Ranked emulator options for the instance, with ids such as `refix_valve`, `refix_goldberg`, `refix_goldberg_offline`. |
| `emulator deploy <ref> --option <id> [--dry-run]` | Install or switch the emulator. Switching replaces the previous deployment. |
| `emulator uninstall <ref> --yes [--dry-run]` | Remove the emulator and restore original files. |
| `refix show <ref>` | ReFix configuration of the instance, read from `ReFix.ini`. |
| `refix check-update` | Installed and latest ReFix version. |
| `refix releases` | Available ReFix releases. |
| `refix update-outdated --yes [--dry-run]` | Update every instance running an old ReFix. Without `--yes` it lists them and stops. |

### DLCs

Import DLCs only imports DLCs you own. BlueStar's developers are not
responsible for misuse of this tool.

| Command | Description |
|---|---|
| `dlc list <ref>` | DLCs recorded for the instance. |
| `dlc status <ref>` | Whether Import DLCs is installed, plus the disclaimer. |
| `dlc install <ref> --yes [--dry-run]` | Install Import DLCs. |
| `dlc uninstall <ref> --yes [--dry-run]` | Remove it and restore the original Steam API library. |

### Mods and workshop

Mods require BLU. Local mod files can be installed directly; Thunderstore
can be searched, but installing a package from search results (with its
dependencies and mod loader) is not implemented yet.

| Command | Description |
|---|---|
| `mods list <ref>` | Installed mods. |
| `mods install <ref> <file> [--dry-run]` | Install a local mod file. |
| `mods uninstall <ref> <modId> --yes [--dry-run]` | Remove a mod. |
| `mods toggle <ref> <modId> --on\|--off` | Enable or disable a mod. |
| `mods search <ref\|community> [query...] [--limit <n>]` | Search Thunderstore. The first argument is an instance reference or a community id. |
| `mods communities [--search <text>] [--limit <n>]` | List Thunderstore communities. |
| `workshop info <publishedFileId>` | Workshop item details. |
| `workshop support <appId>` | Whether the app has workshop support. |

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
| `shortcuts add <ref> [--steam] [--desktop] [--start-menu] [--dry-run]` | Create shortcuts. Steam is the default. Steam shortcuts launch through BlueStar so playtime is tracked on the shortcut. |
| `settings show` | Current settings, secrets redacted. |
| `settings set <key> <value>` | Set one of: `language`, `download-dir`, `delete-depots-after-install`, `show-nsfw`, `show-drm`, `explore-grid-view`. Booleans accept `true/on/yes/1` and `false/off/no/0`. |
| `updates check` | Check for a BlueStar update. Downloading and applying it stays in the GUI. |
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

- Creating an instance from the catalog with depot download still needs the
  GUI: depot and manifest resolution for a fresh catalog entry happens
  there. `instances create` makes the entry; `downloads start` then reports
  `no_depots` until the depots are resolved.
- Per-DLC enable/disable toggles are not exposed; `dlc install` and
  `dlc uninstall` cover the whole Import DLCs deployment.
- Thunderstore packages cannot be installed from search results yet, and
  mod loader / modpack management is GUI-only.
- ReFix profile selection at launch is not exposed.
- `updates check` only checks; it does not download or apply the update.
