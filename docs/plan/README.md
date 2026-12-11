# Plan: how the work is split

The work is cut so that **one task = one chat = one PR**. A chat never has to remember an earlier chat: everything it needs is in the repo.

## Files

- [`../design.md`](../design.md): what we're building (source of truth).
- `M1-*.md` to `M8-*.md`: one file per milestone. Each lists its goal, its tasks, and acceptance criteria per task.
- [`../progress.md`](../progress.md): the running log. Which task is done, which is next, decisions made along the way, open questions.
- [`../adr/`](../adr/): decision records for choices that change how the code is built.

## Starting a chat

Paste this (fill in the task id):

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
8. Runs the **pr-reviewer** agent on the PR. It posts its verdict as a PR comment. On REQUEST CHANGES the chat fixes, pushes and runs it again; on WAITING it re-runs once CI finishes. After 3 rounds that still request changes, the chat stops and asks SR. On APPROVE the chat stops.

The pr-reviewer verdict replaces SR's code review. SR reads the verdict and the playtest note, playtests, and squash-merges into `dev`. Because `dev` is the default branch, merging closes the issue and the card moves to **Done**. The next chat starts from the updated `dev`.

## Releases

When every task of a milestone is merged into `dev`, a chat (or SR) opens a release PR `dev` → `main` titled `Release M2: Movement`, with a summary of what the milestone delivered and a full playtest checklist. SR merges it with a merge commit, and `main` is tagged `v0.2.0`. `main` therefore always holds the last finished milestone.

## Board

The plan is mirrored as issues on the **Ashgate** GitHub project: https://github.com/users/ShlomoRuckban/projects/2

- One issue per task, titled with its task id (`M2.3 Dodge with invulnerability frames`), grouped by GitHub milestones M1 to M8. M7 backend tasks live in `ashgate-backend`; everything else in `ashgate-game`.
- Columns: **Todo**, **In Progress** (a chat is working on it), **In Review** (PR open for SR), **Done** (merged).
- The plan files stay the source of truth. When a chat splits or refines a task (`M3.2a`, `Mx.0`), it updates the plan file **and** creates, edits or closes the matching issues so the board matches.
- Moving a card from the command line: `gh project item-edit` with the project's Status field. Find the ids with `gh project item-list 2 --owner ShlomoRuckban --format json` and `gh project field-list 2 --owner ShlomoRuckban --format json`.

## Sizing rule

A task should be finishable in one chat: roughly one feature, a few hundred lines of real change, testable on its own. If a task turns out bigger, the chat splits it, records the remainder as new task ids in the milestone file (`M3.2a`, `M3.2b`), and finishes the first part.

## Milestones

| # | Milestone | Playable result |
|---|---|---|
| M1 | Setup | Empty project builds, tests run, CI green |
| M2 | Movement | Run, jump, dodge with invulnerability, camera, cheat console |
| M3 | Combat core | Click combos, hit-stop, launches and juggles, guard, down attack on a training dummy |
| M4 | Enemies and rooms | A dungeon room with enemies, telegraphs and sealed gates |
| M5 | Skills | Sequences, skillbar 1–9, skill tree, Wrath |
| M6 | Loot | Drops, pickup race, gear enhancement, rune board |
| M7 | Backend | Accounts, roles, characters and progress on the server |
| M8 | Online | Town server, parties, chat, dungeon instances |

Milestone files for M3 to M8 are outlines. The first chat of each milestone refines that milestone's tasks against what was actually built, as task `Mx.0`.
