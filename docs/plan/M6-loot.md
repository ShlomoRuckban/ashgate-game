# M6: Loot

Goal: enemies drop gear, enhancement materials and runes on the ground with a rarity beam, and whoever presses R first takes it. The player keeps items in an inventory, equips gear that raises max MP and changes skill numbers, enhances gear with materials (falling success chances; a failure never destroys the item), places runes on a rune board of about 9 slots for skill upgrades and set bonuses at 3, 4, 5 and 6 pieces, and at the end of a cleared dungeon opens reward chests, as many as the grade gives, whose loot goes straight into the inventory. See design.md, sections Gear and loot, Runes, Skill tree (use snapshot), Combat (Wrath roll range), Dungeons (grades and chests) and Architecture (the server decides loot).

Refined in task M6.0 against what M2 to M5 built (`docs/progress.md`, the M5 hand-offs in "Next up", and the code in `src/Ashgate.Combat` and `scripts/`) and against the backend plan's M7.3c outline (`ashgate-backend/docs/plan/M7-backend.md`, ashgate-backend#10). Every outline task is split, engine-free part first, as M4 and M5 did:
- M6.1 into M6.1a (items and rarity), M6.1b (drop tables and the loot RNG) and M6.1c (item and drop data in the game);
- M6.2 into M6.2a (ground loot rules) and M6.2b (ground drops in the game);
- M6.3 into M6.3a (inventory and equipment rules), M6.3b (equipment in the game) and M6.3c (the inventory window);
- M6.4 into M6.4a/b, M6.5 into M6.5a/b/c (board rules, rune effects on skills, the board in the game), M6.6 into M6.6a/b.

## What M2 to M5 already built (checked in the code)

- **Use snapshot (M5.1d, M5.5c, M5.6b):** `SkillData.TryResolve(rank, picks, effects)` builds one use of a skill from its rank's base data, then the modifier picks, then a list of `SkillEffect`s. `SkillTree.Effects` / `SkillTree.SetEffects` (`src/Ashgate.Combat/Skills/SkillTree.cs`) is the slot meant for equipped items; it is empty today. `SkillTree.UseEffects` puts the learned passives first (with the running ultimate buff's damage percent added to theirs, so the two round once), then `Effects`. A `ResolvedSkill` is immutable: a change applies from the next start, and a running skill keeps its numbers (M5.6b: a shield-charge run started during branch B's buff keeps the +20% on its run blasts).
- **What a `SkillEffect` may change** (`SkillUpgrades.cs`): numbers only: a hit's damage (and poise and break damage), the MP cost, the cooldown and the perfect-guard window. The hit list, live ticks, kinds, guard breaking and knockback mode, and so the attack ids, stay what the data and the picks made them. Changes to the hit list (extra hits, launch height, pull-in, hitbox size, lunge) exist only as `SkillModifier` fields, applied in `Build` before the effects. So a rune that adds a hit can't be a `SkillEffect`; it has to enter where the picks do (M6.5b).
- **Max MP** (`MpPool.Max`): the tuning's max plus the level bonus (`SetMaxBonus`, from `ApplyLevelGains`) and the passives' (`SetPassiveMax`, from `PlayerController.SyncPassives`), capped. There is no channel for items yet. The two channels move current MP differently, and neither suits items: `SetMaxBonus` moves it by the same amount as the max, both ways, clamped to 0 (with a +50 item at 20 MP, unequipping gives 0 and re-equipping gives 50); `SetPassiveMax` raises it when the max rises but only clamps it when the max falls. Copied for items, either would create MP on an unequip and re-equip. Max HP (`PlayerLife`) has the same two channels.
- **Wrath roll:** `WrathTuning.PerfectGuardRoll(minAdd, maxAdd)` takes changes to both ends and clamps them (low end 0 to max, high end at least the low end); the `PassiveEffects` overload feeds it the learned passives. `PlayerWrath.OnHitTaken` takes `PassiveEffects` today. The roll itself comes from `GD.RandRange` through the global RNG, which the scenario runner seeds (`ScenarioRunner.RandomSeed`, 1).
- **No engine-free RNG exists** in `Ashgate.Combat` (no `Random` or seed in its code).
- **Basic attacks' damage** gets `PlayerController.DamagePercent` (passives plus the Wrath buff) when the attack opens (`DamageBonus.Apply`, rounded per hit).
- **Grades and chests:** `GradeReward(ExpMultiplier, Chests)` per grade in `config/dungeon_grades.tres` (`GradeData.cs`; defaults S 4, A 3, B 2, C 1, D 1 chests, at most `GradeTuning.MaxChests` 20). `RunResultsPanel` shows the chest count only: "Chests are only shown; nothing is given yet." `RunExp` pays each player's run EXP once, when `RunTracker.IsGradeFinal` (two ticks after the clear); a failed run pays none. The grade is per player (`RunTracker.FinalGrade(playerId, tuning)`). `RunTracker` and `RunExp` key players by node instance id (`GetInstanceId`), which changes with every scene; `SkillSession` keys them by the stable `PlayerController.PlayerId`.
- **Run end:** `RunEndPanel` (a `GatedPanel`, so it takes the input gate) shows `ShowDelayTicks` (90) after the clear, and its Return button (`DungeonRun.ReturnToTestRoom`) changes the scene, which frees everything on the floor.
- **Data checks on the player's numbers:** `SoloFreezeDensityTests` (the freeze budget's densest solo string); `SkillFeelTests` (`SkillFeel`: MP rotation, each skill's damage per tick within `SkillFeelTuning.MaxDamageShare`, 2.5 times the plain LMB chain's); the protected-ticks cap (`SkillFeel.LongestProtected`, in `ShippedSkillDataTests`); `MidBossDataTests` and `FinalBossDataTests` (every boss attack can be dodged even by a player committed to a swing; dealt hit-stop); `UltimateBossSafetyTests` (a boss zone during an ultimate); `WrathFeelDataTests` (how fast rooms and bosses fill the gauge, perfect guards filling it most).
- **Kills:** `Room.EnemyKilled` reaches `DungeonRun.OnEnemyKilled`, which grants kill EXP to every player (`Players()`). `Enemy.Died` fires once per death. Per-kind data is `EnemyKindData` (`KillExp` and the rest), one `.tres` per kind in `config/enemies/` (grunt, ranged, heavy, midboss, boss). The training dummy and sparring post are not enemies.
- **Session holders:** `RunState` (static, the current `RunTracker`; `DungeonRun._ExitTree` clears it when the dungeon scene goes) and `SkillSession` (one `PlayerSkills` per player id: level, tree, skillbar, MP and cooldowns, Wrath; the scenario runner calls `SkillSession.Reset()` before each scenario). The player node is rebuilt on every scene switch. The scenario runner seeds the global RNG once per scenario (`GD.Seed(RandomSeed)`).
- **Input:** `InputActions.PickUp` (R), `Inventory` (I) and `Character` (P) exist and are bound in `config/input_bindings.json`, but nothing reads them (only `InputScenarios` checks the bindings). `InputBuffer.IsChainLink` treats every command except a skillbar key as a sequence link, so a new command kind joins sequences unless it is kept out.
- **UI:** panels derive from `GatedPanel` (stacked input gate). The skill window (K) has a reset that is refused during a run (`SkillWindowView.CanReset`) and is free. HUD: `HpHud`, `SkillbarHud`, `WrathHud`, `LevelHud`, `GradeBadge`.
- **Dev console** (debug builds only, `DevCheats.cs`): `teleport`, `god`, `timescale`, `spawn_dummy`, `spawn_enemy`, `kill_all`, `hitboxes`, `learn`, `level`, `branch`, `wrath`, `exp`, `forget`, `mp`, `bind`, `unbind`.
- **Backend:** contract `v1` has no items. `ashgate-backend/docs/backend.md` lists "inventory, equipment and enhancement levels, rune board, currency" as character data; the M7.3c outline stores inventory, equipped gear and enhancement levels and the rune board, with server-only writes and basic invariants ("no negative counts, items exist"), shapes from game M6. M7.3b's precedent: what can be derived (skill points) isn't stored.

