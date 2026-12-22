using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Run;
using Ashgate.Controls;
using Ashgate.Items;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the inventory window scenarios: the window, its buttons and the player's items.</summary>
internal static class InventoryBench
{
    public static InventoryWindow Window(ScenarioContext ctx) =>
        ctx.Tree.GetFirstNodeInGroup(InventoryWindow.Group) as InventoryWindow ?? throw new ScenarioFailure("no inventory window autoload");

    public static int SlotOf(PlayerItems items, long id) => items.Inventory.Slots.ToList().FindIndex(i => i?.Id == id);

    /// <summary>Presses the bag button holding item <paramref name="id"/>, as a click does (not when it is already selected: a second press clears it).</summary>
    public static void SelectBag(ScenarioContext ctx, long id)
    {
        if (Window(ctx).SelectedId == id) return;
        var slot = SlotOf(GearBench.Items(LaunchWatch.Player(ctx)), id);
        if (Window(ctx).BagButton(slot) is not { } button) throw new ScenarioFailure($"item {id} has no bag button (slot {slot})");
        SkillWindowBench.Press(button);
        if (Window(ctx).SelectedId != id) throw new ScenarioFailure($"pressing slot {slot + 1} didn't select item {id}");
    }

    /// <summary>Presses the equipment button of <paramref name="slot"/>, as a click does (not when its item is already selected).</summary>
    public static void SelectWorn(ScenarioContext ctx, string slot)
    {
        var worn = GearBench.Items(LaunchWatch.Player(ctx)).Equipment.In(slot) ?? throw new ScenarioFailure($"nothing worn in {slot}");
        if (Window(ctx).SelectedId == worn.Id) return;
        if (Window(ctx).WornButton(slot) is not { } button) throw new ScenarioFailure($"no worn button for {slot}");
        SkillWindowBench.Press(button);
        if (Window(ctx).SelectedId != worn.Id) throw new ScenarioFailure($"pressing the {slot} button didn't select item {worn.Id}");
    }

    public static string State(InventoryWindow w) =>
        $"selected {w.SelectedId}; equip disabled {w.EquipButton.Disabled} ('{w.EquipButton.TooltipText}'); reason '{(w.Reason.Visible ? w.Reason.Text : "")}'; "
        + $"message '{w.Message.Text}'; totals '{w.TotalsLabel.Text}'";
}

/// <summary>
/// I opens the inventory window and the input gate holds gameplay keys while it is open: D doesn't move, LMB doesn't attack, and
/// R next to a drop takes nothing. K doesn't open the skill window over it. I closes it and gives the keys back; I opens it again
/// and Esc closes it without opening the menu. With the skill window open, I doesn't open the inventory window.
/// </summary>
public sealed class InventoryWindowGateScenario : Scenario
{
    private Vector3 _at;
    private long _dropId = -1;
    private long _itemId = -1;

    public override string Name => "inventory_window_gate";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _itemId = GearBench.Give(items, LootBench.Sword).Id;
            var refusal = LootBench.Drops.Throw(player, InventoryBench.SlotOf(items, _itemId), 1, out var drop);
            if (refusal != ItemRefusal.None || drop is null) throw new ScenarioFailure($"setup: the sword wasn't thrown ({refusal})");
            _dropId = drop.Id;
        }, "a sword thrown at the player's feet")
        .Check(1, "the window starts closed and the sword lies in reach", ctx =>
            !InventoryBench.Window(ctx).IsOpen && LootBench.Find(_dropId) is { } d && LootBench.Drops.Floor.InRange(ToNumerics(LaunchWatch.Player(ctx).GlobalPosition), d))
        .Tap(2, InputActions.Inventory)
        .Check(3, "I opens it, with the cursor free and gameplay input off", ctx =>
            InventoryBench.Window(ctx).IsOpen && UiInputGate.UiWantsCursor && !SkillbarBench.Pi(ctx).ReadsKeys)
        .At(3, ctx => _at = LaunchWatch.Player(ctx).GlobalPosition, "record where the player stands")
        .Press(4, InputActions.MoveRight)
        .Tap(5, InputActions.AttackLeft)
        .Tap(6, InputActions.PickUp)
        .Release(14, InputActions.MoveRight)
        .Check(16, "D, LMB and R did nothing in the window", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var held = GearBench.Items(player).Inventory.Holds(_itemId);
            ctx.Log($"moved {player.GlobalPosition.DistanceTo(_at):0.000} m, attacking {player.Motor.Chain.IsAttacking}, sword held {held}, drop on the floor {LootBench.Find(_dropId) is not null}");
            return player.GlobalPosition.DistanceTo(_at) < 0.01f && !player.Motor.Chain.IsAttacking && !held && LootBench.Find(_dropId) is not null;
        })
        .Tap(17, InputActions.Skills)
        .Check(18, "K doesn't open the skill window over it", ctx => InventoryBench.Window(ctx).IsOpen && !SkillWindowBench.Window(ctx).IsOpen)
        .Tap(19, InputActions.Inventory)
        .Check(20, "I closes it; gameplay input is back", ctx => !InventoryBench.Window(ctx).IsOpen && SkillbarBench.Pi(ctx).ReadsKeys && !UiInputGate.IsHeld)
        .Tap(22, InputActions.Inventory)
        .Check(23, "I opens it again", ctx => InventoryBench.Window(ctx).IsOpen)
        .Tap(24, InputActions.SystemMenu)
        .Check(25, "Esc closes it and doesn't open the menu", ctx =>
            !InventoryBench.Window(ctx).IsOpen && !SystemMenu.IsOpenIn(ctx.Tree) && SkillbarBench.Pi(ctx).ReadsKeys)
        .Tap(27, InputActions.Skills)
        .Check(28, "K opens the skill window", ctx => SkillWindowBench.Window(ctx).IsOpen)
        .Tap(29, InputActions.Inventory)
        .Check(30, "I doesn't open the inventory window over the skill window", ctx => !InventoryBench.Window(ctx).IsOpen && SkillWindowBench.Window(ctx).IsOpen)
        .Tap(31, InputActions.Skills)
        .Check(32, "K closes the skill window; gameplay input is back", ctx => !SkillWindowBench.Window(ctx).IsOpen && SkillbarBench.Pi(ctx).ReadsKeys)
        .End(32);

    private static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);
}

