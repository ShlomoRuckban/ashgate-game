using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Items;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the enhancement scenarios: stones in the inventory and the pinned seed.</summary>
internal static class EnhanceBench
{
    /// <summary>The seed whose enhancement rolls for player 1 the unit tests pin (worked out by a separate Python implementation).</summary>
    public const ulong Seed = 42;

    /// <summary>
    /// Seed 42's first ten attempts for player 1 from +0 with the shipped chances (<c>EnhancementTests.One_seed_gives_pinned_results_through_the_inventory</c>):
    /// (succeeded, level after).
    /// </summary>
    public static readonly (bool, int)[] Pinned =
        [(true, 1), (true, 2), (false, 2), (false, 2), (true, 3), (true, 4), (false, 4), (false, 4), (true, 5), (false, 4)];

    public static void GiveStones(PlayerItems items, int count)
    {
        if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) throw new ScenarioFailure("setup: no stone");
        if (!items.Inventory.TryAdd(items.Inventory.Ids.Issue(stone, stone.Rarity, count)).Done) throw new ScenarioFailure("setup: the stones didn't fit");
    }

    public static string State(InventoryWindow w) =>
        $"enhance disabled {w.EnhanceButton.Disabled} ('{w.EnhanceButton.TooltipText}'); info '{(w.EnhanceInfo.Visible ? w.EnhanceInfo.Text : "(hidden)")}'; "
        + $"message '{w.Message.Text}'; details '{w.Details.Text.Replace('\n', ' ')}'";
}

/// <summary>
/// With the session's generator seeded (42), an attempt from +0 to +1 on the worn Common boots (3% MP cost and cooldown cut,
/// one more of each per level) succeeds through the window: one stone is used, the boots are +1, the selected item's lines and
/// the totals line show the 4% cooldown cut, the bag button of a +1 sword shows "+1", and the launcher's next use takes the
/// new cut (its cooldown is the base cut by 4%, not 3%: a number that moves at this level).
/// </summary>
public sealed class EnhancePlusOneScenario : Scenario
{
    private const string Skill = "warrior.launcher";
    private long _boots;
    private long _sword;
    private int _baseCooldown;
    private string _before = "";
    private bool _beforeOk;

