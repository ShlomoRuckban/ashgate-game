# Plan: how the work is split

The work is cut so that **one task = one chat = one PR**. A chat never has to remember an earlier chat: everything it needs is in the repo.

## Files

- [`../design.md`](../design.md): what we're building (source of truth).
- `M1-*.md` to `M8-*.md`: one file per milestone. Each lists its goal, its tasks, and acceptance criteria per task.
- [`../progress.md`](../progress.md): the running log. Which task is done, which is next, decisions made along the way, open questions.
- [`../adr/`](../adr/): decision records for choices that change how the code is built.

## Running a milestone (the usual way)

Start one chat and type `/run-milestone M2`. That chat is the **orchestrator** (about 10 tasks per chat; a bigger milestone continues in a new chat, see "Task fields"): it works out which tasks can run at the same time from their `Depends on:` lines, starts a worker for each ready task in its own git worktree, runs the review agents on each PR, merges the approved ones, starts the tasks they unblocked, and at the end opens the release PR. It stops only at the points in CLAUDE.md, "When to stop and ask SR". Details in `.claude/skills/run-milestone/SKILL.md`.

## Starting a single task

To run one task by hand, paste this (fill in the task id):

```
Work on task M2.1 in ashgate-game. Read CLAUDE.md, docs/progress.md and the
task in docs/plan/ first.
```

The chat then:

1. Reads `CLAUDE.md`, `docs/progress.md`, its milestone file, and only the parts of `docs/design.md` the task touches.
2. Moves the task's card to **In Progress** on the board.
3. Updates `dev` (`git switch dev && git pull`) and creates the task branch from it, for example `feat/m2.1-input-layer` (types: feat, fix, docs, chore, test, refactor).
4. Implements the task, with tests for every rule that lives in `Ashgate.Combat`.
5. Runs the **test-runner** agent, then the **plan-reviewer** and **designer** agents, and fixes what they find.
6. Updates `docs/progress.md` (status, decisions, anything the next chat must know).
7. Opens a PR **into `dev`** whose body contains `Closes #<issue>` and moves the card to **In Review**.
8. If the PR's head commit has no CI run (a push after the PR opened), starts one by turning the PR into a draft and back (`gh pr ready <n> --undo && gh pr ready <n>`); CI runs on its own only when a PR opens or is marked ready, and after merges into `dev`. A `gh workflow run` run isn't linked to the PR and doesn't count. Then runs the **pr-reviewer** agent on the PR. It posts its verdict as a PR comment. On REQUEST CHANGES the chat fixes, pushes and runs it again; on WAITING it re-runs once CI finishes. After 3 rounds that still request changes, the chat labels the PR `needs-SR` and stops. A round whose blocking findings are all paperwork (only the PR body or `docs/progress.md`) doesn't count toward the 3: the chat fixes it and runs `pr-reviewer` again (SR, 2026-12-27).
9. On APPROVE: if the task says `Gate: SR playtest`, the chat labels the PR `sr-playtest` and stops; SR playtests and merges. Otherwise the chat squash-merges it into `dev` itself (CLAUDE.md, "Merging"; a hook enforces the conditions) and checks that `dev` stays green.
   - M3 to M6 exception (SR decision, 2026-12-12; confirmed for M6 on 2026-12-18): gated M3, M4, M5 and M6 PRs are squash-merged after approval like any other task, without the `sr-playtest` label; SR playtests them together on the release PR (`plan/M3-combat.md`, "How gates work in M3"; `plan/M4-enemies-rooms.md`, "How gates work in M4"; `plan/M5-skills.md`, "How gates work in M5"; `plan/M6-loot.md`, "How gates work in M6").

Because `dev` is the default branch, merging closes the issue. The board doesn't move the card by itself: whoever merges moves it to **Done** (the `run-milestone` orchestrator does this and syncs the whole board at the start and end of each chat). The next task starts from the updated `dev`.

## Task fields

Every task in a milestone file has two lines under its heading:
- `Depends on:` the task ids that must be merged first (or `none`). The orchestrator runs tasks with no open dependencies in parallel.
- `Gate:` `SR playtest` when the result is mostly about feel or looks and only a human can judge it (movement, dodge, combat feel, telegraphs, boss patterns), otherwise `none`. Keep gates rare: every gate is a stop for SR.

The `Mx.0` chat that turns an outline into a milestone file fills in both lines for each task. If the milestone has more than about 10 tasks, it also adds a "Chat split" section saying which tasks each orchestrator chat runs (about 10 each, in order). Each split falls where no task of a later chat is needed by an earlier chat. The M4 orchestrator chat ran out of context after about 10 tasks.

## Releases

When every task of a milestone is merged into `dev`, the orchestrator (or any chat) opens a release PR `dev` → `main` titled `Release M2: Movement`, with a summary of what the milestone delivered and a full playtest checklist, labels it `needs-SR`, and stops. From M2.5 on, a release PR runs the Windows build workflow; the zip is an artifact on that workflow run, found from the PR's Checks tab, so the playtest is "download, unzip, play". SR playtests, merges it with a merge commit, and `main` is tagged `v0.2.0`. `main` therefore always holds the last finished milestone. This is the one merge that is always SR's.

## Board

The plan is mirrored as issues on the **Ashgate** GitHub project: https://github.com/users/ShlomoRuckban/projects/2

- One issue per task, titled with its task id (`M2.3 Dodge with invulnerability frames`), grouped by GitHub milestones M1 to M8. M7 backend tasks live in `ashgate-backend`; everything else in `ashgate-game`.
- Columns: **Todo**, **In Progress** (a chat is working on it), **In Review** (PR open, under pr-reviewer or waiting for an SR gate), **Done** (merged).
- Labels: `needs-SR` (stopped, waiting for an SR decision), `sr-playtest` (approved, waiting for SR's playtest and merge). Both block the merge hook. SR can watch just these two labels and the pinned **Decisions for SR** issue and ignore everything else.
- The plan files stay the source of truth. When a chat splits or refines a task (`M3.2a`, `Mx.0`), it updates the plan file **and** creates, edits or closes the matching issues so the board matches.
- Moving a card from the command line: `gh project item-edit` with the project's Status field. Find the ids with `gh project item-list 2 --owner ShlomoRuckban --format json` and `gh project field-list 2 --owner ShlomoRuckban --format json`.

## Sizing rule

A task should be finishable in one chat: roughly one feature, a few hundred lines of real change, testable on its own. If a task turns out bigger, the chat splits it, records the remainder as new task ids in the milestone file (`M3.2a`, `M3.2b`), and finishes the first part.

## Milestones

| # | Milestone | Playable result |
|---|---|---|
| M1 | Setup | Empty project builds, tests run, CI green |
| M2 | Movement | Run, jump, dodge with invulnerability, camera, cheat console, Windows build zip |
| M3 | Combat core | Click combos, hit-stop, launches and juggles, guard, down attack on a training dummy |
| M4 | Enemies and rooms | A dungeon room with enemies, telegraphs and sealed gates |
| M5 | Skills | Sequences, skillbar 1–9, skill tree, Wrath |
| M6 | Loot | Drops, pickup race, gear enhancement, rune board |
| M7 | Backend | Accounts, roles, characters and progress on the server |
| M8 | Online | Town server, parties, chat, dungeon instances |

Milestone files for M3 to M8 are outlines. The first chat of each milestone refines that milestone's tasks against what was actually built, as task `Mx.0`.
