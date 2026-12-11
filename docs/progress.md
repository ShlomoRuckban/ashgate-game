# Progress log

Newest entry on top. Every chat adds an entry before it opens its PR.

## Next up

- **M1.2: Headless test harness**: issue #2, in progress (see `plan/M1-setup.md`).
- Then run the rest of M1 and M2 with `/run-milestone M1` and `/run-milestone M2`. Ready in parallel now: M1.3; after M1.2: M2.1, M2.5.

## 2026-12-11: Hands-off workflow (experiment)

SR wants to be involved only at critical points, and chose to try this in this repo to see how far the agents can run.
- **pr-reviewer agent** (`.claude/agents/pr-reviewer.md`) does the code review of every PR and posts APPROVE / REQUEST CHANGES / WAITING as a PR comment that names the head commit it reviewed. It comments instead of approving because GitHub blocks approving your own PR. It runs locally, not as a paid GitHub Action (money rule).
- **Chats merge task PRs into `dev` themselves** on APPROVE + green CI, unless the PR has `needs-SR` or `sr-playtest`. `.claude/hooks/guard-merge.py` (PreToolUse) enforces this and only allows `gh pr merge <n> --squash` into `dev`. Releases into `main` stay SR's.
- **Critical points** are listed in CLAUDE.md, "When to stop and ask SR". Non-blocking questions go to the pinned issue #52 "Decisions for SR".
- **Gates:** plan tasks now have `Depends on:` and `Gate:` lines. Gated so far: M2.2 and M2.3 (SR playtest). Labels: `needs-SR`, `sr-playtest`, `decisions`.
- **Orchestrator:** `/run-milestone M2` (`.claude/skills/run-milestone/`) runs a milestone from one chat, with parallel workers in worktrees.
- **New task M2.5** (issue #53): Windows build zip from CI on ubuntu, attached to release PRs and tagged releases.
- If this causes trouble, go back to "SR merges every PR" by restoring the `gh pr merge` deny in `.claude/settings.json`.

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