## How gates work in M6 (SR decision, 2026-12-18)

The M3 to M5 rule carries over, confirmed by SR for M6 on 2026-12-18. The `Gate: SR playtest` line still marks the task whose feel SR has to judge: M6.2b (ground drops, the pickup race and the rarity beams). During M6 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions never block: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and posts it to the pinned Decisions for SR issue (#52), phrased so "yes" accepts it. No M6 task waits for an SR answer.

## Chat split

M6 has 15 tasks, so it runs in two orchestrator chats, one after another, never at the same time:
1. **First chat** (engine-free, then the data): M6.1a, M6.1b, M6.3a, M6.2a, M6.4a, M6.5a, M6.6a, M6.1c, M6.5b. It stops when all nine are merged and `dev` CI is green.
2. **Second chat** (the game): M6.3b, M6.2b, M6.3c, M6.4b, M6.5c, M6.6b, then the milestone summary docs PR and the release PR `Release M6: Loot`.

No task of the second chat is needed by a task of the first.

## Working assumptions

design.md doesn't decide these. Each is posted on #52 (prefix "M6 plan:"), phrased so "yes" accepts it; a "no" becomes a follow-up task. Numbers marked "estimate" are unmeasured; the data checks and the release playtest settle them.

1. **Session only.** Inventory, equipment, enhancement levels, the rune board and unopened chests live in memory until the game quits, in a session holder keyed by the stable `PlayerController.PlayerId` like `SkillSession` (never by node instance id, which changes with each scene; saving is M7.3c and M8: "clients never write progress"). Every scenario starts with an empty inventory and sets what it needs through code.
2. **Rarity:** five tiers shared by gear, runes and materials: Common, Uncommon, Rare, Epic, Mythic (placeholder names; design.md names only Mythic, for runes). Each tier's beam colour and beam height are data (placeholder colours).
3. **Items:** each item has a definition in data (id, kind: gear, material or rune; placeholder name; required level; for gear its equipment slot and its stats per rarity) and each owned item is an instance (instance id, definition id, rarity, and an enhancement level for gear or a count for materials). No random stat rolls: an instance's stats come from its definition, rarity and enhancement level only. A gear item's stats never fall as its rarity rises (sanitizing). Materials stack (data, default 99 per stack); gear and runes don't. Instance ids are unique per authority (one session counter for every player in M6, the server's in M8), never per player, and an item keeps its id when it moves between players through the floor. Material stacks: a merge into another stack keeps the target stack's id and retires the incoming one; a split or a partial pickup gives the part that moves a new id from the authority, and the part left behind keeps the original. A whole stack picked up that merges partly into existing stacks and partly into a new slot keeps its id on the new-slot part; the merged parts retire into their targets' ids.
4. **Equipment slots:** weapon (sword), off-hand (shield), head, body, hands, feet, as a data list. Branch B still equips the shield it carries on its back. Equipping needs the item's required level.
5. **What gear changes** (design.md: "raise max MP and change skill numbers when a skill is used"; SR on #52: equipment changes the Wrath roll range): a closed set of item stats: max MP; skill damage percent; skill MP cost percent and cooldown percent (each lowers its number); the perfect-guard Wrath roll's low and high ends. Gear adds no max HP, no damage resistance and no basic-attack damage, since design.md names only MP and skill numbers.
   - **Max MP** enters `MpPool` as a third bonus next to level and passives. Raising the item max never raises current MP, and lowering it only clamps current MP into the new max (unlike both `SetMaxBonus` and `SetPassiveMax`), so equipping and unequipping can never create MP; the new room fills by regen. A same-slot swap is one change: the MP channel is set once from the new total, so swapping one +50 item for another at full MP keeps full MP. MP refills when a run starts (a data flag like `RefillOnRevive` and `RefillOnBossRoom`, default on), so an item equipped just before doesn't start the run below max; outside a run there is nothing to gain from that refill.
   - **Skill numbers** enter the use snapshot through `SkillTree.SetEffects`. Every percent from gear, runes (stat tiers) and set bonuses is summed per kind and applied once per use. Each source has its own data caps per kind (MP cost cut, cooldown cut, skill damage percent): gear up to 20%, runes and set bonuses together up to 15% (estimates), so a rune still adds on a fully geared character; the total is at most 35%, and the data checks run at that total. `SkillFeelTuning.MaxDamageShare` (2.5 times the LMB chain) stays a check on the skills' own data, without gear or runes, and the damage caps bound what they add on top.
   - **Wrath ends** add to the passives' in `PerfectGuardRoll(minAdd, maxAdd)`. The summed low end (base, passives, gear, runes, sets) is capped at a data share of `WrathTuning.Max` (estimate 20%), and the summed high end at another (estimate 25%; the base range is 800 to 1400 of 10,000). The shipped caps differ from these estimates (`config/item_tuning.tres`, set in M6.1c and M6.5b review): Wrath low end 10%, high end 18%, gear max MP 40% and set bonus max MP 5% of the base pool. They do nothing while the gauge is locked (before the advanced branch).
6. **When gear changes:** equipping and unequipping are allowed any time, in a run too; the next start of each skill takes the new numbers, and a running skill keeps its snapshot (M5.1d rule). Max MP changes at once (assumption 5).
7. **Drop tables:** one per enemy kind, on its kind data: a number of rolls, a "nothing" weight, entries (item id, weight, count range for materials), and rarity weights. The mid-boss and boss tables give more. All chances are placeholders, tuned at the playtest (outline: "chances tuned later"). The training dummy and sparring post drop nothing; enemies spawned with the dev console drop from their kind's table.
8. **Loot randomness:** every roll (what drops, its rarity, where it lands, enhancement success, chest contents) comes from an engine-free seeded generator in `Ashgate.Combat` with its own algorithm (not `System.Random` or `GD.Rand*`), so the same seed gives the same results on every .NET version, on the client and the server. A dungeon run takes its loot seed from the global RNG when it starts; outside a run (test room) a session loot generator is used; each player's enhancement rolls come from that player's own generator. Derived seeds (a chest's from the run seed and `PlayerId`, a player's enhancement seed from a session or `loot_seed` value and `PlayerId`) are mixed by a fixed function that is part of the generator's own algorithm (a SplitMix64 step), never `HashCode.Combine` or `GetHashCode`, which .NET seeds randomly per process. Live streams use the tagged form `LootRng.Derive(seed, playerId, stream)` (M6.1b review): a fixed salt per use (run ground loot, session ground loot, chest, enhancement) is mixed into the seed first, so one seed never gives two uses the same stream; shared ground loot passes `LootRng.SharedPlayerId` (0). So `loot_seed <n>` gives each player a different enhancement stream. Scenarios and the dev console set these seeds directly: the loot session holder has a test hook that sets the session seed, each player's enhancement seed, and the seed the next run starts with (used once, by the next run only; the run after it draws from the global RNG again), and that can replace an enemy kind's or a dungeon's drop table for the session (for scenarios that need a drop every time). The dev console's `loot_seed <n>` sets the same three seeds: the session's, every player's enhancement seed, and the next run's (once). The global RNG is seeded only once per scenario, so a scenario that compares two runs sets the run seed before each. In M8 the server owns the seeds.
9. **Ground drops:** they land scattered around the death point (seeded), inside the room's bounds (the dungeon rooms' bounds; the test room gets a bounds rectangle in its data), and settle on the floor below (a kill in the air drops to the floor). They stay until picked up or the scene changes. Every drop shows its rarity's beam.
   - **Pick up:** R takes the nearest drop within pickup range, measured horizontally (data, default 2 m, estimate) with a data height limit (default 1.5 m, estimate), one drop per press, in any state but dead or floored, without interrupting the current action. R is not buffered and not a sequence link (kept out of `InputBuffer.IsChainLink`): it is decided on the tick it is pressed. R is dropped like other presses while a panel holds the input gate.
   - **Claims on one tick** settle in order: by each player's distance to their own nearest drop in range that fits them, shortest first, then the lowest player id. Each claim takes the nearest drop in range that is still unclaimed and fits. A drop that doesn't fit a player passes to later claims. A material stack that fits only in part is taken in part: the player takes what fits and the rest stays on the ground as a smaller drop, which later claims on the same tick may take.
   - If nothing in range fits, the drop stays and a short "Inventory full" cue shows (placeholder text).