/// <summary>
/// Equip and unequip through the window (test gear): wearing the +50 max MP helm raises max MP at once and the totals line shows
/// "Max MP +50"; wearing the +50% skill damage blade adds "skill damage +50%"; wearing the +1000 Wrath gloves shows their adds in
/// the totals line, while the Wrath line says the gauge is locked (no advanced branch yet); taking the helm off through its equipment button puts it back in the inventory, max MP
/// falls at once and the totals line shows "Max MP +0". A refused equip shows its reason: the level-5 helm at level 1 has Equip
/// disabled with "level too low" and a "needs level 5" line, and pressing it anyway says why and wears nothing; a material says
/// only gear can be worn. Once branch A unlocks the gauge, the Wrath line shows the roll with the gloves' 1000 at both ends.
/// </summary>
public sealed class InventoryEquipUnequipScenario : Scenario
{
    private long _helm;
    private long _blade;
    private long _gloves;
    private long _level5;
    private long _stones;
    private int _baseMax;
    private string _helmOn = "";
    private bool _helmOnOk;
    private string _helmOff = "";
    private bool _helmOffOk;

    public override string Name => "inventory_equip_unequip";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GearBench.UseTestItems();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _helm = GearBench.Give(items, GearBench.MpHelm).Id;
            _blade = GearBench.Give(items, GearBench.DamageBlade).Id;
            _gloves = GearBench.Give(items, GearBench.WrathGloves).Id;
            _level5 = GearBench.Give(items, GearBench.Level5Helm).Id;
            _stones = GearBench.Give(items, LootBench.Stone).Id;
            _baseMax = GearBench.Mp(player).Max;
        }, "test gear and a stone in the inventory, level 1")
        .Tap(1, InputActions.Inventory)
        .Check(2, "the window is open, nothing worn: the totals line shows zeros and the Wrath line says the gauge is locked", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log($"{InventoryBench.State(w)} | '{w.WrathLabel.Text}'");
            return w.IsOpen && w.TotalsLabel.Text.StartsWith("Max MP +0 · skill damage +0%") && w.WrathLabel.Text == InventoryWindow.WrathLockedText;
        })
        .At(3, ctx =>
        {
            InventoryBench.SelectBag(ctx, _helm);
            SkillWindowBench.Press(InventoryBench.Window(ctx).EquipButton);
            var player = LaunchWatch.Player(ctx);
            _helmOn = $"max MP {GearBench.Mp(player).Max} (base {_baseMax}), head {GearBench.Items(player).Equipment.In("head")?.Id}";
            _helmOnOk = GearBench.Mp(player).Max == _baseMax + GearBench.MpHelmMax && GearBench.Items(player).Equipment.In("head")?.Id == _helm;
        }, "select the +50 MP helm and press Equip")
        .Check(3, "the helm is worn and max MP rose 50 at once", ctx =>
        {
            ctx.Log(_helmOn);
            return _helmOnOk;
        })
        .Check(4, "the totals line shows max MP +50, the message names the helm, and Unequip is offered", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(InventoryBench.State(w));
            return w.TotalsLabel.Text.StartsWith("Max MP +50 ·") && w.Message.Text == $"{GearBench.MpHelm} is worn (Head)."
                && w.SelectedId == _helm && !w.UnequipButton.Disabled && w.EquipButton.Disabled;
        })
        .At(5, ctx =>
        {
            InventoryBench.SelectBag(ctx, _blade);
            SkillWindowBench.Press(InventoryBench.Window(ctx).EquipButton);
            InventoryBench.SelectBag(ctx, _gloves);
            SkillWindowBench.Press(InventoryBench.Window(ctx).EquipButton);
        }, "equip the +50% damage blade, then the +1000 Wrath gloves")
        .Check(6, "the totals line shows skill damage +50% and the Wrath adds; the Wrath line still says the gauge is locked", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var add = GearBench.GlovesWrathAdd;
            ctx.Log($"{InventoryBench.State(w)} | '{w.WrathLabel.Text}'");
            return w.TotalsLabel.Text == $"Max MP +50 · skill damage +50% · MP cost -0% · cooldown -0% · Wrath roll +{add} low, +{add} high"
                && w.WrathLabel.Text == InventoryWindow.WrathLockedText;
        })
        .At(7, ctx =>
        {
            InventoryBench.SelectWorn(ctx, "head");
            SkillWindowBench.Press(InventoryBench.Window(ctx).UnequipButton);
            var player = LaunchWatch.Player(ctx);
            var items = GearBench.Items(player);
            _helmOff = $"max MP {GearBench.Mp(player).Max} (base {_baseMax}), head {items.Equipment.In("head")?.Id}, helm in slot {InventoryBench.SlotOf(items, _helm)}";
            _helmOffOk = GearBench.Mp(player).Max == _baseMax && items.Equipment.In("head") is null && InventoryBench.SlotOf(items, _helm) >= 0;
        }, "select the worn helm by its equipment button and press Unequip")
        .Check(7, "the helm is back in the inventory and max MP fell at once", ctx =>
        {
            ctx.Log(_helmOff);
            return _helmOffOk;
        })
        .Check(8, "the totals line shows max MP +0 again and keeps the blade's damage", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(InventoryBench.State(w));
            return w.TotalsLabel.Text.StartsWith("Max MP +0 · skill damage +50%") && w.Message.Text == $"{GearBench.MpHelm} is back in the inventory.";
        })
        .At(9, ctx => InventoryBench.SelectBag(ctx, _level5), "select the level-5 helm at level 1")
        .Check(9, "Equip is disabled with the reason, and the reason line names the level needed", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(InventoryBench.State(w));
            return w.EquipButton.Disabled && w.EquipButton.TooltipText == InventoryWindow.Refusal(ItemRefusal.LevelTooLow)
                && w.Reason.Visible && w.Reason.Text == "Can't equip: level too low (needs level 5, level 1).";
        })
        .At(10, ctx => SkillWindowBench.Press(InventoryBench.Window(ctx).EquipButton), "press Equip anyway")
        .Check(10, "the window says why and nothing is worn on the head", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(InventoryBench.State(w));
            return w.Message.Text == $"{GearBench.Level5Helm} can't be worn: level too low." && GearBench.Items(LaunchWatch.Player(ctx)).Equipment.In("head") is null;
        })
        .At(11, ctx => InventoryBench.SelectBag(ctx, _stones), "select the stone")
        .Check(11, "Equip is disabled: only gear can be worn", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(InventoryBench.State(w));
            return w.EquipButton.Disabled && w.EquipButton.TooltipText == "only gear can be worn" && !w.Reason.Visible;
        })
        .At(12, ctx => WrathBench.Branch(ctx, Combat.Skills.SkillSection.BranchA), "choose branch A, which unlocks the Wrath gauge")
        .Check(13, "the Wrath line shows the roll with the gloves' 1000 at both ends", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            var data = WrathBench.Wrath(ctx).Gauge.Tuning;
            var add = GearBench.GlovesWrathAdd;
            var low = data.PerfectGuardRollMin + player.Passives.WrathRollMinAdd + add;
            var high = data.PerfectGuardRollMax + player.Passives.WrathRollMaxAdd + add;
            ctx.Log($"'{w.WrathLabel.Text}', range {player.PerfectGuardRange}, expected {low} to {high}");
            return player.PerfectGuardRange == (low, high) && w.WrathLabel.Text.StartsWith($"Perfect-guard Wrath roll now: {low} to {high} ");
        })
        .At(14, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(14);
}

