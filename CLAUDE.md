# Ashgate (game)

Original dark-fantasy action MMO for a group of friends. Godot 4.8 .NET, C# on .NET 10.

## Money rule (overrides everything else)

**Never do anything that could cost SR money.** If the work reaches a point where spending is unavoidable, stop and ask SR first, saying what it costs and what the free alternatives are.

This covers, among others: paid GitHub features or plan upgrades, Git LFS storage or bandwidth beyond the free quota, GitHub Actions minutes beyond the free quota (use `ubuntu-latest` runners only; Windows runners count double and macOS ten times), the Steam Direct fee, servers/VPS/cloud hosting, domains, paid assets or plugins, paid APIs and SaaS, and any billing setting. Prefer free options; if none exists, ask.

## Read first

1. `docs/progress.md`: where we are and what's next.
2. Your task in `docs/plan/`. One task = one chat = one PR. Workflow in `docs/plan/README.md`.
3. Only the sections of `docs/design.md` your task touches. design.md is the source of truth; if the code needs to differ from it, stop and ask SR, then update design.md in the same PR.

## Roles

- **Claude writes all code**, tests and docs, and opens PRs.
- **The `pr-reviewer` agent does the code review** of every PR and posts its verdict as a PR comment.
- **SR playtests and merges**, reading the `pr-reviewer` verdict instead of the code (SR can still review code whenever they want). Never merge your own PR. Never push to `main` or `dev` directly.

## Commands

Godot (not on PATH): `D:\Dev\Tools\Godot\4.8\Godot_v4.8-stable_mono_win64\Godot_v4.8-stable_mono_win64_console.exe` (from Git Bash: `/d/Dev/Tools/Godot/4.8/Godot_v4.8-stable_mono_win64/Godot_v4.8-stable_mono_win64_console.exe`). Below, `$GODOT` means that path.

```bash
dotnet build Ashgate.sln                       # build everything
dotnet test Ashgate.sln                        # unit tests (Ashgate.Combat)
"$GODOT" --headless --path . --import          # import assets after adding or changing them
"$GODOT" --headless --path . --quit-after 30   # smoke run; prints "Ashgate boot OK"
```

Scenario tests (from M1.2): see the "Scenarios" section once it exists.

## Code rules

- `src/Ashgate.Combat` never references Godot. Rules, math, frame data and state machines go there, with xUnit tests. Godot code in `scripts/` is presentation and glue.
- Input is turned into commands before gameplay reads it. The server will decide hits, damage and loot (M8), so don't let client-only code decide outcomes.
- Tunable values (frame data, damage, drop chances) live in data files or exported properties, not hard-coded.
- Scenes and resources stay text (`.tscn`, `.tres`). Nullable enabled; warnings are errors in libraries.
- Keep PRs small. Follow the task's acceptance criteria; don't build ahead of the plan.

## Content rule (docs/adr/0002)

- Never add AI-generated art, models, audio or music. Use human-made CC0 packs (Quaternius, KayKit, Kenney, Poly Haven, Mixamo) or Godot primitives.
- Any player-facing text you write is a placeholder. Record it in `PROVENANCE.md`.
- Every new asset gets a row in `PROVENANCE.md` in the same PR.
- Nothing copied from Continent of the Ninth Seal or any other game: no names, characters, places, story, maps, UI look, music, code or assets. Genre mechanics are fine.

## Git

- **Branches:** `main` is stable and only changes at milestone releases. `dev` is the integration branch and the repo's default. Every task starts from an up-to-date `dev` on its own branch named `<type>/<task-id>-<short-name>`, where type is `feat`, `fix`, `docs`, `chore`, `test` or `refactor` (for example `feat/m2.3-dodge-iframes`).
- **Task PRs** target `dev` and are squash-merged by SR (one commit per task on `dev`, titled with the PR title). Branches are deleted on merge automatically.
- **Releases:** when a milestone's tasks are all in `dev`, open a PR `dev` → `main` titled `Release M2: Movement`, merged with a merge commit (not squash). After SR merges it, tag `main` as `v0.<milestone>.0` (for example `v0.2.0`) with `git tag -a v0.2.0 -m "M2: Movement"` and push the tag.
- **Hotfixes** (rare): branch `fix/...` from `main`, PR into `main`, then merge `main` back into `dev`.
- Never push to `main` or `dev` directly, never force-push them, never merge your own PR. GitHub Pro would enforce this but costs money, so the project settings deny these commands instead.
- Commit messages: imperative and short (`Add dodge frame data`). Commits authored as `SR` (set in this repo's local git config).
- Binary assets go through Git LFS (see `.gitattributes`). Free quota is 10 GiB storage and 10 GiB bandwidth per month; don't commit large source files (`.blend` working files, raw recordings) unless needed. CI checks out without LFS.
- PR body: what changed, how it maps to the task's acceptance criteria, a playtest note (what to try, what should happen), screenshots when visual.
- Board: https://github.com/users/ShlomoRuckban/projects/2. Move your task's card to In Progress when you start and In Review when the PR is open; the PR body says `Closes #<issue>`. Details in `docs/plan/README.md`.

## Agents (.claude/agents)

Before opening a PR, run them in this order and fix what they find:
1. `test-runner`: builds, runs unit and scenario tests, reports failures.
2. `plan-reviewer`: checks the diff against design.md, the task's acceptance criteria and the content rule.
3. `designer`: tries to break the feature (exploits, edge cases, feel problems) against the design pillars.

After opening the PR (and after every push that answers a review):
4. `pr-reviewer`: reviews the PR on GitHub (diff, body, CI, board card) against the plan flow, the acceptance criteria and the code rules, and posts APPROVE, REQUEST CHANGES or WAITING as a PR comment. On REQUEST CHANGES, fix, push and run it again. Stop after 3 rounds that still request changes and ask SR. The task is done for the chat only on APPROVE.
