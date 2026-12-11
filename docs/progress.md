# Progress log

Newest entry on top. Every chat adds an entry before it opens its PR.

## Next up

- **M2: Movement** (see `plan/M2-movement.md`). Run with `/run-milestone M2`. M2.5 (#59) and M2.1 (#60) merged; M2.4 in review; M2.2 in progress; M2.3 after M2.2.
- The `Release M1: Setup` PR (`dev` → `main`) waits for SR's playtest and merge, then the `v0.1.0` tag.
- M2.2 handoff notes from the M1.3 review are on issue #5 (ceiling blocker, facing cue, ledge tile); questions for SR are on #52.

## 2026-12-12: M2.4 Dev cheat console

- `DevConsole` (`scripts/Dev/`), debug builds only: the key left of 1 (InputMap action `dev_console`, physical key, added at runtime so it is not in the bindings file) opens a panel at the top with a log and a text field; the same key or Esc closes it. It lives under a new `DevTools` autoload, so it exists in every scene. Commands: `help [command]`, `teleport <x> <y> <z>`, `god [on|off]`, `timescale [scale]` (0.1 to 4, true slow/fast motion, see below), `spawn_dummy [x y z]` (`scenes/kit/TrainingDummy.tscn`, default 3 m in front of the player), `hitboxes [on|off]`. Log capped at 200 lines. While any cheat is not at its default (time scale not 1, god mode on, hitboxes on), a yellow `CHEATS: ...` tag sits in the bottom-left corner, console open or not.
- `timescale` is true slow motion: it sets `Engine.PhysicsTicksPerSecond` to round(base x scale) and `Engine.TimeScale` to ticks / base, so every tick is still 1/base s of game time and tick-counted rules (input buffer, sequence gap, `GetPhysicsFrames` stamps, later frame data) slow down too. `Engine.TimeScale` alone only scales each tick's delta, not the tick count (the designer measured 120 ticks in 2 s at scale 1, 0.25 and 4). The base rate comes from the project setting `physics/common/physics_ticks_per_second` (`GameTime.BaseTicksPerSecond`, fallback 60); `PlayerInput` now uses it too, so a scene loaded in slow motion still gets 18-tick windows. `timescale 1` restores both. Measured live with a temporary probe (removed), headless, 2 s wall time each: scale 1 gave 125 ticks in 2.01 s (60/s plus start-up catch-up), 0.25 gave 30 ticks (15/s) and 4 gave 482 ticks (240/s), delta 0.01667 every time.
- Registry: `src/Ashgate.Combat/Commands/` (engine-free, unit-tested): `CommandRegistry.Execute(line)` is the one entry point; it splits the line (double quotes group words), finds the command, asks `Gate` (null = allowed, otherwise the refusal text; allows everything now), then runs it. Bad input, refusals and exceptions inside commands come back as error results, never throws. M8 puts role checks in `Gate`.
- Compiled out of release exports: `DevConsole`, `DevCheats`, `HitboxOverlay` and the scenario files are under `#if DEBUG`; `DevTools` stays as an empty autoload in release. Checked with a local `--export-release`: the release `Ashgate.dll` has no `DevConsole`, `DevCheats` or `HitboxOverlay` names (the debug one has them), its `--list-scenarios` has no `dev_console` while the editor build lists it, and the release build still boots and passes `input_commands`.
- `PlayerInput` gate: new `Enabled` property, which the console turns off for every `PlayerInput` (group `PlayerInput.Group`) while it is open, including one in a scene loaded while it is open. Input also reads as nothing while a `LineEdit`/`TextEdit` has keyboard focus (the console field, later chat). `Active` says whether the last tick read keys. Proved red-first: with the gate bypassed, the scenario fails at "with the console open, D gives no move".
- Player hookup without the controller: the console finds the player as the first node in group `IDevCheatTarget.PlayerGroup` (`"player"`). `IDevCheatTarget` (`scripts/Dev/`, not debug-only, so gameplay code can use it in release) has `GodMode` and `TeleportTo(Vector3)`. A player node that doesn't implement it still teleports (position set, `CharacterBody3D` velocity zeroed) but `god` says it has no god mode. With no player, `teleport`, `god` and `spawn_dummy` without a position say "No player in this scene."
- Decision: `hitboxes` draws its own wireframe overlay (line surfaces of each `CollisionShape3D`'s debug mesh, no depth test; area shapes orange, bodies cyan), including shapes added while it is on, instead of `SceneTree.DebugCollisionsHint`. It is under our control at runtime and scenarios can count what it draws.
- Scenario `dev_console` (TestRoom, `#if DEBUG`): toggle opens and focuses the field; console open, D and Space give no move, press or buffered command; a line submitted through the text field's `text_submitted` signal sets the time scale; no-player messages; a stand-in player (`DevCheatTestPlayer`) is teleported, god mode flips, dummies spawn at a position and in front of the player; hitboxes cover every shape, also a late one, and are removed; closing gives the keys back; `timescale 0.5` halves the tick rate with 1/60 s per tick and a new `PlayerInput` still gets 18-tick windows; the corner tag follows each cheat. The slow-motion checks run inside one frame, because the scenario harness needs one tick per rendered frame (`--fixed-fps 60`). Red-first: each new check failed on the code before its fix. Screenshot: `docs/screenshots/m2.4-dev-console.png`.
- For M2.2: put the player character in group `IDevCheatTarget.PlayerGroup` and implement `IDevCheatTarget` (`TeleportTo` should also reset its movement state). Camera code that reads input directly (mouse-look, zoom) should also stop while a text field has focus; `PlayerInput.Active` or the same focus check works. The console shows the mouse cursor while open and restores the previous mouse mode on close.
- For M3: god mode is only a flag until there is damage; damage code should skip a target whose `GodMode` is true. On the server (M8) god mode must be decided server-side like any other damage rule.
- Any scenario that uses the console must be under `#if DEBUG` (scenarios ship in release exports).
- Not done: command history (up arrow), autocomplete. `timescale 4` runs 240 ticks per real second, so on a machine below about 30 fps it may hit Godot's max physics steps per frame (default 8) and run slower than asked (estimate, unmeasured). A scenario can't run frames in slow motion: with `--fixed-fps 60` the runner's tick/frame check fails.
- For M3: `hitboxes` draws disabled `CollisionShape3D`s and non-monitoring `Area3D`s the same as active ones, and caches wireframes per `Shape3D`, so a resized shape keeps its old outline. Overlays copied by `Node.Duplicate()` are never tracked or cleaned up.
- For the system menu and chat tasks: closing the console with Esc (bound to `system_menu`) or submitting with Enter (bound to `chat`) also shows as just pressed to polling code on that tick. Those systems must check `PlayerInput.Active` or the console.
- For M8: `CommandRegistry.Gate` gets only the command, not the caller or the arguments. Role checks will need to widen it.
- For M2.2: `TrainingDummy` has no collision. `spawn_dummy` uses the player's origin Y (feet) and the player root's -Z for facing.
- The console turns `PlayerInput.Enabled` back on when it closes, even if something else had turned it off. Fine while the console is its only caller.
- `dotnet build Ashgate.sln -c ExportRelease` fails because the .sln has no `ExportRelease` configuration. Godot builds `Ashgate.csproj` directly, so exports are fine; check the release compile with `dotnet build Ashgate.csproj -c ExportRelease`.
- Agents: test-runner PASS at `ecf4f8a` (incl. the release export check). plan-reviewer READY (notes: `Gate` lacks the caller for M8, `Enabled` had no caller, dev-tool limits as constants are fine). designer: the `timescale` blocker, console-open disabling `PlayerInput` and the corner tag are fixed in the commit after `ecf4f8a`; the rest is recorded above as handoffs.

## 2026-12-12: M2.1 Input layer and rebindable keys

- Every action in the design's control table is an InputMap action (names in `scripts/Controls/InputActions.cs`). Default keys live in `config/input_bindings.json`; the `InputBindings` autoload loads them at startup, then lays the player's `user://input_bindings.json` (same format) over them per action. A bad player entry logs a warning and keeps the default; a problem in the shipped file is an error. Keys bind by physical keycode (WASD stays put on AZERTY). Scenarios ignore the player file. No rebinding UI yet.
- Engine-free input rules in `src/Ashgate.Combat/Input/`: `CommandTranslator` (raw button state → `InputFrame` of tick-stamped `InputCommand`s with the direction held at press time), `InputBuffer` (press window 0.3 s = 18 ticks for `TryConsume`; a separate sequence gap, also 0.3 s, for `Chain`; `EndChain` uses the presses up once a sequence fires), `InputSequence` / `SequenceMatcher` (design notation `S+L`, `L L R`, `Jump → L → L → S+R`; `TryFire` matches and ends the chain). `TryFire` takes a `canFire` check (cooldown, MP) and fires the best allowed match; if none can fire, the buffer is untouched so the presses fall back to basic attacks. 79 unit tests.
- `PlayerInput` node (`scripts/Controls/`) is the only gameplay code that reads keys: each physics tick it builds the `InputFrame` and fills its buffer. It runs right after the scenario runner and before every gameplay node. `scenes/TestRoom.tscn` has one; M2.2's player should read `Frame` / `Buffer` from it.
- Scenarios: `input_bindings` (every default key, player override and fallback rules, broken files), `input_commands` (presses become commands, sub-frame taps, held state, buffer expiry, a sequence matched from the buffer).
- Decisions: timestamps are physics ticks (`Engine.GetPhysicsFrames()`), never wall-clock. Move is camera-relative intent, X right and Y forward (M2.2 maps it to world space). Direction = dominant axis with a 0.3 deadzone; an exact diagonal counts as forward/back so `S+LMB` still works while strafing. Same-tick presses are ordered Jump, Dodge, Guard, DownAttack, AttackLeft, AttackRight, skills. Dodge fires on the Shift press with the direction held at that moment; none held = backstep.
- Sequence rules chosen: each step must follow the previous within the sequence gap (`PlayerInput.SequenceGapSeconds`, its own knob, 0.3 s like the press buffer, at least 1 tick or it falls back to the default with a warning; the whole sequence may be longer); the last step's age is checked against the press window; once a sequence fires, all buffered presses are consumed and the next chain starts fresh, so the same presses can't fire it twice or also count as a buffered basic attack; the last step must be the newest press; any other press in between (dodge, guard, skill key) breaks it; a step without a direction accepts any direction (`N+L` means none held). When several match: longest wins, then more required directions, then the first registered. Two entries can't share a sequence or an id.
- For M5: sequence steps don't know air state yet ("Jump + LMB = aerial" needs the character's state, not input). Skill-key presses are commands (`Skill`, slot 1–9) but nothing consumes them.
- For M5: a shorter equipped sequence that is the start of a longer one ("L L" vs "L L R", "S+L" vs "S+L L R") fires first and makes the longer one unreachable. Whether to block such loadouts or delay the short skill is going to SR on #52; not implemented.
- For M5: same-tick L+R always comes out L first, so a chord can fire "L R" but never "R L".
- For M5: when the sequence gap is shorter than the press window, `EndChain` also uses up buffered presses outside the chain (for example a dodge). This matches the "a fired sequence uses up every buffered press" rule posted to SR.
- For M2.2: the camera zoom and show-cursor actions exist but aren't commands (camera and UI read them). Ctrl-held clicks still produce attack commands; decide there whether the cursor mode should block them.
- For M2.2: `InputFrame.Move` is camera-relative and carries no camera yaw. Add the yaw at press time so a server can turn commands into world directions.
- For M2.2/M3 (moved from the M1.2 entry): the scenario harness only presses InputMap actions. Mouse position/aim and analog axes need new step kinds before the first combat scenario.
- For M2.3: direction is read only on the press tick, so Shift one tick before D gives a backstep. Consider a small tunable lenience (~3-4 ticks) that rewrites an unconsumed dodge/attack's direction. `TryConsume` takes the oldest press first, one kind per call; decide the priority (dodge before attack, or newest wins) when the character becomes free.
- For M2.4: `PlayerInput` reads the `Input` singleton, so typing in the console would drive the character. Give `PlayerInput` an enabled gate that UI focus turns off.
- For M3: stamps use `Engine.GetPhysicsFrames()`. If hit-stop freezes the character while ticks keep counting, buffered presses expire during hit-stop. Consider a per-character gameplay tick.
- Export: `config/input_bindings.json` is a recognised resource, so the `all_resources` Windows preset ships it. Checked after merging M2.5: a local release export boots, and its `Ashgate.console.exe -- --scenario input_bindings` and `input_commands` both pass.
- Agents: test-runner PASS at `a1bfad5` and `512297f`. plan-reviewer round 1: move the M1.2 mouse/aim note here (done) and post decisions to #52 (done by the orchestrator); round 2: no code findings. designer round 1: sequence consume and a separate sequence gap (fixed in `512297f`); direction lenience, hit-stop clock, console typing and camera yaw recorded above as handoffs. designer round 2: `canFire` fallback, last-step age against the press window, gap of at least 1 tick, an `EndChain` test with a full buffer, and the M5 notes above (fixed in the commit after `512297f`).

## 2026-12-12: M2.5 Playable Windows build

- `export_presets.cfg`: one `Windows Desktop` preset, x86_64, release export (`ExportRelease`, so `DEBUG` is not defined). Output: `Ashgate.exe`, `Ashgate.console.exe` (console wrapper always exported, for logs) and `data_Ashgate_windows_x86_64/` (.NET assemblies). PCK embedded in the exe. About 184 MB unpacked, 77 MB zipped.
- `.github/workflows/windows-build.yml` on `ubuntu-latest`: runs on PRs into `main`, `workflow_dispatch` and `v0.*` tags. Caches the editor (same key as `ci.yml`) and only the three Windows release files from the official templates `.tpz` (~105 MB instead of 1.2 GB). Uploads the build folder as artifact `Ashgate-<sha>-windows` (the PR head commit on PRs; 7-day retention, 500 MB free artifact storage on a private repo); on a tag, a separate `release` job (the only one with `contents: write`) attaches `Ashgate-<tag>-windows.zip` to a GitHub Release. The export fails if the Godot import or export log has `ERROR:` or `SCRIPT ERROR`. How to export locally, cache scope and the SmartScreen warning: CLAUDE.md, "Windows build".
- Verified: a local export run with `--headless --quit-after 30` prints `Ashgate boot OK`, exit 0. Two CI runs on this branch: 48889791581 (cold template cache, about 1.5 minutes) and 48890264176 (cache hit, about 1 minute, no `ERROR` lines in the log). The artifact `Ashgate-8590b26-windows` from run 48890264176, downloaded and run on Windows with `Ashgate.console.exe --headless --quit-after 30`, prints `Ashgate boot OK`, exit 0. Since `workflow_dispatch` only works once the file is on the default branch, the branch got a temporary push trigger for those runs, removed before the PR. The log check was added after them: its grep fails on run 48889791581's import log (a known `ERROR:` line) and passes on run 48890264176's import and export logs.
- Decision: the `ScenarioRunner` autoload and scenarios stay in release exports (they do nothing without `-- --scenario`, and let us run scenarios against a shipped build).
- Decision: the export job pulls LFS files except `docs/**`, so future art is real in the zip, not pointers. Only rare runs, so the LFS bandwidth cost is small.
- For M2.4: put the cheat console under `#if DEBUG`; it is then compiled out of the zip and still there in the editor. Nothing to strip yet. Scenarios ship in release exports, so a scenario that uses the console must itself be under `#if DEBUG`, or the `ExportRelease` compile breaks.
- `workflow_dispatch` (`gh workflow run windows-build.yml --ref <branch>`) works only after this PR is in `dev`. The final workflow file (log check, head-SHA name, separate `release` job) has not run in CI yet; the first run is `gh workflow run windows-build.yml --ref dev` right after merge. The `release` job only runs on a `v0.*` tag, so it is first exercised at the `v0.2.0` tag.
- Agents: test-runner PASS twice (at 7bcfac9 and f4ec251; the second also parsed the YAML, ran `bash -n` on each run block, and proved the log check red on a real `push_error` log). plan-reviewer READY twice; its first-round points were the run-citation note and posting the scenario-runner decision to Decisions for SR (the orchestrator does that). designer: no blockers. Its points 1-4 and 7-8 were fixed in f4ec251 (empty-window and SmartScreen notes, log error check, head-SHA artifact name, cache scope docs, M2.4 handoff). LFS caching (5) is deferred, the scenario runner shipping (6) is recorded as a decision above, and the on-screen version label goes to Decisions for SR. The designer was not re-run after f4ec251 because that commit has no gameplay code. pr-reviewer round 1 asked for this agents note, the Next up line, and least-privilege `contents: write` (now only on the tag-only `release` job).

## 2026-12-12: M1 Setup complete

- M1.1 scaffold, M1.2 headless scenario harness (#54) and M1.3 greybox art kit with a torch-lit test room (#56) are all in `dev`. CI runs build, unit tests and 4 scenarios on `ubuntu-latest`.
- Workflow added along the way: hands-off merges into `dev` guarded by `.claude/hooks/guard-merge.py`, the `pr-reviewer` agent, and the no-AI-attribution rule (#55).

## 2026-12-12: M1.3 Placeholder art kit

- Greybox kit in `scenes/kit/`, all Godot primitives in text scenes: `Character` (1.8 m capsule, origin at the feet, facing -Z, a visor marks the front, `WeaponSocket` holding `Greatsword`), `Greatsword`, `TrainingDummy`, `FloorTile` / `FloorTileAlt` (2 x 2 m, top at y = 0, checkerboard), `WallTile` (2 x 3 m), `Pillar`, `Torch` (warm `OmniLight3D` with shadows), and `Lighting` (dark `WorldEnvironment` plus a faint cool moonlight). Flat materials in `scenes/kit/materials/`.
- `scenes/TestRoom.tscn`: a closed 10 x 10 m room with four torches, the character at the origin, the dummy 3 m ahead, and a fixed camera behind the character.
- Scenario `test_room` checks the capsule, sword, dummy, environment, a torch in range of the character, the camera seeing the character, a floor under the character and walls on all four sides (raycasts). Screenshot: `docs/screenshots/m1.3-test-room.png` (LFS; `docs/screenshots/.gdignore` keeps Godot from importing it, since CI checks out LFS pointers).
- For M2.2: `Character` is visual only (`Node3D` root, no collision); wrap or reparent it under the `CharacterBody3D`. Floor, wall and pillar tiles are `StaticBody3D` with box collision. The room camera is a fixed placeholder for the screenshot, not the game camera.
- For M2.4/M3: `TrainingDummy` is visual only: no collision and no hit area yet.
- For M2.2: the floor is 25 separate box colliders edge to edge, so a sliding capsule may catch on the seams. Either use one floor collider (tiles visual only) or prove the seams are harmless with a walk-across-seams scenario.
- For M2.2: the placeholder camera sits straight behind the character, so the capsule hides a target 3 m ahead. The real camera should keep a target in front visible (for example an over-the-shoulder offset).
- No torch flicker yet; add it with the mood/art work if wanted (it must use `delta`, not wall-clock time).

## 2026-12-11: No AI attribution in commits or PRs

- Commits carry no `Co-Authored-By` or other AI attribution trailer, and PR bodies no attribution line (CLAUDE.md, "Git" and "Merging"). The blank squash message is not enough: GitHub copies `Co-Authored-By` trailers from a PR's commits into the squash commit.
- `.claude/hooks/guard-merge.py` blocks the merge when a PR commit, the PR body or the merge command has one; `pr-reviewer` treats it as blocking.
- The M1.2 squash commit on `dev` had such a trailer. At SR's request `dev` was rewritten once to drop it (same tree, now `8299340`).

## 2026-12-11: M1.2 Headless test harness

- `ScenarioRunner` autoload (`scripts/Testing/`): `-- --scenario <name>` loads the scenario's scene, plays a frame-indexed timeline (input, checks, screenshots) and exits 0/1. `--screenshot <dir>` saves PNGs at marked frames (needs a window). `--list-scenarios` lists them. How to write and run one: "Scenarios" in `CLAUDE.md`.
- Scenarios: `boot` (Main loads, physics frames advance), `selftest_input` (scripted presses behave like real ones), `selftest_fail` (must exit 1; kept as a self-test).
- Any engine or script error logged during a scenario fails it (a `Logger` added via `OS.AddLogger`); the RNG is seeded; scenario names must be unique. `tools/run-scenarios.sh` runs each scenario in its own Godot process and also requires the runner's PASS line. CI runs it after the unit tests, with Godot 4.8 .NET for Linux downloaded once and cached.
- Decisions: scripted input goes through `Input.ParseInputEvent` one tick early, so on frame N gameplay sees "pressed" and "just pressed" together, like a real key (`Input.ActionPress` in 4.8 sets "just pressed" a tick late). This needs exactly one physics tick per rendered frame, so scenarios run with `--fixed-fps 60` and the runner fails if ticks and frames drift apart.
- Screenshots are also taken one tick early, so `Screenshot(N)` shows what `Check(N)` sees.
- Open for M2.1: the harness only presses InputMap actions. Mouse position/aim and analog axes need new step kinds before the first combat scenario. (Moved to the M2.1 entry as a note for M2.2/M3.)
- For M2.5: the `ScenarioRunner` autoload and the scenarios ship in every build, so `-- --scenario` also works in exported zips. Decide there whether to strip them from release exports.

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
