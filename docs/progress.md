# Progress log

Newest entry on top. Every chat adds an entry before it opens its PR.

## Next up

- **M1.2: Headless test harness**: issue #2 (see `plan/M1-setup.md`).

## 2026-12-11: pr-reviewer agent

- New agent `.claude/agents/pr-reviewer.md`: reviews each open PR (process checks from the plan flow, acceptance criteria, code-level correctness and CLAUDE.md rules) and posts APPROVE / REQUEST CHANGES / WAITING as a PR comment. It replaces SR's code review; SR still playtests and merges.
- Flow step 8 in `plan/README.md`: run it after opening the PR, fix and re-run until APPROVE, ask SR after 3 failed rounds.
- It comments instead of approving because GitHub blocks approving your own PR (all PRs are opened from SR's account). It runs locally as a subagent, not as a GitHub Action, so it costs nothing extra (money rule).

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
