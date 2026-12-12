# M5: Skills

Goal: the Warrior has skills. The basic set fires from its input sequences (`S+LMB` launch, `S+RMB` defensive, `A/D + long LMB` side swing), every other skill from the skillbar's keys 1 to 9, and both ways cost MP and start a cooldown. Skills cancel out of basic attack chains and into each other. The player earns EXP from dungeon runs, levels up to 20, spends skill points in a skill tree (unlock, rank up, pick a modifier at milestone ranks), chooses one of two advanced branches at level 10, and from then on fills a Wrath gauge that powers an ultimate. The Warrior's movement skill is the shield charge. See design.md, sections Combat (resources, shield charge, Wrath), Skills, Skill tree, Leveling and Classes.

Refined in task M5.0 against what M2 to M4 built (`docs/progress.md`, the M2.1 "for M5" notes, the M3 notes on the launcher, and the code in `src/Ashgate.Combat` and `scripts/`). Tasks too big for one chat are split, engine-free part first, as M4 did:
- the outline's M5.1 into M5.1a/b/c (M5.1b is new: MP and cooldowns; M5.1c is new: the hit effects skills need, launch height and pull-in);
- M5.2 into M5.2a/b/c/d (matching, the motor, the game, and long presses);
- M5.3 into M5.3a/b, M5.4 into M5.4a/b, M5.5 into M5.5a/b, M5.6 into M5.6a/b, M5.7 into M5.7a/b;
- M5.8 (per-class movement skill) stays one task.

## What M2 to M4 already built (checked in the code)

- **Input:** `CommandTranslator` already turns keys 1 to 9 into `CommandKind.Skill` commands with their slot (`InputCommand.Slot`), and they reach the `InputBuffer`, but nothing consumes them. `InputSequence` and `SequenceMatcher` (M2.1) parse and match sequences such as `S+L` with camera-relative directions; `TryFire` takes a `canFire` check (cooldown, MP) and leaves the presses to fall back to basic attacks when nothing can fire. Sequence steps don't know air state or long presses yet (M2.1 "for M5" note).
- **The launcher is a stand-in skill:** `S+LMB` on the ground starts `AttackChainTuning.Launcher` through `BufferedLaunchActions` (its sequence is the constant `BufferedLaunchActions.Sequence`), with `LauncherCooldownTicks` (120) counted on the player's gameplay clock in `CharacterMotor.LauncherCooldownLeft`. `AttackCancels.Launcher` lets it cut basic attacks short in their cancel windows. When it is on cooldown, `S+LMB` falls back to L1. `S+LMB` in the air is the air slam, which shares the sequence constant (M3.4b note).
- **No MP, no Wrath, no EXP, no levels.** The results screen (M4.6c) shows the grade's EXP multiplier and chest count only (`GradeReward`, `config/dungeon_grades.tres`).
- **Hits:** every attack is an `AttackSpec` the resolver holds by id (ADR 0004: one id stands for one set of data). Launch height is target data (`TargetTuning.LaunchHeight`), not attack data, and knockback always pushes away. Per-character scaling must stay out of `AttackSpec` (M3.2c note).
- **The player node is per scene.** `PlayerController` is rebuilt when the game switches between the test room and the dungeon; run state survives because it lives in the static `RunState`.
- **UI:** panels derive from `GatedPanel` and own the stacked input gate (M4.6d). `HpHud` is an autoload. The dev console (M2.4, debug builds only) has `teleport`, `god`, `timescale`, `spawn_dummy`, `spawn_enemy`, `kill_all` and `hitboxes`; release builds compile it out.
- **Scenarios** (`scripts/Scenarios/`, run by `tools/run-scenarios.sh`) cover the launcher (`launcher_*`, `launch_*`), the slam, chains, dodges and guard. Every M5 task that touches the game adds scenarios; engine-free tasks add unit tests.

## How gates work in M5 (SR decision, 2026-12-12)

The M3 and M4 rule carries over (SR decided it for M3, M4 and M5). The `Gate: SR playtest` line still marks the task whose feel SR has to judge: M5.6b (Wrath and the ultimates). During M5 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions don't block either: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and the question goes to the pinned Decisions for SR issue (#52) for SR to answer at the end.

## Chat split

M5 has 18 tasks, so it runs in two orchestrator chats, one after another, never at the same time:
1. **First chat** (all engine-free, no Godot code): M5.1a, M5.1b, M5.1c, M5.2a, M5.3a, M5.4a, M5.6a, M5.7a, M5.2b and M5.2d. It stops when all ten are merged and `dev` CI is green.
2. **Second chat:** M5.2c, M5.3b, M5.5a, M5.4b, M5.7b, M5.8, M5.5b and M5.6b, then the milestone summary docs PR and the release PR `Release M5: Skills`.

