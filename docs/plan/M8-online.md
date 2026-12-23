# M8: Online

Goal: the game runs online. A player logs in, picks or creates a character and joins an always-on **town server**, where other players move around, chat reaches players nearby (or the party), parties of up to 4 form, and players trade. A party walks into the dungeon archway and the town starts a **dungeon instance** process for it; the run plays as in M4 to M6, but the server decides hits, damage, EXP and loot, and saves each player's progress, items and skills through the backend when they leave. Role-gated commands turn the dev console into GM and Moderator tools, and the client can run under Steam's free test app 480. See design.md, sections Architecture (servers, online only, hosting, login, roles), Social (town, chat, trading), Dungeons (parties of 4), Gear and loot (shared ground drops, separate chests) and Distribution (step 2: test app 480).

Refined in task M8.0 (2026-12-23) against what M2 to M7 built: the code in `src/Ashgate.Combat`, `src/Ashgate.BackendClient` and `scripts/` at `dev` 2a0d2b4, the hand-offs in `docs/progress.md` (M6 "Next up", "Hand-offs to later milestones", and the M3 to M7.4 entries they point to), ADR 0004, and the backend's contract and plan at `ashgate-backend` `dev` (M7 released there; `contract/openapi.json` with the M7.3c item endpoints, `docs/plan/M7-backend.md`, `docs/progress.md`, `docs/adr/0002-login.md`). The outline's nine tasks are split, engine-free part first where the M4 to M6 pattern fits:
- M8.1 into M8.1a (online core, engine-free) and M8.1b (server process and connecting);
- M8.2 into M8.2a (backend client additions), M8.2b (character load and save rules), M8.2c (character store and save queue), M8.2d (login and character select), M8.2e (joining the town) and M8.2f (verified join, waits for a backend addition);
- M8.3 into M8.3a (town presence), M8.3b (chat rules) and M8.3c (chat in the game);
- M8.4 into M8.4a/b, M8.5 into M8.5a/b/c, M8.7 into M8.7a/b, M8.9 into M8.9a/b;
- M8.6 into M8.6a to M8.6h (clock and ids, players, enemies and rooms, hits, player life, skills and Wrath, run results, loot);
- M8.8 into M8.8a (role-gated commands), M8.8b (Moderator tools) and M8.8c (bans, waits for a backend addition);
- new: M8.10a/b, the server-decided item and skill requests (the M6 hand-off: equip, drop, split, enhance, chest opening, rune board and skill tree actions run from button handlers today).

## What M2 to M7 already built (checked in the code)