/// <summary>
/// Dropping from the window puts items on the ground, and R picks them up again: 5 of a 12-stone stack go to the floor at the
/// player's feet as a drop of 5 with its own view (7 stay), then the sword (same id) with its view; after the window closes, two R
/// presses take both back, the floor is empty and both views are gone. Split: 4 of the 7 stones go into a free slot with a new id;
/// the count box at the whole stack disables Split, and pressing it anyway splits nothing.
/// </summary>
public sealed class InventoryDropAndPickUpScenario : Scenario
{
    private long _sword;
    private long _stones;
    private long _stoneDrop = -1;
    private long _swordDrop = -1;
    private string _dropped = "";
    private bool _droppedOk;

    public override string Name => "inventory_drop_and_pick_up";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _sword = GearBench.Give(items, LootBench.Sword, Rarity.Rare).Id;
            if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) throw new ScenarioFailure("setup: no stone");
            var stack = items.Inventory.Ids.Issue(stone, stone.Rarity, 12);
            if (!items.Inventory.TryAdd(stack).Done) throw new ScenarioFailure("setup: the stones didn't fit");
            _stones = stack.Id;
            if (LootBench.Drops.Floor.Drops.Count != 0) throw new ScenarioFailure("setup: the floor isn't empty");
        }, "a Rare sword and 12 stones in the inventory; an empty floor")
        .Tap(1, InputActions.Inventory)
        .At(3, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            InventoryBench.SelectBag(ctx, _stones);
            w.SetCount(5);
            SkillWindowBench.Press(w.DropButton);
            _stoneDrop = LootBench.Drops.Floor.Drops.FirstOrDefault(d => d.Item.DefinitionId == LootBench.Stone)?.Id ?? -1;
            InventoryBench.SelectBag(ctx, _sword);
            SkillWindowBench.Press(w.DropButton);
            _swordDrop = LootBench.Drops.Floor.Drops.FirstOrDefault(d => d.Item.Id == _sword)?.Id ?? -1;
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            var player = LaunchWatch.Player(ctx).GlobalPosition;
            var floor = LootBench.Drops.Floor;
            _dropped = $"drops [{string.Join("; ", floor.Drops.Select(LootBench.Text))}], views stone {LootBench.Drops.ViewOf(_stoneDrop) is not null} sword {LootBench.Drops.ViewOf(_swordDrop) is not null}, "
                + $"stones left {items.Inventory.CountOf(LootBench.Stone)}, sword held {items.Inventory.Holds(_sword)}, message '{w.Message.Text}'";
            _droppedOk = floor.Drops.Count == 2 && LootBench.Find(_stoneDrop)?.Item.Count == 5 && LootBench.Find(_swordDrop) is not null
                && floor.Drops.All(d => LootBench.Flat(player, d.Place) < 0.05f && Mathf.Abs(d.Place.Y) < 0.05f)
                && LootBench.Drops.ViewOf(_stoneDrop) is { } stoneView && stoneView.IsInsideTree()
                && LootBench.Drops.ViewOf(_swordDrop) is { } swordView && swordView.IsInsideTree() && swordView.Rarity == Rarity.Rare
                && items.Inventory.CountOf(LootBench.Stone) == 7 && !items.Inventory.Holds(_sword)
                && w.Message.Text == "Worn Sword is on the floor.";
        }, "drop 5 of the stones, then the sword, through the window")
        .Check(3, "a drop of 5 stones and the sword lie at the player's feet on the floor, each with its view; 7 stones stay", ctx =>
        {
            ctx.Log(_dropped);
            return _droppedOk;
        })
        .At(4, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            InventoryBench.SelectBag(ctx, _stones);
            w.SetCount(4);
            SkillWindowBench.Press(w.SplitButton);
        }, "split 4 off the 7 stones")
        .Check(4, "4 stones went into a free slot with a new id; 3 keep the stack's id", ctx =>
        {
            var inventory = GearBench.Items(LaunchWatch.Player(ctx)).Inventory;
            var stacks = inventory.Slots.Where(i => i?.DefinitionId == LootBench.Stone).Select(i => (i!.Id, i.Count)).ToList();
            ctx.Log($"stacks [{string.Join(", ", stacks)}], message '{InventoryBench.Window(ctx).Message.Text}'");
            return stacks.Count == 2 && stacks.Contains((_stones, 3)) && stacks.Any(x => x.Id != _stones && x.Count == 4);
        })
        .At(5, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            if (w.SelectedId != _stones) InventoryBench.SelectBag(ctx, _stones);
            w.SetCount(3);
        }, "the count box at the whole 3-stack")
        .Check(5, "Split is disabled with the reason; pressed anyway it splits nothing", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var disabled = w.SplitButton.Disabled;
            var tooltip = w.SplitButton.TooltipText;
            SkillWindowBench.Press(w.SplitButton);
            var stacks = GearBench.Items(LaunchWatch.Player(ctx)).Inventory.Slots.Count(i => i?.DefinitionId == LootBench.Stone);
            ctx.Log($"disabled {disabled} ('{tooltip}'), stacks {stacks}, message '{w.Message.Text}'");
            return disabled && stacks == 2 && w.Message.Text == "Enhancement Stone can't be split: choose a count that leaves at least one in the stack.";
        })
        .Tap(6, InputActions.Inventory)
        .Check(7, "the window is closed", ctx => !InventoryBench.Window(ctx).IsOpen && SkillbarBench.Pi(ctx).ReadsKeys)
        .Tap(8, InputActions.PickUp)
        .Tap(12, InputActions.PickUp)
        .Check(14, "two R presses took both back: the sword (same id) and 5 stones; the floor is empty and both views are gone", ctx =>
        {
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            ctx.Log($"floor [{string.Join("; ", LootBench.Drops.Floor.Drops.Select(LootBench.Text))}], sword held {items.Inventory.Holds(_sword)}, stones {items.Inventory.CountOf(LootBench.Stone)}, "
                + $"views stone {LootBench.Drops.ViewOf(_stoneDrop) is not null} sword {LootBench.Drops.ViewOf(_swordDrop) is not null}");
            return LootBench.Drops.Floor.Drops.Count == 0 && items.Inventory.Holds(_sword) && items.Inventory.CountOf(LootBench.Stone) == 12
                && LootBench.Drops.ViewOf(_stoneDrop) is null && LootBench.Drops.ViewOf(_swordDrop) is null;
        })
        .End(14);
}

