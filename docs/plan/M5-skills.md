# M5: Skills

Goal: the Warrior has skills. The basic set fires from its input sequences (`S+LMB` launch, `S+RMB` defensive, `A/D + long LMB` side swing), every other skill from the skillbar's keys 1 to 9, and both ways cost MP and start a cooldown. Skills cancel out of basic attack chains and into each other. The player earns EXP from dungeon runs, levels up to 20, spends skill points in a skill tree (unlock, rank up, pick a modifier at milestone ranks), chooses one of two advanced branches at level 10, and from then on fills a Wrath gauge that powers an ultimate. The Warrior's movement skill is the shield charge. See design.md, sections Combat (resources, shield charge, Wrath), Skills, Skill tree, Leveling and Classes.

Refined in task M5.0 against what M2 to M4 built (`docs/progress.md`, the M2.1 "for M5" notes, the M3 notes on the launcher, and the code in `src/Ashgate.Combat` and `scripts/`), then revised after plan-reviewer and designer review on #159. Tasks too big for one chat are split, engine-free part first, as M4 did:
- the outline's M5.1 into M5.1a/b/c (M5.1b is new: MP and cooldowns; M5.1c is new: the hit effects skills need, launch height, pull-in and knock-aside);
- M5.2 into M5.2a/b/c/d (matching, the motor, the game, and long presses);
- M5.3 into M5.3a/b, M5.4 into M5.4a/b, M5.5 into M5.5a/b, M5.6 into M5.6a/b, M5.7 into M5.7a/b;
- M5.8 (per-class movement skill) stays one task; split during the run into M5.8 (the charge) and M5.8b (the run and its blasts).

## What M2 to M4 already built (checked in the code)

