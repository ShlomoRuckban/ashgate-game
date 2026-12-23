# M3 to M8: outline

These are outlines. The first chat of each milestone (task `Mx.0`) turns its outline into its own file (`M3-combat.md` and so on) with task-level acceptance criteria, checked against what earlier milestones actually built. The `Mx.0` chat also gives every task its `Depends on:` and `Gate:` lines, and adds a "Chat split" section when there are more than about 10 tasks (see `README.md`, "Task fields"). Expected gates: M3.2 to M3.5 (combat feel), M4.2 and M4.5 (telegraphs and boss patterns), M5.6 (Wrath), M6.2 (pickup race). Anything else only if a human really has to judge it.

## M3: Combat core

Refined in M3.0: the tasks, acceptance criteria and dependencies are in [`M3-combat.md`](M3-combat.md), which replaces this outline for M3 (M3.2 is split into `a`/`b`/`c`; M3.1 into `a`/`b`/`c`; M3.3, M3.4 and M3.5 into `a`/`b`). The original outline:

- M3.1: Hit detection: hitboxes and hurtboxes, damage events, the server-authority boundary (who decides a hit).
- M3.2: LMB and RMB chains with cancel windows and frame data in data files; `Ashgate.Combat` owns chain logic.
- M3.3: Hit feel: hit-stop, screen shake, knockback, hit sparks, damage numbers.
- M3.4: Launch, air juggle, Jump + LMB aerial attack, S + LMB air slam.
- M3.5: Guard (Q): frontal block, slow movement, perfect guard stagger, orange guard-break attacks.
- M3.6: Down Attack (F) on grounded enemies.
- M3.7: Training dummy with HP and a combo counter.
- M3.8: Holster the weapon; while holstered, moving is an automatic sprint, faster than the normal run (see design.md, Combat).

## M4: Enemies and dungeon rooms

Refined in M4.0: the tasks, acceptance criteria and dependencies are in [`M4-enemies-rooms.md`](M4-enemies-rooms.md), which replaces this outline for M4 (M4.1 is split into `a` to `e`, M4.3, M4.5 and M4.6 into `a` to `d`, M4.4 into `a`/`b`/`c`, M4.2 into `a`/`b`; M4.1c and M4.6a are new: player reactions to enemy hits, and player HP, death and revives). The original outline:

- M4.1: Enemy base: HP, poise and stagger, death, spawn-in.
- M4.2: Telegraphs: red (dodge or guard) and orange (dodge only) floor zones, shapes as data.
- M4.3: Three enemy archetypes (melee grunt, ranged, heavy), simple state-machine AI.
- M4.4: Room flow: gates seal, waves, gates open on clear; a run of rooms.
- M4.5: Mid-boss and boss pattern framework (phases, break gauge).
- M4.6: Results screen with a grade per category (time, max combo, damage taken, revives) and an overall grade that scales EXP and sets the number of reward chests, live grade badge on the HUD during the run; 3 revives per player.

## M5: Skills

Refined in M5.0: the tasks, acceptance criteria and dependencies are in [`M5-skills.md`](M5-skills.md), which replaces this outline for M5 (M5.1 is split into `a`/`b`/`c`, M5.2 into `a` to `d`, M5.3 to M5.7 into `a`/`b`, each with an engine-free part first; M5.1b MP and cooldowns and M5.1c the launch height and pull-in hit effects are new). The original outline:

- M5.1: Skill data format: sequence, cost, cooldown, frame data, effects.
- M5.2: Sequence matching including directions and air state, fallback to basic attacks on cooldown or low MP.
- M5.3: Skillbar 1–9 (skills without a sequence, or shortcuts to basic-set skills), HUD.
- M5.4: Skill tree: unlock, rank, milestone modifier choice. No stat nodes.
- M5.5: Warrior base skills (placeholder names) and the two advanced branches at level 10.
- M5.6: Wrath gauge and ultimate.
- M5.7: XP and levels to 20.
- M5.8: Per-class movement skill (e.g. a shield charge for shield users, a teleport for the shaman), see design.md, Classes.

## M6: Loot and progression

Refined in M6.0: the tasks, acceptance criteria and dependencies are in [`M6-loot.md`](M6-loot.md), which replaces this outline for M6 (M6.1 is split into `a`/`b`/`c`, M6.3 and M6.5 into `a`/`b`/`c`, M6.2, M6.4 and M6.6 into `a`/`b`, each with an engine-free part first). The skill tree reset stays free in M6 as a working assumption (question 1 there, on #52). The original outline:

- M6.1: Item and rarity data; drop tables (chances tuned later).
- M6.2: Shared ground drops, R to pick up, rarity beams.
- M6.3: Inventory and equipment UI.
- M6.4: Enhancement with falling success rates; failure never destroys the item.
- M6.5: Rune board: about 9 slots, skill-specific runes, set bonuses at 3/4/5/6 with a preview, rarity effects, Mythic skill changes.
- M6.6: Per-player end-of-dungeon reward chests (count from the grade), loot straight into the player's inventory.
- For M6.0 to ask SR: whether the skill tree reset (free in M5) costs something once the economy exists. Equipped items feed skill numbers through M5.1d's use snapshot.

## M7: Backend (`ashgate-backend`) and persistence

- M7.1: Accounts with a dev login; Steam login designed but not wired.
- M7.2: Roles: Admin, Dev, Moderator, Player.
- M7.3: Characters, inventory, equipment, runes and progress in PostgreSQL, behind an OpenAPI contract.
- M7.4: The game talks to the backend through a generated or hand-written client that matches the contract. Refined in [`M7-backend.md`](M7-backend.md); the rest of M7 is planned in `ashgate-backend/docs/plan/M7-backend.md`.
- M7.5: Server-authoritative saving: only game servers can write progress.

## M8: Online

Refined in M8.0: the tasks, acceptance criteria and dependencies are in [`M8-online.md`](M8-online.md), which replaces this outline for M8 (M8.4, M8.7 and M8.9 are split into `a`/`b`, M8.1, M8.3 and M8.8 into `a` to `c`, M8.5 into `a` to `d`, M8.2 into `a` to `f`, M8.6 into `a` to `i`, engine-free parts first in a new `Ashgate.Online` project; M8.10a/b, the server-decided item and skill requests, are new). Question 1 there (who simulates a player in a dungeon, and how latency is handled) blocks M8.6b to M8.6f until SR answers. The original outline:

- M8.1: Dedicated server export of the game; the town server process.
- M8.2: Login, character select and joining the town.
- M8.3: Town presence: other players move and animate; proximity chat; party channel.
- M8.4: Parties (up to 4) formed in town.
- M8.5: Dungeon instance process per party, handoff from town and back.
- M8.6: Combat replication in dungeons with the server deciding hits, damage and loot.
- M8.7: Trading between players.
- M8.8: Role-gated commands (cheat console becomes GM tools).
- M8.9: Steam integration on test app 480.
