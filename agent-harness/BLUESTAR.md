# BlueStar agent harness — analysis and mapping

Applying the CLI-Anything SOP (`cli-anything-plugin/HARNESS.md` in
HKUDS/CLI-Anything) to BlueStar itself, in this repo, on branch `feat/agent-cli`.

## Phase 1 — Codebase analysis

- **Backend engine:** `BlueStar.Core` (models, interfaces) +
  `BlueStar.Infrastructure` (services). Two GUI heads share them via
  `AddBlueStar()`: WPF (`BlueStar.App`, Windows) and Avalonia
  (`BlueStar.Linux`). The presentation/logic split CLI-Anything looks for
  already exists, so the CLI is a third head, not a Python wrapper — rule #1
  ("use the real software, don't reimplement it") is satisfied by construction.
- **Existing CLI surface:** `BlueStar --launch <instanceId>` (headless launch
  used by Steam shortcuts) and the DepotDownloader host switch. No general
  command line, no JSON, no introspection.
- **Data model:** instances persisted by `InstanceManager`; settings JSON via
  `AppSettingsService`; per-instance ReFix config in the install folder.
- **GUI action → service mapping (v1 surface):**

  | GUI action | Service call | CLI command |
  |---|---|---|
  | Library grid | `IInstanceManager.GetAllAsync` | `instances list` |
  | Instance detail | `GetAllAsync` + `IGameLauncher.IsRunning/GetProcessId` | `instances show` |
  | Play button | `IGameLauncher.LaunchAsync` | `instances launch [--wait]` |
  | Clone instance | `IInstanceManager.CloneInstanceAsync` | `instances clone --name` |
  | Delete instance | `IInstanceManager.DeleteAsync` | `instances delete --yes` |
  | Explore search | `ISteamCatalogSearchService.SearchAsync/SuggestTitlesAsync` | `catalog search/suggest` |
  | ReFix settings tab | `IReFixManager.ReadInstanceSettingsAsync` | `refix show` |
  | Create shortcuts | `ShortcutHelper.CreateShortcutsAsync` | `shortcuts add` |
  | Settings page | `AppSettingsService` (whitelist, secrets redacted) | `settings show` |
  | — (agent introspection) | `ShortcutHelper.GetSteamPath` + counts | `doctor` |

## Phase 2 — Architecture

- **Both interaction models:** one-shot subcommands for agents/scripts, REPL
  when invoked with no subcommand (`BlueStar cli`), with `json on/off`.
- **Command groups** mirror the app's domains: meta, instances, catalog,
  refix, shortcuts, settings.
- **Output:** human text by default; `--json` anywhere in the argument list
  switches every command to the `{ok, command, data}` envelope (errors:
  `{ok: false, error: {code, message, details}}` on stderr + exit code
  1/2/3). stdout carries only command output; Serilog writes to file in CLI
  mode so JSON is never corrupted.
- **Instance refs** resolve by GUID, exact name, or unique substring;
  ambiguity is a structured error listing candidates, so agents self-correct.
- **Mutation guards:** `--dry-run` previews launch/clone/delete/shortcuts;
  delete additionally requires `--yes` (the CLI-Anything dry-run guide's
  spirit, adapted to a service-backed CLI with no project file to auto-save).
- **Windows console:** `BlueStar.exe` is GUI-subsystem, so the Windows head
  attaches to the parent console and reopens std streams when they aren't
  redirected; piped/agent invocation already worked via inherited handles.

## Phase 3 — Implementation

- `src/BlueStar.Infrastructure/Cli/BlueStarCli.cs` — parser, dispatch, REPL,
  JSON envelope, all commands. Dependencies are the existing interfaces;
  optional ones (catalog, ReFix, settings) degrade to a structured
  `unavailable` error instead of crashing.
- Registered in `AddBlueStar()`; both heads dispatch `cli`/`--cli` before
  starting any UI.

## Phases 4–6 — Tests

Plan, inventory and manual E2E: `agent-harness/tests/TEST.md`.
Unit tests: `tests/BlueStar.Infrastructure.Tests/Cli/BlueStarCliTests.cs`
(fake services, captured stdout/stderr/stdin; includes the secret-redaction
and confirmation-guard cases).

## Phase 6.5 — SKILL.md

Canonical skill: `skills/cli-anything-bluestar/SKILL.md` (self-contained:
prerequisites, envelope, exit codes, command tables, workflows).

## Phase 7 — Publishing

Not applicable as a PyPI package: the CLI ships inside BlueStar. Discovery is
via the SKILL.md above and the README's CLI section.

## v2 — the rest of the surface

Added after v1 tested clean: downloads (list/history/start/pause/resume/
retry/cancel/clear-completed), instance import/update/kill, emulator
options/deploy/uninstall, ReFix check-update/releases/update-outdated, app
updates check, catalog metadata/dlc/events/tags, mods list/install/
uninstall/toggle, workshop info/support, engine detect, dlc list, and
whitelisted settings writes. Same guards throughout: `--dry-run` previews,
`--yes` for destructive actions, secrets never accepted or printed.

Still not exposed: a `preview` group (library artwork export), workshop
download/install, DLC unlocker install, and account/licence actions — the
last group is deliberately GUI-only.