10. **Inventory:** 40 slots (data, estimate). The player can drop an item from the inventory to the floor, where it becomes a ground drop anyone may pick up (design.md: chest loot "never drops to the floor, unless the player drops it"). Equipped gear and placed runes don't take inventory slots.
11. **Enhancement:** levels +0 to +10 (data). Each attempt costs a data amount of one enhancement material (one material in M6, placeholder name, dropped by enemies and found in chests) and succeeds with a chance per target level that falls (data, estimate: 100% for +1 down to 25% for +10). Each level adds a data percent to the item's stats (estimate 10% per level; M6.4b replaced it with a flat amount per level per item, `ItemData.StatsPerLevel`, as planned on #52). design.md says "a failure costs materials or a level"; this plan reads that "or" as inclusive: the materials are paid on every attempt, so a failure for a target level of +1 to +5 costs the materials only, and a failure for a target level of +6 or higher (the level the attempt tries to reach; data, estimate) costs the materials **and** drops the item one level. The threshold is data and may be set above the max level, so "a failure never costs a level" is a data change if SR prefers it. An item is never destroyed and never goes below +0. Enhancing is allowed outside a run only, like the tree reset. With these estimates, reaching +10 takes about 112 attempts on average (designer's estimate, unmeasured); since items last for the session only, the release playtest reaches high levels with the dev console's `enhance` command.
12. **Runes:** a rune is an item with a skill id, a set id, a required level and a rarity; its effect per rarity is rune data (design.md: low tiers add stats, middle tiers add effects, Mythic changes the skill in a major way): Common and Uncommon change its skill's damage, cooldown or MP cost; Rare and Epic add an effect from what the engine already has (an extra hit, a higher launch, a pull-in, a larger hitbox); Mythic swaps in a variant of the skill held in the rune data. A higher tier keeps the lower tiers' stat change. A Mythic variant keeps the base skill's sequence, whether it may sit in a skillbar slot, and whether it needs a held direction. "Shock" and "extra projectiles" (design.md's other examples) aren't in M6: the engine has no shock effect and the Warrior has no projectiles. Only some Warrior skills get runes (placeholders), in two placeholder sets; at least one set covers 6 or more skills that one character can learn (base plus one branch), so every set bonus can be reached with shipped data.
13. **Rune board:** 9 slots (data). At most one rune per skill on the board. A rune for a skill not learned (including a skill of the other branch) can be placed but does nothing and doesn't count toward its set until the skill is learned. A set's count is its counted runes on the board; its bonuses at 3, 4, 5 and 6 pieces add up (each reached threshold's bonus applies), from the item stat set (assumption 5, its caps included). Once the first rune of a set is placed, the board shows that set's four bonuses with the reached ones marked (the preview). The board is a second tab of the skill window (K), since design.md's controls have no rune key, and changes to it are allowed outside a run only, like the tree reset.
14. **Reward chests:** a cleared run gives each player the chest count of that player's own final grade (`RunTracker.FinalGrade` for that player, then `GradeReward.Chests`), also a player who was out of revives at the clear; a failed run gives none. Each chest's contents are rolled from the dungeon's chest table when the grade is final (seeded by the generator's fixed mixing step over the run seed and the player's `PlayerId`, assumption 8), and shown when the player opens the chest on the results panel. A chest table's rolls are capped at the inventory size or less (sanitizing). The loot goes straight into the inventory. A chest whose loot doesn't fit, and every chest still unopened when the scene changes (also when Return is pressed at once), stays with the player (session) as a pending chest, openable from the inventory window once there is room.
   - **Results panel after a clear:** so the final boss's drops can still be raced for, the results panel (`RunResultsPanel`) doesn't take the input gate on its own: after the clear it shows as a small banner that leaves the game playable and says the player can click it to open the results (placeholder text, `PROVENANCE.md` row added with it in M6.2b), and opens fully (taking the gate, with chests and Return) when no ground drops are left in the room, or when the player clicks the banner (Ctrl shows the cursor), whichever comes first. The run failed panel is unchanged. The banner doesn't count in `RunEndPanel.AnyOpen` until the panel opens fully, so the revive panel still shows over it; a death after the clear doesn't use up a revive (`PlayerLife` counts deaths only while the run is running). A click before the grade is final opens the panel, which shows the chests once they are rolled.
15. **No currency in M6:** no gold, shops or selling; the only economy is the enhancement material. (`ashgate-backend/docs/backend.md` lists "currency" as character data; nothing in design.md defines one.)
16. **Placeholders only.** Item, material, rune and set names and descriptions, rarity names and colours, and UI labels are placeholder text, recorded in `PROVENANCE.md`. Drops, beams and chests are Godot primitives. Gear doesn't change how the character looks in M6.

## Questions for SR

Posted on #52, phrased so "yes" accepts what the plan does. Non-blocking: M6 runs with the recommended option meanwhile.
1. **Skill tree reset cost** (outline, M5 assumption 11): the reset stays free in M6, outside a run only, as in M5. Options: (a) free (recommended: design.md has no currency, and a material cost would compete with enhancement, the only sink for materials); (b) a material cost per reset; (c) a new currency, which needs a design.md change. A "no" picks (b) or (c) as a follow-up task.
2. **Runes for unlearned skills** (assumption 13, designer review): a rune for a skill the character hasn't learned, including a skill of the other branch, doesn't count toward its set. Recommended: otherwise any character reaches every set bonus by filling the board with runes it can't use.
3. ~~**Caps on gear**: one shared 30% cap.~~ Replaced by question 6 in review round 2.
4. **Chests for a player out of revives** (assumption 14, designer review): a player out of revives when the party clears still gets chests at their own grade. Recommended: the grade already counts the revives against them.
5. **Results panel waits** (assumption 14, designer review): after a clear, the results panel stays a banner that doesn't take input until the room's drops are gone or the player clicks it. Recommended: today it takes the input gate 90 ticks after the clear and its Return button frees the floor, so the final boss's drops couldn't be picked up.
6. **Caps per source** (assumption 5, designer review round 2; replaces question 3): each kind of percent (cooldown cut, MP cost cut, skill damage) is capped per source: gear up to 20%, runes and set bonuses together up to 15% (data, estimates), 35% in all; the perfect-guard roll's low end is capped at 20% of the gauge and its high end at 25%. Recommended: one shared cap would make stat runes and set bonuses worthless on a fully geared character.
7. **Two kinds of data checks** (rules for every task, designer review round 2): hard limits that hold with gear and runes at their caps (freeze budget, protected ticks, boss dodge checks, ultimate safety), and feel targets (Wrath rooms per fill, MP rotation, damage share) that stay measured on gear-free data, with one-sided bounds for gear (the gauge never fills more than once per room; MP never lasts longer than the level-cap bound). Recommended: gear is meant to change the feel numbers, but must never break a hard limit.
8. **Solo juggles with gear** (designer review round 3): gear, runes and sets may cut a launching skill's cooldown by up to 35% (worst case in the shipped data: the launcher's rank 5 cooldown of 126 ticks becomes about 82; Rising Slash's rank 5 cooldown of 372 ticks, or 312 with its "quick" pick (-60), becomes about 242, or about 203; the airtime this allows is unmeasured), so one player may keep a target in the air longer than with gear-free data. The plan keeps SR's M5 answer (M5 question 10, 2026-12-13: no landing-gap check, "skills may keep an enemy in the air indefinitely") and adds no solo juggle limit. The designer recommended a hard limit instead: with gear and runes at their caps, one player's launching skills at their shortest cooldowns leave a gap where a launched target lands within a data time (parties could still juggle without limit). A "no" adds that limit to the hard limits as a follow-up (or caps cooldown cuts on launching skills).

## Rules for every M6 task

- **M3 to M5 rules still hold:** the clocks, scenarios keyed off observed state, the authority boundary (ADR 0004), tunables in data with sanitizing, activations ended in `_ExitTree`, and skill presses dropped with clicks.
- **Engine-free first.** Items, rarity, drop tables, the loot generator, ground loot claims, the inventory, equipment, enhancement, the rune board, set bonuses and reward chests live in `Ashgate.Combat`, with unit tests. Godot code is data resources, nodes for drops and beams, panels, HUD and glue. The servers (M8) will run the engine-free parts.
- **The server decides loot** (design.md, Architecture). Every roll takes an explicit seeded generator (assumption 8), never `GD.Rand*`, `System.Random` or the clock. The ban is on rolls: a run's loot seed may still be drawn from the global RNG when the run starts (assumption 8), since the scenario runner seeds it. The same seed and the same inputs give the same results; unit tests pin a seed's results. Client-side UI only asks (equip, enhance, place a rune, pick up, open a chest); the engine-free rules decide and say why a request is refused.
- **Co-op ready.** Inventory, equipment, rune board and chests are per player. Code that picks or counts players takes a list of players.
- **Skill numbers only through the snapshot.** Gear, enhancement and runes change skill numbers only through the use snapshot (`SkillTree.SetEffects` for number changes, the resolve step for rune hit changes), so a running skill keeps its numbers and the resolver keeps reading the numbers a use carries (ADR 0004).
- **Data checks with gear and runes** (question 7):
  - **Hard limits** hold with the shipped gear at its strongest (Mythic, +10, up to the total caps of assumption 5) and the passives at max rank, as M5.5c does: `SoloFreezeDensityTests` (freeze budget), the protected-ticks cap, `MidBossDataTests` and `FinalBossDataTests` (dodge checks for a player committed to a swing, dealt hit-stop), `UltimateBossSafetyTests`. For runes, these try each rarity's version of each runed skill (a Rare extra hit and a Mythic variant are different skills, so no single "strongest" board stands for them all), with the set bonuses at their caps. Their bounds don't move: when a hard limit fails with gear or runes, the gear or rune data changes. There is no landing-gap (juggle) limit, per SR's M5 answer; question 8 asks whether gear changes that.
  - **Feel targets** stay measured on gear-free data: `SkillFeelTests`' MP rotation band and `SkillFeelTuning.MaxDamageShare`, and `WrathFeelDataTests`' rooms per fill. With gear and runes at their caps they get one-sided bounds only: the Wrath gauge fills at most once per room (data, estimate), and a full MP pool lasts at most `SkillFeelTuning.MaxSustainedSecondsAtCap` (the bound the level-cap check already uses).
- **Placeholders** for every player-facing text, recorded in `PROVENANCE.md`.
- **Test room stays.** The training dummy, sparring post, practice strip and dungeon archway keep working, and their scenarios keep their intent.

## Stored shape (for backend M7.3c)

What M6 holds per character, so M7.3c can store it without reshaping (the backend plan refines M7.3c after M6.1a, M6.3a, M6.4a and M6.5a merge):
- **Items:** one list of owned item instances: instance id (issued by the authority, unique across every character, and kept when an item moves to another character through the floor or, later, a trade; a merged stack keeps the target's id, a split-off part gets a new one), item definition id (the game's id rules), rarity (one of the five tiers, exact case), enhancement level (gear: 0 to the data max) or count (materials: 1 to the stack max; gear and runes: 1), and where it is: an inventory slot, an equipment slot name, or a rune board slot (1 to the board's slot count). Each item is in exactly one place, and each place holds at most one item.
- **Pending chests:** the unopened chests (assumption 14), each a list of rolled contents (item definition id, rarity, count). They are owned rewards, so M7.3c stores them with the items.
- **Enhancement generator** (M6.1b review, question on #52): each character's enhancement `LootRngState` is stored (and saved after every attempt), or the server draws a fresh seed for it each session. It is never derived from stable values alone (a fixed seed and `PlayerId`), or the stream would restart at the same point each session and players could learn its results. The state is four unsigned 64-bit numbers; the backend's signed bigint holds each one reinterpreted as signed (the same 64 bits), or they are stored as 16-digit hex. An all-zero state is refused (`LootRng.TryRestore`), and the server then seeds a new generator.
- **Derived, not stored:** item stats, set bonuses and the rune board's effects (game data, like skill points in M7.3b).
- No currency (assumption 15).

The game server checks the game rules (level requirements, one rune per skill, enhancement odds); the backend checks only the shape invariants (no negative counts, each item in one place, ids well formed).

## Not in M6

- Saving items (M7.3c) and server-decided loot over the network (M8.6).
- Trading between players (M8.7); no auction house (design.md).
- Currency, shops, selling (assumption 15).
- Consumables and quick slots.
- Gear visuals on the character, and real item models or icons.
- Shock and extra-projectile rune effects (assumption 12).
- Armor set bonuses (design.md: none for now; the rune set is the class set).
- Final drop chances and enhancement odds (release playtest).
- Items that grant extra revives (design.md backlog).

## Dependency graph

```
Start:            M6.1a

M6.1a                  ──► M6.1b, M6.3a
M6.1b + M6.3a          ──► M6.2a, M6.4a, M6.6a
M6.3a                  ──► M6.5a
M6.1a + M6.1b          ──► M6.1c
M6.1c + M6.5a          ──► M6.5b
M6.1c + M6.3a          ──► M6.3b
M6.2a + M6.3b          ──► M6.2b
M6.2b + M6.3b          ──► M6.3c
M6.3c + M6.4a          ──► M6.4b
M6.3b + M6.5b          ──► M6.5c
M6.3c + M6.6a          ──► M6.6b
```

How the graph runs:
- The first chat is engine-free, then data. M6.1a comes first: everything else names items and rarity. M6.1b (drop tables, the generator) and M6.3a (inventory and equipment) then run together; M6.2a (scatter), M6.4a (enhancement rolls) and M6.6a (chest rolls) need both the generator and the inventory, M6.5a only the inventory. M6.1c puts the item and drop data into Godot resources once the tables exist; M6.5b follows M6.5a and M6.1c, since its shipped runes are items read by M6.1c's loader.
- The second chat starts with M6.3b (the session holder and equipment wired into the player), then M6.2b (drops in the game, the gate). The inventory window (M6.3c) needs pickups to show and drops to drop to; enhancement (M6.4b) and chests' "open later" (M6.6b) live in that window. The rune board (M6.5c) needs the session holder and the rune effects.

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines):
- M6.1b, M6.3a: shared item test helpers.
- M6.2a, M6.4a, M6.5a, M6.6a: the inventory's add and remove calls.
- M6.3b, M6.5c: `SkillTree.SetEffects` and the player's effect sum (gear vs runes).
- M6.3c, M6.4b, M6.6b: the inventory window.
- M6.5c and the skill window (`SkillWindow`, `SkillWindowView`).
- M6.2b and M6.6b: `RunEndPanel`, `RunResultsPanel`, `DungeonRun` (the banner after the clear vs the chests).
- M6.2a and M6.6a with M6.4a: M6.1b's generator calls.

## M6.1a: Items and rarity (engine-free)

Depends on: none  
Gate: none

- **Rarity** (assumption 2): the five tiers in order, comparable.
- **`ItemData`** (assumption 3): id (lower case, digits, dots and underscores, like skill ids), kind (gear, material, rune), required level, max stack (materials), for gear the equipment slot and the stats per rarity. Sanitizing like `SkillData`: bad values back to defaults with one line each; gear without a slot, a material with stats, duplicate ids, and gear stats that fall as the rarity rises are refused.
- **`ItemStats`** (assumption 5): the closed set (max MP, skill damage percent, skill MP cost percent, skill cooldown percent, Wrath roll low and high ends), with `Plus` for sums and `Sanitized` limits like `PassiveEffects`.
- **Caps** (assumption 5, question 6), in a tuning record with sanitizing: per source and per kind (skill damage percent, MP cost cut, cooldown cut): gear up to 20%, runes and set bonuses together up to 15% (from M6.5a; estimates); and the summed Wrath low and high ends as shares of `WrathTuning.Max` (estimates 20% and 25%). Each kind is summed over all sources after their caps and applied once per use.
- **Snapshot effect:** `ItemStats` gives one `SkillEffect` (damage, MP cost and cooldown only). Working assumption: an item damage percent joins the passives' and the buff's so they round once, as `SkillTree.UseEffects` does for the buff.
- **Damage share:** `SkillFeelTuning.MaxDamageShare` stays a gear-free check on the skills' own data; the damage caps bound what gear and runes add (assumption 5).
- **`ItemInstance`:** instance id, definition id, rarity, enhancement level or count. Its stats are the definition's at its rarity (enhancement scaling is M6.4a's; until then level 0).

Acceptance (unit tests):
- Sanitizing: each bad value fixed with one line; the refused shapes refused.
- An instance's stats are its definition's at its rarity; two items' stats add; the sum stays inside the limits.
- The snapshot effect lowers MP cost and cooldown by its percent (never below the limits the snapshot already keeps) and raises damage; with passives and a buff the damage percent rounds once (a case where rounding twice gives a different number).
- Each cap holds: items whose cooldown cuts add up to 50% are cut to the gear cap (20%), the same for MP cost and damage; with gear at its cap, a rune source adding 10% lowers the cooldown further (30% in all), and runes and sets stop at their own cap (35% in all); two 10% cuts are applied as one 20% cut, not one after the other.
- The Wrath ends from items and passives together keep low ≤ high after `PerfectGuardRoll`, and each end stays at or under its cap.
- Item damage stays in the skill snapshot: the snapshot effect is the only damage output of `ItemStats` (M6.3b checks in the game that basic attacks don't get it).

## M6.1b: Drop tables and the loot generator (engine-free)

Depends on: M6.1a  
Gate: none

- **Loot generator** (assumption 8): a small seeded generator with its own algorithm, its state a plain value that can be copied (so a server can save it); integers in a range and weighted picks; and its fixed seed-mixing step (a SplitMix64 step) for derived seeds, used instead of `HashCode.Combine` or `GetHashCode`. A seed and a `PlayerId` combine as `SplitMix64(SplitMix64(seed) + playerId)`: the seed is mixed first and the id added before the second mix, so seed 1 with player 2 and seed 2 with player 1 give different seeds. Live streams use the tagged form, `SplitMix64(SplitMix64(seed ^ salt) + playerId)` with a fixed salt per use (M6.1b review).
- **`DropTable`** (assumption 7): rolls, a "nothing" weight, entries (item id, weight, count range), rarity weights; `Roll(generator)` gives the drops (definition id, rarity, count). A gear or rune entry's rarity is rolled from the table's rarity weights; a material keeps its definition's rarity.
- Sanitizing: weights at least 0, at least one entry with a weight, count ranges ordered, entries naming unknown items dropped with one line each (checked against the item list).

Acceptance (unit tests):
- The generator: the same seed gives the same sequence (a pinned sequence for one seed); a copied state continues identically; ranges are inclusive and never leave their bounds over many draws.
- Seed mixing: run seed 1 mixed with `PlayerId` 1 gives a pinned first value; `PlayerId` 1 and 2 under one seed give different streams; seed 1 with player 2 and seed 2 with player 1 give different values.
- A table rolled 100,000 times from one seed gives each entry and rarity within 1 percentage point (absolute) of its weight share; an entry with weight 0 never drops; "nothing" works.
- The same seed and table give the same drops twice.

## M6.3a: Inventory and equipment rules (engine-free)

Depends on: M6.1a  
Gate: none

- **Inventory** (assumptions 3 and 10): a data number of slots; add (materials fill existing stacks first), remove, move, split a stack; "has room for" a list of items, so pickups and chests can ask before they take.
- **Equipment** (assumptions 4 to 6): one item per slot; equip (needs the slot's kind and the required level; a filled slot swaps its item back into the inventory), unequip (needs a free inventory slot). Each refusal has a reason. A same-slot swap is one change: one effect-sum update and one revision, never an unequip followed by an equip, so the MP channel is set once from the new total. The item max channel in `MpPool` (assumption 5's rule) is engine-free and built here; M6.3b wires it to the player.
- **Effects:** the equipped items' `ItemStats` sum, recomputed only after a change, with a revision number the player can watch (as `SkillTree.Revision`).
- **Instance ids** (assumption 3): issued by one authority counter shared by every player's holder (M8: the server's), never a counter per holder; an item keeps its id when it changes hands.

Acceptance (unit tests):
- Adding into full and partial stacks, a full inventory refusing, "has room for" agreeing with what an add would do.
- Remove (a whole item and part of a stack), move (to an empty slot and onto a slot that swaps), and split a stack (into a free slot; refused with no free slot or a split of 0 or the whole stack).
- Instance ids: two holders created from one authority never issue the same id; when player A's item goes to player B (removed from A, added to B), B holds two distinct items with their own ids.
- Stack ids: merging a stack into another keeps the target's id and retires the incoming one; picking up 5 of a 12-stack into a new slot gives the 5 a new id while the 7 on the floor keeps the original; after a split, every id across the holders and the floor is unique; a whole ground stack that tops up an existing stack and puts the rest in a new slot keeps its id on the new slot.
- Equip and unequip with each refusal reason; a swap is one change (one revision, one effect-sum update);
- MP on a swap, with the item max rule of assumption 5 (base max 100): at 150/150 with a +50 item, swapping in another +50 keeps 150/150; swapping +60 for +50 at 160/160 clamps to 150/150; swapping +50 for +60 at 150/150 gives 150/160; a level drop below an equipped item's requirement keeps it equipped but adds nothing until the level is reached again (working assumption, as M5.4a's `KeepBranchFor` keeps state on a level-down).
- The effect sum changes only after an equip change and matches the items' stats.