/// <summary>
/// The worn items' level is pushed only by the player's item sync, so the window syncs right before equipping and at the top of
/// every redraw. Test gear: a helm needing level 5 and boots needing level 6, the window open at level 4. A level-up to 5 and a
/// redraw in one step show the helm's Equip enabled; a level-up to 6 and pressing Equip on the boots in one step wear them, and
/// max MP rises by their 7 at once; taking them off through the window in one step lowers it at once.
/// </summary>
public sealed class EquipRightAfterLevelUpScenario : Scenario
{
    private const string Level6Boots = "gear.test_level6_boots";
    private long _helm;
    private long _boots;
    private const int BootsMp = 7;
    private string _shown = "";
    private bool _shownOk;
    private string _equipped = "";
    private bool _equippedOk;
    private string _removed = "";
    private bool _removedOk;

    public override string Name => "equip_right_after_level_up";
    public override string ScenePath => DungeonBench.TestRoom;

    private static int LevelUp(ScenarioContext ctx)
    {
        var level = SkillBench.Progress(ctx).Level;
        if (level.AddExp(level.ExpToNext) != 1) throw new ScenarioFailure($"the level-up didn't gain one level (now {level.Level})");
        return level.Level;
    }

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var test = GearBench.TestCatalog();
            var boots = new ItemData
            {
                Id = Level6Boots, Name = Level6Boots, Kind = ItemKind.Gear, Slot = "feet", RequiredLevel = 6, Stats = [new ItemStats { MaxMp = BootsMp }],
            };
            var catalog = new ItemCatalog([.. test.Items, boots], test.Tuning, test.Enhancement);
            if (catalog.Problems.Count > 0) throw new ScenarioFailure($"test gear: {string.Join(" | ", catalog.Problems)}");
            LootSession.UseCatalog(catalog);
            SkillBench.Progress(ctx).Level.SetLevel(4, 0);
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _helm = GearBench.Give(items, GearBench.Level5Helm).Id;
            _boots = GearBench.Give(items, Level6Boots).Id;
        }, "a level-5 helm and level-6 boots (test gear) in the inventory; the player at level 4")
        .Check(1, "the player and the equipment are at level 4", ctx =>
        {
            var level = SkillBench.Progress(ctx).Level.Level;
            var worn = GearBench.Items(LaunchWatch.Player(ctx)).Equipment.Level;
            ctx.Log($"level {level}, equipment level {worn}");
            return level == 4 && worn == 4;
        })
        .Tap(2, InputActions.Inventory)
        .At(3, ctx => InventoryBench.SelectBag(ctx, _helm), "select the level-5 helm")
        .Check(3, "at level 4 the helm's Equip is disabled: level too low", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log(InventoryBench.State(w));
            return w.IsOpen && w.EquipButton.Disabled && w.EquipButton.TooltipText == InventoryWindow.Refusal(ItemRefusal.LevelTooLow);
        })
        .At(4, ctx =>
        {
            var level = LevelUp(ctx);
            var w = InventoryBench.Window(ctx);
            w.Redraw();
            _shown = $"level {level}; {InventoryBench.State(w)}";
            _shownOk = level == 5 && !w.EquipButton.Disabled;
        }, "level up to 5, then redraw the window in the same step")
        .Check(4, "the redraw right after the level-up shows the helm's Equip enabled", ctx =>
        {
            ctx.Log(_shown);
            return _shownOk;
        })
        .At(5, ctx => InventoryBench.SelectBag(ctx, _boots), "select the level-6 boots at level 5")
        .At(6, ctx =>
        {
            var level = LevelUp(ctx);
            var w = InventoryBench.Window(ctx);
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            var before = mp.Max;
            SkillWindowBench.Press(w.EquipButton);
            var feet = GearBench.Items(LaunchWatch.Player(ctx)).Equipment.In("feet")?.Id;
            _equipped = $"level {level}; feet {feet}; max MP {before} -> {mp.Max}, item channel {mp.ItemMax}; message '{w.Message.Text}'";
            _equippedOk = level == 6 && feet == _boots && mp.Max == before + BootsMp && mp.ItemMax == BootsMp;
        }, "level up to 6, then press Equip on the boots in the same step")
        .Check(6, "the boots are worn and max MP rose by theirs in that step", ctx =>
        {
            ctx.Log(_equipped);
            return _equippedOk;
        })
        .At(7, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            InventoryBench.SelectWorn(ctx, "feet");
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            var before = mp.Max;
            SkillWindowBench.Press(w.UnequipButton);
            var feet = GearBench.Items(LaunchWatch.Player(ctx)).Equipment.In("feet")?.Id;
            _removed = $"feet {feet}; max MP {before} -> {mp.Max}, item channel {mp.ItemMax}; message '{w.Message.Text}'";
            _removedOk = feet is null && mp.Max == before - BootsMp && mp.ItemMax == 0;
        }, "take the boots off through the window")
        .Check(7, "the boots are off and max MP fell back in that step", ctx =>
        {
            ctx.Log(_removed);
            return _removedOk;
        })
        .At(8, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(8);
}

