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
- **Max MP** (`MpPool.Max`): the tuning's max plus the level bonus (`SetMaxBonus`, from `ApplyLevelGains`) and the passives' (`SetPassiveMax`, from `PlayerController.SyncPassives`), capped. There is no channel for items yet. Max HP (`PlayerLife`) has the same two channels.
- **Wrath roll:** `WrathTuning.PerfectGuardRoll(minAdd, maxAdd)` takes changes to both ends and clamps them (low end 0 to max, high end at least the low end); the `PassiveEffects` overload feeds it the learned passives. `PlayerWrath.OnHitTaken` takes `PassiveEffects` today. The roll itself comes from `GD.RandRange` through the global RNG, which the scenario runner seeds (`ScenarioRunner.RandomSeed`, 1).
- **No engine-free RNG exists** in `Ashgate.Combat` (no `Random` or seed in its code).
- **Basic attacks' damage** gets `PlayerController.DamagePercent` (passives plus the Wrath buff) when the attack opens (`DamageBonus.Apply`, rounded per hit).
- **Grades and chests:** `GradeReward(ExpMultiplier, Chests)` per grade in `config/dungeon_grades.tres` (`GradeData.cs`; defaults S 4, A 3, B 2, C 1, D 1 chests, at most `GradeTuning.MaxChests` 20). `RunResultsPanel` shows the chest count only: "Chests are only shown; nothing is given yet." `RunExp` pays each player's run EXP once, when `RunTracker.IsGradeFinal` (two ticks after the clear); a failed run pays none. `RunExp` keys players by node instance id (`GetInstanceId`), `SkillSession` by `PlayerController.PlayerId`.
- **Kills:** `Room.EnemyKilled` reaches `DungeonRun.OnEnemyKilled`, which grants kill EXP to every player (`Players()`). `Enemy.Died` fires once per death. Per-kind data is `EnemyKindData` (`KillExp` and the rest), one `.tres` per kind in `config/enemies/` (grunt, ranged, heavy, midboss, boss). The training dummy and sparring post are not enemies.
- **Session holders:** `RunState` (static, the current `RunTracker`) and `SkillSession` (one `PlayerSkills` per player id: level, tree, skillbar, MP and cooldowns, Wrath), reset by the scenario runner before each scenario. The player node is rebuilt on every scene switch.
- **Input:** `InputActions.PickUp` (R), `Inventory` (I) and `Character` (P) exist and are bound in `config/input_bindings.json`, but nothing reads them (only `InputScenarios` checks the bindings).
- **UI:** panels derive from `GatedPanel` (stacked input gate). The skill window (K) has a reset that is refused during a run (`SkillWindowView.CanReset`) and is free. HUD: `HpHud`, `SkillbarHud`, `WrathHud`, `LevelHud`, `GradeBadge`.
- **Dev console** (debug builds only, `DevCheats.cs`): `teleport`, `god`, `timescale`, `spawn_dummy`, `spawn_enemy`, `kill_all`, `hitboxes`, `learn`, `level`, `branch`, `wrath`, `exp`, `forget`, `mp`, `bind`, `unbind`.
- **Backend:** contract `v1` has no items. `ashgate-backend/docs/backend.md` lists "inventory, equipment and enhancement levels, rune board, currency" as character data; the M7.3c outline stores inventory, equipped gear and enhancement levels and the rune board, with server-only writes and basic invariants ("no negative counts, items exist"), shapes from game M6. M7.3b's precedent: what can be derived (skill points) isn't stored.

## How gates work in M6 (SR decision, 2026-12-18)

The M3 to M5 rule carries over, confirmed by SR for M6 on 2026-12-18. The `Gate: SR playtest` line still marks the task whose feel SR has to judge: M6.2b (ground drops, the pickup race and the rarity beams). During M6 an approved gated PR is squash-merged into `dev` like any other task: no `sr-playtest` label, no waiting for SR, and gates don't block the tasks that depend on them. SR playtests everything together at the end, on the release PR; feel fixes become follow-up tasks. Open design questions never block: the task picks the option it recommends, records it as the working assumption (in `progress.md` and the PR), and posts it to the pinned Decisions for SR issue (#52), phrased so "yes" accepts it. No M6 task waits for an SR answer.