## M6.2a: Ground loot rules (engine-free)

Depends on: M6.1b, M6.3a  
Gate: none

- **Ground drops** (assumption 9): each with an id, the item it holds, its place and the tick it landed. Drops from one death are scattered by M6.1b's generator around the death point, inside the bounds the caller gives (the room); the caller settles them onto the floor.
- **Range:** horizontal distance up to the pickup range, and a height difference up to the data limit.
- **Claims** (assumption 9): a claim names the player, their place and the tick. Claims on one tick settle in order: by each player's distance to their own nearest drop in range that fits them, shortest first, then the lowest player id. Each claim takes the nearest drop in range that is still unclaimed and fits that player's inventory; a drop that doesn't fit passes to later claims. A material stack that fits only in part is taken in part (the part taken gets a new instance id, assumption 3), and the rest stays as a smaller drop with the same place and id, which later claims on the same tick may take. A claim with nothing in range that fits gets a "full" outcome (when something was in range) or "nothing".
- **Dropping from the inventory:** an item removed from a player's inventory becomes a ground drop at their feet, keeping its instance id.

Acceptance (unit tests):
- Two players claiming one drop on the same tick: the nearer gets it; at equal distance, the lower id.
- Two drops in range of both: the winner takes the nearer, and the loser takes the second drop.
- A winner whose inventory is full passes the drop to the next claim.
- Three players and two drops, placed so that ordering by distance to the nearest drop gives another order than ordering by distance to one drop: the claims settle in the first order, and each drop goes to the player that order says.
- A partial pickup's remainder is taken by a later claim on the same tick.
- A partial stack: with room for 5 of a 12-stack, the player takes 5 and a 7-stack stays.
- A claim out of range (horizontally, or above the height limit) takes nothing; one in range of two drops takes the nearest.
- Scattered drops all lie inside the bounds, and the same seed gives the same places.