/// <summary>
/// The inventory window with shipped gear worn (for the screenshot): four items worn at different rarities, two more gear items,
/// stones and a rune in the bag, the worn shield selected. The totals line shows what the worn gear adds.
/// </summary>
public sealed class InventoryWindowGearScenario : Scenario
{
    private long _shield;

    public override string Name => "inventory_window_gear";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            GearBench.Equip(player, GearBench.Give(items, LootBench.Sword, Rarity.Epic).Id);
            _shield = GearBench.Give(items, "gear.worn_shield", Rarity.Rare).Id;
            GearBench.Equip(player, _shield);
            GearBench.Equip(player, GearBench.Give(items, "gear.worn_helm", Rarity.Uncommon).Id);
            GearBench.Equip(player, GearBench.Give(items, LootBench.Boots, Rarity.Mythic).Id);
            GearBench.Give(items, "gear.padded_coat", Rarity.Common);
            GearBench.Give(items, "gear.leather_gloves", Rarity.Rare);
            if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) throw new ScenarioFailure("setup: no stone");
            if (!items.Inventory.TryAdd(items.Inventory.Ids.Issue(stone, stone.Rarity, 24)).Done) throw new ScenarioFailure("setup: the stones didn't fit");
            GearBench.Give(items, "rune.whirl_storm", Rarity.Epic);
        }, "four shipped items worn, two more, 24 stones and a rune in the bag")
        .Tap(1, InputActions.Inventory)
        .At(2, ctx => InventoryBench.SelectWorn(ctx, "off_hand"), "select the worn shield")
        .Check(3, "the window's panel lies inside the screen", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var screen = w.GetViewport().GetVisibleRect();
            var panel = w.Panel.GetGlobalRect();
            ctx.Log($"screen {screen}, panel {panel}");
            return panel.Size.X > 0 && screen.Encloses(panel);
        })
        .Check(3, "the window shows the worn gear, the shield selected, and non-zero totals", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            ctx.Log($"{InventoryBench.State(w)} | details '{w.Details.Text}'");
            return w.IsOpen && w.SelectedId == _shield && w.WornButton("weapon")!.Text.StartsWith("Weapon: Worn Sword (Epic)")
                && !w.TotalsLabel.Text.StartsWith("Max MP +0 · skill damage +0% · MP cost -0% · cooldown -0% · Wrath roll +0 low, +0 high");
        })
        .Screenshot(3, "gear_equipped")
        .At(4, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(4);
}

