# M3: Combat core

Goal: the Warrior fights a training dummy and it feels good. Click chains, hit feel, launches and juggles, guard, down attack, a combo counter and holstering. See design.md, sections Combat, Skills (the basic set only) and Controls.

Refined in task M3.0 against what M2 built (`docs/progress.md`, M2 entries). The outline's M3.2 and M3.4 were each too big for one chat and are split into `a` and `b` tasks.

## How gates work in M3 (SR decision, 2026-12-12)

The `Gate: SR playtest` lines still mark the tasks whose feel SR has to judge. During M3 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions don't block either: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and the question goes to the pinned Decisions for SR issue (#52) for SR to answer at the end.

## Working assumptions (SR has not answered yet)

These are the options recommended on #52 and in M3.0. Every task follows them until SR says otherwise.

1. **Press first, long press cancels (start-then-cancel).** The dodge and the first attack of a chain start on the press, with no added input delay. Specials on a long press (the side swing `A/D + long LMB`, the shield charge on a long W+Shift) cancel out of the started dodge or attack once the long-press threshold passes. Both specials are skills (M5), so M3 builds no long press; M3 only must not delay the press.
2. **Only skills launch.** Launching attacks are skills with cooldowns (in M3 one stand-in: `S+LMB`). Basic attack chains keep an airborne enemy up but never launch from the ground. With no juggle limit, the launch cooldown is the balance knob.
3. **The click that recaptures the mouse doesn't attack**, and neither does a click while Ctrl is held (cursor shown).
4. **Holster key** (M3.8): a new rebindable action `holster`, default `H`, in `config/input_bindings.json`. The design's control table has no holster key; the row goes into design.md once SR accepts it on #52.
5. **Warning colours** (designer plan on #52): red and orange attack markers are unlit and glowing, and differ by pattern or edge as well as colour. M3.5's sparring attacker is the first user.

## Not in M3

Player HP and death (the player only counts damage taken, as in M2.3), MP, cooldown UI, the skillbar and the skill system (M5), real enemies, AI and telegraph floor zones (M4), animation assets. Attack motion is procedural placeholder motion on Godot primitives.

## Dependency graph

```
M3.1 ──┬──────────────► M3.7
       │
M3.2a ─┼──► M3.2b ──┬──► M3.3
       │            ├──► M3.4a ──┬──► M3.4b
       │            │            └──► M3.6
       │            └──► M3.5
       └──► M3.8 (needs only M3.2a)
```

M3.1, M3.2a run first in parallel. M3.7 and M3.8 start as soon as their one dependency is in. After M3.2b, M3.3, M3.4a and M3.5 run in parallel. M3.3 (knockback) and M3.4a (launch) both add hit reactions to the dummy's motion; whichever merges second merges `origin/dev` and combines them.

## M3.1: Hit detection and the server-authority boundary

Depends on: none  
Gate: none

Replaces the M2.3 stand-ins (`TestHitbox`, the minimum `HitRules` / `HitActivation`) with the real hit pipeline every later task uses.

- **Authority boundary, engine-free in `Ashgate.Combat/Damage/`:** the client's hitboxes only *detect* overlaps and turn them into hit claims (attacker, target, attack activation, tick, the target's state that tick). An engine-free resolver decides each claim and returns hit events (attacker, target, attack id, damage, outcome, tick). Presentation (counts, later HP, sparks, numbers) reacts only to resolved hit events, never to overlaps. In solo the resolver runs locally; in M8 the dungeon server runs the same code. Record the boundary in an ADR (`docs/adr/0004-...`).
- Rules carried over: invulnerable beats god mode beats hit; one hit per target per activation; an avoided hit doesn't use up the target, so it can still be hit later in the same activation. God mode is decided by the resolver like any other rule.
- **Godot side (`scripts/Hits/`):** a `Hitbox` (box shape and offset from data, active for a given number of ticks, queries hurtboxes each tick after bodies have moved) and a `Hurtbox` whose owner implements `IHittable` (or its successor). A new physics layer for hurtboxes; hitboxes query only that layer.
- **Training dummy:** gets a collision body on a new `enemies` layer and a hurtbox. The player collides with `enemies`; the camera's mask stays `world` only, so the dummy never pulls the camera in. The dummy counts hits (no HP yet, M3.7).
- **Player:** gets a hurtbox and takes hits through the new pipeline (still only counting, no HP).
- **Practice hazard:** the test room's `DodgeHazard` keeps working (SR accepted that it ships until real rooms exist), rebuilt on the real `Hitbox`; `TestHitbox` is deleted. All `dodge_*` scenarios still pass.
- Dev `hitboxes` overlay (M2.4): active hitboxes look different from inactive ones, and a resized shape redraws (handoff from M2.4).

