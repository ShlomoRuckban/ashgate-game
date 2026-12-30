---
name: run-milestone
description: Run an Ashgate milestone from one orchestrator chat at a time (about 10 tasks per chat; big milestones continue in a new chat). Works out which tasks can run in parallel, starts a worker per task in its own git worktree, runs the review agents on each PR, merges approved PRs into dev, and opens the release PR at the end. Stops only at SR's critical points. Use when SR says "run M2", "/run-milestone M3", or "continue the milestone".
---

# Run a milestone

You are the **orchestrator** for one milestone (the argument, for example `M2`). You coordinate. Workers write the code, the review agents judge it, and you merge what passes. SR wants to be involved only at the critical points in CLAUDE.md, "When to stop and ask SR"; don't ask SR anything else.

`gh` may not be on PATH. If `gh` fails, use `"/c/Program Files/GitHub CLI/gh.exe"`.

## Before step 0: wait for the previous milestone

SR may start this chat while another chat is still running the previous milestone (for M5, that is M4). Check that milestone's state first (`gh`, repo `ShlomoRuckban/ashgate-game`; look up its full title with `gh api repos/:owner/:repo/milestones`, for example `M4: Enemies and rooms`). Skip this section for M1 or when SR says not to wait. SR chose this wait and its limits on 2026-12-13.

- **DONE:** these three hold:
  - every issue in the previous milestone is closed;
  - a PR into `main` titled `Release <previous>` exists, open or merged;
  - no PR into `dev` from the previous run is open: no branch named for one of its tasks, and no `docs/` branch (its summary docs PR is merged).
- **PLANNED PAUSE:** "Next up" in `docs/progress.md` on `origin/dev` says a further chat of the previous milestone is still to run (a chat split). That chat needs SR to start it, so silence isn't a stall. Keep waiting, don't apply the 3-hour rule, and tell SR once, in one line, that the previous milestone is paused at a chat split.
- **STUCK:** any one of these holds:
  - the previous milestone has at least one open issue, and every one of them is parked for SR: the issue or its open PR has the label `needs-SR` or `sr-playtest`. A single labelled PR isn't enough, since the previous run keeps working on its other tasks.
  - outside a planned pause, there has been no activity for 3 hours, and this chat started waiting at least 3 hours ago. Activity is the newest of: the latest commit on `origin/dev`, the latest push to any branch of the previous milestone's tasks, the `updatedAt` of any open PR into `dev`, and the `updatedAt` of the previous milestone's open issues;
  - this chat has been waiting for 10 hours (this applies in a planned pause too).
- **Still running:** anything else. Don't start any work. On the first check only, invoke the `loop` skill, self-paced, with the prompt `/run-milestone <Mx>`; later firings only check again. Note the time of your first check, so the next firings can judge the 3-hour and 10-hour limits. Check again about every 30 minutes, with one `gh` look per check and no other work in between.

On DONE or STUCK, stop the loop, say in one line which case it was and why, and go on to step 0.

**If it was STUCK,** this run leaves the previous milestone alone:
- don't touch, merge or review its open PRs or branches;
- don't edit its entries in `docs/progress.md`;
- add a line to "Next up" saying it was left unfinished (which PR or issue, and why), so SR sees it.

Both runs edit `docs/progress.md`, so merge `origin/dev` before each push as usual.

## 0. Prepare

1. Read `CLAUDE.md`, `docs/plan/README.md`, `docs/progress.md` and the milestone's plan file. If the milestone only has an outline (M3 to M8 in `docs/plan/M3-M8-outline.md`), the first task is `Mx.0`: run it alone first, since it writes the milestone file with `Depends on:` and `Gate:` lines and its "Chat split" section.
2. `git fetch origin`. Find each task's issue (`gh issue list --milestone "<milestone title>" --state all`) and its state: merged (issue closed), PR open, or not started (Todo). Pick up PRs that are already open instead of restarting their task.
3. Build the dependency graph from the `Depends on:` lines. A task is **ready** when every dependency is merged into `dev`.
4. Sync the board (see "Board cards"): every card on the board, in both repos, gets the column that matches its real state.

## Board cards

The board doesn't move cards to Done when an issue closes, and workers don't always move theirs, so the orchestrator keeps the board right. Columns follow `docs/plan/README.md`:

