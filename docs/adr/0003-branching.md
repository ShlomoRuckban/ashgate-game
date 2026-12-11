# 0003: dev integration branch, milestone releases to main

Date: 2026-12-11. Status: accepted.

## Decision

- `dev` is the default branch and the integration branch. Every task branches from `dev` as `<type>/<task-id>-<short-name>` and returns through a squash-merged PR.
- `main` only receives milestone releases: a PR `dev` → `main` with a merge commit, then a tag `v0.<milestone>.0`.
- Hotfixes branch from `main` and are merged back into `dev`.
- `dev` is the default branch so that `Closes #N` in task PRs closes issues and moves board cards when merged.

## Why

`main` always holds the last finished, playtested milestone (something friends can be given), while work in progress collects on `dev`. Squash merges keep one commit per task, which makes each task easy to find and revert.

## Consequences

Branch protection rulesets need GitHub Pro on private repos, which costs money, so the rules are enforced by the Claude project settings (deny pushes to `main`/`dev`, deny `gh pr merge`) and by SR being the only one who merges.
