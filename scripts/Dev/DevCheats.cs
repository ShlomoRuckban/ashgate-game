#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Commands;
using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Enemies;
using Ashgate.Items;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.World;
using Godot;

namespace Ashgate.Dev;

/// <summary>The dev console's cheat commands. Compiled out of release exports.</summary>
public static class DevCheats
{
    public const float MinTimeScale = 0.1f;
    public const float MaxTimeScale = 4f;
    public const string DummyScene = "res://scenes/kit/TrainingDummy.tscn";

    public const string DefaultEnemyKind = "basic";

    /// <summary>The scene <c>spawn_enemy</c> instantiates for each kind.</summary>
    public static readonly IReadOnlyDictionary<string, string> EnemyScenes = new Dictionary<string, string>
    {
        [DefaultEnemyKind] = "res://scenes/enemies/BasicEnemy.tscn",
        ["grunt"] = "res://scenes/enemies/Grunt.tscn",
        ["ranged"] = "res://scenes/enemies/Ranged.tscn",
        ["heavy"] = "res://scenes/enemies/Heavy.tscn",
        ["midboss"] = "res://scenes/enemies/MidBoss.tscn",
        ["boss"] = "res://scenes/enemies/Boss.tscn",
    };

    /// <summary>How far in front of the player <c>spawn_dummy</c> and <c>spawn_enemy</c> put a dummy or enemy, in metres.</summary>
    public const float DummyDistance = 3f;

    /// <summary>Radius of the probe that keeps a spawned dummy out of walls: the dummy's 0.35 m plus a margin.</summary>
    public const float DummyProbeRadius = 0.4f;

    private const float DummyProbeHeight = 1f;

    private const string NoPlayer = "No player in this scene.";

