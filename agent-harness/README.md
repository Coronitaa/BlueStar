# BlueStar agent harness

Agent-native CLI for BlueStar, built following
[CLI-Anything](https://github.com/HKUDS/CLI-Anything)'s harness SOP — but
native: the CLI is part of BlueStar (`BlueStar cli ...`), calling the same
services as the GUI instead of wrapping it from Python.

- Analysis and GUI→CLI mapping: [`BLUESTAR.md`](BLUESTAR.md)
- Test plan and manual E2E: [`tests/TEST.md`](tests/TEST.md)
- Agent skill (install/discovery): [`../skills/cli-anything-bluestar/SKILL.md`](../skills/cli-anything-bluestar/SKILL.md)
- Implementation: `src/BlueStar.Infrastructure/Cli/BlueStarCli.cs`

## Quick start

```bash
BlueStar cli help
BlueStar cli doctor --json
BlueStar cli instances list --json
BlueStar cli instances launch "Hades" --wait --json
BlueStar cli            # REPL
```

Every command accepts `--json`; mutations accept `--dry-run`; delete requires
`--yes`. See the SKILL.md for the full contract (envelope, exit codes,
instance refs).