    public override string Name => "enhance_plus_one";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            LootSession.SetSeed(EnhanceBench.Seed);
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _boots = GearBench.Give(items, "gear.leather_boots").Id;
            GearBench.Equip(player, _boots);
            var sword = items.Inventory.Ids.Issue(Definition(items, LootBench.Sword), Rarity.Common) with { Level = 1 };
            if (!items.Inventory.TryAdd(sword).Done) throw new ScenarioFailure("setup: the +1 sword didn't fit");
            _sword = sword.Id;
            EnhanceBench.GiveStones(items, 3);
            if (Use(player) is not { } plain) throw new ScenarioFailure($"setup: {Skill} isn't usable");
            _baseCooldown = BaseSkills.Data(Skill).Resolve(plain.Rank).CooldownTicks;
            if (ItemSkillEffect.Cut(_baseCooldown, 3) == ItemSkillEffect.Cut(_baseCooldown, 4))
                throw new ScenarioFailure($"setup: {Skill}'s cooldown {_baseCooldown} is the same cut by 3% and 4%");
        }, "seed 42; the Common boots worn, a +1 sword and 3 stones in the inventory")
        .Tap(1, InputActions.Inventory)
        .At(3, ctx =>
        {
            InventoryBench.SelectWorn(ctx, "feet");
            var w = InventoryBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            var use = Use(player);
            _before = $"{EnhanceBench.State(w)}; {Skill} cooldown {use?.CooldownTicks} (base {_baseCooldown})";
            _beforeOk = !w.EnhanceButton.Disabled && w.EnhanceInfo.Visible
                && w.EnhanceInfo.Text == "Enhance +0 to +1: 100% chance · costs 1 Enhancement Stone (you have 3) · a failure keeps +0"
                && w.Details.Text.Contains("cooldown -3%") && use?.CooldownTicks == ItemSkillEffect.Cut(_baseCooldown, 3);
        }, "select the worn boots")
        .Check(3, "before: Enhance is enabled and shows +0 to +1 at 100% for 1 of 3 stones; the boots cut 3%, and so does the launcher's cooldown", ctx =>
        {
            ctx.Log(_before);
            return _beforeOk;
        })
        .At(4, ctx => SkillWindowBench.Press(InventoryBench.Window(ctx).EnhanceButton), "press Enhance")
        .Check(5, "the attempt succeeded: the boots are +1 (same id), one stone used, and the message says so", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            var boots = items.Equipment.In("feet");
            ctx.Log($"boots {boots?.Id} +{boots?.Level}, stones {items.Inventory.CountOf(LootBench.Stone)}; {EnhanceBench.State(w)}");
            return boots?.Id == _boots && boots.Level == 1 && items.Inventory.CountOf(LootBench.Stone) == 2
                && w.Message.Text == "Leather Boots +0 to +1: success, now +1. Used 1 Enhancement Stone.";
        })
        .Check(5, "the shown stats rose: the selected item's lines and the totals line say cooldown -4%", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log($"details '{w.Details.Text.Replace('\n', ' ')}'; totals '{w.TotalsLabel.Text}'; worn '{w.WornButton("feet")?.Text}'");
            return w.Details.Text.Contains("Leather Boots (Common) +1") && w.Details.Text.Contains("cooldown -4%") && w.Details.Text.Contains("MP cost -4%")
                && w.TotalsLabel.Text.Contains("cooldown -4%") && w.WornButton("feet")?.Text.EndsWith("+1") == true
                && w.EnhanceInfo.Text.StartsWith("Enhance +1 to +2: 92% chance");
        })
        .Check(5, "the launcher's next use takes the +1 boots' 4% cooldown cut", ctx =>
        {
            var use = Use(LaunchWatch.Player(ctx));
            ctx.Log($"{Skill} cooldown {use?.CooldownTicks}: base {_baseCooldown}, 3% cut {ItemSkillEffect.Cut(_baseCooldown, 3)}, 4% cut {ItemSkillEffect.Cut(_baseCooldown, 4)}");
            return use?.CooldownTicks == ItemSkillEffect.Cut(_baseCooldown, 4);
        })
        .Check(5, "the +1 sword's bag button shows +1", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var slot = InventoryBench.SlotOf(GearBench.Items(LaunchWatch.Player(ctx)), _sword);
            ctx.Log($"sword button '{w.BagButton(slot)?.Text}'");
            return w.BagButton(slot)?.Text == "Worn Sword +1";
        })
        .Screenshot(5, "enhanced")
        .End(5);

    private static ResolvedSkill? Use(PlayerController player) =>
        player.SkillProgress?.Tree is { } tree && tree.TryResolve(Skill, out var use) ? use : null;

    private static ItemData Definition(PlayerItems items, string id) =>
        items.Inventory.Catalog.TryGet(id, out var definition) ? definition : throw new ScenarioFailure($"setup: no {id}");
}

/// <summary>
/// Seed 42 continues across a scene change, and a failure costs what it should. In the test room, with seed 42 set and 10 stones,
/// the window's first attempt on a Common helm in the inventory gives (success, +1); the test room is then loaded again, and
/// the next nine attempts through the window in the new scene continue the pinned sequence: (success, +2), (failure, +2), and
/// so on. Attempt 8 fails for a target of +5 and keeps +4 ("failed, stays +4"); attempt 10 fails for a target of +6 and drops
/// the helm from +5 to +4 ("failed, drops to +4"); the helm keeps its id and stays in the inventory, and all 10 stones are used.
/// </summary>
public sealed class EnhanceSeedAcrossScenesScenario : Scenario
{
    private const int Last = 90;
    private long _helm;
    private Node? _first;
    private int _phase;
    private readonly List<(bool, int)> _results = [];
    private readonly List<string> _messages = [];
    private string _end = "";