Acceptance:
- Unit tests for the resolver: outcomes, one hit per activation, an avoided hit followed by a hit in the same activation, event fields, a fixed order when several claims land on one tick.
- Scenario: a scripted hitbox activation on the dummy produces exactly one hit event with the right attacker, damage and tick; a second activation produces a second one.
- Scenario: the player walks into the dummy and is blocked; the camera doesn't move in when the dummy is between it and the player.
- The `dodge_*` scenarios pass unchanged in what they check.

## M3.2a: Attack chains and frame data (engine-free)

Depends on: none  
Gate: none

The chain logic and its frame data, in `Ashgate.Combat`, unit-tested, with no Godot.

- **Frame data per attack:** startup, active and recovery ticks; the chain window (when the next click continues the chain); the cancel window (when a dodge, and later guard and skills, may cancel the attack); damage; the hitbox box (offset and size in body space); forward lunge distance; movement while attacking. Validated like `DodgeTuning.Sanitized` (bad values back to defaults with a warning).
- **Chains:** LMB chains up to 3 attacks, RMB up to 2 (counts come from data). A chain advances only on a new click (a press) inside the current attack's chain window; holding the button never chains. A click during startup or active frames is buffered and advances the chain when the window opens; a click after the window has closed starts a new chain from step 1 once the attack ends. Pressing the other button inside the chain window switches to that button's chain from its first step.
- **Press first:** the first attack starts on the press tick when the character is free (working assumption 1).
- **Motor:** an `Attacking` state in `CharacterMotor` (like `Dodging`): run input and turning are blocked or slowed per attack data; the attack faces the held move direction when one is held on its first tick, otherwise it keeps the current facing; the lunge moves the body. Attacks on the ground only in M3.2a (air attacks are M3.4b).
- **Cancels and priority:** a dodge press inside the cancel window cancels the attack into the dodge. When the character is free and a dodge and an attack are both buffered, the dodge wins (the M2.3 order: dodge, jump, then attacks). The cancel rules are data so M3.5 (guard) and M3.4a (the launcher) can add to them.
- **Hooks for later tasks:** the chain reports which attack is active and its phase each tick, so the Godot side can switch hitboxes and an overlay can draw it.

Acceptance: unit tests for each phase boundary, a 3-hit LMB chain from three clicks, holding LMB giving one attack, a click outside the chain window restarting at step 1, a buffered click, an LMB to RMB switch, dodge cancel inside and outside the cancel window, dodge-over-attack priority, facing on the first tick, and sanitizing.

## M3.2b: Player attacks in the game

Depends on: M3.1, M3.2a  
Gate: SR playtest (attack chain feel)

The player swings and hits the dummy.