No task of the second chat is needed by a task of the first.

**M4.5c (final boss, #114) is not merged into `dev` yet.** No M5 task depends on it. M5.7b ends dungeon runs in its scenarios; if M4.5c is merged by then, it uses M4.5c's finishing step for the final room (see the M4.6c hand-off in `progress.md`), otherwise the current stand-in.

## Working assumptions (SR has not answered yet)

design.md doesn't decide these. Every task follows them until SR says otherwise. They go to the Decisions for SR issue (#52), phrased so "yes" accepts them.

1. **Progress lasts for the session only.** Level, EXP, skill points, learned skills and ranks, modifier choices, the advanced branch and the skillbar layout live in memory until the game quits (saving is M7: "clients never write progress"). They are held outside the player node, in a session holder keyed by player id (like `RunState`), so they survive the switch between the test room and the dungeon. Every scenario starts from the defaults (level 1, basic set only) and sets what it needs through code.
2. **The basic set is known from level 1.** The three basic-set skills (`S+LMB` launch, `S+RMB` defensive, `A/D + long LMB` side swing) start learned at rank 1; skill points raise their rank. Every other skill, the movement skill included (design.md: the shield charge fires "only if the character has learned that skill"), needs points.
3. **Sequences in M5 are single steps.** Only the basic set has sequences (design.md), and each is one step with a direction (and a long press for the side swing), so no equipped sequence is the start of another. The M2.1 "short sequence that starts a longer one" question on #52 doesn't arise in M5; the matcher keeps refusing two skills with the same sequence.
4. **Air state.** Each skill says where it can start: on the ground, in the air, or both. `S+LMB` in the air stays the air slam, a basic move (no MP, no cooldown, once per airtime, as M3.4b built it), so the launch skill is ground only.
5. **Long presses: start, then cancel** (M3 working assumption 1). A press starts what it does today at once. If the button is still held when a long-press threshold passes (data, default 12 ticks, an estimate), it cancels into the special, if that skill is learned and can fire; otherwise nothing changes.
   - Side swing: L1 starts on the press. LMB held past the threshold with A or D held cancels L1 into the side swing toward that side.
   - Shield charge (M5.8): the forward dodge starts on the Shift press with W held. Shift and W still held past the threshold cancel the dodge into the charge. Unlearned, it stays a normal forward dodge (design.md).
6. **MP.** Max MP is data (default 100), and MP regenerates at a data rate (default 5 per second, estimate) in and out of combat. There are no MP items (consumables aren't scheduled). MP refills on a revive and on entering a boss room, like HP (data flags). A skill pays its MP when it starts; a skill that can't pay doesn't start. An MP bar sits under the HP bar.
7. **Cooldowns** start when the skill starts and count on the player's gameplay clock, so hit-stop pauses them, as the launcher's does today. A skill cut short keeps its cooldown and its cost.
8. **Fallback and buffering.** A sequence whose skill is on cooldown or short of MP falls back to basic attacks (design.md), as `S+LMB` already falls back to L1. A skillbar key whose skill can't fire does nothing. Skill keys stay buffered for 18 ticks (design.md: "~0.3 s"); sequence clicks keep the click buffer (9 ticks), as the launcher does today.
9. **Cancels.** Skills cancel out of basic attacks inside their cancel windows (the `Launcher` cancel flag becomes a general `Skill` flag; the shipped basic attacks keep their windows). A skill can cancel into another skill inside its own cancel window, per its data (design.md). A dodge or guard cancels a skill as its data allows, as for attacks.
10. **Ranks and modifiers.**
    - Each rank costs 1 point. Max rank is data per skill (default 5). A rank changes damage, cooldown or adds a hit (design.md), all data per rank.
    - Milestone ranks are data (default ranks 3 and 5). Each offers two modifiers, and the player picks one. A modifier changes the skill in a closed set of ways (damage, hit count, launch height, pull-in, cooldown, MP cost, hitbox size, lunge).
    - Each rank-and-modifier combination is its own attack id (for example `warrior.lunge.r3.pull`), so ADR 0004's "one id stands for one set of data" still holds and no per-player scaling goes into `AttackSpec`.
11. **Skill points and reset.** Skill points per level are data (default 1 per level from level 2, so 19 at level 20). Resetting the tree is free and allowed any time outside a run, in the skill window. It refunds every point, clears modifier choices, keeps the basic set at rank 1, and takes skills no longer learned off the skillbar. It doesn't undo the advanced branch.
12. **Advanced branches.** At level 10 the skill window offers the two Warrior branches. The choice is final for the character (the dev console can change it for testing). The identities are placeholders until SR decides (design.md: "names and identities to be decided"): branch A, guard and control (shield skills, pull-ins, super armor); branch B, fast blade (quick multi-hit sword skills). Both keep sword and shield in M5: a weapon style change needs new models and animations, so it waits. Each branch adds 3 skills and 1 ultimate to the tree.
13. **Wrath.**
    - Before the advanced class, the gauge is hidden and doesn't fill (design.md: "Wrath unlocks with the advanced class").
    - It fills by damage dealt (landed hits that take HP, the training dummy included) and damage taken (HP lost), each at a data rate per point. Blocked and perfect-guarded hits fill nothing.
    - It carries from room to room, empties on death, and starts empty at the start of a run.
    - When full, it enables the branch's ultimate, a skill on the skillbar (no new key; design.md's control table has none). Firing it empties the gauge; it costs no MP and has no cooldown of its own. design.md says "an ultimate skill / empowered state": M5 builds the ultimate skill only (open question).
14. **EXP and levels.**
    - The overall grade scales the end-of-dungeon EXP (design.md): a cleared run gives the dungeon's base EXP (data) times the grade's multiplier (`GradeReward.ExpMultiplier`). A failed run gives none. Enemies give no EXP of their own in M5 (open question).
    - The EXP needed per level up to 20 is data. At level 20, EXP stops counting.
    - Levels give skill points only. HP, MP and damage don't grow with level (design.md: no stat nodes; gear comes in M6).
15. **Test room trainer.** Release builds have no dev console and nothing is saved, so the test room gets a placeholder trainer panel (set level 1, 10 or 20, reset the character). It ships in the Windows zip until saving and the town exist, like the dodge overlay and the practice hazard (#52, M2.3).
16. **Skillbar.**
    - A skill sits in at most one slot. Slots start empty; sequence skills don't need one.
    - A slot is filled in the skill window by selecting a learned skill and pressing 1 to 9. There is no drag and drop in M5. A slot can be cleared there.
    - The HUD shows each slot's key and a placeholder short name. A slot dims only while its skill is on cooldown, while MP is short, or (for an ultimate) while Wrath isn't full. A cooldown fill shows the time left. There is no cancel-window display (design.md).
17. **Self effects.** The defensive skill's guard window blocks frontal hits like the Guard (Q), with no perfect guard, and orange attacks break it. Super armor ticks let hits land and deal damage but cause no flinch or knockback on the player. Both are data per skill.
18. **Placeholders only.** Skills have no animation assets: primitives, colour flashes and the greybox kit. Skill names, descriptions, branch names and UI labels are placeholder text, recorded in `PROVENANCE.md`.

## Rules for every M5 task

- **M3 and M4 rules still hold:** the clocks (each character's gameplay tick, the world tick for the resolver), scenarios keyed off observed state, the authority boundary (ADR 0004: hitboxes claim, the resolver decides), tunables in data with sanitizing, and activations ended in `_ExitTree`.
- **Engine-free first.** Skill data, matching, MP, cooldowns, the skillbar, the tree, Wrath, EXP and levels live in `Ashgate.Combat`, with unit tests. Godot code is data resources, hitboxes, HUD, panels and glue. The servers (M8) will run the engine-free parts.
- **Co-op ready.** Progress, MP, cooldowns and Wrath are per player. Code that picks or counts players takes a list of players.
- **The launcher keeps working.** M5.2c moves it into the skill data. Every `launcher_*`, `launch_*` and slam scenario keeps its intent; a changed number (MP cost) is stated in the PR.
- **Test room stays.** The training dummy, sparring post, practice strip and dungeon archway keep working, and their scenarios keep their intent.

## Not in M5

- Saving progress (M7). Progress resets when the game quits.
- Runes and the rune board (M6.5).
- Weapon style changes for the advanced branches (needs models and animations).
- Other classes and their movement skills (only the Warrior is in the slice).
- EXP from enemy kills (assumption 14), consumables and quick slots.
- A Wrath empowered state (assumption 13).
- Red damage numbers over the player: M4 working assumption 1 chose the HUD HP bar instead; the M3.3b question on #52 stays open.
- The HUD cooldown list (design.md backlog).
- Skill animation assets.

## Dependency graph

```
Start together:   M5.1a   M5.1b   M5.1c   M5.6a   M5.7a

M5.1a                          ──► M5.2a, M5.4a
M5.1a + M5.1b                  ──► M5.3a
M5.1a + M5.1b + M5.1c + M5.2a  ──► M5.2b
M5.2b                          ──► M5.2d
M5.2b + M5.2d                  ──► M5.2c
M5.2c + M5.3a                  ──► M5.3b
M5.3b + M5.4a                  ──► M5.5a
M5.5a                          ──► M5.4b, M5.8
M5.4b + M5.7a                  ──► M5.7b
M5.4b + M5.7b                  ──► M5.5b
M5.5b + M5.6a                  ──► M5.6b
```

How the graph runs:
- The first chat is engine-free. M5.1a, M5.1b, M5.1c, M5.6a and M5.7a start together; M5.2a and M5.4a follow M5.1a, and M5.3a follows M5.1a and M5.1b. The motor work (M5.2b, then M5.2d) needs the data, MP and cooldowns, the hit effects and the matcher.
- The second chat starts with M5.2c, which puts skills into the game and moves the launcher into skill data. The skillbar (M5.3b) follows, then the Warrior's base skills (M5.5a), which write the first real tree. The skill window (M5.4b) and the shield charge (M5.8) build on that tree. EXP in the game (M5.7b) needs the window to show the points it gives; the branches (M5.5b) need level 10 and the window; Wrath in the game (M5.6b) needs a branch.

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines):
- M5.1b and M5.1c: `AttackSpec` and `HitReaction` (cooldown data vs launch height and pull fields), if M5.1b touches them.
- M5.2b and M5.2d: `CharacterMotor` and `MotorInput` (the skill state vs long presses). M5.2d starts after M5.2b, so it builds on it.
- M5.5a and M5.8: the Warrior tree file and `config/skills/` (base skills vs the shield charge).
- M5.4b and M5.7b: the skill window (unlock and rank vs the points level-ups give).
- M5.3b, M5.6b and M5.7b: the HUD (skillbar and MP bar vs the Wrath gauge vs the level and EXP bar).
- M5.7b and M4.5c (if M4.5c is still open): `RunResultsPanel`, `DungeonRun` and the results scenarios.
- M5.2c and M4.5c (if M4.5c is still open): `PlayerController` and the player scene.

## M5.1a: Skill data format (engine-free)

Depends on: none  
Gate: none

The data every skill is made of, in `Ashgate.Combat`.

- **`SkillData`:** id, class, tree section (base, branch A, branch B), whether it is a basic-set, movement or ultimate skill, an optional sequence (`InputSequence`, plus a long-press flag on its step) and where it can start (ground, air, both; assumption 4), MP cost, cooldown ticks, and frame data reused from `AttackData` (startup, active, recovery, chain window into basic attacks, cancel window, what cancels it, lunge, move and turn factors).
- **Hits:** one or more hits, each with its own active tick window, hitbox, damage, kind (basic, launcher, slam), reaction (hit-stop, knockback), guard break, poise and break damage, and M5.1c's launch height factor and pull-in. Each hit opens its own activation, so a later hit can hit the same target again.
- **Self effects** (assumption 17): guard window, super armor window, invulnerable window.
- **Ranks and modifiers** (assumption 10): max rank, per-rank changes (damage, cooldown, extra hits), milestone ranks with two modifiers each. `Resolve(rank, modifiers)` gives the resolved skill, with one attack id per hit for that rank and modifier set.
- **Learned skill:** id, rank and chosen modifiers, the record the tree (M5.4a), the skillbar (M5.3a) and the player use.
- Sanitizing like `AttackData`: bad values back to defaults with one line each; hit windows inside the skill's ticks; modifiers only at milestone ranks.

Acceptance (unit tests):
- Resolving each rank changes exactly the data that rank names; a modifier changes exactly its fields; ranks above max or modifiers at non-milestone ranks are refused.
- Attack ids are unique per skill, rank, modifier and hit, and stable (the same input gives the same ids).
- Sanitizing.

## M5.1b: MP and cooldowns (engine-free)

Depends on: none  
Gate: none

- **MP pool** (assumption 6): max, current, regen per tick from a per-second rate, spend (all or nothing), refill. Tuning record with sanitizing.
- **Cooldowns** (assumption 7): per skill id, set when a skill starts, counted down on the owner's gameplay tick, readable as ticks left and as a fraction for the HUD.
- **Can fire:** one check that says whether a skill can start now: learned, off cooldown, enough MP (or a full Wrath gauge for an ultimate, read as an input until M5.6a), and the skill's ground or air rule. It returns the reason when it can't (the HUD dims on cooldown, MP short and Wrath not full).

Acceptance (unit tests):
- Regen reaches max and stops; a spend larger than current MP spends nothing; refill.
- A cooldown set on tick T is ready again on tick T + cooldown exactly, and doesn't count while the owner's clock is held (hit-stop).
- Can fire: each refusal reason on its own, and the order when several apply.
- Sanitizing.

## M5.1c: Hit effects for skills (engine-free)

Depends on: none  
Gate: none

The two modifier effects design.md names ("launches higher", "pulls enemies in") need attack data the resolver carries to the target.

- **Launch height factor** on `AttackSpec` (default 1): a launcher hit launches the target to its launch height times the factor, capped by `TargetTuning.MaxLaunchHeight`. Launch resistance (M4.1d) still applies.
- **Pull-in** on the hit reaction: the knockback moves the target toward the attacker, stopping a data distance in front of it, instead of pushing it away. The freeze budget and the "a staggered target isn't knocked back" rule still apply.
- The resolver keeps both within fixed limits, like `HitReaction.Clamped`, whatever a client registers (ADR 0004). ADR 0004 gets a line for the two fields.

Acceptance (unit tests):
- A launcher hit with factor 1.5 peaks at 1.5 times the target's launch height; a factor above the cap is clamped; a resisting target doesn't launch.
- A pull-in hit ends the target at the stop distance in front of the attacker, never behind it, and a target already closer than the stop distance doesn't move away.
- Existing launch and knockback tests pass unchanged.

## M5.2a: Skill input matching (engine-free)

Depends on: M5.1a  
Gate: none

Turns presses into "start skill X" for the motor.

- **Sequence skills:** a matcher built from the learned skills' sequences, with the ground or air rule as part of the match (assumption 4). It fires through `SequenceMatcher.TryFire` with the M5.1b can-fire check, so a skill that can't fire leaves the presses to fall back to basic attacks (assumption 8).
- **Skill keys:** a `Skill` press for slot N fires the skill in that slot (M5.3a gives the slot contents as an input here), with the same can-fire check, buffered for 18 ticks. It never falls back to anything.
- **Long-press steps** (assumption 5): a sequence step can require its button held for the threshold. The matcher reports "this press may become skill X if still held at tick T", for M5.2d.
- Firing from the sequence or the key gives the same resolved skill, cost and cooldown (design.md).

Acceptance (unit tests):
- `S+L` on the ground fires the launch skill; in the air it doesn't (the slam stays the motor's). `S+R` fires the defensive skill. A skill on cooldown or short of MP doesn't fire, and its presses stay for the basic attack.
- A key press for a slot fires its skill; an empty slot or a skill that can't fire does nothing; a key press older than 18 ticks is gone.
- A long-press step reports its candidate on the press and doesn't fire on a tap.
- Two learned skills with the same sequence are refused, as today.

## M5.3a: Skillbar rules (engine-free)

Depends on: M5.1a, M5.1b  
Gate: none

- 9 slots (assumption 16). A slot holds a learned skill, sequence or not; a skill sits in at most one slot (assigning it elsewhere moves it). Slots can be cleared.
- Unlearning a skill (a tree reset) clears its slot.
- Each slot's state for the HUD: empty, ready, cooling down (fraction left), MP short, Wrath not full; from M5.1b's can-fire reasons.

Acceptance (unit tests):
- Assign, move, clear; a skill can't be in two slots; an unlearned skill can't be assigned and is cleared on unlearn.
- Slot states for each can-fire reason.

## M5.4a: Skill tree rules (engine-free)

Depends on: M5.1a  
Gate: none

- **Tree data per class:** the skills in each section (base, branch A, branch B), each with a required level and an optional prerequisite (another skill at a rank). Only skills: the data has no stat nodes, and sanitizing refuses any entry that isn't a skill (design.md: "No character stat nodes, anywhere").
- **Points:** available points = points earned (an input from the level, M5.7a) minus points spent.
- **Actions:** unlock (rank 1), rank up, pick one of two modifiers at a milestone rank (a milestone rank can't be passed without a pick), reset (assumption 11), and choosing the advanced branch at level 10 (assumption 12), which makes that branch's section learnable and the other one never.
- The basic set starts learned at rank 1 (assumption 2).

Acceptance (unit tests):
- Unlock and rank up spend one point each and are refused without points, below the required level, without the prerequisite, above max rank, or in a branch not chosen.
- A milestone rank needs its modifier pick before the next rank; the pick is one of its two.
- Reset refunds every point, clears picks, keeps the basic set at rank 1 and the branch, and is refused during a run (a "run active" input).
- The branch can be chosen once, only from level 10.
- Sanitizing, including a stat-node entry refused.

## M5.6a: Wrath gauge (engine-free)

Depends on: none  
Gate: none

- The gauge (assumption 13): max, current, locked until the advanced class, fill per point of damage dealt and per point of HP lost (data), full, empty on use, on death and at run start.
- Tuning record with sanitizing.

Acceptance (unit tests):
- Locked: nothing fills. Unlocked: fills from dealt and taken damage at their rates, stops at max, reports full on the exact hit that fills it.
- Using it empties it and is refused when not full. Death and run start empty it.
- Blocked or perfect-guarded hits (0 damage dealt or taken) fill nothing.
- Sanitizing.

## M5.7a: EXP and levels (engine-free)

Depends on: none  
Gate: none

- **Curve:** EXP needed for each level from 2 to 20 (data, increasing). Level cap 20 (design.md).
- **Gaining EXP:** adding EXP raises the level as many times as it covers, keeps the remainder, and stops counting at the cap (assumption 14).
- **Run EXP:** a cleared run gives the dungeon's base EXP times the overall grade's multiplier (from `GradeTuning`); a failed run gives 0.
- **Skill points earned** per level (assumption 11), the input M5.4a reads.
- Tuning with sanitizing (a curve that doesn't increase falls back to the default).

Acceptance (unit tests):
- EXP across several levels at once; exact thresholds; the cap.
- Run EXP for each grade and for a failed run.
- Points earned at levels 1, 2, 10 and 20.
- Sanitizing.

## M5.2b: Skills in the motor (engine-free)

Depends on: M5.1a, M5.1b, M5.1c, M5.2a  
Gate: none

`CharacterMotor` runs skills the way it runs attacks today.

- **Skill state:** a started skill runs its frame data in the attack state (`AttackChain` gets a skill mode, as it has a launcher mode today), pays its MP and starts its cooldown on its first tick (assumption 7), and reports which hit windows are live, for the hitboxes.
- **Cancels** (assumption 9): skills start from free, and out of basic attacks inside their cancel windows (`AttackCancels.Launcher` becomes `Skill`); a skill cancels into another skill inside its own cancel window; dodge and guard cancel per its data; its chain window can lead into L1, as the launcher's does today.
- **Self effects:** the guard window makes the player block frontal hits like the Guard without a perfect guard; super armor makes landed hits flinch-free and knockback-free; the invulnerable window works like the dodge's.
- **The launcher becomes the first skill:** the motor's launcher path runs through the skill path with today's data (cooldown 120, chain window), and `LauncherCooldownLeft` and `CanLaunch` read the skill's cooldown. The slam stays a basic move (assumption 4).
- `MotorEvents` gets `SkillStarted` (with the skill id readable), and `LauncherStarted` still fires for the launch skill.

Acceptance (unit tests):
- A skill starts from free and from a basic attack's cancel window, not outside it; it pays MP and starts its cooldown on its first tick; it can't start without MP or on cooldown, and then the click falls back to L1 for a sequence.
- A skill cancels into a second skill inside its cancel window, not outside it and not into a skill on cooldown.
- The guard window blocks a frontal hit and not one from behind; an orange hit breaks it. Super armor: a landed hit deals damage with no flinch.
- Every existing launcher, slam and chain motor test passes unchanged (the launcher's numbers come from the skill data).

## M5.2d: Long presses (engine-free)

Depends on: M5.2b  
Gate: none

Start-then-cancel (assumption 5) in `CharacterMotor`.

- `MotorInput` carries the held state of LMB, Shift and the held direction.
- A press that started L1 (or a forward dodge) becomes the long-press skill on the tick the threshold passes, if the button (and the direction) is still held and the skill can fire then; the started attack or dodge is cut short on that tick.
- Released before the threshold, nothing changes. Held, but the skill can't fire (not learned, cooldown, MP), nothing changes either.
- The threshold is data (default 12 ticks).

Acceptance (unit tests):
- LMB tapped with A held: a plain L1. LMB held with A held past the threshold: L1, then the side swing to the left on exactly the threshold tick. D: to the right. No direction: plain L1, then the chain as today.
- Shift and W held past the threshold with the charge learned: the dodge becomes the charge on that tick; unlearned, the dodge runs its full length (design.md).
- A held press on cooldown or short of MP doesn't cancel.
- The dodge's and chain's existing tests pass unchanged.

## M5.2c: Skills in the game

Depends on: M5.2b, M5.2d  
Gate: none

- **Skill data resources:** a `SkillData` resource mirroring M5.1a (`scripts/Skills/`), with files in `config/skills/`. The launcher moves from `config/warrior_attacks.tres` into `config/skills/warrior_launcher.tres`, keeping its frame data and cooldown, with an MP cost (data).
- **Session progress holder** (assumption 1): learned skills, ranks, picks and the skillbar per player id, surviving the scene switch; reset to defaults at boot.
- **Player:** `PlayerController` builds hitboxes for the learned skills' resolved hits, registers their specs, and rebuilds them when a rank or pick changes. It owns MP and cooldowns, refills MP on a revive and on entering a boss room, and feeds held LMB and Shift into the motor.
- **MP bar** under the HP bar (placeholder look, `PROVENANCE.md`).
- **Dev console** (debug builds): `learn <skill> [rank]`, `forget <skill>`, `mp [value]`.

Acceptance:
- Scenario: `S+LMB` with the launcher ready fires it, spends its MP and starts its cooldown; pressed again on cooldown it falls back to L1; with MP short it falls back to L1 too.
- Scenario: MP regenerates to full at the data rate (within a tick), and refills on a revive.
- Scenario: learned progress survives walking through the archway into the dungeon and back.
- Every `launcher_*`, `launch_*` and slam scenario passes with its intent kept.

## M5.3b: Skillbar in the game

Depends on: M5.2c, M5.3a  
Gate: none

- Keys 1 to 9 fire the slot's skill through M5.2a (`CommandKind.Skill` presses are finally consumed).
- **Skillbar HUD** (autoload, bottom centre, placeholder look): 9 slots with key and short name; dims only for cooldown, MP short or Wrath not full, with a cooldown fill (assumption 16). No cancel-window display.
- Dev console: `bind <slot> <skill>`, `unbind <slot>`.

Acceptance:
- Scenario: a skill bound to slot 3 fires on key 3 with the same attack id, MP cost and cooldown as from its sequence (the launcher bound to a key); its slot dims during the cooldown and clears on the exact tick it ends.
- Scenario: with MP below the cost, the slot dims and the key does nothing; it lights again as MP regenerates past the cost.
- Scenario: a key pressed during an L1 fires the skill inside L1's cancel window, not before; a key press older than 18 ticks doesn't fire.
- Scenario: keys are ignored while the Esc menu or the dev console is open (the input gate).
- Screenshot of the skillbar with a slot cooling down.

## M5.5a: Warrior base skills

Depends on: M5.3b, M5.4a  
Gate: none (judged at the release playtest)

The Warrior's base section of the tree, as data (placeholder names, `PROVENANCE.md`).

- **Basic set** (design.md, Skills): the launch skill (`S+LMB`, M5.2c's launcher), a defensive skill (`S+RMB`: a shield strike with a guard window over its startup, short range, big knockback) and the side swing (`A/D + long LMB`: a wide arc toward the held side).
- **At least four sequence-less base skills**, each with its own job: a gap closer (a lunge with a hit), a multi-hit area skill (more hits by rank), a pull-in skill (pulls enemies in front together, M5.1c), and a second launching skill with a longer cooldown. Each has ranks and two milestone modifier pairs, at least one of them "launches higher" or "pulls enemies in" (design.md's examples).
- `config/skills/warrior_tree.tres`: the base section with required levels and prerequisites. The shield charge's slot in it is M5.8's.
- Ground skills that should keep a juggle going reach a target at launch height, checked like the basic attacks are (`LaunchReach`).

Acceptance:
- Scenario per skill on the training dummy: it fires (sequence or key), deals its data damage per hit, and its effect shows (the launcher launches, the pull-in moves the dummy toward the player, the multi-hit lands its hit count).
- Scenario: the defensive skill blocks a red sparring swing from the front during its guard window and is hit from behind.
- Scenario: the side swing fires from a held LMB with A held and hits a dummy on the left; a tap with A held is a plain L1.
- Scenario: skill into skill inside the cancel window; a basic chain into a skill inside L2's cancel window.
- Screenshots of two skills mid-hit.

## M5.4b: Skill window

Depends on: M5.5a  
Gate: none

- The skill window on K (the existing `skills` action), a `GatedPanel` with the cursor shown: the class's tree by section, each skill's rank, cost, cooldown, MP and description (placeholders), available points, and unlock, rank-up, modifier pick and reset buttons (assumptions 10 and 11). Branch sections show as locked until M5.5b.
- Selecting a learned skill and pressing 1 to 9 puts it in that slot; a clear button empties a slot (assumption 16).
- Changes apply at once: the player's hitboxes and the skillbar update (M5.2c).
- Reset is refused (button disabled) during a run.

Acceptance:
- Scenario: with points given through code, unlocking a skill and raising it to a milestone rank asks for a modifier, and the picked modifier changes the skill's hits (its attack id in a landed hit event).
- Scenario: assigning a skill to slot 5 from the window; key 5 fires it after the window closes.
- Scenario: reset refunds the points and clears the skill's slot; in a dungeon run, reset is disabled.
- Scenario: Esc over the open window closes it first, then opens the menu; gameplay input is blocked while it is open.
- Screenshot of the window.

## M5.7b: EXP and levels in the game

Depends on: M5.4b, M5.7a  
Gate: none

- A cleared run adds its EXP (M5.7a) to the player's progress when the results screen opens. The results screen shows the EXP gained and the new level instead of the multiplier alone.
- **Level HUD:** level and an EXP bar (placeholder look). A level-up shows a short placeholder notice.
- The skill window shows the points earned from the level.
- **Test room trainer** (assumption 15): a placeholder object in the test room that opens a panel with "level 1", "level 10", "level 20" and "reset character". It ships in release builds.
- Dev console: `level <n>`, `exp <amount>`.

Acceptance:
- Scenario: a cleared scripted run with a known grade gives base EXP times that grade's multiplier, and the results screen shows it; a failed run gives none.
- Scenario: EXP that crosses two levels raises the level twice and gives two points.
- Scenario: the trainer sets level 10 and the skill window then shows the points for level 10; "reset character" goes back to level 1 with the basic set only.
- If M4.5c is merged, the run scenarios use its finishing step for the final room.

## M5.8: Warrior movement skill (shield charge)

Depends on: M5.5a  
Gate: none (judged at the release playtest)

design.md, Combat and Classes: each class has its own movement skill; the Warrior's is the shield charge on a long W+Shift press, firing only once learned.

- The shield charge as skill data: a fast forward charge over a data distance, with super armor, that knocks enemies in its path aside, with a cooldown and MP cost. Learned in the base section of the Warrior tree.
- Start-then-cancel from the forward dodge (M5.2d). Unlearned, a long W+Shift press is a normal forward dodge.
- The movement skill is marked as such in the data, so later classes (the shaman's teleport, design.md) add theirs the same way.

Acceptance:
- Scenario: unlearned, holding W+Shift gives a normal forward dodge of its full length.
- Scenario: learned, holding W+Shift past the threshold turns the dodge into the charge on that tick; it covers its distance (within a tolerance), hits an enemy in its path once and isn't flinched by a sparring swing during it.
- Scenario: a tap of W+Shift with the charge learned is a normal dodge; on cooldown, a long press is a normal dodge.
- The `dodge_*` scenarios pass with their intent kept.

## M5.5b: Advanced branches

Depends on: M5.4b, M5.7b  
Gate: none (judged at the release playtest)

- At level 10 the skill window offers the two Warrior branches (assumption 12, placeholder names and identities): A, guard and control; B, fast blade. The choice is confirmed in the window and is final (dev console `branch <a|b>` changes it in debug builds).
- Each branch adds 3 skills to the tree, with ranks and modifier pairs, required levels from 10. Their ultimates are M5.6b's.

Acceptance:
- Scenario: below level 10 the branch choice is disabled; at level 10 choosing branch A unlocks its section, and branch B's stays locked.
- Scenario per branch skill on the training dummy, as in M5.5a.
- Scenario: a tree reset keeps the branch.
- Screenshot of the window with a branch chosen.

## M5.6b: Wrath and the ultimates

Depends on: M5.5b, M5.6a  
Gate: SR playtest

- **Wrath gauge** in the game (assumption 13): hidden before the branch, then shown on the HUD (placeholder look), filled from the player's landed hits and HP lost, emptied on death and at run start.
- **One ultimate per branch** (placeholder names): a big skill on the skillbar that needs a full gauge and empties it. Branch A: a wide area hit that pulls enemies in and launches them. Branch B: a long multi-hit flurry with super armor.
- Dev console: `wrath [full|empty]`.

Acceptance:
- Scenario: before the branch, hits fill nothing and the gauge is hidden. After it, hits on the dummy fill it at the data rate, and taking a sparring hit fills it by the HP lost.
- Scenario: the ultimate's slot dims until the gauge is full; with it full the key fires the ultimate, which empties the gauge.
- Scenario: dying empties the gauge; entering a run starts it empty.
- Screenshots of the full gauge and each ultimate mid-hit.
- Playtest note in the PR: how fast the gauge fills in a normal room, and how the ultimates feel.