    public override string Name => "enhance_seed_across_scenes";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _first = ctx.Scene;
                LootSession.SetSeed(EnhanceBench.Seed);
                var player = LaunchWatch.Player(ctx);
                player.SyncItems();
                var items = GearBench.Items(player);
                _helm = GearBench.Give(items, "gear.worn_helm").Id;
                EnhanceBench.GiveStones(items, 10);
            }, "seed 42; a Common helm and 10 stones in the inventory")
            .Tap(1, InputActions.Inventory)
            .At(3, ctx =>
            {
                InventoryBench.SelectBag(ctx, _helm);
                Attempt(ctx);
                InventoryBench.Window(ctx).Close();
            }, "one attempt in the first scene, then close the window")
            .At(4, ctx =>
            {
                if (SceneCache.ChangeTo(ctx.Tree, DungeonBench.TestRoom) != Error.Ok) throw new ScenarioFailure("load the test room again");
            }, "load the test room again");
        for (var f = 5; f <= Last; f++) s.At(f, Watch, "in the new scene: open the window and make nine more attempts");
        s.Check(Last, "the scene changed and all ten attempts were made", ctx =>
            {
                ctx.Log($"results [{string.Join(", ", _results)}]");
                return _phase == 3 && _results.Count == EnhanceBench.Pinned.Length;
            })
            .Check(Last, "the ten attempts give seed 42's pinned sequence: one generator for the session, not one per scene", ctx =>
            {
                ctx.Log($"got [{string.Join(", ", _results)}], pinned [{string.Join(", ", EnhanceBench.Pinned)}]");
                return _results.SequenceEqual(EnhanceBench.Pinned);
            })
            .Check(Last, "a failure for +5 keeps +4, a failure for +6 drops +5 to +4, and the messages say so", ctx =>
            {
                ctx.Log($"attempt 8: '{At(7)}'; attempt 10: '{At(9)}'");
                return At(7) == "Worn Helm +4 to +5: failed, stays +4. Used 1 Enhancement Stone."
                    && At(9) == "Worn Helm +5 to +6: failed, drops to +4. Used 1 Enhancement Stone.";
            })
            .Check(Last, "the helm keeps its id, stays in the inventory at +4, and all 10 stones are used", ctx =>
            {
                ctx.Log(_end);
                return _end == $"helm {_helm} +4 in the inventory, stones 0";
            })
            .End(Last);
    }

    private string At(int i) => i < _messages.Count ? _messages[i] : "(none)";

    private void Attempt(ScenarioContext ctx)
    {
        var w = InventoryBench.Window(ctx);
        if (w.EnhanceButton.Disabled) throw new ScenarioFailure($"attempt {_results.Count + 1}: Enhance is disabled ({EnhanceBench.State(w)})");
        var items = GearBench.Items(PlayerController.Local ?? throw new ScenarioFailure("no local player"));
        var stones = items.Inventory.CountOf(LootBench.Stone);
        SkillWindowBench.Press(w.EnhanceButton);
        var helm = items.Inventory.Slots.FirstOrDefault(i => i?.Id == _helm) ?? throw new ScenarioFailure($"attempt {_results.Count + 1}: the helm left the inventory");
        if (items.Inventory.CountOf(LootBench.Stone) != stones - 1) throw new ScenarioFailure($"attempt {_results.Count + 1}: stones {stones} -> {items.Inventory.CountOf(LootBench.Stone)}");
        _results.Add((w.Message.Text.Contains(": success,"), helm.Level));
        _messages.Add(w.Message.Text);
    }

    private void Watch(ScenarioContext ctx)
    {
        if (ctx.Tree.CurrentScene is not { } scene || scene == _first || !scene.IsNodeReady()) return;
        if (PlayerController.Local is not { } player || player.GetTree() is null || !player.IsInsideTree()) return;
        var w = InventoryBench.Window(ctx);
        switch (_phase)
        {
            case 0:
                player.SyncItems();
                w.Open();
                _phase = 1;
                break;
            case 1:
                if (!w.IsOpen) throw new ScenarioFailure("the window didn't open in the new scene");
                if (w.SelectedId != _helm)
                {
                    var slot = InventoryBench.SlotOf(GearBench.Items(player), _helm);
                    SkillWindowBench.Press(w.BagButton(slot) ?? throw new ScenarioFailure("the helm has no bag button"));
                }
                _phase = 2;
                break;
            case 2:
                Attempt(ctx);
                if (_results.Count < EnhanceBench.Pinned.Length) break;
                var items = GearBench.Items(player);
                var helm = items.Inventory.Slots.FirstOrDefault(i => i?.Id == _helm);
                _end = $"helm {helm?.Id} +{helm?.Level} in the inventory, stones {items.Inventory.CountOf(LootBench.Stone)}";
                w.Close();
                _phase = 3;
                break;
        }
    }
}