## M6.4a: Enhancement rules (engine-free)

Depends on: M6.1b, M6.3a  
Gate: none

- **`EnhancementTuning`** (assumption 11): max level, the chance per target level, the materials per attempt per level, the stat percent per level, and the target level from which a failure also drops a level (default +6). Sanitizing keeps the chances falling (each at most the one below) and between 0 and 100%; the level-loss threshold may be above the max level (then a failure never costs a level).
- **Attempt:** takes the item, the player's inventory and M6.1b's generator; refuses without enough materials, at max level, or during a run (reason); otherwise uses up the materials and rolls. Success raises the level; a failure for a target level below the data level costs the materials only, and from it on also drops one level, never below +0, and never removes the item.
- **Scaling:** an instance's stats at enhancement level L are its rarity's stats plus L times the data percent (rounded per stat).

Acceptance (unit tests):
- One seed's sequence of attempts gives pinned results; a 100,000-attempt run at each level succeeds within 1 percentage point (absolute) of its chance.
- Each refusal reason; materials are used up on success and failure; a failed attempt at +5 (from +4) keeps +4, a failed attempt at +6 (from +5) drops to +4; nothing ever destroys or removes the item.
- Stats scale with the level; an equipped item's enhancement changes the equipment's effect sum, still inside the caps (M6.1a).

