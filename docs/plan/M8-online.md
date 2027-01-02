# M8: Online

Goal: the game runs online. A player logs in, picks or creates a character and joins an always-on **town server**, where other players move around, chat reaches players nearby (or the party), parties of up to 4 form, and players trade. A party walks into the dungeon archway and the town starts a **dungeon instance** process for it; the run plays as in M4 to M6, but the server decides hits, damage, EXP and loot, and saves each player's progress, items and skills through the backend. Role-gated commands turn the dev console into GM and Moderator tools, and the client can run under Steam's free test app 480. See design.md, sections Architecture (servers, online only, hosting, login, roles), Social (town, chat, trading), Dungeons (parties of 4), Gear and loot (shared ground drops, separate chests) and Distribution (step 2: test app 480).

Refined in task M8.0 (2026-12-23) against what M2 to M7 built: the code in `src/Ashgate.Combat`, `src/Ashgate.BackendClient` and `scripts/` at `dev` 2a0d2b4, the hand-offs in `docs/progress.md` (M6 "Next up", "Hand-offs to later milestones", and the M3 to M7.4 entries they point to), ADR 0004, and the backend's contract and plan at `ashgate-backend` `dev` (M7 released there; `contract/openapi.json` with the M7.3c item endpoints, `docs/plan/M7-backend.md`, `docs/progress.md`, `docs/adr/0002-login.md`). The outline's nine tasks are split, engine-free part first where the M4 to M6 pattern fits:
- M8.1 into M8.1a (online core, engine-free), M8.1b (server process and connecting) and M8.1c (bots and network conditions for tests);
- M8.2 into M8.2a (backend client additions), M8.2b (character load and save rules), M8.2c (character store and save queue), M8.2d (login and character select), M8.2e (joining the town, verified with the player's own session) and M8.2f (verification through the backend's server check, waits for a backend addition);
- M8.3 into M8.3a (town presence), M8.3b (chat rules) and M8.3c (chat in the game);
- M8.4 into M8.4a/b; M8.5 into M8.5a (instance rules), M8.5b (the handoff), M8.5c (item id ranges for dungeons), M8.5d (leaving, drops and reconnects) and M8.5e (failed instances and relogin routing); M8.7 into M8.7a/b; M8.9 into M8.9a/b;
- M8.6 into M8.6a to M8.6j (clock and ids, players, rooms and enemies, hits, player life, skills and Wrath, run results, loot, bosses and projectiles, predicted reactions);
- M8.8 into M8.8a (role-gated commands; later split into M8.8a1 and M8.8a2), M8.8b (Moderator tools) and M8.8c (bans, waits for a backend addition);
- new: M8.10a/b, the server-decided item and skill requests (the M6 hand-off: equip, drop, split, enhance, chest opening, rune board and skill tree actions run from button handlers today).

## What M2 to M7 already built (checked in the code)