| State | Column |
|---|---|
| Issue closed (PR merged) | Done |
| PR open, including `needs-SR` and `sr-playtest` | In Review |
| A worker is on it, no PR yet | In Progress |
| Not started | Todo |

To move a card (project `PVT_kwHOBYGKd84BvhEw`, Status field `PVTSSF_lAHOBYGKd84BvhEwzhtg_xM`):

```bash
gh project item-list 2 --owner ShlomoRuckban --format json --limit 500   # item id = .items[].id; match .content.repository + .content.number
gh project item-edit --project-id PVT_kwHOBYGKd84BvhEw --id <item id> \
  --field-id PVTSSF_lAHOBYGKd84BvhEwzhtg_xM --single-select-option-id <option>
```

Options: Todo `65fd4559`, In Progress `41634cbf`, In Review `976e3e13`, Done `28fed0fe`. When you sync, check every card, not only this milestone's: a closed issue in any other column goes to Done. A task that is split or added gets its new issue on the board (`gh project item-add 2 --owner ShlomoRuckban --url <issue url>`).

## 1. Loop until every task is merged

**Start ready tasks.** For each ready task in this chat's part (see "Ground rules"; any ready task if the plan file has a "Parallel order" section) with no worker yet, at most 3 at a time (unless the plan file sets another limit), start a worker: an `Agent` with `subagent_type: "general-purpose"`, `isolation: "worktree"`, running in the background. Move its card to In Progress yourself when you start it. Give it this brief, with the blanks filled in:

> You are implementing task <ID> (<title>, issue #<n>) in the Ashgate game repo. Read CLAUDE.md, docs/progress.md, the task in docs/plan/<file>, and only the parts of docs/design.md the task touches. Follow docs/plan/README.md steps 2 to 7: move the card to In Progress, create branch `<type>/<id>-<short-name>` from `origin/dev`, implement with tests, run `dotnet build Ashgate.sln`, `dotnet test Ashgate.sln` and the scenarios from CLAUDE.md yourself (the build, every `dotnet test` and every Godot run through `tools/run-locked.sh`, see CLAUDE.md, "Commands" (orchestrator's choice of commands); commit first, then write the build, import, unit test and scenario logs in that order to your worktree's `build/<id>/`, each through `tools/run-locked.sh`, so its start and end lines name the commit it ran on; run each in the background with a timeout of 7200000 ms and `2>&1`; exit 75 means the lock wait timed out, not a test failure: report it with the owner line it printed), update docs/progress.md, push, open a PR into `dev` with `Closes #<n>` and the body CLAUDE.md asks for, and move the card to In Review. If the task's Gate is `SR playtest`, include screenshots and a precise playtest note. Don't merge, and don't run the review agents (the orchestrator does that). If the task needs a design change, money, or a content-rule call, stop and report instead of guessing. Other tasks run in parallel on other branches: touch only what your task needs. Your last lines must be: `PR <url>`, `Branch <name>`, `Worktree <absolute path>`, then any open design questions.

Workers can't start subagents, so the review agents are yours to run.

**When a worker reports back with a PR**, check that its card is in In Review (move it if not), then review it:
1. If the head has no CI run yet, start one first (see step 3). Then run `test-runner`, then `plan-reviewer`, then `designer`, telling each one the worktree path to `cd` into, the task id, the PR and the head commit; each reports the head it reviewed, and the worker doesn't push while they run. All three run again on every fix round. `test-runner` checks the worker's logs for that head and the PR's CI, and builds and tests again only when those are missing, are for another commit or show a failure (SR, 2026-12-19). A task whose files are all under `src/`, `tests/`, `docs/` or `.claude/` (or are `*.md`) skips local scenarios: CI runs them (the orchestrator's reading of SR's "engine-only"). The rules are in `.claude/agents/test-runner.md`; starting CI first, the reviewed head and the worker not pushing are orchestrator choices (2026-12-19).
2. If they find problems, send the findings to the same worker with `SendMessage` (it keeps its context) and ask it to fix, push and report again. Then repeat step 1.
3. If the PR's head commit has no CI run yet (any push after the PR opened), start one by turning the PR into a draft and back: `gh pr ready <n> --undo && gh pr ready <n>` (a `gh workflow run` run doesn't count: GitHub doesn't link it to the PR, so the merge hook still sees no check). CI doesn't run on every push; start it once per review round, not per fix commit. Then run `pr-reviewer` on the PR number. On REQUEST CHANGES, send its findings to the worker; after it pushes, start CI for the new head, then re-run `pr-reviewer`. On WAITING, run it again once CI has finished (check with `gh pr checks <n>`; don't poll in a loop, check again after your next piece of other work).
4. After 3 `pr-reviewer` rounds that still request changes: label the PR `needs-SR`, comment why, and leave that task. Keep running the others. A round whose blocking findings are all paperwork (only the PR body or `docs/progress.md`) doesn't count toward the 3: fix it and run `pr-reviewer` again (SR, 2026-12-27).
5. Post each designer "Open design question for SR" as a comment on the pinned **Decisions for SR** issue. If one is marked blocking, label the PR `needs-SR` and leave that task.

**On APPROVE:**
- If the task's Gate is `SR playtest`: label the PR `sr-playtest` and send SR one line (PR link and what to try). Treat the task as not merged until SR merges it or removes the label. Keep running the tasks that don't depend on it.
- Exception: for milestones where the plan file's "How gates work" section says so (M3, M4, M5), merge the approved gated PR like any other task and add its playtest note to the release checklist.
- Otherwise: `gh pr merge <n> --squash`. The guard hook checks the conditions; if it blocks, fix the cause and never work around the hook. Then move the task's card to Done (after every merge, the gated exception included; a PR SR merges is caught at the next sync), and check CI on `dev` (`gh run list --branch dev --limit 1`). If `dev` is red, fixing it comes before starting anything new.
- After the merge, stop the task's worker and remove its worktree and its local branches, as CLAUDE.md, "Git", "Worktrees" says (the worker's last lines name both). A gated PR that SR merges later is cleaned up at the next sync by the chat that owns the worktree (it started the worker, or the worktree was handed to it in "Next up").

**After every merge:** open PRs from other tasks may now be behind `dev` or conflict. Ask their workers to merge `origin/dev` into their branch (no rebase; force-push is denied) and push. A new head commit has no CI run and means `pr-reviewer` has to run again before merging: start CI for it (`gh pr ready <n> --undo && gh pr ready <n>`) first. Then start the tasks this merge made ready.

**Splits:** if a worker says its task is too big, it records the split in the plan file (`M2.2a`, `M2.2b`) and creates the issues. Add the new tasks to the graph.

## 2. Release

When every task is merged (gated ones by SR):
1. Make sure `dev` CI is green.
2. Open the release PR `dev` → `main` titled `Release <Mx>: <name>`, with what the milestone delivered and a full playtest checklist built from the tasks' playtest notes. Label it `needs-SR`.
3. Update `docs/progress.md` with a short milestone summary and set "Next up" to the next milestone, in a small `docs/` PR into `dev` that you review and merge like a task.
4. Tell SR: the release PR link, the playtest checklist, and how many questions are open on **Decisions for SR**. Then stop. SR merges the release and tags it.

## Ground rules

- Never merge into `main`, never push to `main` or `dev`, never force-push, never bypass the merge hook.
- Stop for SR only at the points in CLAUDE.md, "When to stop and ask SR". Everything else you decide, and record the decision in the PR body or `docs/progress.md`.
- At the end of each round, send SR at most one short status line (merged, in review, blocked on SR). No other chatter.
- **One chat runs about 10 tasks at most** (one chat ran out of context after about 10 in M4). If the plan file has a "Chat split" section, work out which part you are from what is already merged, and do only that part's tasks. With no such section, or with a "Parallel order" section that replaces it, stop starting new tasks once about 10 have been started in this chat, and finish the ones in flight.
- **At your stopping point** (or earlier if context gets long: one automatic compaction already counts; see "Long chats" in CLAUDE.md):
  - Let in-flight workers push, then stop them.
  - Remove the worktrees of this chat's workers whose PRs are merged (CLAUDE.md, "Git", "Worktrees"). Keep the ones with an open PR and list their paths in "Next up": that hands them to the next chat, which removes them when they merge.
  - Make sure `dev` CI is green.
  - Sync the board again (see "Board cards").
  - Write the state into `docs/progress.md` in a small `docs/` PR, reviewed and merged like a task: "Next up" lists the open PRs and their state, and the next chat's tasks.
  - Open the new chat yourself with `/run-milestone <Mx>` and tell SR its link (SR, 2026-12-22). Step 0 picks the work up from there.
