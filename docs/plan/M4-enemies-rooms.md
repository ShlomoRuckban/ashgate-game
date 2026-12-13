# M4: Enemies and rooms

Goal: the Warrior clears a short greybox dungeon. Its rooms seal their gates until their waves of enemies are dead. Three enemy archetypes warn before they hit with red and orange floor zones, and a mid-boss and a final boss have phases and a break gauge. A results screen gives a grade per category. The player has HP, can die, and has 3 revives per run. See design.md, sections Combat (telegraphs, guard, resources), Dungeons, and Gear and loot (what the grade sets).

Refined in task M4.0 against what M3 built (`docs/progress.md`, the M3 entries, their "For M4" notes and the M4 questions on #52), then revised after plan-reviewer and designer review on #117. Tasks too big for one chat are split:
- the outline's M4.1 into M4.1a/b/c/d/e (M4.1c is new: how the player reacts to enemy hits; M4.1e is the M3 lying-hurtbox follow-up);
- M4.2 into M4.2a/b;
- M4.3 into M4.3a/b/c/d (the engine-free brain is split from the grunt in the game);
- M4.4 into M4.4a/b/c;
- M4.5 into M4.5a/b/c/d (M4.5d is the boss avoidability check);
- M4.6 into M4.6a/b/c/d (M4.6a adds player HP and death, which M3 left out and revives need; M4.6d is the stacked input gate the new panels need).

Revised again after plan-reviewer round 2: the avoidability check, the input gate and the lying hurtbox became their own tasks.

## How gates work in M4 (SR decision, 2026-12-12)

The M3 rule carries over. The `Gate: SR playtest` lines still mark the tasks whose feel or looks SR has to judge: M4.2b (telegraph zones), M4.5b and M4.5c (boss patterns). During M4 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions don't block either: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and the question goes to the pinned Decisions for SR issue (#52) for SR to answer at the end.

## Chat split (SR decision, 2026-12-12)

M4 runs in three orchestrator chats, one after another, never at the same time:
1. **First chat (done):** M4.1a to M4.1e, M4.2a, M4.2b, M4.4a, M4.6b and M4.6d.
2. **Second chat:** M4.3a, M4.3b, M4.3c, M4.3d, M4.4b, M4.5a and M4.5d. It stops when all seven are merged and `dev` CI is green.
3. **Third chat:** M4.6a, M4.4c, M4.5b, M4.5c and M4.6c, then the release PR and the progress docs PR.

## Working assumptions (SR has not answered yet)

design.md doesn't decide these. Every task follows them until SR says otherwise. They go to the Decisions for SR issue (#52), phrased so "yes" accepts them. Where an M3 question on #52 is still open, the assumption below takes its recommended answer and names it.

1. **Player HP.** The player has HP (data). There is no regeneration and no healing item in M4 (consumables and quick slots aren't scheduled yet). HP carries from room to room. It refills on a revive, and on entering a boss room (data; on by default), so dying on purpose is never the best way to heal before a boss. Damage taken shows on a HUD bar, not as numbers over the player.
2. **Death and revives.** At 0 HP the player falls, can't act and is "out". Enemies stop targeting them, and attacks pass over them. A revive panel (cursor shown, a placeholder button) revives the player where they fell, with full HP and a short invulnerable window (data). In a run each revive uses one of 3 (design.md). A player who dies with no revive left stays out. The run fails only when every player in it is out (in solo: the death after the third revive). Then a "run failed" panel shows, with no grade, and sends the player back to the test room. Outside a run (the test room) revives are free and unlimited. Party members reviving each other is M8.
3. **Enemy hits on the player** (answers "decide in M4" on #52):
   - A landed enemy hit gives the player hit-stop and knockback from the attack's data, plus a short flinch (data, default 8 ticks) that cancels what the player was doing (attack, guard stance, holstered sprint).
   - A dodge pressed during the flinch fires on its first free tick while it is still inside its buffer window (9 ticks). Holding Q through a flinch raises the guard again on the first free tick, without the perfect-guard window, since that needs a fresh press.
   - Attacks flagged `KnocksDown` floor the player instead. The player then gets up with an invulnerable window like the dummy's, and while getting up, attacks pass over the player (no event), as they do for enemies.
   - A player who just got up can't be knocked down again for a data time (knockdown-loop guard).
   - A blocked or perfect-guarded hit causes no flinch.
4. **Freeze budget** (#52, M3.3a question, "yes"): a character is frozen by received hits for at most a data number of world ticks within a data window (default 24 frozen ticks in any 60, set by M4.1d's test: the densest solo string reaches 23), so a pack can't keep the player frozen, nor a party an enemy. Freezes from hits a character deals don't count against it.
5. **Poise.** Max poise is data. With max poise 0 (grunt, ranged) the enemy is never armored, and every landed hit flinches it and knocks it back. With max poise above 0 (heavy) it has three poise states:
   - **Armored:** hits lower its current poise but don't flinch or knock it back. Partial poise damage refills after a data number of ticks without a hit.
   - **Broken:** reached when current poise hits 0, for a data number of ticks. The enemy flinches, is knocked back and can be launched.
   - **Refilling:** after Broken, poise climbs back to max over data ticks. The enemy is armored again with its current poise, so reaching 0 breaks it again.

   A perfect guard staggers any enemy, whatever its poise (design.md: a perfect guard "staggers the attacker").
6. **Launch resistance** (#52, M3.4a question): grunts and ranged enemies can be launched. A heavy can be launched only while its poise is Broken, and bosses only while their break gauge is broken (assumption 14). A launcher on a target that resists acts like a basic hit, and basic hits don't pop it in the air.
7. **Dead and spawning enemies** (M3.7 note): attacks pass over an enemy that is spawning in or dead (dropped like a downed target, with no event), so they don't pad the max combo. Spawn-in lasts a data number of ticks (default 45). During it the enemy shows a placeholder spawn effect and doesn't move or attack. A dead enemy leaves every collision layer on the tick it dies, falls, fades, and is removed after a data time.
8. **Enemy awareness, targeting and attack slots.**
   - Enemies exist only in a room's waves and know where every player in the room is (no aggro radius or stealth in M4).
   - Each enemy targets the nearest living player and re-checks every data number of ticks.
   - Attack slots come in two pools per player, each a data number: melee (default 2) and ranged (default 1, decided in M4.3c's review). Holding a slot covers winding up or swinging, so at most 3 enemies (2 melee, 1 ranged) wind up or attack one player at once. The rest keep their distance. Bosses use no slot.
   - An enemy gives its slot back on any interrupt (flinch, stagger, launch, knockdown, broken), on death and on a retarget. Waiting enemies take turns, so every enemy gets to attack.
   - The last part of every windup (data, default 8 ticks) can't be interrupted. Hits still land and deal damage but don't flinch, so mashing can't keep a 0-poise enemy from ever attacking.
   - Enemies path with Godot navigation (a baked navmesh). The decisions (what to do, whom to chase, when to attack) are engine-free, so M8's dungeon server runs the same brain.
9. **Collisions** (#52, M3.1c question, "revisit in M4": unchanged): enemy bodies collide with each other and two-way with the player, and an enemy never rests on another's head (it slides off, as the player does). A dodge still stops at an enemy body. If packs trap the player in playtest, a later task lets dodges pass through enemies.
10. **Telegraph zones** (extends M3 working assumption 10):
    - The shapes are circle, ring, rectangle and cone (sector), and the area that hits is exactly the drawn zone.
    - A zone has a height (data per zone, default 4 m, above the player's highest jump). Jumping doesn't escape a floor zone: the answers are a dodge or, for red, a guard (design.md).
    - Leads have minimums: red zones show at least the 0.4 s floor (24 ticks, `SparringTuning.MinLeadTicksFloor`) before they hit, and orange zones at least 36 ticks. A zone fills toward its edge as the hit nears, so its timing is readable.
    - The zone and the attacker's facing lock when the windup starts: a zone never moves after it appears.
    - Zones are unlit and glowing, red solid with a thin edge, orange striped with a thick edge.
11. **Guard source** (ADR 0004's M4 note, revised in review): the guard's frontal arc, and a hit event's `Away`, measure from each attack's source.
    - For melee swings and for every zone, including zones placed on or around the target, the source is the caster. A zone dropped on the player is guarded by facing whoever cast it.
    - For projectiles, the source is the projectile.
    - When the source position is missing, the hit counts as from the front (blocked), replacing today's "the hit lands".
12. **Projectiles.**
    - The aim locks when the line zone appears, and the zone is as long as the projectile's range. The zone stays until the projectile passes its end or is gone.
    - Projectiles ignore same-team hurtboxes. A projectile ends on the first target it reaches with any outcome (hit, block, perfect guard, guard break) except a dodge's invulnerability, which it passes through. It also ends on a wall or at its range.
    - A perfect guard against a projectile staggers the archer (design.md: it staggers the attacker).
13. **Rooms** (#52, M3.3a ledge and M3.8 jump questions):
    - M4 rooms are flat arenas with walls, bounds and a ceiling, and no pits or gaps. Knockback at ledges and the 6.8 m holstered jump wait for the first room with a gap.
    - The exit gate starts closed. The room seals when a living player crosses the entry trigger, which sits a few metres inside the room: the entry gate then closes. A gate closes only while no body overlaps it, and gates are taller than any jump.
    - Each wave spawns when every enemy of the wave before is dead. Spawn points are pushed clear of players. An enemy that is stuck, or outside the room's bounds, is put back at its spawn point. Clearing the last wave opens the exit gate.
    - No wave banners (they belong to the backlog's survival mode).
14. **Bosses and the break gauge.**
    - Bosses (mid-boss and final boss) have super armor: hits never flinch them or knock them back.
    - Bosses take no hit-stop from hits they receive (the attacker still freezes), so their pattern and telegraph timings run unstretched on their own tick, which then always matches the world tick.
    - Each landed hit lowers the break gauge by its attack's break value (data, default its damage). A perfect guard staggers a boss for its own boss stagger length (data, shorter than an enemy's) and also lowers the gauge by a data chunk.
    - At 0 the boss is **broken** for a data time. It stops its pattern, staggers, and can be launched, juggled and downed. Super armor and the pattern come back only once it is Standing again; the gauge then refills to full and the pattern resumes.
    - Phases change at HP thresholds (data). HP stops at each threshold until that phase has started, after the current attack ends, so no phase can be skipped.
    - A boss bar (HP and break gauge) shows at the top of the HUD while a boss is alive.
15. **The dungeon.**
    - One greybox dungeon of 5 rooms: combat, combat, mid-boss, combat, final boss (design.md: 3 to 5 rooms, a mid-boss, then a final boss).
    - It is entered through an archway in the test room, which stands in for the town until M8.
    - The run starts when the player passes the archway and ends when the final room is cleared. The results or "run failed" panel then sends the player back to the test room.
    - If the final boss dies on the same world tick as the last living player's final death, the run counts as cleared.
16. **Grades.**
    - Per-dungeon data holds the thresholds for S, A, B, C and D in each category.
    - Clear time is counted in world ticks from the run's start. Damage taken is a fraction of the player's max HP (1.0 = one full bar), so later gear doesn't change the scale.
    - The overall grade is the mean of the four category scores (S = 4 to D = 0), rounded to the nearest grade, with a half rounding down.
    - The overall grade picks an EXP multiplier and a chest count from data (default S 1.5x / 4, A 1.25x / 3, B 1.0x / 2, C 0.9x / 1, D 0.75x / 1). M4 only shows them: EXP arrives in M5.7 and chests in M6.6.
    - The live HUD badge computes the same grade with the clear time so far.
    - Dying ends the current combo, and the max combo is kept.

## Rules for every M4 task

- **M3 rules still hold:** the clocks (each character's gameplay tick, the world tick for the resolver), scenarios keyed off observed state, the authority boundary (ADR 0004: hitboxes claim, the resolver decides), and tunables in data with sanitizing.
- **Engine-free first.** Enemy rules, AI decisions, telegraph shapes and timing, room and wave flow, boss patterns and grades live in `Ashgate.Combat`, with unit tests. Godot code is bodies, navigation, visuals and glue. The dungeon server (M8) will run the engine-free parts.
- **Co-op ready.** Code that picks or counts players takes a list of players, not "the player": targeting, revives, "out" and grades are per player.
- **"Living" is an input until M4.6a.** Targeting (M4.3a), room sealing (M4.4a, M4.4b, M4.4c) and the run outcome read a per-player living flag as an input. Engine-free tests set it both ways. In the game it stays always true until M4.6a adds death; M4.6a wires it and tests the in-game checks (an out player isn't targeted and doesn't seal a room).
- **Activations end with their node.** Every node that opens a hit activation (zones, projectiles, enemy swings) ends it in `_ExitTree`, so a freed node leaves no open activation.
- **Placeholders only.** Enemies, gates, zones and UI are built from Godot primitives and the greybox kit. Each new mesh, shader or UI piece gets a `PROVENANCE.md` row. Enemy names, UI labels and boss names are placeholder text, also recorded there.
- **Test room stays.** The training dummy, the sparring post and the practice strip keep working, and their scenarios keep their intent. Enemy scenarios that need navigation use `scenes/scenarios/EnemyArena.tscn` (created in M4.3b), not the test room.

## Not in M4

- Skills, MP and Wrath (M5).
- XP and levels (M5.7). The results screen shows only the EXP multiplier.
- Loot and reward chests (M6). The results screen shows only the chest count.
- Consumables and quick slots.
- Difficulty tiers.
- Parties and other players (M8).
- The town.
- Wave banners.
- Rooms with pits or gaps.
- Animation assets.

## Dependency graph

```
Start together:   M4.1a   M4.1d   M4.1e   M4.2a   M4.4a   M4.6b   M4.6d

M4.1a                  ──► M4.1b
M4.1d                  ──► M4.1c
M4.2a                  ──► M4.2b
M4.1a + M4.1c + M4.2a  ──► M4.3a
M4.3a + M4.1b + M4.2b  ──► M4.3b
M4.3b                  ──► M4.3c, M4.3d
M4.1c + M4.4b + M4.6d  ──► M4.6a
M4.3a                  ──► M4.5a
M4.5a                  ──► M4.5d
M4.3b + M4.4a          ──► M4.4b
M4.4b + M4.3c + M4.3d  ──► M4.4c
M4.4c + M4.5d + M4.6a  ──► M4.5b
M4.5b                  ──► M4.5c
M4.4c + M4.6a + M4.6b  ──► M4.6c
```

How the graph runs:
- M4.1a, M4.1d, M4.1e, M4.2a, M4.4a, M4.6b and M4.6d start together. M4.1a, M4.1d, M4.2a, M4.4a and M4.6b are engine-free; M4.1e changes only the training dummy, and M4.6d only the input gate.
- M4.1b runs once M4.1a is in, M4.1c once M4.1d is in, and M4.2b once M4.2a is in.
- The engine-free brain (M4.3a) needs the enemy states, the player's knockdown flag and the zone shapes. M4.5a can start as soon as M4.3a is in, and M4.5d once M4.5a is in.
- The grunt in the game (M4.3b) also needs the enemy node and the zone node. After M4.3b, the ranged (M4.3c) and heavy (M4.3d) enemies, and the rooms (M4.4b, once M4.4a is in) run in parallel. Player death (M4.6a) follows the rooms, since it checks that a dead player doesn't seal one, and also needs the input gate (M4.6d).
- The dungeon (M4.4c) needs all three archetypes. The bosses need the dungeon for their rooms, the avoidability check, and player HP (M4.6a) for the HP refill on entering a boss room. The results screen needs the dungeon, player death and the grade rules.

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines):
- M4.1a and M4.1d: the target-state machine and the resolver (spawning and dead states vs poise, launch resistance and the freeze budget).
- M4.1b and M4.1c: `HitPipeline` and the resolver's target state (dead targets vs the player's knockdown).
- M4.1b and M4.2b: `scenes/TestRoom.tscn` (the dev spawn spot vs the sparring post's new zones).
- M4.1a and M4.1c: the resolver's pass-over rule (spawning and dead targets vs a player getting up).
- M4.2a with M4.1a and M4.1d: `HitResolver.cs` and `HitClaim.cs` (the guard source and attack-spec fields vs the new target states, poise damage and launch rule).
- M4.1c and M4.2b: the sparring post (`SparringPost.cs`, `scenes/kit/SparringPost.tscn`): attack data for the player's reactions vs the post's new zones.
- M4.1b and M4.1e: `TrainingDummy` and any base it shares with `Enemy` (whichever merges second makes the lying hurtbox work on enemies too).
- M4.6d with M4.1b and M4.3b: the dev console (the input gate vs the `spawn_enemy` command).
- M4.3c, M4.3d and M4.4b: `config/enemies/`, `scenes/scenarios/EnemyArena.tscn`, the brain's archetype hooks and the dev `spawn_enemy` kinds.
- M4.3c, M4.3d and M4.5a: the engine-free brain (new behaviours vs the boss pattern runner).
- M4.6a and M4.3c/M4.3d/M4.4b: `PlayerController`, `CharacterMotor` (the death state) and the HUD.
- M4.5b, M4.5c and M4.6c: the dungeon scene and the HUD (the boss bar vs the grade badge).
- M4.5b and M4.6a: the HUD (the boss bar vs the player's HP bar). M4.5b merges after M4.6a, so it combines them.

## M4.1a: Enemy life and death (engine-free)

Depends on: none  
Gate: none

Health, spawn-in and death for every enemy, in `Ashgate.Combat`. Extends M3's target-state machine and `TargetHealth`.

- **Health with death:** a health mode that dies at 0 instead of refilling (the training dummy keeps refilling). The target reports the world tick it died.
- **Spawning and Dead states** in the target-state machine (working assumption 7). Spawning lasts a data number of the target's ticks, then becomes Standing. Dead is final. The resolver drops claims on a spawning or dead target as passed over, like a downed one (ADR 0004 updated).
- **Enemy tuning** record: HP, spawn-in ticks, despawn ticks and the M3 target numbers, sanitized like `TargetTuning`. M4.1d adds poise and the launch rule.

Acceptance (unit tests):
- Health: damage to 0 dies once, on that tick; damage after death does nothing; the refilling mode still refills.
- States: Spawning lasts its ticks, then becomes Standing. Dead never changes. The resolver passes over spawning and dead targets without using them up, and a hit on the tick a target becomes Standing lands.
- Sanitizing.

## M4.1d: Poise, launch resistance and the freeze budget (engine-free)

Depends on: none  
Gate: none

The rules that decide whether a hit moves a target, in `Ashgate.Combat`.

- **Poise** (working assumption 5): max poise, plus the Armored, Broken and Refilling states. Poise damage per attack is data (default: its damage). An enemy with max poise 0 is never armored. That is a different case from an armored enemy whose current poise reached 0, which is Broken. A perfect guard staggers whatever the poise.
- **Launch resistance** (working assumption 6): a per-target rule, "launchable always", "only while poise is Broken" or "only while broken" (bosses, M4.5a). A launcher on a resisting target acts like a basic hit, and basic hits don't pop it in the air.
- **Freeze budget** (working assumption 4) on M3's `HitStop`: the frozen world ticks from received hits are capped per window (data). Freezes from dealt hits don't count. It applies to players and targets.

Acceptance (unit tests):
- Poise: max poise 0, so every hit flinches and knocks back. Armored: a hit below the break neither flinches nor knocks back, and partial damage refills on the exact tick. The breaking hit makes it Broken for exactly its ticks, with flinch, knockback and launch allowed. Refilling climbs back to max over its ticks, and a hit that takes it to 0 breaks it again. A perfect guard staggers an Armored target with full poise.
- Launch resistance: each rule with a launcher and with an airborne pop.
- Freeze budget: hits whose hit-stops add up past the budget inside the window freeze for exactly the budget's frozen ticks. Outside the window the budget is full again, and dealt freezes don't use it. The densest string the shipped Warrior data allows one player to land on one target never reaches the default budget, so solo hit feel is unchanged. This test decides the default: a rough count put a solo L1-L2-L3-RMB string at about 19 frozen ticks in 60. The test found L1-L2-launcher-R1-L2-L3 at 23, so the default became 24.
- Sanitizing.

## M4.1b: Enemy base in the game

Depends on: M4.1a  
Gate: none

The Godot node every enemy builds on.

- **`Enemy` body:** a `CharacterBody3D` on the `enemies` layer, with a hurtbox, the target-state machine and health from M4.1a, and its own tick (hit-stop pauses it). It has gravity, knockback and launch, as the training dummy has them. Shared code with `TrainingDummy` may move into a common base, but the dummy keeps its behaviour (it refills and never dies).
- **Spawn-in:** a placeholder effect (for example rising out of a glowing floor ring) for the spawn-in ticks.
- **Death:** at 0 HP the enemy leaves every collision layer, drops (or falls, if airborne), fades, and is removed after the despawn time. A `Died` event (with the enemy and the world tick) fires once, on the tick it died.
- **HP bar** over each enemy (placeholder), hidden at full HP until it is first hit.
- **Enemy-enemy collision** (working assumption 9): enemy bodies collide with each other, and an enemy that lands on another slides off.
- Dev console `spawn_enemy [kind] [x y z]` (debug builds) spawns a basic test enemy for now. M4.3b, M4.3c and M4.3d add their kinds.

Acceptance:
- Scenario: a spawned enemy is hit by nothing during spawn-in (a scripted hitbox activation gives no event), then takes hits. The spawn effect shows for the spawn-in ticks.
- Scenario: hits take its HP to 0, and it dies on that tick with one `Died` event. On that tick its body leaves the collision layers (the player walks through where it lies), attacks pass over it, and the combo counter doesn't rise on it. It is removed after the despawn time. A launched enemy killed in the air falls to the floor before it fades.
- Scenario: two enemies pushed into each other don't overlap (their centres never come closer than two body radii minus a tolerance).
- Scenario `enemy_lands_on_enemy_head`: an enemy launched over another lands on the floor beside it within a data number of ticks and never rests on its head.
- Every training dummy scenario passes with its intent kept.

## M4.1e: Lying hurtbox when downed

Depends on: none  
Gate: none

The M3 follow-up (#52, M3.4a/M3.6 question, "yes"): the downed training dummy is drawn lying down, but its hurtbox stays upright at its feet.

- While downed, the dummy's hurtbox lies along the drawn body. It goes back upright when the dummy stands.
- If M4.1b is already merged, the enemy base gets the same. Otherwise M4.1b carries it through the code it shares with the dummy (see the merge overlaps).

Acceptance:
- Scenario: the downed dummy's hurtbox lies flat. A down attack reaches its head end, and a hitbox above the lying body misses.
- Scenario: after the get-up the hurtbox is upright again, and a standing LMB hits the dummy as before.
- The `down_attack_*` and `launch_*` scenarios keep their intent.

## M4.1c: Player reactions to enemy hits

Depends on: M4.1d  
Gate: none (judged at the release playtest with the enemies)

The M3.3a "for M4" note: enemy attacks freeze and push the player (working assumption 3).

- **Hit-stop and knockback** for the player from enemy attack data, under the freeze budget (M4.1d). The sparring post and the practice hazard get data too.
- **Flinch:** a landed enemy hit cancels the player's attack, guard stance or holstered sprint into a flinch (data, default 8 ticks). Presses are buffered during it.
  - A dodge pressed on the flinch's first tick fires on its first free tick (8 is inside the 9-tick dodge buffer).
  - With Q held through the flinch, the guard comes back on the first free tick, without a perfect-guard window.
  - Blocked and perfect-guarded hits don't flinch.
- **Knockdown:** attack data gets a `KnocksDown` flag. A flagged hit floors the player for data ticks, then a get-up follows with an invulnerable window (data). Attacks pass over a player who is getting up, with no event, matching `HitResolver`'s rule for targets that are getting up. There is no input while down. The knockdown-loop guard means a player who just got up can't be knocked down again for a data time.
- Engine-free in `CharacterMotor`, with the numbers in data.

Acceptance:
- Unit tests: the flinch length and what it cancels. A dodge pressed on the flinch's first tick fires on its first free tick. The guard comes back after a flinch with Q held, and isn't perfect. The knockdown, get-up invulnerability and loop-guard lengths. A block causes none of them.
- Scenario: a red sparring swing landing on the player mid-attack cancels the attack, freezes the player for the swing's hit-stop, and pushes them back by its knockback (within a tolerance). A blocked swing does neither.
- Scenario: a scripted `KnocksDown` hit floors the player. A second activation during the get-up passes over (no hit event, no damage). A `KnocksDown` hit right after the get-up ends, inside the loop guard, doesn't floor them again.
- Scenario: a pack stand-in (three scripted hitboxes hitting every 4 ticks, with 10 hit-stop each) never freezes the player more than the budget in any window.
- The `dodge_*`, `guard_*` and `holster_*` scenarios keep their intent.

## M4.2a: Telegraph zones (engine-free)

Depends on: none  
Gate: none

The shapes and timing of red and orange floor zones, as data.

- **Shapes** (working assumption 10): circle (radius), ring (inner and outer radius), rectangle (width, and length forward from its origin) and cone (radius, angle). Each is placed by an offset and a yaw relative to its anchor (the caster, or a world point it chose), and has a height (default 4 m).
- **Containment:** whether a target (its feet position, height above the floor and body radius) is inside. The authority uses it to decide whom a zone hits, so what is drawn is what hits.
- **Timing:** each zone has lead (warning) ticks, active ticks and a colour. Leads below their minimum are raised to it with a warning, like `SparringTuning`: 24 ticks for red, 36 for orange. Orange zones break guards. The anchor and the zone lock when the lead starts.
- **Guard source** (working assumption 11): attack specs gain a guard source, either the caster or the projectile. The resolver measures the guard arc and the event's `Away` from it. A missing source position counts as from the front (ADR 0004 updated). This replaces `GuardRules.InFront`'s "a source on the target's own spot is in front" for zones, which are always measured from the caster.

Acceptance (unit tests):
- Containment for each shape at its edges (a body just inside and just outside, counting the body radius), rotated and offset. A target inside the footprint above the zone's height isn't contained, and one just below it is.
- The lead clamps for red and orange, the orange guard-break flag, and sanitizing (negative sizes, a cone angle outside 0-360).
- The PR edits ADR 0004's M4 note to say zone hits are measured from the caster (also zones placed on or around the target), and projectiles from the projectile.
- Guard source: a zone placed on the player's own spot is blocked by a guard facing the caster and lands on a guard facing away from it. A guard facing the caster blocks a zone centred behind the player. `Away` points from the caster. A missing source position blocks.

## M4.2b: Telegraph zones in the game

Depends on: M4.2a  
Gate: SR playtest (telegraph readability)

- **Zone node:** draws a zone of any M4.2a shape on the floor: unlit and glowing, red solid with a thin edge or orange striped with a thick edge. It fills toward its edge as the hit nears. On its active ticks it submits claims for every hurtbox the shape contains, through the hit pipeline. It ends its activation in `_ExitTree`.
- **The sparring post** uses zone nodes instead of its own marker quads, so there is one telegraph system. Its scenarios keep their intent.
- A test-room practice spot fires each shape in turn, in both colours (through a dev or scenario hook), for the playtest.

Acceptance:
- Scenario: for each shape, a player standing just inside the edge is hit once and one standing just outside isn't. The zone is visible for at least its minimum lead before its first active tick.
- Scenario: guarding toward the caster blocks a red zone. An orange zone breaks the guard. A player at the top of a jump inside a zone is hit.
- Scenario `placed_zone_on_player_guard_facing_away`: a red zone placed on the player's spot by a caster in front of them lands when the player guards facing away from the caster, and is blocked when they guard facing it.
- Scenario: the fill reaches the edge on the first active tick. A zone node freed mid-lead leaves no open activation.
- The `sparring_*` and `guard_*` scenarios pass with the post's new zones.
- Screenshots of every shape in red and orange, and mid-fill, plus a playtest note on readability.

## M4.3a: Enemy brain (engine-free)

Depends on: M4.1a, M4.1c, M4.2a  
Gate: none

The decisions every enemy makes, in `Ashgate.Combat`, with no Godot.

- **Brain:** a state machine stepped on the enemy's tick, with Idle, Chase, Windup (telegraph showing), Attack and Recover. The target states (flinch, stagger, airborne, downed, broken, dead) interrupt it. Its inputs are its own and the players' positions and states, plus line of sight. Its outputs are a move target, a facing, and the attack to start.
- **Targeting and attack slots** (working assumption 8): nearest living player, re-checked every data number of ticks. Slots are released on any interrupt, on death and on a retarget. Waiting enemies take turns.
- **Uninterruptible tail:** the last data ticks of a windup (default 8) don't flinch.
- **Enemy attack data format:** windup with one or more telegraph zones (M4.2a), active ticks, recovery, damage, poise damage, reaction (hit-stop, knockback, the `KnocksDown` flag from M4.1c), guard break, range and cooldown. The facing and zones lock when the windup starts (working assumption 10).

Acceptance (unit tests):
- Chase until in range, then windup, attack and recover. A flinch before the tail cancels the windup, so its zone goes away and no hit comes. A hit in the tail deals damage but doesn't cancel it.
- Retargeting to the nearest living player. A player whose living flag is false is never targeted (the flag is an input; see "Rules for every M4 task").
- Attack slots: a third enemy on the same player waits until a slot frees. A slot is released on each of these: flinch, stagger, launch, knockdown, broken, death and retarget. Four enemies on one player over 10 s of simulated ticks each attack at least once.
- The facing and zone placement don't change after the windup starts, whatever the target does.
- Sanitizing of attack data.

## M4.3b: Melee grunt in the game

Depends on: M4.3a, M4.1b, M4.2b  
Gate: none (judged at the release playtest)

- **Enemy AI node:** drives M4.3a's brain on M4.1b's enemy. It moves with Godot navigation (`NavigationAgent3D` on a baked navmesh) toward the brain's move target and turns at a data speed. It shows the brain's zones through M4.2b's zone node.
- **Melee grunt** (`config/enemies/grunt.tres`): low HP, max poise 0, launchable. One red frontal rectangle swing. A placeholder body from primitives that reads as a grunt.
- **Scenario scene** `scenes/scenarios/EnemyArena.tscn`: a greybox floor with a pillar and a baked navmesh, used by every enemy scenario until rooms exist (and after, for single-enemy checks). It keeps enemy scenarios out of the test room.
- `spawn_enemy grunt` (needs a navmesh in the scene; elsewhere the grunt walks straight at its target).

Acceptance:
- Scenario: a grunt spawned 8 m away walks to the player, shows its red zone for its lead, and hits the player once if they stand still. A dodge through the active ticks avoids it, and a guard blocks it. A sidestep out of the zone after the windup started avoids the hit (the zone stays locked).
- Scenario: hitting the grunt early in its windup flinches it and cancels the swing. Launching and juggling it works as on the dummy.
- Scenario `grunt_lmb_mash`: mashing LMB on a grunt for 5 s, the grunt reaches its swing's active ticks at least once.
- Scenario: four grunts on one player never have more than two in windup or attack at once, and each attacks at least once within 10 s.
- Scenario `slots_free_on_interrupt`: of two grunts holding the slots, one is launched. A third grunt starts its windup within a data number of ticks.
- Scenario: a grunt walks around the pillar to reach the player.
- Screenshots, plus a playtest note.

## M4.3c: Ranged enemy

Depends on: M4.3b  
Gate: none (judged at the release playtest)

- **Ranged** (`config/enemies/ranged.tres`): keeps a data distance from its target and backs off when the player closes in. It fires a projectile after a telegraph: a red rectangle zone along the line of fire, as long as the projectile's range, for at least the minimum lead.
- **Projectile** (working assumption 12): a moving hitbox (speed, range and damage in data). Its aim locks when the zone appears, and its guard source is its own position. It ignores same-team hurtboxes and ends on its first target with any outcome other than a dodge's invulnerability, or on a wall, or at its range. The zone stays until the projectile passes its end or is gone. A perfect guard staggers the archer. It ends its activation in `_ExitTree`.
- Low HP, max poise 0, launchable. A placeholder body distinct from the grunt.
- `spawn_enemy ranged`.

Acceptance:
- Unit tests: the keep-distance behaviour (approach, hold, back off). It fires only with a free attack slot and a clear line.
- Scenario: the ranged enemy holds its distance, shows the line zone, then fires. The projectile does each of these:
  - hits a still player once;
  - is blocked by a guard facing it, also when the enemy is off to one side;
  - passes through a dodge's invulnerable window;
  - stops at a wall placed between them;
  - passes through another enemy.
- Scenario: a sidestep out of the line after the zone appears avoids the shot. A perfect guard staggers the archer. No projectile is fired without the zone showing for at least the minimum lead.

## M4.3d: Heavy enemy

Depends on: M4.3b  
Gate: none (judged at the release playtest)

- **Heavy** (`config/enemies/heavy.tres`): high HP, poise (working assumption 5), launchable only while its poise is Broken, and slow. Two attacks: a red cone swing, and an orange circle slam around itself that breaks guards and knocks the player down.
- A placeholder body clearly bigger than the grunt.
- `spawn_enemy heavy`.

Acceptance:
- Unit tests: attack choice by range, and the slam cooldown.
- Scenario: while it is Armored, basic hits neither flinch it, knock it back nor stop its windup. The hit that breaks its poise flinches it. A launcher before the break acts like a basic hit, and after it, launches.
- Scenario: the orange slam goes through a guard and knocks the player down. A dodge timed through it avoids it.
- Scenario: a perfect guard against its red swing staggers it.

## M4.4a: Room and wave rules (engine-free)

Depends on: none  
Gate: none

- **Room flow:** Open (exit closed) → Sealed (on the entry trigger, by a living player) → waves → Cleared (exit opens). See working assumption 13.
- **Waves as data:** each wave lists enemy kinds and spawn point ids. The next wave starts on the tick the last enemy of the current one dies (a data delay may follow). A room with no waves is a corridor and never seals.
- The room reports events: sealed, wave started (with its index), cleared.
- **Data format** for a room (engine-free `RoomData`; the Godot resource in `config/rooms/*.tres` or the dungeon data, and its loader, are M4.4b's), sanitized: unknown enemy kinds and missing spawn points are reported, and that spawn is skipped.

Acceptance (unit tests):
- It seals on the trigger, once, and only for a living player. Waves run in order, each starting only after every enemy of the previous one died. It is cleared after the last wave. A room with no waves never seals.
- An enemy that dies while spawning in still counts as dead. Two enemies dying on the same tick start the next wave once.
- Sanitizing: an unknown kind or a missing spawn point is reported and skipped, and a wave left empty doesn't stall the room.

## M4.4b: Rooms in the game

Depends on: M4.3b, M4.4a  
Gate: none

- **Room node:** an arena scene with walls, bounds, a ceiling, an entry and an exit gate, an entry trigger a few metres inside, spawn points, a baked navmesh and its wave data (working assumption 13). It drives M4.4a and spawns enemies, with spawn-in, at their points.
  - The gates are placeholder barriers on `world` that block players and enemies, are taller than any jump, and have a short close and open motion. A gate waits to close until no body overlaps it.
  - Spawn points are pushed clear of players.
  - An enemy that is stuck (no progress for a data time) or outside the bounds is put back at its spawn point.
- **Room data:** M4.4b owns the Godot room resource (`config/rooms/*.tres`), its loader into M4.4a's `RoomData`, and turning sanitize problems into warnings.
- A greybox test arena with two grunt waves, reachable for scenarios.
- The camera stays clear of the gates and walls (checked: the arm isn't pulled in to hide the player when standing at a gate).

Acceptance:
- Scenario: walking in seals the entry gate. Wave 1 spawns at its points, killing it spawns wave 2, and killing that opens the exit gate. While sealed, nobody gets out past a gate:
  - not by running, a dodge, a holstered sprint, or knockback into the gate;
  - not by a jump off an enemy's head;
  - and enemies can't get out either.
- Scenario `dodge_out_during_gate_close`: a player dodging back through the entry gate as the room seals ends either outside with the gate closed behind them (room not sealed, it seals when they re-enter) or inside with the room sealed, never inside the gate's body.
- Scenario: a room whose enemies are killed during spawn-in still advances. An enemy teleported outside the bounds is back at its spawn point within the data time. A spawn point with the player standing on it spawns its enemy clear of them.
- Scenario: a corridor room never seals.

## M4.4c: The dungeon run

Depends on: M4.4b, M4.3c, M4.3d  
Gate: none (judged at the release playtest)

- **Greybox dungeon** (working assumption 15): five rooms joined by corridors, in this order:
  1. combat (grunts);
  2. combat (grunts and ranged);
  3. the mid-boss room;
  4. combat (heavy and mixed);
  5. the final boss room.

  Until M4.5b and M4.5c land, the boss rooms hold a stand-in wave (a heavy). The dungeon uses the same kit look as the test room, and lighting reaches every room.
- **Entrance and exit:** an archway in the test room loads the dungeon. The run starts when the player passes the dungeon's start and ends when the final room is cleared. The player then returns to the test room (M4.6c adds the results screen in between).
- **Run hooks:** "run started", "run ended" and "entered boss room" events (with world ticks), which M4.6a, M4.6b and M4.6c use. On start: `ComboCounter.ResetRun()` (M3.7).
- Rooms only seal for a living player standing in them. M8 decides how party stragglers join.

Acceptance:
- Scenario `dungeon_walkthrough`: with god mode and a dev "kill all enemies" hook, the player walks from the archway through all five rooms in order, each sealing and opening. The run ends on the final room's clear, with "run started" and "run ended" fired once each.
- Scenario: every spawn point in every room is reachable on the room's navmesh from the room's entry trigger.
- Scenario: the combo counter's max is reset when a run starts.
- The PR states the room sizes, the layout and the node count.

## M4.5a: Boss framework (engine-free)

Depends on: M4.3a  
Gate: none

Built on M4.3a's brain and enemy attack data, so bosses and enemies share one attack system.

- **Patterns:** each phase has an ordered list of attacks, with waits between them. An attack is a telegraphed enemy attack, possibly with several zones at once or in sequence. The boss steps through its pattern instead of making the grunt brain's choice.
- **Phases** at HP thresholds (data). HP stops at each threshold until that phase starts. A phase change happens after the current attack ends and starts the new phase's pattern from its first attack (working assumption 14).
- **Super armor, hit-stop and the break gauge** (working assumption 14): no flinch or knockback from hits, and no hit-stop taken. Break damage is per attack (default: its damage). A perfect guard staggers the boss for the boss stagger length and lowers the gauge by a data chunk. At 0 the boss is Broken for data ticks: the pattern pauses, and it can be launched and downed. Super armor and the pattern come back once it is Standing. The gauge then refills, and the pattern resumes from its next attack.
- **Launch rule** "only while broken" (M4.1d).

Acceptance (unit tests):
- Pattern order and waits; multi-zone attacks. A phase change happens at the threshold after the current attack, never mid-attack. A hit that would cross two thresholds stops HP at the first, and the second phase plays before the third.
- Break gauge: hits lower it by their break value. A perfect guard staggers for the boss stagger length and lowers the gauge by the chunk. At 0 the boss is broken for exactly its ticks. Super armor and the pattern return only once it is Standing (not while it is airborne, downed or getting up). Then the gauge refills and the pattern resumes from the next attack.
- Bosses take no hit-stop: the pattern's tick matches the world tick through a string of hits. There is no flinch from hits while the boss isn't broken, and it is launchable only while broken.
- Sanitizing (thresholds out of order, empty patterns).

## M4.5d: Boss avoidability check (engine-free)

Depends on: M4.5a  
Gate: none

A check that a player who reacts in time can avoid every boss attack (designer review). It runs when boss data loads.

- Part of the boss data's sanitizing: a failing attack is reported, and the boss refuses to load that pattern. The reaction time is data (default 15 ticks).
- Every attack must be one of these:
  - **i-frameable:** its active ticks fit within the dodge's invulnerable window (12 ticks with `config/dodge.tres`);
  - **escapable:** from its worst standing point inside its zones, the player can leave every zone within lead − reaction ticks, at run speed or with one dodge.
- A multi-zone attack must leave a reachable spot that no zone covers.
- Leads keep the red (24) and orange (36) minimums.
- Two `KnocksDown` attacks can't land on one player within the knockdown-loop guard.

Acceptance (unit tests):
- An attack that is neither i-frameable nor escapable is rejected; one that is either passes. The worst standing point is found for each shape.
- A multi-zone attack with no uncovered reachable spot is rejected; one with a gap passes.
- An orange lead under 36 ticks is rejected, and so are two knockdowns inside the loop guard.
- M4.5b and M4.5c run this check on their shipped boss data in their own tests.

## M4.5b: Mid-boss

Depends on: M4.4c, M4.5d, M4.6a  
Gate: SR playtest (boss patterns)

- A mid-boss with two phases built on M4.5a (`config/enemies/midboss.tres`), using at least three zone shapes and both colours. It goes in the dungeon's mid-boss room, in place of the stand-in.
- **Boss bar** at the top of the HUD (placeholder): name, HP and break gauge, shown while a boss is alive.
- **HP refill on entering a boss room** (working assumption 1), on the "entered boss room" hook.
- The room clears when the mid-boss dies.

Acceptance:
- Scenario: the mid-boss runs its phase 1 pattern in order. It switches to phase 2 at its HP threshold, after the current attack. Every attack's zone shows for at least its minimum lead.
- Scenario, one per boss attack: a scripted bot that starts to dodge or step out 15 ticks after each zone appears takes 0 hits from that attack.
- Scenario: emptying the break gauge breaks it: it stops attacking, can be launched, and resumes only after it is standing again. Basic hits while it isn't broken don't flinch it. A perfect guard staggers it for the boss stagger length.
- Scenario: entering the boss room refills the player's HP. The boss bar shows its HP and gauge and hides when it dies, and the room opens.
- Screenshots of each phase, plus a playtest note on reading and dodging the patterns.

## M4.5c: Final boss

Depends on: M4.5b  
Gate: SR playtest (boss patterns)

- A final boss with three phases (`config/enemies/boss.tres`): bigger zones, a ring, multi-zone attacks, and at least one knockdown attack. It goes in the final room, in place of the stand-in. Its death clears the final room and so ends the run.

Acceptance:
- Scenario: phases change at their thresholds, and none is skipped by one big hit. Each zone of a multi-zone attack hits only inside its shape. The knockdown attack floors a player standing in it.
- Scenario, one per boss attack: the 15-tick reaction bot takes 0 hits from that attack.
- Scenario: killing the boss ends the run, with "run ended" fired once.
- Screenshots of each phase, plus a playtest note.

## M4.6a: Player HP, death and revives

Depends on: M4.1c, M4.4b, M4.6d  
Gate: none (judged at the release playtest)

- **Player HP** (working assumption 1) in data. Landed hits lower it by their damage; god mode and avoided hits take none. A HUD HP bar (placeholder).
- **Death** (working assumption 2): at 0 HP the player falls (placeholder pose), can't act and is out. Enemies stop targeting them, and attacks pass over them. Death ends the current combo (max kept) and clears the input buffer.
- **Revive:** the revive panel (cursor shown, placeholder text) revives the player in place, with full HP and the invulnerable window, and clears the input buffer again.
  - There is a per-run revive count (3, data), reset on run start: the M4.4c hook, or a scenario hook before M4.4c is in. Outside a run, revives are unlimited.
  - A death with no revive left shows no revive button.
- **Events, not counts:** the player raises "damage taken (amount)", "died", "revived" and "out" events. M4.6b's run stats own every run count (damage taken, revives used, who is out). M4.6c shows the "run failed" panel.
- **Living flag:** death and revive drive the per-player living flag that targeting, room sealing and the run outcome read (see "Rules for every M4 task").
- The revive panel is an owner in M4.6d's input gate.

Acceptance:
- Unit tests: HP never goes below 0, and death comes on the exact tick. A revive restores full HP and starts the invulnerable window. The revive count is per run, reset on run start and unlimited outside a run. A death after the third revive offers no revive.
- Scenario: a counted series of enemy hits, whose damage the scenario asserts sums to the player's max HP, takes the player to 0. The player falls on the last hit's tick, and enemies stop attacking them. Reviving restores full HP. The player is invulnerable for the window and can act again, and no press made while dead or on the panel reaches gameplay.
- Scenario: in a run, the fourth death raises "out" and offers no revive.
- Scenario: a dead player standing in a room's entry trigger doesn't seal it, and a grunt beside a dead player doesn't target them.
- Scenario: in the test room, dying and reviving five times always offers a revive.
- Scenario `dead_open_close_menu`: dead, open the Esc menu and close it. The revive panel still has the cursor, the mouse isn't recaptured, and no gameplay input passes until the player revives.

## M4.6d: Stacked input gate

Depends on: none  
Gate: none

Today the Esc menu and the dev console each switch the mouse capture and gameplay input themselves. M4 adds three more panels (revive, results, run failed; designer review), so the gate becomes one shared piece before they arrive.

- A stacked (or reference-counted) gate for the mouse and gameplay input: each open owner holds it, and it releases only when no owner is open.
- `IMouseCapture` gets a "UI wants the cursor" state that holds while any owner is open. Closing one owner never recaptures the mouse or passes gameplay input while another is still open.
- The Esc menu and the dev console move onto it, with their behaviour unchanged.
- A hook clears the gameplay input buffer (M4.6a calls it on death and revive).

Acceptance:
- Unit tests: owners open and close in any order; the gate releases only after the last one closes; the cursor state follows it.
- Scenario: open the dev console, then the Esc menu, then close the Esc menu. The cursor stays shown, the mouse isn't recaptured, and no gameplay input passes until the console closes too.
- The `system_menu*`, `dodge_system_menu`, `dev_console` and input scenarios keep their intent.

## M4.6b: Run stats and grades (engine-free)

Depends on: none  
Gate: none

- **Run stats** (the one owner of run counts), per player: clear time (world ticks from run start), max combo (from `ComboCounter.Max`), damage taken (as a fraction of max HP, from the "damage taken" events), revives used and whether the player is out (from the "revived" and "out" events).
- **Run outcome** (working assumptions 2 and 15): the run fails when every player in it is out. It is cleared when the final room is cleared, and clear wins a tie on the same world tick.
- **Grades** (working assumption 16): per-category thresholds in per-dungeon data, the overall grade, the EXP multiplier and chest count per overall grade, and the live grade ("if the run ended now").
- Data is sanitized: thresholds out of order are reported and fall back to defaults.

Acceptance (unit tests):
- Each category at each threshold edge. The overall grade's rounding, including a half rounding down. The EXP multiplier and chest count per grade.
- The live grade, using the clear time so far, gets worse as time passes, and matches the final grade when the run ends on that tick.
- Two players in one run get separate grades from their own stats. With one player out and one living, the run goes on; with both out, it fails. A clear and the last player going out on the same tick count as a clear.
- Sanitizing.

## M4.6c: Grade badge and results screen

Depends on: M4.4c, M4.6a, M4.6b  
Gate: none (judged at the release playtest)

- **HUD grade badge** during a run: the live overall grade, updating as the stats change (placeholder look).
- **Results screen** when the run ends: the grade per category with its value, the overall grade, the EXP multiplier and the chest count. These are shown only; EXP is M5.7 and chests are M6.6. A button sends the player back to the test room. Placeholder text goes in `PROVENANCE.md`.
- **Run failed panel** when the run fails: no grade, and a button sends the player back to the test room.
- Both panels are owners in M4.6d's input gate.

Acceptance:
- Scenario: in a scripted run, the badge changes when damage is taken and when time passes a clear-time threshold. When the run ends, the results screen shows the grades M4.6b computes for the run's stats, and the button sends the player back to the test room.
- Scenario: running out of revives shows the run failed panel and sends the player back to the test room. The next run starts with 3 revives and a reset combo.
- Scenario: opening and closing the Esc menu over the results screen leaves the cursor shown and gameplay input blocked.
- Screenshots of the badge and the results screen.