/// <summary>
/// The enhance action is disabled during a run. In the dungeon before the run, Enhance on the worn helm is enabled; once the run
/// starts it is disabled with "Not during a dungeon run" as its tooltip (the rune board's run gate text), its line still shows
/// the chance and cost, and an attempt made anyway is refused with that reason: nothing is used and the level stays.
/// </summary>
public sealed class EnhanceDisabledDuringRunScenario : Scenario
{
    private const int Last = 60;
    private long _helm;
    private string _before = "";
    private bool _beforeOk;
    private int _phase;
    private string _during = "";
    private bool _duringOk;
    private string _pressed = "";
    private bool _pressedOk;

    public override string Name => "enhance_disabled_during_run";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                player.GodMode = true;
                player.SyncItems();
                var items = GearBench.Items(player);
                _helm = GearBench.Give(items, "gear.worn_helm").Id;
                GearBench.Equip(player, _helm);
                EnhanceBench.GiveStones(items, 3);
            }, "the Common helm worn, 3 stones")
            .At(1, ctx =>
            {
                var w = InventoryBench.Window(ctx);
                w.Open();
            }, "open the window before the run")
            .At(2, ctx =>
            {
                InventoryBench.SelectWorn(ctx, "head");
                var w = InventoryBench.Window(ctx);
                _before = $"run started {DungeonBench.Run(ctx).Run is not null}; {EnhanceBench.State(w)}";
                _beforeOk = DungeonBench.Run(ctx).Run is null && !w.EnhanceButton.Disabled;
                w.Close();
                var player = LaunchWatch.Player(ctx);
                player.Teleport(ctx.Get<Node3D>("RunStart").GlobalPosition with { Y = 0 });
            }, "before the run: select the helm; then close the window and step onto the run's start");
        for (var f = 3; f <= Last; f++) s.At(f, Watch, "once the run starts: open the window, select the helm, press Enhance anyway");
        s.Check(Last, "before the run, Enhance on the worn helm is enabled", ctx =>
            {
                ctx.Log(_before);
                return _beforeOk;
            })
            .Check(Last, "during the run, Enhance is disabled with the run gate's tooltip and its line still shows the chance and cost", ctx =>
            {
                ctx.Log(_during);
                return _duringOk;
            })
            .Check(Last, "an attempt made anyway is refused with that reason: no stone used, the helm stays +0", ctx =>
            {
                ctx.Log(_pressed);
                return _pressedOk;
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        var w = InventoryBench.Window(ctx);
        var items = GearBench.Items(LaunchWatch.Player(ctx));
        switch (_phase)
        {
            case 0:
                if (run.Run is null) return;
                w.Open();
                _phase = 1;
                break;
            case 1:
                InventoryBench.SelectWorn(ctx, "head");
                _during = EnhanceBench.State(w);
                _duringOk = w.EnhanceButton.Disabled && w.EnhanceButton.TooltipText == "Not during a dungeon run"
                    && InventoryWindow.EnhanceRefusalText(EnhanceRefusal.DuringRun) == RuneBoardTab.Refusal(ItemRefusal.RunActive)
                    && w.EnhanceInfo.Visible && w.EnhanceInfo.Text.StartsWith("Enhance +0 to +1: 100% chance");
                w.EnhanceSelected();
                var helm = items.Equipment.In("head");
                _pressed = $"message '{w.Message.Text}'; helm {helm?.Id} +{helm?.Level}; stones {items.Inventory.CountOf(LootBench.Stone)}";
                _pressedOk = w.Message.Text == "Worn Helm can't be enhanced: not during a dungeon run." && helm?.Id == _helm && helm.Level == 0
                    && items.Inventory.CountOf(LootBench.Stone) == 3;
                w.Close();
                _phase = 2;
                break;
        }
    }
}

/// <summary>
/// The Wrath line marks an end the Wrath caps cut. With the shipped caps (low end 10%, high end 18% of the gauge) and gloves adding
/// 500 to the low end and 100 to the high end (test data), once branch A unlocks the gauge the low end is 1300 summed, cut to
/// 1000 and marked "(capped)"; the high end (1500) is under its cap and unmarked. Without the gloves neither end is marked.
/// </summary>
public sealed class EnhanceWrathLineCappedScenario : Scenario
{
    private const string Gloves = "gear.test_low_wrath_gloves";
    private long _gloves;

