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
2. Creates a branch `m2.1-short-name` from `main`.
3. Implements the task, with tests for every rule that lives in `Ashgate.Combat`.
4. Runs the **test-runner** agent, then the **plan-reviewer** and **designer** agents, and fixes what they find.
5. Updates `docs/progress.md` (status, decisions, anything the next chat must know).
6. Opens a PR with a playtest note and stops.

SR reviews, playtests and merges. The next chat starts from the updated `main`.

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