- **Input:** `CommandTranslator` already turns keys 1 to 9 into `CommandKind.Skill` commands with their slot (`InputCommand.Slot`), and they reach the `InputBuffer`, but nothing consumes them. `InputSequence` and `SequenceMatcher` (M2.1) parse and match sequences such as `S+L` with camera-relative directions; `TryFire` takes a `canFire` check (cooldown, MP) and leaves the presses to fall back to basic attacks when nothing can fire. Sequence steps don't know air state or long presses yet (M2.1 "for M5" note).
- **The launcher is a stand-in skill:** `S+LMB` on the ground starts `AttackChainTuning.Launcher` through `BufferedLaunchActions` (its sequence is the constant `BufferedLaunchActions.Sequence`), with `LauncherCooldownTicks` (120) counted on the player's gameplay clock in `CharacterMotor.LauncherCooldownLeft`. `AttackCancels.Launcher` lets it cut basic attacks short in their cancel windows. When it is on cooldown, `S+LMB` falls back to L1. `S+LMB` in the air is the air slam, which shares the sequence constant (M3.4b note).
- **No MP, no Wrath, no EXP, no levels.** The results screen (M4.6c) shows the grade's EXP multiplier and chest count only (`GradeReward`, `config/dungeon_grades.tres`).
- **Hits:** every attack is an `AttackSpec` the resolver holds by id (ADR 0004: one id stands for one set of data). Launch height is target data (`TargetTuning.LaunchHeight`), not attack data, and knockback always pushes away. Per-character scaling must stay out of `AttackSpec` (M3.2c note).
- **Data checks read one file:** `SoloFreezeDensityTests.cs` (the freeze budget's densest solo string) and `MidBossDataTests.cs` read only `config/warrior_attacks.tres`.
- **Dropped presses:** the motor drops buffered presses while floored or dead (`DropPresses`, `BufferedMotorActions.DropAll`), drops clicks while guarding and when a dodge starts, and the input gate drops presses while a panel is open.
- **The player node is per scene.** `PlayerController` is rebuilt when the game switches between the test room and the dungeon; run state survives because it lives in the static `RunState`.
- **UI:** panels derive from `GatedPanel` and own the stacked input gate (M4.6d). `HpHud` is an autoload. The dev console (M2.4, debug builds only) has `teleport`, `god`, `timescale`, `spawn_dummy`, `spawn_enemy`, `kill_all` and `hitboxes`; release builds compile it out.
- **Scenarios** (`scripts/Scenarios/`, run by `tools/run-scenarios.sh`) cover the launcher (`launcher_*`, `launch_*`), the slam, chains, dodges and guard. Every M5 task that touches the game adds scenarios; engine-free tasks add unit tests.

## How gates work in M5 (SR decision, 2026-12-12)

The M3 and M4 rule carries over (SR decided it for M3, M4 and M5). The `Gate: SR playtest` line still marks the task whose feel SR has to judge: M5.6b (Wrath and the ultimates). During M5 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions don't block either: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and the question goes to the pinned Decisions for SR issue (#52) for SR to answer at the end. No M5 task waits for an SR answer: the branch identities too are a working assumption (12), kept in data so a "no" only means swapping skill data in a follow-up task.

## Chat split

M5 has 27 tasks (M5.5d split from M5.5a, M5.8b from M5.8 and M5.5e from M5.5b during the run), so it runs in three orchestrator chats, one after another, never at the same time:
1. **First chat** (engine-free, except the M5.9 and M5.9b Godot fixes): M5.1c, M5.1a, M5.1b, M5.2a, M5.3a, M5.4a, M5.6a, M5.7a, M5.2b, M5.2d, M5.9 and M5.9b. It stops when all twelve are merged and `dev` CI is green.
2. **Second chat:** M5.2c and M5.3b (both merged), then M5.1d, M5.2e, M5.2f, M5.5a, M5.5d, M5.4b, M5.7b, M5.8 and M5.8b.
3. **Third chat:** M5.5b, M5.5c, M5.5e and M5.6b, then the milestone summary docs PR and the release PR `Release M5: Skills`.

SR answered every M5 working assumption and question on 2026-12-13 (in chat and on #52); the answers are inline below. M5.1d, M5.2e, M5.2f and M5.5c were added for them.

No task of a later chat is needed by a task of an earlier one.

M5.9 (fix the shape RID leak at exit, #172) was added during the run, after the CI flake on #171. It runs in the first chat, next to M5.2b, so the scenarios are reliable before M5.2c adds more physics queries. M5.9b (#177) followed when `dev` went red on `run_failed_panel`; it comes before any other task.

**M4.5c (final boss, #114) is not merged into `dev` yet.** No M5 task depends on it. M5.7b ends dungeon runs in its scenarios; if M4.5c is merged by then, it uses M4.5c's finishing step for the final room (see the M4.6c hand-off in `progress.md`), otherwise the current stand-in.

## Working assumptions (SR answered them all on 2026-12-13)

design.md didn't decide these. SR's answers are inline; where an answer changed the plan, design.md and the tasks below follow the answer. Smaller details SR didn't decide are marked "working assumption" and go to #52 as before. They go to the Decisions for SR issue (#52), phrased so "yes" accepts them. Numbers marked "estimate" are unmeasured; the tasks' data checks and the release playtest settle them.

1. **Progress lasts for the session only.** Level, EXP, skill points, learned skills and ranks, modifier choices, the advanced branch and the skillbar layout live in memory until the game quits (saving is M7: "clients never write progress"). They are held outside the player node, in a session holder keyed by player id (like `RunState`), so they survive the switch between the test room and the dungeon. Every scenario starts from the defaults (level 1, basic set only) and sets what it needs through code. **SR answer (2026-12-13): yes.** Until the M7 backend; playtests use the dev console.
2. **The basic set is known from level 1.** The three basic-set skills (`S+LMB` launch, `S+RMB` defensive, `A/D + long LMB` side swing) start learned at rank 1; skill points raise their rank. Every other skill, the movement skill included (design.md: the shield charge fires "only if the character has learned that skill"), needs points. **SR answer (2026-12-13): yes**, and every other skill also needs a minimum character level before points can go into it (`SkillTreeEntry.RequiredLevel`); the shield charge needs level 5 (M5.8).
3. **Sequences in M5 are single steps.** Only the basic set has sequences (design.md), and each is one step with a direction (and a long press for the side swing), so no equipped sequence is the start of another. The M2.1 "short sequence that starts a longer one" question on #52 doesn't arise in M5; the matcher keeps refusing two skills with the same sequence. **SR answer (2026-12-13): yes.** This also settles the M2.1 question on #52.
4. **Air state.** Each skill says where it can start: on the ground, in the air, or both. `S+LMB` in the air stays the air slam, a basic move (no MP, no cooldown, once per airtime, as M3.4b built it), so the launch skill is ground only. **SR answer (2026-12-13): yes.** An air launcher could later be its own skillbar skill (an idea, not planned).
5. **Long presses: start, then cancel** (M3 working assumption 1). A press starts what it does today at once. If the button is still held when a long-press threshold passes, it cancels into the special, if that skill is learned and can fire; otherwise nothing changes. **SR answer (2026-12-13): yes.** The 18-tick threshold is tuned at the playtest.
   - The threshold is data, default 18 ticks (0.3 s, an estimate). That falls inside L1's cancel window (ticks 9 to 23) and before the dodge ends (tick 24). A hold of 17 ticks is a plain press.
   - It counts the cut-short action's own ticks from its first tick, on the player's gameplay clock, so hit-stop doesn't count.
   - The direction must be held both on the press and on the threshold tick. It is read from the camera-relative direction (`Direction`, so a W+D diagonal counts as W), never from raw keys.
   - Side swing: only an L1 that starts a new chain (from free, or out of the launcher's or down attack's chain window) qualifies; L2, L3, RMB steps and aerial attacks don't. LMB held past the threshold with A or D held, on the press and at the threshold, cancels L1 into the side swing toward that side.
   - Shield charge (M5.8): ground only. The forward dodge starts on the Shift press with W held, or becomes forward when W follows Shift inside the dodge's `DirectionLenienceTicks` (today's rule); the count starts on the dodge's first tick either way. Shift and W still held at the threshold cancel the dodge into the charge, along the dodge's direction. Unlearned, it stays a normal forward dodge (design.md).
   - ~~The same skills from a skillbar key: the side swing fires toward the held A or D, and with neither held it doesn't fire. The shield charge goes along the camera's forward.~~ **SR answer (2026-12-13, question 9):** the side swing can't be put in a skillbar slot (it needs a side and is a normal swing to one side). A skill with phases fired from a key starts its first phase; holding a relevant key continues it, and without one it stops after that phase. The shield charge goes along the camera's forward.
6. **MP.** Max MP is data (default 100), and MP regenerates at a data rate (default 5 per second, estimate) in and out of combat. There are no MP items (consumables aren't scheduled). MP refills on a revive and on entering a boss room, like HP (data flags). A skill pays its MP when it starts; a skill that can't pay doesn't start. An MP bar sits under the HP bar. **SR answer (#52):** equipped items can add to max MP (M6), and ranking up lowers a skill's MP cost and cooldown (M5.1d).
7. **Cooldowns** start when the skill starts and count on the player's gameplay clock, so hit-stop pauses them, as the launcher's does today. A skill cut short keeps its cooldown and its cost. **SR answer (2026-12-13): yes.** The cooldown starts and the MP is taken when the skill fires; a cancelled or knocked skill loses its cost. A press waiting in the buffer pays when it fires (working assumption).
8. **Buffer and fallback** (design.md, Skills: "Short input buffer (~0.3 s)"). **SR answer (#52): no fallback.** A skill that can't fire does nothing, from a sequence or a key; the fallback bullets below are struck and M5.2f removes the fallback M5.2a to M5.3b built (design.md, Skills).
   - Skill input stays buffered for 18 ticks (data): a sequence's last click and a skillbar key press both count for a skill while at most 18 ticks old. Today's launcher uses the 9-tick click buffer; M5.2b moves it to 18.
   - ~~A sequence whose skill is on cooldown or short of MP falls back to basic attacks, as `S+LMB` already falls back to L1. The click then waits like any click (9 ticks).~~
   - ~~A skillbar key whose skill is on cooldown or short of MP falls back to a basic attack too: the press counts as an LMB click from that tick.~~
   - An empty slot, a skill that can't start for another reason (wrong ground or air state, a side swing with no A or D held), and an ultimate without a full Wrath gauge do nothing.
9. **Cancels.** Skills cancel out of basic attacks inside their cancel windows (the `Launcher` cancel flag becomes a general `Skill` flag; the shipped basic attacks keep their windows). A skill can cancel into another skill inside its own cancel window, per its data (design.md), never into itself. A dodge or guard cancels a skill as its data allows, as for attacks. **SR answer (#52):** decided per skill: some skills can be cancelled and some must finish. Basic attacks can cancel skills and skills can cancel basic attacks, each as the skill's data allows (design.md, Skills; M5.2f).
10. **Ranks and modifiers.**
    - Each rank costs 1 point. Max rank is data per skill (default 5). A rank changes damage, cooldown, MP cost or adds a hit (design.md), all data per rank.
    - Milestone ranks are data (default ranks 3 and 5). Each offers two modifiers, and the player picks one. A modifier changes the skill in a closed set of ways (damage, hit count, launch height, pull-in, cooldown, MP cost, hitbox size, lunge).
    - ~~Each rank-and-modifier combination is its own attack id (for example `warrior.lunge.r3.pull`).~~ **SR decision, 2026-12-13** (answer on #52 and in chat): each skill has base data per rank (damage, MP cost, cooldown); when the skill starts, the rank's data, the modifier picks and the equipped items' effects give that use's numbers (the use snapshot, ADR 0004). Attack ids name the skill and hit only. Built in M5.1d; M5.1a, M5.2b and M5.2c built the earlier per-combination ids.
    - A rank-up or pick made while that skill is running takes effect once the skill ends; its running cooldown is kept.
11. **Skill points and reset.** Skill points per level are data (default 1 per level from level 2, so 19 at level 20). Resetting the tree is free and allowed any time outside a run, in the skill window. It refunds every point, clears modifier choices, keeps the basic set at rank 1, and takes skills no longer learned off the skillbar. It doesn't undo the advanced branch. **SR answer (2026-12-13): yes for now.** The reset stays free in M5; whether it costs something is decided once the economy exists (M6).
12. **Advanced branches.** At level 10 the skill window offers the two Warrior branches. The choice is final for the character (the dev console can change it for testing). The identities are placeholders until SR decides (design.md: "names and identities to be decided"): branch A, guard and control (shield skills, pull-ins, super armor); branch B, fast blade (quick multi-hit sword skills). ~~Both keep sword and shield in M5.~~ (SR: branch B carries the shield on its back, below; real models and animations for the style still wait.) Each branch adds 3 skills and 1 ultimate to the tree. Branch skills and ultimates are plain skill data in the tree file, so other identities mean new data, not new code. **SR answers (2026-12-13):** the choice is final (question 6). Identities (question 3, #52): branch A guard and control, keeping sword and shield; branch B fast blade, with the shield carried on the back and the one-handed sword wielded with both hands (not a greatsword; design.md, Classes). M5.5e builds branch B's skills for that style (split from M5.5b, which moves the shield to the back).
13. **Wrath.**
    - Before the advanced class, the gauge is hidden and doesn't fill (design.md: "Wrath unlocks with the advanced class").
    - ~~It fills by damage dealt and damage taken, each at a data rate per point. A perfect guard fills per HP of the hit it stopped, at most once per fresh guard press (M5.6a).~~ **SR answers (2026-12-13, questions 11 and assumption 13):** perfect guards fill the most: each enemy hit a perfect guard catches adds a random amount from a range (one roll per caught hit, so a guard that catches 3 hits rolls 3 times); equipment (M6) and passive skills (M5.5c) can change the range. Dealing damage and taking hits fill only a little. Working assumptions: dealt and taken keep scaling with the HP removed, at small data rates; the roll is made by the authority with the seeded game RNG. Built in M5.6b. Only HP actually removed counts: no overkill past 0, and nothing a boss's phase floor held back. A block fills nothing. Hits of the ultimate itself fill nothing, and neither do hits the player takes while their own ultimate runs. The killing blow fills nothing: death empties the gauge.
    - It carries from room to room, empties on death, and starts empty at the start of a run (SR: yes).
    - When full, it enables the branch's ultimate. The player puts the ultimate in a skillbar slot like any skill (no new key; design.md's control table has none). ~~Its slot doesn't dim for Wrath.~~ **SR decision, 2026-12-13:** its slot dims while the Wrath gauge isn't full (design.md, Skills), and the gauge shows how full it is.
    - The ultimate costs no MP and has no cooldown of its own. The gauge empties on the ultimate's first active tick, so an interrupt during its startup keeps the gauge.
    - ~~M5 builds the ultimate skill only.~~ **SR decision, 2026-12-13** (question 4, design.md Combat): the ultimate is a skill with special effects that also gives the player a timed buff. The Warrior's buffs change numbers only: branch A +30% damage resistance, branch B +20% damage, 8 s each (data, estimates). Speed buffs may come with future classes. Built in M5.6b.
14. **EXP and levels.**
    - The overall grade scales the end-of-dungeon EXP (design.md): a cleared run gives the dungeon's base EXP (data) times the grade's multiplier (`GradeReward.ExpMultiplier`), granted once, when the grade is final: two ticks after the clear, since the finishing blow's combo can still count on the tick after it (`RunTracker.IsGradeFinal`). A failed run gives none. ~~Enemies give no EXP of their own in M5.~~ (SR: kills give EXP, below.)
    - The EXP needed per level up to 20 is data. At level 20, EXP stops counting.
    - ~~Levels give skill points only.~~ **SR answers (#52, assumption 14 and question 5):** enemies killed during a run give EXP too, and levels can raise max HP and MP, never damage (design.md, Leveling). Built in M5.7b.
15. **Test room trainer.** Release builds have no dev console and nothing is saved, so the test room gets a placeholder trainer panel (set level 1, 10 or 20, reset the character). It ships in the Windows zip until saving and the town exist, like the dodge overlay and the practice hazard (#52, M2.3). SR question. **SR answer (#52):** no trainer panel; the dev console goes into the normal chat, opened by a specific command. Open (asked on #52): there is no chat before the social milestone, and CLAUDE.md compiles the console out of release builds (`#if DEBUG`), so how release builds reach it is SR's call. Until then M5.7b ships no trainer and the level commands stay in the debug console.
16. **Skillbar.** **SR answer (#52):** sequence skills don't need a slot but can be put in one (not the side swing, question 9); the HUD slots show no skill names. Working assumption: the key label stays, so slots can be told apart until skill icons exist. Built in M5.4b.
    - A skill sits in at most one slot. Slots start empty; sequence skills don't need one.
    - A slot is filled in the skill window by selecting a learned skill and pressing 1 to 9. There is no drag and drop in M5. A slot can be cleared there.
    - The HUD shows each slot's key ~~and a placeholder short name~~ (SR: no names, above). A slot dims only while its skill is on cooldown or MP is short (design.md), with a cooldown fill for the time left. There is no cancel-window display (design.md).
17. **Self effects.**
    - ~~The defensive skill's guard window blocks frontal hits like the Guard (Q), with no perfect guard, and orange attacks break it.~~ **SR answer (2026-12-13):** any skill that holds the shield in front in a defensive stance allows a perfect guard, and orange attacks don't break a skill's guard (like a dodge in that respect; design.md, Combat). The Warrior's `S+RMB` becomes a back step with the shield up (blocks; a perfectly timed hit is a perfect guard that works like a dodge, harder to time than the Guard (Q)), then a shield blast forward with a little dash (still blocks). Working assumptions: the perfect-guard window is data per skill, counted from the skill's start like a fresh guard press; a skill's perfect guard counts like the Guard's (stagger, Wrath). Built in M5.2e (rules) and M5.5a (the skill).
    - ~~Super armor ticks let hits land and deal damage without flinch or knockback on the player. `KnocksDown` hits still floor the player and orange hits still flinch them.~~ **SR decision, 2026-12-13** (question 8, design.md Skills): during super armor no hit has any effect on the player, from any attack (orange and `KnocksDown` included; no hit-stop received either), and the damage lands reduced by the skill's damage resistance (data per skill, default 30%, estimate). Built in M5.2e. The skills with super armor are the defensive and branch skills that say so in their data and the shield charge (M5.8: super armor in the charge phase only, SR answer to question 12).
    - Both are data per skill. A data check bounds the longest run of protected ticks (invulnerable or super armor, and skill guard windows as a working assumption, since orange attacks no longer break them; M5.2e) that chaining the shipped skills by their cancels allows (default cap 60 ticks, estimate). SR didn't change the cap (working assumption: it stays).
18. **Air skills** ~~keep normal gravity (no hang), and each can start once per airtime, so chaining air skills can't hover.~~ **SR answer (#52):** chaining air skills can hover, for air combos (design.md, Combat). Working assumptions: an air skill holds the player in the air (gravity off, data per skill) over its active ticks; each air skill still starts once per airtime. Built in M5.2f.
19. **Placeholders only.** Skills have no animation assets: primitives, colour flashes and the greybox kit. Skill names, descriptions, branch names and UI labels are placeholder text, recorded in `PROVENANCE.md`. **SR answer (2026-12-13): yes.** Real human-made animations come later.

## Questions for SR

Posted on #52 with the assumptions, each phrased so "yes" accepts what the plan does:
1. **Slot dimming** (assumptions 13 and 16): a skillbar slot dims only on cooldown or short MP, as design.md says, also for the ultimate; the Wrath gauge shows when the ultimate is ready. **SR answer (2026-12-13): no.** The ultimate's slot dims until Wrath is full; built in M5.6b.
2. **A skillbar key that can't fire** (assumption 8): on cooldown or short MP, the key press counts as an LMB click, reading design.md's fallback rule literally. **Answered by SR's reply on assumption 8 (#52): no fallback** (M5.2f). It replaces SR's earlier yes to the L1 fallback after playtesting the launcher (#52, 19:08); the later answer wins.
3. **Branch identities** (assumption 12): branch A guard and control, branch B fast blade, both keeping sword and shield. Non-blocking: M5.5b and M5.6b build the placeholders, and a "no" becomes a follow-up task that swaps the skill data. **SR answer (#52):** branch B keeps the shield on its back and wields the one-handed sword with both hands (assumption 12).
4. **Ultimate vs empowered state** (assumption 13): M5 builds an ultimate skill only. **SR answer (2026-12-13):** an ultimate skill with special effects and a timed buff; number buffs only for the Warrior (assumption 13).
5. **EXP from kills** (assumption 14): none in M5; only a cleared run's EXP. **SR answer (#52): no.** Kills give EXP (assumption 14, M5.7b).
6. **Final branch choice** (assumption 12): the choice can't be undone in the game. **SR answer (2026-12-13): yes.** Another advanced class means levelling a new character (design.md, Leveling).
7. **Test room trainer** (assumption 15): it ships in release builds until saving exists. **Answered by SR's reply on assumption 15 (#52): no trainer;** the dev console in the chat instead; how is open (assumption 15).
8. **Super armor limits** (assumption 17): `KnocksDown` hits still floor and orange hits still flinch a player in super armor. **SR answer (2026-12-13): no.** Super armor blocks every effect and reduces damage by a per-skill resistance (default 30%); built in M5.2e.
9. **Key-fired long-press skills** (assumption 5): a key-fired side swing with no A or D held doesn't fire; a key-fired shield charge goes along the camera's forward. **SR answer (2026-12-13), shield charge:** the key starts the charge (along the camera's forward), and holding the key or W keeps the run going (M5.8). Side swing: it can't be put in a skillbar slot. A key-fired skill with phases runs only its first phase unless a relevant key stays held.
10. **Launcher cycle balance** (M5.1a): a data test that the shortest launch, juggle and relaunch cycle the shipped skills allow leaves a gap where the target lands. **SR answer (2026-12-13): no.** Drop the check: skills may keep an enemy in the air indefinitely (design.md: no juggle limit). M5.1d removes it.
11. **Perfect guard and Wrath** (assumption 13): a perfect guard fills Wrath per HP of the hit it stopped, at most once per guard press (M5.6a; first planned as a flat amount). **SR answer (2026-12-13): no.** One random roll per enemy hit caught, from a range equipment and passives change (assumption 13, M5.6b).
12. **Shield charge super armor** (assumption 17, M5.8): the charge has super armor, so hits during it deal damage but don't flinch or knock back the Warrior. **SR answer (2026-12-13): partly.** Super armor only in the charge phase at the start; holding on continues as a run at the charge's speed that still knocks enemies aside, at no cost and without super armor (M5.8).
13. **Diagonals in long presses** (assumption 5, M5.8): a W+D (or W+A) diagonal counts as W, so it can trigger the shield charge, as `S+LMB` already reads S while strafing (#52, M2.1). **SR answer (2026-12-13): yes.**

## Rules for every M5 task

- **M3 and M4 rules still hold:** the clocks (each character's gameplay tick, the world tick for the resolver), scenarios keyed off observed state, the authority boundary (ADR 0004: hitboxes claim, the resolver decides), tunables in data with sanitizing, and activations ended in `_ExitTree`.
- **Engine-free first.** Skill data, matching, MP, cooldowns, the skillbar, the tree, Wrath, EXP and levels live in `Ashgate.Combat`, with unit tests. Godot code is data resources, hitboxes, HUD, panels and glue. The servers (M8) will run the engine-free parts.
- **Co-op ready.** Progress, MP, cooldowns and Wrath are per player. Code that picks or counts players takes a list of players.
- **Skill presses drop with clicks.** Wherever clicks are dropped today (floored or dead, guarding, a dodge starting, the input gate), skill presses (keys and long-press candidates) are dropped too. None survives a knockdown.
- **Same-tick priority:** dodge, then guard, then jump, then skills (a sequence skill first, then a skillbar key), then the down attack, then the slam, then a click. A skill that fires uses up the attack clicks pressed on or before its tick, as a fired sequence does today.
- **Skill data feeds the data checks.** Every task that adds skill data (M5.2c, M5.5a, M5.5b, M5.5c, M5.5e, M5.6b, M5.8) keeps it inside `SoloFreezeDensityTests` and `MidBossDataTests`, which read `config/skills/*.tres` from M5.2c on, and inside the protected-ticks cap (assumption 17) and the feel checks (M5.1a).
- **The launcher keeps working.** M5.2b and M5.2c move it into the skill data. Every `launcher_*`, `launch_*` and slam scenario keeps its intent; a changed number (MP cost, the 18-tick buffer) is stated in the PR.
- **Test room stays.** The training dummy, sparring post, practice strip and dungeon archway keep working, and their scenarios keep their intent.

## Not in M5

- Saving progress (M7). Progress resets when the game quits.
- Runes and the rune board (M6.5).
- Real models and animations for the advanced branches' weapon styles (M5.5b only moves the greybox shield to the back for branch B).
- Other classes and their movement skills (only the Warrior is in the slice).
- Consumables and quick slots.
- Speed buffs from ultimates (future classes, assumption 13).
- Reaching the dev console from release builds (assumption 15, open).
- Red damage numbers over the player: M4 working assumption 1 chose the HUD HP bar instead; the M3.3b question on #52 stays open.
- The HUD cooldown list (design.md backlog).
- Skill animation assets.

## Dependency graph

```
Start together:   M5.1c   M5.6a   M5.7a

M5.1c                          ──► M5.1a
M5.1a                          ──► M5.1b, M5.4a
M5.1b                          ──► M5.2a
M5.1a + M5.1b                  ──► M5.3a
M5.1a + M5.1b + M5.1c + M5.2a  ──► M5.2b
M5.2b                          ──► M5.2d
M5.2b + M5.2d + M5.3a + M5.4a  ──► M5.2c
M5.2c + M5.3a                  ──► M5.3b
M5.3b                          ──► M5.1d
M5.1d                          ──► M5.2e
M5.2e                          ──► M5.2f
M5.2f + M5.3b + M5.4a          ──► M5.5a
M5.5a                          ──► M5.4b, M5.8, M5.5d
M5.8                           ──► M5.8b
M5.4b + M5.7a                  ──► M5.7b
M5.4b + M5.7b                  ──► M5.5b
M5.5b                          ──► M5.5e
M5.1d + M5.4b                  ──► M5.5c
M5.5b + M5.5c + M5.6a          ──► M5.6b
```

How the graph runs:
- The first chat is engine-free. M5.1c, M5.6a and M5.7a start together. M5.1a needs M5.1c's hit effects in its data; M5.1b's can-fire check reads M5.1a's skill types; M5.2a fires through M5.1b's can-fire check. M5.4a follows M5.1a, and M5.3a follows M5.1b. The motor work (M5.2b, then M5.2d) needs the data, MP and cooldowns, the hit effects and the matcher.
- The second chat starts with M5.2c, which puts skills into the game and moves the launcher into skill data; it also needs the skillbar model (M5.3a) for the session progress holder and the tree's rank-swap rule (M5.4a). The skillbar (M5.3b) follows. SR's answers then add three rule tasks before real skills: skill numbers per rank (M5.1d), super armor and skill guards (M5.2e), and no fallback, attack cancels and air hover (M5.2f), one after another since all touch the skill data and the motor. Then the Warrior's base skills (M5.5a), which write the first real tree. The skill window (M5.4b) and the shield charge (M5.8) build on that tree; M5.4b needs M5.5a's not-slottable rule and tree file, not M5.5d's skills (its unlock and milestone scenario can use a test skill until they exist). The sequence-less base skills (M5.5d) follow M5.5a and can run next to M5.4b and M5.8. EXP in the game (M5.7b) needs the window to show the points it gives.
- The third chat: the branches (M5.5b) need level 10 and the window; branch B's skills (M5.5e) need M5.5b's branch data and per-branch checks; passive skills (M5.5c) need the snapshot and the window; Wrath in the game (M5.6b) needs a branch and the passives' Wrath range.

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines):
- M5.4a with M5.1b: both build on M5.1a's learned-skill record (the tree's ranks vs the can-fire check's "learned").
- M5.4a with M5.2a, M5.3a and M5.6a, M5.7a: they run at the same time in the first chat but touch separate folders; only shared test helpers may overlap.
- M5.2b and M5.2d: `CharacterMotor` and `MotorInput` (the skill state vs long presses). M5.2d starts after M5.2b, so it builds on it.
- M5.5a, M5.5d and M5.8: the Warrior tree file and `config/skills/` (base skills vs the shield charge), and the data-check tests. M5.5d and M5.5b also share the feel checks' MP rotation budget (every class skill counts, the movement skill excepted).
- M5.4b and M5.7b: the skill window (unlock and rank vs the points level-ups give).
- M5.3b, M5.6b and M5.7b: the HUD (skillbar and MP bar vs the Wrath gauge vs the level and EXP bar).
- M5.7b and M4.5c (if M4.5c is still open): `RunResultsPanel`, `DungeonRun` and the results scenarios.
- M5.2c and M4.5c (if M4.5c is still open): `PlayerController`, the player scene and `MidBossDataTests.cs`.
- M5.5b and M5.5c: the Warrior tree file, `config/skills/` and the skill window (branch skills vs passives).
- M5.5e and M5.6b: section 2 of `warrior_tree.tres`, `config/skills/` and `SoloFreezeDensityTests` (branch B's skills vs the ultimates).
- M5.5c and M5.6b: the use snapshot's effects and the resolver's resistances (passives vs the ultimate's buff), and the Wrath roll range.

## M5.1c: Hit effects for skills (engine-free)

Depends on: none  
Gate: none

The two modifier effects design.md names ("launches higher", "pulls enemies in") and the shield charge's push (M5.8) need attack data the resolver carries to the target.

- **Launch height factor** on `AttackSpec` (default 1): a launcher hit launches the target to its launch height times the factor, capped by `TargetTuning.MaxLaunchHeight`. Launch resistance (M4.1d) still applies. `JuggleMath.AirtimeBoundTicks` takes the factor into account.
- **Pull-in** on the hit reaction: the knockback moves the target toward the attacker, stopping a data distance in front of it, instead of pushing it away. A hit that both pulls and launches pulls first, then the target rises from where the pull ends (the pull runs on the ground, before the launch).
- **Knock aside** on the hit reaction: the knockback pushes the target sideways off the attacker's line of travel (to the side the target is on, right when exactly on the line), so a charge clears its path.
- The freeze budget and the "a staggered target isn't knocked back" rule still apply. The resolver keeps all three within fixed limits, like `HitReaction.Clamped`, whatever a client registers (ADR 0004). ADR 0004 gets a line for the new fields.

Acceptance (unit tests):
- A launcher hit with factor 1.5 peaks at 1.5 times the target's launch height; a factor above the cap is clamped; a resisting target doesn't launch. `AirtimeBoundTicks` grows with the factor.
- A pull-in hit ends the target at the stop distance in front of the attacker, never behind it, and a target already closer doesn't move away. Pull plus launch: the target rises from the pull's end point.
- A knock-aside hit moves the target perpendicular to the attacker's facing, away from its line; a target exactly on the line goes right.
- Existing launch and knockback tests pass unchanged.

## M5.1a: Skill data format (engine-free)

Depends on: M5.1c  
Gate: none

The data every skill is made of, in `Ashgate.Combat`.

- **`SkillData`:** id, class, tree section (base, branch A, branch B), whether it is a basic-set, movement or ultimate skill, an optional sequence (`InputSequence`, plus a long-press flag on its step) and where it can start (ground, air, both; assumption 4), MP cost, cooldown ticks, and frame data reused from `AttackData` (startup, active, recovery, chain window into basic attacks, cancel window, what cancels it, lunge, move and turn factors).
- **Hits:** one or more hits, each with its own active tick window, hitbox, damage, kind (basic, launcher, slam), reaction (hit-stop, knockback, M5.1c's pull-in and knock-aside), guard break, poise and break damage, and M5.1c's launch height factor. Each hit opens its own activation, so a later hit can hit the same target again.
- **Self effects** (assumption 17): guard window, super armor window, invulnerable window.
- **Ranks and modifiers** (assumption 10): max rank, per-rank changes (damage, cooldown, extra hits), milestone ranks with two modifiers each. `Resolve(rank, modifiers)` gives the resolved skill, with one attack id per hit for that rank and modifier set.
- **Learned skill:** id, rank and chosen modifiers, the record the tree (M5.4a), the skillbar (M5.3a) and the player use.
- **Sanitizing** like `AttackData`: bad values back to defaults with one line each; hit windows inside the skill's ticks; modifiers only at milestone ranks. For every rank and modifier set it also refuses a skill that lists itself as a cancel target, and a cooldown shorter than the skill's own length. A skill with a directed sequence gets `TurnSpeedFactor` 0, so holding the direction doesn't turn it (a held S would turn the player away from what the defensive skill blocks).
- **Feel checks** (data tests, numbers are estimates until the playtest): a rotation of the shipped skills drains MP at a pace held in data (default: a full pool lasts about 20 s at the default regen). Since M5.5d the check measures the sustained time, how long a full pool lasts at the rotation's sustained drain after the opening (`SkillFeel.RotationDrains`, `FullPoolSeconds`), and `config/skill_feel.tres` holds it at 7 s ± 25% as a working assumption until the playtest (the measured kit numbers are in the M5.5d entry of `progress.md`). Since M5.5c that band is asserted at level 1's pool, without passives; a player at the level cap with every passive at max rank (level 20's MP from `config/levels.tres` plus the passives') only has a looser upper bound, `MaxSustainedSecondsAtCap` (10.5 s, an estimate, unmeasured), until SR answers the level 20 question on #52. That band is an aggregate check; each rotation skill's MP cost and cooldown at every rank and pick are pinned by a unit test, which catches per-skill changes, and a skill costing more than max MP is reported. Per-skill MP/s bands wait for the release playtest; a skill's damage per second stays within a data band of the basic chain's (as `AttackChainBalance` does for chains); the shortest launch, juggle and relaunch cycle the shipped skills allow leaves a gap where the target lands (SR question 10). Their thresholds are data.

Acceptance (unit tests):
- Resolving each rank changes exactly the data that rank names; a modifier changes exactly its fields; ranks above max or modifiers at non-milestone ranks are refused.
- Attack ids are unique per skill, rank, modifier and hit, and stable (the same input gives the same ids).
- Sanitizing: self-cancel refused; a cooldown shorter than the skill (after a rank that lowers it) refused; a directed-sequence skill gets turn factor 0; the other bad values.
- The feel checks pass on sample data and each fails on data shaped to break it.

## M5.1b: MP and cooldowns (engine-free)

Depends on: M5.1a  
Gate: none

- **MP pool** (assumption 6): max, current, regen per tick from a per-second rate, spend (all or nothing), refill. Tuning record with sanitizing.
- **Cooldowns** (assumption 7): per skill id, set when a skill starts, counted down on the owner's gameplay tick, readable as ticks left and as a fraction for the HUD.
- **Can fire:** one check that says whether a skill can start now: learned, off cooldown, enough MP (or a full Wrath gauge for an ultimate, read as an input until M5.6a), and the skill's ground or air rule and air-time limit (assumption 18). It returns the reason when it can't, since the reason decides what happens next: cooldown and short MP fall back to basic attacks (assumption 8) and dim the slot (assumption 16); the other reasons do neither.

Acceptance (unit tests):
- Regen reaches max and stops; a spend larger than current MP spends nothing; refill.
- A cooldown set on tick T is ready again on tick T + cooldown exactly, and doesn't count while the owner's clock is held (hit-stop).
- Can fire: each refusal reason on its own, and the order when several apply. An air skill used once in an airtime is refused until a landing.
- Sanitizing.

## M5.2a: Skill input matching (engine-free)

Depends on: M5.1b  
Gate: none

Turns presses into "start skill X" (or "fall back") for the motor.

- **Sequence skills:** a matcher built from the learned skills' sequences, with the ground or air rule as part of the match (assumption 4). It fires through `SequenceMatcher.TryFire` with M5.1b's can-fire check, taking a sequence's last click up to 18 ticks old (assumption 8). A skill on cooldown or short of MP leaves the presses to fall back to basic attacks.
- **Skill keys:** a `Skill` press for slot N fires the skill in that slot (M5.3a gives the slot contents as an input here), with the same can-fire check and the same 18 ticks. On cooldown or short MP it reports "fall back": the press becomes an LMB click from its tick. Any other refusal does nothing (assumption 8).
- **Long-press steps** (assumption 5): a sequence step can require its button held for the threshold. The matcher reports "this press may become skill X if still held, with the direction still held, at the threshold", for M5.2d. Key-fired long-press skills follow assumption 5's key rules.
- Firing from the sequence or the key gives the same resolved skill, cost and cooldown (design.md).

Acceptance (unit tests):
- `S+L` on the ground fires the launch skill; in the air it doesn't (the slam stays the motor's). `S+R` fires the defensive skill. A skill on cooldown or short of MP doesn't fire, and its presses stay for the basic attack. A last click 18 ticks old still fires; 19 doesn't.
- A key press for a slot fires its skill; on cooldown or short MP it reports a fallback click; an empty slot, a ground skill in the air, or the side swing with no A or D held does nothing; a key press older than 18 ticks is gone.
- A long-press step reports its candidate on the press and doesn't fire on a tap.
- Two learned skills with the same sequence are refused, as today.

## M5.3a: Skillbar rules (engine-free)

Depends on: M5.1a, M5.1b  
Gate: none

- 9 slots (assumption 16). A slot holds a learned skill, sequence or not; a skill sits in at most one slot (assigning it elsewhere moves it). Slots can be cleared.
- Unlearning a skill (a tree reset) clears its slot.
- Each slot's state for the HUD: empty, ready, cooling down (fraction left) or MP short; it dims only when cooling down or MP short (design.md). An ultimate's slot shows ready while Wrath isn't full.

Acceptance (unit tests):
- Assign, move, clear; a skill can't be in two slots; an unlearned skill can't be assigned and is cleared on unlearn.
- Slot states: cooling down and MP short dim; an ultimate with Wrath not full doesn't dim.

## M5.4a: Skill tree rules (engine-free)

Depends on: M5.1a  
Gate: none

- **Tree data per class:** the skills in each section (base, branch A, branch B), each with a required level and an optional prerequisite (another skill at a rank). Only skills: the data has no stat nodes, and sanitizing refuses any entry that isn't a skill (design.md: "No character stat nodes, anywhere").
- **Points:** available points = points earned (a plain number input; M5.7a gives it from the level) minus points spent.
- **Actions:** unlock (rank 1), rank up, pick one of two modifiers at a milestone rank (a milestone rank can't be passed without a pick), reset (assumption 11), and choosing the advanced branch at level 10 (assumption 12), which makes that branch's section learnable and the other one never.
- A change to a skill that is running is applied once it ends (assumption 10): the tree reports the change at once, and the player swaps the resolved skill when the skill ends, keeping its cooldown.
- The basic set starts learned at rank 1 (assumption 2).

Acceptance (unit tests):
- Unlock and rank up spend one point each and are refused without points, below the required level, without the prerequisite, above max rank, or in a branch not chosen.
- A milestone rank needs its modifier pick before the next rank; the pick is one of its two.
- A rank-up while the skill runs: the running skill keeps its data until it ends, the next start uses the new rank, and the cooldown already running is kept.
- Reset refunds every point, clears picks, keeps the basic set at rank 1 and the branch, and is refused during a run (a "run active" input).
- The branch can be chosen once, only from level 10.
- Sanitizing, including a stat-node entry refused.

## M5.6a: Wrath gauge (engine-free)

Depends on: none  
Gate: none

- The gauge (assumption 13): max, current, locked until the advanced class, fill per point of HP removed from a target and per point of HP lost (data), per point of HP a perfect guard stopped, once per guard press (data), full, emptied on the ultimate's first active tick, on death and at run start.
- Tuning record with sanitizing, and a feel check (data test, estimate): at the default rates, the damage a normal room takes fills the gauge about once per a data number of rooms (default 2).

Acceptance (unit tests):
- Locked: nothing fills. Unlocked: fills from dealt and taken damage at their rates, stops at max, reports full on the exact hit that fills it.
- Only HP actually removed counts: a 50-damage hit on a target with 10 HP left fills for 10; a hit held at a boss phase floor fills for what it removed.
- A block fills nothing; a perfect guard fills per HP it stopped, once per guard press.
- Hits of the ultimate fill nothing.
- Using it empties it and is refused when not full. Death and run start empty it.
- Sanitizing.

## M5.7a: EXP and levels (engine-free)

Depends on: none  
Gate: none

- **Curve:** EXP needed for each level from 2 to 20 (data, increasing). Level cap 20 (design.md).
- **Gaining EXP:** adding EXP raises the level as many times as it covers, keeps the remainder, and stops counting at the cap (assumption 14).
- **Run EXP:** a cleared run gives the dungeon's base EXP times the overall grade's multiplier (from `GradeTuning`), once per run; a failed run gives 0.
- **Skill points earned** per level (assumption 11), the number M5.4a reads.
- Tuning with sanitizing (a curve that doesn't increase falls back to the default).

Acceptance (unit tests):
- EXP across several levels at once; exact thresholds; the cap.
- Run EXP for each grade and for a failed run; asking twice for the same run gives it once.
- Points earned at levels 1, 2, 10 and 20.
- Sanitizing.

## M5.2b: Skills in the motor (engine-free)

Depends on: M5.1a, M5.1b, M5.1c, M5.2a  
Gate: none

`CharacterMotor` runs skills the way it runs attacks today.

- **Skill state:** a started skill runs its frame data in the attack state (`AttackChain` gets a skill mode, as it has a launcher mode today), pays its MP and starts its cooldown on its first tick (assumption 7), and reports which hit windows are live, for the hitboxes.
- **Cancels** (assumption 9): skills start from free, and out of basic attacks inside their cancel windows (`AttackCancels.Launcher` becomes `Skill`); a skill cancels into another skill inside its own cancel window; dodge and guard cancel per its data; its chain window can lead into L1, as the launcher's does today.
- **Same-tick priority and drops** (rules for every task): skills sit after the jump and before the down attack, slam and click; a fallback click from a key joins the clicks. Skill presses are dropped wherever clicks are (`DropPresses`, `BufferedMotorActions.DropAll`, guarding, a dodge starting) and never survive a knockdown.
- **Self effects:** the guard window makes the player block frontal hits like the Guard without a perfect guard; super armor makes landed hits flinch-free and knockback-free except `KnocksDown` and orange hits (assumption 17); the invulnerable window works like the dodge's.
- **Air skills** keep normal gravity and are limited to once per airtime (assumption 18).
- **The launcher becomes the first skill:** the motor's launcher path runs through the skill path. An adapter builds the launcher's skill data from today's `AttackChainTuning` (frame data, cooldown 120, chain window), so the game keeps working unchanged until M5.2c moves it into a skill file. `LauncherCooldownLeft` and `CanLaunch` read the skill's cooldown. The launcher's sequence click now counts for 18 ticks (assumption 8). The slam stays a basic move (assumption 4).
- `MotorEvents` gets `SkillStarted` (with the skill id readable), and `LauncherStarted` still fires for the launch skill.

Acceptance (unit tests):
- A skill starts from free and from a basic attack's cancel window, not outside it; it pays MP and starts its cooldown on its first tick; it can't start without MP or on cooldown, and then the click falls back to L1 for a sequence and a key press becomes an LMB click.
- A skill cancels into a second skill inside its cancel window, not outside it, not into itself and not into a skill on cooldown.
- Same tick: key and LMB, the skill starts and the click is used up; key and dodge, the dodge starts and the key is dropped; a key inside `GuardReleaseTicks` waits for the lock to end (inside its 18 ticks); a ground-only skill's key in the air doesn't fire.
- A skill key pressed on the first floored tick of a knockdown never fires, also not after the get-up; a fresh press after the get-up does.
- The guard window blocks a frontal hit and not one from behind; an orange hit breaks it. Super armor: a landed hit deals damage with no flinch; a `KnocksDown` hit still floors and an orange hit still flinches.
- Two air skills in one airtime: the second is refused until a landing; neither changes gravity.
- Every existing launcher, slam and chain motor test passes, with only the launcher's buffer change (9 to 18 ticks) stated.

## M5.2d: Long presses (engine-free)

Depends on: M5.2b  
Gate: none

Start-then-cancel (assumption 5) in `CharacterMotor`.

- `MotorInput` carries the held state of LMB and Shift; the direction comes from the frame's camera-relative `Direction`.
- A press that started a qualifying L1 (or a forward dodge on the ground) becomes the long-press skill on the tick the threshold passes, counted in the cut-short action's own ticks (hit-stop excluded), if the button and the direction are still held and were held on the press, and the skill can fire then. The started attack or dodge is cut short on that tick.
- Released before the threshold, nothing changes. Held, but the skill can't fire (not learned, cooldown, MP), nothing changes either.
- The threshold is data (default 18 ticks).

Acceptance (unit tests):
- LMB held 17 ticks with A held: a plain L1. Held 18 ticks with A held: L1, then the side swing to the left on exactly that tick. D: to the right. No direction: plain L1, then the chain as today. A pressed only after the click, or released before the threshold: plain L1.
- A hit-stop during the hold delays the threshold tick by the frozen ticks (moved to M5.2c's scenarios: the motor isn't stepped during hit-stop, so a unit test can't see it).
- An L2, an RMB step or an aerial attack held past the threshold: no side swing.
- Shift and W held past the threshold with the charge learned: the dodge becomes the charge on that tick; with W following Shift inside `DirectionLenienceTicks`, too, counting from the dodge's first tick; in the air, never; unlearned, the dodge runs its full length (design.md).
- A held press on cooldown or short of MP doesn't cancel.
- The dodge's and chain's existing tests pass unchanged.

## M5.9: Fix the shape RID leak at exit

Depends on: none  
Gate: none

Scenarios fail CI at random with `ERROR: 1 RID allocations of type 'P12GodotShape3D' were leaked at exit` (seen on `boss_bot_lance`, run 49100774529, on the docs-only PR #171). Per-call physics query objects at `scripts/Dev/DevCheats.cs:206` and `scripts/Rooms/Room.cs:473` (and possibly the boss code) still rely on the GC to free their shapes.

Acceptance:
- Every per-call physics query / shape object in `scripts/` is freed deterministically (`using` or explicit dispose).
- Every node that stores a physics query or a shape it created disposes it when the node is freed.
- Before it quits, `ScenarioRunner` frees the scenario scene and waits for the finalizers of what it left, so shutdown never meets a wrapper the GC collected but didn't finalize.
- A leak probe (finalizer thread blocked, a GC forced at the scenario's end) finds 0 leaked query objects and 0 leaked shapes on `boss_bot_lance` and `boot`.
- The full scenario run passes repeatedly (several full runs, logs kept), with no RID leak line.

## M5.9b: Fix "Handle is not initialized" on scene changes

Depends on: M5.9  
Gate: none

`dev` CI went red on a docs-only merge (#176, run 49127193486; also run 49120788925 on the M5.2d branch): `run_failed_panel` FAIL at frame 730 with `ERROR: System.InvalidOperationException: Handle is not initialized.`, logged twice. Frame 730 is when the archway loads the dungeon a second time.

Acceptance:
- Root cause found from the code, and reproduced before the fix where possible.
- Fixed so no wrapper is used after disposal, with the RID leak still fixed (M5.9's acceptance still holds).
- Repeated runs of `run_failed_panel` and the other scene-change scenarios, plus several full scenario runs, with no `Handle is not initialized` and no `leaked` line.

## M5.2c: Skills in the game

Depends on: M5.2b, M5.2d, M5.3a, M5.4a  
Gate: none

- **Skill data resources:** a `SkillData` resource mirroring M5.1a (`scripts/Skills/`), with files in `config/skills/`. The launcher moves from `config/warrior_attacks.tres` into `config/skills/warrior_launcher.tres`, keeping its frame data and cooldown, with an MP cost (data); M5.2b's adapter is removed.
- **Data checks:** `SoloFreezeDensityTests.cs` and `MidBossDataTests.cs` read `config/skills/*.tres` as well as `config/warrior_attacks.tres`.
- **Session progress holder** (assumption 1): learned skills, ranks, picks and the skillbar per player id, surviving the scene switch; reset to defaults at boot.
- **Player:** `PlayerController` builds hitboxes for the learned skills' resolved hits, registers their specs, and rebuilds them when a rank or pick changes, once the skill in use ends (assumption 10). It owns MP and cooldowns, refills MP on a revive and on entering a boss room, and feeds held LMB and Shift into the motor.
- **MP bar** under the HP bar (placeholder look, `PROVENANCE.md`).
- **Dev console** (debug builds): `learn <skill> [rank]`, `forget <skill>`, `mp [value]`.
- **Long-press threshold** (from M5.2d): `SkillInputTuning.LongPressTicks` comes from the input tuning data file. At load, `LongPressTicks - 1` must fall inside L1's `Skill` cancel window and below the dodge's `TotalTicks`; otherwise a problem line is reported and the default (18) is used.

Acceptance:
- Unit test: a skill file with `HitStopTicks` 12 makes `SoloFreezeDensityTests` and `MidBossDataTests` count 12 for it (proved on a test copy, then removed).
- Scenario: `S+LMB` with the launcher ready fires it, spends its MP and starts its cooldown; pressed again on cooldown it falls back to L1; with MP short it falls back to L1 too.
- Scenario: MP regenerates to full at the data rate (within a tick), and refills on a revive.
- Scenario: learned progress survives walking through the archway into the dungeon and back.
- Scenario: `learn` raising the launcher's rank while it runs: the running launcher keeps its attack id, the next one uses the new rank's id, and the cooldown already running is kept (ids per rank replaced by M5.1d's use snapshot).
- Unit test: a `LongPressTicks` outside L1's `Skill` cancel window or at or past the dodge's `TotalTicks` reports one problem line and loads as the default.
- Scenario (moved here from M5.2d, which can't show it without the game's hit-stop): A+LMB held while L1 lands on the dummy; the side swing still starts on L1's tick 17, later in world ticks by the hit-stop. Until M5.5a ships the side swing, the scenario learns a test long-press skill on `A+L`.
- Every `launcher_*`, `launch_*` and slam scenario passes with its intent kept.

## M5.3b: Skillbar in the game

Depends on: M5.2c, M5.3a  
Gate: none

- Keys 1 to 9 fire the slot's skill through M5.2a (`CommandKind.Skill` presses are finally consumed), with the fallback click on cooldown or short MP (assumption 8).
- **Skillbar HUD** (autoload, bottom centre, placeholder look): 9 slots with key and short name; dims only on cooldown or short MP, with a cooldown fill (assumption 16). No cancel-window display.
- Dev console: `bind <slot> <skill>`, `unbind <slot>`.

Acceptance:
- Scenario: a skill bound to slot 3 fires on key 3 with the same attack id, MP cost and cooldown as from its sequence (the launcher bound to a key); its slot dims during the cooldown and clears on the exact tick it ends.
- Scenario: pressing key 3 again during the cooldown starts L1 (the fallback click); with MP below the cost, the slot dims and the key starts L1 too; the slot lights again as MP regenerates past the cost.
- Scenario: a key pressed during an L1 fires the skill inside L1's cancel window, not before; a key press older than 18 ticks doesn't fire.
- Scenario: `skill_3` tapped on the first floored tick of a knockdown fires no skill, also not after the get-up, until a fresh press.
- Scenario: a key pressed on the tick the Esc menu or the dev console opens fires nothing, and keys are ignored while either is open (the input gate).
- Screenshot of the skillbar with a slot cooling down.

## M5.1d: Skill numbers per rank, worked out at use

Depends on: M5.3b  
Gate: none

Added on 2026-12-13 by SR decision (assumption 10, design.md Skill tree, ADR 0004 "Skill attack ids"). It replaces M5.1a's one attack id per rank and modifier set, before M5.5a writes the real skills. It comes after M5.3b because both touch `PlayerController`'s skill hitboxes and the skillbar's MP and cooldown reads.

- **Base data per rank:** `SkillData` holds, for each rank, the skill's damage per hit, MP cost and cooldown (absolute values, not today's percent and tick deltas of `SkillRankChange`), plus the rank's extra hits. A hit's poise and break damage keep today's link to its damage (scaled by the rank's damage over its base), so today's numbers don't change. `SkillFile` and its data files follow; the launcher keeps its current rank 1 numbers.
- **Modifiers** change the rank's base data in the existing closed set of ways (M5.1a), MP cost included.
- **Use snapshot:** when a skill starts, its numbers for that use come from the rank's base data, the modifier picks and the effects of equipped items. The snapshot also fixes that use's hit list (the rank's and picks' extra hits included) and hitbox sizes (a modifier's hitbox scale), and the skill's hitboxes are set up from it when the use starts. There are no items before M6, so the item step changes nothing yet, but it is an explicit step in the engine-free code (a list of effects, empty for now), not a missing one. The snapshot holds until that use ends: a rank-up, pick or item change during the skill applies from the next use (assumption 10). MP cost and cooldown are paid from the snapshot.
- **Attack ids:** one per hit defined in the skill's data (`{skill}.h{n}`), with no rank or modifier in it. `n` numbers every hit the data defines in a fixed order (base hits, then each rank's extra hits, then each modifier's), so an extra hit from one rank or modifier never shares an id with another's, and ADR 0004's "same id, different data" check sees one hit definition per id; the per-use damage and hitbox size come from the snapshot, not from a second registration. `PlayerController` no longer swaps hitboxes on a rank change; it sets them up per use.
- **Authority (ADR 0004):** the resolver gets a skill hit's numbers from the use snapshot the authority built from its own skill data and its own record of the attacker's ranks, picks and items, never from the claim. The fixed limits on damage and reactions still apply to the snapshot.
- Every data check that read per-rank ids or variants (`ShippedSkillDataTests`, `SkillFeel`, `SoloFreezeDensityTests`, `MidBossDataTests`, `BossAvoidability.CommitLock`) covers every rank and modifier set through the new data.
- **Launch cycle check removed** (SR answer to question 10): `SkillFeel`'s launch, juggle and relaunch cycle check and its threshold in the feel data file go, with their tests. The launcher's cooldown stays as it is (stated in the PR; SR can tune it at the playtest).
- The snapshot's effect list is the one place later effects join: equipped items (M6) and passive skills (M5.5c).

Acceptance:
- Unit tests: a skill with base damage 5, 7, 10, 15, 20 for ranks 1 to 5 deals exactly that per rank; its MP cost and cooldown come from the rank's row; a modifier changes exactly its fields on top of the row.
- Unit test: a snapshot taken at the skill's start keeps its numbers when the rank changes before the skill ends; the next use takes the new rank.
- Unit test: an item effect passed to the snapshot (test-only effect) changes the damage; an empty list gives the base data exactly.
- Unit test: a claim for a skill hit gets its damage from the snapshot the resolver holds; a snapshot outside the fixed limits is clamped like any attack.
- Unit test: attack ids carry no rank or modifier, and the same skill and hit give the same id at every rank. Every hit the data defines (base, every rank's and every modifier's extra hits) has a distinct id, and a skill whose rank 3 and modifier both add a hit gets two different ids for them.
- Unit test: a snapshot with a hitbox-scale modifier picked gives scaled hitbox sizes and one with an extra-hit rank gives the extra hit; a rank-up during the use changes neither until the next use.
- Scenario: `learn_while_launcher_runs` (M5.2c's "keeps its attack id" check, which asserts `.r1.` and `.r2.` ids) is rewritten for the snapshot: raising the launcher's rank while it runs, the running use deals rank 1's damage, the next use rank 2's, and the running cooldown is kept.
- Every other existing launcher, skill and skillbar scenario passes; any changed number is stated in the PR.

## M5.2e: Super armor and skill guards

Depends on: M5.1d  
Gate: none

Added on 2026-12-13 by SR decision (question 8, assumption 17, design.md Skills). It replaces the exceptions M5.2b built (`KnocksDown` and orange hits got through super armor) before M5.5a ships the first skill with super armor. It comes after M5.1d because both change `SkillData` and `SkillFile`.

- **Data:** each skill with a super armor window has a damage resistance (percent, data per skill, default 30, estimate), sanitized to 0 to 100 with a problem line outside it.
- **Authority (ADR 0004):** the target's state the resolver holds carries the player's super armor (its window open on that tick and the resistance), from the resolver's own view, like the raised guard; a claim's copy is only compared. A landed hit on a super-armored target deals its damage reduced by the resistance (rounded to the nearest whole point (since M5.5c: the carried share, ADR 0004), at least 1 when the hit had damage and the resistance is under 100; a resistance of 100 deals 0) and carries no reaction: no hit-stop on the target, knockback, knockdown, launch or pull. The attacker's own hit-stop is unchanged. ADR 0004 gets a line for it.
- **Motor:** with super armor, `CharacterMotor` ignores every reaction, orange and `KnocksDown` hits included (today's exceptions at `CharacterMotor.cs:636` go).
- **Skill guard windows** (SR answer on assumption 17, design.md Combat): a skill's guard window blocks frontal hits and, inside its perfect-guard window (data per skill, counted from the skill's start like a fresh guard press), gives a perfect guard like the Guard (Q) does. Orange (guard-breaking) attacks don't break a skill's guard window: they are blocked or perfect-guarded like any frontal hit. Working assumption: since that makes a skill's guard window protect against everything from the front, the protected-ticks cap (assumption 17) counts skill guard windows too: `SkillFeel.LongestProtected` adds them to the spans it chains. The Guard (Q) keeps today's rules. The resolver decides it from its own state (ADR 0004 gets the line).
- Invulnerable windows keep their rules; super armor only changes what a landed hit does.

Acceptance:
- Unit tests: in super armor, a hit with damage 10 at 30% resistance deals 7; an orange hit and a `KnocksDown` hit deal reduced damage and cause no flinch, knockdown, knockback, launch, pull or received hit-stop; outside the window the same hits act as today.
- Unit test: a resistance outside 0 to 100 is clamped with one problem line; a claim saying the target has super armor when the resolver's state doesn't is reported and the resolver's state wins.
- Scenario: a skill file with a super armor window (test copy) running through a sparring red swing and a test orange hit: the player's HP drops by the reduced damage and the player never flinches or moves.
- Unit tests: during a skill's guard window, a frontal red hit and a frontal orange hit are blocked, one inside the perfect-guard window is a perfect guard (the attacker staggers), and a hit from behind lands; the Guard (Q) is still broken by an orange hit.
- Unit test: `SkillFeel.LongestProtected` counts a skill's guard window as protected ticks, so a chain of guard windows over the cap fails the check and the same chain without them passes.
- Unit test: a resistance of 100 deals 0 damage; 99 on a 1-damage hit still deals 1.
- The M5.2b motor tests for the old exceptions are rewritten to the new rule; every other test passes.

## M5.2f: No fallback, attacks cancel skills, air hover

Depends on: M5.2e  
Gate: none

Added on 2026-12-13 for SR's answers on #52 (assumptions 8, 9 and 18, questions 2; design.md Skills and Combat). It changes rules M5.2a, M5.2b, M5.2c and M5.3b built, before M5.5a ships real skills. It comes after M5.2e because both change the motor and the skill data.

- **No fallback:** a skill that can't fire (cooldown, MP short) does nothing, from a sequence or a key. The fallback click goes (`SkillInput`'s fallback result, `BufferedAttackActions`' side slot, `SkillUser.FallsBack`). `S+LMB` with the launcher on cooldown or short of MP does nothing on the ground; in the air `S+LMB` stays the slam (assumption 4). The press is used up, so mashing a skill's key no longer gives an L1 after the skill (the open M5.2b question is settled). M5.3b's waiting-key rules simplify: with no fallback, a newer key that can't fire never takes a click. Re-check M5.3b's hand-off (a) in `progress.md` (chain windows opening at least 10 ticks after a skill's start): drop it if it only guarded the fallback, otherwise keep it as a data check.
- **Attacks cancel skills:** a skill's data says which basic attacks may cancel it and in which window of its ticks (working assumption: none by default, so a skill finishes unless its data says otherwise); skills keep cancelling basic attacks as today. A skill that may be cancelled by a dodge or guard keeps its data rule.
- **Air hover:** an air skill can hold the player in the air over its active ticks (gravity off, a data flag per skill), so chaining air skills keeps the player up; each air skill still starts once per airtime (working assumption). Air attacks and the slam keep today's gravity.

Acceptance:
- Unit tests: a key or a sequence for a skill on cooldown or short of MP starts nothing and leaves no click; mashing a skill's key during the skill gives no basic attack after it.
- Unit tests: L1 cancels a skill inside the skill's data window and not outside it; a skill with no window can't be cancelled by an attack.
- Unit test: a hovering air skill keeps the player's height over its active ticks and gravity resumes after; two different hovering air skills in a row keep the player up; the same one twice in one airtime is refused.
- Scenarios: the M5.2c and M5.3b fallback scenarios (`skillbar_key_fallback` and the launcher-on-cooldown checks) are rewritten to "nothing happens"; every other scenario passes, any changed number stated in the PR.

## M5.5a: Warrior base skills

Depends on: M5.2f, M5.3b, M5.4a  
Gate: none (judged at the release playtest)

The Warrior's base section of the tree, as data (placeholder names, `PROVENANCE.md`). Split during the task (2026-12-16): M5.5a is the basic set and the tree file; the four sequence-less skills are M5.5d.

- **Basic set** (design.md, Skills): the launch skill (`S+LMB`, M5.2c's launcher), a defensive skill (`S+RMB`, SR answer on assumption 17: a back step with the shield up, whose guard window blocks frontal hits and has a short perfect-guard window that works like a dodge, then a shield blast forward with a little dash, still guarding during it; its range and knockback are data, picked in the task) and the side swing (`A/D + long LMB`: a wide arc toward the held side). The side swing's data marks it as not slottable (SR answer to question 9): `Skillbar` refuses it in any slot, and the dev console's `bind` reports why.
- `config/skills/warrior_tree.tres`: the base section with required levels and prerequisites. The shield charge's slot in it is M5.8's.
- The data passes every check: `SoloFreezeDensityTests`, `MidBossDataTests`, the protected-ticks cap (assumption 17) and M5.1a's feel checks.

Acceptance:
- Scenario per basic-set skill on the training dummy: it fires (sequence or key) and deals its data damage per hit.
- Scenario: the defensive skill blocks a red sparring swing from the front during the back step and is hit from behind; a swing timed into its perfect-guard window is a perfect guard (no damage, the attacker staggers); an orange hit during the back step is blocked, not a guard break; the shield blast then hits the dummy in front. Holding S through the whole skill, a frontal red swing is still blocked (turn factor 0).
- Scenario: the side swing fires from a held LMB with A held and hits a dummy on the left; a hold one tick under the threshold with A held is a plain L1. Binding it to a slot (`bind`, or the skill window) is refused.
- Scenario: a basic chain into a skill inside L2's cancel window.
- Screenshots of two skills mid-hit.
- The M5.3b hand-off (c) (a newer key's fallback click pushing out a waiting air-skill key) no longer applies: M5.2f removes the fallback. Check its repro once to confirm.

## M5.5d: Warrior sequence-less base skills

Depends on: M5.5a  
Gate: none (judged at the release playtest)

Split from M5.5a on 2026-12-16 (sizing rule). The rest of the base section, as data in `config/skills/` and entries in `warrior_tree.tres` (placeholder names, `PROVENANCE.md`).

- **At least four sequence-less base skills**, each with its own job: a gap closer (a lunge with a hit; SR's numbers from design.md: 25 MP and a 30 s cooldown at rank 1, base damage 5, 7, 10, 15, 20 at ranks 1 to 5, MP cost and cooldown falling with rank, as the starting data, the falling values picked in the task), a multi-hit area skill (more hits by rank), a pull-in skill (pulls enemies in front together, M5.1c), and a second launching skill with a longer cooldown. Each has ranks and two milestone modifier pairs, at least one of them "launches higher" or "pulls enemies in" (design.md's examples).
- Their tree entries with required levels and prerequisites.
- The data passes every check: `SoloFreezeDensityTests`, `MidBossDataTests`, the protected-ticks cap (assumption 17) and M5.1a's feel checks. Ground skills that should keep a juggle going reach a target at launch height, checked like the basic attacks are (`LaunchReach`).

Acceptance:
- Scenario per skill on the training dummy: it fires from its key, deals its data damage per hit, and its effect shows (the second launcher launches, the pull-in moves the dummy toward the player, the multi-hit lands its hit count).
- Scenario: skill into skill inside the cancel window.
- Screenshot of one of them mid-hit.

## M5.4b: Skill window

Depends on: M5.5a  
Gate: none

- The skill window on K (the existing `skills` action), a `GatedPanel` with the cursor shown: the class's tree by section, each skill's rank, cost, cooldown, MP and description (placeholders), available points, and unlock, rank-up, modifier pick and reset buttons (assumptions 10 and 11). Branch sections show as locked until M5.5b.
- Selecting a learned skill and pressing 1 to 9 puts it in that slot, sequence skills included; a clear button empties a slot (assumption 16). A skill marked not slottable (the side swing) can't be assigned, and the window says so.
- **Skillbar HUD without names** (SR answer on assumption 16): the slots stop showing the skill's short name (M5.3b); the key label, dimming and cooldown fill stay (working assumption for the key label).
- Changes apply at once to the skillbar; the player's hitboxes update once the skill in use ends (assumption 10).
- Reset is refused (button disabled) during a run.

Acceptance:
- Scenario: with points given through code, unlocking a skill and raising it to a milestone rank asks for a modifier, and the picked modifier changes the skill's hits (the damage or reaction in a landed hit event).
- Scenario: assigning a skill to slot 5 from the window; key 5 fires it after the window closes.
- Scenario: reset refunds the points and clears the skill's slot; in a dungeon run, reset is disabled.
- Scenario: Esc over the open window closes it first, then opens the menu; gameplay input is blocked while it is open.
- Screenshot of the window.

## M5.7b: EXP and levels in the game

Depends on: M5.4b, M5.7a  
Gate: none

- Once the run's grade is final (two ticks after the Cleared event, `RunTracker.IsGradeFinal`), its EXP (M5.7a) is added to the player's progress, once (assumption 14). The results screen shows the EXP gained and the new level instead of the multiplier alone.
- **Level HUD:** level and an EXP bar (placeholder look). A level-up shows a short placeholder notice.
- The skill window shows the points earned from the level.
- **EXP from kills** (SR answer on assumption 14): each enemy type gives EXP when it dies during a run (data per enemy type), to every player in the run (working assumption for co-op). The end-of-dungeon EXP stays.
- **Level gains** (SR answer on assumption 14): each level can raise max HP and max MP (data per level, defaults small, estimates), never damage. Working assumption: current HP and MP rise by the same amount on a level-up.
- ~~Test room trainer.~~ No trainer panel (SR answer on assumption 15); the level commands stay in the debug console.
- Dev console: `level <n>`, `exp <amount>`.

Acceptance:
- Scenario: a cleared scripted run with a known grade gives base EXP times that grade's multiplier once the grade is final (two ticks after the Cleared event), and the results screen shows it; a failed run gives none; the EXP is granted once however long the results screen stays open.
- Scenario: EXP that crosses two levels raises the level twice and gives two points.
- Scenario: `level 10` (debug console) and the skill window then shows the points for level 10, and max HP and MP match the level data.
- Scenario: killing a grunt in a run adds its EXP at once; a level-up from it raises max HP and MP by the data amounts.
- If M4.5c is merged, the run scenarios use its finishing step for the final room.

## M5.8: Warrior movement skill (shield charge)

Depends on: M5.5a  
Gate: none (judged at the release playtest)

design.md, Combat and Classes: each class has its own movement skill; the Warrior's is the shield charge on a long W+Shift press, firing only once learned.

Split during the task (2026-12-16, sizing rule): M5.8 is the charge phase (the shield charge as skill data, its tree entry, the long dodge and the key, super armor, the push aside, ledges and targets that don't move); the run that follows while the keys stay held, with its blasts, is **M5.8b** below. The acceptance lines that belong to the run moved there.

- **Two phases (SR decision 2026-12-13, question 12, design.md Combat):** the **charge** is the start, with super armor (M5.2e) over its whole data distance; the **run** follows while W and Shift stay held (from a skillbar key: while that key or W stays held, SR answer to question 9), at the charge's speed and still knocking enemies aside, with no super armor and no extra MP or cooldown. SR (same day): the run pushes with a **blast per step**, a push pulse every data interval of ticks over a wide arc in front of the Warrior (a radius, not only straight ahead); each blast is its own activation and pushes every enemy in its arc once, so the next blast can push the same enemy again; each blast deals a little damage. Any landed hit on the Warrior from any side, melee or projectile, breaks the run, with the hit's own reaction (flinch, knockback or knockdown) applied as usual. Working assumptions (for #52): the blast is its own data hit (the charge's knock-aside, with its own small damage, interval and arc, all data; defaults estimates), a data check keeps the run's damage per second at most a data share of the LMB chain's (default 25%, estimate) so the free phase can't out-damage attacking, and the run ends on releasing W or Shift (or the key), on any attack, dodge, guard or jump, on any landed hit (SR, above), at a ledge, or at a target that doesn't move. The run has no time limit. The protected-ticks cap counts the charge only.
- The shield charge as skill data: ground only, a fast charge over a data distance along the dodge's direction (from a key: the camera's forward), with super armor. Its hitbox reaches ahead of the body and uses M5.1c's knock-aside, so enemies in its path are pushed off its line instead of stopping it. A target that doesn't move (an armored heavy, a boss) stops the charge at its body. The charge stops at ledges, as attack lunges do. It has a cooldown and an MP cost, and is learned in the base section of the Warrior tree, from level 5 (SR answer to assumption 2: `RequiredLevel` 5).
- Start-then-cancel from the forward dodge (M5.2d), counted from the dodge's first tick; W following Shift inside `DirectionLenienceTicks` qualifies. A W+D diagonal counts as W. Unlearned, a long W+Shift press is a normal forward dodge.
- The movement skill is marked as such in the data, so later classes (the shaman's teleport, design.md) add theirs the same way.
- The data passes every check (rules for every task).

Acceptance:
- Scenario: unlearned, holding W+Shift gives a normal forward dodge of its full length.
- Unit test (shipped tree data): the shield charge can't take a point below level 5 and can at level 5.
- Scenario: learned, holding W+Shift past the threshold turns the dodge into the charge on that tick; it covers its distance (within a tolerance), pushes a grunt in its path aside with one hit and isn't flinched by a sparring swing during it.
- Scenario: a tap of W+Shift with the charge learned is a normal dodge; on cooldown, a long press is a normal dodge; in the air there is no charge.
- Scenario: a charge toward a ledge stops at it.
- Scenario: the charge fired from a skillbar key goes along the camera's forward.
- Scenario: a target that doesn't move (an armored heavy) stops the charge at its body.
- The `dodge_*` scenarios pass with their intent kept.

## M5.8b: Shield charge run and blasts

Depends on: M5.8  
Gate: none (judged at the release playtest)

Split from M5.8 on 2026-12-16 (sizing rule). The second phase of the shield charge (SR decision 2026-12-13, questions 9 and 12, design.md Combat; the M5.8 text above has the full rule and the working assumptions for #52): after the charge's distance, the run goes on while W and Shift stay held (from a skillbar key: while that key or W stays held), at the charge's speed, with no super armor and no extra MP or cooldown, and pushes with a blast every data interval of ticks over a wide arc in front (each blast its own data hit and activation, a little damage, knock-aside). It ends on releasing the keys, on any attack, dodge, guard or jump, on any landed hit (with the hit's own reaction), at a ledge, or at a target that doesn't move. No time limit. A data check keeps the run's damage per second at most a data share of the LMB chain's (default 25%, estimate). The protected-ticks cap counts the charge only.

Acceptance:
- Scenario: holding W+Shift past the charge's distance keeps the Warrior moving at the charge's speed with no MP spent; a grunt in front is pushed by each blast while it stays in the arc and loses the blast's damage each time; a grunt inside the arc but off the straight line is pushed too, and one behind the Warrior isn't; a sparring swing from the side and a ranged enemy's shot from behind each end the run, with their own reaction applied; releasing Shift ends it.
- Scenario: the charge fired from a skillbar key: releasing the key while holding W keeps the run going, and releasing both ends it.
- Unit test: the run's damage-share data check passes on the shipped data and fails on data shaped to break it.
- The `dodge_*` and `shield_charge_*` scenarios pass with their intent kept.

## M5.5b: Advanced branches

Depends on: M5.4b, M5.7b  
Gate: none (judged at the release playtest)

Split during the task (2026-12-17, sizing rule): M5.5b is the branch choice, the branch names and the shield's place as data, the data checks made per branch, and branch A's three skills; branch B's three skills are **M5.5e** below.

- At level 10 the skill window offers the two Warrior branches (assumption 12, placeholder names): A, guard and control, with sword and shield; B, fast blade, with the shield carried on the back and the one-handed sword wielded with both hands (SR answer to question 3). Working assumptions: branch B's skills are sword-only (no shield skills, no skill guard windows), and the greybox shield moves to the character's back for branch B (primitives); real models wait. The choice is confirmed in the window and is final (dev console `branch <a|b>` changes it in debug builds).
- Each branch's name, description and whether it carries the shield on the back are data in the tree file, so another identity is a data change.
- Branch A adds 3 skills to the tree, with ranks and modifier pairs, required levels from 10. Its ultimate is M5.6b's.
- The data checks treat the branches as exclusive (the choice is final): the freeze density search, the MP rotation and its pins run on base + one branch at a time.
- The data passes every check (rules for every task).

Acceptance:
- Scenario: below level 10 the branch choice is disabled; at level 10 choosing branch A unlocks its section, and branch B's stays locked.
- Scenario per branch A skill on the training dummy, as in M5.5a.
- Scenario: a tree reset keeps the branch.
- Screenshot of the window with a branch chosen.

## M5.5e: Branch B skills

Depends on: M5.5b  
Gate: none (judged at the release playtest)

Split from M5.5b on 2026-12-17 (sizing rule). Branch B (fast blade, placeholder name in the tree file) adds 3 skills to the tree, as data in `config/skills/` and entries in `warrior_tree.tres` (placeholder names, `PROVENANCE.md`), with ranks and modifier pairs and required levels from 10: quick multi-hit sword skills, sword-only (no shield skills, no skill guard windows; working assumption from M5.5b), with poses for the two-handed grip (procedural placeholders). The greybox shield on the back for branch B is built in M5.5b.

- The data passes every check (rules for every task); the freeze density search and the rotation checks already run base + branch B on its own once branch B has skills (M5.5b).

Acceptance:
- Scenario per branch B skill on the training dummy, as in M5.5a.
- Unit test (shipped data): branch B's three skills have no guard windows, ranks and two milestone pairs, and need branch B and level 10.
- The freeze density search's cost is cut (pruning strings that can't change the result, or a faster simulation) so that with both branches searched, CI's `dotnet test` step stays well under CI's 30-minute job limit; the PR states the measured CI time before and after.

## M5.5c: Passive skills

Depends on: M5.1d, M5.4b  
Gate: none (judged at the release playtest)

Added on 2026-12-13 for SR's answer: passive skills are permanent buffs that need no trigger, raised with skill points; a passive can raise stats, change how something works, or both (design.md, Skill tree, which no longer has "no character stat nodes").

- **Engine-free:** a passive skill role in `SkillData`: no frames, hits, cost or cooldown, never slottable, always active once learned. Per rank, a closed set of effects (data): stat bonuses (max HP, max MP, damage percent, damage resistance percent) and rule effects (the perfect-guard Wrath roll range, a skill guard's perfect-guard window); one passive may carry both kinds.
- Stat bonuses apply when learned or ranked up (max HP and MP at once, current values rise with them) and leave on a reset. Damage enters M5.1d's use snapshot as an effect (and a basic attack's damage at activation, as in M5.6b); resistance is applied by the resolver from its own record of the target (ADR 0004), like super armor's. The Wrath range effect is read by M5.6b.
- The tree's "no stat nodes" wording in `src/Ashgate.Combat/Skills/SkillTreeData.cs` and `tests/Ashgate.Combat.Tests/Skills/SkillTreeSanitizeTests.cs` is updated to the passive rule.
- **Warrior:** two placeholder passives in the base section (placeholder names, `PROVENANCE.md`): one stat passive (max HP per rank) and one that does both (wider perfect-guard Wrath range and a little damage resistance per rank). The skill window lists passives with their effects.
- A damage passive also applies to basic attacks, at activation (the rule M5.6b states for buffs; this task builds that path first, and M5.6b reuses it).
- Every data check that sums player numbers (`SoloFreezeDensityTests`, `MidBossDataTests`, the feel checks) counts the passives at max rank.

Acceptance:
- Unit tests: learning a max HP passive raises max HP and current HP by its rank's amount; a reset removes it; a damage passive raises the damage in a use snapshot; one passive with both kinds applies both; a damage passive raises a basic attack's damage too (at activation).
- Unit test: a passive can't be put in a slot and has no cost or cooldown.
- Scenario: learning the stat passive in the skill window raises the HP bar's maximum; a hit on the dummy with the both-kinds passive learned shows the snapshot's damage unchanged and a sparring hit taken reduced by its resistance.

## M5.6b: Wrath and the ultimates

Depends on: M5.5b, M5.5c, M5.6a  
Gate: SR playtest (at the release; the PR merges on approval, see "How gates work in M5")

- **Wrath gauge** in the game (assumption 13): hidden before the branch, then shown on the HUD (placeholder look) as the ultimate's readiness, emptied on death and at run start. A branch chosen mid-run (M5.5b allows it) shows the gauge empty from that tick; nothing from before the choice counts (working assumption, depends on SR's answer on #52; scenario `branch_chosen_mid_run_wrath_starts_empty`).
- **Filling** (SR answers on question 11 and assumption 13): each enemy hit a perfect guard catches (the Guard (Q) or a skill's guard, M5.2e) adds one random roll from a range (data; equipment changes it in M6, passives in M5.5c); M5.6a's "once per fresh guard press" rule goes. Dealt and taken damage fill a little, by HP removed at small data rates (working assumption). M5.6a's feel check (a normal room's damage fills the gauge about once per 2 rooms) is rebuilt for the new sources: perfect guards are the main source, and dealt and taken damage alone fill clearly slower (thresholds are data, estimates). The roll is made by the authority with the seeded game RNG, so scenarios repeat.
- **Run blasts** (M5.8b hand-off): decide explicitly whether the shield charge's run blasts (`warrior.shield_charge.h2`) fill Wrath. Working assumption: they don't, since the run is free (no MP, no cooldown) and unlimited; with a unit test or scenario either way.
- **One ultimate per branch** (placeholder names): a big skill the player puts in a skillbar slot; it needs a full gauge and empties it on its first active tick. Branch A: a wide area hit that pulls enemies in and launches them. Branch B: a long multi-hit flurry with super armor. Its slot dims while the gauge isn't full (SR decision, question 1): `Skillbar`'s slot state (M5.3a, `src/Ashgate.Combat/Skills/Skillbar.cs`) dims an ultimate on a Wrath refusal too.
- **Ultimate buff** (SR decision, assumption 13): the ultimate's first active tick starts a timed buff on the player, counted on the player's gameplay clock, data per ultimate: branch A +30% damage resistance, branch B +20% damage, 8 s each (estimates). A damage buff enters M5.1d's use snapshot of every skill started while it runs, and the damage of every basic attack activated while it runs: the authority applies the attacker's running damage effects to a basic attack when it opens the activation (ADR 0004), so the snapshot rule covers basic attacks too. Damage resistance is applied by the resolver from its own state (ADR 0004), like super armor's (M5.2e); working assumption: resistances multiply (30% and 30% leave 49% of the damage). The buff ends early on death and at run start. Special effects: a placeholder colour aura for the buff's length and a flash on the ultimate (primitives, `PROVENANCE.md`); the HUD shows the buff's time left next to the Wrath gauge (placeholder).
- The data passes every check (rules for every task).
- Dev console: `wrath [full|empty]`.

Acceptance:
- Scenario: before the branch, hits fill nothing and the gauge is hidden. After it, hits on the dummy fill it at the small data rate, and taking a sparring hit fills it a little by the HP lost.
- Unit tests: one perfect guard that catches three hits adds three rolls, each inside the range; the same seed gives the same rolls; a passive's wider range changes the bounds.
- Unit tests: a damage buff raises the damage of an attack started during it and not of one started after it ends; a resistance buff with super armor leaves the multiplied share of the damage; the buff ends on death.
- Scenario: after the branch A ultimate, a sparring hit deals 30% less damage until the buff's 8 s end; after branch B's, a basic attack on the dummy deals 20% more; the aura shows during the buff.
- Unit test: an ultimate's slot state is dimmed while Wrath isn't full and lit on the tick it fills.
- Scenario: with the gauge not full, the ultimate's slot is dimmed and its key does nothing; with it full the key fires the ultimate, which empties the gauge on its first active tick.
- Scenario `ultimate_does_not_refill`: the ultimate's hits on the dummy leave the gauge at 0.
- Scenario: the ultimate interrupted by a hit during its startup keeps the gauge full.
- Scenario: dying empties the gauge; entering a run starts it empty.
- Screenshots of the full gauge and each ultimate mid-hit.
- Playtest note in the PR: how fast the gauge fills in a normal room, and how the ultimates feel.
