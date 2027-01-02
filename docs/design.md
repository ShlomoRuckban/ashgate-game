# Ashgate: game design

Status: agreed in the design grilling on 2026-12-11. This is the source of truth the plan, the reviewers and every chat work from. Change it only through a PR that says what changed and why.

"Ashgate", "Duskblade", "Warden of Ash", "Wrath" and every other name in this repo are **placeholders** written by Claude. Final names and all player-facing text are written by humans (see [Content rule](#content-rule)).

## What it is

An original dark-fantasy action MMO, made for a group of long-time friends. It is inspired by the *feel and structure* of Korean action MMOs from the late 2000s, but it copies nothing from any existing game: no names, classes as a set, characters, places, story, maps, UI look, music, code or assets. Genre mechanics are fair game.

- Non-commercial. No microtransactions, ever.
- Lore and setting come later. The early focus is how it plays.
- First goal: a **vertical slice**: one town, one class (Warrior) with two advanced branches, three dungeons, level cap 20, advanced class at level 10.

Priorities, in order: **combat feel > dungeon runs > classes > gear > mood/art > town**.

## Combat

- Third-person camera behind the character, free mouse-look. Camera-relative WASD movement.
- **Basic attacks:** left and right mouse button chains. LMB chains up to about 3 quick attacks. Chains come from repeated clicks, not holding; a long press is kept for special moves (side swing, shield charge). Hit-stop, screen shake, knockback, launches and air juggles.
- **Jump (Space)** is part of combat: Jump + LMB = aerial attack, LMB on a launched enemy continues the juggle, S + LMB in the air = downward slam. Chaining air skills can keep the character hovering in the air for air combos.
- **No juggle limit:** an enemy stays airborne as long as the player keeps landing launches. Balance comes from the cooldowns on launching attacks.
- **Combo counter:** every hit on any enemy adds to it; it resets after a set time without landing a hit (timeout tunable in data). "Max combo" in the dungeon grade is the highest value it reached.
- **Dodge (Shift + direction; Shift alone = backstep):** unlimited, with a committed animation and an invulnerability window the player has to time. No stamina.
- **Shield charge (long press W+Shift):** fires only if the character has learned that skill in the skill tree. Otherwise a long press is a normal forward dodge, like a tap. The charge starts with super armor. Holding on keeps the character charging at no extra cost, at the charge's speed, with a push blast on each step that hits every enemy in a wide arc in front for a little damage, but without super armor: any hit from any side, melee or shot, breaks the charge, and the hit's own knockback or knockdown applies.
- **Holstering:** characters can holster their weapons. While holstered, moving is an automatic sprint, faster than the normal run speed. (M3)
- **Guard (Q):** hold to block frontal attacks, free to hold, slow movement, no attacking while guarding. Some enemy attacks are unblockable/guard-breaking and are telegraphed in **orange** instead of red. Blocking at the last moment is a **perfect guard** that staggers the attacker. Skills that hold the shield in front of the character in a defensive stance block and allow perfect guards too; orange attacks don't break a skill's guard (like a dodge in that respect).
- **Down Attack (F):** hits enemies lying on the ground.
- Enemy attacks are telegraphed with red floor zones (orange = can't be guarded).
- **Resources:** HP, MP, and a **Wrath gauge** (placeholder name). Wrath unlocks with the advanced class and starts empty at the start of each run. Perfect guards fill it the most: each enemy hit a perfect guard catches adds a random amount from a range that equipment and passive skills can change. Dealing damage and taking hits fill it only a little. When full it enables an ultimate skill, which has special effects and gives the player a timed buff. The Warrior's buffs change numbers only (for example damage resistance or damage); future classes may also get speed buffs, depending on the class. No combat stamina.

## Skills

- No limit on how many skills a character has. Only a small **basic set** of simple skills has an **input sequence**; all other skills have none. Directions are camera-relative. Each class's version of a basic-set skill has its own name and effect, shaped by its weapon type:
  - `S+LMB`: launch attack.
  - `S+RMB`: defensive skill.
  - `A/D + long LMB`: side swing.
- The **skillbar** has 9 slots, **keys 1 to 9**. A slot holds a skill without a sequence, or a shortcut to a skill with one, except skills that need a held direction (the side swing). Slots show no skill names. Firing a skill from its sequence or its key is identical: same effect, cost, cooldown and cancel rules, no penalty. A skillbar slot dims only while its skill is on cooldown or MP is short, or, for an ultimate, while the Wrath gauge isn't full; the HUD does not show cancel windows, players learn that timing by feel.
- Short input buffer (~0.3 s).
- If a skill can't fire (on cooldown, MP short), its input does nothing: it never falls back to basic attacks.
- Skills cost MP and have cooldowns, paid when the skill fires and lost if it is cancelled or the player is knocked. Skills can cancel out of basic attack chains, basic attacks can cancel skills, and a skill can cancel into another skill during the current skill's cancel window. Each skill's data says what may cancel it and when: some skills can be cancelled, others must finish.
- **Super armor** (on skills whose data gives it): while it lasts, no hit has any effect on the character (no flinch, knockback, knockdown, launch, pull or hit-stop freeze, from any attack), and the damage still lands but reduced. The damage resistance is data per skill (default 30%, an estimate until playtested).

### Skill tree

- Skill points come from levels.
- Points **unlock skills and raise their rank** (damage, cooldown, MP cost, extra hit). The basic set is known from level 1. Every other skill also needs a minimum character level before points can go into it (for example the shield charge from level 5).
- Each skill has **base data for each rank**: damage, MP cost and cooldown. For example a lunge: 25 MP and a 30 s cooldown at rank 1, base damage 5, 7, 10, 15, 20 at ranks 1 to 5, with MP cost and cooldown falling as the rank rises.
- **When the skill is used**, the game takes its rank's base data and applies the player's modifier picks, equipped items, passive skills and running buffs to work out the final numbers. They are fixed for that use, from the moment it starts. The server works them out from its own record of the player's ranks and items; the client predicts the same numbers for instant feedback, and the server's result wins.
- At milestone ranks the player **chooses one of two modifiers** (for example "launches higher" or "pulls enemies in").
- The advanced class adds its own skills to the tree.
- **Passive skills:** permanent buffs that need no trigger, raised with skill points. A passive can raise stats (HP, MP, damage), change how something works (for example the perfect-guard Wrath range), or both.

## Runes

- Each rune upgrades **one specific skill** and belongs to **one rune set**.
- Runes are placed on a separate **rune board** with about **9 slots**. Skills themselves have no rune slots, and only selected skills have runes at all.
- **Set bonuses at 3, 4, 5 and 6 pieces.** Sets can be mixed on the board. After the first rune of a set is placed, the board previews that set's bonuses.
- **Rarity** sets a rune's own power: low tiers add stats (damage, cooldown, cost), middle tiers add effects (extra hit, shock, extra projectiles), and the very rare **Mythic** tier changes the skill in a major way.
- No armor set bonuses for now. The "class set" is the rune set.

## Gear and loot

- Gear drops with rarity. Equipped items can raise max MP and change skill numbers when a skill is used (see Skill tree). Gear can be **enhanced** with materials earned only by playing. Success chance falls at higher levels. A failure costs materials or a level but **never destroys the item**.
- **Mob drops are shared on the ground** for the whole party. Whoever presses **R** first takes it, and that race is part of the fun. Rarity shows as a colored light beam.
- **End-of-dungeon rewards are separate for each player.** Each player opens reward chests; their grade sets how many, not what is inside. Chest loot goes straight into that player's inventory and never drops to the floor, unless the player drops it.
- **Dropping an item** puts it on the floor and frees its bag slot at once. Whoever picks it up owns it, the dropper included. In a dungeon, an item nobody took is gone once its dropper leaves the dungeon (a dropped connection counts only when its reconnect window ends) or the dungeon server crashes. No earned item in an inventory is ever deleted (SR, 2027-01-02).
- Direct player-to-player trading. No auction house for now.

## Dungeons

- A chain of 3 to 5 rooms. Each room's gates seal until it is cleared. Mid-boss, then a final boss.
- Results screen: a grade **S/A/B/C/D** for each of clear time, max combo, damage taken and revives used, plus an overall grade. The overall grade scales the end-of-dungeon EXP and sets how many reward chests the player can open (see Gear and loot). During the run, a HUD badge shows the grade the run would get if it ended now, updating as those values change.
- Difficulty tiers (Normal, Hard, a nightmare tier unlocked later).
- **3 revives per player per run.**
- Parties of up to **4**.

## Leveling

- Level cap 20 in the slice. Advanced class choice at level 10. The choice is final for that character: a player who wants the other advanced class levels a new character.
- Levels give skill points (see Skill tree) and can raise max HP and MP, never damage.
- EXP comes from enemies killed during a run as well as from the end-of-dungeon reward.

## Classes

- Generic archetype names are fine (warrior, ranger, shaman...). Don't recreate another game's exact class lineup or its distinctive names.
- Each class has its own base weapon type: **Shaman**: staff. **Warrior**: sword and shield. **Hunter**: bow or dagger.
- "Hunter" is a working name, to be replaced (for example by Ranger) before any release, so the class lineup stays our own (SR decision, 2026-12-12).
- An advanced class can change the weapon style. Examples only: Shaman: melee staff or magic staff. Warrior: greatsword; bulwark shield and sword; or a smaller shield and sword with faster attacks. Hunter: bow mastery with a small dagger, keeping bow and arrow skills.
- Slice class: **Warrior** (sword and shield), two advanced branches (names to be decided): guard and control, keeping sword and shield; and fast blade, with the shield carried on the back and the one-handed sword wielded with both hands (not a greatsword).
- Each class has its own **movement skill**, for example a shield charge for shield users and a teleport for the shaman. These are skills (milestone 5).

## Social

- Players meet in a persistent **town**, form parties there, and the party enters a dungeon together.
- **Chat:** in town, players within a set range see your messages. In a dungeon, chat goes to the party only. In town a player can switch to a party-only channel.
- Direct trading in town.

## Controls (default preset, everything rebindable)

| Key | Action |
|---|---|
| W A S D | Move (camera-relative) |
| Mouse | Camera; wheel zooms |
| Middle mouse button | Swap the camera to the other shoulder (remembered between sessions) |
| LMB / RMB (click to chain) | Basic attack / sub-attack |
| Space | Jump |
| Shift + direction | Dodge (Shift alone: backstep) |
| Q | Guard |
| F | Down attack |
| R | Pick up |
| 1 to 9 | Skillbar |
| 0, Z, X, C, T, G, V | Consumable quick slots |
| I / P / K / L / M | Inventory / Character / Skills / Quests / World map |
| U | Guild (later) |
| Enter / Tab | Chat / switch chat channel |
| Ctrl | Show cursor |
| Esc | System menu |
| F1 | Help |
| Num Lock | Auto-run |

The layout follows the classic action-MMO defaults (WASD, mouse combos, number-row skills). Key layouts are functional, not creative expression.

## Architecture

- **Engine:** Godot 4.8 (.NET), game code in **C#**. Everything in the project is text where possible so it can be reviewed in PRs.
- **`Ashgate.Combat`**: a pure C# library with no Godot references. It holds combat rules (damage, combos, sequences, rune math). It is unit-tested on its own, and the client and servers share it.
- Built **co-op-ready from day one**: game logic separate from presentation, player input as commands, the server decides hits, damage and loot.
- **Servers (milestones 7 and 8):** an always-on **town server**, a **dungeon instance** process per party that exits when the run ends, and a **backend** (`ashgate-backend`, ASP.NET Core + PostgreSQL) that owns accounts, characters, inventory, runes and progress. Game servers read and write through the backend's API. Clients never write progress.
- **Online only.** Even solo play connects to the server.
- **Hosting:** everything on SR's PC first, a VPS later if needed.
- **Login:** a dev login during development, the Steam account later.
- **Connection flow** (SR, 2026-12-26): launch, then login, then the **server select** screen (shown even when only one server is listed), then the **character select** screen. Only then does the player enter the game, in the town they were last in, at its spawn point. A server is a game world to connect to, and an account's characters are the same on every server. For now there is one server, and the vertical slice has one town, so the town a character was last in is stored only once a second town exists.
- **Roles:** Admin (everything, assigns roles, server control), Dev (game-master tools: spawn items and enemies, teleport, god mode, edit characters), Moderator (kick, mute, ban, logs; no item creation or character edits), Player. A local cheat console exists in dev builds from milestone 2. Roles live in the backend from milestone 7 and are enforced by the servers from milestone 8.
- **Anti-cheat:** not needed now. Everyone knows each other.

## Distribution

1. Local builds while solo.
2. Friend testing: Steam integration on Valve's shared test app 480, plus manual zip builds.
3. Real co-op: SR's own Steam App ID ($100 Steam Direct fee), kept **unreleased**, with Release State Override keys for friends. Steam acts as the launcher and auto-updater.

A public Steam release is possible in the far future. Keep that option clean (see the content rule).

## Content rule

Steam's AI disclosure (rewritten January 2026) covers AI-generated **content players see, hear or read**, not AI-assisted code.

- **Claude writes the code. Humans make everything players see, hear or read.**
- Art, models, animation, audio: human-made **CC0** packs only (Quaternius, KayKit, Kenney, Poly Haven, Mixamo animations) or human-made originals. No AI-generated shipped assets.
- Text written by Claude (names, item and skill descriptions, dialogue, lore, store page) is a **placeholder** and must be written or rewritten by a human before any Steam release.
- [`PROVENANCE.md`](../PROVENANCE.md) records every shipped asset's source, author and license, and the status of player-facing text.
- Re-check Valve's current survey wording before any submission.

## Backlog (designed, not scheduled)

- Dungeon-entry stamina.
- Raids with larger parties.
- Items that grant extra revives.
- Auction house.
- Guilds or other systems for larger groups.
- A persistent shared world beyond the town.
- Lore, story, setting.
- HUD cooldown list: a row showing which skills are on cooldown.
- Survival-style dungeon mode: waves announced by a banner and countdown before they spawn, saying when and from where they come.

## Working agreement

- **Money rule:** nothing may cost SR money without asking SR first (paid services, hosting, LFS or Actions overage, the Steam fee, paid assets). Free options come first.
- **Claude writes all code** and opens a PR per task. **SR reviews, playtests and merges.**
- Tasks branch from `dev` and merge back into `dev`; `main` gets a release PR and a version tag at the end of each milestone (docs/adr/0003-branching.md).
- Every PR builds and tests on GitHub Actions before review.
- Small PRs, each with a playtest note (what to try, what should happen) and screenshots where useful.
- Commits are authored as `SR`.