- `PlayerController` drives the M3.2a chain from `PlayerInput` (commands only); during active frames the attack's hitbox from M3.1 is live, and hits on the dummy go through the resolver.
- Frame data for the Warrior's basic chains in text data files under `config/` (a resource like `config/dodge.tres`, converted to the engine-free tuning; missing or bad data falls back to defaults with a warning). M8 note: the server will need this data in a shared format, as for the dodge.
- **Sword and shield:** the greybox kit's `Greatsword` is replaced by a one-handed sword and a shield built from Godot primitives (design.md, Classes: the Warrior uses sword and shield). Update the camera framing check in `player_camera` to the new meshes. New meshes get rows in `PROVENANCE.md`.
- Placeholder swing motion: procedural movement of the weapon socket per attack (no animation assets), clear enough to read each chain step and its startup and recovery.
- Input (working assumption 3): the click that recaptures the mouse after focus loss doesn't attack, and clicks while Ctrl is held don't attack.
- The debug overlay from M2.3 also shows the attack phase (startup, active, recovery, chain and cancel windows) and the chain step.

Acceptance:
- Scenario: three LMB taps on the right frames give a 3-step chain that hits the dummy three times (three hit events); holding LMB gives one attack and one hit.
- Scenario: a dodge pressed inside the cancel window cancels the attack; outside it, the dodge waits for the attack to end.
- Scenario: the recapture click and a Ctrl-held click produce no attack.
- Screenshots of each chain step in the PR; a playtest note on chain timing.

## M3.3: Hit feel

Depends on: M3.2b  
Gate: SR playtest (hit feel)

- **Hit-stop:** on a hit, the attacker and the target freeze for a few ticks (per-attack data). It freezes their gameplay ticks, not the global clock or time scale. Handoff from M2.1: input stamps use `Engine.GetPhysicsFrames()`, so buffered presses would expire during hit-stop; give each character its own gameplay tick (or an equivalent) so a click buffered during hit-stop still chains.
- **Screen shake:** short camera shake per hit, strength per attack in data, off in scenarios unless a scenario checks it.
- **Knockback:** the target is pushed away from the attacker (distance per attack in data) and briefly flinches; it slides on the ground and stops at walls.
- **Hit sparks:** a short placeholder effect at the hit point (Godot primitives or particles, no assets).
- **Damage numbers:** a floating number per hit event over the target.
- All feel values in data or exported properties.

Acceptance:
- Unit tests for hit-stop timing and the per-character tick (a press buffered during hit-stop still fires).
- Scenario: a hit freezes attacker and target for exactly the data's ticks, then the chain continues on time; the dummy moves back by the knockback distance (within a tolerance) and not through a wall; one damage number appears per hit.
- Screenshots of a hit (spark, number, shake frame).

## M3.4a: Launch and juggle

