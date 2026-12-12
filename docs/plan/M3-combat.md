# M3: Combat core

Goal: the Warrior fights a training dummy and it feels good. Click chains, hit feel, launches and juggles, guard, down attack, a combo counter and holstering. See design.md, sections Combat, Skills (the basic set only) and Controls.

Refined in task M3.0 against what M2 built (`docs/progress.md`, M2 entries) and revised after plan-reviewer and designer review. Tasks too big for one chat are split: the outline's M3.1 into M3.1a/b/c, M3.2 into M3.2a/b/c, M3.3 into M3.3a/b, M3.4 into M3.4a/b, M3.5 into M3.5a/b.

## How gates work in M3 (SR decision, 2026-12-12)

The `Gate: SR playtest` lines still mark the tasks whose feel SR has to judge. During M3 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions don't block either: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and the question goes to the pinned Decisions for SR issue (#52) for SR to answer at the end.

## Working assumptions (SR has not answered yet)

These are the options recommended on #52, in M3.0 and in the M3.0 review. Every task follows them until SR says otherwise.

1. **Press first, long press cancels (start-then-cancel).** The dodge and the first attack of a chain start on the press, with no added input delay. Specials on a long press (the side swing `A/D + long LMB`, the shield charge on a long W+Shift) cancel out of the started dodge or attack once the long-press threshold passes. Both specials are skills (M5), so M3 builds no long press; M3 only must not delay the press.
2. **Only skills launch.** Launching attacks are skills with cooldowns (in M3 one stand-in: `S+LMB`). Basic attacks never launch a standing target.
3. **Juggle pops decay (bounded juggle without a hit counter).** A basic hit on an airborne target sets (never adds) a fixed upward speed, and each further basic hit within the same airtime pops less (data). The target never rises above its launch height. Only a new launch restores full height, so the launch cooldown is what keeps an enemy up indefinitely, as design.md's "no juggle limit" intends.
4. **Attack facing.** An attack started with a direction held faces the camera's forward (its yaw) on its first tick; with nothing held it keeps the current facing. This covers `S+LMB`, its fallback when the launcher is on cooldown, and the air slam, which would otherwise turn toward the camera (the body turns at 900°/s, so holding S for 3 ticks before the click has already turned it 45°).
5. **Ignored clicks.** The click that recaptures the mouse doesn't attack, and neither does a click (LMB or RMB) while Ctrl is held (cursor shown). Such clicks are dropped before they reach the input buffer.
6. **A fired sequence uses up only its own buttons.** Changes the M2.1 rule posted on #52 ("every buffered press is used up"): a buffered dodge or jump survives a sequence firing. A sequence's last step must be a press nobody consumed yet, so a click that already fell back to a basic attack can't fire the sequence later.
7. **Downed targets.** Only down attacks hit a target lying on the ground; other basic attacks and the launcher pass over it. Getting up has a short invulnerable window (data), so launch, down, relaunch can't lock a target.
8. **Perfect guard needs a fresh press.** A guard press only opens the perfect-guard window after a data number of ticks without guarding, so mashing Q doesn't keep it open.
9. **Holster key.** A new rebindable action `holster`, default `H`, in `config/input_bindings.json`. design.md's control table has no holster key; the row goes in once SR accepts it. Holstering needs no out-of-combat time and drawing has no delay (open question).
10. **Warning colours** (designer plan on #52): red and orange attack markers are unlit and glowing, and differ by pattern or edge as well as colour.

## Rules for every M3 task

- **Buffer windows** (names used below): `DodgeBufferTicks` (9, `config/dodge.tres` `BufferTicks`), `JumpBufferTicks` (6), `AttackBufferTicks` (new, data, M3.2b). A press older than its window when it could first fire is dropped. Per attack: the **chain window** (ticks of the attack in which a click starts the next step) and the **cancel window** (ticks in which a dodge, and later guard and the launcher, cancel the attack).
- **Priority each tick when the character could act:** dodge, then jump, then a sequence (the launcher, from M3.4a), then a basic chain step. A dodge drops an attack click that is live on the same tick; a jump doesn't: the click survives the jump and is read in the air as the aerial attack (design.md: Jump + LMB = aerial attack; M3.4b).
- **Clocks.** Each character's gameplay tick (M3.2a) counts its presses, frame data and the lifetime of its hitboxes, so hit-stop (M3.3a) freezes a swing's hitbox with its owner. The resolver orders claims and stamps hit events by the shared world tick (the physics tick; the server's tick in M8), and within one world tick by attacker id, then target id. Everything else that belongs to one character runs on that character's gameplay tick, so its hit-stop pauses it: the launch cooldown and the combo timeout (the player's tick), the dummy's HP refill and its target states (the dummy's tick, owned by M3.1a).
- **Scenarios key off observed state, not fixed frames.** Wait for a phase change or an event (attack started, hit event, landed) and check relative to it, so a later task that adds ticks (M3.3a's hit-stop) doesn't break earlier scenarios.
- **Gameplay ticks.** From M3.2a on, presses and frame data count each character's own gameplay tick, not `Engine.GetPhysicsFrames()`.

## Target-state machine

One engine-free state machine for things that get hit, created in **M3.1a** (states Standing and Flinch, a per-tick step, and a freeze flag). **M3.1c** makes the dummy a `CharacterBody3D` that moves by the velocity this machine gives each tick. Later tasks extend it: M3.3a hit-stop freeze and knockback, M3.4a Airborne, Downed and GettingUp (with get-up invulnerability), M3.5a Staggered. The dummy and the sparring attacker both use it; M4 enemies will too.

## Not in M3

Player HP and death (the player only counts damage taken, as in M2.3), MP, cooldown UI, the skillbar and the skill system (M5), real enemies, AI and telegraph floor zones (M4), animation assets. Attack motion is procedural placeholder motion on Godot primitives.

## Dependency graph

```
Start together:   M3.1a   M3.1b   M3.2a   M3.2b

M3.1a          ──► M3.1c, M3.3b, M3.5a, M3.7
M3.1a + M3.2a + M3.2b ──► M3.2c
M3.2c + M3.1c  ──► M3.3a, M3.4a
M3.2c          ──► M3.8
M3.2c + M3.5a  ──► M3.5b
M3.4a          ──► M3.4b, M3.6
M3.1b          ──► M3.1d
```

M3.1a, M3.1b, M3.2a and M3.2b start together; M3.1c, M3.3b, M3.5a and M3.7 start once M3.1a is in. M3.3a and M3.4a need both M3.2c and M3.1c. After M3.2c (and M3.1c), M3.3a, M3.4a, M3.8 and M3.5b (once M3.5a is in too) run in parallel.

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines):
- M3.1a and M3.2a: `PlayerController` / `PlayerInput` (hurtbox vs gameplay tick).
- M3.1a and M3.1b: how an inactive hitbox looks to the overlay (its shape is disabled).
- M3.1c and M3.2c: `scenes/TestRoom.tscn` and the dummy scene (body vs player attack setup).
- M3.2a and M3.2b: `InputBuffer` (sequence consume rules vs dropping older clicks), `CharacterMotor` and `BufferedMotorActions` (gameplay tick vs the Attacking state and attack priority).
- M3.3a, M3.4a, M3.5a, M3.5b and M3.6: the hit resolver, the target-state machine and the dummy.
- M3.3a, M3.4b, M3.5b and M3.8: `CharacterMotor` states and the chain (hit-stop freeze, air attacks, guarding, holstered).
- M3.3b and M3.7: UI over the dummy and the HUD.
- M3.5b and M3.8, M3.6 and M3.8: the holstered-press rule (see those tasks).

## M3.1a: Hit detection and the server-authority boundary

Depends on: none  
Gate: none

Replaces the M2.3 stand-ins (`TestHitbox`, the minimum `HitRules` / `HitActivation`) with the real hit pipeline every later task uses.

- **Authority boundary, engine-free in `Ashgate.Combat/Damage/`:** the client's hitboxes only *detect* overlaps and turn them into hit claims (attacker, target, attack activation, tick, and the target's state as the client saw it). An engine-free resolver decides each claim and returns hit events (attacker, target, attack id, damage, outcome, tick). The resolver reads the target's state (invulnerable, god mode, later guard and downed) from its own simulation; the claim's copy is only checked against it, and a mismatch is logged. Presentation reacts only to resolved hit events, never to overlaps. In solo the resolver runs locally; in M8 the dungeon server runs the same code. Record this in an ADR (`docs/adr/0004-...`), including that overlapping hit-stops (M3.3a) take the max, never the sum.
- Rules carried over: invulnerable beats god mode beats hit; one hit per target per activation; an avoided hit doesn't use up the target.
- **Target-state machine** (see above): Standing and Flinch (a hit makes the target flinch for data ticks), a per-tick step and a freeze flag.
- **Godot side (`scripts/Hits/`):** a `Hitbox` (box shape and offset from data, active for a given number of ticks, queries hurtboxes each tick after bodies have moved) and a `Hurtbox` whose owner implements `IHittable` (or its successor). A new physics layer for hurtboxes; hitboxes query only that layer. An inactive hitbox has its shape disabled (so the M3.1b overlay can tell it apart).
- **Clocks** (see "Rules for every M3 task"): a hitbox's lifetime advances only when its owner steps it. In M3.1a every owner (the hazard, scripted test hitboxes) steps it once per physics tick; M3.2c steps the player's hitboxes on the player's gameplay tick. The resolver orders claims by the world tick, then attacker id, then target id.
- **Training dummy:** gets a hurtbox (a child `Area3D`, so it works on today's node and on M3.1c's body), the target-state machine, and its own tick (a counter stepped once per physics tick, which M3.3a's hit-stop can pause; M3.1c and M3.7 count on it). It counts hits (no HP yet, M3.7). Its body and collision are M3.1c.
- **Player:** gets a hurtbox and takes hits through the new pipeline (still only counting).
- **Practice hazard:** the test room's `DodgeHazard` keeps working (SR accepted that it ships until real rooms exist), rebuilt on the real `Hitbox`; `TestHitbox` is deleted.

Acceptance:
- Unit tests for the resolver: outcomes, one hit per activation, an avoided hit followed by a hit in the same activation, the resolver's own state winning over a mismatching claim, event fields, claims on one world tick ordered by attacker id then target id; for the target-state machine: flinch length, freeze; for the hitbox lifetime: an owner that stops stepping keeps the hitbox active for the remaining ticks once it resumes.
- Scenario: a scripted hitbox activation on the dummy produces exactly one hit event with the right attacker, damage and tick, and the dummy flinches; a second activation produces a second one.
- The `dodge_*` scenarios pass unchanged in what they check.

## M3.1b: Hitbox overlay fixes

Depends on: none  
Gate: none

The M2.4 handoff for the dev `hitboxes` overlay (`scripts/Dev/HitboxOverlay.cs`, dev builds only). Works on any `Area3D` / `CollisionShape3D`, so it doesn't wait for M3.1a's `Hitbox`.

- Disabled `CollisionShape3D`s are drawn differently from enabled ones (dimmer or dashed), so an inactive hitbox is visibly off. Inactive means the shape is disabled, as in M3.1a; an `Area3D` with `Monitoring` off is not inactive (hitboxes use shape queries, like `TestHitbox`, and keep `Monitoring` off while live).
- A shape that is resized or replaced redraws (no stale outline from the per-`Shape3D` cache).
- Overlays of nodes copied with `Node.Duplicate()` are tracked and cleaned up when the copy is freed.

Acceptance: a scenario (`#if DEBUG`) with `hitboxes` on: an enabled and a disabled area shape are drawn in different colours, an enabled shape on an area with `Monitoring` off is drawn as active, and toggling the shape switches its colour; a resized shape's outline changes size; a duplicated area gets an overlay and the overlay count drops back when the copy is freed.

## M3.1c: Training dummy body and collision

Depends on: M3.1a  
Gate: none

The M2 handoffs "`TrainingDummy` has no collision" and "enemy collision vs the camera mask". Only M3.3a (knockback) and M3.4a (launch) need the dummy to move, so it runs alongside M3.2c.

- The dummy becomes a `CharacterBody3D` on a new `enemies` physics layer, with gravity, whose velocity comes from M3.1a's target-state machine each tick, counted on the dummy's own tick from M3.1a (standing still for now). M3.3a knockback and M3.4a launch only add states and velocities to the machine; neither changes the body.
- The player collides with `enemies`, so a dodge or a run no longer passes through the dummy. The camera's mask stays `world` only, so the dummy never pulls the camera in.
- `spawn_dummy` (dev console) spawns the new body.

Acceptance:
- Scenario: the player runs into the dummy and is blocked; a dodge into it stops at it.
- Scenario: with the dummy between the camera and the player, the camera arm length doesn't change.
- Scenario: a velocity set through the target-state machine moves the dummy by the expected distance and it stops at a wall; with none it stays on the floor.
- The `dev_console` and `dodge_*` scenarios still pass.

## M3.1d: Show a hitbox's last live tick in the overlay

Depends on: M3.1b  
Gate: none

Follow-up found while merging M3.1b with M3.1a (#83). A real `Hitbox` turns its shape on, runs its hurtbox query and turns the shape off again within one physics tick on its last live tick, so the overlay's end-of-tick sample never shows that tick, and a 1-tick activation is never drawn active although it hits. Under `#if DEBUG`, `Hitbox` tells the overlay "this shape was live this tick" through a small hook. The shape still turns off right after the last live tick, and the overlay keeps its "live since last draw" rule.

Acceptance:
- A 1-tick and a 3-tick activation of a real `Hitbox` are each drawn active for as many frames as they have live ticks, under `--fixed-fps 60`.
- Release builds compile the hook out.

## M3.2a: Gameplay clock and input buffer fixes

Depends on: none  
Gate: none

Input groundwork, so the chains aren't built on the old clock or on the M2 buffer rules.

- **Per-character gameplay tick:** today `PlayerInput` stamps presses with `Engine.GetPhysicsFrames()` (`scripts/Controls/PlayerInput.cs`). Presses, buffer ages and the motor's frame counting move to a gameplay tick owned by the character, which can be paused (M3.3a's hit-stop pauses it). While paused, buffered presses don't age.
- **Sequence consume rules** (working assumption 6): a fired sequence consumes only the presses it matched (its buttons), not a buffered dodge or jump; a sequence's last step must be an unconsumed press, so a press that already fell back to a basic attack can't fire a sequence later.
- **Ignored clicks** (working assumption 5): the recapture click and LMB/RMB while Ctrl is held are dropped before they reach the buffer.

Acceptance:
- Unit tests: a press buffered while the clock is paused is still live after the pause by the same number of gameplay ticks; `fallback_press_not_reused` (an `S+LMB` press consumed as a basic attack doesn't match `S+LMB` later); `sequence_keeps_buffered_dodge` (a Dodge buffered before a sequence fires is still consumable after it).
- Scenario: Ctrl down, LMB click, Ctrl up 3 ticks later: nothing attack-related is in the buffer and no `AttackLeft` press reaches gameplay within 20 ticks; the same for RMB; the click that recaptures the mouse after focus loss leaves no press.
- All existing unit tests and scenarios pass (the dodge and jump buffers keep their windows, counted in gameplay ticks).

## M3.2b: Attack chains and frame data (engine-free)

Depends on: none  
Gate: none

The chain logic and its frame data, in `Ashgate.Combat`, unit-tested, with no Godot. It takes ticks as input, so it doesn't wait for M3.2a.

- **Frame data per attack:** startup, active and recovery ticks; chain window; cancel window; damage; the hitbox box (offset and size in body space); forward lunge distance; movement while attacking. Plus `AttackBufferTicks` for the chain. Validated like `DodgeTuning.Sanitized`.
- **Chains:** LMB chains up to 3 attacks, RMB up to 2 (counts come from data). A chain advances only on a new click; holding never chains. A click before the chain window opens is buffered (`AttackBufferTicks`) and starts the next step on the window's first tick; a click inside the window starts it on that tick; a click after the attack ends starts a new chain from step 1. The **newest** live attack click advances the chain (not the oldest, which is what `InputBuffer.TryConsume` takes today), and every attack click pressed at or before it is dropped, so mashing stops when the player stops.
- **Switching buttons:** a click of the other button inside the chain window continues at the next step number in that button's chain (L1 then R gives R2), or at that chain's finisher if it has fewer steps; a switch click never yields step 1. After a finisher the chain ends, and a click after it starts a new chain at step 1.
- **Press first:** the first attack starts on the press tick when the character is free (working assumption 1).
- **Facing** (working assumption 4).
- **Motor:** an `Attacking` state in `CharacterMotor` (like `Dodging`): run input and turning blocked or slowed per attack data; the lunge moves the body. Ground only here (air is M3.4b).
- **Cancels and priority:** a dodge inside the cancel window cancels the attack; a dodge pressed earlier waits in its 9-tick buffer and fires on the cancel window's first tick if still live, otherwise it is dropped. When a dodge and an attack click are both live on the same tick, the dodge wins and the click is dropped. When a jump and a click are, the jump wins and the click stays live (read in the air from M3.4b on). Cancel rules are data, so M3.4a (launcher) and M3.5b (guard) add to them.
- **Hooks:** the chain reports the active attack, its phase and the chain step each tick.

Acceptance (unit tests; frame data for these tests, not the shipped data: startup ticks 0-3, active 4-6, recovery 7-18, free on tick 19; chain window 7-18; cancel window 7-18; `AttackBufferTicks` 9; `DodgeBufferTicks` 9):
- Each phase boundary; three clicks give a 3-step LMB chain; holding LMB gives one attack.
- LMB at attack tick 2: step 2 starts on tick 7. LMB at tick 12: step 2 starts on tick 12. LMB on tick 19: a new chain at step 1. With the chain window moved to 12-18, LMB at tick 2 is dropped (10 ticks old at tick 12) and the attack ends with no step 2.
- Mashing before the window: step 1 started by a click on its tick 0, then clicks on ticks 1-6 (all before the chain window): on tick 7 the newest live click (tick 6) starts step 2 and the clicks from ticks 1-6 are all dropped; with no further click, step 2 runs to its end and no step 3 starts.
- A click after the advance: as above, plus one click on step 1's tick 8 (step 2's tick 1, before step 2's chain window): it is buffered and starts step 3 on the first tick of step 2's chain window.
- Dodge at attack tick 2: the dodge starts on tick 7. With the cancel window moved to 12-18, a dodge at tick 2 is dropped and the attack runs to tick 18. Dodge and LMB both at tick 9: the dodge starts on tick 9, no step 2.
- Switching: L1 then R in the window gives R2 (the RMB finisher) and the chain ends after it; an LMB after R2 ends starts a new chain at L1. Over several frame-data sets, no switch click ever yields step 1. (The damage comparison runs on the shipped data in M3.2c.)
- Jump and LMB on the same tick while free: the jump starts and the click stays live in the buffer (not consumed, not dropped); a dodge and LMB on the same tick: the dodge starts and the click is dropped.
- Facing: S held for 3 ticks (body turned) then LMB: the attack faces the camera's forward; nothing held: it keeps the facing.
- Sanitizing.

## M3.2c: Player attacks in the game

Depends on: M3.1a, M3.2a, M3.2b  
Gate: SR playtest (attack chain feel)

- `PlayerController` drives the M3.2b chain from `PlayerInput` (commands only) on M3.2a's gameplay tick; during active frames the attack's hitbox from M3.1a is live, and hits go through the resolver.
- Frame data for the Warrior's basic chains in text data files under `config/` (a resource like `config/dodge.tres`; missing or bad data falls back to defaults with a warning). M8 note: the server will need this data in a shared format, as for the dodge.
- **Sword and shield:** the greybox kit's `Greatsword` is replaced by a one-handed sword and a shield built from Godot primitives (design.md, Classes). Update the framing check in `player_camera` to the new meshes. New meshes get rows in `PROVENANCE.md`.
- Placeholder swing motion: procedural movement of the weapon socket per attack (no animation assets), clear enough to read each chain step and its startup and recovery.
- The debug overlay from M2.3 also shows the attack phase (startup, active, recovery, chain and cancel windows) and the chain step.

Acceptance (scenarios, keyed off observed attack phases):
- Three LMB taps, each one tick after the previous attack's chain window opens, give a 3-step chain and three hit events on the dummy; holding LMB gives one attack and one hit.
- Shift tapped 2 ticks after an attack starts: with the shipped data, the dodge starts on the cancel window's first tick if that is at most `DodgeBufferTicks` after the press, and is dropped otherwise (the scenario checks whichever applies, never a dodge before the window); Shift tapped inside the cancel window dodges on that tick.
- Mashing LMB for 60 ticks then stopping: at most one more attack starts after the last click.
- Data check on the shipped Warrior data: alternating LMB and RMB over 5 s of perfect timing deals no more damage than the plain LMB chain over the same time.
- Screenshots of each chain step in the PR; a playtest note on chain timing.

## M3.3a: Hit-stop and knockback

Depends on: M3.1c, M3.2c  
Gate: SR playtest (hit feel)

- **Hit-stop:** on a hit, the attacker and the target freeze for a few ticks (per-attack data) by pausing their gameplay ticks (M3.2a), not the global clock or time scale. An airborne target's gravity is frozen with it. Overlapping hit-stops take the max, never the sum.
- **Knockback:** the target is pushed away from the attacker (distance per attack in data) and flinches; it slides on the ground and stops at walls. Extends the target-state machine.

Acceptance:
- Unit tests: hit-stop length, max-not-sum on overlap, a press buffered during hit-stop still chains, the attacker's hitbox staying active for its remaining ticks after the freeze.
- Scenario: a hit freezes attacker and target for exactly the data's gameplay ticks, then the chain continues on time; the dummy moves back by the knockback distance (within a tolerance) and not through a wall.
- The M3.2c scenarios still pass with hit-stop on.

## M3.3b: Shake, hit sparks and damage numbers

Depends on: M3.1a  
Gate: none (judged with M3.3a at the release playtest)

Presentation that only reads hit events; testable with scripted hitbox activations before player attacks exist.

- **Screen shake:** a short camera shake per hit event caused by the player, strength per attack in data (scripted hits use a default). Off in scenarios unless the scenario turns it on (an exported setting the scenario sets).
- **Hit sparks:** a short placeholder effect at the hit point (Godot primitives or particles, no assets).
- **Damage numbers:** a floating number per hit event over the target, showing the event's damage.

Acceptance:
- Scenario: with shake turned on, the camera offset is non-zero on the tick after a hit and back to zero within the data duration; with it off (the default in scenarios), the offset stays zero. One spark and one damage number with the right value appear per hit event; avoided hits show none.
- Screenshots of a hit (spark, number, shake on).

## M3.4a: Launch and juggle

Depends on: M3.1c, M3.2c  
Gate: none (judged in M3.4b's playtest)

- **Launcher:** `S+LMB` on the ground is a launching attack, a stand-in for the Warrior's basic-set launch skill (design.md, Skills), fired through the M2.1 sequence matcher with M3.2a's consume rules. It has a cooldown in data (working assumption 2); on cooldown, `S+LMB` falls back to a basic attack. It faces the camera's forward (working assumption 4). M5 turns it into a real skill with MP cost.
- The launcher cancels out of a basic chain inside the cancel window (design.md: skills cancel out of basic attack chains).
- **Target states:** Airborne (launch height in data, gravity), Downed on landing (data time), GettingUp with a short invulnerable window (data). Basic hits on an airborne target pop it (working assumption 3).
- **Downed filter** (working assumption 7, owned here): while a target is Downed or GettingUp, basic attacks and the launcher pass over it. M3.6 only adds the attack that does hit it.
- Data check: the launch height is within reach of the ground LMB hitbox, so a launched target can be hit from the ground.

Acceptance:
- Unit tests for the target states, pop decay (each pop sets, never adds; peak never above the launch height), the airtime bound (launch airtime plus the airtime of each decayed pop, finite because pops reach 0 after a data number of hits), the launch cooldown, the downed filter (basic attacks and the launcher skip Downed and GettingUp targets), get-up invulnerability, and that basic attacks don't launch a standing target.
- Scenario `launcher_hits_target_in_front`: the player stands facing away from the camera's forward with the dummy in front of the camera, holds S for 3 ticks, clicks; the launcher faces the camera's forward and launches the dummy.
- Scenario: `S+LMB` launches the dummy to the data height; it lands downed and gets up after the data time. A second `S+LMB` inside the cooldown does a basic attack instead. A standing dummy hit by the whole LMB chain stays on the ground.
- Scenario: `S+LMB` inside an LMB attack's cancel window cancels it into the launcher.
- Scenario: LMB and `S+LMB` on the downed dummy hit nothing (no hit event).
- Scenario `launch_then_spam_lmb_lands`: launch once, then LMB in every chain window for 5 s with no second launcher; the dummy lands downed no later than the airtime bound computed from the shipped launch and pop data (plus the total hit-stop ticks once M3.3a is in), and that bound is under 3 s.

## M3.4b: Aerial attack and air slam

Depends on: M3.4a  
Gate: SR playtest (launch, juggle and air combat feel)

- Ground or air is decided from the motor state on the attack's first tick.
- Jump + LMB on the same tick: the jump starts, the click survives it (see the priority rule) and is read on the next tick, now airborne, as the aerial attack.
- **Aerial attack:** LMB in the air (Jump + LMB) attacks in the air; the air chain runs once per airtime (up to a data count) and resets on landing; the player's fall slows while air-attacking (data).
- **Air slam:** `S+LMB` in the air, only above a minimum height (data), drops the player fast and hits what is under it during the drop: an airborne target is driven down and lands downed; a standing target takes a normal hit. No landing shockwave. After landing the player has a recovery (data ticks).

Acceptance:
- Unit tests for air chain steps, once per airtime and the reset on landing, slowed fall, the slam's minimum height and recovery.
- Scenario: Jump and LMB tapped on the same tick give a jump and then an aerial attack while rising.
- Scenario: launch, jump, two aerial hits keep the dummy airborne; `S+LMB` in the air slams it down and it lands downed.
- Scenario: jumping in place and clicking LMB through the whole air time gives at most the data count of air attacks, and the player lands; after landing a new jump allows a new air chain.
- Screenshots of a juggle; a playtest note covering launch, juggle and slam.

## M3.5a: Sparring attacker

Depends on: M3.1a  
Gate: none

The thing M3.5b's guard defends against: a stand-in for M4 enemies and telegraphs.

- A test-room post that swings a frontal hitbox (through M3.1a's pipeline) at the player on a cycle, with a red or orange marker before each swing (working assumption 10). Each swing's marker shows at least a data minimum lead time (at least 0.4 s) before its active frames; data below that is raised to it with a warning. Orange swings are flagged guard-breaking.
- It can be staggered: the target-state machine gains Staggered (data ticks), during which it doesn't swing. A dev or scenario hook triggers the stagger until M3.5b's perfect guard does.

Acceptance:
- Unit tests: the minimum lead time clamp, Staggered length.
- Scenario: the post hits a player standing in front (one hit event per swing), the marker is visible at least the minimum lead time before each active frame, an orange swing carries the guard-break flag, and a staggered post skips its next swing.
- Screenshots of the red and orange markers.

## M3.5b: Guard

Depends on: M3.2c, M3.5a  
Gate: SR playtest (guard and perfect guard feel)

- **Guard (Q):** hold to guard; free to hold; slow movement (data); no attacking while guarding. Guard can start when free and inside an attack's cancel window. Facing is locked while guarding, so moving strafes and backing off keeps the shield to the front (replaced by M3.9: the guard faces the camera's forward). The shield is raised in the placeholder pose.
- **Frontal block:** hits from within a frontal arc (data) are blocked: no damage, a block event, a pushback (data distance). A blocked hit uses up the swing for that target (one hit per activation). Hits from behind land.
- **Perfect guard:** a hit whose first touch lands within a few ticks of a fresh guard press (data; working assumption 8) is a perfect guard and staggers the attacker.
- **Guard-breakers:** swings flagged guard-breaking (orange) go through the guard.
- The resolver gains the block, perfect guard and guard-break outcomes.
- If M3.8 is already merged, a guard press while holstered draws the weapon and guards on the same tick; otherwise M3.8 adds this.

Acceptance:
- Unit tests: frontal arc edges, perfect guard window edges measured from the first touch, the fresh-press rule, guard-break, a blocked swing not hitting later in the same activation, no attack while guarding, guard from a cancel window.
- Scenario: guarding the red swing from the front takes no damage and pushes the player back by the data distance (within a tolerance); from behind it lands; a fresh guard press just before the hit staggers the post; an orange swing goes through the guard.
- Scenario `perfect_guard_mash`: mashing Q through the swing never gives a perfect guard.
- Scenario: holding Q and S walks backward with the facing unchanged (replaced by M3.9: the guard faces the camera's forward).
- Screenshots of a block.

## M3.6: Down attack

Depends on: M3.4a  
Gate: none

- **Down attack (F):** a short low attack (frame data in data) that hits only Downed targets; M3.4a's downed filter already keeps every other attack off them. It doesn't relaunch or extend the downed time.
- If M3.8 is already merged, an F press while holstered draws the weapon and down-attacks on the same tick; otherwise M3.8 adds this.

Acceptance:
- Unit tests: F hits a Downed target, not a Standing, Airborne or GettingUp one.
- Scenario: launch the dummy, let it land downed, F hits it (one hit event); F on a standing dummy hits nothing; F during the get-up invulnerable window hits nothing.

## M3.7: Training dummy HP and combo counter

Depends on: M3.1a  
Gate: none

- **Dummy HP:** the dummy has HP (data) that hit events reduce, shown over it. At 0 it doesn't die: it refills after a short time (data).
- **Combo counter (engine-free):** every hit event with outcome Hit from the player on any enemy adds 1; it resets after a tunable time without a hit (data); it tracks the max combo reached, which M4.6 feeds into the dungeon grade.
- HUD: the current combo and the max combo. Labels are placeholder text (`PROVENANCE.md`).

Acceptance:
- Unit tests for the counter: adds per Hit outcome from the player, avoided hits (invulnerable, god mode) and hits by other attackers don't add, reset on the exact timeout tick, max combo kept after a reset. The Blocked outcome arrives in M3.5b: whichever of M3.5b and M3.7 merges second adds the test that a blocked hit doesn't add.
- Scenario: scripted hitbox activations whose attacker is the player lower the dummy's HP by the damage, the counter climbs, resets after the timeout, and max combo stays; HP refills after reaching 0.

## M3.8: Holster and auto-sprint

Depends on: M3.2c  
Gate: none

- **Holster** (working assumption 9): toggles holstered when the character is free. While holstered the sword and shield are shown stowed and moving is an automatic sprint at a data speed above the run speed (design.md, Combat).
- An attack press while holstered draws the weapon and attacks on the same tick, with no draw delay. Jump and dodge keep the holstered state. Holstering is not possible mid-attack or mid-dodge. Guard (M3.5b) and down attack (M3.6): whichever of those tasks and M3.8 merges second adds the "press while holstered draws and acts" rule and its test.
- Engine-free in the motor, with the sprint speed in data. The default sprint speed is above the average speed of chained dodges (4 m per 24 ticks, about 10 m/s with `config/dodge.tres`), so holstering is the fastest way to travel.

Acceptance:
- Unit tests: holster toggle only when free, sprint speed while holstered, an attack press draws and attacks on the same tick, dodge and jump keep the state.
- Scenario: over the same number of ticks, holstered sprinting covers more distance than running and more than mashing Shift for chained dodges; the PR states the three distances. LMB while holstered draws and attacks.

## M3.9: Guard faces the camera

Depends on: none  
Gate: SR playtest (guard turning with the mouse)

From SR's M3 playtest (#98): "when i use the shield in Q i want the character to always look against the camera direction". Replaces the M3.5b facing rule (turn to the camera only when the guard goes up with a direction held, then keep the facing).

- While guarding, the character faces the camera's forward (its yaw) on every tick, from the tick the guard goes up, whether or not a direction is held, and turns with the mouse.
- WASD moves camera-relative at the guard's slow speed (strafe, back off) without turning the body.
- The frontal arc follows the facing, so the block direction follows the camera on the same tick.
- Engine-free in the motor: the facing comes from the camera yaw the motor already gets as input.

Acceptance:
- Unit tests: the guard faces the camera on its first tick with nothing held; the facing follows the camera on the same tick while guarding (also a turn faster than the body turn speed); S backs away from the camera's forward and strafing keeps facing it; block stun and pushback follow the camera while the pushback keeps its direction.
- The existing guard scenarios keep their intent with the camera behind the player; `guard_backing_off` starts with the body turned away from the camera, so the guard has to turn to the camera's forward.
- Scenario `guard_turns_with_camera`: guard up, the mouse turns the camera 90°, the body faces the new camera yaw, and a red swing from the new front is blocked.

## M3.10: Camera shoulder swap

Depends on: none  
Gate: SR playtest (swap feel and default key)

From SR's M3 playtest (#96): "add a keybind to move from the left side to the right side and backward and let the game remember the position of the camera".

- A rebindable action, `camera_swap_shoulder`, moves the over-the-shoulder camera from the left shoulder to the right one; pressing it again goes back. Default key: the middle mouse button (added to design.md's control table).
- The camera eases across instead of jumping. Camera collision works on both shoulders, also while moving across.
- The side is saved to a user settings file when it changes and restored on the next start. A missing, unreadable or bad file means the left shoulder.
- Scenarios never read or write the player's own settings file.
- Camera only: no gameplay outcome depends on it.

Acceptance:
- Scenario: the key moves the camera left, right, left; the camera eases across; with a wall on the right the camera stays in front of it and sees the player.
- Scenario: a swap saves the new side; the saved side is restored on start; a missing or corrupt file, or bad values, mean the left shoulder; the player's own file is untouched.
- The new action is in the shipped bindings with its default, and a player bindings file from before it existed still gets the default.

## M3.11: Juggle pops step down instead of returning to the launch peak

Depends on: none  
Gate: SR playtest (juggle feel)

From SR's M3 playtest (#101): after a launch, hitting the dummy in the air makes it seem to float. Measured cause: every pop aimed back at the launch peak, so the dummy hung at the top again and again (in "launch, then L1 L2 L3 from the ground" it reached the launch peak three times and spent 41 frames at or above 90% of it). SR chose fix A: each pop lifts the target lower than the one before. Hit-stop stays as it is. Working assumption 3 holds: pops set and never add speed, never rise above the launch height, and only a new launch restores full height.

- Each pop peaks at its decayed rise above where it is hit, but at least a data drop (`PopPeakDrop`, `TargetTuning` and the dummy's exported property, sanitized) below the peak of the launch or pop before it. A hit pops only when that peak is above where the current flight is already heading and at least `MinPopLift` (data, 0.15 m) above where it is; otherwise it leaves the motion, the peak and the pop count alone, so a hit never shortens the airtime (designer review). `PopPeakDrop` is at least 0.05 m (at 0 the float comes back).
- **Hit jolt (presentation only):** a basic hit that lands on the airborne dummy without popping it tips the dummy's meshes away from the attacker and lets them settle over a few ticks (strength and length exported on the dummy), so the hit doesn't read as a whiff. It changes no motion, state or outcome.
- `JuggleMath`'s airtime bound follows the lowered peaks.

Acceptance:
- Unit tests: each pop peaks at least the drop below the launch or pop before; no single hit and no steady rhythm shortens the airtime below a launch alone's; a hit that wouldn't lift higher, or would lift less than `MinPopLift`, changes nothing; the bound uses the lowered peaks; sanitizing (including the 0.05 m drop minimum).
- Scenario `juggle_pops_step_down` (timed input: L1 waits until the falling dummy is below 1.3 m): at least two of the hits lift the dummy above its hit height, each lift lower than the one before, nothing within 5 cm of the launch peak after the first lift, airtime at least the launch alone's plus some ticks, and fewer frames near the top than the 41 the same input gives with the old `Pop()`.
- Scenario `juggle_natural_chain`: launcher, then L1, L2, L3 each on the first tick of its chain window with no wait: the dummy lands within the airtime bound and no sooner than after a launch alone, and every airborne hit that didn't pop jolted it. Each jolt turns the meshes visibly, by about `JoltDegrees` from rest, on its first frame, and they are back at rest `JoltTicks` + 1 frames later while still airborne, for every jolt.
- Scenario `launch_then_l1_while_rising_not_shorter`: launcher, then L1 on the first tick of its chain window: the dummy is still rising when L1 hits, L1 doesn't zero the dummy's vertical speed and its own-tick airtime is at least a launch alone's.
- `juggle_pops_decay_lands` (a basic hit every 6 ticks) is tightened: it lands within the bound having used exactly `PopCount − 1` pops (3). It also asserts why: after the third pop the last peak is under 0.5 m, and every later hit is higher than that peak − `PopPeakDrop` − `MinPopLift`, so no later hit can pop. While downed, from the frame after landing, the meshes show the plain downed pose (no jolt on top; the jolt ends when the dummy leaves the air), with a jolt still running on the last airborne frame as setup.
- `launch_then_spam_lmb_lands` and `launch_juggle_slam` still pass (A1 and A2 still reach the dummy).

## M3.12: Enlarge the test room

Depends on: none  
Gate: SR playtest (room size and layout)

From SR's M3 playtest (#102): "enlarge the testing room - not enough room to test the juggle".

- The test room grows from 10 x 10 m to about 30 x 30 m, with walls that read as walls and an invisible ceiling high enough that a launched dummy and a jumping player never reach it.
- Same greybox kit look (kit meshes and materials, torches, pillars); no new assets. Lighting reaches the whole floor.
- Fixtures stay recognisable and spaced out: the dummy near the player start with open floor around it, the sparring post with open floor in front of it, the practice strip on a wall, the ledge.
- Few physics bodies and draw calls for the bigger floor (large colliders, the floor tiles drawn together).

Acceptance:
- Scenario `test_room` checks the size (each wall 15 m from the middle), floor in the corners, the wall and ceiling heights, nothing solid within 6.5 m of the dummy's spot, and a light within 0.7 x its range of both the player start and the dummy's spot.
- Scenario `test_room_camera_clear`: standing 1 m from the dummy and facing it at the default zoom, nothing pulls the camera arm in.
- Every existing scenario passes with its intent kept: scenarios that need a wall, the ledge, the strip or the post use their new places.
- The PR states the final size, the layout and the node count.
