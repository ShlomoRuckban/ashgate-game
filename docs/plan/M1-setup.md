# M1: Setup

Goal: an empty but real project. It builds, tests run locally and on CI, and the workflow (agents, plan, progress log) is in place.

## M1.1: Repos and scaffold (done in the setup chat)

- `ashgate-game`: Godot 4.8 .NET project, `Ashgate.Combat` library and its xUnit tests, solution, Git LFS rules, `.gitignore`, CI workflow, `CLAUDE.md`, agents, design doc, plan, provenance file.
- `ashgate-backend`: ASP.NET Core skeleton with a health endpoint and a test, CI, `CLAUDE.md`, docs.
- Both repos private on GitHub, commits authored as `SR`.

Acceptance:
- `dotnet build Ashgate.sln` and `dotnet test Ashgate.sln` pass.
- Godot runs the project headless and prints `Ashgate boot OK`.
- CI is green on `main` in both repos.

## M1.2: Headless test harness

Depends on: none  
Gate: none

Goal: the test-runner agent can check gameplay without a human.

- A scenario runner in the game: launch with `-- --scenario <name>` to load a test scene, feed scripted input frame by frame, assert on game state, and exit with code 0 (pass) or 1 (fail).
- A screenshot mode: `-- --scenario <name> --screenshot <path>` renders, saves PNGs at marked frames, then exits. This is used for playtest notes in PRs.
- One sample scenario that passes (the boot scene loads, the frame count advances).
- CI runs the scenarios headless after the unit tests (Godot downloaded and cached in the workflow).

Acceptance:
- `scenario boot` passes locally and on CI.
- A deliberately failing scenario returns exit code 1 (checked once, then removed or kept as a skipped self-test).
- `CLAUDE.md` documents how to write and run a scenario.

## M1.3: Placeholder art kit

Depends on: none  
Gate: none

Goal: the next milestones have something to look at, without committing to final art.

- A greybox kit: capsule character, a weapon shape, floor and wall tiles, and a training dummy, built from Godot primitives in text scenes (no binary assets yet).
- Basic lighting and environment preset (dark, torch-lit) as a reusable scene.
- `PROVENANCE.md` updated (all Godot primitives, no third-party assets yet).

Acceptance:
- A test room scene shows the character capsule in a lit greybox room.
- Screenshot attached to the PR.