/// <summary>
/// A count typed into the count box counts without Enter: with the 12-stone stack selected, "5" typed into the box's text (not
/// submitted) leave Drop enabled, and Drop pressed leaves 7 stones and puts a drop of 5 on the floor.
/// </summary>
public sealed class InventoryTypedCountDropScenario : Scenario
{
    private long _stones;
    private bool _dropEnabled;

    public override string Name => "inventory_typed_count_drop";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) throw new ScenarioFailure("setup: no stone");
            var stack = items.Inventory.Ids.Issue(stone, stone.Rarity, 12);
            if (!items.Inventory.TryAdd(stack).Done) throw new ScenarioFailure("setup: the stones didn't fit");
            _stones = stack.Id;
        }, "12 stones in the inventory")
        .Tap(1, InputActions.Inventory)
        .At(3, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            InventoryBench.SelectBag(ctx, _stones);
            w.CountBox.GetLineEdit().Text = "5";
            _dropEnabled = !w.DropButton.Disabled;
            SkillWindowBench.Press(w.DropButton);
        }, "select the stones, type 5 into the count box without Enter, press Drop")
        .Check(3, "Drop was enabled; 7 stones are left and a drop of 5 lies on the floor", ctx =>
        {
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            var drops = LootBench.Drops.Floor.Drops;
            ctx.Log($"drop enabled {_dropEnabled}, stones left {items.Inventory.CountOf(LootBench.Stone)}, floor [{string.Join("; ", drops.Select(LootBench.Text))}], message '{InventoryBench.Window(ctx).Message.Text}'");
            return _dropEnabled && items.Inventory.CountOf(LootBench.Stone) == 7 && drops.Count == 1 && drops[0].Item.Count == 5;
        })
        .At(4, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(4);
}

/// <summary>
/// A count typed into the count box enables Split without Enter: with the 12-stone stack selected (the count at the whole stack,
/// so Split disabled), "4" typed into the box's text a frame later (not submitted) enables Split on the next frame, and Split
/// leaves stacks of 8 and 4.
/// </summary>
public sealed class InventoryTypedCountSplitScenario : Scenario
{
    private long _stones;
    private bool _disabledAtWhole;
    private bool _splitEnabled;