    public override string Name => "inventory_wrath_line_capped";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var shipped = ItemLibrary.Current.Catalog;
            var catalog = new ItemCatalog(
                [.. shipped.Items, new ItemData { Id = Gloves, Name = Gloves, Kind = ItemKind.Gear, Slot = "hands", Stats = [new ItemStats { WrathRollMinAdd = 500, WrathRollMaxAdd = 100 }] }],
                shipped.Tuning, shipped.Enhancement);
            if (catalog.Problems.Count > 0) throw new ScenarioFailure($"test items: {string.Join(" | ", catalog.Problems)}");
            LootSession.UseCatalog(catalog);
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            _gloves = GearBench.Give(GearBench.Items(player), Gloves).Id;
        }, "shipped caps; the test gloves in the inventory")
        .At(1, ctx => WrathBench.Branch(ctx, SkillSection.BranchA), "choose branch A, which unlocks the Wrath gauge")
        .At(2, ctx => InventoryBench.Window(ctx).Open(), "open the window")
        .Check(3, "without the gloves no end is marked", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log($"'{w.WrathLabel.Text}'");
            return w.WrathLabel.Text.StartsWith("Perfect-guard Wrath roll now:") && !w.WrathLabel.Text.Contains("(capped)");
        })
        .At(4, ctx => GearBench.Equip(LaunchWatch.Player(ctx), _gloves), "wear the gloves")
        .Check(5, "with the gloves the low end is cut to its cap and marked; the high end isn't", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            var data = WrathBench.Wrath(ctx).Gauge.Tuning;
            var lowCap = data.Max * ItemLibrary.Current.Catalog.Tuning.WrathRollLowCapPercent / 100;
            var high = data.PerfectGuardRollMax + player.Passives.WrathRollMaxAdd + 100;
            ctx.Log($"'{w.WrathLabel.Text}', range {player.PerfectGuardRange}, low cap {lowCap}, high {high}");
            return player.PerfectGuardRange == (lowCap, high)
                && w.WrathLabel.Text.StartsWith($"Perfect-guard Wrath roll now: {lowCap} (capped) to {high} (with");
        })
        .At(6, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(6);
}

/// <summary>
/// Gear whose levels add only the Wrath roll says so while the gauge is locked. With the Common shield worn (its levels add only
/// Wrath ends) and a Common helm (levels add max MP) in the inventory, at level 1: the shield's enhance line ends with the note and
/// Enhance stays enabled; the helm's line has no note. At level 12 with no branch chosen the gauge is still locked, and the note
/// names no level. Once branch A unlocks the gauge, the shield's line drops the note.
/// </summary>
public sealed class EnhanceShieldWrathLockedScenario : Scenario
{
    private const string Shield = "gear.worn_shield";
    private const string Note = " · adds only the Wrath roll, locked until you choose an advanced class";
    private const string ShieldLine = "Enhance +0 to +1: 100% chance · costs 1 Enhancement Stone (you have 3) · a failure keeps +0";
    private long _helm;

