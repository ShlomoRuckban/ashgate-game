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

- **Claude writes all code**, tests and docs, opens PRs, and merges task PRs into `dev` under the rules in "Merging" below.
- **The `pr-reviewer` agent does the code review** of every PR and posts its verdict as a PR comment.
- **SR is involved only at the critical points** listed in "When to stop and ask SR": feel playtests, release playtests and real decisions. SR can still read code or merge anything whenever they want.
- Never push to `main` or `dev` directly.

This hands-off setup is an experiment SR chose for this repo only (2026-12-11). If it causes trouble, SR may switch back to "SR merges every PR".

## Merging

A chat may squash-merge its own task PR into `dev` with `gh pr merge <n> --squash` when all of these hold. The hook `.claude/hooks/guard-merge.py` checks them and blocks the merge otherwise; never work around it.
- The PR targets `dev`. Releases (`dev` → `main`) and hotfixes into `main` are always merged by SR.
- CI is green on the PR's head commit. CI runs when a PR opens and after each merge into `dev`, not on every push (one run per review round). After any later push, start it once the local review round is done and before `pr-reviewer`, by turning the PR into a draft and back: `gh pr ready <n> --undo && gh pr ready <n>`. A `gh workflow run` run isn't linked to the PR, so it doesn't count.
- The latest `pr-reviewer` comment is APPROVE for the current head commit.
- The PR has neither the `needs-SR` label (waiting for an SR decision) nor `sr-playtest` (the task is gated on SR's playtest; SR merges it or removes the label).
- No commit on the PR has a `Co-Authored-By` trailer and the body has no AI attribution line (see "Git").

After merging, pull `dev` and check that CI on `dev` is green. If `dev` breaks, fixing it comes before any other task.

## When to stop and ask SR

Stop, label the PR (or issue) `needs-SR`, and say why in a comment only when:
1. The design has to change (design.md would need editing).
2. Something could cost money (money rule).
3. A content-rule question you can't settle from `docs/adr/0002`.
4. `pr-reviewer` still requests changes after 3 rounds that count. A round whose blocking findings are all paperwork (only the PR body or `docs/progress.md`) doesn't count: fix it and run `pr-reviewer` again (SR, 2026-12-27).
5. A task marked `Gate: SR playtest` in its plan file has an approved PR: label it `sr-playtest` instead, and put what to try in the PR body.
6. A milestone's release PR is ready.
7. A decision that would be expensive to undo.

Anything else: choose the option you'd recommend, record it in `docs/progress.md`, and keep going. Post non-blocking questions (including the designer's "Open design questions for SR") as a comment on the pinned **Decisions for SR** issue, one comment per question, phrased so "yes" accepts what you did. SR answers in batches; a "no" becomes a follow-up task.

## Commands

Godot (not on PATH): `D:\Dev\Tools\Godot\4.8\Godot_v4.8-stable_mono_win64\Godot_v4.8-stable_mono_win64_console.exe` (from Git Bash: `/d/Dev/Tools/Godot/4.8/Godot_v4.8-stable_mono_win64/Godot_v4.8-stable_mono_win64_console.exe`). Below, `$GODOT` means that path.

```bash
dotnet build Ashgate.sln                       # build everything
dotnet test Ashgate.sln                        # unit tests (Ashgate.Combat, Ashgate.BackendClient, Ashgate.Online)
"$GODOT" --headless --path . --import          # import assets after adding or changing them
"$GODOT" --headless --path . --quit-after 30   # smoke run; prints "Ashgate boot OK"
```

Scenario tests: see "Scenarios" below.

Town server (M8.1b, ADR 0005), from the editor build or the `Windows Server` export:

```bash
"$GODOT" --headless --path . -- --server town --config <absolute file>   # prints "Ashgate server OK <port>"; type quit to stop
"$GODOT" --headless --path . --export-release "Windows Server" build/windows-server/AshgateServer.exe
build/windows-server/AshgateServer.exe --headless -- --server town --config <absolute file>   # Ctrl+C stops it cleanly
```

Pass `--config` an absolute path: the export reads a relative one from the exe's folder, not from the folder you started it in (checked with Godot 4.8). The export on the in-memory store starts with a warning: only debug builds can add sessions to it, so every join is refused; players need `backend_url` and `key_file`.

