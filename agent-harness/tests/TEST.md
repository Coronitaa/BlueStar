# BlueStar agent CLI — test plan and results

Following the CLI-Anything harness SOP (HKUDS/CLI-Anything, `cli-anything-plugin/HARNESS.md`):
this file is written before the tests (Part 1, plan) and completed after running them
(Part 2, results).

Unlike the Python harnesses in CLI-Anything, BlueStar's CLI is native: it lives in
`BlueStar.Infrastructure/Cli` and calls the same services the GUI uses
(`IInstanceManager`, `IGameLauncher`, `ISteamCatalogSearchService`, `IReFixManager`,
`ShortcutHelper`). There is no reimplementation to drift from the real software — the
CLI *is* the real software, started with `BlueStar cli ...`.

## Part 1 — Test inventory plan

- `tests/BlueStar.Infrastructure.Tests/Cli/BlueStarCliTests.cs`: ~14 unit tests with
  fake services, driving `BlueStarCli.RunAsync` in-process with captured
  stdout/stderr/stdin. No network, no Steam, no GUI.
- Subprocess/E2E against the built binary is manual for now (the Windows head is WPF
  and this repo's CI only builds Linux): see "Manual E2E" below.

### Unit test plan

Introspection (agents inspect before they modify):

1. `instances list --json` returns the envelope `{ok, command, data}` with every
   instance's id/name/appId/status.
2. `instances list` (human) prints one line per instance.
3. `instances show <name substring>` resolves a unique partial name.
4. Ambiguous name → exit 3, error code `ambiguous_instance`, candidates listed.
5. Unknown instance → exit 3, error code `instance_not_found`.
6. `doctor --json` reports version, OS and instance count.
7. `settings show --json` never contains an API key value (redaction).

Mutations and guards:

8. `instances delete <ref>` without `--yes` → exit 2, `confirmation_required`,
   and the fake manager records no deletion.
9. `instances delete <ref> --yes` deletes exactly that instance.
10. `instances delete <ref> --yes --dry-run` deletes nothing and says `dryRun: true`.
11. `instances clone <ref> --name X --dry-run` clones nothing.
12. `instances launch <ref> --dry-run` launches nothing.
13. `instances launch <ref>` calls the launcher once with the resolved instance.

Parsing / REPL / errors:

14. Unknown command → exit 2 with usage hint, JSON error when `--json` is present.
15. REPL: feeding `instances list --json`, `json on`, `instances list`, `exit`
    through stdin produces JSON for both list calls and exits 0.
16. `--json` is accepted in any position (`cli --json instances list` and
    `cli instances list --json`).

### Realistic workflow scenarios

- **Agent audits the library**: `doctor --json` → `instances list --json` →
  `instances show <id> --json`. Verified: counts match, ids round-trip.
- **Agent launches a game safely**: `instances launch <name> --dry-run --json`
  (preview) → `instances launch <name> --json`. Verified: dry-run touches nothing,
  real run reaches `IGameLauncher`.
- **Agent cleans up**: `instances delete <name> --json` fails with
  `confirmation_required` and tells the agent exactly how to confirm; retrying with
  `--yes` succeeds. Verified: no deletion happens on the unconfirmed attempt.

### Manual E2E (real binary, real library)

On a machine with BlueStar installed and at least one instance:

```bash
BlueStar cli doctor --json
BlueStar cli instances list --json
BlueStar cli instances show "<part of a game name>" --json
BlueStar cli catalog search "hades" --limit 5 --json   # needs network
BlueStar cli instances launch "<game>" --dry-run --json
BlueStar cli            # REPL: help, instances list, json on, exit
```

Verify: JSON parses, instance ids match the GUI library, the dry-run starts nothing,
and stdout contains only the command output (logs go to the log file, never stdout).

## Part 2 — Results

Run 2026-12-14 in a Linux VM with .NET SDK 10.0.405. `dotnet test`'s vstest
testhost socket handshake hangs in that VM, so the compiled test assembly was
executed with a small reflection runner invoking the same [Fact] methods.

- `BlueStar.Infrastructure.Tests` builds: 0 errors (18 pre-existing CA1416 warnings).
- `BlueStarCliTests`: **20 passed, 0 failed** (16 core + mods guard, update
  dry-run, settings whitelist, unavailable-service error).
- `DependencyInjectionTests.ServiceProvider_ResolvesAllInstanceDetailDependencies`: passed
  (the CLI registration resolves with all optional services).
- Linux head builds; real binary smoke test with a throwaway HOME:
  `cli doctor --json`, `cli instances list --json`, REPL via stdin,
  `cli downloads list --json`, `cli settings set language es --json` +
  `settings show --json` all returned the documented envelope, exit 0.
- Not covered here: Windows WPF head build (needs Windows), network commands
  (catalog/updates/workshop) against live Steam/GitHub, and a real game
  launch/download. Those remain the manual E2E above.