    public override string Name => "enhance_shield_wrath_locked";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            if (!items.Inventory.Catalog.TryGet(Shield, out var shield) || !shield.StatsPerLevel.IsOnlyWrath)
                throw new ScenarioFailure($"setup: the shipped shield's levels don't add only Wrath ends ({(shield is null ? "missing" : shield.StatsPerLevel)})");
            GearBench.Equip(player, GearBench.Give(items, Shield).Id);
            _helm = GearBench.Give(items, "gear.worn_helm").Id;
            EnhanceBench.GiveStones(items, 3);
            if (player.SkillProgress is not { } p || p.Wrath.Gauge.IsUnlocked) throw new ScenarioFailure("setup: the Wrath gauge isn't locked");
        }, "the Common shield worn, a Common helm and 3 stones in the inventory; the gauge locked")
        .At(1, ctx => InventoryBench.Window(ctx).Open(), "open the window")
        .At(2, ctx => InventoryBench.SelectWorn(ctx, "off_hand"), "select the worn shield")
        .Check(3, "the shield's enhance line ends with the locked-Wrath note, and Enhance stays enabled", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(EnhanceBench.State(w));
            return !w.EnhanceButton.Disabled && w.EnhanceInfo.Visible
                && w.EnhanceInfo.Text == ShieldLine + Note;
        })
        .At(4, ctx => InventoryBench.SelectBag(ctx, _helm), "select the helm")
        .Check(5, "the helm's line has no note", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(EnhanceBench.State(w));
            return w.EnhanceInfo.Visible && w.EnhanceInfo.Text.StartsWith("Enhance +0 to +1:") && !w.EnhanceInfo.Text.Contains("Wrath");
        })
        .At(6, ctx =>
        {
            var p = SkillBench.Progress(ctx);
            if (p.Tree.Data.AdvancedLevel >= 12) throw new ScenarioFailure($"setup: the advanced level {p.Tree.Data.AdvancedLevel} isn't below 12");
            p.Level.SetLevel(12, 0);
            LaunchWatch.Player(ctx).ApplyLevelGains();
            InventoryBench.SelectWorn(ctx, "off_hand");
        }, "level 12, no branch chosen; select the shield again")
        .Check(7, "at level 12 with no branch the gauge is still locked, and the note names no level", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var p = SkillBench.Progress(ctx);
            ctx.Log($"level {p.Level.Level}, branch {p.Tree.Branch?.ToString() ?? "none"}, gauge unlocked {p.Wrath.Gauge.IsUnlocked}; {EnhanceBench.State(w)}");
            return p.Level.Level == 12 && p.Tree.Branch is null && !p.Wrath.Gauge.IsUnlocked && w.EnhanceInfo.Text == ShieldLine + Note;
        })
        .Screenshot(7, "wrath_locked_note")
        .At(8, ctx =>
        {
            WrathBench.Branch(ctx, SkillSection.BranchA);
            InventoryBench.SelectWorn(ctx, "off_hand");
        }, "choose branch A, which unlocks the gauge; select the shield again")
        .Check(9, "with the gauge unlocked the shield's line has no note", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(EnhanceBench.State(w));
            return w.EnhanceInfo.Visible && w.EnhanceInfo.Text.StartsWith("Enhance +0 to +1:") && !w.EnhanceInfo.Text.Contains("Wrath");
        })
        .At(10, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(10);
}

#if DEBUG
/// <summary>
/// The dev console's <c>enhance &lt;slot&gt; [level]</c>: with the Common helm (4 max MP, one more per level) worn, <c>enhance head 7</c>
/// sets it to +7 and max MP rises by 7 at once; <c>enhance head 25</c> keeps it to the max (+10) and says so; <c>enhance head -3</c>
/// keeps it to +0; <c>enhance head</c> shows the level; an empty or unknown slot is refused. No stones are used.
/// </summary>
public sealed class ConsoleEnhanceScenario : Scenario
{
    private string _log = "";
    private bool _ok;

    public override string Name => "console_enhance";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            GearBench.Equip(player, GearBench.Give(GearBench.Items(player), "gear.worn_helm").Id);
        }, "the Common helm worn")
        .At(1, ctx =>
        {
            var console = LevelConsoleScenario.Console(ctx);
            var player = LaunchWatch.Player(ctx);
            var items = GearBench.Items(player);
            var mp = GearBench.Mp(player);
            var max0 = mp.Max;
            var seven = console.Submit("enhance head 7");
            var at7 = (items.Equipment.In("head")?.Level, mp.Max - max0);
            var high = console.Submit("enhance head 25");
            var at25 = (items.Equipment.In("head")?.Level, mp.Max - max0);
            var low = console.Submit("enhance head -3");
            var atLow = (items.Equipment.In("head")?.Level, mp.Max - max0);
            var show = console.Submit("enhance head");
            var empty = console.Submit("enhance feet 3");
            var unknown = console.Submit("enhance tail 3");
            _log = $"7: {seven.Ok} {at7} '{seven.Message}'; 25: {high.Ok} {at25} '{high.Message}'; -3: {low.Ok} {atLow}; show: {show.Ok} '{show.Message}'; "
                + $"feet: {empty.Ok} '{empty.Message}'; tail: {unknown.Ok}; stones {items.Inventory.CountOf(LootBench.Stone)}";
            _ok = seven.Ok && at7 == (7, 7) && high.Ok && at25 == (10, 10) && high.Message.Contains("kept to 0 to +10") && low.Ok && atLow == (0, 0)
                && show.Ok && show.Message.Contains("+0 of +10") && !empty.Ok && !unknown.Ok;
        }, "enhance head 7, 25, -3, then show it; an empty and an unknown slot")
        .Check(2, "enhance sets the worn level, kept to 0 to +10, max MP follows at once, and bad slots are refused", ctx =>
        {
            ctx.Log(_log);
            return _ok;
        })
        .End(2);
}
#endif