On Windows, Ctrl+C stops a server cleanly only without Godot's console wrapper (`*.console.exe`, including `$GODOT` above): the wrapper has no Ctrl+C handler, so it exits and its job kills the server at once (checked with Godot 4.8). The `Windows Server` preset therefore exports no wrapper; stop an editor-build server with `quit`.

`AshgateServer.exe` is a GUI-subsystem program (no console wrapper; its PE header says so), so shells treat it unlike `*.console.exe`. Measured from scripts: `cmd /c` waits for it and shows its output, while PowerShell's `&` returns at once and shows none, and the server keeps running in the background (stop it with Task Manager, or start it with `--exit-with-parent <pid>`). An interactive prompt was not tried. Start it from `cmd`, or from PowerShell through `cmd /c`.

The configuration is a JSON file outside the repo, for example `{ "port": 24650, "bind_address": "127.0.0.1", "store": "memory" }`. Settings: `port` (default 24650), `bind_address` (default `127.0.0.1`, so only this PC connects; `"*"`, an IPv6 address or a full four-part IPv4 address such as `192.168.1.20` opens it to others; short forms like `127.1` are refused), `store` (`memory`, or `backend` with `backend_url` and `key_file`; with `backend_url` set and no `store` it falls back to `backend`, otherwise to `memory`), `key_file` (the path of a file holding the game-server key; a relative path is read from the configuration file's folder), the limits `max_peers` (at most 4095 minus `spare_connections`), `spare_connections`, `handshake_timeout_ticks`, `leaving_timeout_ticks`, `dead_connection_timeout_ms` (ENet's own peer timeout on every player connection of the town and its dungeons: a connection that acknowledges nothing for this long is dropped; default 10000, 1000 to 60000), the stop's `stop_flush_ticks` and `close_wait_ms`, and the saves' `save_first_resend_delay_ticks`, `save_max_resend_delay_ticks`, `save_alert_after_tries`, `save_shutdown_timeout_ticks` (how long a stop waits for the saves), `id_start_retry_ticks` (how soon a failed item id start is tried again) and `save_change_interval_ticks` (a character changed by item or skill requests is saved at most once per this many ticks, default 300), the requests' `max_requests_per_second` (per player, default 20, at most 600), the console's `console_lines_per_second` (per player, default 5, at most 600; more are refused without running), the Moderator tools' `mute_max_minutes` (the longest timed mute, default 10080, at most 525600; a mute with no time lasts until the town restarts), `server_log_file` (the town's log of chat and commands, which `logs` reads the last lines of; a relative path is read from the configuration file's folder; default `user://logs/town.log` with the backend store and none with the memory store, which keeps the lines in memory only) and `server_log_max_bytes` (the size the file is moved to `<file>.1` at, replacing the older one; default 10000000, 10000 to 1000000000), the chat's `chat_max_chars` (default 200, at most 500), `chat_lines_per_window` and `chat_window_ticks` (lines one player may send per window, default 5 per 600 ticks) and `chat_nearby_range` (whole metres a nearby line reaches in town, default 30, at most 1000), the trades' `trade_range` and `trade_keep_range` (whole metres to start a trade, default 5, and to keep it open, default 8 and never below the start range; at most 100), `trade_max_offer_items` (default 12, at most 50), `trade_request_timeout_ticks` (how long a request waits for an answer, default 1800, at most 36000; the prompt's countdown follows it), `trade_decline_cooldown_ticks` and `trade_prompt_cooldown_ticks` (default 600 and 300, at most 36000) and `trade_actions_per_second` (per character, default 10, at most 600), the parties' `party_max_members` (default 4, 2 to 8) and `party_invite_expiry_ticks` (how long an invite can be accepted, default 3600, at most 36000), the dungeon starts' `party_ready_check_cooldown_ticks` (how soon a leader may open another ready check, default 600, at most 36000), `party_start_countdown_ticks` (the countdown once everyone is ready, default 300, at most 3600) and `party_start_settle_ticks` (how long the launch waits for the members' saves before it cancels, default 900, at most 18000) and `party_start_handoff_ticks` (how long a launched start may take to reach its dungeon before it is cancelled, default 3600, at most 36000), the dungeons' `dungeons` (the town starts a dungeon process per start; default `true`; `false` ends every start at its countdown with "no dungeon could be started", and scenario towns get `false` unless their configuration names it), `link_port` (the town's control link for its dungeon processes, on `127.0.0.1` only, default 24649), `dungeon_first_port` and `dungeon_last_port` (the dungeons' game ports, default 24651 to 24670; neither the game port nor `link_port` may fall inside), `max_dungeons` (default 16, at most 64 and never more than the port range holds), `dungeon_start_timeout_ticks`, `dungeon_token_expiry_ticks` and `dungeon_exit_timeout_ticks` (how long a dungeon may take to report ready, a handed-off player to join it, and a dungeon to exit once told; default 1800, 3600 and 2700), `dungeon_end_timeout_ticks` (how long a dungeon keeps players after its run ended, default 36000), `dungeon_idle_return_ticks` (how long a player may give no input after a clear before the dungeon returns it to town, default 7200), `dungeon_reconnect_window_ticks` (how long a dungeon holds a dropped player for a reconnect, in all per player per run, before it saves it and lets it go as a Leave run; default 3600), `dungeon_floor_check_m` (how many whole metres below a living returning player's held pose a dungeon looks for floor; with none it comes back at the dungeon's entry, while a dead or out one stays at its pose; default 10, 1 to 100), `dungeon_route_wait_ticks` (how long a town join waits for a dungeon to send a fresh token for a character it holds, or to let go of the account's other character, before it is refused; default 600), `dungeon_relink_ticks` and `dungeon_relink_retry_ticks` (how long a dungeon whose link to the town dropped, or whose town's process exited, keeps its run and tries to link again, default 1800, and how often it tries, default 60; a restarted town waits `dungeon_relink_ticks` plus `dungeon_exit_timeout_ticks` for each dungeon its range file lists to relink, then stops it), `dungeon_link_ping_ticks` and `dungeon_link_silence_ticks` (how often the town pings each running dungeon over its control link, default 60, and how long one may send nothing before the town counts it as not answering, kills its process and gives its characters back once the process is gone, default 600; at most 18000 for the ping, and the silence limit is never below twice the ping) and `dungeon_address` (the address players are told to reach a dungeon at; empty, the default, means the address they reached the town at), `dungeon_id_range_size` and `dungeon_id_refill_percent` (item ids the town hands a dungeon at a time, default 100000, and the share of its last range a dungeon has left when it asks for the next, default 10, at most 90), `id_range_file` (the town's file of live dungeons' item id ranges, so a restarted town never issues an id a dungeon may still hold; a relative path is read from the configuration file's folder, `user://` is Godot's user folder; default `user://dungeon_id_ranges.json` with the backend store and none with the memory store; a file the town didn't write stops the start), and the joins' `max_pending_joins` (join checks in flight town-wide, default 16), `joins_per_address` and `join_window_ticks` (joins one peer address may start per window, default 10 per 600 ticks). Each missing value falls back with a printed line, an out-of-range limit is clamped with a line, and any other bad value stops the start with a message naming it. Players outside this PC need the dungeon port range (`dungeon_first_port` to `dungeon_last_port`, UDP) forwarded too, not only the town's `port`; a dungeon they can't reach sends them back to the login screen with its address and port. Never commit a configuration or key file, and keep both outside the project folder (an export would ship a `.json` found there; see "Windows build"). The client's server select screen lists the servers in `user://online.json` (`{ "servers": [ { "name": "Local server", "address": "127.0.0.1", "port": 24650 } ], "answer_timeout_ms": 10000, "join_timeout_ms": 30000, "enter_world_budget_ms": 35000, "travel_settle_ms": 60000 }`, the defaults; at most 16 servers, names cut to 32 characters; a bad entry is left out with a line, and an empty or entirely bad list falls back to the default server; an older file's top-level `address` and `port` read as that one server; until M8.2f the picked server's town receives the player's backend session token, so list only servers you run or trust; `join_timeout_ms` is how long Enter world waits for the town's join answer and the player's state, 1000 to 120000; `enter_world_budget_ms` is how long one Enter world press may take with its retries, counted from frame deltas, clamped to 1000 to 120000; `travel_settle_ms` is how long the player stays in the town or a dungeon before the next trip between them counts its legs afresh, counted in game ticks, 1000 to 600000: after 4 legs the game takes on its own (a lost connection, a routed join, a dungeon's refusal) without that or a trip of the player's own (a start, Leave run, the run's end), a town and a dungeon that keep sending the character back and forth stop at the login screen). An optional `backend_url` there points the login at another backend; without it the project setting `ashgate/backend/base_url` is used.

Several worktrees on this PC share one machine. Run every build, `dotnet test` and Godot run as `tools/run-locked.sh <command...>` (SR's shared lock, 2026-12-19; which commands use it is the orchestrator's choice): it waits for the shared lock (`D:\Dev\Ashgate\.scenario-lock`, `ASHGATE_LOCK` overrides it), clears a lock once its owner and the owner's command are both gone, and stops with an error after 60 min of waiting (`ASHGATE_LOCK_WAIT_MIN`). Its `run-locked: start` and `end` lines name the commit and the count of uncommitted files, which `test-runner` checks in a worker's logs. Waiting can take up to 60 min, so run every locked command in the background with a timeout of 7200000 ms and `2>&1` (its error lines go to stderr). Exit 75 means the wait timed out, not a test failure.

## Backend client

`src/Ashgate.BackendClient` talks to `ashgate-backend` through its contract `v1` (plan: `docs/plan/M7-backend.md`). `contract/backend-openapi-v1.json` is a copy of the backend's `contract/openapi.json`; `ContractConformanceTests` holds the client to it. Never edit the copy by hand, and never change the backend contract from this repo: ask on the backend repo instead.

```bash
tools/sync-backend-contract.sh            # refresh the copy from ashgate-backend dev (or pass a ref); commit both contract/ files
ASHGATE_BACKEND_URL=http://127.0.0.1:5290 ASHGATE_BACKEND_SERVER_KEY=<key> dotnet test tests/Ashgate.BackendClient.Tests   # live check
```

- The game boots into the login screen (`scripts/Login/`), which reaches the backend at the project setting `ashgate/backend/base_url` (an `override.cfg` next to the game can change it). Scenario runs never reach the network: they get `FakeAccountService` unless a scenario puts another service in place.
- The screens' live check is the scenario `login_live_backend`: with `ASHGATE_BACKEND_URL` set it logs in, creates, lists, deletes and logs out through the real client (run it raw, as under "Scenarios", with the variable set); without it, it only logs that it was skipped.
- The live check (`LiveBackendTests`) is skipped unless `ASHGATE_BACKEND_URL` is set. It needs a running backend with dev login on and `<key>` in its `GameServers:Keys` (backend `CLAUDE.md`, "Local setup"). Each run leaves one `live_<hex>` account behind (the backend has no account delete).

## Scenarios

Scenarios are scripted gameplay tests that run in the real game, headless. The runner is the `ScenarioRunner` autoload (`scripts/Testing/`); it does nothing in a normal run.

```bash
dotnet build Ashgate.sln && "$GODOT" --headless --path . --import   # after changing C# or assets
tools/run-scenarios.sh                    # all scenarios (also what CI runs)
tools/run-scenarios.sh boot               # only some
"$GODOT" --headless --path . --fixed-fps 60 -- --scenario boot      # one, raw: exit 0 = pass, 1 = fail
"$GODOT" --path . --fixed-fps 60 -- --scenario boot --screenshot <dir>   # also save PNGs (needs a window, no --headless)
```

`--fixed-fps 60` is required: the runner fails the scenario if physics ticks and rendered frames drift apart. Any error the engine logs during a scenario fails it, including C# exceptions in node callbacks (Godot logs those instead of crashing), and so does an `ERROR:` or `SCRIPT ERROR:` line from a server child (`ServerProcess`), unless the scenario names that one line in `ExpectedEngineError`. `tools/run-scenarios.sh` additionally requires the runner's own `PASS` line, so game code calling `Quit(0)` early doesn't count as a pass.

Writing one: add a class in `scripts/Scenarios/` deriving from `Ashgate.Testing.Scenario`. It's found by reflection, so there's nothing to register.

```csharp
public sealed class DodgeScenario : Scenario
{
    public override string Name => "dodge_iframes";
    public override string ScenePath => "res://scenes/TestRoom.tscn";   // default: Main.tscn

    public override void Build(ScenarioScript s) => s
        .Tap(10, "dodge")                                   // press on frame 10, release on 11
        .Check(14, "player is invulnerable", ctx => ctx.Get<Player>("Player").IsInvulnerable)
        .Screenshot(14, "mid_dodge")
        .End(60);
}
```

- Frame 0 is right after the scene is ready, before any gameplay physics tick. Steps on frame N see the game after N physics ticks and run before gameplay nodes' `_PhysicsProcess` for that tick. Steps on the same frame run in the order written.
- `Press`/`Release`/`Tap` use InputMap actions (from frame 1). On frame N gameplay sees the action pressed and just pressed together, exactly like a real key, and `_Input` handlers get the event.
- `Check(frame, description, predicate)` fails the scenario when false. In `At(frame, ctx => ...)`, call `ScenarioContext.Fail("why")` to fail with a message. `ctx.Get<T>(path)` finds a node under the scene root. `ctx.Measured("...")` logs a measured value that `tools/run-scenarios.sh` also prints under the scenario's PASS line (CI logs show it).
- `MouseMotion(frame, new Vector2(dx, dy))` moves the mouse by that many pixels; `_Input`/`_UnhandledInput` handlers have seen it on that frame (from frame 1). During a scenario the runner swallows real mouse motion, so the real mouse can't disturb a windowed run.
- A `Press` and `Release` on the same frame is a tap shorter than one frame: just pressed and just released are both true, `IsActionPressed` is false. Gameplay must not miss such taps.
- `Screenshot(frame, label)` saves `<dir>/<name>_<frame>_<label>.png` in screenshot mode, showing the same state a `Check` on that frame sees (from frame 1). It does nothing otherwise. It is captured when frame N - 1 is drawn, before frame N's `At` and `WaitUntil` steps run, so it never shows what those steps do (or a state a `WaitUntil` on frame N waits for): put it on the frame after, or call `ctx.Screenshot(label)` from the step. Keep screenshots out of the repo unless a PR needs one.
- To react to what the game did (key off an observed attack phase instead of a fixed frame), call `ctx.SendNextFrame(action, pressed)` or `ctx.Screenshot(label)` from an `At` step on frame N: they act like a `Press`/`Release` or `Screenshot` step on frame N + 1. A key sent while a step observes gameplay tick T is seen by gameplay on tick T + 2. Held keys are released when the scenario ends.
- The scenario passes when it reaches `End(frame)` (default: the last step's frame) with no failed step.
- Names are unique and lower_snake_case; a duplicate makes every run fail.
- Self-tests that must fail set `ExpectFailure => true`. The script expects exit code 1 and a failed check (or a timed-out wait) for them (`selftest_fail` proves failures are reported). Each one names its cause in `ExpectedFailDetail`, and each `ExpectSetupError` self-test in `ExpectedErrorDetail` (both required: the scenario list refuses a self-test without its text): a FAIL whose detail doesn't contain that text no longer reads as a failed check, so the script reports it as not as expected.
- The global RNG is seeded with `ScenarioRunner.RandomSeed` before the scene loads. Gameplay timing must use `delta` or tick counts, never wall-clock time (`Time.GetTicksMsec`): scenarios run much faster than real time.
- Every run boots `Main` first, then switches to the scenario's scene (a fresh instance, even if it is `Main.tscn`). Anything `Main` sets up globally in `_Ready` is still there when the scenario starts.
- `WaitUntil(frame, description, predicate, timeoutSeconds, setup)` holds the timeline on that frame until the predicate is true (checked every physics tick; the game runs on), for things outside the game's clock such as a server process. It fails after `timeoutSeconds` of real time; with `setup: true` it ends as an ERROR instead. `ScenarioContext.SetupError("why")` ends the scenario as an ERROR at once. An ERROR (exit code 2, `ERROR` in `tools/run-scenarios.sh`) means the setup didn't work, so nothing was tested. After a wait, frame numbers count scenario steps, not physics ticks since the scene loaded.
- Online scenarios (`scripts/Scenarios/OnlineScenarios.cs`, debug builds only) start servers with `ServerProcess.StartTown(config, out error)`: the same executable, headless, on a free localhost port, its output read through pipes into `Lines` (it never reaches the scenario's log). The runner stops every child when the scenario ends, also after a failure, and prints `stopped server pid N`; one still running afterwards prints `LEFT RUNNING` and makes the run an ERROR. The server also gets `--exit-with-parent`, so a killed test run leaves none behind. `ServerRoutines` (debug builds only) is the server's test routine hook: a scenario writes `routine <name>` to the server's standard input and reads the `[server] routine <name> ok ...` line; tasks add the routines they need. An `ERROR:` or `SCRIPT ERROR:` line from any child (server or bot) fails the scenario. Only a server's can be expected, by naming it in that server's `ExpectedEngineError`: a bot's own runner fails its routine on any engine error it logs, so a bot expected to log one must also set `MayEndEarly`.
- Bots (`scripts/Scenarios/OnlineBotScenarios.cs`, `OnlineBotRoutines.cs`): `BotProcess.Start(routine, out error, port, conditions, parentPid)` (the last three optional) starts an extra headless client, `-- --bot <routine> --connect 127.0.0.1:<port>`, which plays a `BotRoutine` (a class like a scenario, played by the same runner, found by reflection, never listed as a scenario; its lines are tagged `[bot]`). A routine reports with `Report(key, value)`; the scenario reads `bot.Report(key)` and waits with the bot scenarios' `WaitForReport` and `WaitForPass` helpers (`OnlineBotScenario`). `bot.Outcome` is `Passed` only after the routine's PASS line and exit code 0, `Failed` or `SetupError` as soon as its FAIL or ERROR line (or the runner's refusal of its arguments) is read; killed, crashed or silent is `Gone`. A FAIL read only when the scenario ends still fails it, and so does a bot without a verdict at the end: one that exited before it, or one still running that the end stops ("stopped before its routine ended"), so a scenario waits for its bots to pass; any bot, `MayEndEarly` or not, that doesn't answer the stop line within 5 s fails it too; and a bot that never reports what `WaitForReport` waits for is a setup ERROR at the timeout only until it has reported `connected` (welcomed) or `started` (a routine that connects to nothing), and a FAIL after that. A bot that fails or goes away fails its scenario, and one that couldn't set up makes it an ERROR, unless the scenario sets `bot.MayEndEarly`. A bot paces itself to real time at 60 frames a second (one physics tick per frame) and serves its connections about once a millisecond in between (`ScenarioRunner.BetweenFrames`), so a bot scenario takes real seconds; what arrives between frames reaches the session on the next tick, as in a real client. A self-test that must end as an ERROR sets `ExpectSetupError => true` (exit 2, the runner's ERROR line and no `LEFT RUNNING` line) and names its cause in `ExpectedErrorDetail` (required): an ERROR whose detail doesn't contain that text is reported as a FAIL. `NetworkConditions(delayMs, jitterMs, unreliableDropRate, seed)` adds a one-way delay and jitter to each direction of that bot's packets and drops unreliable ones (never reliable), inside its `ClientConnection` (debug builds only). A bot run is a test run (`ScenarioRunner.IsTestRun`) and never starts Steam.

## Windows build

The `Windows Desktop` preset in `export_presets.cfg` exports a release build (`Ashgate.exe`, `Ashgate.console.exe` for log output, and the `data_Ashgate_windows_x86_64/` folder; ship all three together).

```bash
dotnet build Ashgate.sln && "$GODOT" --headless --path . --import
"$GODOT" --headless --path . --export-release "Windows Desktop" build/windows/Ashgate.exe
build/windows/Ashgate.console.exe --headless --quit-after 30   # prints "Ashgate boot OK"
```

- Both presets (`Windows Desktop`, `Windows Server`) exclude `build/*`: an export packs every resource under the project, `.json` files included, so a configuration or an earlier build's files lying there would ship (seen in M8.1b). Keep server configurations and key files outside the project folder.
- Needs the official Godot 4.8 .NET export templates (free) in `%APPDATA%\Godot\export_templates\4.8.stable.mono\`: from `Godot_v4.8-stable_mono_export_templates.tpz` on the Godot GitHub release, `version.txt`, `windows_release_x86_64.exe` and `windows_release_x86_64_console.exe` are enough. `build/` is git-ignored.
- CI: `.github/workflows/windows-build.yml` (`ubuntu-latest`) runs on PRs into `main` (release PRs), by hand (`gh workflow run windows-build.yml --ref <branch>`), and on `v0.*` tags. The build is the run's `Ashgate-<sha>-windows` artifact (kept 1 day: artifact storage on a private repo has a 500 MB free quota, and a release week of 74 MB builds used it up); on a tag, `Ashgate-<tag>-windows.zip` is also attached to the GitHub Release. The job fails if the Godot import or export log has `ERROR:` or `SCRIPT ERROR`.
- Cache scope: editor and templates are cached, but a cache saved on a PR (`refs/pull/N/merge`) or a tag can't be restored by other refs. Only caches saved on the default branch (`dev`) are shared, and unused caches go after 7 days. A cold run downloads the 1.2 GB templates again. Optional warm-up before a release: `gh workflow run windows-build.yml --ref dev`.
- The exe is unsigned, so Windows SmartScreen warns on first start: "More info", then "Run anyway". Keep `data_Ashgate_windows_x86_64/` next to the exe.
- Release exports build the `ExportRelease` configuration, where `DEBUG` is not defined. Put dev-only code (the offline test room's local cheats, the hitbox overlay) under `#if DEBUG` so it is compiled out of the zip; the editor (`Debug`) still has it. The online console (`DevConsole` in online mode, M8.8a) ships in release builds on purpose: it opens only for an account whose role has a command, and it only sends lines to the server, which checks the role and runs them. `tools/check-release-console.sh` checks an export's command lists. The `ScenarioRunner` autoload stays in release builds on purpose (it does nothing without `-- --scenario`).

## Code rules

- `src/Ashgate.Combat` never references Godot. Rules, math, frame data and state machines go there, with xUnit tests. Godot code in `scripts/` is presentation and glue.
- `src/Ashgate.Online` never references Godot either: the online protocol, codec, sessions and server rules (ADR 0005), with tests in `tests/Ashgate.Online.Tests`.
- Input is turned into commands before gameplay reads it. The server will decide hits, damage and loot (M8), so don't let client-only code decide outcomes.
- Tunable values (frame data, damage, drop chances) live in data files or exported properties, not hard-coded.
- Scenes and resources stay text (`.tscn`, `.tres`). Nullable enabled; warnings are errors in libraries.
- Keep PRs small. Follow the task's acceptance criteria; don't build ahead of the plan.

## Content rule (docs/adr/0002)

- Never add AI-generated art, models, audio or music. Use human-made CC0 packs (Quaternius, KayKit, Kenney, Poly Haven, Mixamo) or Godot primitives.
- Any player-facing text you write is a placeholder. Record it in `PROVENANCE.md`.
- Every new asset gets a row in `PROVENANCE.md` in the same PR.
- Nothing copied from any other game: no names, characters, places, story, maps, UI look, music, code or assets. Genre mechanics are fine.
- Never name the game Ashgate draws its feel from, its developer, its publisher, or any other name that ties Ashgate to it, anywhere: code, docs, commit messages, branch names, PRs, issues or comments. Say "genre" or describe the mechanic instead.

## Git

- **Branches:** `main` is stable and only changes at milestone releases. `dev` is the integration branch and the repo's default. Every task starts from an up-to-date `dev` on its own branch named `<type>/<task-id>-<short-name>`, where type is `feat`, `fix`, `docs`, `chore`, `test` or `refactor` (for example `feat/m2.3-dodge-iframes`).
- **Task PRs** target `dev` and are squash-merged (one commit per task on `dev`, titled with the PR title) by the chat under "Merging" above, or by SR for gated tasks. Branches are deleted on merge automatically. To catch up with `dev`, merge `origin/dev` into your branch; never rebase a pushed branch (force-push is denied).
- **Releases:** when a milestone's tasks are all in `dev`, open a PR `dev` → `main` titled `Release M2: Movement`, merged with a merge commit (not squash). After SR merges it, tag `main` as `v0.<milestone>.0` (for example `v0.2.0`) with `git tag -a v0.2.0 -m "M2: Movement"` and push the tag.
- **Hotfixes** (rare): branch `fix/...` from `main`, PR into `main`, then merge `main` back into `dev`.
- **Worktrees** (SR, 2026-12-16): the chat that creates a worktree, itself or through an agent's `isolation: "worktree"`, keeps track of it and removes it when its work is done: once its PR is merged, or once a worktree with no PR (a throwaway build or check) is no longer needed. First check that nothing would be lost: `git status` shows no uncommitted work, and nothing is unpushed (with a merged PR, `HEAD` is the PR's head commit; with no PR, `git log origin/dev..HEAD` is empty). Then stop the agent if it is still running; if `git worktree list` shows the worktree `locked`, run `git worktree unlock <path>` (only for a worktree this chat or its agent created). Run `git worktree remove <path>`, then `git branch -D` the task branch and the agent's own `worktree-agent-<id>` branch, which `isolation: "worktree"` creates next to it (the latter only if `git log origin/dev..worktree-agent-<id>` is empty). Never touch a worktree another chat created, unless that chat handed it over in "Next up" in `docs/progress.md`. A worktree whose PR is still open, or with uncommitted or unpushed work, stays.
- Never push to `main` or `dev` directly and never force-push. Never merge into `main`. GitHub Pro would enforce this but costs money, so the project settings deny these commands and the merge hook guards `gh pr merge` instead.
- Commit messages: imperative and short (`Add dodge frame data`), with no `Co-Authored-By` or other AI attribution trailer. Commits authored as `SR` (set in this repo's local git config). Squash merges use the PR title with a blank message (repo setting), but GitHub still copies `Co-Authored-By` trailers from the PR's commits into the squash commit, so every commit on a branch must be free of them. PR bodies carry no AI attribution line either.
- Binary assets go through Git LFS (see `.gitattributes`). Free quota is 10 GiB storage and 10 GiB bandwidth per month; don't commit large source files (`.blend` working files, raw recordings) unless needed. The test CI (`ci.yml`) checks out without LFS; the Windows build workflow pulls LFS files except `docs/`.
- PR body: what changed, how it maps to the task's acceptance criteria, a playtest note (what to try, what should happen), screenshots when visual.
- Board: https://github.com/users/ShlomoRuckban/projects/2. Move your task's card to In Progress when you start and In Review when the PR is open; the PR body says `Closes #<issue>`. Details in `docs/plan/README.md`.

## Agents (.claude/agents)

Before opening a PR, run them in this order and fix what they find:
1. `test-runner`: builds, runs unit and scenario tests, reports failures.
2. `plan-reviewer`: checks the diff against design.md, the task's acceptance criteria and the content rule.
3. `designer`: tries to break the feature (exploits, edge cases, feel problems) against the design pillars.

After opening the PR (and after every push that answers a review):
4. `pr-reviewer`: reviews the PR on GitHub (diff, body, CI, board card) against the plan flow, the acceptance criteria and the code rules, and posts APPROVE, REQUEST CHANGES or WAITING as a PR comment. On REQUEST CHANGES, fix, push and run it again. Stop after 3 counted rounds that still request changes and ask SR; paperwork-only rounds don't count (see "When to stop and ask SR"). On APPROVE, merge under "Merging" (or label `sr-playtest` for gated tasks).

To run a milestone, use the `run-milestone` skill (`/run-milestone M2`). One chat runs about 10 tasks; a bigger milestone continues in a new chat with the same command.

**Long chats (SR, 2026-12-22):** when a chat gets close to its context limit (one automatic compaction already counts), stop at the next clean point (no review round half done, no worker in flight), write the state into `docs/progress.md` in a small `docs/` PR, merge it, and open the new chat yourself with the resume command. Do it before another compaction, not after.

**Parallel work (SR, 2026-12-23):** run in parallel whatever doesn't break or conflict (docs, drafting, one task's coding next to another task's test run). Test runs still go one at a time through `tools/run-locked.sh`.