## M6.5a: Rune board and set bonuses (engine-free)

Depends on: M6.3a  
Gate: none

- **`RuneData`** (assumption 12): the skill id, the set id, the required level, and per rarity its effect: for this task the number changes only (damage, cooldown and MP cost percent for its skill, as a `SkillEffect` that only touches that skill). A higher tier keeps the lower tiers' stat change (sanitizing). Runes are items (M6.1a's `ItemData` with kind rune); the rune fields sit on the item definition, so there is one item format.
- **`RuneSetData`:** id, placeholder name, bonuses at 3, 4, 5 and 6 pieces from the item stat set.
- **Board** (assumption 13): a data number of slots (default 9); place a rune from the inventory, remove it back; refused: a second rune for the same skill, a full board, the rune's required level not reached, no inventory room on removal, or a change during a run. The board's effects: each counted rune's for its skill plus every reached set bonus; the percents join gear's under M6.1a's caps, summed and applied once.
- **Counting:** a rune for a skill the character hasn't learned (another branch's included) changes nothing and doesn't count toward its set.
- **Preview:** for each set with at least one rune on the board, its four bonuses with the reached ones marked.

Acceptance (unit tests):
- Each refusal reason; place and remove keep the inventory and the board consistent.
- Set counts and the reached bonuses at 2, 3, 4, 5 and 6 runes; two sets mixed; bonuses add up; with gear at its cap, a Common cooldown rune still lowers its skill's cooldown, and runes plus sets stop at their own cap.
- A rune's effect changes only its own skill's snapshot; a rune for a skill the player hasn't learned changes nothing and doesn't count: three runes of a set, one for an unlearned skill, don't reach the 3-piece bonus; learning that skill reaches it.
- The preview lists exactly the sets on the board, with the right bonuses marked.

## M6.6a: Reward chest rules (engine-free)

Depends on: M6.1b, M6.3a  
Gate: none

- **`RunChests`** (assumption 14): when the grade is final (`RunTracker.IsGradeFinal`), each player of a cleared run gets the chest count of their own final grade (`RunTracker.FinalGrade` for that player, then `GradeReward.Chests`), also a player out of revives at the clear; each chest's contents are rolled from the dungeon's chest table with a generator seeded by the generator's fixed mixing step (assumption 8) over the run seed and the player's `PlayerController.PlayerId`, so close seeds and ids don't give related sequences. Claimed once per player, like `RunExp`. A failed run gives none.
- **Keys:** the chests, the claim record and the pending chests are keyed by the stable `PlayerId`, not the node instance id `RunTracker` and `RunExp` use (it changes with every scene); the caller maps one to the other while the run lasts.
- **Chest table:** M6.1b's `DropTable`, with its rolls capped at the inventory size or less (sanitizing), so an empty inventory always fits one chest.
- **Opening:** puts a chest's contents into that player's inventory if they all fit, else refuses and the chest stays unopened. Every chest not opened is pending: it stays with the player and can be opened later.

Acceptance (unit tests):
- Each grade gives its chest count; two players with different grades get their own counts; a failed run gives none; claiming twice gives nothing more.
- The same seed gives each player the same contents twice; two players' chests are rolled independently (one player's opening order doesn't change the other's); the same `PlayerId` gives the same contents whatever its node instance id.
- Opening with no room refuses and keeps the chest pending; with room, the inventory holds exactly the contents.
- A chest table with more rolls than the inventory size is cut to it, with one sanitizing line.

## M6.5b: Rune effects that change a skill (engine-free, data)

Depends on: M6.1c, M6.5a  
Gate: none