## Chat split

M6 has 15 tasks, so it runs in two orchestrator chats, one after another, never at the same time:
1. **First chat** (engine-free, then the data): M6.1a, M6.1b, M6.3a, M6.2a, M6.4a, M6.5a, M6.6a, M6.5b, M6.1c. It stops when all nine are merged and `dev` CI is green.
2. **Second chat** (the game): M6.3b, M6.2b, M6.3c, M6.4b, M6.5c, M6.6b, then the milestone summary docs PR and the release PR `Release M6: Loot`.

No task of the second chat is needed by a task of the first.

## Working assumptions

design.md doesn't decide these. Each is posted on #52 (prefix "M6 plan:"), phrased so "yes" accepts it; a "no" becomes a follow-up task. Numbers marked "estimate" are unmeasured; the data checks and the release playtest settle them.

1. **Session only.** Inventory, equipment, enhancement levels, the rune board and unopened chests live in memory until the game quits, in a session holder keyed by player id like `SkillSession` (saving is M7.3c and M8: "clients never write progress"). Every scenario starts with an empty inventory and sets what it needs through code.
2. **Rarity:** five tiers shared by gear, runes and materials: Common, Uncommon, Rare, Epic, Mythic (placeholder names; design.md names only Mythic, for runes). Each tier's beam colour and beam height are data (placeholder colours).
3. **Items:** each item has a definition in data (id, kind: gear, material or rune; placeholder name; required level; for gear its equipment slot and its stats per rarity) and each owned item is an instance (instance id, definition id, rarity, and an enhancement level for gear or a count for materials). No random stat rolls: an instance's stats come from its definition, rarity and enhancement level only. Materials stack (data, default 99 per stack); gear and runes don't.
4. **Equipment slots:** weapon (sword), off-hand (shield), head, body, hands, feet, as a data list. Branch B still equips the shield it carries on its back. Equipping needs the item's required level.
5. **What gear changes** (design.md: "raise max MP and change skill numbers when a skill is used"; SR on #52: equipment changes the Wrath roll range): a closed set of item stats: max MP; skill damage percent; skill MP cost percent and cooldown percent (each lowers its number); the perfect-guard Wrath roll's low and high ends. Max MP enters `MpPool` as a third bonus next to level and passives; skill numbers enter the use snapshot through `SkillTree.SetEffects`; the Wrath ends add to the passives' in `PerfectGuardRoll(minAdd, maxAdd)`. Gear adds no max HP, no damage resistance and no basic-attack damage, since design.md names only MP and skill numbers.
6. **When gear changes:** equipping and unequipping are allowed any time, in a run too; the next start of each skill takes the new numbers, and a running skill keeps its snapshot (M5.1d rule). Max MP changes at once; current MP stays inside the new max.
7. **Drop tables:** one per enemy kind, on its kind data: a number of rolls, a "nothing" weight, entries (item id, weight, count range for materials), and rarity weights. The mid-boss and boss tables give more. All chances are placeholders, tuned at the playtest (outline: "chances tuned later"). The training dummy and sparring post drop nothing; enemies spawned with the dev console drop from their kind's table.
8. **Loot randomness:** every roll (what drops, its rarity, where it lands, enhancement success, chest contents) comes from an engine-free seeded generator in `Ashgate.Combat` with its own algorithm (not `System.Random` or `GD.Rand*`), so the same seed gives the same results on every .NET version, on the client and the server. A dungeon run takes its loot seed from the global RNG when it starts (the scenario runner seeds that); outside a run (test room) a session loot generator is used; each player's enhancement rolls come from that player's own generator. In M8 the server owns the seeds.
9. **Ground drops:** they land scattered around the death point (seeded), inside the room, and stay until picked up or the scene changes. Every drop shows its rarity's beam. R takes the nearest drop within pickup range (data, default 2 m, estimate), one drop per press, in any state but dead or floored, without interrupting the current action; R is dropped like other presses while a panel holds the input gate. If the inventory has no room, the drop stays and a short "Inventory full" cue shows (placeholder text). Claims on the same tick go to the nearest player, then the lowest player id.
10. **Inventory:** 40 slots (data, estimate). The player can drop an item from the inventory to the floor, where it becomes a ground drop anyone may pick up (design.md: chest loot "never drops to the floor, unless the player drops it"). Equipped gear and placed runes don't take inventory slots.
11. **Enhancement:** levels +0 to +10 (data). Each attempt costs a data amount of one enhancement material (one material in M6, placeholder name, dropped by enemies and found in chests) and succeeds with a chance per target level that falls (data, estimate: 100% for +1 down to 25% for +10). Each level adds a data percent to the item's stats (estimate 10% per level). A failure always uses up the materials; from a data level on (default an attempt at +6 or higher, estimate) it also drops the item one level. An item is never destroyed and never goes below +0. Enhancing is allowed outside a run only, like the tree reset.
12. **Runes:** a rune is an item with a skill id, a set id and a rarity; its effect per rarity is rune data (design.md: low tiers add stats, middle tiers add effects, Mythic changes the skill in a major way): Common and Uncommon change its skill's damage, cooldown or MP cost; Rare and Epic add an effect from what the engine already has (an extra hit, a higher launch, a pull-in, a larger hitbox); Mythic swaps in a variant of the skill held in the rune data. "Shock" and "extra projectiles" (design.md's other examples) aren't in M6: the engine has no shock effect and the Warrior has no projectiles. Only some Warrior skills get runes (placeholders), in two placeholder sets.
13. **Rune board:** 9 slots (data). At most one rune per skill on the board. A rune for a skill not learned can be placed and does nothing until the skill is learned. A set's count is its runes on the board; its bonuses at 3, 4, 5 and 6 pieces add up (each reached threshold's bonus applies), from the item stat set (assumption 5). Once the first rune of a set is placed, the board shows that set's four bonuses with the reached ones marked (the preview). The board is a second tab of the skill window (K), since design.md's controls have no rune key, and changes to it are allowed outside a run only, like the tree reset.
14. **Reward chests:** a cleared run gives each player the final grade's chest count (`GradeReward.Chests`); a failed run gives none. Each chest's contents are rolled from the dungeon's chest table when the grade is final (seeded from the run seed and the player), and shown when the player opens the chest on the results panel. The loot goes straight into the inventory; a chest whose loot doesn't fit stays unopened with the player (session) and can be opened from the inventory window once there is room.
15. **No currency in M6:** no gold, shops or selling; the only economy is the enhancement material. (`ashgate-backend/docs/backend.md` lists "currency" as character data; nothing in design.md defines one.)
16. **Placeholders only.** Item, material, rune and set names and descriptions, rarity names and colours, and UI labels are placeholder text, recorded in `PROVENANCE.md`. Drops, beams and chests are Godot primitives. Gear doesn't change how the character looks in M6.

