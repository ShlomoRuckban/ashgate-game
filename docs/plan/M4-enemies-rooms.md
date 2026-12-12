# M4: Enemies and rooms

Goal: the Warrior clears a short greybox dungeon: rooms whose gates seal until their waves of enemies are dead, three enemy archetypes that warn before they hit with red and orange floor zones, a mid-boss and a final boss with phases and a break gauge, and a results screen with a grade per category. The player has HP, can die and has 3 revives per run. See design.md, sections Combat (telegraphs, guard, resources), Dungeons and Gear and loot (what the grade sets).

Refined in task M4.0 against what M3 built (`docs/progress.md`, M3 entries, their "For M4" notes and the M4 questions on #52). Tasks too big for one chat are split: the outline's M4.1 into M4.1a/b/c (M4.1c is new: how the player reacts to enemy hits), M4.2 into M4.2a/b, M4.3 into M4.3a/b/c, M4.4 into M4.4a/b/c, M4.5 into M4.5a/b/c, M4.6 into M4.6a/b/c (M4.6a adds player HP and death, which M3 left out and revives need).

## How gates work in M4 (SR decision, 2026-12-12)

The M3 rule carries over. The `Gate: SR playtest` lines still mark the tasks whose feel or looks SR has to judge: M4.2b (telegraph zones), M4.5b and M4.5c (boss patterns). During M4 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions don't block either: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and the question goes to the pinned Decisions for SR issue (#52) for SR to answer at the end.

## Working assumptions (SR has not answered yet)

design.md is silent on these. Every task follows them until SR says otherwise; they go to the Decisions for SR issue (#52), phrased so "yes" accepts them. Where an M3 question on #52 is still open, the assumption below takes its recommended answer and names it.

1. **Player HP.** The player has HP (data). There is no regeneration and no healing in M4 (consumables and quick slots aren't scheduled yet): HP carries from room to room, and only a revive refills it. Damage taken shows on a HUD bar, not as numbers over the player.
2. **Death and revives.** At 0 HP the player falls and can't act; enemies stop targeting them. A revive panel (cursor shown, a placeholder button) revives the player where they fell, with full HP and a short invulnerable window (data). In a run each revive uses one of 3 (design.md); the death after the third revive fails the run: a "run failed" panel, no grade, back to the test room. Outside a run (the test room) revives are free and unlimited. Party members reviving each other is M8.
3. **Enemy hits on the player** (answers "decide in M4" on #52): a landed enemy hit gives the player hit-stop and knockback from the attack's data and a short flinch that cancels what the player was doing (attack, holstered sprint). Attacks flagged as knockdowns (the heavy's slam, boss attacks) floor the player instead, with a get-up invulnerable window like the dummy's. A blocked or perfect-guarded hit causes no flinch.
4. **Freeze budget** (#52, M3.3a question, "yes"): a character takes at most a data number of hit-stop ticks from hits it receives within a data window (default 20 in any 60 world ticks), so a pack can't keep the player frozen, nor a party an enemy. Freezes from hits a character deals don't count against it.
5. **Poise.** Every enemy has poise (data). With 0 poise (grunt, ranged) every landed hit flinches it. With poise > 0 (heavy) hits lower poise and flinch it only when poise breaks; poise refills after a data number of its own ticks without a hit. A perfect guard staggers any non-boss enemy whatever its poise.
6. **Launch resistance** (#52, M3.4a question): grunts and ranged enemies can be launched. A heavy can be launched only while its poise is broken; bosses only while broken (working assumption 13). A launcher on a target that resists acts like a basic hit.
7. **Dead and spawning enemies** (M3.7 note): attacks pass over an enemy that is spawning in or dead (dropped like a downed target, no event), so they don't pad the max combo. Spawn-in lasts a data number of ticks (default 45), during which the enemy shows a placeholder spawn effect and doesn't move or attack. A dead enemy falls, fades and is removed after a data time.
8. **Enemy awareness and targeting.** Enemies exist only in a room's waves and know where every player in the room is (no aggro radius or stealth in M4). Each enemy targets the nearest living player and re-checks every data number of ticks. At most a data number of enemies (default 2) may be winding up or swinging an attack on the same player at once (attack slots); the rest keep their distance. Enemies path with Godot navigation (a baked navmesh per room); the decisions (what to do, whom to chase, when to attack) are engine-free so M8's dungeon server runs the same brain.
9. **Collisions** (#52, M3.1c question, "revisit in M4": unchanged): enemy bodies collide with each other and two-way with the player. A dodge still stops at an enemy body. If packs trap the player in playtest, a later task lets dodges pass through enemies.
10. **Telegraph zones** (extends M3 working assumption 10): shapes are circle, ring, rectangle and cone (sector). The area that hits is exactly the drawn zone. A zone shows at least the 0.4 s floor (`SparringTuning.MinLeadTicksFloor`, 24 ticks) before it hits; orange leads are longer than red by default. A zone fills toward its edge as the hit nears, so its timing is readable. Unlit and glowing; red solid with a thin edge, orange striped with a thick edge.
11. **Guard source** (ADR 0004's M4 note): the guard's frontal arc measures from each attack's source: the attacker for melee swings and zones drawn from the attacker, the zone's centre for zones placed away from the attacker, the projectile for projectiles. When the source position is missing, the hit counts as from the front (blocked), replacing today's "the hit lands".
12. **Rooms** (#52, M3.3a ledge and M3.8 jump questions): M4 rooms are flat arenas with no pits or gaps, so knockback at ledges and the 6.8 m holstered jump wait for the first room with a gap. A room seals when the player crosses its entry trigger (both gates close); each wave spawns when every enemy of the wave before is dead; clearing the last wave opens the exit gate. No wave banners (the backlog's survival mode).
13. **Bosses and the break gauge.** Bosses (mid-boss and final boss) have super armor: hits never flinch or knock them back. Each landed hit lowers their break gauge by its attack's break value (data, default its damage); a perfect guard lowers it by a data chunk instead of staggering. At 0 the boss is **broken** for a data time: it stops its pattern, staggers, can be launched, juggled and downed; then the gauge refills to full and the pattern resumes. Phases change at HP thresholds (data), after the current attack ends. A boss bar (HP and break gauge) shows at the top of the HUD while a boss is alive.
14. **The dungeon.** One greybox dungeon of 5 rooms: combat, combat, mid-boss, combat, final boss (design.md: 3 to 5 rooms, mid-boss, then a final boss). It is entered through an archway in the test room, which stands in for the town until M8. The run starts when the player passes the archway and ends when the final room is cleared; the results or "run failed" panel then returns the player to the test room.
15. **Grades.** Per dungeon data holds the thresholds for S, A, B, C and D in each category. Clear time is counted in world ticks from the run's start. Damage taken is measured as a fraction of the player's max HP (1.0 = one full bar), so later gear doesn't change the scale. The overall grade is the mean of the four category scores (S = 4 to D = 0) rounded to the nearest, a half rounding down. The overall grade picks an EXP multiplier and a chest count from data (default S 1.5x / 4, A 1.25x / 3, B 1.0x / 2, C 0.9x / 1, D 0.75x / 1). M4 only shows them: EXP arrives in M5.7 and chests in M6.6. The live HUD badge computes the same grade with the clear time so far.

## Rules for every M4 task

- **M3 rules still hold:** the clocks (each character's gameplay tick, the world tick for the resolver), scenarios keyed off observed state, the authority boundary (ADR 0004: hitboxes claim, the resolver decides), tunables in data with sanitizing.
- **Engine-free first.** Enemy rules, AI decisions, telegraph shapes and timing, room and wave flow, boss patterns and grades live in `Ashgate.Combat` with unit tests. Godot code is bodies, navigation, visuals and glue. The dungeon server (M8) will run the engine-free parts.
- **Co-op ready.** Code that picks or counts players takes a list of players, not "the player": targeting, revives and grades are per player.
- **Placeholders only.** Enemies, gates, zones and UI are built from Godot primitives and the greybox kit; each new mesh, shader or UI piece gets a `PROVENANCE.md` row. Enemy names, UI labels and boss names are placeholder text, also recorded there.
- **Test room stays.** The training dummy, the sparring post and the practice strip keep working, and their scenarios keep their intent.

## Not in M4

Skills, MP and Wrath (M5), XP and levels (M5.7; the results screen shows the EXP multiplier only), loot and reward chests (M6; the results screen shows the chest count only), consumables and quick slots, difficulty tiers, parties and other players (M8), the town, wave banners, rooms with pits or gaps, animation assets.

## Dependency graph

```
Start together:   M4.1a   M4.2a   M4.4a   M4.6b

M4.1a          ──► M4.1b, M4.1c
M4.2a          ──► M4.2b
M4.1b + M4.2b  ──► M4.3a
M4.3a          ──► M4.3b, M4.3c, M4.5a
M4.1c + M4.3a  ──► M4.6a
M4.3a + M4.4a  ──► M4.4b
M4.4b          ──► M4.4c
M4.5a + M4.4c  ──► M4.5b
M4.5b          ──► M4.5c
M4.4c + M4.6a + M4.6b ──► M4.6c
```

M4.1a, M4.2a, M4.4a and M4.6b start together (all engine-free). Once M4.1a is in, M4.1b and M4.1c run in parallel; M4.2b runs once M4.2a is in. M4.3a needs the enemy node and the zones. After M4.3a, M4.3b, M4.3c, M4.4b, M4.5a and M4.6a (once M4.1c is in) run in parallel; M4.6a needs enemies that stop attacking a dead player. The bosses need the dungeon (M4.4c) for their rooms; the results screen needs the dungeon, player death and the grade rules.

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines):
- M4.1b and M4.1c: `HitPipeline` and the resolver's target state (dead and spawning targets vs the freeze budget on the player).
- M4.1b and M4.2b: `scenes/TestRoom.tscn` (dev spawn spot vs the sparring post's new zones).
- M4.3b, M4.3c and M4.4b: `config/enemies/`, the enemy brain's archetype hooks and the dev `spawn_enemy` kinds.
- M4.3b, M4.3c, M4.5a: the engine-free enemy brain (new behaviours vs the boss pattern runner).
- M4.6a and M4.3b/M4.3c/M4.4b: `PlayerController`, `CharacterMotor` (death state) and the HUD.
- M4.5b, M4.5c and M4.6c: the dungeon scene and the HUD (boss bar vs grade badge).

## M4.1a: Enemy rules (engine-free)

Depends on: none  
Gate: none

The rules every enemy shares, in `Ashgate.Combat`, extending M3's target-state machine and `TargetHealth`.

- **Health with death:** a health mode that dies at 0 instead of refilling (the training dummy keeps refilling). Death is a target state; the target reports the tick it died.
- **Spawning and Dead states** in the target-state machine (working assumption 7): Spawning lasts a data number of the target's ticks and then becomes Standing; Dead is final. The resolver drops claims on a spawning or dead target as passed over, like a downed one (ADR 0004 updated).
- **Poise** (working assumption 5): poise points, poise damage per attack (data, default its damage), break and refill after a data number of ticks without a hit; a hit flinches only when poise breaks or poise is 0. A perfect guard staggers whatever the poise.
- **Launch resistance** (working assumption 6): a per-target rule "launchable always / only while poise is broken / only while broken (bosses, M4.5a)"; a launcher on a resisting target acts like a basic hit, and basic hits don't pop it in the air.
- **Freeze budget** (working assumption 4) on M3's `HitStop`: hit-stop from received hits is capped per window (data); freezes from dealt hits are not counted. Applies to players and targets.
- **Enemy tuning** record (HP, poise, launch rule, spawn-in ticks, despawn ticks, and the M3 target numbers), sanitized like `TargetTuning`.

Acceptance (unit tests):
- Health: damage to 0 dies once, on that tick; damage after death does nothing; the refilling mode still refills.
- States: Spawning lasts its ticks then becomes Standing; Dead never changes; the resolver passes over spawning and dead targets without using them up, and a hit on the tick a target becomes Standing lands.
- Poise: with 0 poise every hit flinches; with poise a hit below the break doesn't flinch and the breaking hit does; refill on the exact tick; a perfect guard staggers a target with full poise.
- Launch resistance: each rule with a launcher and with an airborne pop.
- Freeze budget: hits whose hit-stops add up past the budget inside the window freeze for exactly the budget; outside the window the budget is full again; dealt freezes don't use it.
- Sanitizing.

## M4.1b: Enemy base in the game

Depends on: M4.1a  
Gate: none

The Godot node every enemy builds on.

- **`Enemy` body:** a `CharacterBody3D` on the `enemies` layer with a hurtbox, the target-state machine and health from M4.1a, its own tick (hit-stop pauses it), gravity, knockback and launch as the training dummy has them. Shared code with `TrainingDummy` may move into a common base; the dummy keeps its behaviour (refills, never dies).
- **Spawn-in:** a placeholder effect (for example rising out of a glowing floor ring) for the spawn-in ticks.
- **Death:** at 0 HP the enemy drops (or falls, if airborne), fades and is removed after the despawn time; a `Died` event (with the enemy and the world tick) fires once, on the tick it died.
- **HP bar** over each enemy (placeholder), hidden at full HP until it is first hit.
- **Lying hurtbox** (#52, M3.4a/M3.6 question, "yes"): while downed, the hurtbox lies along the drawn body, for enemies and the training dummy.
- **Enemy-enemy collision** (working assumption 9): enemy bodies collide with each other.
- Dev console `spawn_enemy [kind] [x y z]` (debug builds): spawns a basic test enemy for now; M4.3a/b/c add their kinds.

Acceptance:
- Scenario: a spawned enemy is hit by nothing during spawn-in (a scripted hitbox activation gives no event), then takes hits; the spawn effect shows for the spawn-in ticks.
- Scenario: hits take its HP to 0; it dies on that tick (one `Died` event), attacks pass over its body, the combo counter doesn't rise on it, and it is removed after the despawn time. A launched enemy killed in the air falls to the floor before it fades.
- Scenario: the downed dummy's hurtbox lies flat (a down attack reaches its head end, a hitbox above the lying body misses).
- Scenario: two enemies pushed into each other don't overlap (centres never closer than two body radii minus a tolerance).
- Every training dummy scenario passes with its intent kept.

## M4.1c: Player reactions to enemy hits

Depends on: M4.1a  
Gate: none (judged at the release playtest with the enemies)

The M3.3a "for M4" note: enemy attacks freeze and push the player.

- **Hit-stop and knockback** for the player from enemy attack data (the sparring post and practice hazard get data too), under the freeze budget (M4.1a).
- **Flinch** (working assumption 3): a landed enemy hit cancels the player's attack, guard stance or holstered sprint into a short flinch (data ticks) with no input but buffered presses; a dodge buffered during the flinch fires when it ends. Blocked and perfect-guarded hits don't flinch.
- **Knockdown:** attacks flagged `KnocksDown` floor the player for data ticks, then a get-up with an invulnerable window (data). No input while down.
- Engine-free in `CharacterMotor`, with the numbers in data.

Acceptance:
- Unit tests: flinch length and what it cancels; a dodge buffered during the flinch fires on its first free tick; knockdown and get-up invulnerability lengths; a block causes neither.
- Scenario: a red sparring swing landing on the player mid-attack cancels the attack, freezes the player for the swing's hit-stop and pushes them back by its knockback (within a tolerance); a blocked swing does neither.
- Scenario: a scripted `KnocksDown` hit floors the player; a second hit during the get-up invulnerable window gives an avoided outcome.
- Scenario: a pack stand-in (three scripted hitboxes hitting every 4 ticks with 10 hit-stop each) never freezes the player more than the budget in any window.
- The `dodge_*`, `guard_*` and `holster_*` scenarios keep their intent.

## M4.2a: Telegraph zones (engine-free)

Depends on: none  
Gate: none

The shapes and timing of red and orange floor zones, as data.

- **Shapes** (working assumption 10): circle (radius), ring (inner and outer radius), rectangle (width, length, from its origin forward), cone (radius, angle). Each is placed by an offset and a yaw relative to its anchor (the attacker or a world point).
- **Containment:** whether a target (its ground position and body radius) is inside, used by the authority to decide who a zone hits, so what is drawn is what hits.
- **Timing:** a zone's lead (warning) ticks, active ticks and colour; the lead is raised to the minimum floor (24 ticks) with a warning, like `SparringTuning`; orange zones are guard-breaking.
- **Guard source** (working assumption 11): attack specs gain a guard source (attacker, zone centre, projectile); the resolver measures the guard arc from it, and a missing source position counts as from the front (ADR 0004 updated).

Acceptance (unit tests):
- Containment for each shape at its edges (a body just inside and just outside, with the body radius), rotated and offset.
- Lead clamp, orange guard-break flag, sanitizing (negative sizes, cone angle outside 0-360).
- Guard source: a guard facing a zone's centre blocks it even with the attacker behind the player; a guard facing the attacker doesn't block a zone centred behind the player; a missing source position blocks.

## M4.2b: Telegraph zones in the game

Depends on: M4.2a  
Gate: SR playtest (telegraph readability)

- **Zone node:** draws a zone of any M4.2a shape on the floor (unlit, glowing, red solid with a thin edge or orange striped with a thick edge), fills toward its edge as the hit nears, and on its active ticks submits claims for every hurtbox the shape contains through the hit pipeline.
- **The sparring post** uses zone nodes instead of its own marker quads, so there is one telegraph system; its scenarios keep their intent.
- A test-room practice spot fires each shape in turn in both colours (a dev or scenario hook), for the playtest.

Acceptance:
- Scenario: for each shape, a player standing just inside the edge is hit once and one standing just outside isn't; the zone is visible for at least the minimum lead before its first active tick.
- Scenario: guarding toward a red zone's centre blocks it; an orange zone breaks the guard.
- Scenario: the fill reaches the edge on the first active tick.
- The `sparring_*` and `guard_*` scenarios pass with the post's new zones.
- Screenshots of every shape in red and orange, and mid-fill; a playtest note on readability.

## M4.3a: Enemy AI and the melee grunt

Depends on: M4.1b, M4.2b  
Gate: none (judged at the release playtest)

- **Enemy brain (engine-free):** a state machine stepped on the enemy's tick: Idle, Chase, Windup (telegraph showing), Attack, Recover, plus the target states (flinch, stagger, airborne, downed, dead) that interrupt it. Inputs: its own and the players' positions and states; outputs: a move target and the attack to start. Targeting and attack slots per working assumption 8.
- **Enemy attacks as data:** windup with a telegraph zone (M4.2a), active ticks, recovery, damage, reaction (hit-stop, knockback, knockdown flag), guard break, attack range and cooldown.
- **Movement:** Godot navigation (navmesh) toward the brain's move target, turning at a data speed.
- **Melee grunt** (`config/enemies/grunt.tres`): low HP, 0 poise, launchable; one red frontal rectangle swing. A placeholder body from primitives that reads as a grunt.
- `spawn_enemy grunt`.

Acceptance:
- Unit tests for the brain: chase until in range, windup then attack then recover, a flinch cancels the windup (the zone goes away and no hit comes), retargeting to the nearest living player, a dead player is never targeted, attack slots (a third grunt on the same player waits until a slot frees).
- Scenario: a grunt spawned 8 m away walks to the player, shows its red zone for its lead, and hits the player once if they stand still; a dodge through the active ticks avoids it; a guard blocks it.
- Scenario: hitting the grunt during its windup flinches it and cancels the swing; launching it and juggling it works as on the dummy.
- Scenario: four grunts on one player: never more than two in windup or attack at once.
- Scenario: a grunt walks around a pillar to reach the player.
- Screenshots; a playtest note.

## M4.3b: Ranged enemy

Depends on: M4.3a  
Gate: none (judged at the release playtest)

- **Ranged** (`config/enemies/ranged.tres`): keeps a data distance from its target (backs off when the player closes in), fires a projectile after a telegraph: a red rectangle zone along the line of fire for its lead.
- **Projectile:** a moving hitbox (speed, range, damage in data) whose guard source is its own position (working assumption 11); it ends on the first hurtbox it hits or on a wall.
- Low HP, 0 poise, launchable. A placeholder body distinct from the grunt.
- `spawn_enemy ranged`.

Acceptance:
- Unit tests: keep-distance behaviour (approach, hold, back off), fire only with a free attack slot and a clear line (the brain gets line of sight as input).
- Scenario: the ranged enemy holds its distance, shows the line zone, then fires; the projectile hits a still player once, is blocked by a guard facing it (also when the enemy is off to one side), passes through a dodge's invulnerable window, and stops at a wall placed between them.
- Scenario: no projectile is fired without the zone showing for at least the minimum lead.

## M4.3c: Heavy enemy

Depends on: M4.3a  
Gate: none (judged at the release playtest)

- **Heavy** (`config/enemies/heavy.tres`): high HP, poise (working assumption 5), launchable only while its poise is broken, slow. Two attacks: a red cone swing, and an orange circle slam around itself that breaks guards and knocks the player down.
- A placeholder body clearly bigger than the grunt.
- `spawn_enemy heavy`.

Acceptance:
- Unit tests: attack choice by range, slam cooldown.
- Scenario: basic hits below its poise don't flinch it or stop its windup; the hit that breaks poise flinches it; a launcher before the break acts like a basic hit, after it launches.
- Scenario: the orange slam goes through a guard and knocks the player down; a dodge timed through it avoids it.
- Scenario: a perfect guard against its red swing staggers it.

## M4.4a: Room and wave rules (engine-free)

Depends on: none  
Gate: none

- **Room flow:** Open → Sealed (on the entry trigger) → waves → Cleared (exit opens). Working assumption 12.
- **Waves as data:** each wave lists enemy kinds and spawn point ids; the next wave starts on the tick the last enemy of the current one dies (a data delay may follow). A room with no waves is a corridor and never seals.
- The room reports events: sealed, wave started (index), cleared.
- Data format for a room (`config/rooms/*.tres` or part of the dungeon data), sanitized: unknown enemy kinds and missing spawn points are reported, and that spawn is skipped.

Acceptance (unit tests):
- Sealing on the trigger, once; waves in order, each starting only after every enemy of the previous one died; cleared after the last wave; a room with no waves never seals.
- An enemy that dies while spawning in still counts as dead; two enemies dying on the same tick start the next wave once.
- Sanitizing: an unknown kind or missing spawn point is reported and skipped, and a wave left empty doesn't stall the room.

## M4.4b: Rooms in the game

Depends on: M4.3a, M4.4a  
Gate: none

- **Room node:** an arena scene with an entry and an exit gate (placeholder barriers on `world`, blocking players and enemies, with a short close and open motion), an entry trigger, spawn points, a baked navmesh, and its wave data. It drives M4.4a and spawns enemies (with spawn-in) at their points.
- A greybox test arena with two grunt waves, reachable from the test room for scenarios.
- The camera stays clear of the gates (they are `world` but don't pull the camera in a way that hides the player; checked).

Acceptance:
- Scenario: walking in seals both gates; wave 1 spawns at its points; killing it spawns wave 2; killing that opens the exit gate; the player can't leave while sealed (a run at the entry gate is blocked) and enemies can't either.
- Scenario: a room whose enemies are killed during spawn-in still advances.
- Scenario: a corridor room never seals.

## M4.4c: The dungeon run

Depends on: M4.4b  
Gate: none (judged at the release playtest)

- **Greybox dungeon** (working assumption 14): five rooms joined by corridors: combat (grunts), combat (grunts and ranged), mid-boss room, combat (heavy and mixed), final boss room. Until M4.5b and M4.5c land, the boss rooms hold a stand-in wave (a heavy). Same kit look as the test room; lighting reaches every room.
- **Entrance and exit:** an archway in the test room loads the dungeon; the run starts when the player passes the dungeon's start and ends when the final room is cleared, then the player returns to the test room (M4.6c adds the results screen in between).
- **Run hooks:** run started and run ended events (with world ticks) that M4.6a and M4.6c use; `ComboCounter.ResetRun()` on start (M3.7).
- Rooms only seal for a living player standing in them; M8 decides how party stragglers join.

Acceptance:
- Scenario `dungeon_walkthrough`: with god mode and a dev "kill all enemies" hook, the player walks from the archway through all five rooms in order, each sealing and opening, and the run ends on the final room's clear with run started and ended fired once each.
- Scenario: the combo counter's max is reset when a run starts.
- The PR states the room sizes, the layout and the node count.

## M4.5a: Boss framework (engine-free)

Depends on: M4.3a  
Gate: none

Built on M4.3a's brain and enemy attack data, so bosses and enemies share one attack system.

- **Patterns:** per phase, an ordered list of attacks (each a telegraphed enemy attack, possibly several zones at once or in sequence) with waits between them; the boss steps through its pattern instead of the grunt brain's choice.
- **Phases** at HP thresholds (data); a phase change happens after the current attack ends and starts the new phase's pattern from its first attack.
- **Super armor and break gauge** (working assumption 13): no flinch or knockback from hits; break damage per attack (default its damage); a perfect guard lowers the gauge by a data chunk; at 0, Broken for data ticks (pattern paused, launchable, can be downed), then the gauge refills and the pattern resumes from its next attack.
- **Launch rule** "only while broken" (M4.1a).

Acceptance (unit tests):
- Pattern order and waits; multi-zone attacks; phase change at the threshold after the current attack, never mid-attack; skipping a phase when one hit crosses two thresholds.
- Break gauge: hits lower it by their break value, a perfect guard by the chunk, broken at 0 for exactly its ticks, refill, resume from the next attack; no flinch from hits while not broken; launchable only while broken.
- Sanitizing (thresholds out of order, empty patterns).

## M4.5b: Mid-boss

Depends on: M4.4c, M4.5a  
Gate: SR playtest (boss patterns)

- A mid-boss with two phases built on M4.5a (`config/enemies/midboss.tres`), using at least three zone shapes and both colours, in the dungeon's mid-boss room in place of the stand-in.
- **Boss bar** at the top of the HUD (placeholder): name, HP and break gauge, shown while a boss is alive.
- The room clears when the mid-boss dies.

Acceptance:
- Scenario: the mid-boss runs its phase 1 pattern in order, switches to phase 2 at its HP threshold after the current attack, and every attack's zone shows for at least the minimum lead.
- Scenario: emptying the break gauge breaks it: it stops attacking, can be launched, and resumes after the broken time; basic hits while not broken don't flinch it.
- Scenario: the boss bar shows its HP and gauge and hides when it dies; the room opens.
- Screenshots of each phase; a playtest note on reading and dodging the patterns.

## M4.5c: Final boss

Depends on: M4.5b  
Gate: SR playtest (boss patterns)

- A final boss with three phases (`config/enemies/boss.tres`): bigger zones, a ring and multi-zone attacks, at least one knockdown attack, in the final room in place of the stand-in. Its death clears the final room and so ends the run.

Acceptance:
- Scenario: phases change at their thresholds; a multi-zone attack's zones each hit only inside their shape; the knockdown attack floors a player standing in it.
- Scenario: killing the boss ends the run (run ended fires once).
- Screenshots of each phase; a playtest note.

## M4.6a: Player HP, death and revives

Depends on: M4.1c, M4.3a  
Gate: none (judged at the release playtest)

- **Player HP** (working assumption 1) in data, lowered by landed hits' damage (god mode and avoided hits take none); a HUD HP bar (placeholder).
- **Death** (working assumption 2): at 0 HP the player falls (placeholder pose), can't act, and counts as not living for enemy targeting; hits on a dead player are passed over.
- **Revive:** the revive panel (cursor shown, placeholder text) revives in place with full HP and the invulnerable window. A per-run revive count (3, data) resets on run start (M4.4c hook, or a scenario hook before M4.4c is in); outside a run revives are unlimited. The death after the last revive raises an "out of revives" event and shows no revive button (M4.6c shows the "run failed" panel).
- The run counts damage taken and revives used for the grade (M4.6b).

Acceptance:
- Unit tests: HP never below 0; death on the exact tick; revive restores full HP and starts the invulnerable window; revive count per run, reset on run start, unlimited outside a run; out of revives after the third.
- Scenario: enemy hits take the player to 0 HP; the player falls and enemies stop attacking them; reviving restores full HP, the player is invulnerable for the window and can act again.
- Scenario: in a run, the fourth death raises "out of revives" and offers no revive.
- Scenario: in the test room, dying and reviving five times always offers a revive.

## M4.6b: Run stats and grades (engine-free)

Depends on: none  
Gate: none

- **Run stats:** clear time (world ticks from run start), max combo (from `ComboCounter.Max`), damage taken (as a fraction of max HP) and revives used, per player.
- **Grades** (working assumption 15): per-category thresholds in per-dungeon data, the overall grade, the EXP multiplier and chest count per overall grade, and the live grade ("if the run ended now").
- Data sanitized: thresholds out of order are reported and fall back to defaults.

Acceptance (unit tests):
- Each category at each threshold edge; overall grade rounding (including a half rounding down); EXP multiplier and chest count per grade.
- The live grade with the clear time so far gets worse as time passes and matches the final grade when the run ends on that tick.
- Two players in one run get separate grades from their own stats.
- Sanitizing.

## M4.6c: Grade badge and results screen

Depends on: M4.4c, M4.6a, M4.6b  
Gate: none (judged at the release playtest)

- **HUD grade badge** during a run: the live overall grade, updating as the stats change (placeholder look).
- **Results screen** when the run ends: the grade per category with its value, the overall grade, the EXP multiplier and the chest count (shown only; EXP is M5.7, chests M6.6). A button returns the player to the test room. Placeholder text in `PROVENANCE.md`.
- **Run failed panel** on "out of revives": no grade, a button returns the player to the test room.

Acceptance:
- Scenario: in a scripted run, the badge changes when damage is taken and when time passes a clear-time threshold; on the run's end the results screen shows the grades M4.6b computes for the run's stats; the button returns the player to the test room.
- Scenario: running out of revives shows the run failed panel and returns the player to the test room; the next run starts with 3 revives and a reset combo.
- Screenshots of the badge and the results screen.
