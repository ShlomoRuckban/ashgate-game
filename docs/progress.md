# Progress log

Newest entry on top. Every chat adds an entry before it opens its PR.

## Next up

- **M1.3: Placeholder art kit** (see `plan/M1-setup.md`).

## 2026-12-11: M1.2 Headless test harness

- `ScenarioRunner` autoload (`scripts/Testing/`): `-- --scenario <name>` loads the scenario's scene, plays a frame-indexed timeline (input, checks, screenshots) and exits 0/1. `--screenshot <dir>` saves PNGs at marked frames (needs a window). `--list-scenarios` lists them. How to write and run one: "Scenarios" in `CLAUDE.md`.
- Scenarios: `boot` (Main loads, physics frames advance), `selftest_input` (scripted presses behave like real ones), `selftest_fail` (must exit 1; kept as a self-test).
- `tools/run-scenarios.sh` runs them, one Godot process each, and also fails on `ERROR:` lines in the log. CI runs it after the unit tests, with Godot 4.8 .NET for Linux downloaded once and cached.
- Decisions: scripted input goes through `Input.ParseInputEvent` one tick early, so on frame N gameplay sees "pressed" and "just pressed" together, like a real key (`Input.ActionPress` in 4.8 sets "just pressed" a tick late). This needs exactly one physics tick per rendered frame, so scenarios run with `--fixed-fps 60` and the runner fails if ticks and frames drift apart.
- For later tasks: Godot only logs exceptions thrown in node callbacks; it doesn't crash. That's why the script checks the log.

## 2026-12-11: dev branch flow

- `dev` is now the default and integration branch; task branches `<type>/<task-id>-<name>` from `dev`, squash-merged PRs into `dev`, milestone release PRs `dev` → `main` tagged `v0.<m>.0`. See `adr/0003-branching.md`.
- Repo settings: branches auto-delete on merge, rebase merge off.

## 2026-12-11: Board and money rule

- Plan mirrored as GitHub issues (53, milestones M1 to M8) on the "Ashgate" project board: https://github.com/users/ShlomoRuckban/projects/2. Columns Todo / In Progress / In Review / Done.
- Money rule added to CLAUDE.md (both repos): never do anything that could cost SR money; ask first if unavoidable.

## 2026-12-11: M1.1 Repos and scaffold

- Design grilling finished. Result in `design.md`.
- Engine: Godot 4.8 .NET (C#, .NET 10). Godot installed at `D:\Dev\Tools\Godot\4.8\`.
- `Ashgate.sln`: the Godot project (`Ashgate.csproj`), `src/Ashgate.Combat` (engine-free rules), `tests/Ashgate.Combat.Tests` (xUnit).
- Agents in `.claude/agents/`: `plan-reviewer`, `test-runner`, `designer`.
- Decisions: see `adr/0001-godot-csharp.md` and `adr/0002-content-rule.md`.
- Earlier browser prototype (`ashgate/index.html` in the old scratch folder) was a feel test only. It isn't part of this repo.