    public override string Name => "inventory_typed_count_split";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) throw new ScenarioFailure("setup: no stone");
            var stack = items.Inventory.Ids.Issue(stone, stone.Rarity, 12);
            if (!items.Inventory.TryAdd(stack).Done) throw new ScenarioFailure("setup: the stones didn't fit");
            _stones = stack.Id;
        }, "12 stones in the inventory")
        .Tap(1, InputActions.Inventory)
        .At(3, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            InventoryBench.SelectBag(ctx, _stones);
            _disabledAtWhole = w.SplitButton.Disabled;
        }, "select the stones: Split disabled at the whole stack")
        // A frame later, as a player types: the box rewrites its text on its first draw after a value change.
        .At(4, ctx => InventoryBench.Window(ctx).CountBox.GetLineEdit().Text = "4", "type 4 into the count box without Enter")
        .At(5, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            _splitEnabled = !w.SplitButton.Disabled;
            SkillWindowBench.Press(w.SplitButton);
        }, "press Split")
        .Check(5, "Split was disabled at the whole stack and enabled by the typed 4; the stones are in stacks of 8 and 4", ctx =>
        {
            var inventory = GearBench.Items(LaunchWatch.Player(ctx)).Inventory;
            var stacks = inventory.Slots.Where(i => i?.DefinitionId == LootBench.Stone).Select(i => (i!.Id, i.Count)).ToList();
            ctx.Log($"disabled at whole {_disabledAtWhole}, enabled after typing {_splitEnabled}, stacks [{string.Join(", ", stacks)}], message '{InventoryBench.Window(ctx).Message.Text}'");
            return _disabledAtWhole && _splitEnabled && stacks.Count == 2 && stacks.Contains((_stones, 8)) && stacks.Any(x => x.Id != _stones && x.Count == 4);
        })
        .At(6, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(6);
}

/// <summary>
/// The throw cap reached from the window: with the player's most thrown drops already lying in the test room's area, Drop on one
/// more sword keeps it in the inventory, adds no drop, and the message line says why.
/// </summary>
public sealed class InventoryDropThrowLimitScenario : Scenario
{
    private long _last;
    private int _cap;

    public override string Name => "inventory_drop_throw_limit";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _cap = LootBench.Drops.Floor.Tuning.MaxThrownDropsPerPlayer;
            for (var i = 0; i < _cap; i++)
            {
                var sword = GearBench.Give(items, LootBench.Sword);
                if (LootBench.Drops.Throw(player, InventoryBench.SlotOf(items, sword.Id), 1, out _) is var refusal and not ItemRefusal.None)
                    throw new ScenarioFailure($"setup: throw {i + 1} of {_cap} refused ({refusal})");
            }
            _last = GearBench.Give(items, LootBench.Sword).Id;
        }, "the player's most thrown drops (the data's cap) lying at their feet; one more sword in the inventory")
        .Tap(1, InputActions.Inventory)
        .At(3, ctx =>
        {
            InventoryBench.SelectBag(ctx, _last);
            SkillWindowBench.Press(InventoryBench.Window(ctx).DropButton);
        }, "select the last sword and press Drop")
        .Check(3, "the sword stays in the inventory, no drop is added, and the message says why", ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var held = GearBench.Items(LaunchWatch.Player(ctx)).Inventory.Holds(_last);
            ctx.Log($"cap {_cap}, drops {LootBench.Drops.Floor.Drops.Count}, held {held}, message '{w.Message.Text}'");
            return _cap > 0 && held && LootBench.Drops.Floor.Drops.Count == _cap
                && w.Message.Text == $"Worn Sword can't be dropped: {InventoryWindow.Refusal(ItemRefusal.ThrowLimit)}.";
        })
        .At(4, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(4);
}

/// <summary>
/// Drop is refused while a run end panel is open, since Return changes the scene and the floor goes with it: after a cleared run,
/// with the results panel fully open, I opens the inventory window over it; Drop on the sword is disabled with the reason, and
/// pressed anyway it keeps the sword in the inventory, adds no drop, and says why.
/// </summary>
public sealed class InventoryDropRefusedOnResultsScenario : Scenario
{
    private const int Last = 300;

    private readonly ResultsBench _b = new();
    private int _intoRoomFrame = -1;
    private long _sword = -1;
    private string? _refused;