    public static void Register(CommandRegistry registry, DevConsole console)
    {
        var tree = console.GetTree();

        registry.Register(new ConsoleCommand("teleport", "<x> <y> <z>", "Moves the player to a world position.", args =>
        {
            args.ExpectCount(3);
            var position = ToGodot(args.Vector3(0));
            switch (Player(tree))
            {
                case null:
                    return CommandResult.Error(NoPlayer);
                case IDevCheatTarget target:
                    target.TeleportTo(position);
                    break;
                case Node3D body:
                    body.GlobalPosition = position;
                    if (body is CharacterBody3D character) character.Velocity = Vector3.Zero;
                    break;
                default:
                    return CommandResult.Error("The player is not a 3D node.");
            }
            return CommandResult.Success($"Teleported to {Format(position)}.");
        }));

        registry.Register(new ConsoleCommand("god", "[on|off]", "Player takes no damage. No argument flips it.", args =>
        {
            args.ExpectAtMost(1);
            switch (Player(tree))
            {
                case null:
                    return CommandResult.Error(NoPlayer);
                case IDevCheatTarget target:
                    target.GodMode = args.Toggle(0, target.GodMode);
                    return CommandResult.Success(target.GodMode ? "God mode on." : "God mode off.");
                default:
                    return CommandResult.Error("This player has no god mode yet.");
            }
        }));

        registry.Register(new ConsoleCommand("timescale", "[scale]",
            $"Slows down or speeds up the whole game, physics tick rate included ({Format(MinTimeScale)} to {Format(MaxTimeScale)}, 1 is normal). No argument shows it.", args =>
        {
            args.ExpectAtMost(1);
            if (args.Count == 0) return CommandResult.Success($"Time scale is {Format((float)Engine.TimeScale)}.");
            var scale = args.Float(0);
            if (scale < MinTimeScale || scale > MaxTimeScale)
                throw new CommandArgException($"Time scale must be from {Format(MinTimeScale)} to {Format(MaxTimeScale)}.");
            return CommandResult.Success($"Time scale set to {Format(SetTimeScale(scale))}.");
        }));

        registry.Register(new ConsoleCommand("spawn_dummy", "[x y z]",
            $"Spawns a training dummy at a position, or {Format(DummyDistance)} m in front of the player.", args =>
        {
            args.ExpectCount(0, 3);
            if (tree.CurrentScene is not { } scene) return CommandResult.Error("No scene is loaded.");
            Vector3 position;
            var movedOutOfWall = false;
            if (args.Count == 3)
            {
                position = ToGodot(args.Vector3(0));
            }
            else if (Player(tree) is Node3D player)
            {
                var forward = -player.GlobalBasis.Z with { Y = 0 };
                var wanted = player.GlobalPosition + (forward.IsZeroApprox() ? Vector3.Forward : forward.Normalized()) * DummyDistance;
                position = ClearOfWalls(player, wanted);
                movedOutOfWall = !position.IsEqualApprox(wanted);
            }
            else
            {
                return CommandResult.Error($"{NoPlayer} Give a position: spawn_dummy <x> <y> <z>.");
            }

            if (SceneCache.Load(DummyScene)?.Instantiate() is not Node3D dummy)
                return CommandResult.Error($"Could not load {DummyScene}.");
            dummy.Name = "DevDummy";
            scene.AddChild(dummy, forceReadableName: true);
            if (dummy is TrainingDummy trainingDummy) trainingDummy.Teleport(position);
            else dummy.GlobalPosition = position;
            return CommandResult.Success($"Spawned a training dummy at {Format(position)}{(movedOutOfWall ? " (pulled in front of a wall)" : "")}.");
        }));

        registry.Register(new ConsoleCommand("spawn_enemy", "[kind] [x y z]",
            $"Spawns an enemy ({string.Join(", ", EnemyScenes.Keys)}; default {DefaultEnemyKind}) at a position, or {Format(DummyDistance)} m in front of the player.", args =>
        {
            args.ExpectCount(0, 1, 3, 4);
            if (tree.CurrentScene is not { } scene) return CommandResult.Error("No scene is loaded.");
            var hasKind = args.Count is 1 or 4;
            var kind = hasKind ? args[0].ToLowerInvariant() : DefaultEnemyKind;
            if (!EnemyScenes.TryGetValue(kind, out var path))
                return CommandResult.Error($"Unknown enemy kind '{args[0]}'. Kinds: {string.Join(", ", EnemyScenes.Keys)}.");
            Vector3 position;
            var movedOutOfWall = false;
            Vector3? atPosition = args.Count >= 3 ? ToGodot(args.Vector3(hasKind ? 1 : 0)) : null;
            var player = Player(tree) as Node3D;
            if (atPosition is null && player is null) return CommandResult.Error($"{NoPlayer} Give a position: spawn_enemy [kind] <x> <y> <z>.");
            if (SceneCache.Load(path)?.Instantiate() is not Enemy enemy)
                return CommandResult.Error($"Could not load an enemy from {path}.");
            if (atPosition is { } at)
            {
                position = at;
            }
            else
            {
                var forward = -player!.GlobalBasis.Z with { Y = 0 };
                var wanted = player.GlobalPosition + (forward.IsZeroApprox() ? Vector3.Forward : forward.Normalized()) * DummyDistance;
                position = ClearOfWalls(player, wanted, ProbeRadius(enemy));
                movedOutOfWall = !position.IsEqualApprox(wanted);
            }

            enemy.Name = "DevEnemy";
            scene.AddChild(enemy, forceReadableName: true);
            enemy.Teleport(position);
            return CommandResult.Success($"Spawned a {kind} enemy at {Format(enemy.GlobalPosition)}{(movedOutOfWall ? " (pulled in front of a wall)" : "")}.");
        }));

        registry.Register(new ConsoleCommand("kill_all", "", "Kills every living enemy in the scene, room enemies included.", args =>
        {
            args.ExpectAtMost(0);
            var killed = KillAllEnemies(tree);
            return CommandResult.Success(killed == 1 ? "Killed 1 enemy." : $"Killed {killed} enemies.");
        }));

        registry.Register(new ConsoleCommand("hitboxes", "[on|off]", "Shows collision shapes. No argument flips it.", args =>
        {
            args.ExpectAtMost(1);
            console.Hitboxes.Enabled = args.Toggle(0, console.Hitboxes.Enabled);
            return CommandResult.Success(console.Hitboxes.Enabled
                ? $"Hitboxes shown ({console.Hitboxes.Count} shapes)."
                : "Hitboxes hidden.");
        }));

        registry.Register(new ConsoleCommand("learn", "<skill> [rank]",
            "Learns a skill or raises it to a rank, ignoring level and points. No rank: one rank up (rank 1 if not learned).", args =>
        {
            args.ExpectCount(1, 2);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var id = args[0];
            if (skills.Find(id) is not { } skill) return CommandResult.Error($"Unknown skill '{id}'. Skills: {string.Join(", ", skills.Skills.Select(s => s.Id))}.");
            var current = skills.Tree.Find(id)?.Rank ?? 0;
            var rank = args.Count == 2 ? WholeNumber(args, 1) : current + 1;
            if (rank < 1 || rank > skill.MaxRank) throw new CommandArgException($"Rank must be from 1 to {skill.MaxRank}.");
            if (rank < current) return CommandResult.Error($"{id} is already rank {current}. Forget it first to go lower.");
            var refused = Learn(skills.Tree, id, rank);
            PlayerController.Local?.SyncPassives();
            var now = skills.Tree.Find(id)?.Rank ?? 0;
            var owed = OwedText(skills);
            return refused is null
                ? CommandResult.Success($"{id} is rank {now}.{owed}")
                : CommandResult.Error($"{id} stopped at rank {now}: {refused}.{owed}");
        }));

        registry.Register(new ConsoleCommand("level", "[level]",
            $"Sets the player's level (1 to {LevelTuning.LevelCap}) with no EXP toward the next. A lower level also resets the skills " +
            "(every point back, as the skill window's reset; not during a dungeon run) and below the advanced level clears the branch. No argument shows level and EXP.", args =>
        {
            args.ExpectAtMost(1);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var reset = "";
            if (args.Count == 1)
            {
                var level = WholeNumber(args, 0);
                if (level < 1 || level > LevelTuning.LevelCap) throw new CommandArgException($"Level must be from 1 to {LevelTuning.LevelCap}.");
                if (level < skills.Level.Level)
                {
                    if (skills.Tree.Reset(Run.RunState.Current is not null, out var unlearned) != SkillTreeResult.Done)
                        return CommandResult.Error("Can't lower the level during a dungeon run: it resets the skills.");
                    reset = unlearned.Count == 0
                        ? " Skills reset: every point is back."
                        : $" Skills reset: every point is back; unlearned {string.Join(", ", unlearned)} (and taken off the skillbar).";
                    if (skills.Tree.KeepBranchFor(level))
                        reset += $" Advanced branch cleared (kept only from level {skills.Tree.Data.AdvancedLevel}).";
                }
                skills.Level.SetLevel(level, 0);
                PlayerController.Local?.ApplyLevelGains();
                PlayerController.Local?.SyncPassives();
                PlayerController.Local?.SyncWrath();
            }
            return CommandResult.Success(LevelReport(skills) + reset + OwedText(skills));
        }));

        registry.Register(new ConsoleCommand("branch", "[a|b|none]",
            "Sets the advanced branch for testing (from the tree's advanced level; not during a dungeon run), forgetting the old " +
            "branch's skills with their points back. In the game the choice is final. No argument shows the branch.", args =>
        {
            args.ExpectAtMost(1);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var tree = skills.Tree;
            if (args.Count == 0) return CommandResult.Success(BranchReport(tree));
            SkillSection? branch = args[0].ToLowerInvariant() switch
            {
                "a" => SkillSection.BranchA,
                "b" => SkillSection.BranchB,
                "none" => null,
                _ => throw new CommandArgException("Branch must be a, b or none."),
            };
            var result = tree.ChangeBranch(branch, skills.Level.Level, Run.RunState.Current is not null, out var forgotten);
            if (result == SkillTreeResult.LevelTooLow)
                return CommandResult.Error($"The branch opens at level {tree.Data.AdvancedLevel}; the player is level {skills.Level.Level}.");
            if (result == SkillTreeResult.RunActive) return CommandResult.Error("Can't change the branch during a dungeon run.");
            if (result != SkillTreeResult.Done) return CommandResult.Error($"Can't set the branch: {result}.");
            PlayerController.Local?.SyncPassives();
            PlayerController.Local?.SyncWrath();
            var dropped = forgotten.Count == 0 ? "" : $" Forgot {string.Join(", ", forgotten)} (points back, taken off the skillbar).";
            return CommandResult.Success(BranchReport(tree) + dropped);
        }));

        registry.Register(new ConsoleCommand("wrath", "[full|empty]",
            "Fills or empties the Wrath gauge (it opens with the advanced branch). No argument shows it.", args =>
        {
            args.ExpectAtMost(1);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            PlayerController.Local?.SyncWrath();
            var gauge = skills.Wrath.Gauge;
            if (args.Count == 1)
            {
                var points = args[0].ToLowerInvariant() switch
                {
                    "full" => gauge.Max,
                    "empty" => 0,
                    _ => throw new CommandArgException("Wrath must be full or empty."),
                };
                if (!gauge.DevSet(points)) return CommandResult.Error("No Wrath gauge yet: it opens with the advanced branch (see branch).");
            }
            return CommandResult.Success(WrathReport(skills.Wrath));
        }));

        registry.Register(new ConsoleCommand("exp", "<amount>", "Gives the player EXP, levelling up as it covers (nothing past the level cap).", args =>
        {
            args.ExpectCount(1);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var amount = WholeNumber(args, 0);
            if (amount < 1) throw new CommandArgException("Amount must be 1 or more.");
            var gained = skills.Level.AddExp(amount);
            PlayerController.Local?.ApplyLevelGains();
            var up = gained switch { 0 => "", 1 => " 1 level up.", _ => $" {gained} levels up." };
            return CommandResult.Success($"+{amount} EXP.{up} {LevelReport(skills)}");
        }));

        registry.Register(new ConsoleCommand("forget", "<skill>", "Unlearns a skill and refunds its points (basic-set skills go back to rank 1).", args =>
        {
            args.ExpectCount(1);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var result = skills.Tree.Forget(args[0]);
            PlayerController.Local?.SyncPassives();
            return result == SkillTreeResult.Done
                ? CommandResult.Success(skills.Tree.Find(args[0]) is { } kept ? $"{args[0]} is back to rank {kept.Rank}." : $"Forgot {args[0]}.")
                : CommandResult.Error($"Cannot forget {args[0]}: {result}.");
        }));

        registry.Register(new ConsoleCommand("mp", "[value]", "Sets the player's MP (clamped to 0 to max). No argument shows it.", args =>
        {
            args.ExpectAtMost(1);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var mp = skills.User.Mp;
            if (args.Count == 1) mp.Set(WholeNumber(args, 0));
            return CommandResult.Success($"MP {mp.Current} / {mp.Max}.");
        }));

        registry.Register(new ConsoleCommand("bind", "<slot> <skill>",
            $"Puts a learned skill in skillbar slot 1 to {Skillbar.SlotCount} (it leaves its old slot; the slot's skill leaves the bar).", args =>
        {
            args.ExpectCount(2);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var slot = SlotNumber(args, 0);
            var id = args[1];
            if (skills.Find(id) is null) return CommandResult.Error($"Unknown skill '{id}'. Skills: {string.Join(", ", skills.Skills.Select(s => s.Id))}.");
            return skills.Bar.Assign(slot, id) switch
            {
                SkillbarResult.Done => CommandResult.Success($"Slot {slot} is {id}."),
                SkillbarResult.NotLearned => CommandResult.Error($"{id} is not learned. Learn it first."),
                SkillbarResult.NotSlottable when skills.Find(id)!.IsPassive => CommandResult.Error($"{id} is a passive: it is always active and never goes on the skillbar."),
                SkillbarResult.NotSlottable => CommandResult.Error($"{id} can't go on the skillbar: it needs A or D held, so a key can't fire it."),
                var refused => CommandResult.Error($"Cannot bind {id} to slot {slot}: {refused}."),
            };
        }));

        registry.Register(new ConsoleCommand("unbind", "<slot>", $"Empties skillbar slot 1 to {Skillbar.SlotCount}.", args =>
        {
            args.ExpectCount(1);
            if (LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            var slot = SlotNumber(args, 0);
            return skills.Bar.Clear(slot) ? CommandResult.Success($"Slot {slot} is empty.") : CommandResult.Success($"Slot {slot} was already empty.");
        }));

        RegisterItems(registry);
    }

    private static void RegisterItems(CommandRegistry registry)
    {
        registry.Register(new ConsoleCommand("give", "<item> [rarity] [count]",
            $"Puts a new item in the inventory ({string.Join(", ", Rarities.All.Select(r => r.ToString().ToLowerInvariant()))}; default common; count for materials).", args =>
        {
            args.ExpectCount(1, 2, 3);
            if (LocalItems() is not { } items) return CommandResult.Error(NoPlayer);
            var catalog = items.Inventory.Catalog;
            if (!catalog.TryGet(args[0], out var definition))
                return CommandResult.Error($"Unknown item '{args[0]}'. Items: {string.Join(", ", catalog.Items.Select(i => i.Id).Order(StringComparer.Ordinal))}.");
            var rarity = args.Count >= 2 ? RarityNamed(args[1]) : Rarity.Common;
            // A material always has its definition's rarity.
            if (definition.Kind == ItemKind.Material) rarity = definition.Rarity;
            var count = args.Count == 3 ? WholeNumber(args, 2) : 1;
            var most = definition.Kind == ItemKind.Material ? definition.MaxStack ?? ItemData.DefaultMaxStack : 1;
            if (count < 1 || count > most) throw new CommandArgException($"Count must be from 1 to {most} for {definition.Id}.");
            if (!items.Inventory.HasRoomFor([(definition.Id, rarity, count)])) return CommandResult.Error("The inventory is full.");
            var item = items.Inventory.Ids.Issue(definition, rarity, count);
            var added = items.Inventory.TryAdd(item);
            return added.Done
                ? CommandResult.Success($"Gave {Describe(item)}.")
                : CommandResult.Error($"Cannot give {definition.Id}: {added.Refusal}.");
        }));

        registry.Register(new ConsoleCommand("equip", "<item>", "Wears the first inventory item with that id (a worn item in its slot goes back into the inventory).", args =>
        {
            args.ExpectCount(1);
            if (LocalItems() is not { } items) return CommandResult.Error(NoPlayer);
            // The worn items' level is otherwise pushed at the start of a tick: push it now so a level set this tick counts.
            PlayerController.Local?.SyncItems();
            var slot = items.Inventory.Slots.ToList().FindIndex(i => i?.DefinitionId == args[0]);
            if (slot < 0) return CommandResult.Error($"No '{args[0]}' in the inventory (see items).");
            var refusal = items.Equipment.TryEquip(slot);
            PlayerController.Local?.SyncItems();
            return refusal == ItemRefusal.None
                ? CommandResult.Success($"Equipped {args[0]}. {ItemsReport(items)}")
                : CommandResult.Error($"Cannot equip {args[0]}: {refusal}.");
        }));

        registry.Register(new ConsoleCommand("unequip", "<slot>", "Takes the item worn in an equipment slot back into the inventory.", args =>
        {
            args.ExpectCount(1);
            if (LocalItems() is not { } items) return CommandResult.Error(NoPlayer);
            var refusal = items.Equipment.TryUnequip(args[0]);
            PlayerController.Local?.SyncItems();
            return refusal switch
            {
                ItemRefusal.None => CommandResult.Success($"Unequipped {args[0]}. {ItemsReport(items)}"),
                ItemRefusal.UnknownEquipmentSlot => CommandResult.Error($"Unknown slot '{args[0]}'. Slots: {string.Join(", ", items.Equipment.SlotIds)}."),
                _ => CommandResult.Error($"Cannot unequip {args[0]}: {refusal}."),
            };
        }));

        registry.Register(new ConsoleCommand("enhance", "<slot> [level]",
            "Sets the enhancement level of the item worn in an equipment slot (kept to 0 to the max; no materials, no roll). No level shows it.", args =>
        {
            args.ExpectCount(1, 2);
            if (LocalItems() is not { } items) return CommandResult.Error(NoPlayer);
            var equipment = items.Equipment;
            var max = items.Inventory.Catalog.Enhancement.MaxLevel;
            if (!equipment.SlotIds.Contains(args[0])) return CommandResult.Error($"Unknown slot '{args[0]}'. Slots: {string.Join(", ", equipment.SlotIds)}.");
            if (equipment.In(args[0]) is not { } worn) return CommandResult.Error($"Nothing is worn in {args[0]}.");
            if (args.Count == 1) return CommandResult.Success($"{Describe(worn)} is at +{worn.Level} of +{max}.");
            var asked = WholeNumber(args, 1);
            var refusal = equipment.TrySetWornLevel(args[0], asked, out var item);
            // A worn item's new level reaches max MP and the next skill's numbers at once.
            PlayerController.Local?.SyncItems();
            if (refusal != ItemRefusal.None) return CommandResult.Error($"Cannot enhance {args[0]}: {refusal}.");
            var kept = item!.Level != asked ? $" (kept to 0 to +{max})" : "";
            return CommandResult.Success($"Set {Describe(item)} to +{item.Level}{kept}.");
        }));

        registry.Register(new ConsoleCommand("rune", "<rune> [rarity]",
            $"Puts a new rune in the inventory ({string.Join(", ", Rarities.All.Select(r => r.ToString().ToLowerInvariant()))}; default common).", args =>
        {
            args.ExpectCount(1, 2);
            if (LocalItems() is not { } items) return CommandResult.Error(NoPlayer);
            var catalog = items.Inventory.Catalog;
            var runes = catalog.Items.Where(i => i.Kind == ItemKind.Rune).Select(i => i.Id).Order(StringComparer.Ordinal).ToList();
            if (!catalog.TryGet(args[0], out var definition) || definition.Kind != ItemKind.Rune)
                return CommandResult.Error($"Unknown rune '{args[0]}'. Runes: {string.Join(", ", runes)}.");
            var rarity = args.Count == 2 ? RarityNamed(args[1]) : Rarity.Common;
            var item = items.Inventory.Ids.Issue(definition, rarity);
            var added = items.Inventory.TryAdd(item);
            return added.Done
                ? CommandResult.Success($"Gave {Describe(item)}.")
                : CommandResult.Error(added.Refusal == ItemRefusal.InventoryFull ? "The inventory is full." : $"Cannot give {definition.Id}: {added.Refusal}.");
        }));

        registry.Register(new ConsoleCommand("board", "", "Lists the rune board: each slot's rune and whether it counts, and the reached set bonuses.", args =>
        {
            args.ExpectCount(0);
            if (LocalItems() is not { } items || LocalSkills() is not { } skills) return CommandResult.Error(NoPlayer);
            // The board's level is otherwise pushed at the start of a tick: push it now so a level set this tick counts.
            PlayerController.Local?.SyncItems();
            return CommandResult.Success(BoardReport(items.RuneBoard, skills.Tree));
        }));

        registry.Register(new ConsoleCommand("items", "", "Lists the inventory and the worn equipment.", args =>
        {
            args.ExpectCount(0);
            return LocalItems() is { } items ? CommandResult.Success(ItemsReport(items)) : CommandResult.Error(NoPlayer);
        }));

        registry.Register(new ConsoleCommand("loot_seed", "[n]",
            "Sets the loot seed: the session's ground loot, every player's enhancement rolls and the next run's (that run only). No argument shows it.", args =>
        {
            args.ExpectAtMost(1);
            var session = LootSession.Current;
            if (args.Count == 0)
                return CommandResult.Success($"Session seed {(session.SessionSeedIfSet is { } current ? current.ToString(CultureInfo.InvariantCulture) : "not drawn yet")}; "
                    + $"{(session.RunSeed is { } run ? $"run {run.ToString(CultureInfo.InvariantCulture)}" : "no run")}; "
                    + $"next run {(session.NextRunSeed is { } next ? next.ToString(CultureInfo.InvariantCulture) : "draws one")}.");
            if (!ulong.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var seed))
                throw new CommandArgException($"'{args[0]}' is not a whole number from 0 to {ulong.MaxValue}.");
            session.SetSeed(seed);
            var keeps = session.RunSeed is { } running ? $"; this run keeps {running.ToString(CultureInfo.InvariantCulture)}" : "";
            return CommandResult.Success($"Loot seed {seed}: the session, every player's enhancement and the next run{keeps}.");
        }));
    }