Depends on: M3.2b  
Gate: none (its feel is judged in M3.4b's playtest)

- **Launcher:** `S+LMB` on the ground is a launching attack, a stand-in for the Warrior's basic-set launch skill (design.md, Skills), fired through the M2.1 sequence matcher. It has a cooldown in data (working assumption 2); on cooldown, `S+LMB` falls back to a basic attack (design.md fallback rule). M5 turns it into a real skill with MP cost.
- The launcher can cancel out of a basic chain inside the cancel window (design.md: skills cancel out of basic attack chains).
- **Target states (engine-free):** a launched dummy goes airborne (launch height in data), falls under gravity, and on landing is downed for a time in data, then gets up. Basic hits on an airborne target pop it back up a little (per-attack data) with no decay and no juggle limit.
- Basic attacks don't launch a standing target (working assumption 2).

Acceptance:
- Unit tests for the target states (airborne, re-pop, landing, downed, getting up) and the launch cooldown.
- Scenario: `S+LMB` launches the dummy to the data height; ground LMB hits while it is airborne keep it up for the whole scripted chain; it lands downed and gets up after the data time. A second `S+LMB` inside the cooldown does a basic attack instead.

## M3.4b: Aerial attack and air slam

Depends on: M3.4a  
Gate: SR playtest (launch, juggle and air combat feel)

- **Aerial attack:** LMB in the air (Jump + LMB) attacks in the air; an air chain up to a data count; the player's fall slows while air-attacking (data), so a jump after a launch can continue the juggle.
- **Air slam:** `S+LMB` in the air drops the player fast and hits below; an airborne target it hits is driven to the ground and lands downed.
- The chain logic distinguishes ground and air (M3.2a's chains get an air context); attacks that would need the ground can't start in the air and the other way round.

Acceptance:
- Unit tests for air chain steps, slowed fall, and slam rules.
- Scenario: launch, jump, two aerial hits keep the dummy airborne; `S+LMB` in the air slams it down and it lands downed.
- Screenshots of a juggle; a playtest note covering launch, juggle and slam.

## M3.5: Guard

Depends on: M3.2b  
Gate: SR playtest (guard and perfect guard feel)

- **Guard (Q):** hold to guard; free to hold; slow movement (data); no attacking while guarding. Guard can start when free and inside an attack's cancel window. The shield is raised in the placeholder pose.
- **Frontal block:** hits from within a frontal arc (data) are blocked: no damage, a block event, a small pushback. Hits from behind land.
- **Perfect guard:** a hit that lands within a few ticks of the guard press (data) is a perfect guard and staggers the attacker.
- **Guard-breakers:** attacks flagged unblockable / guard-breaking go through the guard. They are marked **orange** instead of red (working assumption 5).
- The hit resolver from M3.1 gains the block, perfect guard and guard-break outcomes.
- **Sparring attacker:** a test-room post that swings a frontal hitbox at the player on a cycle, with a red or orange marker before each swing (a stand-in for M4 telegraphs), and that can be staggered. It replaces nothing; M4 enemies come later.

Acceptance:
- Unit tests: frontal arc edges, perfect guard window edges, guard-break, no attack while guarding, guard from a cancel window.
- Scenario: guarding the red swing from the front takes no damage; from behind it lands; a guard pressed just before the hit staggers the attacker; an orange swing goes through the guard.
- Screenshots of a block and of the orange marker.

## M3.6: Down attack

Depends on: M3.4a  
Gate: none

- **Down attack (F):** a short low attack (frame data in data) that hits only downed targets. Working assumption: while a target is downed, other basic attacks pass over it and only down attacks hit it.
- A down attack doesn't relaunch or extend the downed time (data can change that later).

Acceptance:
- Unit tests for which attacks may hit a downed target.
- Scenario: launch the dummy, let it land downed, F hits it (one hit event); F on a standing dummy hits nothing; LMB on the downed dummy hits nothing.

## M3.7: Training dummy HP and combo counter

Depends on: M3.1  
Gate: none

- **Dummy HP:** the dummy has HP (data) that hit events reduce, shown over it. At 0 it doesn't die: it refills after a short time (data), since it is a training dummy.
- **Combo counter (engine-free):** every hit event with outcome Hit from the player on any enemy adds 1; it resets after a tunable time without a hit (data); it tracks the max combo reached, which M4.6 feeds into the dungeon grade.
- HUD: the current combo and the max combo. Labels are placeholder text (`PROVENANCE.md`).

Acceptance:
- Unit tests for the counter: adds per hit, avoided or blocked hits don't add, reset on the exact timeout tick, max combo kept after a reset.
- Scenario: scripted hitbox activations on the dummy lower its HP by the damage, the counter climbs, resets after the timeout, and max combo stays; HP refills after reaching 0.

## M3.8: Holster and auto-sprint

Depends on: M3.2a  
Gate: none

- **Holster** (working assumption 4: action `holster`, default `H`): toggles holstered when the character is free. While holstered the weapon is shown stowed (or hidden) and moving is an automatic sprint at a data speed above the run speed (design.md, Combat).
- Any attack, guard or down attack press while holstered draws the weapon and performs that action at once, with no draw delay. Jump and dodge keep the holstered state. Holstering is not possible mid-attack or mid-dodge.
- Engine-free in the motor, with the sprint speed in data.

Acceptance:
- Unit tests: holster toggle only when free, sprint speed while holstered, an attack press draws and attacks on the same tick, dodge and jump keep the state.
- Scenario: holster, run for a fixed time and cover more distance than unholstered; LMB draws and attacks.