    public override string Name => "inventory_drop_refused_on_results";
    public override string ScenePath => Dungeon.DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            var player = ResultsBench.Player(ctx.Scene);
            player.GodMode = true;
            player.SyncItems();
            _sword = GearBench.Give(GearBench.Items(player), LootBench.Sword).Id;
        }, "god mode on; a sword in the inventory");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "over the open results panel, Drop is disabled with the reason; pressed anyway it drops nothing and says why", ctx =>
            {
                ctx.Log($"refused: {_refused}");
                return _refused == "results open True, window open True, drop disabled True ('the floor clears when you leave'), "
                    + "sword held True, drops 0, message 'Worn Sword can't be dropped: the floor clears when you leave.'";
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (ctx.Frame == _b.StartFrame + 2)
        {
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
            _intoRoomFrame = ctx.Frame;
        }
        if (_intoRoomFrame > 0 && _b.EndFrame < 0) ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        if (_b.EndFrame < 0) return;
        var results = ResultsBench.Results(run);
        var shown = _b.ShownFrame(ctx, results);
        if (shown < 0) return;
        var w = InventoryBench.Window(ctx);
        switch (ctx.Frame - shown)
        {
            case 3: ctx.SendNextFrame(InputActions.Inventory, true); break;
            case 4: ctx.SendNextFrame(InputActions.Inventory, false); break;
            case 6:
                InventoryBench.SelectBag(ctx, _sword);
                var disabled = w.DropButton.Disabled;
                var tooltip = w.DropButton.TooltipText;
                SkillWindowBench.Press(w.DropButton);
                var held = GearBench.Items(ResultsBench.Player(ctx.Scene)).Inventory.Holds(_sword);
                _refused = $"results open {results.IsOpen}, window open {w.IsOpen}, drop disabled {disabled} ('{tooltip}'), "
                    + $"sword held {held}, drops {LootBench.Drops.Floor.Drops.Count}, message '{w.Message.Text}'";
                break;
            case 8: w.Close(); break;
        }
    }
}

/// <summary>
/// Drop is refused from the moment the run fails, not only once its panel shows after the beat: a failed run offers only Return,
/// and the floor goes with the scene. With every revive used and the player out, recorded into the run's tracker, a few frames
/// after the failure and before the run failed panel shows, Drop on the sword is disabled with the reason and, pressed anyway,
/// keeps the sword, adds no drop and says why. The panel shows later.
/// </summary>
public sealed class InventoryDropRefusedAfterRunFailedScenario : Scenario
{
    private const int Last = 300;

    private readonly ResultsBench _b = new();
    private int _scriptFrame = -1;
    private int _dropFrame = -1;
    private long _sword = -1;
    private string? _refused;

    public override string Name => "inventory_drop_refused_after_run_failed";
    public override string ScenePath => Dungeon.DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            var player = ResultsBench.Player(ctx.Scene);
            player.GodMode = true;
            player.SyncItems();
            _sword = GearBench.Give(GearBench.Items(player), LootBench.Sword).Id;
        }, "god mode on; a sword in the inventory");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "after the failure and before its panel, Drop is disabled with the reason; pressed anyway it drops nothing and says why", ctx =>
            {
                ctx.Log($"scripted on frame {_scriptFrame}, failed on frame {_b.FailFrame}, drop pressed on frame {_dropFrame}: {_refused}");
                return _scriptFrame > 0 && _b.FailFrame > 0 && _dropFrame > _b.FailFrame
                    && _refused == "outcome Failed, failed panel open False, window open True, drop disabled True ('the floor clears when you leave'), "
                    + "sword held True, drops 0, message 'Worn Sword can't be dropped: the floor clears when you leave.'";
            })
            .Check(Last, "the run failed panel showed after the refused drop", ctx =>
            {
                var shown = _b.ShownFrame(ctx, ResultsBench.Failed(DungeonBench.Run(ctx)));
                ctx.Log($"failed panel shown on frame {shown}");
                return _dropFrame > 0 && shown > _dropFrame;
            })
            .At(Last, _ => Ashgate.Run.RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        _b.ShownFrame(ctx, ResultsBench.Failed(run));
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (_scriptFrame < 0 && ctx.Frame == _b.StartFrame + 2)
        {
            var tracker = run.Run!;
            var id = ResultsBench.Player(run).GetInstanceId();
            var tick = ResultsBench.Tick;
            for (var i = 0; i < tracker.RevivesPerRun; i++)
                if (!tracker.RecordDied(id, tick) || !tracker.RecordRevive(id, tick)) ScenarioContext.Fail("the run refused a scripted death or revive");
            if (!tracker.RecordDied(id, tick) || tracker.Outcome != RunOutcome.Failed) ScenarioContext.Fail("the scripted out didn't fail the run");
            _scriptFrame = ctx.Frame;
        }
        if (_b.FailFrame < 0) return;
        var w = InventoryBench.Window(ctx);
        switch (ctx.Frame - _b.FailFrame)
        {
            case 3: ctx.SendNextFrame(InputActions.Inventory, true); break;
            case 4: ctx.SendNextFrame(InputActions.Inventory, false); break;
            case 7:
                InventoryBench.SelectBag(ctx, _sword);
                var disabled = w.DropButton.Disabled;
                var tooltip = w.DropButton.TooltipText;
                SkillWindowBench.Press(w.DropButton);
                var held = GearBench.Items(ResultsBench.Player(ctx.Scene)).Inventory.Holds(_sword);
                _refused = $"outcome {run.Run?.Outcome}, failed panel open {ResultsBench.Failed(run).IsOpen}, window open {w.IsOpen}, "
                    + $"drop disabled {disabled} ('{tooltip}'), sword held {held}, drops {LootBench.Drops.Floor.Drops.Count}, message '{w.Message.Text}'";
                _dropFrame = ctx.Frame;
                break;
            case 9: w.Close(); break;
        }
    }
}