## Questions for SR

Posted on #52, phrased so "yes" accepts what the plan does. Non-blocking: M6 runs with the recommended option meanwhile.
1. **Skill tree reset cost** (outline, M5 assumption 11): the reset stays free in M6, outside a run only, as in M5. Options: (a) free (recommended: design.md has no currency, and a material cost would compete with enhancement, the only sink for materials); (b) a material cost per reset; (c) a new currency, which needs a design.md change. A "no" picks (b) or (c) as a follow-up task.

## Rules for every M6 task

- **M3 to M5 rules still hold:** the clocks, scenarios keyed off observed state, the authority boundary (ADR 0004), tunables in data with sanitizing, activations ended in `_ExitTree`, and skill presses dropped with clicks.
- **Engine-free first.** Items, rarity, drop tables, the loot generator, ground loot claims, the inventory, equipment, enhancement, the rune board, set bonuses and reward chests live in `Ashgate.Combat`, with unit tests. Godot code is data resources, nodes for drops and beams, panels, HUD and glue. The servers (M8) will run the engine-free parts.
- **The server decides loot** (design.md, Architecture). Every roll takes an explicit seeded generator (assumption 8), never `GD.Rand*`, `System.Random` or the clock. The same seed and the same inputs give the same results; unit tests pin a seed's results. Client-side UI only asks (equip, enhance, place a rune, pick up, open a chest); the engine-free rules decide and say why a request is refused.
- **Co-op ready.** Inventory, equipment, rune board and chests are per player. Code that picks or counts players takes a list of players.
- **Skill numbers only through the snapshot.** Gear, enhancement and runes change skill numbers only through the use snapshot (`SkillTree.SetEffects` for number changes, the resolve step for rune hit changes), so a running skill keeps its numbers and the resolver keeps reading the numbers a use carries (ADR 0004).
- **Data checks count gear and runes.** Every data check that sums player numbers (`SoloFreezeDensityTests`, `MidBossDataTests`, the feel checks, the protected-ticks cap) counts the shipped gear and runes at their strongest (Mythic, +10, the best board), as M5.5c counts passives at max rank. A check that can't hold with them states the new bound in the PR as a working assumption.
- **Placeholders** for every player-facing text, recorded in `PROVENANCE.md`.
- **Test room stays.** The training dummy, sparring post, practice strip and dungeon archway keep working, and their scenarios keep their intent.