    private static PlayerItems? LocalItems() => PlayerController.Local?.Items;

    /// <summary>One of the five rarity names, any case; names only: Enum.TryParse would also take numbers and comma lists.</summary>
    private static Rarity RarityNamed(string text)
    {
        var named = Rarities.All.Where(r => string.Equals(r.ToString(), text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count != 1)
            throw new CommandArgException($"Rarity must be one of {string.Join(", ", Rarities.All.Select(r => r.ToString().ToLowerInvariant()))}.");
        return named[0];
    }

    private static string BoardReport(RuneBoard board, SkillTree tree)
    {
        var shown = RuneBoardView.Build(board, tree.IsLearned, RunState.Current is not null);
        var slots = shown.Slots.Where(s => s.Item is not null).Select(s => $"{s.Slot + 1}: {Describe(s.Item!)} {s.Shown switch
        {
            RuneSlotShown.Counts => "counts",
            RuneSlotShown.SkillNotLearned => $"(skill {s.Rune!.SkillId} not learned)",
            RuneSlotShown.LevelTooLow => "(level too low)",
            _ => "(unknown rune)",
        }}").ToList();
        var sets = shown.Sets.Select(p => p.Bonuses.Any(b => b.Reached)
            ? $"{p.SetId} {p.Count} counted, bonuses reached at {string.Join("/", p.Bonuses.Where(b => b.Reached).Select(b => b.Pieces))} pieces"
            : $"{p.SetId} {p.Count} counted, no bonus reached");
        return $"Rune board {slots.Count} / {shown.Slots.Count}{(slots.Count > 0 ? $" ({string.Join("; ", slots)})" : "")}. "
            + $"Sets: {(shown.Sets.Count > 0 ? string.Join("; ", sets) : "none")}.";
    }

    private static string Describe(ItemInstance item) =>
        $"{item.DefinitionId} ({item.Rarity.ToString().ToLowerInvariant()}{(item.Level > 0 ? $" +{item.Level}" : "")}{(item.Count > 1 ? $" x{item.Count}" : "")}, id {item.Id})";

    private static string ItemsReport(PlayerItems items)
    {
        var bag = items.Inventory.Slots.Select((item, slot) => (item, slot)).Where(p => p.item is not null)
            .Select(p => $"{p.slot + 1}: {Describe(p.item!)}").ToList();
        var worn = items.Equipment.SlotIds.Select(slot => $"{slot}: {(items.Equipment.In(slot) is { } item ? Describe(item) : "-")}");
        return $"Inventory {bag.Count} / {items.Inventory.Slots.Count}{(bag.Count > 0 ? $" ({string.Join("; ", bag)})" : "")}. Worn: {string.Join("; ", worn)}.";
    }

    private static int SlotNumber(CommandArgs args, int index)
    {
        var slot = WholeNumber(args, index);
        if (slot < 1 || slot > Skillbar.SlotCount) throw new CommandArgException($"Slot must be from 1 to {Skillbar.SlotCount}.");
        return slot;
    }

    /// <summary>
    /// Unlocks <paramref name="skillId"/> if needed and ranks it up to <paramref name="rank"/>, with level and points out of
    /// the way (points are still spent). Returns why the tree refused a step, or null when it reached the rank.
    /// </summary>
    public static SkillTreeResult? Learn(SkillTree tree, string skillId, int rank)
    {
        const int anyLevel = int.MaxValue;
        while ((tree.Find(skillId)?.Rank ?? 0) < rank)
        {
            var points = tree.PointsSpent + tree.Data.PointsPerRank;
            var result = tree.IsLearned(skillId) ? tree.RankUp(skillId, anyLevel, points) : tree.Unlock(skillId, anyLevel, points);
            if (result != SkillTreeResult.Done) return result;
        }
        return null;
    }

    private static PlayerSkills? LocalSkills() => PlayerController.Local?.SkillProgress;

    private static string WrathReport(Ashgate.Combat.Players.PlayerWrath wrath)
    {
        var gauge = wrath.Gauge;
        if (!gauge.IsUnlocked) return "No Wrath gauge yet: it opens with the advanced branch.";
        var buff = wrath.Buff is null ? "" : $" Buff: {wrath.BuffTicksLeft} ticks left.";
        return $"Wrath {gauge.Current} / {gauge.Max}{(gauge.IsFull ? " (full)" : "")}.{buff}";
    }

    private static string BranchReport(SkillTree tree) =>
        tree.Branch is { } branch ? $"Branch {(branch == SkillSection.BranchA ? "a" : "b")}: {tree.Data.BranchInfo(branch).Name}." : "No advanced branch.";

    private static string LevelReport(PlayerSkills skills)
    {
        var level = skills.Level;
        var exp = level.AtCap ? "EXP max" : $"EXP {level.Exp} / {level.ExpToNext}";
        return $"Level {level.Level}, {exp}, {level.SkillPointsEarned} skill points earned.";
    }

    /// <summary>
    /// A note when more points are spent than the level earned (<c>learn</c> ignores points): the window shows 0 available
    /// and later levels pay the rest back first. Empty otherwise.
    /// </summary>
    public static string OwedText(PlayerSkills skills)
    {
        var owed = skills.Tree.PointsSpent - skills.Level.SkillPointsEarned;
        return owed <= 0 ? "" : $" {owed} skill point{(owed == 1 ? "" : "s")} spent past what level {skills.Level.Level} earned; the next levels pay {(owed == 1 ? "it" : "them")} back first.";
    }

    private static int WholeNumber(CommandArgs args, int index)
    {
        var value = args.Float(index);
        if (value != MathF.Floor(value)) throw new CommandArgException($"'{args[index]}' is not a whole number.");
        return (int)Math.Clamp(value, int.MinValue, int.MaxValue);
    }

    /// <summary>
    /// True slow or fast motion: the tick rate scales with the time scale, so
    /// every tick is still 1/base s of game time and tick-counted rules (input
    /// buffer, frame data) scale too. Returns the scale actually applied
    /// (rounded to a whole tick rate).
    /// </summary>
    public static float SetTimeScale(float scale)
    {
        var baseRate = GameTime.BaseTicksPerSecond;
        var ticks = Mathf.Max(1, Mathf.RoundToInt(baseRate * scale));
        Engine.PhysicsTicksPerSecond = ticks;
        Engine.TimeScale = (double)ticks / baseRate;
        return (float)Engine.TimeScale;
    }

    /// <summary>
    /// The farthest point toward <paramref name="target"/> a dummy-sized sphere,
    /// swept from the player at chest height, reaches without touching the
    /// room ("world" and "player_blockers").
    /// </summary>
    /// <summary>The enemy's body radius (its "Collision" capsule) plus the dummy probe's margin; the dummy's probe for any other shape.</summary>
    public static float ProbeRadius(Enemy enemy) =>
        enemy.GetNodeOrNull<CollisionShape3D>("Collision")?.Shape is CapsuleShape3D capsule
            ? Mathf.Max(capsule.Radius + ProbeMargin, DummyProbeRadius)
            : DummyProbeRadius;

    private const float ProbeMargin = DummyProbeRadius - 0.35f;

    private static Vector3 ClearOfWalls(Node3D player, Vector3 target, float radius = DummyProbeRadius)
    {
        var start = player.GlobalPosition;
        var motion = target - start;
        // Freed here, not by the GC: a shape still waiting for its finalizer at exit is reported as a leaked RID.
        using var sphere = new SphereShape3D { Radius = radius };
        using var query = new PhysicsShapeQueryParameters3D
        {
            Shape = sphere,
            Transform = new Transform3D(Basis.Identity, start + Vector3.Up * DummyProbeHeight),
            Motion = motion,
            CollisionMask = TrainingDummy.BodyMask & ~TrainingDummy.PlayerLayer,
        };
        var result = player.GetWorld3D().DirectSpaceState.CastMotion(query);
        var safe = result.Length > 0 ? Mathf.Clamp(result[0], 0f, 1f) : 1f;
        return start + motion * safe;
    }

    /// <summary>
    /// Kills every living enemy under the current scene now (as <see cref="Enemy.Kill"/>: a death like any other, so
    /// rooms count it), including ones still spawning in. Returns how many died.
    /// </summary>
    public static int KillAllEnemies(SceneTree tree)
    {
        if (tree.CurrentScene is not { } scene) return 0;
        var tick = WorldClock.Tick;
        var killed = 0;
        foreach (var enemy in EnemiesUnder(scene))
            if (enemy.Kill(tick)) killed++;
        return killed;
    }

    private static List<Enemy> EnemiesUnder(Node root)
    {
        var found = new List<Enemy>();
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is Enemy enemy && !enemy.IsQueuedForDeletion()) found.Add(enemy);
            foreach (var child in node.GetChildren()) stack.Push(child);
        }
        return found;
    }

    private static Node? Player(SceneTree tree) => tree.GetFirstNodeInGroup(IDevCheatTarget.PlayerGroup);

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static string Format(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Format(Vector3 v) => $"({Format(v.X)}, {Format(v.Y)}, {Format(v.Z)})";
}
#endif