- **Middle tiers** (assumption 12): a Rare or Epic rune's effect may add hits, raise the launch height, add a pull-in or scale the hitboxes (the `SkillModifier` fields). They apply in `SkillData.TryResolve` after the picks and before the effects, for the rune's skill only.
- **Mythic:** the rune data holds a variant of its skill (its own frames and hits, same id and role, kept inside the skill's sanitizing); while the rune is on the board, that skill resolves from the variant. The variant keeps the base skill's sequence, whether it may sit in a skillbar slot, and whether it needs a held direction (sanitizing refuses a variant that changes them).
- **Attack ids** (ADR 0004: one id stands for one set of data): a hit a rune adds, or a Mythic variant's hits, get ids naming the skill, the hit and the rune; ADR 0004 gets a line for it.
- **Shipped data** (`PROVENANCE.md`): rune items in `config/items/` read by M6.1c's item loader (no second item format), and the set data next to them. Placeholder runes in two placeholder sets, each rune with an effect at every rarity, and one Mythic variant. At least one set covers 6 or more skills one character can learn (base plus one branch), so its 3, 4, 5 and 6-piece bonuses can all be reached with shipped data.
- The shipped runes pass the hard limits (rules for every task): each rarity's version of each runed skill, with the set bonuses and gear at their caps; and the feel targets' one-sided bounds.
- Each rune version that changes hits (a Rare or Epic extra hit, a Mythic variant) is also checked as its own skill data, gear-free, against `SkillFeelTuning.MinDamageShare` and `MaxDamageShare` (damage per tick between 0.5 and 2.5 times the plain LMB chain's).

Acceptance (unit tests):
- A Rare rune with an extra hit adds exactly that hit with its own id; the other skills are unchanged.
- A Mythic rune's skill resolves from its variant; removing the rune restores the skill; a variant with another sequence is refused.
- Ids are unique and stable across ranks, picks and runes.
- Shipped data: a set reaches its 6-piece bonus with six runes for skills of base plus one branch.
- A Mythic variant at 3 times the LMB chain's damage per tick fails the damage-share check.
- The hard limits (`SoloFreezeDensityTests`, the protected-ticks cap, `MidBossDataTests`, `FinalBossDataTests` and `UltimateBossSafetyTests`) pass with every rarity of every shipped rune, and so do the feel targets' one-sided bounds (Wrath at most one fill per room, MP sustain at most `SkillFeelTuning.MaxSustainedSecondsAtCap`), while `MaxDamageShare`, the MP rotation band and rooms per fill stay measured without gear; each fails on rune data shaped to break it (an extra hit that breaks the freeze budget).

## M6.1c: Item and drop data in the game

Depends on: M6.1a, M6.1b  
Gate: none

- Godot resources for items (`config/items/*.tres`, one item format for gear, materials and, from M6.5b, runes) and drop tables, read into the engine-free records with sanitizing lines logged, like `SkillFile`. Drop tables sit on `EnemyKindData` (one per kind) and a chest table per dungeon. The tuning with M6.1a's caps is a data file too.
- **Shipped data** (placeholders, `PROVENANCE.md`): at least one gear item per equipment slot with stats per rarity, the enhancement material, and a drop table per enemy kind (assumption 7; the bosses give more).
- A load-time check: every item a table names exists.
- **Data checks with gear** (rules for every task): the hard limits run with the shipped gear at Mythic, summed up to the caps (M6.4b adds +10); the feel targets stay gear-free (`SkillFeelTuning.MaxDamageShare`, the MP rotation band, rooms per fill), with their one-sided bounds checked with gear.

Acceptance:
- Unit test (shipped data): every item and table loads without sanitizing lines; every table names known items; every gear slot has at least one item.
- Unit test: the hard limits (`SoloFreezeDensityTests`, the protected-ticks cap, `MidBossDataTests`, `FinalBossDataTests` and `UltimateBossSafetyTests`) pass with the shipped gear at its strongest (each item at Mythic, the sums at their caps), and so do the feel targets' one-sided bounds (Wrath at most one fill per room, MP sustain at most `SkillFeelTuning.MaxSustainedSecondsAtCap`), while `MaxDamageShare`, the MP rotation band and rooms per fill stay measured without gear.
- Scenario: the game boots with the data and logs no errors (`boot` and the dungeon scenarios keep passing).

## M6.3b: Equipment in the game

Depends on: M6.1c, M6.3a  
Gate: none

- **Session holder** (assumption 1): one inventory and equipment per `PlayerController.PlayerId`, kept outside the player node, with the one instance id counter for all players (assumption 3) and the loot generators (assumption 8), reset by the scenario runner before each scenario (next to `SkillSession.Reset()`). Its test hook sets the session seed, each player's enhancement seed and the next run's loot seed.
- **Wiring:** the equipped items' sum feeds `SkillTree.SetEffects` (skill numbers), a new item channel in `MpPool` (max MP) where raising the max never raises current MP and lowering it only clamps, set once per equipment revision from the new total (assumption 5), and the Wrath roll (`PlayerWrath.OnHitTaken` takes the passives and items together, under both end caps). The player picks up changes by revision, as `SyncPassives` does. Basic attacks don't get item damage (`PlayerController.DamagePercent` stays passives plus the buff). A new `MpTuning` flag, `RefillOnRunStart` (default on), refills MP when a run starts: every player of the run, on the tick the run starts (the `Started` event that `DungeonRun` raises through `DungeonRunFlow.PlayerPassedStart` when the first living player crosses the start), not only the player who crossed.
- **Playtest note** (for the PR): players without gear now also start every run at full MP, a small change from M5, where MP carried over from the test room.
- **Dev console** (debug only): `give <item> [rarity] [count]`, `equip <item>`, `unequip <slot>`, `items` (lists inventory and equipment), `loot_seed <n>`.

Acceptance:
- Scenario: equipping an item with +X% skill damage makes the next launcher hit on the dummy deal the expected damage; a skill started before the change keeps its numbers.
- Scenario: with the same item, an L1 on the dummy deals the same damage as without it.
- Scenario: an item's max MP shows in the MP bar at once; unequipping takes it off and keeps current MP inside the max.
- Scenario: the test hook and `loot_seed <n>` each set the session seed, every player's enhancement seed and the next run's seed: setting the same seed twice and killing the same enemy rolls the same drops in the test room both times, the next run uses the set seed, and the run after it draws a new one from the global RNG; a drop table replaced through the hook is the one rolled.
- Scenario: with a +50 MP item equipped in the test room just before entering the dungeon, the run starts at full MP (`RefillOnRunStart`). Every player of the run is refilled on that tick, also one who hasn't crossed the start: checked with a second player node in the scenario if the scene can hold one, otherwise by a test of the refill over the run's player list.
- Scenario `mp_item_toggle_gives_no_mp`, with regen paused and a +50 MP item: starting at 0 MP, and again starting at 20 MP (between 0 and the item's bonus), unequipping and re-equipping it several times on consecutive ticks never raises current MP: it ends where it started.
- Scenario: with an item widening the Wrath roll, a perfect guard's roll lies in the new range (`PlayerWrath.LastRoll`).
- Scenario: inventory and equipment survive the switch from the test room into the dungeon.

## M6.2b: Ground drops in the game

Depends on: M6.2a, M6.3b  
Gate: SR playtest

- On an enemy's death, its kind's table is rolled (assumption 8: the run's loot generator in a dungeon, the session's in the test room) and the drops land scattered inside the room and settle on the floor below, as small primitive objects with a rarity beam (colour and height from data). The test room gets a bounds rectangle in its data for the scatter.
- R becomes a pick-up command (`CommandTranslator`), dropped by the input gate like other presses, but kept out of the input buffer's sequences (`InputBuffer.IsChainLink`) and not buffered: it is decided on its tick. The engine-free claim rule decides; the item goes into the inventory; "Inventory full" (placeholder) shows when it doesn't fit.
- A short HUD line names what was picked up (placeholder text).
- **After the final clear** (assumption 14): the results panel (`RunResultsPanel`; the run failed panel is unchanged) shows as a banner that doesn't take the input gate until no ground drops are left in the room or the player clicks it, so the final boss's drops can be picked up before Return changes the scene. The banner doesn't count in `RunEndPanel.AnyOpen` until the panel opens fully.

Acceptance:
- Scenario: killing a grunt with a seeded table that always drops leaves a drop with a beam of its rarity's colour inside the room, on the floor; pressing R in range puts it into the inventory and removes it from the ground; out of range nothing happens.
- Scenario: a grunt killed in the air (launched) leaves its drops on the floor below.
- Scenario: with a full inventory, R leaves the drop and shows the cue.
- Scenario: two drops in range: R takes the nearer.
- Scenario: R while attacking doesn't cut the attack short.
- Scenario `pickup_press_keeps_sequences`: an R press between the S and the LMB of `S+LMB` still fires the launcher.
- Scenario `boss_drops_claimable_after_clear`: after the final boss dies with a table that always drops (set through the loot session's test hook), the player walks to the drops and picks them all up with R; the results panel takes the input gate only after the last one is picked up.
- Screenshot of drops of several rarities with their beams.

## M6.3c: Inventory window

Depends on: M6.2b, M6.3b  
Gate: none

- I opens a `GatedPanel` with the inventory grid, the equipment slots and the item's stats (placeholder layout and text). Click an item to select it; buttons to equip or unequip, drop to the floor (it lands at the player's feet as a ground drop) and split a stack. No drag and drop (as the M5 skillbar).
- The window shows the equipment's summed effects (max MP, skill damage, cost, cooldown, Wrath range).

Acceptance:
- Scenario: I opens and closes the window and the input gate holds gameplay keys while it is open.
- Scenario: equip and unequip through the window change the equipment and the effects shown; a refused equip shows its reason.
- Scenario: dropping an item from the window puts it on the ground, and R picks it up again.
- Screenshot of the window with gear equipped.

## M6.4b: Enhancement in the game

Depends on: M6.3c, M6.4a  
Gate: none

- The inventory window gets an enhance action for the selected gear: it shows the current level, the chance, the materials needed and what a failure costs, and the result after the attempt (placeholder text). Disabled during a run, with the reason as its tooltip (like the tree reset).
- The player's enhancement generator is seeded per session (assumption 8); scenarios set its seed through the loot session's test hook.
- Dev console: `enhance <slot> [level]` sets an equipped item's level directly (the release playtest's way to high levels, assumption 11).
- The data checks' gear (M6.1c) now runs at Mythic and the max enhancement level.

Acceptance:
- Unit test: the hard limits named in M6.1c pass with the shipped gear at Mythic and +10, the sums at their caps, and so do the feel targets' one-sided bounds.
- Scenario: with the session's generator seeded, an attempt at +1 succeeds, uses up the materials and raises the shown stats; an equipped item's change reaches the next skill's numbers.
- Scenario: a failed attempt for a target level of +6 drops the item from +5 to +4 and keeps it; a failed attempt for +5 keeps +4.
- Scenario: the action is disabled during a run.
- The old freeze search (rule in the M6.9 entry's "Settled in review") is run in Release before and after the change, and the PR body shows both runs `Passed` with 0 jobs differing.

## M6.5c: Rune board in the game

Depends on: M6.3b, M6.5b  
Gate: none

- The skill window (K) gets a rune board tab: 9 slots, the inventory's runes, place and remove buttons, refusal reasons, and the set preview (placeholder text). Changes are refused during a run.
- The board's effects join the use snapshot (number changes with the items' through `SkillTree.SetEffects`; hit changes and Mythic variants through the resolve step) and the max MP and Wrath sums.
- Dev console: `rune <rune> [rarity]` gives a rune; `board` lists the board.

Acceptance:
- Scenario: placing a stat rune for the launcher changes the launcher's next hit on the dummy; removing it restores it.
- Scenario: a Rare rune that adds a hit makes its skill land one more hit on the dummy, with its own attack id.
- Scenario: placing three runes of one set applies its 3-piece bonus and the preview marks it.
- Scenario: a second rune for the same skill is refused with its reason.
- Screenshot of the board with a set preview.

## M6.6b: Reward chests in the game

Depends on: M6.3c, M6.6a  
Gate: none

- The results panel shows the player's chests (count from the player's own grade) with an open action each; opening shows the contents and puts them into the inventory. A chest that doesn't fit stays unopened and moves to the inventory window's pending chests, which can be opened there once there is room. Every chest still unopened when the scene changes (also when Return is pressed at once) becomes pending.
- Rolled when the grade is final (two ticks after the clear), with the run's loot seed, keyed by `PlayerController.PlayerId` (M6.6a). A panel opened by a click on the banner before then shows the chests once they are rolled.

Acceptance:
- Scenario: a cleared run whose grade the scenario sets to S offers the S chest count; opening each puts its contents into the inventory and none on the floor.
- Scenario: a failed run offers no chests.
- Scenario: with a full inventory, a chest stays unopened, is listed in the inventory window, and opens there after space is made.
- Scenario: pressing Return as soon as it is enabled, with no chest opened, leaves every chest pending in the test room's inventory window.
- Scenario: the same seed gives the same chest contents in two runs; the scenario sets the run seed through the loot session's test hook before each run (the global RNG is seeded once per scenario).
- Screenshot of the results panel with opened chests.

## M6.9: Speed up the solo freeze search (tests only)

Depends on: none  
Gate: none

- `SoloFreezeDensityTests` searches every string by brute force: 8 to 10 min in Debug on SR's PC, 9 to 18 min in CI (the `freeze-search` job). Make it much faster without changing what it proves.
- Search rules stay as they are: the action set, `MaxWait`, `WindowStartLimit`, the "once" rule, the "two non-landing moves" rule and the cut-off. No shipped data changes. The CI job stays unless a change is needed.
- Prefer test-only changes. Engine code in `src/Ashgate.Combat` only if small and covered by its own xUnit tests, including a red-first test that a copy missing a field fails.

Acceptance:
- Measured before changing: where the search's time goes, and the cost of each option considered (PR body).
- For every searched set, the same number of strings tried, the same densest frozen-tick count and the same densest string as on `dev` before the change, under the same configuration (both runs in the PR body and `docs/progress.md`).
- The determinism check and the other facts in the file keep passing; a check inside the test catches a faster search that silently skips strings (red-first: it fails on a pruning rule that drops a valid branch).
- Timings on SR's PC in Debug and Release, before and after.

Settled in review (orchestrator decisions, 2026-12-20 and 2026-12-21; both on #52, non-blocking):
- What the main test catches is narrower than the acceptance line "catches a faster search that silently skips strings". It searches again from rest only the determinism sample (4 jobs), one deep job per set (6), every deep job that tried no string (240) and the job holding each set's densest string (6), and plays every 1000th string a job tries from rest (the spot check). Two blind spots follow:
  - Strings skipped in any other deep job pass: 1,688 deep jobs, 26.8 M of the 27.9 M strings, are searched only from copies.
  - A wrong result (a string played differently on from a copy) in such a job passes unless the spot check samples that string. It samples every 1000th try, so a wrong result on any of the other 999 of every 1000 tries in the 1,688 jobs passes, whatever the job's size. Jobs under 1000 tries are the case where it samples none: 195 jobs, 113,803 strings.
- The old search stays runnable on demand: `The_old_search_finds_what_the_copies_find_on_every_job_and_stays_under_the_budget` searches every job the old way (every string played from rest), must find what the copies find on each job (strings tried, densest frozen ticks, densest string), and runs the freeze budget check on the old search's own results. It is skipped unless `ASHGATE_OLD_FREEZE_SEARCH=1`, so the normal run and CI skip it. It closes both blind spots for the data and code it runs on.
- Rule for later tasks: a task whose diff against `origin/dev` touches any of these paths runs the old search in Release before and after its change: anything under `src/Ashgate.Combat/` or `config/`, or `tests/Ashgate.Combat.Tests/Ashgate.Combat.Tests.csproj`, `StateCopy.cs`, `Timing/SoloFreezeDensity*.cs` (the test and any file split from it), `Attacks/AttackSim.cs` or any `Shipped*.cs` there (skills, items, runes, boss data; the `Tres` reader is in `Skills/ShippedSkills.cs`). The check, from the repo root in Git Bash (any output line means the rule applies):
  `git diff --name-only --no-renames origin/dev...HEAD | grep -E '^(src/Ashgate\.Combat/|config/|tests/Ashgate\.Combat\.Tests/(Ashgate\.Combat\.Tests\.csproj|StateCopy\.cs|Timing/SoloFreezeDensity[^/]*\.cs|Attacks/AttackSim\.cs|(.+/)?Shipped[^/]*\.cs)$)'`
  The old search's command:
  `ASHGATE_OLD_FREEZE_SEARCH=1 tools/run-locked.sh dotnet test tests/Ashgate.Combat.Tests -c Release --filter "FullyQualifiedName~SoloFreezeDensityTests.The_old_search" --logger "console;verbosity=detailed"`
  It records both runs in its PR body and progress entry: per set, strings tried, densest frozen ticks and densest string, the "jobs differ" line (it must be 0) and the old search's fingerprint line ("fingerprint of every job's result", the first 16 hex digits (64 bits) of a SHA-256 over every job's densest frozen ticks, strings tried and densest string in job order), with each run's log path; the "before" log's `run-locked: start head` line names the merge base with `origin/dev`. The log must show `Passed ...The_old_search_finds_what_the_copies_find_on_every_job_and_stays_under_the_budget`; `Skipped` means the variable was not set. M6.4b's gear retune is the first such task. `--no-renames` lists a moved file under its old path too, so moving `AttackSim.cs` away still triggers it. For #237 itself, "before" is the `dev` baseline in the equivalence table, since the old-search test doesn't exist on `dev`; the rule applies from the next PR.
- The search's test files are the trigger paths outside `src/` and `config/` (the csproj, `StateCopy.cs`, `Timing/SoloFreezeDensity*.cs`, `Attacks/AttackSim.cs`, the `Shipped*.cs` files). A PR that moves code out of a trigger file adds the new file to the regex above; `Every_part_of_this_test_class_lives_where_the_old_search_rule_looks` fails when a part of `SoloFreezeDensityTests` is outside `Timing/SoloFreezeDensity*.cs`.
- When a diff touches the search's test files but nothing under `config/` or `src/Ashgate.Combat/`, the fingerprint must be the same before and after, or the PR body says why: a narrowing in code both searches share (`Lands`, `Once`, `Do`, `TakeHits`, ...) passes with 0 jobs differing, and the per-set totals all come from one string (`Left,Left,Launcher,Right,Left,Left` in every set), so they can stay the same too.
- No mutable static state in `Ashgate.Combat`: `StaticStateTests` holds every static field to a constant, a readonly value type, a read-only kind of object, or a reviewed entry with its reason.