- **No networking yet.** Nothing in `scripts/` or `src/` uses `MultiplayerPeer`, ENet, RPCs or sockets. `export_presets.cfg` has one preset, `Windows Desktop`, with `dedicated_server=false`. `Main.tscn` holds the test room; the game boots straight into it (`Main._Ready` prints "Ashgate boot OK"). Scene changes go through `SceneCache.ChangeScene`.
- **Input as commands:** `PlayerInput` (Godot) turns key state into an engine-free `InputFrame` (tick, move, direction, held buttons, presses, camera yaw; `src/Ashgate.Combat/Input/`) stamped with the gameplay tick, which the player's motor (`CharacterMotor`, engine-free) and skills read. `UiInputGate` is the stacked input gate panels take.
- **Hits (ADR 0004):** Godot `Hitbox`es turn overlaps into `HitClaim`s; the engine-free `HitResolver` decides them once per physics tick and returns hit events. In solo the resolver runs locally in the `HitPipeline` autoload, which opens and ends activations (`BeginActivation`/`EndActivation`). ADR 0004 already says what M8 must do: the dungeon server runs the same code, clients send claims and receive events, the server stamps the fresh guard press from the guard command's arrival, measures the slam height in its own world, fills the knockback direction, builds every use snapshot from its own record, and replaces Godot instance ids with server entity ids.
- **Who decides what today, on the client:** `PlayerController` glue decides the shield charge's halt, pass-through and run end from local `MoveAndSlide` contacts (M5.8, M5.8b), and the ledge and enemy stops (`FloorAhead`, `EnemyAhead`); `CharacterMotor.TakeHit`'s own `HasSuperArmor` check and `ApplyHit`'s `hit.SuperArmored` both decide super armor; `DungeonRun` grants kill and run EXP, rolls and claims the reward chests (`ClaimChests`, `RunChests.ClaimAll`) and changes the scene on Return for everyone (`ReturnToTestRoom`); the run fails only when every player in the scene is out (`DungeonRun` summary comment), so a player who walks off keeps a wiped run alive; `GroundDrops` settles pick-up claims; the inventory window's `EquipSelected`, `UnequipSelected`, `SplitSelected`, `DropSelected`, `EnhanceSelected` and `OpenOldestChest`, the results panel's `RunResultsPanel.OpenChest`, and the rune board's place and remove call the engine-free rules straight from button handlers, and `RuneBoard.TryPlace`/`TryRemove` take `runActive` from the caller; `InventoryWindow.Refresh()` and `SkillWindow.Refresh()` call `SyncItems()` every rendered frame while open; `Equipment`'s level comes from `SyncItems` pushing the player's level every tick; the perfect-guard Wrath roll uses the global seeded RNG (`GD.RandRange`). A dead player's body still collides with enemies and gates (M4.6a note: a question for SR before M8).
- **Ids and clocks:** the run's roster and `RunExp` key players by node instance id (`GetInstanceId`), while `SkillSession`, `LootSession` and EXP key them by `PlayerController.PlayerId` (an exported `long`, default 1). `DungeonRun.Players()` keeps the first node per `PlayerId` and says nothing when two share one. `GroundDrop.LandedTick` takes the enemy's world tick while claims and throws use `Engine.GetPhysicsFrames()`. A skill's extra hits are numbered after its base hits and the earlier ranks' and options' extra hits, so a data change can renumber attack ids (M5.1d note).
- **Session holders:** `SkillSession` (level, tree, skillbar, MP, cooldowns, Wrath per `PlayerId`) and `LootSession` / `ItemSession` (items, equipment, rune board, pending chests, loot generators, one `ItemIdAuthority` for every player; `ItemSession.Ids` is `{ get; } = new();`, so it always starts at 1). Nothing is saved: everything is lost on quit.
- **Rooms and enemies:** `Room.Players()` and the enemies read every player in the scene, not the room's; a sealed room with no living player inside softlocks; enemy ids are per room. Enemy AI is an engine-free brain (`EnemyBrain`) driven by Godot glue; the ranged enemy's wall check and line cut are Godot raycasts.
- **Dev console** (`#if DEBUG`, so not in release zips): `CommandRegistry` (engine-free) with `Gate`, a `Func<ConsoleCommand, string?>` that sees only the command, not the caller or the arguments. Commands include `teleport`, `god`, `timescale`, `spawn_enemy`, `kill_all`, `give`, `equip`, `enhance`, `rune`, `level`, `branch`, `exp`, `loot_seed`.
- **Backend client (M7.4, `plan/M7-backend.md`):** `src/Ashgate.BackendClient` (engine-free; `Ashgate.csproj` doesn't reference it yet). `PlayerBackendClient`: dev login, logout, `GET /accounts/me`, `GET /characters`, `GET /characters/{id}`, `GET /characters/{id}/skills`; it holds the session it logged in with and can't be given an existing token. `GameServerBackendClient`: character and skill reads, `PUT /characters/{id}/progress` and `PUT /characters/{id}/skills` with the version read. Not yet in the client: character create and delete, `GET`/`PUT /characters/{id}/items`, `GET /items/next-id`. Every call returns an outcome kind, never an exception for a backend answer.
- **Backend contract `v1`** (`ashgate-backend` `dev`, M7 released): accounts and roles (Admin, Dev, Moderator, Player; `GET /accounts/me` gives the account and its role), up to 4 characters per account, progress, skill and item state per character, all three writes server-only and sharing one character `version` (409 when stale). There is **no server-side check of a player**: no session check for `GameServer` callers and no owner account id in `CharacterResponse` (first asked on `ashgate-backend` #9 by M7.4, now tracked as #29). The player endpoints `GET /accounts/me` and `GET /characters` take any caller's Bearer session, so whoever holds a player's session token can read that account and its own character list. `GET /items/next-id` gives one start value, so two servers that start from it can issue the same ids (backend M7.3c follow-up). There is no Steam login endpoint (designed in backend ADR 0002, not wired) and no ban storage.
- **Contract copy:** PR #248 (merged 2026-12-23) refreshed `contract/backend-openapi-v1.json` to the M7.3c contract, which M8.2a builds on.

## Decisions

- **Networking: ENet through Godot's `ENetMultiplayerPeer`**, as ADR 0001 expects ("replication can be done carefully in M8"); M8.1a records the choice and the network model in a new ADR 0005. Since M8.1b the peer is used directly, with no multiplayer layer on top that reads packets before the game does (ADR 0005 says why). Messages go as raw byte packets, each with its kind's channel and delivery, reliable for requests and events, unreliable ordered on their own channel for state snapshots. They are engine-free message records in a new engine-free project, `src/Ashgate.Online`, encoded by its own versioned codec (unit-tested round trips, size limits, malformed input refused). No `[Rpc]` methods and no `MultiplayerSynchronizer`/`MultiplayerSpawner`: the protocol then doesn't depend on node paths, the server's rules can be unit-tested without Godot, and the codec rejects a bad packet before any game code sees it. Cost: snapshot sending and interpolation are written by hand (they would be needed for prediction anyway); ENet adds about 10 bytes of header per packet (estimate, unmeasured). Free: ENet ships with Godot.
- **The servers are this Godot project, run headless.** The town server and the dungeon instance are the same project started with `--headless -- --server town` or `--server dungeon ...`, from the editor build in development and from a `Windows Server` export preset (`dedicated_server=true`) for SR's PC. The server therefore loads the same `.tres` data, scenes, physics and engine-free rules as the client. That settles four old hand-offs without moving data or code to a new format: `MovementTuning` and `config/dodge.tres` for the server (M2 entries), ADR 0004's "before M8 the attack data moves to a format the server can load", and the engine-free wall query for the ranged enemy (M4.3c: the server has Godot's raycasts). Cost: a headless Godot process per server; memory per process about 150 to 300 MB (estimate, unmeasured; M8.5b measures it).
- **Client and server must run the same data:** the handshake compares a data version (a hash over the shipped data files that define attack ids, items and skills) besides the protocol version, since a data change can renumber attack ids (M5.1d note) without any protocol change.
- **One view-lag number.** The supported internet round trip is 100 ms (data, estimate for friends reaching SR's PC). `ViewLagCapTicks` (data) bounds how far behind the server a client's input may be judged, sized from it: the supported round trip (6 ticks) plus the interpolation delay (6 ticks, 100 ms) plus one snapshot interval (3 ticks, 50 ms) plus a jitter margin (2 ticks), 17 ticks (about 283 ms; estimate). It sizes every latency allowance: how old a view tick or own tick may be (the clamp below), the hit hold of question 1, and the hold for ground-drop claims. The avoidability checks add only what the hold doesn't cover: under (B) the own-tick estimate tolerance (`OwnTickToleranceTicks`, 2 ticks, data, owned and tested by M8.6b), under (A) the whole cap. A tick older than the cap is clamped to the cap, one ahead of the server's tick to the server's tick; neither is refused. Tests run within it (0 and 50 ms one-way delay, and a run at the cap minus 1 tick); 100 ms one-way (200 ms round trip) is beyond the supported lag and is tested only to degrade gracefully (no errors, no stuck state; guards and pick-ups may then miss).
- **Currency:** the backend stores a `currency` per character and `ProgressRequest` requires it; the game has none, so M8.2b reads it and writes it back unchanged.
- **Everything runs locally, nothing is rented** (money rule). The backend (with its local PostgreSQL), the town server and every dungeon process run on one PC: SR's PC for real sessions, or any developer PC for tests. The town server starts dungeon processes on the same machine (`OS.CreateProcess` with the running executable), on ports from a configured range. Friends connect to that PC (question 2 says how they reach it). No VPS, cloud, domain or paid relay. CI tests run the servers inside the ubuntu runner (free minutes, `ubuntu-latest` only); M8.1c sets a ceiling on the CI time online scenarios add.
- **Server key and secrets stay out of the zip.** The server reads its configuration (port, port range, backend URL, the path of the file holding the game-server key) from a file named on its command line, with an explicit fallback for each missing value. The key file is never committed, never in an export, never logged (M7.4 hand-off).
- **Online code shares the solo code path.** The server runs today's local-authority code (`HitPipeline`, `DungeonRun`, `GroundDrops`, the engine-free rules) for every player in its scene. An online client turns those decisions off for itself and shows the server's results. Debug builds and scenarios keep the offline test room with the local authority (working assumption 1).
- **A store interface above the backend client.** Server code reads and writes characters through `ICharacterStore` (in `Ashgate.Online`), with two implementations: one over `GameServerBackendClient`, one in memory for scenarios and CI, which have no backend (M7.4 hand-off: "put a fake behind an interface above the client"). The live loop against a local backend is a recorded manual check in the PRs that touch it.
- **One holder per character.** At any moment one server process holds a character: the town keeps a lease per character, a dungeon holds the characters of its roster until it has saved them, and the town refuses or reroutes a join for a character a dungeon holds (M8.5b, M8.5d). Since two writers can't exist, a 409 the save queue can't explain by its own resend means a bug: the server stops writing that character, keeps its state in memory, and alerts (M8.2c); it never redoes from a fresh read, which could roll back or duplicate.
- **Joins are verified from the first town task** (M8.2e) with the player's own session: the client hands its session token to the town over the connection, the town calls `GET /accounts/me` and `GET /characters` with it (a `PlayerTokenClient` built from that token, M8.2a, which offers only those two reads), checks the character is the account's, takes the role, and drops the token. Cost: the town holds a player's token in memory for the length of the check (never stored, logged or sent on); a server that misused it could act as the player on the player endpoints. BE-1 (a server-side check) replaces this in M8.2f and nothing depends on it. There is no unchecked join (`trustJoins` isn't built, M8.2e1): the in-memory store gets a check faked like the backend's, which covers every scenario.
- **Item ids:** the town is the one id authority on its PC. It starts from `GET /items/next-id`, above the highest id range recorded in a local file of live instance ranges (so a restarted town never reissues a range a dungeon still holds), and hands each dungeon process a range over the control link (data size, estimate 100,000 ids); its own issuing skips handed-out ranges (M8.5c). No backend change is needed while every server runs on one PC; BE-2 (backend id blocks) is kept as a later request for servers on several PCs.

## Question 1 (answered (B) on 2026-12-26)

**Question 1: who simulates a player in a dungeon, and how latency is handled.** Answered by SR on 2026-12-26: **(B)** as written below, so nothing waits on it any more and #260 no longer carries `needs-SR` (`progress.md`, "2026-12-26: The connection flow (SR)"). The text below is kept as the record of the choice. It was expensive to undo (every combat task builds on it), so the plan left it to SR; until the answer, #260 carried the `needs-SR` label (added by M8.0).
- **(A) The server simulates every player.** Clients send input frames; the server runs the same `PlayerController` from them, its own hitboxes claim the hits, and the owning client predicts its own player and is corrected when the server disagrees. Every ADR 0004 and M5.8 "for M8" line (halt, run end, ledge and enemy stops, slam height, line of sight) holds by construction. Cost: a correction path for the local player; hit feedback can only be predicted from the client's own copy and confirmed one round trip later (on one PC or a LAN under 5 ms; over the internet to SR's PC 30 to 100 ms, estimate, unmeasured); guards and dodges are judged on the server's simulation, so a press must arrive in time and perfect guards (an 8-tick window, 5 for skill guards) get harder as latency grows.
- **(B) The owning client simulates its own player and predicts its hit feedback, and inputs are judged at the time the client was showing, within one view-lag cap** (recommended).
  - The client runs its player as today and sends, each tick, its input frame and resulting pose and state with a sequence number; it claims hits from its own hitboxes, as ADR 0004 already says ("clients send claims and receive events").
  - **Predicted hit feedback:** on its own claim tick the attacker's client shows the spark, its own hit-stop, a provisional damage number, and the start of the target's reaction on its screen (the target's hit-stop freeze and the start of its flinch or launch); all of it is presentation only and snaps to the server's hit event when it arrives (the number takes the server's value; a refused hit's number is removed and the target's predicted motion eases back to the server's). Without that, even at 0 ms the target's reaction would show only after the interpolation delay (about 100 ms plus a snapshot; about 200 to 250 ms at a 100 ms round trip).
  - **Two clocks per input:** every claim, guard press, dodge and pick-up carries the player's **own tick** (the client's estimate of the server's current tick when the input happened) and its **view tick** (the server tick of the snapshot the client was rendering then, which the client knows exactly), both clamped by the view-lag number (Decisions). The player's own state (pose, guard, dodge, its position for pick-up range) is judged at its own tick; other entities (an enemy's pose and posture for a claim, `HitResolver`'s posture checks such as an air hit near the landing or a down attack near the get-up; telegraph and attack timing; drop positions) at the view tick. Telegraphs render on the interpolated timeline, with their enemy. So that a guard arriving after impact can still count without undoing damage, the server holds each enemy hit on a player for that player's measured view lag (capped) before resolving it. This amends ADR 0004's rule that the server stamps the fresh guard press from the command's arrival (otherwise a 100 ms round trip plus 100 ms interpolation makes a press about 200 ms late against an 8-tick, 133 ms, perfect window, and perfect guards and their Wrath become impossible online).
  - **Predicted defence:** the defender's client also shows its own guard, perfect-guard cue and hit reaction at the impact it renders, confirmed or corrected by the server's event.
  - The server opens activations only for attacks and skills it accepts (MP, cooldown, rank and items from its own record), resolves claims with its own target state and the poses it holds, measures the slam height in its own world below the reported pose, and decides damage, knockback, EXP and loot. It trusts the reported movement, dodge timing, the charge's halt and run end and the ledge and enemy stops within sanity limits (a speed cap per motor state, a dodge never longer than its data, no teleports). design.md says anti-cheat isn't needed now.
  - Cost: an ADR 0004 amendment (a player's server pose comes from the owner's reports, not the server's own simulation; the halt, run end and stops stay client-decided; the player's own state judged at its own tick and other entities at the view tick, with the hold); the server's hits on a player land up to the hold later than in solo, and a predicted guard or hit reaction can snap when the server disagrees; a modified client could move faster within the caps or claim late guards up to the cap. Enemies are server-simulated and shown slightly behind (interpolation delay, estimate 100 ms), and an attacker sees a refused predicted hit snap back.
- "Yes" accepts (B) with predicted feedback for the attacker (its own hit and the start of the target's reaction) and the defender (its guard, perfect-guard cue and hit reaction), the two clocks with the hold, and the one view-lag cap sized from a 100 ms supported round trip. A "no" means (A): M8.6b grows a correction path, M8.6d moves hit detection to the server, and M8.6e judges guards on arrival.
- **The answer is recorded:** SR's (B) is in `progress.md`, on #260 and on #52, and `needs-SR` is removed from #260; M8.6b starts once its dependencies are merged.

## How gates work in M8

The default rule from CLAUDE.md applies (the M3 to M6 exception does not carry over): when a task marked `Gate: SR playtest` has an approved PR, the chat labels it `sr-playtest` instead of merging, puts what to try in the PR body, and stops for that task; SR playtests and merges it (or removes the label). The one gated task is **M8.6f** (skills, MP and Wrath on the server), the point where online combat is complete enough to judge its feel with two clients; no later task depends on it, so the gate doesn't stall the chain. Open design questions don't block: the task picks the option the plan recommends, records it as a working assumption in `progress.md` and the PR, and the orchestrator posts it to the pinned Decisions for SR issue (#52), phrased so "yes" accepts it. The one exception was question 1, which blocked M8.6b to M8.6f until SR answered it (B) on 2026-12-26.

## Chat split

M8 has 39 tasks, so it runs in four orchestrator chats, one after another:
1. **First chat** (online core, login, the town): M8.1a, M8.2a, M8.10a, M8.1b, M8.1c, M8.2b, M8.2c, M8.2d, M8.2e, M8.2g, M8.3a.
2. **Second chat** (requests, social and the dungeon handoff): M8.10b, M8.3b, M8.4a, M8.5a, M8.3c, M8.4b, M8.5b, M8.5c, M8.5d, M8.5e.
3. **Third chat** (combat online; question 1 is answered (B)): M8.6a, M8.6b, M8.6c, M8.6d, M8.6e, M8.6j, M8.6i, M8.6f (gated), M8.6g, M8.6h.
4. **Fourth chat** (trading, roles, Steam, release): M8.7a, M8.7b, M8.8a, M8.8b, M8.8c, M8.9a, M8.9b, M8.2f, then the milestone summary docs PR and the release PR `Release M8: Online`.

No task of a later chat is needed by a task of an earlier chat. Only three tasks wait on the backend (M8.2f on BE-1, M8.8c on BE-3, M8.9b on BE-4); all three are in the last chat and nothing depends on any of them, so one that isn't unblocked in time moves, with a comment, to a "Later" GitHub milestone (created then if missing; free) and its plan section says so, and the release goes ahead with every M8 issue closed or moved. Question 1 no longer stops the third chat (answered (B) on 2026-12-26).

## Parallel order (SR, 2026-12-30)

SR asked to finish M8 earlier by running the rest in parallel. For the tasks still open, this section replaces the order of the chat split above: any chat starts any task whose `Depends on:` line is met.

- **Engine-free parts first.** M8.6b, M8.6c, M8.6d, M8.6e, M8.6f and M8.6h each run as two PRs: part 1 (`M8.6b1`, new issue) holds the rules and message records in `src/Ashgate.Online` or `src/Ashgate.Combat` with unit tests, and changes nothing in `scripts/`; part 2 (`M8.6b2`, the task's old issue) wires them into the game and carries every online scenario. A plan line that names the task without a number means part 2, or both parts for a rule. Each part 1 lists what it holds; everything else in the task's bullets, notes and acceptance is part 2's. If part 2 shows a rule of part 1 to be wrong, part 2 fixes it.
- **Exact dependencies.** For M8.6 and M8.8 the `Depends on:` lines below name the parts really needed. They win over "a task that depends on M8.5c, M8.5d or M8.5e waits for all of them" in those sections: M8.5c2b, M8.5d3b and M8.5e2 block no other task, only the release.
- **Order when several tasks are ready:** first the longest chain, M8.5d2b1, M8.6b2, M8.6c2, M8.6d2, M8.6e2, M8.6f2, with the part 1 the next of them needs; then the other part 1s; then the rest.
- **Workers:** at most 3 at a time, plus up to 2 more on tasks that change only `src/`, `tests/` and `docs/` (they need no local scenario runs, so they add little to the shared test lock). A part 1 that changes a rule `scripts/` already uses runs the scenarios locally too.
- **Message kinds** are reserved, so parallel PRs don't pick the same id: M8.5d2b 16 and 17 (and 58, 59 on the control link; M8.5d2b1 took 16, the rest are left for M8.5d2b2 and M8.5d2b3), M8.5e2 18 and 19 (and 62 to 65 on the control link), M8.8b 93 to 95, M8.8a2 96 to 99, M8.6b 100 to 109, M8.6c 110 to 129, M8.6d 130 to 139, M8.6e 140 to 149, M8.6f 150 to 159, M8.6h 160 to 169, M8.6g 170 to 179, M8.6i 180 to 189. `OnlineProtocol.Version` is still set by hand at each merge: the PR that merges second takes the next number.
- **Shared between two tasks:** for each row below, whichever of the two merges second does the work, with the scenario named. Every task named here checks this table before its PR opens, and again after merging `dev`.

| Tasks | The second to merge |
|---|---|
| M8.6e2, M8.6i | Connects the bosses' melee, zone and projectile hits to the hits on players, and the HP refill when a boss room seals (as solo, `RefillOnBossRoom`). Scenarios: a boss's hit lowers the bot's HP; a perfect guard on a mid-boss melee hit staggers it and lowers its break gauge by the same amount on both clients; a bot at half HP is full on the server and both clients once the mid-boss room seals, and a dead one stays dead; the client's death in a boss room with the bot dropped fails the run. |
| M8.6i, M8.6f2 | Connects the MP refill when a boss room seals, checked in the same way. |
| M8.6i, M8.6j | Predicts reactions for bosses too, both directions. Scenario: at 50 ms one-way delay the bot perfect-guards a mid-boss melee hit and a boss projectile, and the cue shows at the impact it renders. |
| M8.6j, M8.6f2 | Predicts skill hits and skill guards too. Scenario: at 50 ms one-way delay a skill's perfect guard shows its cue at the impact the bot renders. |
| M8.6g, M8.6i | Scenario: the final boss dies, the run clears once, and both players get its kill EXP, the run EXP, a grade and chests. |
| M8.6g, M8.6h2 | Connects the results panel's wait to the server's drop list. |
| M8.8a2, M8.6e2 | Adds the god mode command on the server. |
| M8.8a2, M8.6f2 | Adds the Wrath and MP commands on the server. |
| M8.8a2, M8.6i | Lets `spawn_enemy` spawn the two bosses; M8.8a2 refuses them until M8.6i is merged. |
| M8.6e2, M8.6h2 | Refuses a pick-up whose own tick falls while the server holds the player knocked down (as solo, `CanPickUp`). Scenario: a heavy's slam knocks the bot down beside a drop and the bot presses R: refused, the drop stays; after the get-up R takes it. |
| M8.6e1, M8.6f1 | Uses the first one's fresh-press budget for guards: one budget per player, shared by Guard (Q) and skill guards (ADR 0004). |
| M8.5d2b2, M8.5e2a | Keeps one path in the game after a lost dungeon connection: join through the town, which routes back to a live dungeon, or takes the player in with the notice once the dungeon is confirmed gone. Scenario: with the game itself as one of the players, killing the dungeon ends in town with the notice, not on the login screen. Done by M8.5e2a (`OnlineDungeon`, `Travel`, `WorldTravel`; scenario `dungeon_process_killed`); M8.5d2b2 keeps only the pose and state on return. |
| M8.5e2b, M8.6g | Finishes the release of a character whose Leave-run save failed. |

## Backend requests (asked on `ashgate-backend`, not built here)

This repo never changes the backend contract. These are asked as issues on `ashgate-backend` (the first M8 orchestrator chat posts them; the backend's own chats shape the endpoints). None blocks a task another task needs.
- **BE-1: Player verification for game servers.** A game server checks a joining player without holding the player's session: from a token the client hands it (a short-lived join ticket, or the session checked by a `GameServer` call), the account id, name and role, and the owner account id on server character reads. Needed by M8.2f only (M8.2e's session check works until then). First raised on `ashgate-backend` #9 by M7.4; now tracked as `ashgate-backend` #29.
- **BE-3: Account bans.** A Moderator (or Admin) bans an account until a time or for good, and the player's login and BE-1's check refuse a banned account. Needed by M8.8c only. Backend M7.2: "If M8 needs them stored here, M8 adds them."
- **BE-4: Steam login** as designed in backend ADR 0002 (`POST /auth/steam-login` with a Web API ticket). Needed by M8.9b only. ADR 0002's money check applies there: a Steam Web API key on a limited Steam account may need a store purchase (question 9).
- **BE-2: Item id blocks** (later, not needed in M8): a server reserves a block of new item ids atomically, for when game servers run on more than one PC. M8 uses the town's id ranges instead (Decisions).

Backend notes not needed by M8 (deferred, they change nothing the game relies on): `account.createdAt` precision on the first dev login; the doubly nullable `AdvancedBranch` component; `SkillStateResponse` without a character id; `CharacterResponse.advancedClass` as a free string. An idempotency key for writes (M7.4 hand-off) stays unrequested: one holder per character and the save queue's resend rules (M8.2c) cover lost answers.

## Working assumptions

design.md doesn't decide these. Each is posted on #52 (prefix "M8 plan:"), phrased so "yes" accepts it; a "no" becomes a follow-up task. Numbers marked "estimate" are unmeasured.

1. **Online only, in release builds.** Release builds start at the login screen and play only through the servers (design.md: "Online only. Even solo play connects to the server"). Solo play is a party of one in its own dungeon process. Debug builds and the scenario runner keep the offline test room with the local authority as a development tool, and the editor can still run any scene offline.
2. **Town:** a new placeholder town scene (`scenes/town/Town.tscn`, from the kit pieces already in `PROVENANCE.md` and Godot primitives) with a spawn point, the dungeon archway and room to walk. No combat in town: attacks, skills, guard and the down attack don't fire there (no enemies, no friendly fire per ADR 0004's teams); moving, jumping, dodging and the holstered sprint do. No ground loot in town: Drop is refused there (trading is the way to give an item). The training dummy and practice strip stay in the offline test room.
3. **Snapshots:** the server sends each client the state of the other players near it 20 times a second (data, estimate) and clients show them 100 ms behind (data, estimate), interpolated. Town presence uses owner-sent poses whatever question 1's answer, since nothing in town is decided by position.
4. **Saving:** the town saves a character when it leaves, before a dungeon handoff, and after a request that changed it (debounced, at most once per 5 s per character, data, estimate). A dungeon saves each player after a change to their items (a pick-up, a chest opened; debounced the same way), when they leave and when the run ends. A crashed dungeon loses at most the last 5 s of item changes and the run's EXP since the last save (estimate). Only one server holds a character at a time (Decisions, "One holder per character").
5. **Reconnects and dropped players:** a player who drops from a dungeon can reconnect to the same run within 60 s (data, estimate) and keeps the server's state (HP, MP, Wrath, items, and life state: dead or alive, revives left); a living player comes back at the server pose it dropped at, with its reaction state (hitstun, knockdown, get-up), so a disconnect is no escape. The party's room is the sealed room while one is sealed, otherwise the furthest own room among the living connected members (a player's own room is the last room whose bounds it entered, tracked per player by the server), always computed without the reconnecting player. A reconnecting living player is moved to the party room's entry only if a room is sealed and the player is outside it (a player inside the sealed room is never moved out), the party room is past the player's own room (forward only: a player who was ahead keeps its pose), or its pose has no floor below it; with no party room (no room entered yet, or nobody living and connected and no room sealed) a pose with no floor below it goes to the dungeon's entry, and any other pose is kept; a dead one comes back dead and revives at its body's pose (at a sealed room's entry if the body is outside it, assumption 9); after the window the dungeon saves and releases them. A connection counts as dead after 10 s without packets (data, estimate). While dropped, a player is no target for enemies (not picked for new attacks; attacks already started at the drop still resolve against its last pose), doesn't count for sealing or stragglers, doesn't count in the run-failed check (the run fails when every connected roster player is out), and earns no kill EXP. One character per account is online at a time: a newer verified join for any of the account's characters replaces the older connection, in town and in a dungeon, and the server keeps its in-memory record (it never reloads a character while a save is pending); a join for a character a dungeon holds is sent back to that dungeon with a fresh token. A roster member who hasn't joined the dungeon within the token expiry counts as dropped. The reconnect window is one total per player per run; a clean disconnect (the client says goodbye) counts at once as a drop, not after the timeout; a drop not back within the window counts as a Leave run. While no roster player is connected the run pauses (enemies, timers and rooms stop, and every room keeps its seal state), and it fails when the last window ends. Enemy hits held for a player resolve at its drop. Nobody outside the run's roster can join a running run, so there is no late joiner (the M5.6b hand-off). A dropped town player is saved and removed.
6. **Parties and the archway:** up to 4 (data; design.md), formed in town by invite (`/invite <name>` in chat, and a small prompt to accept or decline); one party per player; the first member leads, and the lead passes to the longest-standing member when the leader leaves; invites expire after 60 s (data, estimate). The leader walking into the archway while every member is in town opens a ready check: each member presses Ready or Not now (placeholder), and "not now" cancels the start without costing membership; the start goes ahead when everyone is ready, after a 5 s countdown (data, estimate). From the ready check until the handoff, the roster and the members' characters are frozen: item and skill requests are refused, open trades are cancelled, and invites wait; a leave, disconnect or `/remove` cancels the start and then applies; a start whose saves don't settle within the save-settle limit (`SaveSettleSeconds`, 15 s, data, estimate) is cancelled with a reason and everyone unfreezes; a party can open at most one ready check per 10 s (data). The party's `/remove <name>` (named apart from the Moderator's `kick`) and `/leave` during a run remove the member from the party and send them back to town as a Leave run (assumption 18); after the clear a removed member keeps the run EXP and chests already granted. After a clear, a player with no input for 2 minutes (data, estimate) is returned to town, so an idle member can't hold the instance for the full end timeout.
7. **Chat:** Enter opens the chat line (it takes the input gate), Enter sends, Esc cancels; Tab switches the channel in town between nearby and party (design.md, Controls and Social). In town, "nearby" reaches players within 30 m (data, estimate); in a dungeon everything goes to the party only, routed by the dungeon itself; once some members are back in town and others still in the dungeon, party lines go through the town over the control link; the town sends a dungeon its roster's mutes and roles at the start and every mute change later over the control link. Messages are at most 200 characters (data), at most 5 per 10 s per player (data, estimate), shown for the session only (no history kept beyond the Moderator log). System lines (full bag, chest cap, invites, trade, Moderator notices) go to the chat too. All UI text is placeholder.
8. **Return after a clear is per player** (the M6.2b note on #52): Return takes only the presser back to town; the others keep playing and racing for drops. The dungeon process exits when its last player has left, or 10 minutes after the clear (data, estimate), saving anyone still in; design.md's "exits when the run ends" is read as "when the last player has left the run". After the clear, leaving costs nothing (assumption 18).
9. **Stragglers:** the rule is that a living connected member is never outside a sealed room, and a sealed room opens only when cleared (also while the run is paused). The server checks each living connected member's pose against a sealed room's bounds on every report and moves one outside it to the room's entry inside it; the named cases are examples: on seal, a first join after the seal, a reconnect (assumption 5), a revive whose body is outside, a dodge, charge or knockback past a closing gate, a modified client. The move reaches the owner as M8.6b's forced-state message, and the check skips that player's reports sent before its client applied the move (the forced-state ids, M8.6b). Cost: one bounds check per player per report (estimate, unmeasured). There is no per-room straggler flag: every room with waves seals and moves stragglers, and a room that should never seal is authored as a corridor (no waves, so `RoomFlow.IsCorridor` and its gates stay open), since a wave room that never sealed would never start its waves or open its exit. This also removes the softlock of a sealed room with no living player inside (M4.4a, M4.4b, M4.4c notes).
10. **Party scaling:** a boss's break gauge scales with the number of connected party members (data per size, estimate: 1, 1.6, 2.2, 2.8 times the solo 240) so a full party can't keep a boss broken almost all the time (M4.5b note), and drops back when a member leaves or drops; Wrath fill per room gets a party-size multiplier in data, default 1 for every size (M5.6a assumption 7) until the playtest. Enemy HP doesn't scale in M8.
11. **Trading:** town only, between two players within 5 m (data, estimate); items only (the game has no currency; the backend's stored `currency` is carried unchanged). Each side offers items from the bag (not equipped gear, placed runes or unusable items), both lock, both confirm, and the server swaps them in one step if both bags have room. An offered item is frozen: any request that would change it (enhance, split, equip, drop) is refused while the trade is open, and confirm re-checks every offered item. Items keep their ids. The server saves a trade in two phases: first both records with the received items added and the given items still present, then both with the given items removed; a crash between or during the writes can duplicate an item (the duplicate-id rule then gives one copy a new id) but never loses one, since a legitimately obtained item is never removed (SR, 2026-12-23).
12. **GM tools:** the console exists in release builds from M8.8a, opened with the same key, but only for accounts whose role allows a command; every command runs on the server, which checks the caller's role taken at join (a role changed on the backend applies from the player's next join; Admin's role assignment stays a backend action in M8, with no in-game command). Local-only debug tools (hitbox overlay, the offline test room's cheats) stay in debug builds. This answers M5 assumption 15 (how release builds reach the dev console).
13. **Where the client reads item state** (from the PR #248 review): the client reads a character's items from the backend (`GET /characters/{id}/items` with its player session: chest contents empty, `enhancementRng` null) only outside the game world, at character select and in menus before joining. Once joined to the town or a dungeon, every item state it shows (bag, equipment, enhancement levels, rune board, chest count and chest opening) comes only from the game server, never from a backend read.
14. **Join check with the player's own session** (Decisions): until BE-1, the town checks a join by calling the player endpoints with the token the client hands it, and drops the token after the check.
15. **Dead bodies** (M4.6a question): a dead player's body doesn't collide with enemies, doesn't block gates or sealing, and isn't a target, until revived.
16. **Ground-drop race:** each pick-up press carries its own and view ticks (question 1); the server settles a tick's claims once every player in the room has reported a view tick past it or the hold (the view-lag number) ran out, then in the M6.2a order, with each player's distance measured from its own reported pose at its own tick and the drop where it was at the view tick; a claim before the drop's `LandedTick` or beyond the pickup range is refused; one claim per player per tick (the earliest kept). This takes away most of the edge of the player on the server's PC, though remote players still see a new drop later.
17. **Thrown items.** SR's rule (2027-01-02, #411; it replaces the reserved, frozen slot): no earned item in an inventory is ever deleted; an item a player throws in a dungeon frees its bag slot at once (also with a full bag) and lies on the floor; if another player picks it up, it is theirs and never lost; if nobody took it when its thrower leaves the dungeon (a dropped connection isn't leaving before its reconnect window ends) or the dungeon server crashes, it is deleted with its floor drop. The save order (questions 14 and 21): when the thrower leaves (Return, Leave run, the end of the reconnect window, the dungeon closing) with a taken item whose taker's write hasn't settled, the dungeon flushes the taker's write first, then saves the thrower without the item, then releases the lease; if the taker's write still hasn't settled then (its queue stopped, or the flush ran past the save-settle limit, `SaveSettleSeconds`, assumption 6), the thrower is saved with the item (duplicate over loss) and the lease is released. A player who leaves or drops has its unsettled pick-up claims voided before its save. If both records hold an item after a failure, the duplicate-id rule applies (duplicate over loss). Working calls of M8.6h3 (not SR's words; on #52 as "M8.6h3 (#413)" questions 1 to 3 where named): throwing part of a stack needs a new item id but no free slot (settled by #411's task); the thrower may pick its item back up (q1); an item another player took stays in the thrower's writes, in the lowest free stored inventory slot (past the bag when it is full), until the taker's write holding it has settled; the taker is saved at once, skipping the debounce (q2), and so is the thrower after a throw, a take, its taker's writes stopping and the release, so the item is in whichever write lands first; a thrown stack is taken only whole (q3). Pending SR's answers on PR #413 (`needs-SR`): a crash after a take and before the first write holding the item landed loses it (option A of [the A/B question](https://github.com/ShlomoRuckban/ashgate-game/pull/413#issuecomment-8303068770)); and a crash after a throw and before the thrower's next write landed brings the untaken item back to the thrower (working call, [the second question](https://github.com/ShlomoRuckban/ashgate-game/pull/413#issuecomment-8305531909)). Each window is one write's round trip while the backend answers; while it is unreachable, writes are resent with growing delays, so the window lasts the outage.
18. **Leaving a run:** a "Leave run" action in the system menu during a run takes the player back to town; before the clear it costs the run EXP and the chests, keeps the kill EXP earned and the items picked up, and the party carries on. After the clear, leaving (Return or Leave run) costs nothing: the chests are handed over, also before the grade is final (M6.6b), and the run EXP is paid as of the clear's end tick plus 2, like the chests. A failed run pays no run EXP and no chests; kill EXP already earned stays (`RunExp`, `DungeonRun.OnEnemyKilled`).
19. **What a client is sent of its items** (from the PR #248 review): the game server never sends a client its own server read of a character's item state as is, only with the blanking the backend applies to players (no chest contents before a chest is opened, no enhancement generator); and every player request naming an item id is checked against that player's own items on the server.

## Questions for SR

Posted on #52 by the orchestrator, phrased so "yes" accepts what the plan does. Only question 1 blocked anything (M8.6b to M8.6f); SR answered it (B) on 2026-12-26.
1. **Network model and latency** (above; answered (B) by SR on 2026-12-26): yes = (B): the owning client simulates its own player; the attacker predicts its hit feedback and the start of the target's reaction, the defender predicts its guard, perfect-guard cue and hit reaction, all snapped to the server's events; a player's own state is judged at its own tick and other entities at the view tick (the snapshot it rendered), within one view-lag cap sized from a 100 ms supported round trip, with enemy hits on a player held for that player's lag; the server decides every outcome; ADR 0004 is amended for the pose source, the halt, run end, stops and the guard stamp.
2. **How friends reach SR's PC:** yes = forward one UDP port for the town and the dungeon port range on SR's router (free; SR sets it up once) for friend tests, with LAN and localhost for development. Alternatives: a free mesh VPN such as Tailscale's free plan (free, a third-party account per friend), or Steam's relay through app 480 (free, more code; could follow M8.9). Nothing in M8 costs money either way.
3. **Debug offline path** (assumption 1): yes = release builds are online only, debug builds and scenarios keep the offline test room.
4. **No combat and no ground loot in town** (assumption 2).
5. **Return per player** (assumption 8; the M6.2b question on #52): yes = Return takes only the presser back, the dungeon process outlives the clear until its last player leaves (or 10 minutes), reading design.md's "exits when the run ends" that way, and leaving after the clear costs nothing.
6. **Stragglers moved into a sealing room** (assumption 9): yes = a living connected member is never outside a sealed room (checked on every report, and moved to its entry whenever it would be outside: on seal, join, reconnect, revive), and a sealed room opens only when cleared, also while paused; a room that should never seal is a corridor (no waves); there is no straggler flag.
7. **Party scaling** (assumption 10): break gauge scaled by the connected party size, Wrath fill multiplier 1 until the playtest, enemy HP unscaled.
8. **Two-phase trade saves and frozen offers** (assumption 11): yes = offered items are frozen, and a trade is saved as "both received" then "both given", so a failure may duplicate an item but never loses one.
9. **Steam Web API key** (money rule, backend ADR 0002): if SR's Steam account can only get a Web API key after a store purchase, M8.9b stops before spending anything and asks; yes = Steam login then waits and dev login stays the way in, while M8.9a (the client under app 480) ships anyway.
10. **Item state from the backend only outside the world** (assumption 13): yes = the client reads items from the backend only at character select and in menus before joining; in town and in a run, bag, equipment, enhancement, rune board and chests come only from the game server.
11. **Join check with the player's own session** (assumption 14): yes = until BE-1, the town verifies joins by calling `GET /accounts/me` and `GET /characters` with the player's session token, held only for the check.
12. **Dead bodies** (assumption 15, the M4.6a question): yes = a dead player's body doesn't collide with enemies or gates and isn't a target until revived.
13. **Ground-drop race with an adaptive hold** (assumption 16): yes = pick-ups carry their view tick, and the server settles each tick's claims once every player in the room has reported past it or the hold ran out (the other option is arrival order, which favours the server's PC).
14. **Items never lost in dungeons** (assumptions 4 and 17): yes = dungeons save after item changes (debounced 5 s); a thrown item leaves the bag at once and is in no record while it lies on the floor, a taken one stays in the thrower's writes until the taker's save has settled, and one nobody took is deleted when its thrower leaves or the dungeon crashes (SR, 2027-01-02, #411); Drop is refused in town.
15. **Leaving and dropped players** (assumptions 5 and 18): yes = "Leave run" before the clear costs the run EXP and chests but keeps kill EXP and items, leaving after the clear costs nothing; a dropped player is no target for new attacks (attacks already started still land on its last pose), doesn't count for sealing or the fail check, earns no kill EXP, and comes back alive or dead as it left (alive at the pose and reaction state it dropped with, unless a room is sealed with the player outside it, the party room (computed without the player) is past the player's own room, or the pose has no floor, in which case it goes to the party room's entry; a player inside a sealed room is never moved out and a player who was ahead of an unsealed party room keeps its pose; a player revived with its body outside a sealed room revives at its entry; with no party room, a pose with no floor goes to the dungeon's entry and any other pose is kept); a paused run keeps its rooms' seal state; the boss's break gauge follows the connected party size.
16. **Ready check at the archway** (assumption 6): yes = the leader's archway entry opens a ready check, "not now" cancels without leaving the party, the roster and characters freeze until the handoff (a leave or disconnect cancels the start), and after a clear an idle player is returned to town after 2 minutes.
17. **One character online per account** (assumption 5): yes = a newer join for any of the account's characters replaces the older connection, keeping the server's in-memory record.
18. **Removed after the clear** (assumption 6): yes = a member removed from the party after the clear keeps the run EXP and chests already granted.
19. **What a client is sent of its items** (assumption 19, from the PR #248 review): yes = the server sends a client its item state only with the backend's player blanking (no chest contents before opening, no generator), and checks every item id a request names against that player's own items.
20. **Reconnect window rules** (assumption 5): yes = the window is one total per player per run, a clean disconnect counts at once, a drop not back in time counts as a Leave run, and the run pauses while no roster player is connected and fails when the last window ends.
21. **Thrower leaving with a taken item** (assumption 17): yes = the dungeon flushes the taker's save first, then saves the thrower without the item, then releases the lease; if the taker's write can't settle (its queue stopped or the flush timed out), the thrower is saved with the item instead (duplicate over loss); a leaving player's unsettled pick-up claims are voided; a thrown item nobody took is deleted with its floor drop at the leave (SR, 2027-01-02, #411).
22. **`/remove` before the clear** (assumptions 6 and 18): yes = a member the party removes before the clear is sent to town as a Leave run and gets no run EXP and no chests from that run, even if the party clears it later (the other reading would still pay them). Known cost: a leader could `/remove` someone just before the boss dies to deny them the chests; the other reading closes that but pays a member who left early.

## Rules for every M8 task

- **Earlier rules still hold:** the clocks, scenarios keyed off observed state, ADR 0004, tunables in data with sanitizing and an explicit fallback for every missing value, activations ended in `_ExitTree`, placeholders for player-facing text in `PROVENANCE.md`.
- **Engine-free first.** Protocol, codec, sessions, persistence mapping and the save queue, requests, parties, chat routing, trades, instance management and role checks live in `src/Ashgate.Online` (no Godot; nullable on, warnings as errors; tests in `tests/Ashgate.Online.Tests`). It may reference `Ashgate.Combat` and `Ashgate.BackendClient`. Godot code in `scripts/` is the network glue, scenes and UI.
- **The server decides.** Clients send requests and inputs; the server answers with results and state. No client value is trusted for an outcome: levels, ranks, items, run state (`runActive`), seeds and RNG streams are the server's own. A refused request says why, and the client shows it.
- **Item state to clients** (assumption 19): a client gets its item state with the player blanking (no unopened chest contents, no generator), and every request naming an item id is checked against that player's own items.
- **Every packet is untrusted:** the codec refuses malformed, oversized or unknown messages and unknown protocol or data versions with a counted, rate-limited log line (like ADR 0004's dropped claims), never an exception in a node callback.
- **Online scenarios** (harness from M8.1b and M8.1c). A scenario that needs servers starts them as child processes of the scenario's own Godot run (the same executable, `--headless`, a free local port, the in-memory store), plus extra headless bot clients when it needs other players; it waits on observed events (connected, joined, a snapshot seen), never fixed delays; it kills every child it started when it ends, also after a failure or a timeout. A setup failure (server didn't start, no connection) is an error, not a pass or fail. A task that needs the server to do something for a test (place a target, kill a room's enemies, shorten a dungeon) adds that server test routine itself, debug builds only. These run in `tools/run-scenarios.sh` and CI like any scenario, within the CI ceiling M8.1c sets.
- **Live backend checks are manual and recorded:** a task that touches backend calls records one passing run against a local backend in its PR (CLAUDE.md, "Backend client"). CI never needs the backend.
- **Performance:** each server-side change that runs per tick or per player states its cost (time per tick, bytes per second per client) as measured or "estimate, unmeasured". Long sessions: no unbounded per-player caches, subscriptions released when a player leaves, timers stopped with their process.
- **Money rule:** no paid hosting, relay, service or plan; every server runs on a local PC; CI stays on `ubuntu-latest` within the free minutes. If a task finds it needs anything paid, it stops and asks SR.

## Hand-off ledger (from `docs/progress.md`)

Each hand-off to M8 and where it lands. "Deferred" ones say why.

| Hand-off (source entry) | Lands in |
|---|---|
| Equip, unequip, split, drop from the inventory window become server requests (M6.3c) | M8.10a, M8.10b |
| Enhance becomes a server request (M6.4b) | M8.10a, M8.10b |
| Chest opening (`RunResultsPanel.OpenChest`, `InventoryWindow.OpenOldestChest`) becomes a server request (M6.6b) | M8.10a, M8.10b, M8.6g |
| Rune board place and remove become requests; `runActive` from the server's run state, never the client (M6.5c) | M8.10a |
| `ChooseBranch`, `Unlock`, `RankUp` become authority-checked commands; `ChangeBranch` stays a Dev command (M5.5b) | M8.10a, M8.8a |
| Inventory and skill windows apply item state every rendered frame (`SyncItems` in `Refresh`) (M6.3c, M6.5c) | M8.10b |
| The authority sets the equipment level whenever the level changes (M6.3b) | M8.10a |
| Build the `ServerPlayer` from the loaded character and send every server EXP and level change through it (kill and run EXP, `DungeonRun.Grant`) (M8.10a) | M8.2e1 (built once per character lease, at the join load; M8.2c doesn't build it), M8.5b (the dungeon's load, same rules), M8.6g (server EXP grants), M8.10b (the window glue) |
| Chest claim (`ClaimChests`) runs in `DungeonRun` on the client (M6.6b) | M8.6g |
| A local player not on the run's roster sees "rolled when the grade is final" for good (M6.6b) | M8.6g (no late joiner, assumption 5; the client shows only its own server state) |
| Return changes the scene for the whole party and wipes drops others are collecting (M6.2b note on #52) | M8.5d1 (leaving alone: Leave run takes only the presser back), M8.6g (the Return button; assumption 8) |
| Two nodes sharing a `PlayerId` get no warning (M6) | M8.6a |
| Run roster and `RunExp` use instance ids, EXP uses `PlayerId`: key both by one player id (M5.7b) | M8.6a |
| Kill and run EXP granted by `DungeonRun` on the client (M5.7b) | M8.6g |
| `RunResultsPanel`, `LevelHud`, the grade badge show the local player only (M4.6c, M5.7b) | M8.6g (each client shows its own player; a party frame shows members) |
| Late joiner keeps a Wrath gauge filled outside the run (`OnRunStarted` skips a player missing from the run) (M5.6b) | M8.6f, M8.6g (no late joiner, assumption 5) |
| Wrath roll, gauge, ultimate and buff owned by the server; the roll's RNG per player stream (M5.6b, assumption 20) | M8.6f |
| A skill's perfect guard keys off `SkillStartTick`, not `FreshGuardPressTick` (M5.2e) | M8.6f (the skill's start at the player's own tick) |
| `CharacterMotor.TakeHit`'s `HasSuperArmor` and `ApplyHit`'s `hit.SuperArmored` both decide super armor; make the event the only decider once the client predicts (M5.2e) | M8.6e |
| `TargetSnapshot.DamageCarry` is the authority's bookkeeping; keep it server-side, don't replicate it (M5.5c) | M8.6e |
| Extra-hit ids renumber when a base hit or a rank's extra hit is added: client and server data must match (M5.1d) | M8.1a (data version in the handshake) |
| A per-peer packet rate limit and a per-address connection limit; the server's join and leave log lines throttled with them (M8.1b) | Settled by M8.5d3a: `max_packets_per_window` (600 per `packet_window_ticks` 60) and `max_peers_per_address` (8) in `PeerRegistry`, the join and leave lines through `Diagnostics/ConnectionLog` (`connection_log_lines_per_second` 30); `online_packet_rate_limit`, `online_address_limit` |
| The dead-connection timeout (10 s, assumption 5) on the servers: ENet's own peer timeout is not tuned yet (M8.1b) | M8.5d2a |
| An ENet packet size cap (M8.1b) | Deferred: Godot 4.8 exposes no setting for it; the codec refuses a packet over its kind's limit before parsing it |
| The client's ping round trip is counted in client physics ticks, which scenarios run faster than real time (M8.1b) | M8.1c (measure it in real time, or pace the bots at real time, for the "100 ms ± 2 ticks" check) |
| `online_bot_drop` sends 200 unreliable probes the server refuses, in about 1 s, next to 100 pings: re-check it against the per-peer packet rate limit (M8.1c) | Settled by M8.5d3a: `online_bot_drop` runs under the players' limit (600 per 60 ticks) and checks the server refused none of it for its rate |
| `online_bot_drop`'s unreliable traffic is probe pings the server refuses, since every message kind travels reliable so far: replace them with the first real unreliable kind (M8.1c) | M8.3a (done: the probes are pose reports, which the server ignores outside the town) |
| The test link's `ConditionedLink.Submit` keeps one ordering clock per Godot channel for reliable and unreliable-ordered packets, which matches ENet in neither case. On Godot channel 0 the two use different ENet channels and are never ordered against each other (independent clocks). On a channel of 1 or more they share an ENet channel: an unreliable-ordered packet waits for the earlier reliable ones, never delays later reliable ones, and is dropped once stale. Under jitter the link instead lets a late unreliable-ordered packet hold back the packets after it. Fix then: clocks per ENet channel and those rules, with a unit test (on channel 1 under jitter, a reliable packet sent after a late unreliable-ordered one leaves at its own due time) (M8.1c) | M8.3a (done: one clock per ENet channel, stale packets counted apart from drops) |
| The test link's conditions act above ENet, so ENet never sees loss and never resends: ENet's resends, its peer timeout and keepalive, and the 10 s dead-connection timeout (assumption 5) can't be tested with this harness (M8.1c) | M8.5d2a |
| A goodbye followed by a forced close in the same tick is lost: a client drops the packets that arrive in the poll that sees the disconnect (ENet resets the peer's queues on a disconnect, and Godot's client-mode `close()` clears the packets not yet read), so it ends `Lost` with no goodbye. Today's goodbyes arrive because the server closes with disconnect-later. Kicks and forced closes must send the goodbye with disconnect-later, or at least a tick before the forced close. Proof: a server routine sends a `Disconnect` and force-closes in the same tick, and a connected bot reports `Lost` with the goodbye's reason (M8.1c) | Settled by M8.5d3b: both servers note each goodbye (and hello refusal) they send (`Sessions/ForcedCloses`); a forced close within the leaving timeout of it closes with disconnect-later instead and is forced only once that time passed (`online_forced_close_goodbye`, routine `goodbye_force_close`) |
| A reconnect from inside a packet handler: `ClientConnection.HandOnArrived` and `ReleaseIn` copy their packets and hand each one to whatever `_session` is current, so a handler that calls `ConnectTo` mid-loop can feed the old connection's packets (even a stale `Welcome`) to the new session. Fix then: capture `_session` before the loop and stop once it changes, in both (M8.1c) | M8.5d2b2 |
| A scenario can't release a bot: a bot's standard input carries only `stop`, which now fails the scenario (a bot stopped before its routine ended). A task that needs a bot to hold while the scenario checks the server adds a `signal <name>` input line and a routine-side wait for it, and keeps `stop` for bots a scenario forgot (M8.1c) | Settled by M8.2e3: `signal <name>` on a bot's standard input (`BotProcess.Signal`, `ScenarioRunner.HasSignal`); the `login_join` bot holds until `leave`; `stop` stays |
| A bot can't expect an engine error: a server's `ExpectedEngineError` lets its scenario expect one, but a bot's own runner fails its routine on any engine error it logs, so such a bot can only set `MayEndEarly`. Fix then: pass the expected text to the bot (for example `--expect-engine-error <text>`) and let its runner skip that one (M8.1c) | The first task that needs a bot to log an expected engine error |
| A bot doesn't log in yet: M8.1c's "log in with the in-memory store" bot step waits for the login flow (#274 note) | Settled by M8.2e3: the `login_join` bot routine logs in on the game's login screen and presses Enter world (`town_join_replaced`, `town_join_replaced_other_character`) |
| A bot's login under test: a bot run is a test run, so `AccountHost` gives bots `FakeAccountService`. When the bot login lands, separate "bot" from "test run" there if the bot must use the real client login path (M8.1c) | Settled by M8.2e3: no separation needed. The bot keeps `FakeAccountService` but goes through the client's own login screen and join path; the real backend login is covered by `town_join_live` |
| A leave under latency: `ClientConnection.Quit` calls `ReleaseOut(all: true)` under test conditions, so the goodbye and anything sent before it skip the one-way delay, and the server logs the leave about 50 ms early. Before any "leave under latency" check, hold the disconnect until the out-link has drained (M8.1c) | Settled by M8.5d3b: `ClientConnection.Quit` disconnects once the out-link holds nothing (a hop, a reconnect and the node's exit still let it all go at once); `online_bot_delay` checks the server reads the delayed bot's goodbye at least 50 ms after the bot sent it (routine `goodbye_clock`, `Testing/MachineClock`) |
| A throwing bot `BetweenFrames` handler: in `ScenarioRunner._PhysicsProcess`, `PaceBotFrame()` runs before the parent-exit and stop checks, so a handler that throws skips the sleep and those checks; the bot spins at full speed and, if its parent was killed, stays orphaned using a core on the shared PC. Fix then: run the parent and stop checks first, and turn a handler exception into `Finish(Outcome.Fail, ...)` (M8.1c) | Settled by M8.2e3: the parent and stop checks run first, and a throwing handler fails the bot (`ScenarioRunner.PaceBotFrame`) |
| Non-ASCII child output: `ChildProcess.Drain` decodes each 4 KiB chunk on its own with `Encoding.UTF8.GetString`, so a multi-byte character split across a chunk edge is corrupted. Fix then: one `Encoding.UTF8.GetDecoder()` per pipe (M8.1c) | M8.3c (done: `Testing/Utf8LineReader.cs`, one decoder per pipe, with a test splitting a character across a 4 KiB edge) |
| A bot's `RoundTripMs` stamps the pong while it serves its connection between frames (about 1 ms late), a release client at the tick's poll (up to a frame, about 16.7 ms, later): a player reads up to a frame more than a bot on the same link (M8.1c) | The first task that shows ping to players |
| A `Refused` connection (another version, server full, handshake timeout) is never retried automatically (M8.1b) | Settled by M8.2e3 for Enter world (`Sessions/JoinRetry.cs`): a hello refusal is never retried; a `ServerFull` or `HandshakeTimeout` goodbye before the town loads is. The game's own return after a lost dungeon connection is done by M8.5e2a (it joins the town, which routes it back while the run holds the character); M8.5d2b2 keeps the reconnect after a drop |
| `DataVersion.Current` is worked out lazily on the client's main thread at its first connect. It was measured at 143 to 153 ms on a client and 179 ms on a server child, in fresh processes, so the first connect hitches about 9 frames (M8.12 review) | M8.2e2b1 (worked out behind the login screen, deferred past its first frame; scenario runs keep the lazy first-connect path) |
| The client's data refusal warning has no cap; that is fine while nothing retries a refused connection automatically (M8.12 review) | Settled by M8.2e3: `Diagnostics/DataRefusalWarnings.cs` caps the client's warnings like the server's |
| The server's data refusal warning budget (8 versions per `DataWarnWindowTicks`) is shared by all peers, so one client sending junk versions can keep a real mismatched player from being named in that window (M8.12 review) | Settled by M8.2e3: a budget per peer address (2 versions from one address, 8 per window in all; `DataRefusalWarnings`, `online_data_refusal_log_capped`) |
| Child process lines are printed only by `ServerProcess.StopAll`, so a scenario that times out (exit 124) or crashes (exit 139) shows no server output (M8.12 review) | Settled by M8.2e3: children write `<kind>-<pid>.log` to `ASHGATE_CHILD_LOG_DIR`, and `tools/run-scenarios.sh` prints their last lines on a timeout or crash |
| A newer join for another character departs the online one before the new one is read, so if that read fails the account has nothing online; and the newest *checked* join wins, not the newest sent (M8.2e1 review). Joins whose checks finish on the same tick are settled by arrival order in M8.2e2a (the newest sent wins); an older join whose check finishes after a newer join went online still kicks the newer one | Settled by M8.2e3: the newest join sent wins also in the slow-check case (`TownLease.JoinArrival`, two unit tests), and the replace scenarios are `town_join_replaced` and `town_join_replaced_other_character`. Decided: a failed read does not give the old character back; the client retries `CharacterUnavailable` (`JoinRetry`), and the old character stays leaving and saved |
| Every join check builds a `PlayerTokenClient` with its own `SocketsHttpHandler`, with no cap per backend address; M8.2a asked for a shared-handler factory (M8.2e1 review) | Settled by M8.2e3 with a cap: at most `max_pending_joins` checks in flight town-wide (default 16), so at most that many handlers; no shared handler. M8.2f replaces the check. M8.2a's "rate-limit join checks per connection" is answered in M8.2e1: one check at a time per connection (a second join on it is refused `AlreadyJoining`), and a refusal closes the connection, whose later joins are ignored until it closed |
| A welcomed connection that never joins keeps its town slot forever: `PeerRegistry.Expire` times out only connecting and leaving peers, and ENet's keep-alive keeps an idle one open, so 32 idle connections fill the town (review hand-off on #305) | Settled by M8.5d3a: `join_deadline_ticks` (1800) after the welcome; a peer that sent no join by then hears the handshake timeout goodbye (`town_join_deadline`) |
| The EXP freeze guard can be bypassed: `ServerPlayer.AddExp` and `SetLevel` refuse while the player is frozen for leaving, but `ServerPlayer.Level` is public, and `Player.Level.AddExp(...)` skips the guard (review hand-off on #305) | M8.6g (the server's kill EXP grant must go through the guarded calls, or `Level` becomes read-only to callers) |
| Drop is refused in town only because the town scene has no `GroundDrops`: the message says "no floor here" and the Drop button stays enabled (review hand-off on #305) | M8.10b (disable Drop while `WorldEntry.InTown` with a town message, next to the server's town drop rule) |
| The M8.2e3 hand-offs with no target task: stop and console handling, client-side lows, test gaps, and PR #317's review round 1 lows (join retry and cap details, the IP in a log line, retry constants in data, the key file left after a failed boot) | #318 |
| A `TradeBlocked` alert (the other side of a trade stopped writing) leaves the player online with later writes waiting for good; only `NotFound`, `Refused` and `UnexplainedConflict` remove the player (M8.2e1) | Settled by M8.7b: the player stays online and gets a chat system line saying nothing they change can be saved until the server restarts (`TownTrades.Alert`) |
| A trade request in a dungeon is refused only by the client (`ChatWindow` answers "Trades work only in town." and sends nothing); no dungeon server exists yet to answer or ignore trade messages (M8.7b review) | M8.5b2 (an online scenario where a trade request in a networked dungeon is refused, and the dungeon server answering or ignoring every trade message) |
| A character whose saves are trade-blocked (`TradeBlocked`) keeps playing with later writes waiting; once items can pass between online players another way (drop and pickup, party loot), every item-leaving action of such a character must be refused, or the items it gave away exist twice after a restart (M8.7b review) | M8.6h (ground drops, pickups and party loot) |
| M8.4b and M8.7b were built side by side: the party frame's trade entry point, the `OnlineProtocol.Version` bump to 15 (both took 14), and combining the two `TownChat` command-handler catches (M8.7b review) | M8.7b (done: merged second; protocol 15, `/trade` registered through `TownChat.Register`, a Trade button on each party frame row sends `TradeRequest`) |
| The skill state message's `PointsSpent` leaves out `SkillTree.ReservedPoints` (points held by stored skills kept as stored), so a client working out available points from it shows more than the server allows (M8.2e1) | Settled by M8.2e2b2: the message carries each known skill's held points and the sum for unknown ids (protocol version 10: 9 on its branch, bumped at the merge with M8.2e3, which also set 9), and the client's tree holds them (`SkillTree.ShowReserved`) |
| In town the client's own item session holds the server's items for display only: the waiting chest count the town sends isn't shown (the client's session has no chests, since their contents never reach a client), and the inventory and skill windows still change the local copy (equip, enhance, unlock), which the server never sees; the client applies the state only at Enter world (M8.2e2b1) | M8.10b (the windows send requests and show the chest count) |
| The server sends no pings yet, so no server-side pong matching exists (M8.1b) | The first task whose server pings |
| A dead body collides with enemies and gates (M4.6a, a question for SR before M8) | Assumption 15, question 12, M8.6e |
| `GroundDrop.LandedTick` on a different clock from claims and throws (M6.2b) | M8.6a |
| Drop scatter cost stacks when many kills land on one tick (M6.2b) | M8.6h (measured on the server; the cell cache goes in if 5 kills on one tick cost over 2 ms, estimate budget) |
| Scatter positions must not depend on floating-point trig differing between builds (M6.2a) | Settled by M8.6h: the server scatters and sends the positions |
| `ItemIdAuthority` must start above the highest stored id (M6.3b, backend M7.3c) | M8.2b (start value), M8.5c1 (ranges for dungeons, the start above the range file's ranges) |
| Loaded pending chests must keep fitting an empty inventory (M6.6a, backend M7.3c load rule) | M8.2b |
| Backend M7.3c "For the game": load rule (unusable items kept and written back, slots kept, unopenable chests), duplicate ids re-issued, data limits (definition ids ≤ 64, slot ids ≤ 32, ≤ 32 equipment slots, `MaxLevel` ≤ 20, `InventorySlots` ≤ 500), chest cap 200 never above the backend's, full-bag and chest-cap notices | M8.2b (rules), M8.10b and M8.3c (notices), M8.6g (cap at claim) |
| Show items kept outside the slots: `ItemState` marks unusable bag, worn and board items but doesn't send the items a load kept aside past the data's slot counts (`Inventory.Outside`, `Equipment.Outside`, `RuneBoard.Outside`); requests naming them are refused `Unusable` (M8.10a review) | M8.10b |
| M8.2b's "not issued yet" id renewal at load and `Inventory.Check`'s `Id >= Ids.Next` refusal assume one linear id counter; with id ranges a dungeon would renew, and refuse on re-add, any item the town issued above the dungeon's range (M8.2b review) | Settled by M8.5c1: both checks ask `ItemIdAuthority.IsUnissued` (an id above the counter, or in a range of the process's own not issued yet), so a dungeon keeps an id the town issued above its range |
| `RunChests.ClaimAll` skips a roster player with no loaded record, and `DungeonRun` claims once, so a player who dropped and was saved before the grade is final gets no chests (M8.2b review) | M8.6g with M8.5d2b2 (keep a dropped roster player's record loaded until the claim, or claim again when the player is next loaded) |
| `SkillTree.Restore` checks neither a skill's `RequiredLevel`, the points spent against the points earned, nor the stored branch against the level (a branch stored below level 10 loads, and the backend would answer 400 on the skill write) (M8.2b review) | M8.2e1: the join load keeps a skill above the level or without its prerequisite as stored, clears a branch stored below the advanced level (its skills dropped with their points refunded, as a level-down does), holds the points of rows kept as stored, and logs points spent over those earned |
| M7.4: reference `Ashgate.BackendClient`, base URL from config, character create and delete with conformance entries, one long-lived client per process, `Unauthorized` means log in again, block a second login while one is out (M7.4) | M8.2a, M8.2d |
| M7.4: server key from the server's own config, out of the zip and depot; lost-answer resend rules; one write in flight per character across progress, skill and item writes; never fold new gains into an unsettled write; clamp out-of-range reads; level-down below 10 is two writes (M7.4) | M8.1b (key), M8.2c (queue and rules) |
| M7.4: `Conflict` re-reads and redoes from the fresh read | Changed in M8.2c: one holder per character, so an unexplained 409 stops writing that character and alerts instead (Decisions) |
| M7.4: servers can't verify a joining player (M7.4, backend #9) | M8.2e1 (the check with the player's own session), M8.2e2a (wired into the town server), BE-1 and M8.2f later |
| M7.4: progress saving (`LevelProgress`) belongs to game servers (M5.7b, M7.4) | M8.2b, M8.2c |
| M7.4: enum strictness makes older builds read new enum values as bad responses | Deferred: a contract rule for the backend (asked on #52 by M7.4); M8.1a's version checks cover game-to-game mismatches |
| M7.4: plain `http://` to a remote backend (asked on #52) | Deferred to SR's answer; the backend runs on the server's own PC in M8, so the servers use `http://127.0.0.1` |
| Shield charge halt, pass-through, run end and blast line of sight decided in `PlayerController` glue; the server must decide them (M5.8, M5.8b) | M8.6b and question 1: under (A) the server decides them by running the glue; under (B) the client decides them and ADR 0004 is amended, with the server's sanity limits |
| The server needs its own `PlayerController.EnemyAhead` (the enemy stop), like the ledge stop's `FloorAhead` (M5.5d) | M8.6b and question 1, as the halt |
| Server measures the slam height, stamps the fresh guard press, fills the knockback direction, keeps its own attack table (M3, ADR 0004) | M8.6d (slam, knockback, attack table), M8.6e (guard timing per question 1, guard yaw from the input frame) |
| Skill guards' fresh-press budget tracked from commands (M5.2e) | M8.6f |
| Use snapshot built by the server from its own record (ADR 0004, M5.1d, M6.5b) | M8.6f |
| The server owns one combo counter per player (M3.7) | M8.6d |
| Server entity ids replace Godot instance ids (ADR 0004, M3.1) | M8.6a |
| Enemy deaths reported by (room, id) (M4.4a) | M8.6c |
| `DungeonRun` and rooms read every player in the scene; stragglers; sealed room with no living player inside softlocks (M4.4a to M4.4c) | M8.6c (room players), assumption 9 |
| The ranged enemy's wall check and line cut are Godot raycasts; the server needs an engine-free wall query (M4.3c) | Settled by the Decisions: the server is this project and has Godot's raycasts |
| Break gauge flat 240 for any party size (M4.5b) | M8.6i (assumption 10) |
| Wrath per-room fill is solo-only; a party-size multiplier (M5.6a) | M8.6f (assumption 10) |
| `CommandRegistry.Gate` sees only the command; role checks need the caller and arguments (M2.4) | M8.8a |
| `MovementTuning` and dodge data must reach the server (M2) | Settled by the Decisions: the server is this project and loads the same `.tres` |
| ADR 0004: attack data must move to a format the server can load | Settled the same way |
| The boss avoidability check uses the first player's numbers (M4.5b) | Deferred for gear (since M6 the hard limits run with gear at its caps, so the strongest possible player bounds every party member); M8.6i adds the latency |
| The pinned check reads the enemy's current knockback; a second push in co-op could throw it off (M5.8 round 13) | Deferred to a follow-up if M8.6e's two-player scenarios or the playtest show it; under (B) it is the pushing client's own check |
| Overlap radius per tick, `NotDeeperIntoSeparating` twice, other M5.8 cleanup notes | Not M8 (cleanup, no online effect) |
| Using Drop during the clear banner can lose the item when the floor clears (M6.6b known issue) | M8.6h: Drop is refused while the floor is closing (`FloorClosing`); a thrown item nobody took is deleted when its thrower leaves (assumption 17, SR 2027-01-02) |

## Not in M8

- Paid hosting of any kind, a VPS, a domain, a relay service (money rule); the Steam Direct fee and SR's own App ID (design.md, Distribution step 3).
- Game servers on more than one PC (then BE-2 id blocks would be needed).
- Steam networking or lobbies (ENet over UDP stays the transport; question 2 mentions the relay as a later option).
- Anti-cheat beyond the server's own decisions and sanity limits (design.md: not needed now).
- An auction house, guilds, raids, a persistent world beyond the town (design.md backlog).
- Currency, shops and selling (the design has none; the backend's stored `currency` is carried unchanged, Decisions).
- Enemy HP scaling with party size (assumption 10).
- Chat history kept across sessions; private messages (design.md names only nearby and party).
- An in-game role assignment command (assumption 12).
- Real art, town buildings or NPCs: the town is a placeholder (town is the last design priority).
- Gear visuals, consumables, quick slots (as in M6).

## Dependency graph

```
No dependencies:  M8.1a, M8.2a (PR #248 merged), M8.6a, M8.9a

M8.1a                          ──► M8.1b, M8.10a, M8.3b, M8.4a, M8.5a, M8.7a (+ M8.10a, M8.2b, M8.2c)
M8.1b                          ──► M8.1c
M8.2a                          ──► M8.2b, M8.2d
M8.2b                          ──► M8.2c
M8.1c + M8.2c + M8.2d          ──► M8.2e (M8.2e1 needs only M8.2c and M8.10a; M8.2e1 ──► M8.2e2a ──► M8.2e2b1 ──► M8.2e3, and M8.2e2b1 ──► M8.2e2b2)
M8.2e3                         ──► M8.2g
M8.2e (all five parts)         ──► M8.3a, M8.10b (+ M8.10a), M8.8a (+ M8.3c), M8.2f (+ BE-1)
M8.3a + M8.3b + M8.10b         ──► M8.3c
M8.4a + M8.3c                  ──► M8.4b
M8.5a + M8.4b + M8.2c          ──► M8.5b ──► M8.5c, M8.5d, M8.5e (M8.5b1 needs only M8.4b and M8.2c; M8.5b1 ──► M8.5b2a ──► M8.5b2b1 ──► M8.5b2b2 ──► M8.5b3a ──► M8.5b3b; M8.5c1 ──► M8.5c2a ──► M8.5c2b; M8.5d1 ──► M8.5d2a ──► M8.5d2b1 ──► M8.5d2b2, M8.5d2b3, and M8.5d3a ──► M8.5d3b alone)
M8.6a + M8.3a                  ──► M8.6b1 ──► M8.6d1 ──► M8.6e1, and M8.6b1 ──► M8.6f1 (+ M8.10a)
M8.6a                          ──► M8.6c1, M8.6h1 (+ M8.10a, M8.5c1) ──► M8.6h3
M8.6b1 + M8.5d2b1              ──► M8.6b2 (+ question 1; M8.6b2a ──► M8.6b2b1 ──► M8.6b2b2, M8.6b2c1 ──► M8.6b2c2)
M8.6b2 + M8.6c1                ──► M8.6c2
M8.6c2 + M8.6d1                ──► M8.6d2 ──► M8.6i
M8.6d2 + M8.6e1                ──► M8.6e2 ──► M8.6j, M8.6g
M8.6e2 + M8.6f1                ──► M8.6f2 (gate; its playtest also waits for M8.6j, M8.6i, M8.6g and M8.6h2)
M8.6d2 + M8.6h3                ──► M8.6h2
M8.7a + M8.3c + M8.10b         ──► M8.7b
M8.8a1 + M8.5e1                ──► M8.8b ──► M8.8c (+ BE-3)
M8.8a1 + M8.6b2 + M8.6d2       ──► M8.8a2
M8.9a + M8.2d + BE-4           ──► M8.9b
```

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines): M8.1a, M8.10a, M8.3b, M8.4a, M8.5a and M8.7a all add message records to the codec; M8.2d and M8.2e share the boot flow in `Main`; M8.10b, M8.7b and M8.3c touch the inventory window and the chat; M8.5b and M8.5d share the control link and the town's leases; M8.6c to M8.6i all touch `DungeonRun`, `Room` and the dungeon server's tick; M8.6a touches `DungeonRun`'s roster and `GroundDrops`, which M8.6g and M8.6h change again.

## M8.1a: Online core (engine-free)

Depends on: none  
Gate: none

- New project `src/Ashgate.Online` (no Godot, nullable on, warnings as errors) with `tests/Ashgate.Online.Tests`, both in `Ashgate.sln`; `Ashgate.csproj` references it.
- **ADR 0005** (`docs/adr/0005-online.md`): the networking choice and the Decisions above (transport, raw packets and codec, headless servers, one holder per character, one view-lag number); M8.6b adds SR's answer to question 1.
- **Versions** and a **handshake**: the client's hello names its protocol version and its data version (a hash the game computes at load over the shipped data files that define attack ids, items and skills; the engine-free part takes the hash as a value); the server refuses another protocol or data version with a reason the client can show.
- **Codec:** message records encode to bytes and back; each message kind has a fixed id and a size limit; a packet that is malformed, too large, of an unknown kind or out of range is refused with a reason (no exception). First messages: hello, welcome or refusal, ping and pong, disconnect reason. The limits leave room for the largest player state a client is ever sent: 500 bag slots, 32 equipment slots, 100 rune slots and the pending chest count (a client is sent the count, never the contents of unopened chests).
- **Peers and sessions:** a server-side registry of connected peers (peer id, state: connecting, joined, leaving), with a limit on peers (data, default 32, estimate) and a handshake timeout in ticks (data).
- **Refused-packet log:** a counter per reason and a rate-limited line (one per second, with a count of the rest), like ADR 0004's dropped claims.

Acceptance (unit tests):
- Every message round-trips through the codec; a packet one byte over a kind's limit, one cut short, one with an unknown kind and one with a value out of range are each refused with their own reason.
- A hello with another protocol version, and one with another data version, each get a refusal naming both values; a peer that doesn't say hello within the timeout is dropped; the peer limit refuses the next peer.
- A test state message with 500 filled bag slots of 64-character definition ids, 32 equipment slots, 100 rune slots and a chest count of 200 fits its kind's limit.
- Fuzz test: 10,000 random packets (seeded) never throw and are all refused or decoded.
- The refused-packet log prints at most one line per second under a flood (a test with a fake clock).

## M8.1b: Dedicated server process and connecting

Depends on: M8.1a  
Gate: none

- **Server mode:** `-- --server town` starts the town server (headless): it reads its configuration file (`--config <path>`: port, backend URL, the key file path, the store kind `backend` or `memory`; each missing value has a logged fallback, a bad one stops the start with a message naming it), listens with `ENetMultiplayerPeer`, prints `Ashgate server OK <port>` when ready, and shuts down cleanly (saving first, through M8.2c once it exists) on a quit message, on Ctrl+C or its console window closing on Windows (signals the server watches itself: Godot turns none into a close request, ADR 0005), and on SIGTERM on Linux (CI). A hard kill loses only unsaved changes. The key is read from its file at start, never logged, never in an error message.
- **Data version:** the game computes the data hash at load (this task; M8.1a's handshake only takes it as a value), through one code path on client and server, and both sides send it in the handshake.
- **Client side:** a connection service (autoload) that connects to an address and port from the client's configuration (`user://online.json`, defaults `127.0.0.1` and the default port), runs the handshake and reports connected, refused (with the reason) or lost.
- **Minimal harness:** a scenario can start one server child process on a free port, wait for its ready line, and kill it at the end (also after a failure or timeout); a server-side test routine hook lets a scenario ask a debug-build server to run a named routine (the routines themselves come with the tasks that need them; the hook is compiled out of release exports).
- **Export:** a `Windows Server` preset (`dedicated_server=true`, the same `ExportRelease` configuration); `CLAUDE.md` "Commands" gains how to start a town server locally. The release zip carries no key file and no server configuration.

Acceptance:
- Scenario `online_connect`: the scenario starts a town server, the client connects and gets welcome, a ping round-trips, and the server's peer count is 1; when the scenario ends the server process is gone (checked with `OS.IsProcessRunning`).
- Scenario `online_version_refused`: a client sending another protocol version, and one sending another data version, see the server's refusal reasons and stay disconnected.
- Scenario: a server whose port is taken stops with a message naming the port (not a hang); a configuration with no backend URL and store `memory` starts.
- Scenario: a scenario that fails while its server runs still leaves no server process behind.
- Local check recorded in the PR: the `Windows Server` export starts with `--headless -- --server town --config <file>`, prints the ready line, and stops cleanly on Ctrl+C; the release zip lists no key or configuration file, and the test routine hook isn't in the release build.

## M8.1c: Bots and network conditions for online scenarios

Depends on: M8.1b  
Gate: none

- **Bots:** a scenario can start extra headless clients running a named bot routine (connect, log in with the in-memory store, walk a path, press keys at set ticks, report what it saw), and wait on their reports; all are killed at the end, also after a failure or timeout.
- **Network conditions:** the harness can add a one-way delay, jitter and a drop rate to one bot's packets (data per scenario), implemented in the client's send and receive path, debug builds only.
- **CI time:** the PR measures the CI time the online scenarios add per run, and the plan's CI ceiling is set from it: online scenarios together add at most 5 minutes to a CI run (estimate until measured; `ubuntu-latest` only, within the free minutes). A task whose scenarios would pass the ceiling trims them or asks first. The PR also reads the month's Actions minutes used so far (`gh api` billing endpoint, or the repo's Insights if that needs a paid plan) and states the projected month against the free quota.
  - **Measured (M8.1c):** the 10 online scenarios of M8.1b took 37.6 s of a CI run (PR #284's run 51769757938, from the log's line times; the whole scenario step 851 s). The ceiling stays at 5 minutes for all online scenarios together, now measured rather than estimated; M8.1c's bot scenarios, paced to real time, added 32.4 s (10 scenarios, PR #298's run 51782516126), so all 20 online scenarios took 64.5 s of that run's 674 s scenario step; after review round 2, 13 bot scenarios took 45.2 s and all 23 online scenarios 79.4 s of run 51792042585's 792 s step; after review round 4, the 15 bot scenarios took 46.8 s and all 25 online scenarios 71.8 s of run 51816943136's 703 s step (6b45127); so far (after review round 7, which added `online_bot_transport_closed` 2.5 s and `selftest_online_bot_stopped_mid_routine` 1.6 s), the 17 bot scenarios took 50.1 s and all 27 online scenarios 80.9 s of run 51825996118's 684 s step (a18a7b2). The repo is public, so its `ubuntu-latest` minutes are free (every run's `timing` reads 0 billable ms); the billing endpoint needs a `user` token scope this setup doesn't have.

Acceptance:
- Scenario: a bot connects, walks a path and reports; the scenario sees its report; both processes are gone at the end.
- Scenario: with 50 ms one-way delay on a bot, its measured ping is 100 ms ± 2 ticks; with a 10% drop rate on the unreliable channel the reliable messages still all arrive in order.
- Scenario: a bot killed mid-scenario is reported as gone, not as a pass.
- The PR records the CI time added by the online scenarios so far and the ceiling.

## M8.2a: Backend client: items, next id, character create and delete

Depends on: none  
Gate: none

Note: PR #248 (the contract refresh this task builds on) is merged.

- `PlayerBackendClient`: `POST /characters` (name, class; 201, 409 name taken read as `Conflict`, 422 the account's character limit read as `Rejected`, and the docs say so) and `DELETE /characters/{id}`; `GET /characters/{id}/items` (a player's read: chest contents empty and no generator).
- **A player client from a token** (server use, Decisions): a `PlayerTokenClient` built from an existing session token (only those two reads, so the token can't be used to log out or write), for the town's join check (`GET /accounts/me`, `GET /characters`); the token is never logged or put in an error message, and the client is disposed after the check.
- `GameServerBackendClient`: `GET /characters/{id}/items`, `PUT /characters/{id}/items` with the version read (409 stale, shared with progress and skill writes), `GET /items/next-id`.
- The item shapes as the contract writes them (inventory, equipment and rune board slots, pending chests, `enhancementRng` as four unsigned 64-bit words), read strictly like the rest of the client.
- `ContractChecker`'s reviewed player writes already include character create and delete; the new operations get their conformance entries.

Acceptance (as M7.4's, `plan/M7-backend.md`):
- Unit tests with the fake handler: method, path, headers and exact JSON for each new operation; contract-shaped answers parsed (a word above 2^63 in the generator, an item id of 2^53 − 1); every failure kind each one can answer; a write answer that doesn't hold what was sent is a bad response.
- Unit test: a client built from a token sends that token as `Authorization: Bearer` and nothing else, and no failure message contains it.
- The conformance test covers the new operations and fails red-first when one of them is removed from the contract copy in the test.
- The conformance checker applies the answer rules (only `description` and `content` keys, only `application/json` on success, only `ProblemDetails` or `HttpValidationProblemDetails` bodies on errors) to every player read the client calls, not only the pinned ones; "called" counts only `Caller.Player` operations, so a read the client calls only as the game server still needs a pin; each rule has a drift case.
- Live check recorded in the PR: create a character, read and write its items with a stale version refused, read `next-id`, check a session token's account and characters through a `PlayerTokenClient`, delete the character.

## M8.2b: Character load and save rules (engine-free)

Depends on: M8.2a  
Gate: none

- **Character record** in `Ashgate.Online`: one player's stored state as the game holds it: level and EXP (`LevelProgress`, the backend's `xp` holding the EXP toward the next level, M7.4 working assumption), skill tree and skillbar (`SkillTree`, `Skillbar`, branch), items (`PlayerItems`: inventory, equipment, rune board, pending chests, the enhancement generator `LootRngState`), and the backend's `currency`, read and written back unchanged (Decisions). Mapping from the backend's reads and to its writes; a new character (no skills stored) gets the basic set and an empty bar.
- **Load rule** (backend M7.3c, SR 2026-12-23): a stored item or chest row that doesn't fit the current data (unknown definition, gear or rune count above 1, a material in another rarity, a stack above its size, a rune in a board slot past `RuneBoardSlots`) stays stored unchanged, is unusable, keeps its slot occupied (nothing else is placed there), is logged once, and is written back unchanged on every save; a chest holding such a row, or more stacks than `InventorySlots`, stays pending and can't be opened. Nothing is trimmed, merged, split or dropped. Reads out of range (level, rank, slot) are clamped or refused before any table is indexed (M7.4).
- **Item ids:** `ItemSession` takes the authority's start value (from `next-id`, later a range, M8.5c) before any item is loaded or issued; an item whose id another live player already holds gets a new id from the authority, with a log line, whenever it arrives in a bag: at load, through a trade and through a pick-up. The counterpart's in-flight copy of the same trade doesn't count as another holder (traded items keep their ids).
- **Data limits** checked when the data loads (sanitizing with one line each): definition ids at most 64 characters, equipment slot ids at most 32 and at most 32 slots, `EnhancementTuning.MaxLevel` at most 20, `InventorySlots` at most 500; chest tables roll at most `InventorySlots` stacks (already sanitized in M6; kept).
- **Pending chest cap:** at most 200 unopened chests per player (data, never above the backend's `Items:MaxPendingChests`, default 200); a chest past the cap isn't given and the caller gets a "chest cap" refusal to show (SR, 2026-12-23).

Acceptance (unit tests):
- A full record (items in all three places with gaps, a material stack, enhanced gear, two chests, a generator word above 2^63, skills with ranks and picks, a branch at level 10) maps to the write shapes and back unchanged.
- Each load-rule case: the unusable item keeps its slot, nothing is placed there, and the next write carries it unchanged; a chest with an unusable row, or larger than the bag, can't be opened and stays.
- Duplicate ids across two loaded players: the second gets a new id and a log line; the authority's start value is respected (an item loaded at the start value minus one is accepted, and the next issued id is the start value).
- Each data limit refuses one past its edge with one line and accepts the edge.
- The chest cap: chest 200 is given, chest 201 is refused with the cap refusal.
- Duplicate ids on arrival: an item arriving by pick-up with an id another live player holds gets a new id; an item arriving by trade keeps its id while the giver's record still holds it in that trade's phase 1; the currency read is written back unchanged.

## M8.2c: Character store and save queue (engine-free)

Depends on: M8.2b  
Gate: none

- **`ICharacterStore`**: read each part (character, skills, items), write each part (progress, skills, items) at the character's version, and read the next item id; no character list (as built in M8.2c); two implementations: over `GameServerBackendClient`, and in memory (versions, 409 on a stale version, an optional injected failure per call for tests, a log of reads and writes in order).
- **Save queue per character** (M7.4 hand-offs): at most one write in flight per character across progress, skill and item writes; new changes wait for the next write and are never folded into one still unsettled; `Unreachable`, `UnexpectedStatus` or a cancelled write resend the exact same request with a delay (data, estimate 1 s, 2 s, 4 s, capped at 30 s) until the outcome is clear; a `Conflict` on a resend is settled by a fresh read (holds what was sent: landed). A `Conflict` the queue can't explain that way (one holder per character, Decisions) stops writing that character, keeps its state in memory, raises an alert the server logs, and never redoes from the read. A `NotFound` (the character was deleted while online) stops writing it, alerts, and the server removes the player with a notice. Any other answer to a resend stops writing that character and alerts, except a refused server key (401/403), which is resent like `Unreachable` (M8.2c working assumption 10 in `progress.md`). A level-down below 10 with a branch is the skill write clearing it, then the progress write with the returned version, retried until it lands.
- **Release on leave:** the store tells the caller when a character's last write has settled, so the town can hand it to a dungeon (assumption 4); a server that stops waits for every queue to settle, up to a timeout (data, estimate 30 s), and logs any character still unsettled.
- **Trade barrier** (with M8.7a): the task defines and tests a barrier across two characters' queues: no post-trade write of either side and no phase 2 until both phase-1 writes settled, and a stopped side blocks the other's phase 2.

Acceptance (unit tests, in-memory store and a fake backend client):
- Two changes while a write is out: one write in flight, the second carries both changes after the first settles; no write ever carries a change twice after a lost answer and a resend.
- Lost answer cases: a resend after `Unreachable` lands once (the version lets only one in); a `Conflict` on a resend whose fresh read holds what was sent counts as landed.
- An unexplained `Conflict` (another writer injected) stops writes for that character with an alert and no further write, and the state in memory is unchanged; a `NotFound` does the same and reports the removal.
- A progress write and a skill write for the same character never overlap.
- The level-down sequence lands in order, and a failed second write is retried.
- Settle and shutdown: the release signal fires only after the last write settled; shutdown waits and logs what didn't settle.

## M8.2d: Login and character select

Depends on: M8.2a  
Gate: none

- **Boot flow** (release builds; assumption 1): `Main` shows a login screen instead of the test room: dev login by name (the backend's name rules shown as placeholder hints), then the character select screen. Debug builds show the same screens with an "offline test room" button. Scenarios still switch straight to their scene.
- **Character select:** the account's characters (name, class, level, branch, and optionally a summary of the equipped gear and the waiting chest count from the player's `GET /characters/{id}/items`, whose chest contents are empty and generator null), create (name, Warrior only), delete (with a confirm), and Enter world (handled by M8.2e; until then it says "not connected"). The backend's answers are shown as short placeholder messages (name taken, limit reached, unreachable, log in again).
- **Client rules** (M7.4): one long-lived `PlayerBackendClient` per process, disposed at exit; the base URL from the client configuration with a fallback; a second login blocked while one is out; account and character list read only after the call returned; `Unauthorized` sends the player back to the login screen; logout returns to login even on 401. Calls are cancelled when the screen closes, and the cancellation is caught.
- **Tests without a backend:** the screens talk to an interface above the client, with a fake for scenarios.

Acceptance:
- Scenario: with the fake, log in, create a character, see it listed, delete it after confirming; a taken name and the limit show their messages and change nothing.
- Scenario: an `Unauthorized` answer to the character list returns to the login screen; a second login press while one is out sends one call.
- Scenario: the debug build's offline button opens the test room; every existing scenario still passes.
- Item reads from the backend happen only on these screens (assumption 13): a scenario with the fake counts the player client's item reads, which stop once Enter world is pressed.
- Local check recorded in the PR: the release export (`Windows Desktop`) boots to the login screen (its log shows the login screen ready, not the test room), and has no offline button.
- Live check recorded in the PR against a local backend: log in, create, list, delete, log out.

## M8.2e: Joining the town

Depends on: M8.1c, M8.2c, M8.2d  
Gate: none

- **Town scene** (assumption 2): `scenes/town/Town.tscn` from existing kit pieces and primitives, with a spawn point and the dungeon archway (inactive until M8.5b). `PROVENANCE.md` rows for anything new.
- **Join, verified** (Decisions, assumption 14): Enter world connects to the town and sends a join message (the session token and the character id). With the backend store the town checks the token with `GET /accounts/me` and `GET /characters` through a `PlayerTokenClient` built from it (M8.2a), refuses a character that isn't the account's, and keeps the account id, name and role with the player; the token is dropped after the check. The backend being unreachable refuses the join (no fallback to trust). With the in-memory store the join goes through a check faked like the backend's; there is no unchecked join (`trustJoins` isn't built).
- **Lease** (assumption 5): one character online per account; a newer join for any of the account's characters replaces the older connection (told why), and the server keeps its in-memory record (never reloading while a save is pending); a join for another account's character is refused.
- **Load and spawn:** the server reads the character through its store, builds the player's session state (`SkillSession`, `LootSession` and the item id authority from M8.2b), spawns the player's node with a server-assigned `PlayerId`, and sends the client its own state (level, EXP, skills, skillbar, items with the player blanking, the chest count; assumption 19), which the client puts into its local session holders for display; the client loads the town and takes control of its player (owner-simulated in town, assumption 3).
- **Leave:** on disconnect (dead after the timeout, assumption 5) or logout the server saves through the queue, removes the player and ends the lease once the save settled.
- **HUD in town:** HP, MP, level and the skillbar show the server's values for the player.

Acceptance:
- Online scenario `town_join`: the client logs in (in-memory store with one character at level 7 holding two items), joins, and its HUD shows level 7; the inventory window lists the two items; the server holds one player node with the character's `PlayerId`.
- Online scenario: a join for another account's character is refused (the in-memory store's check faked like the backend's); a second join from the same account (a bot), for the same or another of its characters, replaces the first connection, which is told why, and the store sees no read for the first character while its save is pending.
- Online scenario: a client that disconnects is saved (the in-memory store's version rose and holds the state) and removed from the town.
- Online scenario: after joining, the client's item state comes only from the server (assumption 13): the fake player backend's item read count stays the same while the player is in town, and the items shown are the server's.
- Live check recorded in the PR against a local backend: join, a join with another account's character refused, quit, and the backend shows the saved state.

**Split** (M8.2e task chat, 2026-12-26): too big for one PR, so it runs as three, engine-free part first, each with its own issue. Together they cover the list and acceptance above; a task that depends on M8.2e waits for all three.

### M8.2e1: Join rules (engine-free)

Depends on: M8.2c, M8.10a  
Gate: none  
Issue: #253

- **Join messages** in the codec (protocol version 8): the client's join (session token and character id; its text form never shows the token) and the town's answer (joined, with the player id, character id and name, or a refusal saying why). New goodbye reasons: replaced by a newer join, character deleted while online, progress can't be saved.
- **Join check** above the backend client: with the backend, the player's own session through a `PlayerTokenClient`, disposed after the check (which drops the token); a backend that doesn't answer refuses the join. For the in-memory store, a check faked like the backend's (sessions with their account; the account's characters read from the store at each check, as the backend's list is read at each join). There is no unchecked join (`trustJoins` isn't built: the faked check covers every scenario).
- **Joins and leases** (`TownJoins`): check, read all three parts, load under a new server player id (`CharacterSaves.TryLoad`), and make the one `ServerPlayer` per lease from the record and the session's generator. One character online per account: a newer checked join ends the older connection (told why); for the same character it takes over the held lease without reading it again, even while its leave save is out (`CharacterSaves.KeepHeld`); for another character the first leaves before the second is read. A leave freezes the player (`FreezeReason.Leaving`), saves it and ends the lease once the save settled; one whose save can't go through stays held and frozen and refuses joins until the server restarts; one deleted while online is removed with a notice, and so is one whose writes stop while online (refused, or another writer), which stays held. A join for a held character is refused before anything of the account's is replaced. A kicked or refused connection's joins are ignored until it closed. Item ids start from the store's next id before the first join is taken. A shutdown refuses joins still being checked and saves every player.
- **Join load checks** (the M8.2b review hand-off): a stored skill above the character's level or without its prerequisite is kept as stored, not learned; a branch stored below the advanced level is cleared and its skills dropped with their points refunded, as a level-down does (`SkillTree.KeepBranchFor`); skills costing more points than the level earns are kept with a log line. Every row kept as stored holds back what its stored ranks cost, up to the skill's max rank (for a basic-set skill, learned at rank 1 anyway, its ranks above 1; for a skill id the tree no longer has, all its stored ranks, since a data change could bring it back) until the player changes that skill, so those points can't be spent twice.

Acceptance:
- Unit tests: the join messages round-trip, fill their limits and refuse bad shapes; the session check against a fake backend (joined with the account and role, another account's character refused, 401, unreachable, a cancelled check, no detail holds the token, the token client disposed); `TownJoins` (a join loads once and sends the player's state; joins before the item id start are refused, and taken once it started; another account's character, a bad session and an unreachable check are refused with nothing read; a second join on one connection; a leave freezes, saves and lets go; requests handled by the `ServerPlayer` are what the leave save stores, the generator included; a newer join for the same character reads nothing, also while the leave save is out; one for another character reads only that one; a join still being read is replaced by a newer one; a connection that leaves mid-check loads nothing; a held character refuses joins; a character deleted while online is removed; one whose writes stop while online is removed and stays held; a kicked connection can't join again before it closes; a shutdown); the load checks, with the points kept-as-stored rows hold.

### M8.2e2: The town scene and joining in the game

**Split** (M8.2e2 task chat, 2026-12-26): still too big for one PR, so it runs as two: the town server's side first (M8.2e2a, #304), then the town scene and the client's Enter world (M8.2e2b). Together they cover M8.2e2's list and acceptance below; M8.2e3 waits for both.

- The town scene, the town server's glue (`TownJoins` in `TownServer`; the store and the join check from the configuration, `SaveTuning` from it with logged fallbacks; the stop waits for the saves, and a second Ctrl+C forces it), the client's Enter world (the login's session token, connect, join, the server's state into the local session holders, load the town, take control of the player), and the HUD in town. The bullets of M8.2e above, except the second join and the live check.

Acceptance: the `town_join` scenario, the refused join for another account's character, the disconnect that is saved and removed, and the item reads that stop in town (M8.2e acceptance 1, the first half of 2, 3 and 4).

### M8.2e2a: The town server's joins

Depends on: M8.2e1, M8.1c
Gate: none
Issue: #304

- The town server's glue: `TownJoins` in `TownServer`, with the store (the backend with the server key, or the in-memory store) and the join check (the player's own session, or the in-memory store's faked check) from the configuration; `SaveTuning` and the item id start retry from the configuration with logged fallbacks; join answers, the player's state, refusals and kicks sent; the stop waits for every held character's save (`TownJoins.Update` runs until `ShutdownDone`), a second stop request (Ctrl+C, `quit`, a close) forces it with a line naming the characters that may not be saved, and the not-saved notice at shutdown comes from the `UnsettledAtShutdown` alert.
- Every kicked peer (`PeerKicked`) and every peer refused with `Close` reaches `TownJoins.Leave`, whichever way the glue closes it (the Godot 4.8 source shows a forced `disconnect_peer` emits no `peer_disconnected`, so the force-close calls it itself); a refused peer starts leaving in the registry, so the leaving timeout frees it if the close never completes.
- The in-memory store refuses what the backend refuses on writes (M8.2c review): the backend's skill and item checks (id patterns, the skillbar's learned skills one slot each, no duplicate modifiers, single worn gear and placed runes, a rune without a level), from one limits class the record reads too.
- The server boot skips the login screen, and a server process never builds a player `AccountHost.Service` client (M8.1b round 6).
- The client connection sends the join, keeps the town's answer and the player's own item and skill state, and ignores a refusal once it joined; a failed connect ends its session, so a later quit keeps the failed status (M8.1b round 3).
- The M8.2e1 review's engine-free nits on #304: each join's cancellation source disposed once its call ended, the token client factory's failure answered as "check unavailable", a stored name the join answer can't carry refused, EXP and level changes refused while the player is frozen for leaving, the item id start retry in the configuration.
- Added by its review rounds: a per-connection cap on extra joins (`TownJoins.MaxExtraJoins`), same-tick joins of one account sorted by arrival order, a stop forced just before Windows' console close limit, and a boot warning for a release build on the in-memory store.

Acceptance: online scenarios (a client connection sends the join; the game's Enter world is M8.2e2b): a join for a level 7 character with two items answers joined with the player id, level 7 and the two items, and the town holds one lease (the server half of M8.2e acceptance 1); a join for another account's character is refused with nothing read and the closed connection reaches the town (the first half of 2); a client that disconnects is saved (the store's version rose and holds the state) and removed (3); a stop waits for a held save, and a second stop forces it; a save past the shutdown timeout gives the not-saved notice.

### M8.2e2b: The town scene and Enter world

Depends on: M8.2e2a, M8.2d  
Gate: none  
Issue: #308

- The town scene (M8.2e, "Town scene"), the server's player node for each lease with its server-assigned `PlayerId` (set before the node is added to the tree; a change while it is in the tree is refused with a warning, M8.6a review round 2), the client's Enter world (the login's session token, connect, join, the server's state into the local session holders, load the town, take control of the player), and the HUD in town (HP, MP, level and the skillbar show the server's values).
- The join hand-offs on #253 from M8.2d's and M8.1b's reviews (Enter world while the delete confirm is open, a deleted character on join, the list locked while a join is out, a fresh press for Enter world; host names resolved off the main thread; `DataVersion.Current` worked out at boot).
- The client handles the `NotYourCharacter` and `CharacterGone` join refusals the same way: reload the character list with a short message. A character deleted elsewhere before the join gets the first (the check's list no longer has it), and one deleted between the check and the read gets the second.
- The rest of M8.2d's list (`docs/progress.md`, M8.2d entry): Enter world as a busy action with Delete and Log out blocked while a join is out; an accessor for the session token that is never logged (`PlayerBackendClient.SessionToken` is internal); the join's call kept off the screen's view token, so the scene change doesn't cancel it; a way back to the login screen from the town (logout from the system menu), which clears `PlayerController.Local`; double-click or Enter on a character enters the world; a click on the list's empty area (`ItemList` `EmptyClicked`, whether Godot 4.8 clears the selection there is unchecked) updates the buttons; the delete confirm row hidden on join; the test room holding a live session (Offline from the select view); no Cancel button for the 10 s call timeout yet (with the Steam login, M8.9b).
- The skill window against the server's skill state (M8.2e1 review hand-offs on #304): rows kept as stored and a level-up (re-run them on a level change, or refuse Unlock and Rank up on a kept skill with a message; asked on #52), points held by a row in a branch the character didn't choose, a tree reset with kept rows, the window's Unlock and Rank up from each skill's reservation (the skill state message carries it), and a prerequisite-refused kept row whose points block ranking up its prerequisite. `SkillTree.cs` is a freeze search trigger path (M6.9).
- Joins before the item ids start are refused at once with `ServerStarting` (M8.2e1): scenarios join after the town is `Ready`, and no client retries before M8.2e3.

Acceptance: the `town_join` scenario (the client logs in with the fake, joins, its HUD shows level 7, the inventory window lists the two items, the server holds one player node with the character's `PlayerId`), and the item reads that stop in town (M8.2e acceptance 1 and 4).

**Split** (M8.2e2b task chat, 2026-12-26): too big for one PR, so it runs as two: the town scene and Enter world first (M8.2e2b1, #308), then the skill window against the server's skill state (M8.2e2b2, #311). Together they cover M8.2e2b's list and acceptance above.

#### M8.2e2b1: The town scene and Enter world

Depends on: M8.2e2a, M8.2d  
Gate: none  
Issue: #308

- M8.2e2b's bullets above except the skill window one: the town scene, the server's player node per lease, Enter world, the HUD in town, the #253 join hand-offs, the two refusals handled alike, the rest of M8.2d's list, and joins after `Ready`.
- The #308 hand-offs from the M8.2e2a review: a refused join shows the refusal, not "Lost connection"; a joined player dropping without a goodbye is saved (a scenario); `SendJoin` checks the token first, and a join answer timeout; an `AlreadyJoining` refusal is never taken as the join's answer; a goodbye sent with the join's answer stops the town from loading (the client acts on a tick's messages only after all of them are handled; the server-side fix is M8.2e3's).

Acceptance: M8.2e2b's.

#### M8.2e2b2: The skill window against the server's skill state

Depends on: M8.2e2b1  
Gate: none  
Issue: #311

- M8.2e2b's skill window bullet, and the ledger row on the skill state message's `PointsSpent`. `SkillTree.cs` is a freeze search trigger path (M6.9).

Acceptance: unit tests for each kept-row case; the skill window in town shows the points the server allows (a scenario with a character loaded with a kept row).

Built (M8.2e2b2 task chat, 2026-12-26): a kept row of a known skill is learned as stored (`SkillTree.RestoreKept`) after a level change and after each tree request, once its level, prerequisite and branch allow it and its held points cover it (the #52 recommendation: restore on the level change); a row in the branch not chosen holds no points, and choosing a branch frees the other one's; a reset keeps the kept rows and their points (working assumption 11 on #52) and the window says why points are held; a rank of a prerequisite may use the points held by kept rows needing it, and a row whose points it needed is dropped for good; the skill state message carries each skill's held points (protocol version 10: 9 on its branch, bumped at the merge with M8.2e3, which also set 9).

### M8.2e3: Replacing joins, bot logins and the live check

Depends on: M8.2e2b1  
Gate: none  
Issue: #305

- Bots log in and join (a bot is a test run that must use the client's join path; a `signal <name>` input line so a scenario can hold a bot), and the scenario where a second join from the same account replaces the first (M8.2e acceptance 2, second half).
- Two joins of one account whose checks finish before the same `TownJoins.Update` (#308, M8.2e2a review round 4): the older one is attached (sent "joined" and its state) and then kicked in the same tick. Keep only the newest arrival per account among the checks completed that tick and refuse the rest as `Replaced` without attaching them; a `TownJoins` unit test checks the older peer gets no `PlayerJoined`.
- Retrying a refused or failed join (a `ServerShutdown` goodbye before the welcome is worth retrying; an automatic retry never follows a `ReplacedByNewerJoin` goodbye, or two clients of one account would take the character from each other) within a time budget per Enter world press (`enter_world_budget_ms` in `user://online.json`, retries included), with the data refusal warnings capped like the server's and the server's warning budget per peer address; child-process lines printed when a scenario times out or crashes; the backend address in `user://online.json` with the project setting as the fallback.
- The live check against a local backend (M8.2e acceptance 5).
- A town-wide cap on join checks in flight, and a join rate limit per peer address (M8.2e2a review round 1, #305; the per-connection budget of extra joins is in M8.2e2a).
- A character write the backend always refuses (a deterministic 4xx other than 404 and 409, for example more than 64 skill rows) kicks with "can't be saved right now" and holds the character until restart, then again after each restart: tell it apart in the notice and the log, and consider refusing the load when the kept rows already pass the backend's limit (M8.2e1 review round 6, #304).
- M8.12 round 5 leftovers (#253): every config loader keeps what it loads, and `data_files_stay_loaded` checks every cached config file, not only the listed paths; a cap on child-process lines per run in `tools/run-scenarios.sh` (full lines for the first one or two failures); non-leak ERROR lines printed once on an "errors in the log" failure; `ClientConnection.WarnDataRefusal` logs the version the hello carried, not `DataVersion.Current`.
- M8.1c round 12 (#253): `online_bot_delay`'s comment says the ping includes up to one server tick, and its relative check is dropped or states its real spread (90.4 to 114.5 ms over 8 CI runs).

## M8.2g: Server select

Depends on: M8.2e3 (it builds on the `user://online.json` that M8.2e3 extends with the backend address)  
Gate: none  
Issue: #314

The connection flow SR set on 2026-12-26 (design.md, "Connection flow"): login, server select, character select, then the town.
- After login, a server select screen lists the servers and is shown even when only one is listed. Picking a server leads to the character select screen, and Enter world joins the picked server's town. It replaces the single configured town address.
- An account's characters are the same on every server, so the character list doesn't depend on the server picked.
- The list comes from the client configuration, with one server for now (a list from the backend later). Player-facing text is a placeholder, recorded in `PROVENANCE.md`.
- Entering in the town a character was last in waits for a second town (design.md). With one town, Enter world keeps today's spawn point.

Acceptance: a scenario logs in with the fake, sees the server select screen with one server, picks it, sees the character select screen, and Enter world joins that server's town (the `town_join` path). Every existing scenario passes, with the ones that go through login updated for the server select step. Where a return from town lands (server select or character select) and where the debug build's offline button goes are not decided: the task records its choice as a working assumption.

## M8.2f: Verification through the backend's server check

Depends on: M8.2e, backend BE-1  
Gate: none

- The town (and the dungeon, M8.5b) checks joins through BE-1 (as the backend shapes it) instead of calling player endpoints with the player's token; the town no longer receives the session token.
- `GameServerBackendClient` gains the check with its conformance entry.

Acceptance:
- Online scenario (in-memory store with the check faked): a join for another account's character is refused; a join for the player's own character passes; the role reaches the server's player record.
- Unit tests for the new client call (as M8.2a); a check that the join message no longer carries the session token.
- Live check recorded in the PR: a second account can't join as the first account's character.

## M8.3a: Town presence

Depends on: M8.2e  
Gate: none

- Each client sends its player's pose and state each tick with a sequence number (position, facing, the motor's state that drives the pose: moving, jumping, dodging, holstered sprint), with the input frame; the server checks it against a speed cap per motor state with slack and no teleports (data), and keeps its own copy.
- The server sends each client snapshots of the other players near it (assumption 3); clients spawn, interpolate and despawn the others' nodes (a presentation-only player: no input, no hitboxes, no outcome code), with the name above them (placeholder look).
- Players joining and leaving appear and disappear for everyone in town.
- Cost stated in the PR: bytes per second per client with 4 and 16 players in town (measured on one PC).

Acceptance:
- Online scenario `town_two_players` (the scenario's client and one bot): the bot walks a fixed path; the scenario's client sees the bot's node follow it within the interpolation delay plus 2 snapshots; the bot dodging shows the dodge pose.
- Online scenario: a report over the speed cap is clamped by the server and the others see the clamped pose; the clamp is logged at the rate limit; the bot walking, sprinting holstered, jumping and dodging logs 0 clamps.
- Online scenario: the bot leaving removes its node on the scenario's client.
- Scenario (no combat in town, assumption 2): in town the client presses LMB, RMB, skillbar key 1, Q and F on set ticks; the motor stays out of attack, skill, guard and down attack states, no activation is opened (the local `HitPipeline`'s opened count stays 0), and MP and cooldowns don't change; Space, Shift and the holstered sprint each change the motor's state.

## M8.3b: Chat rules (engine-free)

Depends on: M8.1a  
Gate: none

- **Routing** (assumption 7): in town, "nearby" reaches the players within range of the sender (positions from the server), "party" reaches the sender's party; in a dungeon every message goes to the party; system lines go to one player. The party lookup is an interface (M8.4a provides it).
- **Limits:** message length (data), rate per player (data), empty or control-character messages refused; a muted player's messages are refused with a reason (the mute itself is M8.8b).
- **Commands:** a message starting with `/` is a command, parsed into a name and arguments and handed to a registry (`/invite`, `/leave`, `/trade` and the GM commands register later); an unknown command answers with a system line.
- The codec gains the chat messages.

Acceptance (unit tests):
- Nearby: a player at the range edge receives, one just past it doesn't; party messages reach every member wherever they stand in town and nobody else; a dungeon message reaches only the party.
- A message over the length, a sixth message inside the rate window, an empty one and one with control characters are refused with their reasons; a muted sender is refused.
- `/` commands reach the registry with their arguments; an unknown one answers with a system line.

## M8.4a: Party rules (engine-free)

Depends on: M8.1a  
Gate: none

- **Parties** (assumption 6): invite, accept, decline, leave, the leader removes a member, the lead passes when the leader leaves, a party of one dissolves; size limit (data, 4); one party per player; invites expire (data); an invite to a player already in a party, to oneself or past the limit is refused with a reason.
- **Ready check and freeze:** a ready check per party (each member ready or "not now"; "not now" cancels it without changing membership; at most one per 10 s per party, data), and a frozen state from the check until the handoff in which invites wait and a leave, disconnect or `/remove` cancels the start and then applies (assumption 6).
- **Disconnects:** a member who disconnects from town leaves the party; one who drops from a dungeon stays a member while the reconnect window runs (assumption 5).
- Provides the party lookup for chat routing (M8.3b) and the roster for a dungeon start (M8.5b). The codec gains the party messages.

Acceptance (unit tests):
- A party of 4 refuses a fifth; an invite to someone in a party, to oneself and an expired invite's accept are refused.
- The leader leaving passes the lead to the longest-standing member; the last member leaving dissolves the party.
- A ready check with one "not now" cancels and keeps all four members; with all ready it completes; a leave during the frozen state cancels the start, then the member leaves; a `/remove` during it cancels the start, then removes the member; a second check inside 10 s is refused.
- A town disconnect removes the member; a dungeon drop keeps them until the window ends.

## M8.5a: Dungeon instance rules (engine-free)

Depends on: M8.1a  
Gate: none

- **Instances:** the town's instance manager hands out a port from a configured range and refuses a new instance past a maximum (data, default 4, estimate; M8.5b sets it from its measurement) with a reason the party sees; one instance per party; lifecycle starting, ready, running, ended, exited, failed, with a start timeout (data) after which the instance counts as failed.
- **Character holders:** which characters each instance holds, released only when the instance reports each one saved (or, for a failed instance, once its process is confirmed gone).
- **Join tokens:** one random token per roster member, one use, with an expiry (data, estimate 60 s); a fresh token can be issued for a roster character (reconnects, assumption 5); the dungeon accepts a join only with a valid token for a roster character.
- **Control link messages** between the town and its dungeon processes (ready, player saved, player left, run ended, mute changed, id range, party chat line, drop player with a reason (a same-account join, a Moderator kick), shutting down; the roster carries each member's role and mutes), carried by the same codec; the instance secret on the dungeon's command line authenticates the link.

Acceptance (unit tests):
- The port pool never hands one port to two live instances and gets ports back when an instance exits; the maximum refuses the next start.
- A token works once, not after its expiry, and not for another character; a forged token is refused; a fresh token for a roster character works and the older one no longer does.
- A start that misses the timeout ends as failed and frees its port only after the process is confirmed gone; its characters are released only then.

## M8.10a: Server-decided item and skill requests (engine-free)

Depends on: M8.1a  
Gate: none

- **Requests** with their results, in `Ashgate.Online`, handled by a server-side handler that applies the existing engine-free rules to the server's own `PlayerItems` and `PlayerSkills`: equip, unequip, split, drop (to the floor through the server's `GroundLoot`; refused in town, assumption 2), enhance, open a chest (a named one or the oldest), place and remove a rune, unlock and rank up a skill, pick a milestone modifier, choose the branch, reset the tree, set and clear a skillbar slot.
- **Server context, never the client's:** whether a run is active (rune board, enhancement and the tree reset are refused during a run), whether the player is in town, the player's level (the authority sets the equipment level whenever the level changes), the branch rules (level at least `AdvancedLevel`, branch still null for a choice), and a list of frozen items and a frozen player (open trades, the archway ready check; M8.7a and M8.5b fill them; M8.6h1's reserved thrown slots were replaced by M8.6h3): a request touching a frozen item, or any request from a frozen player, is refused. `ChangeBranch` is not a request (a Dev command in M8.8a).
- Every item id a request names is checked against that player's own items (assumption 19).
- Each result is the new state or a refusal reason the client shows; a request that changes nothing changes no revision. Requests are rate limited per player (data, estimate 20 per second).
- The codec gains the request and result messages.

Acceptance (unit tests):
- Each request applies the same rule as the M6 button handler did (same outcome on the same state), and each refusal reason the rules have comes back.
- A rune place, an enhancement and a tree reset are refused while the server's run is active, whatever the request says; a drop is refused in town.
- A level change sets the equipment level at once, and an item needing that level can then be equipped.
- A branch choice below the advanced level, a second branch choice, and `ChangeBranch` sent as a request are refused.
- A request touching a frozen item, and any request from a frozen player, are refused with their reasons; a request naming another player's item id is refused.

## M8.10b: Item and skill windows send requests

Depends on: M8.10a, M8.2e  
Gate: none

- Online, the inventory window (I) and the skill window (K, with the rune board tab) send M8.10a's requests and show the server's state; their button handlers no longer call the rules, and `Refresh()` no longer calls `SyncItems()` every rendered frame (state is applied when the server's state arrives). Offline (debug test room), the windows use the local handler with the same requests.
- Refusals show where the action was (placeholder text); the full-bag chest notice shows in the inventory window (M8.3c moves it to chat).
- The town saves after a request that changed a character (assumption 4).
- **Stored skills' messages** (M8.2e2b2 review): today the skill window's let-go message comes from the local tree's `KeptRowReleased(id, false)` and the reset message's held count from the local `ReservedPoints`; once the handlers stop calling the rules, both must come from the server's state. A let-go is a skill whose `Held` share was in the skill state before a request and is gone after it, without that skill appearing in `Learned`; its stored rank is worked out from that share. The reset message reads the server's held total (`Held` and `HeldOther`). `town_skill_window_let_go` moves to the request path; it isn't deleted.

Acceptance:
- Online scenario: equip, unequip, split, enhance, open a chest, place and remove a rune, rank up a skill and set a skillbar slot, each from its button, change the server's state and the store's saved state; Drop in town shows the refusal.
- Online scenario: a request refused by the server leaves the client's window showing the server's unchanged state and the reason.
- Scenario (offline test room): every M6 inventory, enhancement, chest and rune board scenario still passes through the local handler.
- A check that no window code calls `SyncItems` from `Refresh` (a scenario counting state applications per rendered frame while a window is open: 0 without a state change).
- Online scenario: in town, the equipment, enhancement levels, chest count and chest opening the windows show come only from the server's messages (assumption 13): no backend item read is made from the client while joined (M8.6g checks the same in a run).

## M8.6a: One world clock and player ids

Depends on: none  
Gate: none

Solo-testable groundwork for the dungeon server; no networking.
- **One world clock:** one provider of the world tick for gameplay (claims, throws, `GroundDrop.LandedTick`, enemy ticks, the run), the server's tick in M8; nothing outside it calls `Engine.GetPhysicsFrames()` for gameplay (scenario steps and presentation may).
- **One player id:** the run's roster, `RunTracker`, `RunExp`, the grades and the chests key players by `PlayerController.PlayerId`, not node instance ids; hit claims and events name entities by an id the authority assigns (players by `PlayerId`, enemies by an entity id), not `GetInstanceId`.
- Two player nodes sharing a `PlayerId` in one scene log a warning once per pair, and the second is left out of the run (as `Players()` does today).

Acceptance:
- Scenario: a ground drop's landed tick and a claim on the same tick read the same clock (`landed tick == claim tick` for a drop picked up on the tick it lands).
- Scenario: a run's EXP, grade and chests still go to the right player after the scene switch (keyed by `PlayerId`); two nodes with one `PlayerId` log the warning once.
- Every existing scenario still passes.

## M8.3c: Chat in the game

Depends on: M8.3a, M8.3b, M8.10b  
Gate: none

- **Chat window** (placeholder look, bottom left): Enter opens the input line and takes the input gate; Enter sends, Esc cancels; Tab switches between nearby and party in town (party greyed out when not in a party); in a dungeon the channel is party only. Lines show the channel, the sender and the text; system lines in their own colour.
- The server routes through M8.3b's rules; refused messages show their reason as a system line.
- **System notices:** the full-bag notice for a chest that doesn't fit and the chest-cap notice (backend M7.3c, SR 2026-12-23: "the inventory has no space, clean it") move from the inventory window (M8.10b) to the chat as system lines.

Acceptance:
- Online scenario (client and a bot): a nearby message reaches the bot at 10 m and not at 40 m; the scenario's typed message keeps the player standing still (the input gate holds while typing, then releases).
- Online scenario: a sixth message inside the window shows the rate-limit line; an unknown `/` command shows its system line.
- Online scenario: opening a chest with a full bag shows the notice in chat and the chest stays pending.

## M8.4b: Parties in the game

Depends on: M8.4a, M8.3c  
Gate: none

- `/invite <name>`, `/leave`, `/remove <name>` (the leader removes a member; `kick` is the Moderator's, M8.8b) through the chat; an invite prompt (accept, decline; placeholder) on the invited player's screen; a party frame (names, levels and HP of the other members; placeholder look); the party channel in chat goes live.
- The server keeps the parties (M8.4a) and sends members their party's state.

Acceptance:
- Online scenario (client and two bots): the client invites both, they accept, all three see a party of 3 in their frames; a party message reaches both bots and not a third bot outside the party.
- Online scenario: the leader leaving passes the lead (the frame shows it); a declined and an expired invite leave the party unchanged.

## M8.5b: Dungeon handoff from town and back

Depends on: M8.5a, M8.4b, M8.2c  
Gate: none

- **Start** (assumption 6): the leader (or a solo player, a party of one) walks into the town's archway; the ready check opens (M8.4a); while it and the countdown run, the members are frozen (M8.10a: requests refused, open trades cancelled, invites wait; a leave, disconnect or `/remove` cancels the start, then applies). When everyone is ready and the countdown ends, the town saves each member's character and waits for the saves to settle (M8.2c; not settled within `SaveSettleSeconds`, 15 s, cancels the start with a reason and unfreezes everyone), moves the leases to the instance, starts a dungeon process (`-- --server dungeon` with the port, the instance secret and the roster on its command line), waits for its ready message, and sends each member the address and their join token.
- **In the dungeon:** clients disconnect from the town, connect to the dungeon with their token, the dungeon loads each character through the store and spawns the players into the dungeon scene, owner-simulated with presence as in town (combat comes with M8.6b). Until M8.6c the rooms' enemies don't spawn in a dungeon process (a server test routine), so the handoff can be tested alone. Party chat runs in the dungeon with the mutes the roster carries (assumption 7). Until M8.5c, the dungeon refuses every request that would issue an item id (split, chest opening) with a reason, and drops no loot; until M8.6h (the thrown-slot reservation), it refuses Drop.
- **Back:** a player sent back (until M8.5d's leave action, by a server test routine; or the dungeon ending) is saved by the dungeon, which reports it to the town; the town takes the lease back, the client reconnects to the town and joins again. The dungeon exits when the last player has left or after the end timeout (assumption 8), saving anyone still in.
- Cost stated in the PR: boot time, memory and CPU of the town and of one solo dungeon process on this PC (measured); M8.5a's instance maximum is set from it.

Acceptance:
- Online scenario `dungeon_handoff_solo`: a solo player enters the archway, passes the ready check, lands in a dungeon process (a second server process exists), returns, and is back in town with the same level and items; the store's log shows the town's save before the dungeon's read, and the dungeon's save before the town's next read.
- Online scenario (client and a bot in a party): the bot answers "not now" and both stay in town and in the party; then both ready and reach the same dungeon process; party chat works there; the dungeon exits after both left.
- Online scenario: during the countdown the client's split is refused, and the dungeon loads the state from before the countdown.
- Online scenario: a split in the dungeon before M8.5c is refused with its reason.
- Online scenario: a bot disconnecting during the countdown cancels the start for everyone, and its leave applies after the cancel.

**Split** (M8.5b task chat, 2026-12-28): too big for one PR, so it runs as three, the town's side first, each with its own issue. Together they cover the list and acceptance above; a task that depends on M8.5b waits for all three. The hand-offs on #258 (M8.2c's start order, M8.5a's roster over the link and exit order, M8.4a's archway edge and ghost member, M8.2g's `WorldEntry.Server`) go to the part that builds what they name.

### M8.5b1: The archway's ready check and countdown in town

Depends on: M8.4b, M8.2c  
Gate: none  
Issue: #258

- **Archway:** the town decides from each player's server pose (M8.3a) when it walks into the archway's trigger (authored in `Town.tscn`); the entry, not every tick inside, opens the ready check (M8.4a) for the leader or a solo player (a party of one); anyone else entering is told why with a system line.
- **Freeze** (M8.10a): from the ready check until the start ends every member's `ServerPlayer` is frozen (`FreezeReason.DungeonStart`: requests refused with their reason), invites wait (M8.4a), and open trades are cancelled (a hook until M8.7b's trades are on `dev`).
- **Countdown and saves:** when everyone is ready, a countdown (data, 5 s, estimate) runs; at its end the launch begins (answers no longer change it, `PartyRegistry.BeginLaunch`), the town saves each member and waits for every save to settle (M8.2c); a member whose writes stopped cancels the start at once, and saves not settled within `SaveSettleSeconds` (data, 15 s) cancel it with a reason; a cancel unfreezes everyone. A leave, disconnect or `/remove` cancels the start, then applies (M8.4a). Nothing is released: the leases move in M8.5b2. Until M8.5b2, a launch whose saves settled ends with "no dungeon could be started" (the same reason M8.5b2 uses when no instance can start) and everyone unfreezes.
- **Client:** a ready check panel (Ready and Not now, each member's answer, the countdown; placeholder look and text), the wire `Ready`/`NotNow` answers (M8.4b's pass-through) going live; the archway's label no longer says closed.

Acceptance:
- Unit tests (engine-free town start): an entry opens one check, and staying in the trigger after a "not now" opens no second one; a member who isn't the leader is told why; the freeze on open and the thaw on every cancel; countdown, launch and saves; saves not settled in time cancel with the reason and thaw; a member whose writes stopped cancels at once; a leave, disconnect or removal during the countdown cancels, then applies.
- Online scenario (client and a bot in a party): the bot answers "not now" and both stay in town and in the party, and the leader standing in the trigger sees no second check.
- Online scenario: during the countdown the client's split is refused, and the save the launch takes holds the state from before the countdown (the store's saved record).
- Online scenario: a bot disconnecting during the countdown cancels the start for everyone, and its leave applies after the cancel.

### M8.5b2: The solo dungeon handoff and back

Depends on: M8.5b1, M8.5a  
Gate: none  
Issues: #330 (M8.5b2a), #336 (M8.5b2b1), #341 (M8.5b2b2)

- **Start:** after M8.5b1's saves settled: the town's `InstanceManager` (limits from the server configuration; the dungeon port range checked against the town's game and control-link ports), the control link (the town listens; the dungeon connects with its secret, M8.5a), the leases moved (freeze, `Save`, settled, move the lease, `Release`, and the tokens handed out only after `Released` with `Saved`; #258), the dungeon process started (`-- --server dungeon` with the port, the instance id, the secret and the link address; the roster comes over the link, M8.5a's working assumption 2; the secret never logged), its ready report, then each member's address and join token, and `HandOff`. A `Released` with `Saved = false` leaves that member in town frozen with writes stopped and an alert (#258).
- **In the dungeon:** a dungeon server process (`--server dungeon`) checks each join's token (`JoinTokens`), loads each character through the store and builds its one `ServerPlayer` by M8.2e1's rules, and spawns the players into the dungeon scene, owner-simulated with presence as in town; the rooms' enemies don't spawn in a dungeon process until M8.6c. The dungeon refuses every request that would issue an item id (split, chest opening) with a reason, drops no loot, and refuses Drop until M8.6h. A trade request in the networked dungeon is refused, and the dungeon server answers or ignores every trade message (M8.7b review). Scenarios and CI have no backend, so this task decides how a dungeon process reaches the in-memory store (one store log for the town's and the dungeon's reads and writes).
- **Client:** disconnect from the town, connect to the dungeon with the token, load the dungeon scene, and back; `WorldEntry.Server` carried across both (#258, M8.2g); the online dungeon never falls back to the local request handler (#272).
- **Back:** a server test routine sends a player back (until M8.5d's Leave run); the dungeon saves it, reports `PlayerSaved` and removes its token (`JoinTokens.Remove`); the town takes the lease back and the client joins the town again. The dungeon exits when its last player left or after the end timeout (assumption 8), saving anyone still in, and sends `ShuttingDown` only after the last `PlayerSaved`; the town calls `ProcessGone` once the link closed or a short drain passed, so a clean exit ends `Exited` with `Saved` (M8.5a hand-offs). Dungeon processes are keyed by instance id; instance event handlers catch and log.
- **Presence reuse** (#318): the report sequence reset when a player enters a scene on a new server; a rejoin within one snapshot interval re-shown; the air cap covering a dodge off a ledge; the throttle and the timeline's catch-up checked for the dungeon. A server-side check that no loaded data resource is collected (#318; M8.3a's GC crash).
- **Cost** stated in the PR: boot time, memory and CPU of the town and of one solo dungeon process on this PC (measured); M8.5a's instance maximum set from it.

Acceptance:
- Online scenario `dungeon_handoff_solo`: a solo player enters the archway, passes the ready check, lands in a dungeon process (a second server process exists), returns, and is back in town with the same level and items; the store's log shows the town's save before the dungeon's read, and the dungeon's save before the town's next read; the instance ends `Exited` with `Saved`.
- Online scenario: the dungeon loads the state from before the countdown (a split refused during it).
- Online scenario: a split in the dungeon is refused with its reason.
- Online scenario: a trade request in the networked dungeon is refused, and every trade message the dungeon server gets is answered or ignored.

**Split** (M8.5b2 task chat, 2026-12-28): still too big for one PR, so it runs as two, the servers' side first, each with its own issue. Together they cover the list and acceptance above; M8.5b3 and every task that depends on M8.5b2 wait for both. Hand-offs from M8.5b1's reviews (#330's comments): the deadline once a start is handed on and a member who dropped without a goodbye go to M8.5b2a; #272 and #318's presence lows and GC check go to M8.5b2b.

#### M8.5b2a: The dungeon process and the lease move

Depends on: M8.5b1, M8.5a  
Gate: none  
Issue: #330

- **Town:** the bullets "Start" and "Back" above on the town's side: the `InstanceManager` (limits from the server configuration, the dungeon port range checked against the town's game and control-link ports), the control link (the town listens on its own port, localhost by default), the lease move in #258's order, the process started with its command line (the secret never logged, the process's lines copied into the town's log), its ready report, then each member's address and join token in a new message and `HandOff`. A `Released` with `Saved = false` leaves that member in town frozen with writes stopped and an alert, and cancels the start. A start handed on (`TownStarts.Launch` took it) that is neither handed off nor cancelled within its own deadline (data) is cancelled with "no dungeon could be started" (#330). A join for a character a dungeon holds is refused with its own reason, which the client retries like `CharacterUnavailable` (M8.5d turns it into a reroute).
- **Dungeon process** (`--server dungeon`, no scene yet): links with its secret, takes the roster, issues the tokens (`JoinTokens`) and reports ready; takes a join with a token on its game port after the same handshake as the town (hello, data version), reads the character through the store and builds its one `ServerPlayer` by M8.2e1's rules, and answers with the join result and the player's item and skill state. A roster member whose token runs out unused is let go unloaded and reported saved, so a member who dropped without a goodbye and was handed off doesn't keep the instance (#330). Every other game message is ignored until M8.5b2b.
- **The store:** with the memory store the dungeon reaches the town's store over the control link (store calls and answers), so there is one store log; with the backend store it uses the backend with the town's configuration.
- **Back:** the "Back" bullet above, with a server test routine (relayed by the town) sending a player back, and the end timeout counted from the run's end (a routine marks it until M8.6 ends runs).
- **Off by default** until M8.5b2b: the town starts dungeons only when its configuration turns them on, since the game can't follow a handoff yet; otherwise a settled launch still ends with "no dungeon could be started".
- **Cost** stated in the PR: boot time, memory and CPU of the town and of one dungeon process (no scene yet) on this PC, measured; M8.5a's instance maximum set from it, checked again in M8.5b2b with the scene.

Acceptance:
- Unit tests (engine-free): the town's side of a start (instance refused, ready, the lease move order, a not-saved release, a failure before ready keeping everyone in town, the handed-on deadline, the return, `ProcessGone` only after the link closed or the drain), the dungeon's side (link, roster, tokens, a join, a wrong or expired token, a send back and its order of save, `PlayerSaved`, token removal and `ShuttingDown`, a no-show let go, the end timeout saving everyone first), and the store calls over the link.
- Online scenario (an in-process client, no game scene): a solo player walks into the archway and is ready; a second server process starts, the player joins it with its token and gets the state from before the countdown (a split refused during it); a routine sends it back, it joins the town again with the same level and items; the store's log shows the town's save before the dungeon's read and the dungeon's save before the town's next read; the instance ends `Exited` with `Saved`.
- Online scenario: a handed-off player who never joins the dungeon is let go after the token expiry, the instance exits, and the character can join the town again.

#### M8.5b2b: The game in the dungeon

Depends on: M8.5b2a  
Gate: none  
Issues: #336 (M8.5b2b1), #341 (M8.5b2b2)

- **Client:** the "Client" bullet above: follow the handoff message (disconnect from the town, connect to the dungeon with the token, load the dungeon scene) and the way back; `WorldEntry.Server` carried across both (#258, M8.2g); the online dungeon never falls back to the local request handler (#272). Dungeons on by default.
- **In the dungeon:** the players spawn into the dungeon scene, owner-simulated with presence as in town; the rooms' enemies don't spawn in a dungeon process until M8.6c. Requests that would issue an item id (split, chest opening) are refused with a reason, no loot drops, Drop is refused until M8.6h, and a trade request is refused with every trade message answered or ignored (M8.7b review).
- **Presence reuse** and the GC check: the "Presence reuse" bullet above (#318).
- **Cost:** the dungeon process measured again with its scene; the instance maximum checked against it.

Acceptance: the acceptance list above (`dungeon_handoff_solo` with the game's own client, the split refused during the countdown and in the dungeon, the dungeon's trade refusal).

**Split** (M8.5b2b task chat, 2026-12-29): still too big for one PR, so it runs as two, the game's client first. Together they cover the bullets and acceptance above; M8.5b3 and every task that depends on M8.5b2 wait for both. #336's comments (the dungeon's goodbye waiting for its game peers, `ServerShutdown` on the town's stop, a failed dungeon read no longer refused with a reason the client retries) go to M8.5b2b1.

##### M8.5b2b1: The game follows the handoff

Depends on: M8.5b2a  
Gate: none  
Issue: #336

- **Client:** the "Client" bullet above. Dungeons on by default.
- **In the dungeon (the client's scene):** the rooms stay quiet (no enemies, no run, and nothing the client would decide: no EXP, chests or loot). The dungeon server answers requests (split and chest opening refused with a reason, Drop refused until M8.6h, the rest by the rules), and refuses a trade request, answering every trade message.
- **#336's comments:** the dungeon's goodbye waits for its game peers or a flush deadline; the town's stop gives `ServerShutdown`, not `ReturnedToTown`; a failed dungeon read isn't refused with a reason the client retries.
- **Cost:** the town and one dungeon process measured again with the game's client following the handoff; the instance maximum checked against it.

Acceptance: `dungeon_solo_handoff` (the name merged in M8.5b2a for the plan's `dungeon_handoff_solo`) with the game's own client; the split refused during the countdown and in the dungeon; the dungeon's trade refusal; a connection that reads nothing for a while after `send_back` still gets `Disconnect(ReturnedToTown)`.

##### M8.5b2b2: The dungeon scene on the server and presence

Depends on: M8.5b2b1  
Gate: none  
Issue: #341

- **The dungeon scene on the server:** the dungeon process loads the dungeon scene (the rooms; their enemies don't spawn in a dungeon process until M8.6c), and the players spawn into it, owner-simulated with presence as in town.
- **Presence reuse** and the GC check: the "Presence reuse" bullet above (#318).
- **Cost:** the dungeon process measured again with its scene; the instance maximum checked against it.

Acceptance: unit tests for the sequence reset on a new server, the rejoin re-shown and a motor's dodge off a ledge with 0 clamps; an online scenario where the game's player reports its pose in the dungeon and the dungeon holds it, with the sequence started again and no report stale; the GC check on the town and the dungeon process.

### M8.5b3: Parties in the dungeon

Depends on: M8.5b2  
Gate: none  
Issue: #331

- A party's whole roster reaches the same dungeon process; party chat runs in the dungeon, routed by the dungeon over its run roster (a member invited in town after the split gets no dungeon lines, #257) with the mutes and roles the roster carries (assumption 7); once some members are back in town and others still in the dungeon, party lines go through the town over the control link (`PartyChatLine`).
- A member sent back is put in town by `PartyRegistry.LeftDungeon` only once its town join arrives; one whose join doesn't arrive within the token expiry is treated as disconnected, and is kept out of ready checks until then (#258, M8.4a).
- The chat window in a networked dungeon (#256): typing over a run-end or revive panel keeps the last lines visible.

Acceptance:
- Online scenario (client and a bot in a party): both ready and reach the same dungeon process; party chat works there; the dungeon exits after both left.
- Online scenario: with the client back in town and the bot still in the dungeon, a party line from each reaches the other.

**Split** (M8.5b3 task chat, 2026-12-29): too big for one PR, so it runs as two, the party across the run first, each with its own issue. Together they cover the bullets and acceptance above; a task that depends on M8.5b3 waits for both. #331's comments (a returning member taken out of the party, a member who left while moving or moved getting no departure on a later cancel, the town sending party state on the rejoin, the chat channel reset across the hop, the kept party frame going stale in the dungeon) go to M8.5b3a.

#### M8.5b3a: The party across the dungeon run

Depends on: M8.5b2  
Gate: none  
Issue: #331

- The first bullet's whole roster in one dungeon process and party chat in the dungeon, routed by the dungeon over its run roster with the mutes the roster carries (the town-only commands answered there); the second bullet (a member back in town only once its town join arrives, under the town player id it had; one whose join doesn't come within the token expiry treated as disconnected; out of ready checks until then).
- #331's comments: a member whose connection left while its lease was moving or moved leaves the town's parties when its start is cancelled; the town sends every new join its party state (an empty one when in none), so the client keeps the party frame across both hops; in a dungeon the frame stays, greyed as last seen in town; the chat stays on the party tab across the run.

Acceptance: unit tests for the return (the same id, away until the join, out of ready checks, the window running out), the departure on a cancel, the join's party state and the dungeon's chat (roster routing, mutes, leaving players, town-only commands); the first acceptance scenario above, also checking the greyed frame in the dungeon, the town ids on the way back and the party tab kept.

#### M8.5b3b: Party lines across the town and the dungeon, and the chat over panels

Depends on: M8.5b3a  
Gate: none  
Issue: #346

- The first bullet's last part: once some members are back in town and others still in the dungeon, party lines go through the town over the control link (`PartyChatLine`), both ways, and reach only the run's roster members still in the party.
- The third bullet: the chat window in a networked dungeon (#256), typing over a run-end or revive panel keeps the last lines visible.

Acceptance: the second acceptance scenario above; unit tests for the routing over the link.

## M8.5c: Item id ranges for dungeons

Depends on: M8.5b  
Gate: none

- The town is the one id authority on its PC (Decisions): it starts from `GET /items/next-id` (the in-memory store has its own) and above the highest range in its local file of live instance ranges; it hands each dungeon a range over the control link when it starts (data size, estimate 100,000) and another before the current one runs out (at a data share left, estimate 10%); its own issuing skips every handed-out range. The file lists each live instance with its range and the leases it holds, written before the range is handed out and cleared when the instance has exited and saved. A restarted town reads it: it reattaches to each live dungeon over its control link, or stops it and waits for its saves before reloading those characters. A dungeon loads its characters (and its duplicate-id repair, M8.2b) only after it holds a range.
- A dungeon issues ids only from its ranges; with none left (the town unreachable), it refuses id-issuing requests with a reason, never issues an unreserved id. Dungeons stop refusing split and chest opening (M8.5b).

Acceptance:
- Unit tests: the authority never issues an id inside a handed-out range; a range refill comes before the range runs out; a restarted authority reading the file starts above every live range; without a range, issuing is refused.
- Online scenario: the town and a dungeon issuing ids at the same time (splits in both) never issue the same id; a town restarted while the dungeon runs issues no id inside the dungeon's range, and a join for a character that dungeon holds is routed to it (never loaded from the store in town).
- Live check recorded in the PR against a local backend: the town's start is above `next-id`.

**Split** (M8.5c task chat, 2026-12-29): too big for one PR, so it runs as two, the ranges first, each with its own issue. Together they cover the bullets and acceptance above. M8.6g and M8.6h need only M8.5c1 (a dungeon that issues ids); a task that depends on a restarted town keeping its live dungeons waits for M8.5c2.

#### M8.5c1: Item id ranges for dungeons

Depends on: M8.5b  
Gate: none  
Issue: #259

- The first bullet without the restarted town's reattach: the town's start above `next-id` and the file's ranges, a range per dungeon right after its roster and a refill when it asks, the town's own issuing skipping them, the file (each live instance with its ranges and the characters it holds, written before a range is handed out, the instance's entry gone once its process is gone), a dungeon loading characters only once it holds a range. A restarted town keeps the old town's entries in the file and starts above them.
- The second bullet whole, and the ledger's linear-counter row (an "ids this authority would still issue" rule for the load's renewal and `Inventory.Check`).

Acceptance: the unit tests above; the first part of the online scenario (splits in the town and the dungeon at once, no id issued twice); the live check.

#### M8.5c2: A restarted town and its live dungeons

Depends on: M8.5c1  
Gate: none  
Issue: #354

- The first bullet's last part: a restarted town reattaches to each live dungeon over its control link, or stops it and waits for its saves before reloading those characters; meanwhile a join for a character that dungeon holds is routed to it. #259's comments (the adopt API and relinking hello from M8.5a; a reattached dungeon not told every roster member left the party, from M8.5b3b) go here.

Acceptance: the second part of the online scenario (a town restarted while the dungeon runs issues no id inside its range, and a join for a character it holds is routed to it); unit tests for the reattach (or the stop and wait) and the routing.

**Split** (M8.5c2 task chat, 2026-12-30): too big for one PR, so it runs as two, each with its own issue. Together they cover the bullet and acceptance above; a task that depends on M8.5c2 waits for both.

##### M8.5c2a: The reattach on the servers

Depends on: M8.5c1  
Gate: none  
Issue: #354

- The bullet above on the servers: a dungeon whose link drops without the town's shutdown keeps its run and relinks for a window (data); a restarted town adopts each live instance of its file (its id, port, held characters and accounts; a secret's hash and the process to watch are recorded in the file), takes its relink, holds its characters meanwhile and routes their joins to it, and stops it and waits for it to be gone when no relink comes. An adopted dungeon is never told its roster left the party. #259's and #354's comments (old entries dropped once gone, a failed removal not written back, a range at or below one held refused).

Acceptance: unit tests for the reattach, the stop and wait and the routing.

##### M8.5c2b: A restarted town in a scenario

Depends on: M8.5c2a  
Gate: none  
Issue: #363

- The online scenario: the town killed and started again with the same configuration while the dungeon runs, and the harness it needs (the town restarted with its range file, the memory store's accounts and characters seeded again under the same ids, the old dungeon process ended with the scenario). Fixes the scenario finds in the dungeon's relink glue.

Acceptance: the second part of the online scenario above.

## M8.5d: Leaving, dropped players and reconnects

Depends on: M8.5b
Gate: none

- **Leave run** (assumption 18): a "Leave run" action in the system menu during a run; the player is saved and returned to town; the costs follow the assumption (the run EXP and chests part is applied by M8.6g; until then nothing is paid at the end anyway). The party's `/remove` and `/leave` during a run do the same.
- **Dropped players** (assumption 5): a connection silent for the dead-connection timeout, or one that says goodbye, is dropped; the dungeon keeps the player's state for the reconnect window; a reconnect (a fresh verified join; M8.5e routes it) brings them back with their life state (a living player at the pose it dropped at, a dead one dead at its body's pose); until the rooms run on the server (M8.6c), a pose with no floor below it (the navigable level's check, data distance) puts the player at the dungeon's entry instead. M8.6c takes over placement by the party's room (rooms read from poses, sealing, the no-floor case). After the window the dungeon saves and releases them, as a Leave run.
- The task defines and tests the window rules of assumption 5: the run pauses while no roster player is connected and fails at the end of the last window; the window is one total per player per run; a clean disconnect counts at once. Enemies and timers stopping during the pause are tested with the enemies (M8.6c), held hits resolving at the drop and the kept reaction state with hits on players (M8.6e).
- After a clear, a player with no input for 2 minutes is returned to town (assumption 6).
- **Connection limits** (hand-off from M8.1b, on the town and dungeon servers): a per-peer packet rate limit and a per-address connection limit (data, estimates), with the join and leave log lines throttled like the refusal log; and the dead-connection timeout above applied to ENet's own peer timeout.

Acceptance:
- Online scenario: a bot dropped from the dungeon (its packets stopped) and reconnected within the window is back in the same run at the pose it dropped at; a bot whose dropped pose a server test routine moved off the floor comes back at the dungeon's entry (no room entered; M8.6c keeps this scenario with no room entered); a bot that a server test routine set dead (with 2 revives left) before it dropped comes back dead with 2 revives left; one reconnecting after the window lands in town with the dungeon's save, and counts as a Leave run.
- Online scenario: with both players dropped, the dungeon marks the run paused (its paused state, read by the scenario) and fails it when the last window ends; a second drop of the same bot gets only what is left of its window.
- Online scenario: the client uses "Leave run" and is in town; the bot stays in the run.

**Split** (M8.5d task chat, 2026-12-29): too big for one PR, so it runs as three, each with its own issue. Together they cover the bullets and acceptance above; a task that depends on M8.5d waits for all three. #275's comments (half-open server slots, a goodbye lost on a real network) go to M8.5d3.

### M8.5d1: Leave run and the party's leave during a run

Depends on: M8.5b  
Gate: none  
Issue: #275

- The first bullet: "Leave run" in the system menu, shown only in a networked dungeon; the dungeon saves the player and sends it back to town (a `ReturnedToTown` goodbye, as the test routine's send back); the party carries on. The party's `/leave` typed in the dungeon goes to the town over the control link and is run there; a member who left the party or was removed (from town or from the dungeon) while its dungeon holds it is sent back the same way. A party that ends because of it sends back only the member who left.
- The fourth bullet: after a clear, a connected player with no input for `dungeon_idle_return_ticks` (data, 7200) is returned to town, counted from the clear or the player's last input. Input is a pose report whose input frame moves, holds a button or key, or presses something (the camera alone doesn't count), a request, a chat line or Leave run.
- The ledger row "Return changes the scene for the whole party" (M6.2b note): Leave run takes only the presser back.

Acceptance: the third acceptance scenario above, also with the leader's `/remove` from town sending the bot back; an online scenario where the bot's `/leave` in the dungeon sends it back and the client stays; unit tests for the dungeon's Leave run, the town's party commands from the dungeon and its drop, and the idle return.

### M8.5d2: Dropped players and reconnects

Depends on: M8.5d1  
Gate: none  
Issue: #352

- The second and third bullets (the reconnect window, life state and pose on return, the off-floor fallback, the pause and the failed run, one window per player per run, a clean disconnect counting at once) and the dead-connection timeout (10 s, assumption 5) applied to ENet's own peer timeout; after the window the dungeon saves and releases the player as a Leave run. The town's party marks a dropped member and its return (`PartyRegistry.Disconnected` for a member in a dungeon, `Reconnected`, `ReconnectWindowEnded`), told over the control link (`PlayerLeft` and its reasons).
- Ledger rows: the reconnect after a drop (M8.1b), a reconnect from inside a packet handler (M8.1c), ENet's resends, timeout and keep-alive the test link can't reach (M8.1c), and the chests of a dropped roster player (with M8.6g).
- **From M8.5e1** (#277): a relogin takeover (a fresh token's join for a player the dungeon still holds) goes on at the dungeon's spawn. M8.5d2 makes it keep the server's pose and life and reaction state exactly like a reconnect after a drop (assumption 5: a disconnect is no escape), since both need the same new start-pose message to the client and the same off-floor fallback. The pose and the life state are M8.5d2b's; the reaction state is M8.6e's, for a reconnect and a takeover alike (the server holds no reaction state before M8.6e).
- **Hand-offs on #352** (from PR #355's reviews, M8.5d1), each with its owner:
  - A member removed or leaving before its dungeon join loads is sent back with no reason shown (the dungeon drops the "removed" line, the town's notice reaches no peer, `WorldTravel.cs` logs the refusal only): the town keeps the notice and sends it as a system line on that character's town join; scenario: a `dungeon_remove_before_join` variant with the game as the removed member. M8.5d2b.
  - After Leave run the client keeps full local control while the server has frozen the player (requests refused, pose reports ignored, chat lines such as `/leave` dropped with no answer) until the save settles: freeze local gameplay input and `PlayerInput` once `LeaveRunSent` and show the travel label. M8.6c (kill EXP and pickups in that window would be lost from then on).
  - `LeaveRunButton.Disabled` is set only when the menu opens, so a menu left open during the idle return shows Leave run live (the press does nothing): close the menu when travel starts, or refresh it while open. M8.6c, with the local freeze above.
  - A failed Leave-run save kicks with `ProgressNotSaved` and keeps the character held until the dungeon exits, which is open-ended before a server-side run end: a reroute or release path. M8.5e2b, with M8.6g's run end.
  - A party `/leave` or `/remove` is dropped silently while the control link is down (the dungeon's `SendLink` and `TownDungeons.OnMemberLeft` skip with no log line): log both skips. M8.5d2b.
  - A member removed while its join is read whose connection then drops is released with the log reason "its join token ran out unused" instead of "left the party" (outcome correct). M8.5d2b.
  - A broken doc comment line in `DungeonLeaveScenarios.cs` (~51-52). M8.5d2b.
  - The code deciding which messages count as input (`DungeonServer.cs`) has no test, and a pose report counts as input before it is checked for staleness. M8.5d2b.
  - The party frame in town shows a member in the dungeon with no marker and an enabled Trade button (`PartyHud.cs` disables it only when stale). M8.5d2b, with the dropped mark M8.5d2a sends.
  - `DungeonPlayers.Update`'s idle check builds a new list each tick (`Where(...).ToList()`; estimate, unmeasured: small, at most 8 players), and `DungeonPlayers.LeaveRun`'s `player.PeerId == peerId` is always true for a player found through `PlayerOf(peerId)`. M8.5d2b.
  - `DungeonServer.cs`'s class comment said party commands from the prompt are ignored. Done in M8.5d1: it says the party's `/leave` and `/remove` go to the town.

Acceptance: the first and second acceptance scenarios above.

**Split** (M8.5d2 task chat, 2026-12-30): too big for one PR (the server holds no life state yet, and the start pose needs a new message and the client's placement), so it runs as two, each with its own issue. Together they cover the bullets and acceptance above; a task that depends on M8.5d2 (and so on M8.5d) waits for both.

#### M8.5d2a: The reconnect window

Depends on: M8.5d1  
Gate: none  
Issue: #352

- The dungeon's window rules (assumption 5): a connection that says goodbye is dropped at once, a silent one after the dead-connection timeout (`dead_connection_timeout_ms`, data, 10000, set as ENet's own peer timeout on the town's and the dungeon's connections); a dropped player stays held with its state for its reconnect window (`dungeon_reconnect_window_ticks`, data, 3600), one total per player per run (a second drop gets only what is left); a fresh token's join (the town routes it, M8.5e1) takes it back; after the window the dungeon saves and releases it as a Leave run. While no roster player is connected and one is dropped, the run is paused (the dungeon's state, read by a test routine); when the last window ends the run fails (`RunEnded(Failed)` to the town). The return's pose stays at the spawn until M8.5d2b.
- The town's party marks a dropped member and its return (`PartyRegistry.Disconnected` for a member in a dungeon, `Reconnected`, `ReconnectWindowEnded`), told over the control link: a new `PlayerConnection` message (dropped, back) and `PlayerLeft(WindowEnded)` before the save.
- Ledger row: ENet's resends, timeout and keep-alive the test link can't reach (M8.1c): the scenarios drop a connection by stopping its packets for real, so ENet's own timeout ends it.

Acceptance: online scenarios: a bot whose packets stopped is dropped after the dead-connection timeout, shown dropped in its party, and reconnects through the town into the same run within the window; a bot that says goodbye is dropped at once and, reconnecting after its window, lands in town with the dungeon's save (a Leave run); with both players dropped the dungeon reports the run paused and fails it when the last window ends, and a second drop of the same bot gets only what is left of its window. Unit tests for the window rules, the pause and the failed run, the link messages and the town's party marks.

#### M8.5d2b: The player's state on a reconnect

Depends on: M8.5d2a  
Gate: none  
Issue: #362

- The state on return: a reconnect and a relogin takeover (the "From M8.5e1" bullet above) bring the player back at the pose the dungeon held (a new start-pose message to the client), with its life state (a dead player dead at its body's pose with its revives left; a life state the dungeon holds per player, set by a test routine until M8.6e); the off-floor fallback to the dungeon's entry (the navigable level's check, data distance).
- Ledger rows: the reconnect after a drop (M8.1b: the game's own join after a lost dungeon connection is done by M8.5e2a, so only the pose and state on return are left here), a reconnect from inside a packet handler (M8.1c), and the chests of a dropped roster player (with M8.6g).
- The reaction state on return (hitstun, knockdown, get-up) is M8.6e's, for a reconnect and a takeover alike.
- The #352 hand-offs marked M8.5d2b in M8.5d2's list above.

Acceptance: the first acceptance scenario's pose, off-floor and dead cases; `relogin_during_dungeon_window` comes back at the held pose, not the spawn.

**Split** (M8.5d2b task chat, 2026-12-30): too big for one PR (a new start-pose message with the client's placement, the server's life state and floor check, the game's own reconnect, and nine hand-offs), so it runs as three, each with its own issue. Together they cover the bullets and acceptance above. The `Depends on:` lines name the part each later task needs ("Parallel order"): M8.6b2 and M8.6h2 need M8.5d2b1, M8.6g needs M8.5d2b1 and M8.5d2b2 (the chests of a dropped player); M8.5d2b3 blocks no other task, only the release.
- **M8.5d2b1** (#362, retitled): the state on return (the first bullet) and the acceptance above: a reconnect and a relogin takeover come back at the held pose with the held life state, and a pose with no floor below it goes to the dungeon's entry.
- **M8.5d2b2** (#375, after M8.5d2b1): the ledger rows of the second bullet: the game's own reconnect after a drop (M8.1b), a reconnect from inside a packet handler (M8.1c), and the chests of a dropped roster player (with M8.6g). Acceptance: an online scenario where the game's dungeon connection ends and the game joins again on its own, back in the same run at the held pose within its window; a test that the old connection's packets never reach the new session.
- **M8.5d2b3** (#376, after M8.5d2b1): the #352 hand-offs marked M8.5d2b in M8.5d2's list above. #362's comments (M8.5d2a's review lows, which this section doesn't assign) are read there, and each gets an owner.

### M8.5d3: Connection limits on the servers

Depends on: M8.5b  
Gate: none  
Issue: #353

- The fifth bullet on the town and dungeon servers: a per-peer packet rate limit and a per-address connection limit (data, estimates), with the join and leave log lines throttled like the refusal log.
- Ledger rows: a welcomed connection that never joins keeps its slot (a join deadline after the welcome), a goodbye followed by a forced close in the same tick, a leave under latency, and `online_bot_drop` re-checked against the packet rate limit. #275's comments: half-open slots from a client that closes right after connecting, and a joined client's goodbye lost on a real network.

Acceptance: unit tests for the rate limit, the address limit and the join deadline; an online scenario where a bot over the packet rate limit is refused and logged once per window while another bot plays on, and a connection that never joins is closed after the deadline.

**Split** (M8.5d3 task chat, 2026-12-30): two PRs, each with its own issue. M8.5d3a takes the limits and the acceptance above; M8.5d3b takes the ledger rows and #275 comments about how a connection closes. A task that depends on M8.5d waits for both.

#### M8.5d3a: Packet rate, address and join limits

Depends on: M8.5b  
Gate: none  
Issue: #353

- The fifth bullet on the town and dungeon servers: a per-peer packet rate limit and a per-address connection limit (data, estimates), with the join and leave log lines throttled like the refusal log.
- Ledger rows: a welcomed connection that never joins keeps its slot (a join deadline after the welcome), and `online_bot_drop` re-checked against the packet rate limit.

Acceptance: the M8.5d3 acceptance above.

#### M8.5d3b: Goodbyes and closes on a real network

Depends on: M8.5d3a  
Gate: none  
Issue: #361

- Ledger rows: a goodbye followed by a forced close in the same tick (kicks and forced closes send the goodbye with disconnect-later, or at least a tick before the forced close), and a leave under latency (`ClientConnection.Quit` holds the disconnect until the out-link has drained).
- #275's comments: half-open slots from a client that closes right after its ENet connect went out (they raise no connect signal, so neither the peer limit nor the address limit sees them), and a joined client's goodbye sent once on exit and lost on a real network.

Acceptance: the ledger's proof for the forced close (a server routine sends a `Disconnect` and force-closes in the same tick, and a connected bot reports `Lost` with the goodbye's reason); an online scenario where a bot under 50 ms of one-way delay says goodbye and the server logs the leave no earlier than the delay after the bot's last packet; for each #275 comment, a measured bound or a fix with a test.

**#275's comments, measured bounds** (M8.5d3b, 2026-12-30, three runs each on 08ad20a; source and results in `docs/measurements/m8.5d3b-closes.md`):
- Half-open slots: no fix is possible from the game. Godot 4.8's `ENetConnection.get_peers` lists only peers that raised a connect event, and ENet's timeout can be set only on such a peer, so the server can't see or shorten a half-open one. Measured: two connections closed right after their connect hold both slots of a server with `max_peers` 1 and `spare_connections` 1 for 31.8, 31.9 and 32.0 s. That matches ENet's resend of its verify-connect (round trip timeout from 500 ms, doubling) up to its 30 s timeout maximum. Bound: about 32 s per half-open slot; during that time a new client fails to connect ("Could not reach the server.") once every spare connection is taken.
- A goodbye lost on exit: measured as a killed client, which sends nothing more. The town forgot the welcomed client 12.0, 12.0 and 18.8 s after the kill. Bound: ENet's peer timeout, which M8.5d2a sets to the 10 s dead-connection timeout (`EnetTransport.DropWhenSilent`); M8.5d2a measured its silent drop at 9.5 to 18 s.
- Neither runs as a committed scenario: CI's build-test job took 28 min 53 s of its 30 min limit on 2026-12-30, and the half-open measurement alone runs about 40 s.

## M8.5e: Failed instances and relogin routing

Depends on: M8.5b
Gate: none

- **Failed instances:** a dungeon that doesn't start in time, exits, crashes or stops answering on the control link is killed by the town (if still alive) and confirmed gone before the town reloads its characters; its party is sent back to town with a placeholder notice.
- **Relogin and same-account joins** (assumption 5): a join for a character a dungeon holds is routed back to that dungeon with a fresh token (never given the pre-run save in town); a same-account join for another character while one is in a dungeon makes the town send the dungeon "drop player (same-account join)" over the control link, and the dungeon saves and releases the first character before the town loads the second.
- A Moderator kick of a player in a dungeon goes the same way ("drop player (kicked)"; M8.8b sends it).

Acceptance:
- Online scenario `relogin_during_dungeon_window`: the client's process is killed in a dungeon and a new client logs in with the same account within the window; it is routed back to the dungeon, and the store never sees a town write for that character in between.
- Online scenario: while the bot's character is in a dungeon, the bot's account joins the town with another character; the dungeon drops and saves the first (the store's log shows its save before the town's read of the second), and the account has one character online.
- Online scenario: killing the dungeon process mid-run returns both players to town with the notice; a dungeon process that stops answering (a server test routine hangs it) is killed before its characters are reloaded; a forged token is refused by the dungeon.
- The instance maximum refuses a party with its reason when every slot is used.

**Split** (M8.5e task chat, 2026-12-29): too big for one PR, so it runs as two, each with its own issue. Together they cover the list and acceptance above; a task that depends on M8.5e waits for both. Until M8.5d2's reconnect window, "the window" is the time until the dungeon notices the dead connection.

### M8.5e1: Relogin and same-account joins

Depends on: M8.5b  
Gate: none  
Issue: #277

- **Relogin** (assumption 5): a join for a character a dungeon holds (its lease moved, or a held lease after a lost handoff) is routed back to that dungeon: the town asks it for a fresh token over the control link (`TokenRequest`/`TokenIssued`), answers the join with the dungeon's address and the token, and never reads the character in town; no token in time refuses the join with the dungeon reason. The dungeon takes the fresh token's join over from a connection it still has for that character (the old one is told why), and a newer join replaces an older one still loading.
- **Same-account joins:** a join for another character while one of the account's is in a dungeon makes the town send the dungeon "drop player (same-account join)"; the dungeon saves and releases the first character, then the town reads the second; no release in time refuses the join with the dungeon reason.
- **Kick:** the dungeon's side of "drop player (kicked)" (the player told why and saved and released); M8.8b sends it.
- **Client:** a login join answered with a dungeon address goes straight into the dungeon.
- A relogin takeover goes on at the dungeon's spawn (its items, skills and EXP as the dungeon holds them); keeping its pose is M8.5d2's.

Acceptance:
- Online scenario `relogin_during_dungeon_window` (as above; the old client's connection is closed without a goodbye and a new client of the same account logs in from the login screen).
- Online scenario: the same-account join (as above).
- Unit tests: routed joins (fresh token, lost handoff, only the last token answer delivered, no token in time), the same-account wait and its cap, and the dungeon's takeover, token and drop rules.

### M8.5e2: Failed instances

Depends on: M8.5e1  
Gate: none  
Issue: #358

- **Failed instances** (as above): a dungeon that doesn't start in time, exits, crashes or stops answering on the control link (pings over the link, a data limit) is killed by the town (if still alive) and confirmed gone before the town reloads its characters; its party is sent back to town with a placeholder notice.
- A forged token is refused by the dungeon; the instance maximum refuses a party with its own reason.
- Client hand-offs from M8.5b2b1 (#342): a shorter connect timeout for a hop, a closing dungeon's join routed to town, and a join timeout that names the dungeon.
- From #352 (M8.5d1's review): a failed Leave-run save kicks with `ProgressNotSaved` and holds the character until the dungeon exits; add a reroute or release path (with M8.6g's run end).

Acceptance:
- Online scenario: killing the dungeon process mid-run returns both players to town with the notice; a dungeon process that stops answering (a server test routine hangs it) is killed before its characters are reloaded; a forged token is refused by the dungeon.
- The instance maximum refuses a party with its reason when every slot is used.

**Split** (M8.5e2 task chat, 2026-12-30): two PRs, each with its own issue. M8.5e2a takes the first two bullets and the acceptance above; M8.5e2b takes the client hand-offs, the fourth bullet (from #352, a failed Leave-run save's reroute or release, with M8.6g) and #358's lows. A task that depends on M8.5e2 (and so on M8.5e) waits for both.

#### M8.5e2a: Failed instances on the servers and the way back to town

Depends on: M8.5e1  
Gate: none  
Issue: #358

- The town pings each running dungeon over its control link (`dungeon_link_ping_ticks`, data, 60); one that sends nothing for `dungeon_link_silence_ticks` (data, 600, estimate) fails as not answering. A failed instance's process is killed and counts as gone only once the OS no longer runs it (stopped again, with an error line, every 5 s until then); only then are its characters the town's again. A town join for a character of a failed dungeon, or of one that announced its shutdown, waits for its release and reads it in town instead of being refused; a character a failed dungeon gave back unsaved after its handoff hears a placeholder notice on its next town join.
- The game goes back to town on its own when its dungeon connection is lost without a goodbye (a dead or hung process, or a dropped network), and on to the dungeon again when the town routes the join there (the run still holds the character). M8.5d2's reconnect after a drop builds on this trip; it keeps the pose and state on return.
- The instance maximum (or no free dungeon port) cancels the start with its own reason (`PartyReason.DungeonsFull`); a forged token is refused by the dungeon (already true; the online scenario proves it); a test routine hangs a dungeon process.

Acceptance: the M8.5e2 acceptance above.

#### M8.5e2b: The client's hops and the routing lows

Depends on: M8.5e2a  
Gate: none  
Issue: #367

- Client hand-offs from M8.5b2b1 (#342): a shorter connect timeout for a hop, a closing dungeon's join routed to town (a `ServerShutdown` goodbye before the join, a `ServerStopping` refusal, and a join for a character the dungeon let go in the routing window: refused `BackToTown` before the token check), and a join timeout that names the dungeon.
- From #352 (M8.5d1's review): a failed Leave-run save kicks with `ProgressNotSaved` and holds the character until the dungeon exits; add a reroute or release path (with M8.6g's run end).
- #358's lows from M8.5e1's reviews: a routed join runs `DungeonCharacterOf` too; a routed join that never hops can't keep a character held by re-asking for tokens; a character a dungeon can't save no longer locks its account out until the dungeon exits; the route wait against the save limit; `WorldTravel.FromLogin` returning quietly after "Entering the dungeon...".

Acceptance: unit tests for each rule; an online scenario where a relogin routed with a fresh token whose dungeon sends the character back before the new client arrives lands the client in town.

## M8.6b: Players in the dungeon

Depends on: see its two parts (question 1 is answered)  
Gate: none

### M8.6b1: Tick mapping, pose limits and forced-state rules (engine-free)

Depends on: M8.6a, M8.3a  
Gate: none  
Issue: #368

- Holds the tick estimate and the clamps (with `ViewLagCapTicks` and `OwnTickToleranceTicks` in an engine-free tuning record; part 2 adds its data file), the limit on how fast a client's tick may advance, the report limits (speed caps, dodge length and spacing, attack spacing, teleports), the forced-state ids with their re-sends and refusals, the redundant input frames, the message records, and the two ADR amendments. Town presence keeps its behaviour.
- Also holds one bounded history per player of its accepted reports by own tick (pose, dodge, guard), with M8.6d's rule for a lost report. M8.6d, M8.6e and M8.6h read it instead of keeping their own.

Acceptance: the unit tests of the first acceptance bullet below, and one per limit, per forced-state rule and for the history.

### M8.6b2: Players in the dungeon

Depends on: M8.6b1, M8.5d2b1 (the start pose on a reconnect)  
Gate: none  
Issue: #260

M8.6b owns the players' movement and the switch-off of the client's local authority; hits are M8.6d's. Written for the recommended answer (B); with (A) this task adds the server's simulation of each player from input frames and the owner's correction path instead of the owner's reports.
- **Tick mapping:** each client keeps an estimate of the server's tick (from the ping round trip and the welcome's tick, smoothed), and stamps every input frame and report with its own tick and its view tick (question 1); the server maps them to its own and clamps them to the one view-lag cap (Decisions). Input and pose reports carry the last 4 input frames (data) redundantly, so a lost unreliable packet loses nothing.
- The dungeon server keeps each player's pose and motor state from the owner's reports (sequence-numbered, as in town), checks them against a speed cap per motor state (walk, sprint, dodge, charge run, launch, hover, knockback; data) counted over the client's own ticks, a dodge never lasting longer than its data, a dodge state only after a dodge press and outside its recovery, attack starts no closer together than the frame data allows, and no teleports, and sends every client the other players' snapshots; the owner's player isn't corrected unless it breaks the limits (then a server-forced state message moves it to the server's pose and cancels client actions started within the round-trip window, with a log line).
- **Forced-state ids:** each forced-state message carries an id, and each report carries the last forced-state id its client applied. A report whose applied id is below the latest id sent to that player is stale and ignored whole: its pose, motor state, dodge and attack starts and the guard presses in its input frames; it doesn't update the server's pose or motor state (the server keeps the forced pose, so a client that never acknowledges stays frozen on the server), and every check here (speed, teleport, dodge after a press, dodge length, attack spacing) and M8.6c's bounds check skip it, so reports in flight before the client applied a move are never judged against it. While a forced state is unacknowledged, attack, skill and dodge requests stamped before the acknowledging report's own tick are refused. If nothing acknowledges within a limit (data, estimate: the view-lag cap plus 2 ticks), the server re-sends the forced state and logs a line. A report with an applied id above the latest sent is refused. Ids count per player per run; the reconnect welcome always carries the latest forced-state id, so a fresh client process starts acknowledged (the id rides on the `StartPoseMessage` the join gets, not on the welcome itself).
- **Notes for this task's chat** (protocol detail left to this task's chat, not acceptance criteria):
  - The welcome's latest id covers only the state the welcome carries (pose plus reaction); a re-send reuses the same id and pose; re-sends are capped (data, estimate 5), after which the player is dropped as a dead connection (assumption 5); "refused" drops the packet and counts it in the refused-packet log (M8.1a), it never drops the connection.
  - "The acknowledging report's own tick" is the own tick of the first report whose applied id is at or above the latest id sent.
  - Redundant input frames carried after the acknowledgement can bring back guard or dodge presses from before it: refuse them.
  - Interact requests in the unacknowledged window are judged at the forced pose, or refused.
  - A request that arrives before the acknowledging report is held until the acknowledgement or the limit; the acknowledgement's own tick can't be earlier than the forced state's send tick plus the minimum one-way delay.
  - With two unacknowledged forced states, only the higher id needs acknowledging; both are logged.
  - The re-send cap times the acknowledgement limit (about 1.6 to 1.9 s, estimate) must outlast a 30-tick stall during an unacknowledged forced state without dropping the player.
  - Skill refusal in the unacknowledged window is tested in M8.6f, where skill requests are checked.
  - The fresh-process reconnect goes through M8.5e's relogin routing, which is M8.5e1 (merged).
- ADR 0004 is amended (an "Online (M8.6b)" bullet) and ADR 0005 records SR's answer to question 1: under (B) a player's server pose comes from the owner's reports, not the server's own simulation; the owner decides its movement, dodge timing, the shield charge's halt, pass-through and run end, and the ledge and enemy stops; the player's own state (guard, dodge, pose) is judged at its own tick and other entities (a claim's target posture, an enemy's attack timing) at the view tick, with the hold; the server checks them within its limits and decides every outcome.
- The client's local authority is off in a dungeon process: `HitPipeline`, `DungeonRun`, `GroundDrops` and the enemies run only on the server.

Acceptance:
- Unit tests: the tick estimate stays within `OwnTickToleranceTicks` (data, 2) of the server's under a simulated 50 ms one-way delay with 10 ms jitter; a client tick older than the cap is clamped to the cap, one ahead of the server to the server's tick.
- Online scenario (client and a bot in a dungeon): the bot runs, jumps, dodges, sprints holstered, does an L1 chain and a shield charge run; the client sees its node do each within the interpolation delay plus 2 snapshots; that full movement sweep logs 0 clamps, also with 50 ms one-way delay on the bot.
- Online scenario: a report breaking the speed cap, and a dodge reported longer than its data, move the owner back to the server's pose with the forced-state message and the log line.
- Online scenario: a bot reporting dodge starts every 4 ticks gets the forced-state message and a log line.
- Online scenario `forced_state_never_acked`: the bot ignores forced states and reports applied id 0; after one over-cap report it reports poses 20 m away; the server's pose for it stays the forced one, the other client never sees it move, and the re-send log line comes within the limit; while unacknowledged, its dodge and attack starts are refused. (M8.6c re-runs it with R sealed, M8.6d with an L1 chain.)
- Online scenario: a report with an applied id above the latest one sent is refused (counted, the connection stays); a bot reconnecting with a fresh client process gets the latest forced-state id in its welcome and its first report is accepted.
- Online scenario: a bot client that stalls 30 ticks (the harness holds its packets) recovers within 10 ticks (data) of resuming, with 0 forced-state messages.
- The task defines and tests a limit on how fast a client's own tick may advance against server time: a bot whose clock runs 1.5 times fast gets forced-state messages, and the 30-tick stall still recovers.
- Online scenario: on the client, the local `HitPipeline` opens no activation in a dungeon (its opened count stays 0) while the bot swings.

**Split** (M8.6b2 task chat, 2026-12-31): too big for one PR (the client's tick estimate and reports, the server's report path and forced states, the action data lookup, nine acceptance scenarios and about forty hand-offs on #260), so it runs as three, each with its own issue. Together they cover the bullets and acceptance above. M8.6b2b and M8.6b2c both start after M8.6b2a and may run in parallel; both touch `DungeonMotion`, so the one merging second combines. A later task that names M8.6b2 waits for all three. #260's comments are read by all three; each part's list below names the hand-offs it takes.
- **M8.6b2a** (#260, retitled): the owner's reports in the dungeon. The motion data file (with the forced-state acknowledgement limit kept at the view-lag cap plus 2 and the history at least the cap), the action lookup from the frame data (spacing and duration clamped, the duration covering the hit-stop cap), the client's tick estimate from the welcome and pings, the dungeon client sending `PlayerReportMessage` (motor state, guard, the last input frames and starts, stamped with own and view ticks) instead of the town's pose report, the dungeon server judging them with `DungeonMotion` and showing the others the accepted poses, the forced state sent with its log line and applied by the client, re-sends and drops wired, and the latest forced-state id on the start pose a join gets. Acceptance: the first (unit tests, part 1 has them), second (at 0 delay), third and fourth bullets above. Its movement sweep swaps the second bullet's roles: the scenario's own game moves and the bot watches, since only the game's player controller makes real reports.
- **M8.6b2b** (#393, after M8.6b2a): forced states, stalls and the client clock. **Split again** (M8.6b2b task chat, 2027-01-01): too big for one PR (six acceptance scenarios, a harness for stalls, hitches and fast clocks, and about twenty hand-offs), so it runs as two; M8.6b2b2 starts after M8.6b2b1, and a task that names M8.6b2b waits for both.
  - **M8.6b2b1** (#393): forced-state ids end to end. Acceptance: `forced_state_never_acked`, the id above the latest refused, and the fresh-process reconnect. #260's hand-offs on forced states: round 8's second should-fix (mashing dodge through a correction: `mash_dodge_across_forced_state`, which is also the client's handling of a forced state in the game, from #393), the rise reset across a forced state, `LastFrameTick` on a break, `Force` resetting `Resends`, the earliest cancel tick still in force, `Judge` before `CancelFromTick`, `Join` clearing presses, the lost acknowledging report, stale packets updating the arrival tick, and the literal `60f` in the slack refill. The two request notes above: Interact requests in the unacknowledged window judged at the forced pose or refused, and a request arriving before the acknowledging report held until the acknowledgement or the limit.
  - **M8.6b2b2** (#398, after M8.6b2b1): the client clock, stalls and hitches. Acceptance: the 30-tick stall (also at 50 ms one-way), the 1.5 times fast clock, and the movement sweep with 50 ms one-way delay on the reporting player's connection (in M8.6b2a's sweep that is the game's, not the watching bot's). #260's hand-offs: round 8's first should-fix (a hitch during a dodge or L1 chain) and the clock bank as the supported stall. #393's hand-offs: the first report's window past the 60-tick bank, the fallback for pongs that never agree, the clamp right after sync under load, and `dungeon_charge_on_entry`. **Split again** (M8.6b2b2 task chat, 2027-01-01): too big for one PR (three acceptance scenarios with a stall and fast-clock harness, about fifteen hand-offs, and the hitch rules that `Committed` from M8.6b2c1 (PR #399) must move onto), so it runs as two; M8.6b2b2b starts after M8.6b2b2a and after PR #399, and a task that names M8.6b2b2 waits for both.
    - **M8.6b2b2a** (#398): the client clock and stalls. Acceptance: the 30-tick stall (also at 50 ms one way), the 1.5 times fast clock, and the 50 ms movement sweep. Hand-offs: the clock bank as the supported stall, the bank spent by own ticks as sent (a hitch no longer drains it twice), a clock that stays ahead by a fixed amount (#398), the four #393 clock hand-offs above, and #398's others: `MinOneWayDelayTicks`, `SetRoundTrip` with no caller, `Join` keeping `History`, stale-forced reports and the arrival tick, and the two scenario checks in `forced_state_never_acked` and `forced_state_ids_rejoin`.
    - **M8.6b2b2b** (#401, after M8.6b2b2a and PR #399): hitches. Round 8's first should-fix from #260 (a server hitch during a dodge or L1 chain: start spacing, dodge length and action duration by the as-sent gap within a hitch credit, the i-frame comparison with the tolerance lead; `hitch_with_dodge_chain`, `hitch_with_l1_chain`, a hitch repeated twice in 10 s), and `Committed`'s local hitch bank moved onto that credit with #398's hand-offs from PR #399 (the backdated attack start, the credit's refill, the data file line). **Split again** (M8.6b2b2b task chat, 2027-01-01): PR #402's review rounds added about ten more hand-offs to #401 (server and client hitches, forced-state windows, load margins), too many for one PR, so it runs as two; M8.6b2b2b2 starts after M8.6b2b2b1, and a task that names M8.6b2b2b waits for both.
      - **M8.6b2b2b1** (#401): server hitches. The server measures the ticks it runs late (due but not yet run, and ticks the engine dropped) and the report rules use that as the hitch credit: the items above, `Committed` on it with its local bank removed, the backdated start, the lost server ticks side finding, the `OwnTickLead` repeat after a long hitch, and the forward-dated burst should-fix.
      - **M8.6b2b2b2** (#406, after M8.6b2b2b1): client hitches and margins. #401's hand-offs from PR #402 not taken by M8.6b2b2b1: the forced-state window's jitter margin, the immediate resync when the client's own tick falls behind (client frame stalls), the load margin of `dungeon_movement_sweep` and `slam_then_attack`, the round trip inflated by a stall's burst, the 50 ms view-tick slack, the sweeps re-tested with a long frame, `dungeon_stall`'s recovery number, and a delayed hitstun check at the measured round trip.
- **M8.6b2c** (#394, after M8.6b2a): split again (M8.6b2c task chat, 2027-01-01) into two, since the floor-geometry limits need a floor query on the server that nothing has yet:
  - **M8.6b2c1** (#394, retitled): the client's local authority off in a dungeon (`HitPipeline`, `DungeonRun`, `GroundDrops`, the enemies only on the server) and the last acceptance bullet above. #260's hand-offs: the committed ticks of an attack or skill (round 6's should-fix, and the cancel windows on starts), the movement-role flag for a start out of a dodge, the `Rise` log numbers, `JumpRise` tied to the movement data, the fall check's mixed ticks, and the ADR 0004 and 0005 wording (with #394's teleport exception for the first report after a join).
  - **M8.6b2c2** (#397, after M8.6b2c1): the limits that need the dungeon's floor geometry on the server (the Air and Other caps with no action behind them, a total rise for ground and in-between states up ramps, the flat-air carry's exact height compare and a height that follows gravity, the false Rise after an aerial attack lands into a ground chain up a ramp and on ramp jumps with sparse reports), the dodge carry at landing (#341), hit-stop during the player's own dodge, and the client applying the carried spacing after a correction. It blocks no later task, only the release: a task that names M8.6b2 waits for M8.6b2a, M8.6b2b (both parts) and M8.6b2c1. M8.6c2 adds a floor check for reconnects; M8.6b2c2 reuses it if it lands first.
  - **M8.6b2c3** (#405, after M8.6b2c2; split from M8.6b2c2 by the thirtieth M8 task chat, 2027-01-01, since each local review round of PR #404 found a new edge in the same fall-span and floor rules): the fall span's edges. A lost landing report during a bunny-hop must not carry the old span into the next jump (nor keep its aerial starts counted), and aerial starts must no longer hang for their whole duration (the aerial chain held to its slowed fall, the slam to its fall speed after its startup). PR #404 round 3's lows go with them: a refused aerial start using up a hang slot, `Climb` not telling a wall from a 45 degree ramp (with M8.6c's wall and bounds check), and `MaxFloorSlope` read or checked from the scene player's floor angle. It blocks no later task, only the release.

## M8.6c: Rooms and enemies on the server

Depends on: see its two parts  
Gate: none

### M8.6c1: Room membership and enemy messages (engine-free)

Depends on: M8.6a  
Gate: none  
Issue: #369

- Holds each player's own room and the party's room, who is moved to which entry and when (seal, join, reconnect, revive, a pose outside a sealed room, no floor below), which players a room and its enemies may count, and the message records. It takes only poses the caller has accepted and returns the move as a decision; skipping stale reports and sending the forced state are part 2's.

Acceptance: a unit test for each case of the "Rooms read" and "Room membership and reconnects" bullets below except part 2's two, and codec tests.

### M8.6c2: Rooms and enemies on the server

Depends on: M8.6c1, M8.6b2  
Gate: none  
Issue: #261

- A boss room stays quiet (no seal, no boss, its gates open) in a dungeon process until M8.6i.
- The melee grunt, the ranged and the heavy enemy (AI with `EnemyBrain`, telegraph zones, the ranged bolt as an enemy projectile), and the room flow (sealing, waves, gates) run only on the dungeon server. Clients get spawn, state snapshots, telegraph start and end, projectile spawns, gate changes and deaths (by room and enemy id, M4.4a) and show them interpolated. Telegraph zones render on the interpolated timeline, with their enemy (question 1). The enemies of this task don't hit players yet (their hits on players come with M8.6e). The avoidability check (`BossAvoidability`) runs for these enemies' attacks too, with the latency the hold doesn't cover added (Decisions, "One view-lag number"; as M8.6i for bosses); a failing attack is listed in the PR and its tuning is a follow-up. Bosses come with M8.6i.
- Rooms read the connected players inside the room, not every player in the scene; when a room seals, living connected party members outside are moved to its entry (assumption 9); enemies don't target a dropped player (assumption 5) or a dead one (assumption 15). The sealing rule (assumption 9): a living connected member is never outside a sealed room, and a sealed room opens only when cleared. The server checks each living connected member's pose against a sealed room's bounds on every report and moves one outside it to the entry; examples are a seal, a first join after the seal, a reconnect, a revive whose body is outside (M8.6e, which owns revives), and a dodge, charge or knockback past a closing gate. The move is sent as M8.6b's forced-state message (the pose, cancelling client actions started within the round-trip window), and the check skips that player's reports whose applied forced-state id is below the latest one sent to it (M8.6b's forced-state ids). Cost: one bounds check per player per report (estimate, unmeasured). There is no per-room straggler flag: every room with waves seals, and a room that should never seal is a corridor (no waves; `room_corridor_never_seals` covers it). A paused run (assumption 5) keeps its rooms' seal state: rooms stop with the enemies and timers.
- **Room membership and reconnects** (assumption 5): a player is in a room when its reported pose is inside the room's bounds, and its own room is the last room whose bounds it entered (tracked per player by the server), so a pose in a corridor still has a room for the comparisons below; the party's room is the sealed room while one is sealed, otherwise the furthest own room among the living connected members, always computed without the reconnecting player. A reconnecting living player is moved to the party room's entry when a room is sealed and the player is outside it (a player inside it is never moved out), the party room is past the player's own room (forward only: a player who was ahead keeps its pose), or its pose has no floor below it; with no party room (no room entered yet, or nobody living and connected and no room sealed) a no-floor pose goes to the dungeon's entry and any other pose is kept. This replaces M8.5d's dungeon-entry fallback, and M8.6c updates M8.5d's off-floor scenario to run with no room entered, so it still expects the dungeon's entry.
- From #352 (M8.5d1's review): freeze local gameplay input and `PlayerInput` once `LeaveRunSent` and show the travel label (kill EXP and pickups after Leave run would otherwise be lost), and keep `LeaveRunButton` from looking live during the idle return (close the menu when travel starts, or refresh it while open).
- Cost stated in the PR: bytes per second per client in the busiest room (measured).

Acceptance:
- Online scenario (client and a bot): the grunt room seals with both inside, its waves spawn on both clients, telegraph zones show on both at the same server tick (within one snapshot), and the gates open on both when the server says the room is clear (enemies killed by the server test routine).
- Online scenario: the bot standing outside when the room seals is moved inside; while the run isn't paused, no living connected player stays outside a sealed room, and the room opens only when cleared.
- Online scenario: with 50 ms one-way delay on the bot, the bot is outside R when R seals; it gets exactly 1 forced-state message, its own client shows it at R's entry within one round trip plus 2 ticks (data), and the server logs no speed or teleport line for the bot.
- Online scenario: `forced_state_never_acked` (M8.6b) with the bot outside R when R seals: the bot is never outside R on the server.
- Online scenario: the bot's join is held until after the client enters R and R seals; the bot arrives at R's entry inside R; then the client drops, and the bot is still inside R.
- Online scenario: an enemy death shows on both clients once, named by (room, id); a dropped bot isn't targeted, and a dropped bot inside an unsealed room doesn't trigger its seal.
- Online scenario: the bot drops outside room R, the client enters R and R seals, then the client drops too; right after the client's drop, R is still sealed and the run is paused; the bot reconnects and is at R's entry inside R; the client reconnects and keeps its pose inside R; R stays sealed.
- Online scenario: with a server test routine making the rooms act as corridors (gates open, no waves, so no room is sealed), the client moves on to the next room while the bot is dropped, and the bot comes back at that room's entry; a bot whose dropped pose a server test routine moved off the floor comes back at the party room's entry; with no room sealed and the client set dead with revives left by a server test routine (not out, so the run doesn't fail) when the bot reconnects, the bot keeps its pose.
- Online scenario: with the rooms acting as corridors (the same server test routine), the bot runs ahead into a room past the client's and drops there; it reconnects and keeps its pose (the party room, computed without it, is behind it).
- Online scenario: with both players dropped (the run paused, M8.5d), enemies and their timers stop (no enemy moves or advances an attack) and go on from the same state when one reconnects.

## M8.6d: Hits on enemies over the network

Depends on: see its two parts  
Gate: none

### M8.6d1: Claim and activation rules on the server (engine-free)

Depends on: M8.6b1  
Gate: none  
Issue: #370

- Holds the server's activations (opened only for an accepted attack, closed by the owner's report or the cap), a history of target postures read at a claim's view tick, claims checked against the attacker's accepted pose at their own tick (M8.6b1's history) or waiting for it within the hold, the `StateMismatch` count, one combo counter per player, and the message records.

Acceptance: a unit test per rule, with the dropped claims counted, and codec tests.

### M8.6d2: Hits on enemies over the network

Depends on: M8.6d1, M8.6c2  
Gate: none  
Issue: #262

- Clients' hitboxes send claims on enemies to the server (ADR 0004; under (B) from the owner's hitboxes); the server opens the activation when it accepts the attack (a basic attack or a skill, M8.6f for skills), resolves claims with its own enemy state and poses, and sends hit events to every client. An activation closes when its owner reports it closed, within a cap on its data length plus the owner's hit-stop (data), so hit-stop on the client never makes the server drop the swing's later hits. Claims and "activation closed" travel on one reliable ordered channel. Online, claims whose seen state differs from the server's (`StateMismatch`) are counted separately from solo's. Until M8.6f checks skills, the server opens a skill's activations unchecked (only basic attacks are tested here).
- **Predicted feedback, first part** (question 1): on its own claim tick the attacker's client shows the spark, its own hit-stop and a provisional damage number, snapped to the server's event (a refused hit's number is removed); the target's reaction comes from the event until M8.6j predicts it. Every other client's presentation comes only from events. Each claim's target posture is judged at the claim's view tick.
- Claims are checked against the attacker's server pose at the claim's own tick (from accepted reports, M8.6b; a stale report never adds to it); if that tick's report hasn't arrived yet, the claim waits within the hold.
- **Notes for this task's chat** (left to this task's chat, not acceptance criteria): a claim whose own-tick report was lost resolves against the nearest accepted report at or after that tick, never an older pose.
- The server measures the slam height below the player in its own world; fills the knockback and pull direction from its poses; keeps its own attack table (attack ids registered on the server, a client's registration never used); keeps one combo counter per player (max combo for the grade is server data).

Acceptance:
- Online scenario: the bot's L1 chain on a grunt deals the same damage on the server as solo (same attack data), and both clients show the same damage numbers from the events.
- Online scenario `online_juggle_latency`: with 50 ms one-way delay on the bot, the bot's launcher plus 3 air LMB on a grunt gives 4 server hit events, and the bot's first spark shows on its own claim tick.
- Online scenario: with 50 ms one-way delay, the bot's 3-hit LMB chain, whose first hit freezes the attacker, lands all 3 hits on the server.
- Online scenario: a claim naming an activation the server never opened, or an attack other than the one opened, is dropped and counted (ADR 0004), and the attacker's provisional number for it is removed.
- Online scenario: an air slam reported from below the minimum height (measured by the server) doesn't open; one from above does.
- Online scenario: the combo counters of two players are separate and the grade's max combo is each player's own.
- Online scenario: `forced_state_never_acked` (M8.6b) re-run with claims: while unacknowledged and 20 m from its server pose, the bot's L1 chain on a grunt near its client pose deals 0 damage and opens 0 activations.
- Online scenario: with 50 ms one-way delay and every other report from the bot dropped, the bot's shield charge run hits a grunt in its path; every predicted hit is accepted and the refused-claim count is 0.

## M8.6e: Hits on players, HP, deaths and revives

Depends on: see its two parts  
Gate: none

### M8.6e1: Held hits, hitstun window and life rules (engine-free)

Depends on: M8.6b1, M8.6d1  
Gate: none  
Issue: #371

- Holds the hold of an enemy hit, the view-tick order of held hits and claims, guard and dodge judged at the player's own tick (M8.6b1's history), the hitstun window and its one forced state, held hits resolved at a drop, the run failing when every connected roster player is out, and the message records.

Acceptance: a unit test per rule, including the rules in "Notes for this task's chat" below and in #263's comments (the comments about scenarios or bodies in the scene are part 2's), and codec tests.

### M8.6e2: Hits on players, HP, deaths and revives

Depends on: M8.6e1, M8.6d2  
Gate: none  
Issue: #263

- Shares rows of the "Parallel order" table.
- Enemy attacks on players resolve on the server against the player's reported state at that tick (pose, dodging, guard, posture). Enemy melee, zone and projectile hits on players (the regular enemies of M8.6c) resolve here. The player's guard, dodge and pose are judged at its own tick, the enemy's attack timing at the view tick, and each enemy hit on a player is held for that player's measured view lag (capped by the view-lag number) before it resolves (question 1): the fresh guard press of the Guard (Q) and the guard's facing from the yaw in each input frame. Skill guard windows come with M8.6f.
- The task defines and tests the order: held enemy hits and player claims resolve in view-tick order (an earlier interrupt voids a held hit; a death voids later claims); hitstun refusals apply to requests whose own tick is at or after T (a request is the player's own action and hitstun its own state, so both use its own clock, as guards and dodges do); a cancelled action is never shown for more than 6 ticks (data).
- **Hitstun:** while the server holds a player in hitstun from tick T (the held hit's tick on the player's own timeline), it refuses attack and skill requests whose own tick is at or after T; the client applies the hit event at once and cancels any action it started after T. The rule is about the motor state only: walk and sprint poses with an own tick at or after T still update the server's pose within a window that covers the reports already in flight: it ends at T plus that player's measured round trip plus 2 ticks (jitter margin), capped by `ViewLagCapTicks`, or earlier once the owner's reports show the reaction. In-window poses only move the reaction's start point and never override the knockback path mid-flight; the reaction starts from the latest accepted pose. After the window a walk or sprint state during the reaction is handled like a dodge or attack state; once that one forced state is acknowledged, further walk states during the reaction are ignored without another forced state. A dodge or attack state at or after T is ignored and answered with one forced state carrying the reaction, logged as a hitstun correction (not a limit breach).
- **Notes for this task's chat** (left to this task's chat, not acceptance criteria):
  - Roll back dodge and attack states, activations and claims accepted with an own tick at or after T before the held hit resolved (not walk or sprint poses inside the window); test an activation opened at T+2.
  - A guard state at or after T is ignored without a forced state; a second hit at T+5 lands, and the predicted guard snaps.
- Super armor is decided by the server's event only: the client's `CharacterMotor.TakeHit` no longer decides it on its own (M5.2e).
- HP, damage carry (`TargetSnapshot.DamageCarry`, kept on the server and never sent to clients), knockdown, death and the 3 revives per player per run (`PlayerLife`) are the server's; the revive panel asks the server. A player revived with its body outside a sealed room revives at that room's entry, inside it (assumption 9). A dead player's body doesn't collide with enemies or gates and isn't a target (assumption 15). The run fails when every connected roster player is out (assumption 5).
- Other players' HP shows in the party frame.
- **Drops** (assumption 5): enemy hits held for a player resolve at its drop; enemy attacks already started at the drop (a telegraph running, a projectile in flight) resolve against the dropped player's last pose, since "no target" means only that it isn't picked for new attacks; the server keeps a dropped player's reaction state (hitstun, knockdown, get-up) and sends it with the pose on reconnect as a forced state. A relogin takeover (a fresh token's join while the dungeon still holds the old connection, M8.5e1) keeps it the same way.
- **The life on a reconnect** (from M8.5d2b1's review): the revive panel of a player that comes back dead or out reads the start pose's life and count (`StartPoseMessage`: `Dead` with the revives left after the one on offer, `Out` with none), not the client's own count. Scenario: a player held dead with 2 left comes back with the panel showing 2; one held out comes back with no Revive button.

Acceptance:
- Online scenario: a grunt's hit on the bot lowers its HP on the server and on both clients by the same amount; a dodge with invulnerability at that tick avoids it.
- Online scenario `perfect_guard_view_time`, at 0 and 50 ms one-way delay and at a lag of the cap minus 1 tick on the bot: the bot presses guard 3 ticks before the impact its own client displays, once keyed off the interpolated swing of a melee grunt and once off a telegraph zone's rendered end, and gets a perfect guard both times (the grunt staggers); a press past the cap is judged at the clamped tick, so it isn't perfect. At 100 ms one-way (beyond the supported lag) the run degrades gracefully: no error and no stuck state.
- Online scenario: with 50 ms one-way delay, a bot that starts a dodge after a grunt's hit stunned it on the server gets exactly 1 forced-state message, its dodge is cancelled on its own client, the server logs a hitstun correction and no dodge or attack-spacing line, and a grunt hit landing during the cancelled dodge's frames is not dodged.
- Online scenario: with 50 ms one-way delay, the bot sprints straight and a grunt hits it mid-sprint; 0 limit-breach lines, 0 forced-state messages, and the server's pose stays within one tick of movement at the sprint cap of the bot's client pose.
- Online scenario: with 50 ms one-way delay, a modified bot keeps reporting walk at full speed after applying the knockdown of a heavy's slam; during the window the server's pose stays within the knockdown's movement plus the window's walk distance, and after the window within the knockdown's movement measured from the reaction's start point (the latest accepted in-window pose); the bot gets exactly 1 forced-state message (later walk states are ignored without another), and the server logs a hitstun correction.
- Online scenario: the bot dies, uses a revive (asked through the server), and the revive count is 2 on both clients; while it lies dead a grunt walks through its body.
- Online scenario `revive_outside_sealed_room`: a server test routine sets the bot dead outside room R with 2 revives left; the client enters R and R seals; the client drops; the bot revives and is at R's entry inside R; R stays sealed until a server test routine kills R's enemies.
- Online scenario: with the bot dropped (its packets stopped), the client's death fails the run.
- Online scenario: a grunt's hit held for the bot (50 ms one-way delay) when the bot drops resolves at the drop, not after the reconnect.
- Online scenario `goodbye_during_telegraph`: the bot stands in an enemy's running telegraph zone and disconnects cleanly before its end; the hit lands on the bot's last pose and its HP is lower on reconnect; a ranged enemy's bolt already in flight at the drop hits it the same way.
- Online scenario `drop_mid_knockdown_keeps_state`: the bot is knocked down by a heavy's slam and drops; on reconnect within the window it is at the same pose, still in the knockdown (or the get-up that follows on the server's ticks), and not in a fresh idle state; the reconnect uses a fresh client process, its later movement is accepted, and it gets at most 1 forced-state message.
- Unit test or scenario: the hit event's super-armored flag alone decides the reaction on the client (a test hit marked not super-armored during a client-side super armor window flinches the player).

## M8.6j: Predicted reactions

Depends on: M8.6e2  
Gate: none

- Shares rows of the "Parallel order" table.
- **Attacker:** on its own claim the attacker's client also shows the start of the target's reaction (its hit-stop freeze and the start of its flinch or launch), presentation only, snapped to the server's event (question 1).
- **Defender:** the defender's client shows its own guard, perfect-guard cue and hit reaction at the impact it renders, confirmed or corrected by the server's event.
- The task defines and tests the timeline for follow-up claims: a claim's target posture is judged on a timeline that includes the attacker's own earlier hits on that target, so a juggle's pop count and landing tick match solo within 2 ticks (data), with no snap-back on the client.

Acceptance:
- Online scenario `launch_reaction_latency`, at 0 and 50 ms one-way delay on the bot: launcher plus air LMB at solo timings, all 4 hits land on the server, and the grunt's height on the bot's own client starts rising within 2 ticks (data) of the launcher's claim, with no snap-back.
- Online scenario: with 50 ms one-way delay, the bot's perfect guard shows its cue at the impact it renders; a guard pressed past the cap (judged at the clamped tick, so not perfect) shows the hit reaction once the event arrives, and the cue is withdrawn.

## M8.6i: Bosses and projectiles on the server

Depends on: M8.6d2  
Gate: none

- It can run next to M8.6e2. Shares rows of the "Parallel order" table; the failed run at the end of the first scenario below is part of the M8.6e2 row.
- The mid-boss and the final boss (phases, patterns, the break gauge, their projectiles and multi-zone attacks) run only on the dungeon server; clients show them from events and snapshots.
- **Break gauge** scales with the number of connected party members (assumption 10), and drops back when a member leaves or drops; a resize keeps the gauge's fill fraction and never triggers a break by itself.
- **Avoidability with latency:** the boss avoidability check (`BossAvoidability`, M4.5d) runs again with the reaction budget plus the latency the hold doesn't cover (Decisions, "One view-lag number": the 2-tick own-tick tolerance under (B), the whole cap under (A)); an attack that fails it is listed in the PR, and its tuning becomes a follow-up task (not changed here).

Acceptance:
- Online scenario (client and a bot): the mid-boss's telegraphs and the break gauge show the same values on both clients; a two-player boss's gauge size is the two-player value; when the bot's process is killed (it drops), the gauge drops to the solo value, and the client's death then fails the run.
- Unit test: the gauge for 1 to 4 connected players follows the data; a resize at 90% fill keeps 90% and causes no break.
- Data test: the avoidability check with that added latency, its result recorded in the PR.

## M8.6f: Skills, MP, cooldowns and Wrath on the server

Depends on: see its two parts  
Gate: SR playtest (M8.6f2)

### M8.6f1: Skill requests, MP, cooldowns and Wrath rules (engine-free)

Depends on: M8.6b1, M8.10a  
Gate: none  
Issue: #372

- Holds the server's check of a skill press against its own record (rank, MP, cooldown, branch, items, runes, an unacknowledged forced state), the use snapshot built from that record, MP, cooldowns and Wrath per player with a seeded roll stream each, the guard windows from the skill's start with the fresh-press budget, the party-size multiplier, and the message records.

Acceptance: a unit test per refusal and per rule, a snapshot equal to solo's for the same rank, items and runes, and codec tests.

### M8.6f2: Skills, MP, cooldowns and Wrath on the server

Depends on: M8.6f1, M8.6e2  
Gate: SR playtest  
Issue: #264

- **When SR plays it:** the task can be built early, but its PR stays a draft until M8.6j, M8.6i, M8.6g and M8.6h2 are merged and in its branch, so the playtest is a full run with predicted reactions, bosses, results and loot. This doesn't delay the release, which needs all of them anyway.
- Shares rows of the "Parallel order" table. It merges after M8.6i and M8.6j, so the rows with those two are its own.
- Skill guards: a skill's guard and perfect-guard windows count from the skill's start at the player's own tick (the start is the player's own state; `SkillStartTick`, not `FreshGuardPressTick`, M5.2e), with the fresh-press budget tracked from the commands.
- A skill press (key or sequence) is a request the server checks with its own record (learned rank, MP, cooldown, branch, items and runes) before opening the skill's activations; the use snapshot is built on the server (ADR 0004), and the client's prediction shows the skill at once and is cancelled if the server refuses (with the "Not ready" cue).
- MP, cooldowns, Wrath (the gauge, the perfect-guard roll from a per-player seeded stream on the server, the ultimate and its buff) are the server's; each starts the run as in solo for every roster player (no late joiner, assumption 5).
- **On a reconnect and a relogin takeover** (from M8.5d2b1's review): the client builds a fresh player (full MP, empty Wrath, every cooldown ready), so the server sends its MP, cooldowns and Wrath with the welcome or as a forced state. Scenario: a player drops with a skill on cooldown, reconnects, and the server refuses that skill ("Not ready").
- Wrath fill per room gets the party-size multiplier (assumption 10, default 1).
- Playtest note in the PR: two clients on this PC, one of them with a 50 ms one-way harness delay (or a friend over the internet): moving, combos, skills, guard, perfect guard and dodge timing, hit-stop and damage numbers, an ultimate, and a full run; what to compare with the offline test room.

Acceptance:
- Online scenario: a skill on cooldown or short of MP is refused by the server, the client shows "Not ready" and the skill's hits never land.
- Online scenario: a skill's damage on the server matches the solo use snapshot for the same rank, items and runes.
- Online scenario: two players' perfect-guard rolls come from separate streams (the same seeds give the same rolls in a rerun); the gauge starts empty for both at the run start.
- Online scenario: `forced_state_never_acked` (M8.6b) re-run with a skill press while unacknowledged: the skill is refused and opens 0 activations.
- Every existing solo scenario still passes.

## M8.6g: Run results on the server

Depends on: M8.6e2, M8.5c1, M8.5d2b1 (the life state on a reconnect), M8.5d2b2 (the chests of a dropped roster player), M8.10a  
Gate: none

- Shares rows of the "Parallel order" table. Before M8.6i, the server test routine that shortens the dungeon makes a room without a boss the last one.
- `DungeonRun` on the server owns the run: the roster by `PlayerId`, kill EXP granted from the server's enemy data to connected roster players, run EXP and grades per player, reward chests rolled and claimed on the server (the pending chest cap from M8.2b, with the notice), and saving each player at the end through the queue. A player who used "Leave run" gets no run EXP and no chests; a failed run pays no run EXP and no chests, and kill EXP already earned stays (assumption 18).
- Each client shows its own grade badge, results and chests from the server; the results panel's Return button uses M8.5d's leave and takes only the presser back to town (assumption 8), costing nothing (assumption 18). A client never shows "rolled when the grade is final" for a player not on the roster: a player outside the roster can't be in the run.
- Opening a chest on the results panel (`RunResultsPanel.OpenChest`) is an M8.10a request.

Acceptance:
- Online scenario (client and a bot, the dungeon shortened by the server test routine): both clear, each sees their own grade and chest count; the bot's EXP and chests are in the store after it leaves; the client pressing Return goes to town while the bot keeps playing, and the client's chests are in the store after Return.
- Online scenario: a run failed by both pays no run EXP and no chests, and the kill EXP each earned is in the store.
- Online scenario: a player who left with "Leave run" gets no chests and no run EXP, and keeps the kill EXP.
- Online scenario: a player at the chest cap gets the cap notice and the extra chests aren't given.
- Online scenario: in the run, the chest count and chest opening the results panel shows come only from the server's messages (no backend item read from the client, assumption 13).

## M8.6h: Loot on the server

Depends on: see its two parts  
Gate: none

### M8.6h1: Pick-up settling and thrown items (engine-free)

Depends on: M8.6a, M8.10a, M8.5c1  
Gate: none  
Issue: #373

- Holds the settle rule and the claim's checks, the thrown item's reserved and frozen slot, the order of the taker's and the thrower's saves, voiding claims at a leave or a drop, refusing with no item ids left (#266's comments), and the message records. The clamped ticks, the hold's length and the player's pose at the claim tick are inputs (M8.6b1 has them).
- The reserved slot is a new path beside today's: `RequestHandler.Drop` and `GroundLoot.DropFromInventory`, which offline play uses, keep their behaviour until M8.6h2.
- M8.6h3 replaced the reserved slot with SR's rule of 2027-01-02 (assumption 17).

Acceptance: unit tests for one claim per player per tick, a claim before `LandedTick`, one beyond range, the settle rule, and each rule above; codec tests.

### M8.6h3: Thrown items leave the bag grid (engine-free)

Depends on: M8.6h1  
Gate: none  
Issue: #411

- Reworks `ThrownItems` to assumption 17 as SR set it on 2027-01-02 (#52, #266, #411): the throw takes the item out of the bag (a part of a stack gets a new id and needs no free slot), the thrower may pick its own item back up (working call, #52 M8.6h3 q1), an untaken item is deleted with its floor drop when the thrower leaves, and a taken one is carried in the thrower's writes (`ThrownItems.AddHeld` through `CharacterSaves.AddToItemWrites`) until the taker's write holding it settled, or kept there when it can't settle.
- Settled here: throwing part of a stack needs no free slot (it needs a new item id).

Acceptance:
- Unit test: a player with a full bag throws an item and can then pick up another one.
- Unit test: an untaken thrown item is in no record after its thrower leaves, and its floor drop is gone.
- Unit test: a thrown item another player took is never missing from both records, also when the taker's save stops.
- M8.6h1's tests that expect the reserved slot or the item's return are changed to the rules above; its other tests still pass.

### M8.6h2: Loot on the server

Depends on: M8.6h1, M8.6h3, M8.6d2, M8.5d2b1 (the life state: a dead player's pick-up)  
Gate: none  
Issue: #266

- Also has the unit test of two presses past the cap (it needs M8.6b1's clamp), the local grab cue, and refusing a dead player's pick-up or throw.
- Shares rows of the "Parallel order" table.
- Drop rolls, scatter and settling run on the server with the server's seeds; ground drops (with their beams) are sent to the clients in the room; R sends a pick-up request with its view tick, and the server settles claims as assumption 16 says (the hold, `LandedTick`, the server pose at the claim tick, pickup range, one claim per player per tick with the earliest kept, so `GroundLoot.Claim` never gets two); `GroundLoot.Claim`'s doc comment (the server filling place and tick from its own state) is updated to match; thrown drops are requests too (M8.10a's drop) and follow assumption 17 through `ThrownItems` (M8.6h3): the dungeon sets `CharacterSaves.AddToItemWrites` to `ThrownItems.AddHeld`, calls `BeginLeave`, `Leave` and `Forget` on every leave path (`Forget` after the last save, for players who never threw too: `_leavingSince` and `Kept` entries leave only at `Forget`), and `Update` each tick.
- The dungeon stops refusing Drop (M8.5b refused it until this task).
- The dungeon saves a player after a pick-up (debounced, assumption 4), the taker of a thrown item at once (`ThrownItems.TakersWaiting`, then `TakerWriteAsked`; working call, #52 M8.6h3 q2), and the thrower at once after a throw, a take, its taker's writes stopping or a `Removed` release (`ThrownItems.ThrowersWaiting`, then `ThrowerWriteAsked`; working call, assumption 17). A character whose save queue stopped stays named there (its `Save` returns false), so the dungeon skips stopped queues when it goes through both lists.
- When a thrown item's floor drop is deleted because its thrower left, the clients remove it with a short, readable cue, not by popping it out (the look is this task's choice).
- **Leaving with unsettled claims:** when a player leaves (Leave run, Return, the end of the reconnect window) or drops, its pick-up claims that haven't settled yet are voided before its save goes out; the drop stays on the floor for the others.
- **Taker not settled** (assumption 17): if the taker's write still hasn't settled when the thrower's save goes out (the taker's queue stopped, or the flush took longer than the save-settle limit, `SaveSettleSeconds`, assumption 6), the thrower is saved with the item (duplicate over loss) and the lease is released.
- The loot banner and the results panel's wait for the room's drops follow the server's drop list.
- The scatter cost is measured on the server with 5 kills on one tick at a crowded spot; if it is over 2 ms (estimate budget), the cell cache from the M6.2b note goes in.

Acceptance:
- Online scenario: an enemy's drops show on both clients at the same places; the client and the bot press R on the same tick for one drop and the nearer gets it (the M6.2a order), on both screens.
- Online scenario: with 40 ms one-way delay on the bot, the bot pressing R one view tick before the client for one drop at equal distance gets it.
- Unit test: two R presses from one player at the cap plus 3 and the cap plus 5 ticks give one claim (the earliest; equal ticks: the first to arrive), and nothing throws; a claim before `LandedTick` and one beyond range are refused.
- The task defines and tests the settle rule: tick t settles once every player's reported view tick is past t or the hold ran out; R shows a local grab cue at once, and the item moves only on the server's answer.
- Online scenario: the bot presses R while running into range; the claim is judged at its own tick's position and succeeds when that position was in range.
- Online scenario `thrown_taken_then_leave`: the bot throws an item, the client takes it, and the bot uses "Leave run" (M8.5d; M8.6h doesn't depend on M8.6g's Return) before the client's save settled; the store shows the client's write holding the item before the bot's write without it, and the item is in exactly one record.
- Online scenario `thrown_taken_taker_stopped`: as above, but the client's save queue is stopped (an unexplained 409 from the in-memory store) when the bot leaves; the bot is saved with the item, its lease is released, and the item is in at least one record.
- Online scenario `pickup_then_leave_same_tick`: the bot presses R for a drop and uses "Leave run" on the same tick, before the claim settles; the claim is voided, the bot's save doesn't hold the item, and the client can still pick it up.
- Online scenario `thrown_untaken_then_leave`: the bot throws an item and nobody takes it; when the bot leaves, the floor drop is gone in the same step and the item is in no record.
- Online scenario `full_bag_throw_then_boss_drop`: the bot with a full bag throws an item and then picks up a boss drop into the freed slot.
- Online scenario: a full bag gets "Inventory full" and the drop stays for the other player.
- Online scenario: a drop thrown by the bot can be picked up by the client (then the store holds it with the client, not the bot); a drop the bot throws and nobody takes is in no record after it leaves.
- The PR records the scatter measurement and, if the cache went in, the time with it.

## M8.7a: Trade rules (engine-free)

Depends on: M8.1a, M8.10a, M8.2b, M8.2c  
Gate: none

- **Trades** (assumption 11): request and accept, each side adds and removes items from the bag (not equipped gear, placed runes or unusable items from the load rule), both lock (changes after a lock unlock both), both confirm, then the swap happens in one step if both bags have room after the swap, or is refused with a reason. Offered items are frozen for M8.10a's requests (the frozen list), and confirm re-checks every offered item is still where it was offered. Distance and town-only checks come from the caller. A disconnect, walking out of range or a ready check (M8.5b) cancels.
- The two-phase save (assumption 11): both records with the received items added and the given items still present, then both with the given items removed.
- The codec gains the trade messages.

Acceptance (unit tests):
- A swap of a stack and a gear item lands in one step with the ids kept; a swap that wouldn't fit either bag is refused and nothing moves.
- A change after both locked unlocks both; equipped gear, a placed rune and an unusable item can't be offered.
- While offered, an enhance, split, equip or drop of the offered item is refused; an item changed anyway (a test that bypasses the freeze) fails confirm and nothing moves.
- A cancel at any step leaves both inventories as they were.
- Two-phase save: with the store stopping after the k-th write for k = 1 to 3, every traded item exists in at least one stored record; the same with an equip by one side, and with a disconnect between the phases (M8.2c's trade barrier holds phase 2).

## M8.7b: Trading in the game

Depends on: M8.7a, M8.3c, M8.10b  
Gate: none

- `/trade <name>` (or a trade request from the party frame), a trade window (both offers, lock, confirm, cancel; placeholder look), the server applying M8.7a and saving both characters in order.

Acceptance:
- Online scenario (client and a bot): they trade a stack for a gear item; both inventories and the store hold the swapped items with the same ids.
- Online scenario: walking out of range cancels the trade and nothing moves; a trade request in a dungeon is refused (town only); enhancing an offered item is refused with its reason.
- Online scenario: with the store failing one write of each phase once, the resends land and the store ends with each item in one record.

## M8.8a: Role-gated commands

Depends on: M8.2e, M8.3c  
Gate: none

- `CommandRegistry.Gate` widens to the caller (account and role) and the arguments; each command names the lowest role allowed (Dev for spawning items and enemies, teleport, god mode, level, EXP, branch change and the other character edits; Admin for server control such as stopping the server; Moderator for the M8.8b commands); unknown roles are refused. The role is the one the join check took (assumption 12: a change applies at the next join).
- The console exists in release builds (assumption 12) and opens only for accounts whose role allows any command; every command runs on the server (the client sends the line, the server checks the role it holds, runs it, and answers). The offline test room keeps the local console in debug builds. This PR updates `CLAUDE.md`'s "Windows build" note (dev-only code under `#if DEBUG`) to say the online console ships in release builds and runs only server-checked commands.
- Every command run and refused is logged on the server (caller, command, arguments, outcome).

Acceptance:
- Unit tests: the gate refuses a Player for every Dev command and a Moderator for item spawning and character edits (design.md, Roles), and allows a Dev; arguments reach the gate.
- Online scenario: a Player account's console doesn't open; a Dev account's `give` puts the item in its bag on the server; a forged command packet from a Player account is refused and logged.
- The release export contains the online console and not the offline cheats (a check on the release build's command list).

**Split** (M8.8a task chat, 2026-12-29): the world commands can't run on a server yet: in town poses are owner-sent and nothing fights, and the dungeon process doesn't own poses, hits or enemies before M8.6b and M8.6d. So it runs as two, each with its own issue. Together they cover the bullets and acceptance above; M8.8b needs only M8.8a1 (its commands run in town). #47's comments (the level command's steps) go to M8.8a1.

#### M8.8a1: The role gate, the online console and the town's commands

Depends on: M8.2e, M8.3c  
Gate: none  
Issue: #47

- The three bullets above for the town: the widened gate with a lowest role per command (Dev: `give`, `level`, `exp`, `branch`, `learn`, `forget`, `enhance`; Admin: `stop`; `help` from Moderator, so a Player has no command), the console in release builds sending lines to the town, which runs them with the role the join took, and the log of every line run or refused. The town's console setup tells the client which commands its role has; the console opens only when it lists one. A line typed in a dungeon is answered by the game with "Commands run only in town for now."
- #47's comments: the level command lowers the level only after `Tree.Reset` and `KeepBranchFor`, then `ServerPlayer.SetLevel` and the save; a raise doesn't reset the tree.

Acceptance: the three acceptance bullets above, for the town's commands.

#### M8.8a2: Role-gated world commands and the dungeon's console

Depends on: M8.8a1, M8.6b2, M8.6d2  
Gate: none  
Issue: #348

- God mode, Wrath, MP and spawning bosses are in the "Parallel order" table.
- The Dev world commands on the server: teleport (a server-forced state, M8.6b), god mode, spawning enemies and `kill_all` (the dungeon's own hits and enemies, M8.6d), and the run edits the offline console has (Wrath, MP), through M8.8a1's gate and log; the dungeon process runs console lines with the role its roster carries.

Acceptance: unit tests (a Player and a Moderator refused each world command, a Dev allowed, the dungeon using the roster's role); online scenario: a Dev's `spawn_enemy` in a dungeon puts an enemy the server runs into the room, and a Player's forged `teleport` there is refused and logged.

## M8.8b: Moderator tools

Depends on: M8.8a1 (not M8.8a2), M8.5e1  
Gate: none

- Kick (disconnects a player with a reason), mute and unmute (until the server restarts or a time, data; M8.3b's mute hook; the town sends mute changes to the dungeon holding the player over the control link, and a kick of a dungeon player as "drop player (kicked)", M8.5e), and logs: the server writes chat and commands to a log file on its PC (rotated by size, data, estimate 10 MB), readable by a Moderator with a `logs` command showing the last lines.

Acceptance:
- Online scenario: a Moderator kicks a bot (it is disconnected with the reason), mutes the client (its messages are refused with the mute reason), and `logs` shows those lines.
- Online scenario: a Moderator in town mutes a bot that is in a dungeon, and its party messages there are refused; then kicks it, and the dungeon drops and saves it.
- A Player can't run any of them.

## M8.8c: Bans

Depends on: M8.8b, backend BE-3  
Gate: none

- `ban <name> [duration]` and `unban <name>` through the backend (BE-3, as the backend shapes it); a banned account's joins are refused with a reason (the join check sees the ban as the backend reports it).
- The backend client gains the calls with conformance entries.

Acceptance:
- Online scenario (faked backend check): a banned account can't join the town; after the ban ends or `unban`, it can.
- Live check recorded in the PR.

## M8.9a: The client under Steam's test app 480

Depends on: none  
Gate: none

- A C# Steamworks binding with a free license (for example Steamworks.NET, MIT) and Valve's Steamworks SDK redistributable (free), initialised with app 480 (the `SteamAppId` and `SteamGameId` environment variables, both set by the game unless `SteamAppId` already holds a real positive id, so no `steam_appid.txt` is needed beside the exe). Steam starts only in a windowed client run or when the run passes `-- --steam`, never in a scenario run or a scenario listing, so headless server and bot runs don't start it; `PROVENANCE.md` and the license files record them. If Steam isn't running, or the SDK fails to start, the game logs it once and goes on without Steam (dev login).
- The Steam persona name may show on the login screen as a hint; no achievements, stats, overlay features or store features.
- Checking needs a logged-in Steam client on the PC running the check. If none is available to the worker, the PR says so and asks for a check by SR (this is not a gate: nothing about feel).

Acceptance:
- Scenario: without Steam (CI), the game starts and logs "Steam not available" once; every scenario passes.
- Local check recorded in the PR with Steam running: the game starts under app 480 and logs the Steam user's id.

## M8.9b: Steam login

Depends on: M8.9a, M8.2d, backend BE-4  
Gate: none

- The login screen offers Steam login when Steam is running: the client gets a Web API ticket for the backend's identity, sends it to the backend's Steam login (BE-4), and continues with the session like dev login; on the first Steam login the player picks the account name (backend ADR 0002). Dev login stays where the backend allows it.
- `PlayerBackendClient` gains the call with its conformance entry.
- A Cancel button while a login or join call is out (M8.2d review round 3, via M8.2e2b): today a blackholed backend address shows "Logging in..." for the full 10 s timeout, and the player can't cancel it.
- Money rule: if the backend's Steam login needs a Web API key that SR's account can only get after a store purchase, the task stops and asks SR before anything is spent (question 9).

Acceptance:
- Unit tests for the new client call (as M8.2a), with a fake handler.
- Live check recorded in the PR: Steam login on app 480 against a local backend creates an account on the first login and reuses it on the second.