## Stored shape (for backend M7.3c)

What M6 holds per character, so M7.3c can store it without reshaping (the backend plan refines M7.3c after M6.1a, M6.3a, M6.4a and M6.5a merge):
- **Items:** one list of owned item instances: instance id, item definition id (the game's id rules), rarity (one of the five tiers, exact case), enhancement level (gear: 0 to the data max) or count (materials: 1 to the stack max; gear and runes: 1), and where it is: an inventory slot, an equipment slot name, or a rune board slot (1 to 9). Each item is in exactly one place, and each place holds at most one item.
- **Unopened chests:** a list of rolled chest contents (item definition id, rarity, count), if M7.3c stores them.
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
M6.3a                  ──► M6.2a, M6.4a, M6.5a
M6.1b + M6.3a          ──► M6.6a
M6.5a                  ──► M6.5b
M6.1a + M6.1b          ──► M6.1c
M6.1c + M6.3a          ──► M6.3b
M6.2a + M6.3b          ──► M6.2b
M6.2b + M6.3b          ──► M6.3c
M6.3c + M6.4a          ──► M6.4b
M6.3b + M6.5b          ──► M6.5c
M6.3c + M6.6a          ──► M6.6b
```

How the graph runs:
- The first chat is engine-free, then data. M6.1a comes first: everything else names items and rarity. M6.1b (drop tables, the generator) and M6.3a (inventory and equipment) then run together; M6.2a, M6.4a and M6.5a need the inventory, and M6.6a needs both the tables and the inventory. M6.5b follows M6.5a. M6.1c puts the item and drop data into Godot resources once the tables exist.
- The second chat starts with M6.3b (the session holder and equipment wired into the player), then M6.2b (drops in the game, the gate). The inventory window (M6.3c) needs pickups to show and drops to drop to; enhancement (M6.4b) and chests' "open later" (M6.6b) live in that window. The rune board (M6.5c) needs the session holder and the rune effects.

**Known merge overlaps** (the task that merges second merges `origin/dev` and combines):
- M6.1b, M6.3a: shared item test helpers.
- M6.2a, M6.4a, M6.5a, M6.6a: the inventory's add and remove calls.
- M6.3b, M6.5c: `SkillTree.SetEffects` and the player's effect sum (gear vs runes).
- M6.3c, M6.4b, M6.6b: the inventory window.
- M6.5c and the skill window (`SkillWindow`, `SkillWindowView`).
- M6.6b and `RunResultsPanel`, `DungeonRun`.

## M6.1a: Items and rarity (engine-free)

Depends on: none  
Gate: none

- **Rarity** (assumption 2): the five tiers in order, comparable.
- **`ItemData`** (assumption 3): id (lower case, digits, dots and underscores, like skill ids), kind (gear, material, rune), required level, max stack (materials), for gear the equipment slot and the stats per rarity. Sanitizing like `SkillData`: bad values back to defaults with one line each; gear without a slot, a material with stats, and duplicate ids are refused.
- **`ItemStats`** (assumption 5): the closed set (max MP, skill damage percent, skill MP cost percent, skill cooldown percent, Wrath roll low and high ends), with `Plus` for sums and `Sanitized` limits like `PassiveEffects`; `SkillEffects` gives the snapshot effect (a `SkillEffect` that changes damage, MP cost and cooldown only). Working assumption: an item damage percent joins the passives' and the buff's so they round once, as `SkillTree.UseEffects` does for the buff.
- **`ItemInstance`:** instance id, definition id, rarity, enhancement level or count. Its stats are the definition's at its rarity (enhancement scaling is M6.4a's; until then level 0).

Acceptance (unit tests):
- Sanitizing: each bad value fixed with one line; the refused shapes refused.
- An instance's stats are its definition's at its rarity; two items' stats add; the sum stays inside the limits.
- The snapshot effect lowers MP cost and cooldown by its percent (never below the limits the snapshot already keeps) and raises damage; with passives and a buff the damage percent rounds once (a case where rounding twice gives a different number).
- The Wrath ends from items and passives together keep low ≤ high after `PerfectGuardRoll`.

## M6.1b: Drop tables and the loot generator (engine-free)

Depends on: M6.1a  
Gate: none

- **Loot generator** (assumption 8): a small seeded generator with its own algorithm, its state a plain value that can be copied (so a server can save it); integers in a range and weighted picks.
- **`DropTable`** (assumption 7): rolls, a "nothing" weight, entries (item id, weight, count range), rarity weights; `Roll(generator)` gives the drops (definition id, rarity, count). A gear or rune entry's rarity is rolled from the table's rarity weights; a material keeps its definition's rarity.
- Sanitizing: weights at least 0, at least one entry with a weight, count ranges ordered, entries naming unknown items dropped with one line each (checked against the item list).

Acceptance (unit tests):
- The generator: the same seed gives the same sequence (a pinned sequence for one seed); a copied state continues identically; ranges are inclusive and never leave their bounds over many draws.
- A table rolled 100,000 times from one seed gives each entry and rarity within 1% of its weight share; an entry with weight 0 never drops; "nothing" works.
- The same seed and table give the same drops twice.

## M6.3a: Inventory and equipment rules (engine-free)

Depends on: M6.1a  
Gate: none

- **Inventory** (assumptions 3 and 10): a data number of slots; add (materials fill existing stacks first), remove, move, split a stack; "has room for" a list of items, so pickups and chests can ask before they take.
- **Equipment** (assumptions 4 to 6): one item per slot; equip (needs the slot's kind and the required level; a filled slot swaps its item back into the inventory), unequip (needs a free inventory slot). Each refusal has a reason.
- **Effects:** the equipped items' `ItemStats` sum, recomputed only after a change, with a revision number the player can watch (as `SkillTree.Revision`).
- Instance ids: assigned by the authority from a per-holder counter (M8: the server's).

Acceptance (unit tests):
- Adding into full and partial stacks, a full inventory refusing, "has room for" agreeing with what an add would do.
- Equip and unequip with each refusal reason; a swap; a level drop below an equipped item's requirement keeps it equipped but adds nothing until the level is reached again (working assumption, as M5.4a's `KeepBranchFor` keeps state on a level-down).
- The effect sum changes only after an equip change and matches the items' stats.

## M6.2a: Ground loot rules (engine-free)

Depends on: M6.3a  
Gate: none

- **Ground drops** (assumption 9): each with an id, the item it holds, its place and the tick it landed. Drops from one death are scattered by the generator around the death point, inside the bounds the caller gives (the room).
- **Claims:** a pickup claim names the player, their place and the tick; the rule picks the nearest drop in range. Claims on one tick are settled in order: nearest player, then lowest player id; a drop goes to one player only. A player with no room gets a "full" outcome and the drop stays.
- **Dropping from the inventory:** an item removed from a player's inventory becomes a ground drop at their feet.

Acceptance (unit tests):
- Two players claiming one drop on the same tick: the nearer gets it; at equal distance, the lower id; the other's claim gets nothing.
- A claim out of range takes nothing; one in range of two drops takes the nearest.
- A full inventory leaves the drop on the ground; a material that fits an existing stack is taken.
- Scattered drops all lie inside the bounds, and the same seed gives the same places.

## M6.4a: Enhancement rules (engine-free)

Depends on: M6.3a  
Gate: none

- **`EnhancementTuning`** (assumption 11): max level, the chance per target level, the materials per attempt per level, the stat percent per level, the level from which a failure drops a level. Sanitizing keeps the chances falling (each at most the one below) and between 0 and 100%.
- **Attempt:** takes the item, the player's inventory and generator; refuses without enough materials, at max level, or during a run (reason); otherwise uses up the materials and rolls. Success raises the level; a failure drops one level only from the data level on, never below +0, and never removes the item.
- **Scaling:** an instance's stats at enhancement level L are its rarity's stats plus L times the data percent (rounded per stat).

Acceptance (unit tests):
- One seed's sequence of attempts gives pinned results; a 100,000-attempt run at each level succeeds within 1% of its chance.
- Each refusal reason; materials are used up on success and failure; a failure below the data level keeps the level, at or above it drops one; nothing ever destroys or removes the item.
- Stats scale with the level; an equipped item's enhancement changes the equipment's effect sum.

## M6.5a: Rune board and set bonuses (engine-free)

Depends on: M6.3a  
Gate: none

- **`RuneData`** (assumption 12): the skill id, the set id, and per rarity its effect: for this task the number changes only (damage, cooldown and MP cost percent for its skill, as a `SkillEffect` that only touches that skill).
- **`RuneSetData`:** id, placeholder name, bonuses at 3, 4, 5 and 6 pieces from the item stat set.
- **Board** (assumption 13): a data number of slots (default 9); place a rune from the inventory, remove it back; refused: a second rune for the same skill, a full board, no inventory room on removal, or a change during a run. The board's effects: each rune's for its skill plus every reached set bonus.
- **Preview:** for each set with at least one rune on the board, its four bonuses with the reached ones marked.

Acceptance (unit tests):
- Each refusal reason; place and remove keep the inventory and the board consistent.
- Set counts and the reached bonuses at 2, 3, 4, 5 and 6 runes; two sets mixed; bonuses add up.
- A rune's effect changes only its own skill's snapshot; a rune for a skill the player hasn't learned changes nothing.
- The preview lists exactly the sets on the board, with the right bonuses marked.

## M6.6a: Reward chest rules (engine-free)

Depends on: M6.1b, M6.3a  
Gate: none

- **`RunChests`** (assumption 14): when the grade is final (`RunTracker.IsGradeFinal`), each player of a cleared run gets the grade's chest count, each chest's contents rolled from the dungeon's chest table with a generator seeded from the run seed and the player; claimed once per player, like `RunExp`. A failed run gives none.
- **Opening:** puts a chest's contents into that player's inventory if they all fit, else refuses and the chest stays unopened.

Acceptance (unit tests):
- Each grade gives its chest count; a failed run gives none; claiming twice gives nothing more.
- The same seed gives each player the same contents twice; two players' chests are rolled independently (one player's opening order doesn't change the other's).
- Opening with no room refuses and keeps the chest; with room, the inventory holds exactly the contents.

## M6.5b: Rune effects that change a skill (engine-free, data)

Depends on: M6.5a  
Gate: none

- **Middle tiers** (assumption 12): a Rare or Epic rune's effect may add hits, raise the launch height, add a pull-in or scale the hitboxes (the `SkillModifier` fields). They apply in `SkillData.TryResolve` after the picks and before the effects, for the rune's skill only.
- **Mythic:** the rune data holds a variant of its skill (its own frames and hits, same id and role, kept inside the skill's sanitizing); while the rune is on the board, that skill resolves from the variant.
- **Attack ids** (ADR 0004: one id stands for one set of data): a hit a rune adds, or a Mythic variant's hits, get ids naming the skill, the hit and the rune; ADR 0004 gets a line for it.
- **Shipped data:** placeholder runes for at least four Warrior skills, in two placeholder sets, each rune with an effect at every rarity, and one Mythic variant (`PROVENANCE.md`).
- The shipped runes pass every data check at their strongest (rules for every task).

Acceptance (unit tests):
- A Rare rune with an extra hit adds exactly that hit with its own id; the other skills are unchanged.
- A Mythic rune's skill resolves from its variant; removing the rune restores the skill.
- Ids are unique and stable across ranks, picks and runes.
- The data checks pass with the shipped runes; each fails on rune data shaped to break it (a hit that breaks the freeze budget).

## M6.1c: Item and drop data in the game

Depends on: M6.1a, M6.1b  
Gate: none

- Godot resources for items (`config/items/*.tres`) and drop tables, read into the engine-free records with sanitizing lines logged, like `SkillFile`. Drop tables sit on `EnemyKindData` (one per kind) and a chest table per dungeon.
- **Shipped data** (placeholders, `PROVENANCE.md`): at least one gear item per equipment slot with stats per rarity, the enhancement material, and a drop table per enemy kind (assumption 7; the bosses give more).
- A load-time check: every item a table names exists.

Acceptance:
- Unit test (shipped data): every item and table loads without sanitizing lines; every table names known items; every gear slot has at least one item.
- Scenario: the game boots with the data and logs no errors (`boot` and the dungeon scenarios keep passing).

## M6.3b: Equipment in the game

Depends on: M6.1c, M6.3a  
Gate: none

- **Session holder** (assumption 1): one inventory and equipment per player id, kept outside the player node, reset by the scenario runner before each scenario.
- **Wiring:** the equipped items' sum feeds `SkillTree.SetEffects` (skill numbers), a new item channel in `MpPool` (max MP), and the Wrath roll (`PlayerWrath.OnHitTaken` takes the passives and items together). The player picks up changes by revision, as `SyncPassives` does.
- **Dev console** (debug only): `give <item> [rarity] [count]`, `equip <item>`, `unequip <slot>`, `items` (lists inventory and equipment).

Acceptance:
- Scenario: equipping an item with +X% skill damage makes the next launcher hit on the dummy deal the expected damage; a skill started before the change keeps its numbers.
- Scenario: an item's max MP shows in the MP bar at once; unequipping takes it off and keeps current MP inside the max.
- Scenario: with an item widening the Wrath roll, a perfect guard's roll lies in the new range (`PlayerWrath.LastRoll`).
- Scenario: inventory and equipment survive the switch from the test room into the dungeon.

## M6.2b: Ground drops in the game

Depends on: M6.2a, M6.3b  
Gate: SR playtest

- On an enemy's death, its kind's table is rolled (assumption 8: the run's loot generator in a dungeon, the session's in the test room) and the drops land scattered inside the room as small primitive objects with a rarity beam (colour and height from data).
- R becomes a pick-up command (`CommandTranslator`), dropped by the input gate like other presses; the engine-free claim rule decides; the item goes into the inventory; "Inventory full" (placeholder) shows when it doesn't fit.
- A short HUD line names what was picked up (placeholder text).

Acceptance:
- Scenario: killing a grunt with a seeded table that always drops leaves a drop with a beam of its rarity's colour inside the room; pressing R in range puts it into the inventory and removes it from the ground; out of range nothing happens.
- Scenario: with a full inventory, R leaves the drop and shows the cue.
- Scenario: two drops in range: R takes the nearer.
- Scenario: R while attacking doesn't cut the attack short.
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
- The player's enhancement generator is seeded per session (assumption 8).
- Dev console: `enhance <slot> [level]` sets an equipped item's level directly.

Acceptance:
- Scenario: with the session's generator seeded, an attempt at +1 succeeds, uses up the materials and raises the shown stats; an equipped item's change reaches the next skill's numbers.
- Scenario: a failed attempt at or above the data level drops one level and keeps the item; below it, keeps the level.
- Scenario: the action is disabled during a run.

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

- The results panel shows the player's chests (count from the grade) with an open action each; opening shows the contents and puts them into the inventory. A chest that doesn't fit stays unopened and moves to the inventory window's pending chests, which can be opened there once there is room.
- Rolled when the grade is final (two ticks after the clear), with the run's loot seed.

Acceptance:
- Scenario: a cleared run whose grade the scenario sets to S offers the S chest count; opening each puts its contents into the inventory and none on the floor.
- Scenario: a failed run offers no chests.
- Scenario: with a full inventory, a chest stays unopened, is listed in the inventory window, and opens there after space is made.
- Scenario: the same seed gives the same chest contents in two runs.
- Screenshot of the results panel with opened chests.