- **No networking yet.** Nothing in `scripts/` or `src/` uses `MultiplayerPeer`, ENet, RPCs or sockets. `export_presets.cfg` has one preset, `Windows Desktop`, with `dedicated_server=false`. `Main.tscn` holds the test room; the game boots straight into it (`Main._Ready` prints "Ashgate boot OK"). Scene changes go through `SceneCache.ChangeScene`.
- **Input as commands:** `PlayerInput` (Godot) turns key state into an engine-free `InputFrame` (tick, move, direction, held buttons, presses, camera yaw; `src/Ashgate.Combat/Input/`) stamped with the gameplay tick, which the player's motor (`CharacterMotor`, engine-free) and skills read. `UiInputGate` is the stacked input gate panels take.
- **Hits (ADR 0004):** Godot `Hitbox`es turn overlaps into `HitClaim`s; the engine-free `HitResolver` decides them once per physics tick and returns hit events. In solo the resolver runs locally in the `HitPipeline` autoload, which opens and ends activations (`BeginActivation`/`EndActivation`). ADR 0004 already says what M8 must do: the dungeon server runs the same code, clients send claims and receive events, the server stamps the fresh guard press from the guard command's arrival, measures the slam height in its own world, fills the knockback direction, builds every use snapshot from its own record, and replaces Godot instance ids with server entity ids.
- **Who decides what today, on the client:** `PlayerController` glue decides the shield charge's halt, pass-through and run end from local `MoveAndSlide` contacts (M5.8, M5.8b); `DungeonRun` grants kill and run EXP, rolls and claims the reward chests (`ClaimChests`, `RunChests.ClaimAll`) and changes the scene on Return for everyone (`ReturnToTestRoom`); `GroundDrops` settles pick-up claims; the inventory window's `EquipSelected`, `UnequipSelected`, `SplitSelected`, `DropSelected`, `EnhanceSelected`, `OpenChest` and `OpenOldestChest` and the rune board's place and remove call the engine-free rules straight from button handlers, and `RuneBoard.TryPlace`/`TryRemove` take `runActive` from the caller; `InventoryWindow.Refresh()` and `SkillWindow.Refresh()` call `SyncItems()` every rendered frame while open; `Equipment`'s level comes from `SyncItems` pushing the player's level every tick; the perfect-guard Wrath roll uses the global seeded RNG (`GD.RandRange`).
- **Ids and clocks:** the run's roster and `RunExp` key players by node instance id (`GetInstanceId`), while `SkillSession`, `LootSession` and EXP key them by `PlayerController.PlayerId` (an exported `long`, default 1). `DungeonRun.Players()` keeps the first node per `PlayerId` and says nothing when two share one. `GroundDrop.LandedTick` takes the enemy's world tick while claims and throws use `Engine.GetPhysicsFrames()`.
- **Session holders:** `SkillSession` (level, tree, skillbar, MP, cooldowns, Wrath per `PlayerId`) and `LootSession` / `ItemSession` (items, equipment, rune board, pending chests, loot generators, one `ItemIdAuthority` for every player; `ItemSession.Ids` is `{ get; } = new();`, so it always starts at 1). Nothing is saved: everything is lost on quit.
- **Rooms and enemies:** `Room.Players()` and the enemies read every player in the scene, not the room's; a sealed room with no living player inside softlocks; enemy ids are per room. Enemy AI is an engine-free brain (`EnemyBrain`) driven by Godot glue.
- **Dev console** (`#if DEBUG`, so not in release zips): `CommandRegistry` (engine-free) with `Gate`, a `Func<ConsoleCommand, string?>` that sees only the command, not the caller or the arguments. Commands include `teleport`, `god`, `timescale`, `spawn_enemy`, `kill_all`, `give`, `equip`, `enhance`, `rune`, `level`, `branch`, `exp`, `loot_seed`.
- **Backend client (M7.4, `plan/M7-backend.md`):** `src/Ashgate.BackendClient` (engine-free; `Ashgate.csproj` doesn't reference it yet). `PlayerBackendClient`: dev login, logout, `GET /accounts/me`, `GET /characters`, `GET /characters/{id}`, `GET /characters/{id}/skills`. `GameServerBackendClient`: character and skill reads, `PUT /characters/{id}/progress` and `PUT /characters/{id}/skills` with the version read. Not yet in the client: character create and delete, `GET`/`PUT /characters/{id}/items`, `GET /items/next-id`. Every call returns an outcome kind, never an exception for a backend answer.
- **Backend contract `v1`** (`ashgate-backend` `dev`, M7 released): accounts and roles (Admin, Dev, Moderator, Player; `GET /accounts/me` gives the role), up to 4 characters per account, progress, skill and item state per character, all three writes server-only and sharing one character `version` (409 when stale). There is **no way for a game server to check a player**: no session check for `GameServer` callers and no owner account id in `CharacterResponse` (asked on `ashgate-backend` #9). `GET /items/next-id` gives one start value, so two servers that start from it can issue the same ids (backend M7.3c follow-up). There is no Steam login endpoint (designed in backend ADR 0002, not wired) and no ban storage.
- **Contract copy:** PR #248 (open on 2026-12-23) refreshes `contract/backend-openapi-v1.json` to the M7.3c contract; M8.2a waits for it.

## Decisions

- **Networking: Godot's high-level multiplayer with ENet** (`ENetMultiplayerPeer` under `SceneMultiplayer`), as the task brief asks; nothing in the code or design.md says otherwise. Messages go as raw byte packets (`SceneMultiplayer.SendBytes` and the `PeerPacket` signal), reliable for requests and events, unreliable ordered on their own channel for state snapshots. They are engine-free message records in a new engine-free project, `src/Ashgate.Online`, encoded by its own versioned codec (unit-tested round trips, size limits, malformed input refused). No `[Rpc]` methods and no `MultiplayerSynchronizer`/`MultiplayerSpawner`: the protocol then doesn't depend on node paths, the server's rules can be unit-tested without Godot, and the codec rejects a bad packet before any game code sees it. Cost: snapshot sending and interpolation are written by hand (they would be needed for prediction anyway); ENet adds about 10 bytes of header per packet (estimate, unmeasured). Free: ENet ships with Godot.
- **The servers are this Godot project, run headless.** The town server and the dungeon instance are the same project started with `--headless -- --server town` or `--server dungeon ...`, from the editor build in development and from a `Windows Server` export preset (`dedicated_server=true`) for SR's PC. The server therefore loads the same `.tres` data, scenes, physics and engine-free rules as the client. That settles three old hand-offs without moving data to a new format: `MovementTuning` and `config/dodge.tres` for the server (M2 entries) and ADR 0004's "before M8 the attack data moves to a format the server can load". Cost: a headless Godot process per server; memory per process about 150 to 300 MB (estimate, unmeasured; M8.5b measures it).
- **Everything runs locally, nothing is rented** (money rule). The backend (with its local PostgreSQL), the town server and every dungeon process run on one PC: SR's PC for real sessions, or any developer PC for tests. The town server starts dungeon processes on the same machine (`OS.CreateProcess` with the running executable), on ports from a configured range. Friends connect to that PC (question 2 says how they reach it). No VPS, cloud, domain or paid relay. CI tests run the servers inside the ubuntu runner (free minutes, `ubuntu-latest` only).
- **Server key and secrets stay out of the zip.** The server reads its configuration (port, port range, backend URL, the path of the file holding the game-server key) from a file named on its command line, with an explicit fallback for each missing value. The key file is never committed, never in an export, never logged (M7.4 hand-off).
- **Online code shares the solo code path.** The server runs today's local-authority code (`HitPipeline`, `DungeonRun`, `GroundDrops`, the engine-free rules) for every player in its scene. An online client turns those decisions off for itself and shows the server's results. Debug builds and scenarios keep the offline test room with the local authority (working assumption 1).
- **A store interface above the backend client.** Server code reads and writes characters through `ICharacterStore` (in `Ashgate.Online`), with two implementations: one over `GameServerBackendClient`, one in memory for scenarios and CI, which have no backend (M7.4 hand-off: "put a fake behind an interface above the client"). The live loop against a local backend is a recorded manual check in the PRs that touch it.
- **Item ids:** one `ItemIdAuthority` per server process, started from the backend. While only the town issues ids (first chat), it starts from `GET /items/next-id`; once dungeon processes run beside it, every server reserves id blocks (backend request BE-2, task M8.5c).

## Open question that blocks some tasks

**Question 1 (blocking for M8.6b to M8.6f only): who simulates a player's movement in a dungeon.** This is expensive to undo (every combat task builds on it), so the plan doesn't decide it. Nothing else in M8 waits for it.
- **(A) The server simulates every player.** Clients send input frames; the server runs the same `PlayerController` from them, its own hitboxes claim the hits, and the owning client predicts its own player and is corrected when the server disagrees. Every ADR 0004 and M5.8 "for M8" line (halt, run end, slam height, line of sight) holds by construction. Cost: a correction path for the local player; hit reactions, damage numbers and hit-stop reach the attacker one round trip later (on one PC or a LAN under 5 ms; over the internet to SR's PC 30 to 100 ms, estimate, unmeasured), which risks combat feel, the first priority.
- **(B) The owning client simulates its own player** (recommended). The client runs its player as today and sends, each tick, its input frame and resulting pose and state; it claims hits from its own hitboxes, as ADR 0004 already says ("clients send claims and receive events"). The server opens activations only for attacks and skills it accepts (MP, cooldown, rank and items from its own record), resolves the claims with its own target state and the poses it holds, stamps the fresh guard press on the command's arrival, measures the slam height in its own world below the reported pose, and decides damage, knockback, EXP and loot. It trusts the reported movement, dodge timing and the charge's halt within sanity limits (a speed cap per tick with slack, no teleports). design.md says anti-cheat isn't needed now. Cost: an ADR 0004 amendment (the halt and run end stay client-decided); a modified client could move faster or dodge late. Hit feedback for the attacker stays as instant as solo; enemies are server-simulated and shown slightly behind (interpolation delay, estimate 100 ms).
- "Yes" accepts (B). A "no" means (A): M8.6b grows a correction path and M8.6d moves hit detection to the server.

## How gates work in M8

The default rule from CLAUDE.md applies (the M3 to M6 exception does not carry over): when a task marked `Gate: SR playtest` has an approved PR, the chat labels it `sr-playtest` instead of merging, puts what to try in the PR body, and stops for that task; SR playtests and merges it (or removes the label). The one gated task is **M8.6f** (skills, MP and Wrath on the server), the point where online combat is complete enough to judge its feel with two clients; no later task depends on it, so the gate doesn't stall the chain. Open design questions don't block: the task picks the option the plan recommends, records it as a working assumption in `progress.md` and the PR, and the orchestrator posts it to the pinned Decisions for SR issue (#52), phrased so "yes" accepts it. The exception is question 1, which blocks M8.6b to M8.6f.

## Chat split

M8 has 33 tasks, so it runs in four orchestrator chats, one after another:
1. **First chat** (online core, login, the town): M8.1a, M8.2a, M8.10a, M8.1b, M8.2b, M8.2c, M8.2d, M8.2e, M8.3a, M8.10b.
2. **Second chat** (social and the dungeon handoff): M8.6a, M8.3b, M8.4a, M8.5a, M8.3c, M8.4b, M8.5b, M8.2f (when backend BE-1 is merged; otherwise it moves to the fourth chat).
3. **Third chat** (combat online; needs SR's answer to question 1 before M8.6b): M8.5c, M8.6b, M8.6c, M8.6d, M8.6e, M8.6f (gated), M8.6g, M8.6h.
4. **Fourth chat** (trading, roles, Steam, release): M8.7a, M8.7b, M8.8a, M8.8b, M8.8c, M8.9a, M8.9b, then the milestone summary docs PR and the release PR `Release M8: Online`.

No task of a later chat is needed by a task of an earlier chat. A task waiting on a backend request (M8.2f, M8.5c, M8.8c, M8.9b) that isn't merged in `ashgate-backend` when its chat reaches it moves to the next chat, or is left for the release note if it is the last; nothing else depends on M8.8c or M8.9b.

## Backend requests (asked on `ashgate-backend`, not built here)

This repo never changes the backend contract. These are asked as issues on `ashgate-backend` (the first M8 orchestrator chat posts them; the backend's own chats shape the endpoints). The game tasks that need them say so in `Depends on:`.
- **BE-1: Player verification for game servers.** A game server needs to check a joining player: from the session token the client hands it, the account id, name and role (or a short-lived join ticket the client gets with its session and the server redeems), and the owner account id on server character reads. Needed by M8.2f (verified join) and, through it, M8.8a (roles on the server). Already raised on `ashgate-backend` #9 by M7.4.
- **BE-2: Item id blocks.** A game server reserves a block of new item ids atomically (the counter rises past the block), so the town and any number of dungeon processes never issue the same id. Needed by M8.5c. Backend M7.3c lists it as its M8 follow-up.
- **BE-3: Account bans.** A Moderator (or Admin) bans an account until a time or for good, and the player verification of BE-1 refuses a banned account. Needed by M8.8c only. Backend M7.2: "If M8 needs them stored here, M8 adds them."
- **BE-4: Steam login** as designed in backend ADR 0002 (`POST /auth/steam-login` with a Web API ticket). Needed by M8.9b. ADR 0002's money check applies there: a Steam Web API key on a limited Steam account may need a store purchase (question 9).

Backend notes not needed by M8 (deferred, they change nothing the game relies on): `account.createdAt` precision on the first dev login; the doubly nullable `AdvancedBranch` component; `SkillStateResponse` without a character id; `CharacterResponse.advancedClass` as a free string. An idempotency key for writes (M7.4 hand-off) stays unrequested: the save queue's resend rules (M8.2c) cover lost answers.

## Working assumptions

design.md doesn't decide these. Each is posted on #52 (prefix "M8 plan:"), phrased so "yes" accepts it; a "no" becomes a follow-up task. Numbers marked "estimate" are unmeasured.

1. **Online only, in release builds.** Release builds start at the login screen and play only through the servers (design.md: "Online only. Even solo play connects to the server"). Solo play is a party of one in its own dungeon process. Debug builds and the scenario runner keep the offline test room with the local authority as a development tool, and the editor can still run any scene offline.
2. **Town:** a new placeholder town scene (`scenes/town/Town.tscn`, from the kit pieces already in `PROVENANCE.md` and Godot primitives) with a spawn point, the dungeon archway and room to walk. No combat in town: attacks, skills, guard and the down attack don't fire there (no enemies, no friendly fire per ADR 0004's teams); moving, jumping, dodging and the holstered sprint do. The training dummy and practice strip stay in the offline test room.
3. **Snapshots:** the server sends each client the state of the other players near it 20 times a second (data, estimate) and clients show them 100 ms behind (data, estimate), interpolated. Town presence uses owner-sent poses whatever question 1's answer, since nothing in town is decided by position.
4. **Saving:** the town saves a character when it leaves, before a dungeon handoff, and after a request that changed it (debounced, at most once per 5 s per character, data, estimate). A dungeon saves each player when they leave (Return, disconnect timeout) or the run ends. Run progress since the last save is lost if a dungeon process crashes (estimate of the worst case: one run). Only one server holds a character at a time: the town saves and releases it before the dungeon loads it, and the other way round (backend M7.4 working assumption: one server writes a character at a time).
5. **Reconnects:** a player who drops from a dungeon can reconnect to the same run within 60 s (data, estimate) and keeps the server's state (HP, MP, Wrath, items); after that the dungeon saves and drops them. Nobody outside the run's roster can join a running run, so there is no late joiner (the M5.6b hand-off). A dropped town player is saved and removed.
6. **Parties:** up to 4 (data; design.md), formed in town by invite (`/invite <name>` in chat, and a small prompt to accept or decline); one party per player; the first member leads, and the lead passes to the longest-standing member when the leader leaves; invites expire after 60 s (data, estimate). The leader starts the dungeon by walking into the archway while every member is in town; members are taken along (a short countdown, data, estimate 5 s, that any member can cancel by leaving the party).
7. **Chat:** Enter opens the chat line (it takes the input gate), Enter sends, Esc cancels; Tab switches the channel in town between nearby and party (design.md, Controls and Social). In town, "nearby" reaches players within 30 m (data, estimate); in a dungeon everything goes to the party only. Messages are at most 200 characters (data), at most 5 per 10 s per player (data, estimate), shown for the session only (no history kept on the server beyond the Moderator log). System lines (full bag, chest cap, invites, trade, Moderator notices) go to the chat too. All UI text is placeholder.
8. **Return after a clear is per player** (the M6.2b note on #52): Return takes only the presser back to town; the others keep playing and racing for drops. The dungeon process exits when its last player has left, or 10 minutes after the clear (data, estimate), saving anyone still in.
9. **Stragglers:** when a room seals, a living party member outside it is moved to the room's entry inside it (a data flag per room, default on), so a sealed room always has every living member inside; this also removes the softlock of a sealed room with no living player inside (M4.4a, M4.4b, M4.4c notes).
10. **Party scaling:** a boss's break gauge scales with the party size (data per party size, estimate: 1, 1.6, 2.2, 2.8 times the solo 240) so a full party can't keep a boss broken almost all the time (M4.5b note); Wrath fill per room gets a party-size multiplier in data, default 1 for every size (M5.6a assumption 7) until the playtest. Enemy HP doesn't scale in M8.
11. **Trading:** town only, between two players within 5 m (data, estimate); items only (no currency exists). Each side offers items from the bag (not equipped gear or placed runes), both lock, both confirm, and the server swaps them in one step if both bags have room. Items keep their ids. The server saves the taker first, then the giver: if the second write fails, the item exists twice (the duplicate-id load rule then gives one copy a new id) rather than not at all, since a legitimately obtained item is never removed (SR, 2026-12-23).
12. **GM tools:** the console exists in release builds from M8.8a, opened with the same key, but only for accounts whose role allows a command; every command runs on the server, which checks the caller's role from its own record. Local-only debug tools (hitbox overlay, the offline test room's cheats) stay in debug builds. This answers M5 assumption 15 (how release builds reach the dev console).
13. **Where the client reads item state** (from the PR #248 review): the client reads a character's items from the backend (`GET /characters/{id}/items` with its player session: chest contents empty, `enhancementRng` null) only outside the game world, at character select and in menus before joining. Once joined to the town or a dungeon, every item state it shows (bag, equipment, enhancement levels, rune board, chest count and chest opening) comes only from the game server, never from a backend read.

## Questions for SR

Posted on #52 by the orchestrator, phrased so "yes" accepts what the plan does. Only question 1 blocks anything (M8.6b to M8.6f).
1. **Network model** (above): yes = (B), the owning client simulates its own player and the server decides outcomes.
2. **How friends reach SR's PC:** yes = forward one UDP port for the town and the dungeon port range on SR's router (free; SR sets it up once) for friend tests, with LAN and localhost for development. Alternatives: a free mesh VPN such as Tailscale's free plan (free, a third-party account per friend), or Steam's relay through app 480 (free, more code; could follow M8.9). Nothing in M8 costs money either way.
3. **Debug offline path** (assumption 1): yes = release builds are online only, debug builds and scenarios keep the offline test room.
4. **No combat in town** (assumption 2).
5. **Return per player** (assumption 8; the M6.2b question on #52).
6. **Stragglers moved into a sealing room** (assumption 9).
7. **Party scaling** (assumption 10): break gauge scaled by party size, Wrath fill multiplier 1 until the playtest, enemy HP unscaled.
8. **Trade save order** (assumption 11): a failed second write may duplicate an item but never loses one.
9. **Steam Web API key** (money rule, backend ADR 0002): if SR's Steam account can only get a Web API key after a store purchase, M8.9b stops before spending anything and asks; yes = Steam login then waits and dev login stays the way in, while M8.9a (the client under app 480) ships anyway.
10. **Item state from the backend only outside the world** (assumption 13): yes = the client reads items from the backend only at character select and in menus before joining; in town and in a run, bag, equipment, enhancement, rune board and chests come only from the game server.

## Rules for every M8 task

- **Earlier rules still hold:** the clocks, scenarios keyed off observed state, ADR 0004, tunables in data with sanitizing and an explicit fallback for every missing value, activations ended in `_ExitTree`, placeholders for player-facing text in `PROVENANCE.md`.
- **Engine-free first.** Protocol, codec, sessions, persistence mapping and the save queue, requests, parties, chat routing, trades, instance management and role checks live in `src/Ashgate.Online` (no Godot; nullable on, warnings as errors; tests in `tests/Ashgate.Online.Tests`). It may reference `Ashgate.Combat` and `Ashgate.BackendClient`. Godot code in `scripts/` is the network glue, scenes and UI.
- **The server decides.** Clients send requests and inputs; the server answers with results and state. No client value is trusted for an outcome: levels, ranks, items, run state (`runActive`), seeds and RNG streams are the server's own. A refused request says why, and the client shows it.
- **Every packet is untrusted:** the codec refuses malformed, oversized or unknown messages and unknown protocol versions with a counted, rate-limited log line (like ADR 0004's dropped claims), never an exception in a node callback.
- **Online scenarios.** A scenario that needs servers starts them as child processes of the scenario's own Godot run (the same executable, `--headless`, a free local port, the in-memory store), plus extra headless clients running a named bot routine when it needs other players; it waits on observed events (connected, joined, a snapshot seen), never fixed delays; it kills every child it started when it ends, also after a failure or a timeout. A setup failure (server didn't start, no connection) is an error, not a pass or fail. These run in `tools/run-scenarios.sh` and CI like any scenario.
- **Live backend checks are manual and recorded:** a task that touches backend calls records one passing run against a local backend in its PR (CLAUDE.md, "Backend client"). CI never needs the backend.
- **Performance:** each server-side change that runs per tick or per player states its cost (time per tick, bytes per second per client) as measured or "estimate, unmeasured". Long sessions: no unbounded per-player caches, subscriptions released when a player leaves, timers stopped with their process.
- **Money rule:** no paid hosting, relay, service or plan; every server runs on a local PC. If a task finds it needs anything paid, it stops and asks SR.

## Hand-off ledger (from `docs/progress.md`)

Each hand-off to M8 and where it lands. "Deferred" ones say why.

| Hand-off (source entry) | Lands in |
|---|---|
| Equip, unequip, split, drop from the inventory window become server requests (M6.3c) | M8.10a, M8.10b |
| Enhance becomes a server request (M6.4b) | M8.10a, M8.10b |
| Chest opening (`OpenChest`, `OpenOldestChest`) becomes a server request (M6.6b) | M8.10a, M8.10b |
| Rune board place and remove become requests; `runActive` from the server's run state, never the client (M6.5c) | M8.10a |
| `ChooseBranch`, `Unlock`, `RankUp` become authority-checked commands; `ChangeBranch` stays a Dev command (M5.5b) | M8.10a, M8.8a |
| Inventory and skill windows apply item state every rendered frame (`SyncItems` in `Refresh`) (M6.3c, M6.5c) | M8.10b |
| The authority sets the equipment level whenever the level changes (M6.3b) | M8.10a |
| Chest claim (`ClaimChests`) runs in `DungeonRun` on the client (M6.6b) | M8.6g |
| A local player not on the run's roster sees "rolled when the grade is final" for good (M6.6b) | M8.6g (no late joiner, assumption 5; the client shows only its own server state) |
| Return changes the scene for the whole party and wipes drops others are collecting (M6.2b note on #52) | M8.6g (assumption 8) |
| Two nodes sharing a `PlayerId` get no warning (M6) | M8.6a |
| Run roster and `RunExp` use instance ids, EXP uses `PlayerId`: key both by one player id (M5.7b) | M8.6a |
| Kill and run EXP granted by `DungeonRun` on the client (M5.7b) | M8.6g |
| `RunResultsPanel`, `LevelHud`, the grade badge show the local player only (M4.6c, M5.7b) | M8.6g (each client shows its own player; a party frame shows members) |
| Late joiner keeps a Wrath gauge filled outside the run (`OnRunStarted` skips a player missing from the run) (M5.6b) | M8.6f, M8.6g (no late joiner, assumption 5) |
| Wrath roll, gauge, ultimate and buff owned by the server; the roll's RNG per player stream (M5.6b, assumption 20) | M8.6f |
| `GroundDrop.LandedTick` on a different clock from claims and throws (M6.2b) | M8.6a |
| Drop scatter cost stacks when many kills land on one tick (M6.2b) | M8.6h (measured on the server; the cell cache goes in if 5 kills on one tick cost over 2 ms, estimate budget) |
| `ItemIdAuthority` must start above the highest stored id (M6.3b, backend M7.3c) | M8.2b (start value), M8.5c (id blocks) |
| Loaded pending chests must keep fitting an empty inventory (M6.6a, backend M7.3c load rule) | M8.2b |
| Backend M7.3c "For the game": load rule (unusable items kept and written back, slots kept, unopenable chests), duplicate ids re-issued, data limits (definition ids ≤ 64, slot ids ≤ 32, ≤ 32 equipment slots, `MaxLevel` ≤ 20, `InventorySlots` ≤ 500), chest cap 200 never above the backend's, full-bag and chest-cap notices | M8.2b (rules), M8.10b and M8.3c (notices), M8.6g (cap at claim) |
| M7.4: reference `Ashgate.BackendClient`, base URL from config, character create and delete with conformance entries, one long-lived client per process, `Unauthorized` means log in again, block a second login while one is out (M7.4) | M8.2a, M8.2d |
| M7.4: server key from the server's own config, out of the zip and depot; `Conflict` re-reads; lost-answer resend rules; one write in flight per character across progress, skill and item writes; never fold new gains into an unsettled write; clamp out-of-range reads; level-down below 10 is two writes (M7.4) | M8.1b (key), M8.2c (queue and rules) |
| M7.4: servers can't verify a joining player (M7.4, backend #9) | BE-1, M8.2f |
| M7.4: progress saving (`LevelProgress`) belongs to game servers (M5.7b, M7.4) | M8.2b, M8.2c |
| M7.4: enum strictness makes older builds read new enum values as bad responses | Deferred: a contract rule for the backend (asked on #52 by M7.4); M8.1a's protocol version check covers game-to-game mismatches |
| M7.4: plain `http://` to a remote backend (asked on #52) | Deferred to SR's answer; the backend runs on the server's own PC in M8, so the servers use `http://127.0.0.1` |
| Shield charge halt, pass-through, run end and blast line of sight decided in `PlayerController` glue; the server must decide them (M5.8, M5.8b) | M8.6b and question 1: under (A) the server decides them by running the glue; under (B) the client decides them and ADR 0004 is amended, with the server's sanity limits |
| Server measures the slam height, stamps the fresh guard press from the command's arrival, fills the knockback direction, keeps its own attack table (M3, ADR 0004) | M8.6d (slam, knockback, attack table), M8.6e (guard press stamp, guard yaw from the input frame as it arrived) |
| Skill guards' fresh-press budget tracked from commands as they arrived (M5.2e) | M8.6e |
| Use snapshot built by the server from its own record (ADR 0004, M5.1d, M6.5b) | M8.6f |
| The server owns one combo counter per player (M3.7) | M8.6d |
| Server entity ids replace Godot instance ids (ADR 0004, M3.1) | M8.6a |
| Enemy deaths reported by (room, id) (M4.4a) | M8.6c |
| `DungeonRun` and rooms read every player in the scene; stragglers; sealed room with no living player inside softlocks (M4.4a to M4.4c) | M8.6c (room players), assumption 9 |
| Break gauge flat 240 for any party size (M4.5b) | M8.6d (assumption 10) |
| Wrath per-room fill is solo-only; a party-size multiplier (M5.6a) | M8.6f (assumption 10) |
| `CommandRegistry.Gate` sees only the command; role checks need the caller and arguments (M2.4) | M8.8a |
| `MovementTuning` and dodge data must reach the server (M2) | Settled by the Decisions: the server is this project and loads the same `.tres` |
| ADR 0004: attack data must move to a format the server can load | Settled the same way |
| The boss avoidability check uses the first player's numbers (M4.5b) | Deferred: since M6 the hard limits run with gear at its caps, so the strongest possible player bounds every party member; nothing new in M8 changes a player's numbers |
| The pinned check reads the enemy's current knockback; a second push in co-op could throw it off (M5.8 round 13) | Deferred to a follow-up if M8.6e's two-player scenarios or the playtest show it; under (B) it is the pushing client's own check |
| Overlap radius per tick, `NotDeeperIntoSeparating` twice, other M5.8 cleanup notes | Not M8 (cleanup, no online effect) |
| Thrown drops left on the floor are lost when the dungeon closes (M6.6b known issue) | Kept as is (assumption 8 keeps the floor until the last player leaves); listed in "Not in M8" |

## Not in M8

- Paid hosting of any kind, a VPS, a domain, a relay service (money rule); the Steam Direct fee and SR's own App ID (design.md, Distribution step 3).
- Steam networking or lobbies (ENet over UDP stays the transport; question 2 mentions the relay as a later option).
- Anti-cheat beyond the server's own decisions (design.md: not needed now).
- An auction house, guilds, raids, a persistent world beyond the town (design.md backlog).
- Currency, shops and selling (none exists in the design).
- Enemy HP scaling with party size (assumption 10).
- Chat history kept across sessions; private messages (design.md names only nearby and party).
- Thrown items kept after a dungeon closes.
- Real art, town buildings or NPCs: the town is a placeholder (town is the last design priority).
- Gear visuals, consumables, quick slots (as in M6).

## Dependency graph

```
No dependencies:  M8.1a, M8.2a (after PR #248), M8.6a, M8.9a

M8.1a                      ──► M8.1b, M8.10a, M8.3b, M8.4a, M8.5a, M8.7a
M8.2a                      ──► M8.2b, M8.2d
M8.2b                      ──► M8.2c
M8.1b + M8.2c + M8.2d      ──► M8.2e
M8.2e                      ──► M8.3a, M8.10b (+ M8.10a), M8.2f (+ BE-1)
M8.3a + M8.3b              ──► M8.3c
M8.4a + M8.3c              ──► M8.4b
M8.5a + M8.4b + M8.2c      ──► M8.5b
M8.5b + BE-2               ──► M8.5c
M8.6a + M8.5b + question 1 ──► M8.6b ──► M8.6c ──► M8.6d ──► M8.6e ──► M8.6f (gate)
M8.6e + M8.5c + M8.10a     ──► M8.6g
M8.6d + M8.5c + M8.10a     ──► M8.6h
M8.7a + M8.3c + M8.10b     ──► M8.7b
M8.2f + M8.3c              ──► M8.8a ──► M8.8b ──► M8.8c (+ BE-3)
M8.9a + M8.2d + BE-4       ──► M8.9b
```

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines): M8.1a, M8.10a, M8.3b, M8.4a, M8.5a and M8.7a all add message records to the codec; M8.2d and M8.2e share the boot flow in `Main`; M8.10b, M8.7b and M8.3c touch the inventory window and the chat; M8.6c to M8.6h all touch `DungeonRun`, `Room` and the dungeon server's tick; M8.6a touches `DungeonRun`'s roster and `GroundDrops`, which M8.6g and M8.6h change again.

## M8.1a: Online core (engine-free)

Depends on: none  
Gate: none

- New project `src/Ashgate.Online` (no Godot, nullable on, warnings as errors) with `tests/Ashgate.Online.Tests`, both in `Ashgate.sln`; `Ashgate.csproj` references it.
- **Protocol version** (a number in the codec) and a **handshake**: the client's hello names its version; the server refuses another version with a reason the client can show.
- **Codec:** message records encode to bytes and back; each message kind has a fixed id and a size limit; a packet that is malformed, too large, of an unknown kind or out of range is refused with a reason (no exception). First messages: hello, welcome or refusal, ping and pong, disconnect reason.
- **Peers and sessions:** a server-side registry of connected peers (peer id, state: connecting, joined, leaving), with a limit on peers (data, default 32, estimate) and a handshake timeout in ticks (data).
- **Refused-packet log:** a counter per reason and a rate-limited line (one per second, with a count of the rest), like ADR 0004's dropped claims.

Acceptance (unit tests):
- Every message round-trips through the codec; a packet one byte over a kind's limit, one cut short, one with an unknown kind and one with a value out of range are each refused with their own reason.
- A hello with another protocol version gets a refusal naming both versions; a peer that doesn't say hello within the timeout is dropped; the peer limit refuses the next peer.
- Fuzz test: 10,000 random packets (seeded) never throw and are all refused or decoded.
- The refused-packet log prints at most one line per second under a flood (a test with a fake clock).

## M8.1b: Dedicated server process and connecting

Depends on: M8.1a  
Gate: none

- **Server mode:** `-- --server town` starts the town server (headless): it reads its configuration file (`--config <path>`: port, backend URL, the key file path, the store kind `backend` or `memory`; each missing value has a logged fallback, a bad one stops the start with a message naming it), listens with `ENetMultiplayerPeer`, prints `Ashgate server OK <port>` when ready, and exits cleanly on a quit message or SIGTERM. The key is read from its file at start, never logged, never in an error message.
- **Client side:** a connection service (autoload) that connects to an address and port from the client's configuration (`user://online.json`, defaults `127.0.0.1` and the default port), runs the handshake and reports connected, refused (with the reason) or lost.
- **Online scenario harness** (rules for every M8 task): a scenario can start a server child process and extra bot clients, wait on their events, and kill them at the end, also after a failure or timeout; it can ask the server to run a named server-side test routine (place a target, kill a room's enemies, shorten a dungeon; debug builds only, never in a release export) and delay or drop a bot's packets by a set amount; `tools/run-scenarios.sh` runs these like the others.
- **Export:** a `Windows Server` preset (`dedicated_server=true`, the same `ExportRelease` configuration); `CLAUDE.md` "Commands" gains how to start a town server locally. The release zip carries no key file and no server configuration.

Acceptance:
- Scenario `online_connect`: the scenario starts a town server, the client connects and gets welcome, a ping round-trips, and the server's peer count is 1; when the scenario ends the server process is gone (checked with `OS.IsProcessRunning`).
- Scenario `online_version_refused`: a client sending another protocol version sees the server's refusal reason and stays disconnected.
- Scenario: a server whose port is taken stops with a message naming the port (not a hang); a configuration with no backend URL and store `memory` starts.
- Scenario: a dropped client (the bot process killed) is removed from the server's peers within the timeout.
- Local check recorded in the PR: the `Windows Server` export starts with `--headless -- --server town --config <file>` and prints the ready line; the release zip lists no key or configuration file.

## M8.2a: Backend client: items, next id, character create and delete

Depends on: none (starts after PR #248, the contract refresh, is merged)  
Gate: none

- `PlayerBackendClient`: `POST /characters` (name, class; 201, 409 name taken read as `Conflict`, 422 the account's character limit read as `Rejected`, and the docs say so) and `DELETE /characters/{id}`; `GET /characters/{id}/items` (a player's read: chest contents empty and no generator).
- `GameServerBackendClient`: `GET /characters/{id}/items`, `PUT /characters/{id}/items` with the version read (409 stale, shared with progress and skill writes), `GET /items/next-id`.
- The item shapes as the contract writes them (inventory, equipment and rune board slots, pending chests, `enhancementRng` as four unsigned 64-bit words), read strictly like the rest of the client.
- `ContractChecker`'s reviewed player writes already include character create and delete; the new operations get their conformance entries.

Acceptance (as M7.4's, `plan/M7-backend.md`):
- Unit tests with the fake handler: method, path, headers and exact JSON for each new operation; contract-shaped answers parsed (a word above 2^63 in the generator, an item id of 2^53 − 1); every failure kind each one can answer; a write answer that doesn't hold what was sent is a bad response.
- The conformance test covers the new operations and fails red-first when one of them is removed from the contract copy in the test.
- Live check recorded in the PR: create a character, read and write its items with a stale version refused, read `next-id`, delete the character.

## M8.2b: Character load and save rules (engine-free)

Depends on: M8.2a  
Gate: none

- **Character record** in `Ashgate.Online`: one player's stored state as the game holds it: level and EXP (`LevelProgress`, the backend's `xp` holding the EXP toward the next level, M7.4 working assumption), skill tree and skillbar (`SkillTree`, `Skillbar`, branch), items (`PlayerItems`: inventory, equipment, rune board, pending chests, the enhancement generator `LootRngState`). Mapping from the backend's reads and to its writes; a new character (no skills stored) gets the basic set and an empty bar.
- **Load rule** (backend M7.3c, SR 2026-12-23): a stored item or chest row that doesn't fit the current data (unknown definition, gear or rune count above 1, a material in another rarity, a stack above its size, a rune in a board slot past `RuneBoardSlots`) stays stored unchanged, is unusable, keeps its slot occupied (nothing else is placed there), is logged once, and is written back unchanged on every save; a chest holding such a row, or more stacks than `InventorySlots`, stays pending and can't be opened. Nothing is trimmed, merged, split or dropped. Reads out of range (level, rank, slot) are clamped or refused before any table is indexed (M7.4).
- **Item ids:** `ItemSession` takes the authority's start value (from `next-id`, later a block, M8.5c) before any item is loaded or issued; a loaded item whose id another loaded player already holds gets a new id from the authority, with a log line.
- **Data limits** checked when the data loads (sanitizing with one line each): definition ids at most 64 characters, equipment slot ids at most 32 and at most 32 slots, `EnhancementTuning.MaxLevel` at most 20, `InventorySlots` at most 500; chest tables roll at most `InventorySlots` stacks (already sanitized in M6; kept).
- **Pending chest cap:** at most 200 unopened chests per player (data, never above the backend's `Items:MaxPendingChests`, default 200); a chest past the cap isn't given and the caller gets a "chest cap" refusal to show (SR, 2026-12-23).

Acceptance (unit tests):
- A full record (items in all three places with gaps, a material stack, enhanced gear, two chests, a generator word above 2^63, skills with ranks and picks, a branch at level 10) maps to the write shapes and back unchanged.
- Each load-rule case: the unusable item keeps its slot, nothing is placed there, and the next write carries it unchanged; a chest with an unusable row, or larger than the bag, can't be opened and stays.
- Duplicate ids across two loaded players: the second gets a new id and a log line; the authority's start value is respected (an item loaded at the start value minus one is accepted, and the next issued id is the start value).
- Each data limit refuses one past its edge with one line and accepts the edge.
- The chest cap: chest 200 is given, chest 201 is refused with the cap refusal.

## M8.2c: Character store and save queue (engine-free)

Depends on: M8.2b  
Gate: none

- **`ICharacterStore`**: list and read (character, skills, items), and write the whole record; two implementations: over `GameServerBackendClient`, and in memory (versions, 409 on a stale version, an optional injected failure per call for tests).
- **Save queue per character** (M7.4 hand-offs): at most one write in flight per character across progress, skill and item writes; new changes wait for the next write and are never folded into one still unsettled; a `Conflict` re-reads and redoes from the fresh read (and logs loudly when it wasn't a resend); `Unreachable`, `UnexpectedStatus` or a cancelled write resend the exact same request with a delay (data, estimate 1 s, 2 s, 4 s, capped at 30 s) until the outcome is clear; after a `Conflict` on a resend a fresh read settles it; any other answer to a resend stops writing that character and raises an alert the server logs. A level-down below 10 with a branch is the skill write clearing it, then the progress write with the returned version, retried until it lands.
- **Release on leave:** the store tells the caller when a character's last write has settled, so the town can hand it to a dungeon (assumption 4); a server that stops waits for every queue to settle, up to a timeout (data, estimate 30 s), and logs any character still unsettled.

Acceptance (unit tests, in-memory store and a fake backend client):
- Two changes while a write is out: one write in flight, the second carries both changes after the first settles; no write ever carries a change twice after a lost answer and a resend.
- Lost answer cases: a resend after `Unreachable` lands once (the version lets only one in); a `Conflict` on a resend whose fresh read holds what was sent counts as landed; a fresh read that doesn't hold it is redone from the read with a loud line.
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
- Live check recorded in the PR against a local backend: log in, create, list, delete, log out.
- Item reads from the backend happen only on these screens (assumption 13): a scenario with the fake counts the player client's item reads, which stop once Enter world is pressed.

## M8.2e: Joining the town

Depends on: M8.1b, M8.2c, M8.2d  
Gate: none

- **Town scene** (assumption 2): `scenes/town/Town.tscn` from existing kit pieces and primitives, with a spawn point and the dungeon archway (inactive until M8.5b). `PROVENANCE.md` rows for anything new.
- **Join:** Enter world connects to the town and sends a join message (the session token and the character id); the server reads the character through its store, builds the player's session state (`SkillSession`, `LootSession` and the item id authority from M8.2b), spawns the player's node with a server-assigned `PlayerId`, and sends the client its own state (level, EXP, skills, skillbar, items), which the client puts into its local session holders for display; the client loads the town and takes control of its player (owner-simulated in town, assumption 3). Until M8.2f the server trusts the character id, and only when its configuration says so (`trustJoins`, default false; the scenario and dev configurations set it): otherwise joins are refused with "verification not available".
- **Leave:** on disconnect or logout the server saves through the queue and removes the player; a character already joined (another connection) is refused with a reason.
- **HUD in town:** HP, MP, level and the skillbar show the server's values for the player.

Acceptance:
- Online scenario `town_join`: the client logs in (in-memory store with one character at level 7 holding two items), joins, and its HUD shows level 7; the inventory window lists the two items; the server holds one player node with the character's `PlayerId`.
- Online scenario: joining the same character from a second client is refused with the reason; with `trustJoins` false the join is refused.
- Online scenario: a client that disconnects is saved (the in-memory store's version rose and holds the state) and removed from the town.
- Online scenario: after joining, the client's item state comes only from the server (assumption 13): the fake player backend's item read count stays the same while the player is in town, and the items shown are the server's.
- Live check recorded in the PR against a local backend: join, quit, and the backend shows the saved state.

## M8.2f: Verified join

Depends on: M8.2e, backend BE-1  
Gate: none

- The town (and later the dungeon, M8.5b) checks every join with the backend (BE-1, as the backend shapes it): the session's account, and that it owns the character named. A refused check refuses the join with a reason; the backend being unreachable refuses it too (never a fallback to trust). The account's role is kept with the player for M8.8a.
- `trustJoins` stays only for the in-memory store (scenarios, CI) and is refused with the backend store.
- `GameServerBackendClient` gains the check with its conformance entry.

Acceptance:
- Online scenario (in-memory store with the check faked): a join for another account's character is refused; a join for the player's own character passes; the role reaches the server's player record.
- Unit tests for the new client call (as M8.2a).
- Live check recorded in the PR: a second account can't join as the first account's character.

## M8.3a: Town presence

Depends on: M8.2e  
Gate: none

- Each client sends its player's pose and state each tick (position, facing, the motor's state that drives the pose: moving, jumping, dodging, holstered sprint), with the input frame; the server checks it against a speed cap per tick with slack and no teleports (data), and keeps its own copy.
- The server sends each client snapshots of the other players near it (assumption 3); clients spawn, interpolate and despawn the others' nodes (a presentation-only player: no input, no hitboxes, no outcome code), with the name above them (placeholder look).
- Players joining and leaving appear and disappear for everyone in town.
- Cost stated in the PR: bytes per second per client with 4 and 16 players in town (measured on one PC).

Acceptance:
- Online scenario `town_two_players` (the scenario's client and one bot): the bot walks a fixed path; the scenario's client sees the bot's node follow it within the interpolation delay plus 2 snapshots; the bot dodging shows the dodge pose.
- Online scenario: a report over the speed cap is clamped by the server and the others see the clamped pose; the clamp is logged at the rate limit.
- Online scenario: the bot leaving removes its node on the scenario's client.
- In town, LMB, RMB, skill keys, Q and F do nothing (assumption 2); Space, Shift and the holstered sprint work.

## M8.3b: Chat rules (engine-free)

Depends on: M8.1a  
Gate: none

- **Routing** (assumption 7): in town, "nearby" reaches the players within range of the sender (positions from the server), "party" reaches the sender's party; in a dungeon every message goes to the party; system lines go to one player. The party lookup is an interface (M8.4a provides it).
- **Limits:** message length (data), rate per player (data), empty or control-character messages refused; a muted player's messages are refused with a reason (the mute itself is M8.8b).
- **Commands:** a message starting with `/` is a command, parsed into a name and arguments and handed to a registry (`/invite`, `/leave`, `/trade` and the GM commands register later); an unknown command answers with a system line.
- The codec gains the chat messages.

Acceptance (unit tests):
- Nearby: a player at the range edge receives, one just past it doesn't; party messages reach every member wherever they stand in town and nobody else; a dungeon message reaches only the party.
- A message over the length, a sixth message inside the rate window, an empty one and one with control characters are refused with their reasons.
- `/` commands reach the registry with their arguments; an unknown one answers with a system line.

## M8.4a: Party rules (engine-free)

Depends on: M8.1a  
Gate: none

- **Parties** (assumption 6): invite, accept, decline, leave, the leader removes a member, the lead passes when the leader leaves, a party of one dissolves; size limit (data, 4); one party per player; invites expire (data); an invite to a player already in a party, to oneself or past the limit is refused with a reason.
- **Disconnects:** a member who disconnects from town leaves the party; one who drops from a dungeon stays a member while the reconnect window runs (assumption 5).
- Provides the party lookup for chat routing (M8.3b) and the roster for a dungeon start (M8.5b). The codec gains the party messages.

Acceptance (unit tests):
- A party of 4 refuses a fifth; an invite to someone in a party, to oneself and an expired invite's accept are refused.
- The leader leaving passes the lead to the longest-standing member; the last member leaving dissolves the party.
- A town disconnect removes the member; a dungeon drop keeps them until the window ends.

## M8.5a: Dungeon instance rules (engine-free)

Depends on: M8.1a  
Gate: none

- **Instances:** the town's instance manager hands out a port from a configured range and refuses a new instance past a maximum (data, default 4, estimate) with a reason the party sees; one instance per party; lifecycle starting, ready, running, ended, exited, with a start timeout (data) after which the instance counts as failed.
- **Join tokens:** one random token per roster member, one use, with an expiry (data, estimate 60 s); the dungeon accepts a join only with a valid token for a roster character.
- **Control link messages** between the town and its dungeon processes (ready, player left, run ended, shutting down), carried by the same codec; the instance secret on the dungeon's command line authenticates the link.

Acceptance (unit tests):
- The port pool never hands one port to two live instances and gets ports back when an instance exits; the maximum refuses the next start.
- A token works once, not after its expiry, and not for another character; a forged token is refused.
- A start that misses the timeout ends as failed and frees its port.

## M8.3c: Chat in the game

Depends on: M8.3a, M8.3b  
Gate: none

- **Chat window** (placeholder look, bottom left): Enter opens the input line and takes the input gate; Enter sends, Esc cancels; Tab switches between nearby and party in town (party greyed out when not in a party); in a dungeon the channel is party only. Lines show the channel, the sender and the text; system lines in their own colour.
- The server routes through M8.3b's rules; refused messages show their reason as a system line.
- **System notices:** the full-bag notice for a chest that doesn't fit and the chest-cap notice (backend M7.3c, SR 2026-12-23: "the inventory has no space, clean it") show as system lines (M8.10b raised them in the inventory window until now).

Acceptance:
- Online scenario (client and a bot): a nearby message reaches the bot at 10 m and not at 40 m; the scenario's typed message keeps the player standing still (the input gate holds while typing, then releases).
- Online scenario: a sixth message inside the window shows the rate-limit line; an unknown `/` command shows its system line.
- Online scenario: opening a chest with a full bag shows the notice in chat and the chest stays pending.

## M8.4b: Parties in the game

Depends on: M8.4a, M8.3c  
Gate: none

- `/invite <name>`, `/leave`, `/kick <name>` through the chat; an invite prompt (accept, decline; placeholder) on the invited player's screen; a party frame (names, levels and HP of the other members; placeholder look); the party channel in chat goes live.
- The server keeps the parties (M8.4a) and sends members their party's state.

Acceptance:
- Online scenario (client and two bots): the client invites both, they accept, all three see a party of 3 in their frames; a party message reaches both bots and not a third bot outside the party.
- Online scenario: the leader leaving passes the lead (the frame shows it); a declined and an expired invite leave the party unchanged.

## M8.5b: Dungeon handoff from town and back

Depends on: M8.5a, M8.4b, M8.2c  
Gate: none

- **Start** (assumption 6): the leader (or a solo player, a party of one) walks into the town's archway; with every member in town, a countdown starts; then the town saves and releases each member's character (M8.2c), starts a dungeon process (`-- --server dungeon` with the port, the instance secret and the roster on its command line), waits for its ready message, and sends each member the address and their join token.
- **In the dungeon:** clients disconnect from the town, connect to the dungeon with their token, the dungeon loads each character through the store and spawns the players into the dungeon scene, owner-simulated with presence as in town (combat comes with M8.6b). Until M8.6c the rooms' enemies don't spawn in a dungeon process (a flag the scenario sets), so the handoff can be tested alone.
- **Back:** a player leaving (Return, or the dungeon ending) is saved by the dungeon, and the client reconnects to the town and joins again. The dungeon reports players leaving and its end to the town, and exits when the last player has left or after the end timeout (assumption 8), saving anyone still in.
- **Failures:** a dungeon that doesn't start in time, or exits or crashes during the run, sends its party back to town with a placeholder notice; the town keeps no stale claim on those characters (it reloads them).
- **Reconnect** (assumption 5) within the window rejoins the same run; the dungeon drops and saves after it.
- Cost stated in the PR: memory and CPU of the town and one dungeon process on this PC (measured).

Acceptance:
- Online scenario `dungeon_handoff_solo`: a solo player enters the archway, lands in a dungeon process (a second server process exists), returns, and is back in town with the same level and items; the town and dungeon never held the character at the same time (the store's write log shows the town's save before the dungeon's read, and the dungeon's save before the town's read).
- Online scenario (client and a bot in a party): both reach the same dungeon process; the party chat works there; the client returns alone and the bot stays (assumption 8); the dungeon exits after the bot returns.
- Online scenario: killing the dungeon process mid-run returns both players to town with the notice; a forged token is refused by the dungeon.
- Online scenario: a bot dropped from the dungeon and reconnected within the window is back in the same run.
- The instance maximum refuses a party with its reason when every slot is used.

## M8.5c: Item id blocks for every server

Depends on: M8.5b, backend BE-2  
Gate: none

- Every server process (town and dungeons) starts its `ItemIdAuthority` from a reserved id block (BE-2, as the backend shapes it) and reserves the next block before the current one runs out (at a data share left, estimate 10%). A server that can't reserve one refuses actions that issue ids (split, chest opening, loot) with a reason, never issues an unreserved id.
- `GameServerBackendClient` gains the call with its conformance entry.

Acceptance:
- Unit tests: the authority never issues an id outside a reserved block; a refill happens before the block runs out; without a block, issuing actions are refused.
- Online scenario (in-memory store with blocks): a town and a dungeon issuing ids at the same time never issue the same id.
- Live check recorded in the PR against a local backend.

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

## M8.6b: Players in the dungeon

Depends on: M8.6a, M8.5b, SR's answer to question 1  
Gate: none

Written for the recommended answer (B); with (A) this task adds the server's simulation of each player from input frames and the owner's correction path instead of the owner's reports.
- The dungeon server keeps each player's pose and motor state from the owner's reports (as in town, with the same speed cap and no teleports), runs their activations' bookkeeping, and sends every client the other players' snapshots; the owner's own player isn't corrected unless it breaks the sanity limits (then it is moved to the server's pose, with a log line).
- ADR 0004 is amended (an "Online (M8.6b)" bullet): under (B) the owner decides its movement, dodge timing and the shield charge's halt, pass-through and run end; the server checks them within its limits and decides every outcome.
- The client's local authority is off in a dungeon process: `HitPipeline`, `DungeonRun`, `GroundDrops` and the enemies run only on the server.

Acceptance:
- Online scenario (client and a bot in a dungeon): the bot runs, jumps, dodges and does an L1 chain; the client sees its node do each within the interpolation delay plus 2 snapshots.
- Online scenario: a report breaking the speed cap moves the owner back to the server's pose, with the log line.
- Online scenario: on the client, the local `HitPipeline` resolves nothing in the dungeon (its resolved count stays 0) while the server's resolves the bot's hits on a training dummy the server test routine places.

## M8.6c: Enemies and rooms on the server

Depends on: M8.6b  
Gate: none

- Enemies, their AI (`EnemyBrain`), telegraph zones, projectiles, bosses, room flow (sealing, waves, gates) run only on the dungeon server. Clients get spawn, state snapshots, telegraph start and end, projectile spawns, gate changes and deaths (by room and enemy id, M4.4a) and show them interpolated.
- Rooms read the players inside the room, not every player in the scene; when a room seals, living party members outside are moved to its entry (assumption 9).
- Cost stated in the PR: bytes per second per client in the busiest room (measured).

Acceptance:
- Online scenario (client and a bot): the grunt room seals with both inside, its waves spawn on both clients, telegraph zones show on both at the same server tick (within one snapshot), and the gates open on both when the server says the room is clear (enemies killed by the server test routine).
- Online scenario: the bot standing outside when the room seals is moved inside (assumption 9); no room stays sealed with no living player inside.
- Online scenario: an enemy death shows on both clients once, named by (room, id).

## M8.6d: Hits on enemies over the network

Depends on: M8.6c  
Gate: none

- Clients' hitboxes send claims on enemies to the server (ADR 0004; under (B) from the owner's hitboxes); the server opens the activation when it accepts the attack (a basic attack or a skill, M8.6f for skills), resolves claims with its own enemy state and poses, and sends hit events to every client; presentation (sparks, damage numbers, hit-stop, knockback, launches) reacts only to events, as in solo.
- The server measures the slam height below the player in its own world; fills the knockback and pull direction from its poses; keeps its own attack table (attack ids registered on the server, a client's registration never used); keeps one combo counter per player (max combo for the grade is server data).
- Break gauge per party size (assumption 10).

Acceptance:
- Online scenario: the bot's L1 chain on a grunt deals the same damage on the server as solo (same attack data), and both clients show the same damage numbers from the events.
- Online scenario: a claim naming an activation the server never opened, or an attack other than the one opened, is dropped and counted (ADR 0004).
- Online scenario: an air slam reported from below the minimum height (measured by the server) doesn't open; one from above does.
- Online scenario: the combo counters of two players are separate and the grade's max combo is each player's own.
- Unit test: the break gauge for 1 to 4 players follows the data.

## M8.6e: Hits on players, HP, deaths and revives

Depends on: M8.6d  
Gate: none

- Enemy attacks on players resolve on the server against the player's reported state at that tick (pose, dodging, guard, posture); the server stamps the fresh guard press from the guard command's arrival and judges the guard's facing from the yaw in each input frame as it arrived (ADR 0004); skill guards' fresh-press budget is tracked from the commands as they arrived (M5.2e).
- HP, damage carry, knockdown, death and the 3 revives per player per run (`PlayerLife`) are the server's; the revive panel asks the server.
- Other players' HP shows in the party frame.

Acceptance:
- Online scenario: a grunt's hit on the bot lowers its HP on the server and on both clients by the same amount; a dodge with invulnerability at that tick avoids it; a perfect guard staggers the grunt (a guard command arriving inside the window).
- Online scenario: with the harness delaying the bot's packets, a guard press arriving after the hit's tick doesn't count as perfect, even if the bot pressed it in time on its own clock.
- Online scenario: the bot dies, uses a revive (asked through the server), and the revive count is 2 on both clients.

## M8.6f: Skills, MP, cooldowns and Wrath on the server

Depends on: M8.6e  
Gate: SR playtest

- A skill press (key or sequence) is a request the server checks with its own record (learned rank, MP, cooldown, branch, items and runes) before opening the skill's activations; the use snapshot is built on the server (ADR 0004), and the client's prediction shows the skill at once and is cancelled if the server refuses (with the "Not ready" cue).
- MP, cooldowns, Wrath (the gauge, the perfect-guard roll from a per-player seeded stream on the server, the ultimate and its buff) are the server's; each starts the run as in solo for every roster player (no late joiner, assumption 5).
- Wrath fill per room gets the party-size multiplier (assumption 10, default 1).
- Playtest note in the PR: two clients on this PC (or two PCs on the LAN): moving, combos, skills, guard and dodge timing, hit-stop and damage numbers, an ultimate, and a full run; what to compare with the offline test room.

Acceptance:
- Online scenario: a skill on cooldown or short of MP is refused by the server, the client shows "Not ready" and the skill's hits never land.
- Online scenario: a skill's damage on the server matches the solo use snapshot for the same rank, items and runes.
- Online scenario: two players' perfect-guard rolls come from separate streams (the same seeds give the same rolls in a rerun); the gauge starts empty for both at the run start.
- Every existing solo scenario still passes.

## M8.6g: Run results on the server

Depends on: M8.6e, M8.5c, M8.10a  
Gate: none

- `DungeonRun` on the server owns the run: the roster by `PlayerId`, kill and run EXP granted from the server's enemy data, grades per player, reward chests rolled and claimed on the server (the pending chest cap from M8.2b, with the notice), and saving each player at the end through the queue.
- Each client shows its own grade badge, results and chests from the server; the results panel's Return takes only the presser back to town (assumption 8). A client never shows "rolled when the grade is final" for a player not on the roster: a player outside the roster can't be in the run.
- Opening a chest on the results panel is an M8.10a request.

Acceptance:
- Online scenario (client and a bot, the dungeon shortened by the server test routine): both clear, each sees their own grade and chest count; the bot's EXP and chests are in the store after it leaves; the client pressing Return goes to town while the bot keeps playing.
- Online scenario: a run failed by both pays no EXP and no chests.
- Online scenario: a player at the chest cap gets the cap notice and the extra chests aren't given.

## M8.6h: Loot on the server

Depends on: M8.6d, M8.5c, M8.10a  
Gate: none

- Drop rolls, scatter and settling run on the server with the server's seeds; ground drops (with their beams) are sent to the clients in the room; R sends a pick-up request, and the server settles claims per tick in the M6.2a order; thrown drops are requests too (M8.10a's drop).
- The loot banner and the results panel's wait for the room's drops follow the server's drop list.
- The scatter cost is measured on the server with 5 kills on one tick at a crowded spot; if it is over 2 ms (estimate budget), the cell cache from the M6.2b note goes in.

Acceptance:
- Online scenario: an enemy's drops show on both clients at the same places; the client and the bot press R on the same tick for one drop and the nearer gets it (the M6.2a order), on both screens.
- Online scenario: a full bag gets "Inventory full" and the drop stays for the other player.
- Online scenario: a drop thrown by the bot can be picked up by the client.
- The PR records the scatter measurement and, if the cache went in, the time with it.

## M8.10a: Server-decided item and skill requests (engine-free)

Depends on: M8.1a  
Gate: none

- **Requests** with their results, in `Ashgate.Online`, handled by a server-side handler that applies the existing engine-free rules to the server's own `PlayerItems` and `PlayerSkills`: equip, unequip, split, drop (to the floor through the server's `GroundLoot`), enhance, open a chest (a named one or the oldest), place and remove a rune, unlock and rank up a skill, pick a milestone modifier, choose the branch, reset the tree, set and clear a skillbar slot.
- **Server context, never the client's:** whether a run is active (rune board, enhancement and the tree reset are refused during a run), the player's level (the authority sets the equipment level whenever the level changes), the branch rules (level at least `AdvancedLevel`, branch still null for a choice). `ChangeBranch` is not a request (a Dev command in M8.8a).
- Each result is the new state or a refusal reason the client shows; a request that changes nothing changes no revision. Requests are rate limited per player (data, estimate 20 per second).
- The codec gains the request and result messages.

Acceptance (unit tests):
- Each request applies the same rule as the M6 button handler did (same outcome on the same state), and each refusal reason the rules have comes back.
- A rune place, an enhancement and a tree reset are refused while the server's run is active, whatever the request says.
- A level change sets the equipment level at once, and an item needing that level can then be equipped.
- A branch choice below the advanced level, a second branch choice, and `ChangeBranch` sent as a request are refused.

## M8.10b: Item and skill windows send requests

Depends on: M8.10a, M8.2e  
Gate: none

- Online, the inventory window (I) and the skill window (K, with the rune board tab) send M8.10a's requests and show the server's state; their button handlers no longer call the rules, and `Refresh()` no longer calls `SyncItems()` every rendered frame (state is applied when the server's state arrives). Offline (debug test room), the windows use the local handler with the same requests.
- Refusals show where the action was (placeholder text); the full-bag chest notice shows in the inventory window (M8.3c moves it to chat).
- The town saves after a request that changed a character (assumption 4).

Acceptance:
- Online scenario: equip, unequip, split, drop, enhance, open a chest, place and remove a rune, rank up a skill and set a skillbar slot, each from its button, change the server's state and the store's saved state.
- Online scenario: a request refused by the server leaves the client's window showing the server's unchanged state and the reason.
- Online scenario: in town and in a dungeon run, the equipment, enhancement levels, chest count and chest opening the windows and the results panel show come only from the server's messages (assumption 13): no backend item read is made from the client while joined.
- Scenario (offline test room): every M6 inventory, enhancement, chest and rune board scenario still passes through the local handler.
- A check that no window code calls `SyncItems` from `Refresh` (a scenario counting state applications per rendered frame while a window is open: 0 without a state change).

## M8.7a: Trade rules (engine-free)

Depends on: M8.1a  
Gate: none

- **Trades** (assumption 11): request and accept, each side adds and removes items from the bag (not equipped gear or placed runes, and not unusable items from the load rule), both lock (changes after a lock unlock both), both confirm, then the swap happens in one step if both bags have room after the swap, or is refused with a reason. Distance and town-only checks come from the caller. A disconnect or walking out of range cancels.
- The save order on the server: the taker's write first, then the giver's (assumption 11).
- The codec gains the trade messages.

Acceptance (unit tests):
- A swap of a stack and a gear item lands in one step with the ids kept; a swap that wouldn't fit either bag is refused and nothing moves.
- A change after both locked unlocks both; equipped gear, a placed rune and an unusable item can't be offered.
- A cancel at any step leaves both inventories as they were.

## M8.7b: Trading in the game

Depends on: M8.7a, M8.3c, M8.10b  
Gate: none

- `/trade <name>` (or a trade request from the party frame), a trade window (both offers, lock, confirm, cancel; placeholder look), the server applying M8.7a and saving both characters in order.

Acceptance:
- Online scenario (client and a bot): they trade a stack for a gear item; both inventories and the store hold the swapped items with the same ids.
- Online scenario: walking out of range cancels the trade and nothing moves; a trade request in a dungeon is refused (town only).
- Online scenario: with the store failing the giver's write once, the taker holds the item and the giver's resend lands (no loss).

## M8.8a: Role-gated commands

Depends on: M8.2f, M8.3c  
Gate: none

- `CommandRegistry.Gate` widens to the caller (account and role) and the arguments; each command names the lowest role allowed (Dev for spawning items and enemies, teleport, god mode, level, EXP, branch change and the other character edits; Admin for server control such as stopping the server; Moderator for the M8.8b commands); unknown roles are refused.
- The console exists in release builds (assumption 12) and opens only for accounts whose role allows any command; every command runs on the server (the client sends the line, the server checks the role it holds from M8.2f, runs it, and answers). The offline test room keeps the local console in debug builds.
- Every command run and refused is logged on the server (caller, command, arguments, outcome).

Acceptance:
- Unit tests: the gate refuses a Player for every Dev command and a Moderator for item spawning and character edits (design.md, Roles), and allows a Dev; arguments reach the gate.
- Online scenario: a Player account's console doesn't open; a Dev account's `give` puts the item in its bag on the server; a forged command packet from a Player account is refused and logged.
- The release export contains the online console and not the offline cheats (a check on the release build's command list).

## M8.8b: Moderator tools

Depends on: M8.8a  
Gate: none

- Kick (disconnects a player with a reason), mute and unmute (until the server restarts or a time, data; M8.3b's mute hook), and logs: the server writes chat and commands to a log file on its PC (rotated by size, data, estimate 10 MB), readable by a Moderator with a `logs` command showing the last lines.

Acceptance:
- Online scenario: a Moderator kicks a bot (it is disconnected with the reason), mutes the client (its messages are refused with the mute reason), and `logs` shows those lines.
- A Player can't run any of them.

## M8.8c: Bans

Depends on: M8.8b, backend BE-3  
Gate: none

- `ban <name> [duration]` and `unban <name>` through the backend (BE-3, as the backend shapes it); a banned account's joins are refused with a reason by the verified join (M8.2f).
- `GameServerBackendClient` or the player client gains the calls with conformance entries.

Acceptance:
- Online scenario (faked backend check): a banned account can't join the town; after the ban ends or `unban`, it can.
- Live check recorded in the PR.

## M8.9a: The client under Steam's test app 480

Depends on: none  
Gate: none

- A C# Steamworks binding with a free license (for example Steamworks.NET, MIT) and Valve's Steamworks SDK redistributable (free), initialised with app 480 (`steam_appid.txt` beside the exe in development); `PROVENANCE.md` and the license files record them. If Steam isn't running, or the SDK fails to start, the game logs it once and goes on without Steam (dev login).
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
- Money rule: if the backend's Steam login needs a Web API key that SR's account can only get after a store purchase, the task stops and asks SR before anything is spent (question 9).

Acceptance:
- Unit tests for the new client call (as M8.2a), with a fake handler.
- Live check recorded in the PR: Steam login on app 480 against a local backend creates an account on the first login and reuses it on the second.
