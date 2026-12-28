#if DEBUG
using System;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Items;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Requests;
using Ashgate.Testing;
using Ashgate.UI;

namespace Ashgate.Scenarios;

/// <summary>The shipped items the town window scenarios seed, and the town's and the store's state as the debug routines give it.</summary>
internal static class TownWindowBench
{
    public const string Boots = "gear.leather_boots";
    public const string Gloves = "gear.leather_gloves";
    public const string Stone = "material.enhancement_stone";
    public const string Rune = "rune.launcher_lift";
    public const string Launcher = "warrior.launcher";

    public static ItemData Data(string id) =>
        ItemLibrary.Current.Catalog.TryGet(id, out var data) ? data : throw new ScenarioSetupError($"the shipped data has no {id}");

    public static string NameOf(string id) => Data(id).Name;

    /// <summary>Part <paramref name="index"/> of a server_state or stored_state reply: 0 bag, 1 worn, 2 runes, 3 chests, 4 skills, 5 bar.</summary>
    public static string Part(string reply, int index)
    {
        if (!reply.StartsWith("ok ", StringComparison.Ordinal)) return "";
        var parts = reply[3..].Split(" | ");
        return parts.Length == 6 ? parts[index] : throw new ScenarioFailure($"unexpected state reply '{reply}'");
    }

    /// <summary>The bag's stones in a state reply, all stacks together.</summary>
    public static int Stones(string reply) => Part(reply, 0).Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(e => e.Split(':')).Where(p => p.Length == 4 && p[1] == Stone).Sum(p => int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture));

    public static long IdOf(string definition) =>
        PlayerController.Local?.Items?.Inventory.Slots.FirstOrDefault(i => i?.DefinitionId == definition)?.Id
        ?? throw new ScenarioFailure($"the bag holds no {definition}");

    public static PlayerItems Items => PlayerController.Local?.Items ?? throw new ScenarioFailure("the local player holds no items");

    // InventoryBench's selects find the player under the scenario's scene, which the town replaced.
    public static void SelectBag(ScenarioContext ctx, long id)
    {
        var w = InventoryBench.Window(ctx);
        if (w.SelectedId == id) return;
        var slot = InventoryBench.SlotOf(Items, id);
        SkillWindowBench.Press(w.BagButton(slot) ?? throw new ScenarioFailure($"item {id} has no bag button (slot {slot})"));
        if (w.SelectedId != id) throw new ScenarioFailure($"pressing slot {slot + 1} didn't select item {id}");
    }

    public static void SelectWorn(ScenarioContext ctx, string slot)
    {
        var w = InventoryBench.Window(ctx);
        var worn = Items.Equipment.In(slot) ?? throw new ScenarioFailure($"nothing worn in {slot}");
        if (w.SelectedId == worn.Id) return;
        SkillWindowBench.Press(w.WornButton(slot) ?? throw new ScenarioFailure($"no worn button for {slot}"));
        if (w.SelectedId != worn.Id) throw new ScenarioFailure($"pressing the {slot} button didn't select item {worn.Id}");
    }
}

/// <summary>
/// In town each window button sends a request and the window shows the server's answer: a level 5 Warrior with Leather Boots,
/// Leather Gloves, 5 Enhancement Stones, a Launcher rune and one waiting chest of 3 stones equips and unequips the boots,
/// splits 2 stones off, enhances the gloves, opens the chest, places and removes the rune, ranks Rising Strike up and puts it
/// in skillbar slot 3. Nothing changes on the client before the server's answer; each change reaches the town's state, and
/// the store holds the last one after the save interval. No backend item read is made from the client while joined.
/// </summary>
public sealed class TownWindowRequestsScenario : EnterWorldScenario
{
    private int _itemReads;
    private string _serverFinal = "";

    public override string Name => "town_window_requests";

    private static InventoryWindow Inv(ScenarioContext ctx) => InventoryBench.Window(ctx);

    private static SkillWindow Skills(ScenarioContext ctx) => SkillWindowBench.Window(ctx);

    private static string Feet => TownWindowBench.Data(TownWindowBench.Boots).Slot;

    private ScenarioScript ServerState(ScenarioScript s, int frame, Func<string, bool> accept, string description) =>
        WaitRoutine(s, frame, () => $"server_state {Hero}", accept, $"the town's state: {description}");

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "uma", "Ulla", 5, 2, skills: $"{TownWindowBench.Launcher}:1",
            extra: $"{TownWindowBench.Stone}:5,{TownWindowBench.Rune}:1", chests: $"{TownWindowBench.Stone}:3");
        s.At(4, _ => _itemReads = Fake.Calls(FakeAccountService.Items), "count the backend item reads before Enter world");
        EnterTown(s, 4);
        s.At(5, ctx => Inv(ctx).Open(), "open the inventory window")
            .WaitUntil(5, "the window shows the server's 4 bag stacks and its 1 waiting chest", ctx =>
                Inv(ctx).Shown is { } shown && shown.Slots.Count(r => r.Item is not null) == 4 && Inv(ctx).ChestsLabel.Text == "Pending chests: 1", NetSeconds)
            .Screenshot(6, "chest_line");

        // Equip: nothing changes before the town's answer.
        s.At(6, ctx =>
            {
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Boots));
                SkillWindowBench.Press(Inv(ctx).EquipButton);
            }, "select the boots and press Equip")
            .Check(6, "the request is out and the client still shows the boots in the bag", _ =>
                OwnRequests.Pending == 1 && TownWindowBench.Items.Equipment.In(Feet) is null)
            .WaitUntil(6, "the window shows the town's answer: the boots are worn", ctx =>
                Inv(ctx).Message.Text == $"{TownWindowBench.NameOf(TownWindowBench.Boots)} is worn ({InventoryWindow.SlotName(Feet)})."
                && TownWindowBench.Items.Equipment.In(Feet)?.DefinitionId == TownWindowBench.Boots, NetSeconds);
        ServerState(s, 7, r => TownWindowBench.Part(r, 1) == $"{Feet}:{TownWindowBench.Boots}:+0", "the boots are worn");
        WaitRoutine(s, 7, () => $"stored_state {Hero}", r => TownWindowBench.Part(r, 1) == $"{Feet}:{TownWindowBench.Boots}:+0",
            "the store holds the worn boots: the first change saves at once");

        // Unequip.
        s.At(8, ctx =>
            {
                TownWindowBench.SelectWorn(ctx, Feet);
                SkillWindowBench.Press(Inv(ctx).UnequipButton);
            }, "select the worn boots and press Unequip")
            .WaitUntil(8, "the boots are back in the bag", ctx =>
                Inv(ctx).Message.Text == $"{TownWindowBench.NameOf(TownWindowBench.Boots)} is back in the inventory."
                && TownWindowBench.Items.Equipment.In(Feet) is null, NetSeconds);
        ServerState(s, 9, r => TownWindowBench.Part(r, 1) == "" && TownWindowBench.Part(r, 0).Contains(TownWindowBench.Boots, StringComparison.Ordinal), "the boots are in the bag");

        // Split 2 stones off.
        s.At(10, ctx =>
            {
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Stone));
                Inv(ctx).SetCount(2);
                SkillWindowBench.Press(Inv(ctx).SplitButton);
            }, "select the stones, set the count to 2 and press Split")
            .WaitUntil(10, "the window says 2 stones were split off", ctx =>
                Inv(ctx).Message.Text.StartsWith($"2 {TownWindowBench.NameOf(TownWindowBench.Stone)} split into slot ", StringComparison.Ordinal)
                && TownWindowBench.Items.Inventory.Slots.Count(i => i?.DefinitionId == TownWindowBench.Stone) == 2, NetSeconds);
        ServerState(s, 11, r => TownWindowBench.Part(r, 0).Contains($":{TownWindowBench.Stone}:3:", StringComparison.Ordinal)
            && TownWindowBench.Part(r, 0).Contains($":{TownWindowBench.Stone}:2:", StringComparison.Ordinal), "the stones lie in stacks of 3 and 2");

        // Enhance the gloves (+0 to +1 always succeeds and costs one stone).
        s.At(12, ctx =>
            {
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Gloves));
                SkillWindowBench.Press(Inv(ctx).EnhanceButton);
            }, "select the gloves and press Enhance")
            .WaitUntil(12, "the window shows the town's roll: success, now +1", ctx =>
                Inv(ctx).Message.Text.Contains("success, now +1", StringComparison.Ordinal)
                && TownWindowBench.Items.Inventory.Slots.First(i => i?.DefinitionId == TownWindowBench.Gloves)!.Level == 1, NetSeconds);
        ServerState(s, 13, r => TownWindowBench.Part(r, 0).Contains($":{TownWindowBench.Gloves}:1:+1", StringComparison.Ordinal) && TownWindowBench.Stones(r) == 4,
            "the gloves are +1 and 4 stones are left");

        // Open the waiting chest: its contents never reached the client before.
        s.At(14, ctx => SkillWindowBench.Press(Inv(ctx).OpenChestButton), "press Open chest")
            .WaitUntil(14, "the window names the chest's 3 stones and shows no chest waiting", ctx =>
                Inv(ctx).Message.Text.StartsWith("Chest opened: ", StringComparison.Ordinal) && Inv(ctx).Message.Text.Contains(" x3", StringComparison.Ordinal)
                && Inv(ctx).ChestsLabel.Text == "Pending chests: none" && OwnRequests.ChestCount == 0, NetSeconds);
        ServerState(s, 15, r => TownWindowBench.Part(r, 3) == "0" && TownWindowBench.Stones(r) == 7, "no chest waits and 7 stones are held");
        s.At(16, ctx => Inv(ctx).Close(), "close the inventory window");

        // The rune board tab: place the rune, then take it off.
        s.At(17, ctx =>
            {
                Skills(ctx).Open();
                Skills(ctx).ShowRunes();
            }, "open the skill window on the rune board tab")
            .At(18, ctx =>
            {
                var slot = InventoryBench.SlotOf(TownWindowBench.Items, TownWindowBench.IdOf(TownWindowBench.Rune));
                SkillWindowBench.Press(Skills(ctx).RuneTab.PlaceButton(slot) ?? throw new ScenarioFailure($"no Place button for bag slot {slot}"));
            }, "press Place on the rune")
            .WaitUntil(18, "the rune is on the board in slot 1", ctx =>
                Skills(ctx).Message.Text == $"{TownWindowBench.NameOf(TownWindowBench.Rune)} is on the board in slot 1."
                && TownWindowBench.Items.RuneBoard.Slots[0]?.DefinitionId == TownWindowBench.Rune, NetSeconds);
        ServerState(s, 19, r => TownWindowBench.Part(r, 2) == $"0:{TownWindowBench.Rune}", "the rune is on the board");
        s.At(20, ctx => SkillWindowBench.Press(Skills(ctx).RuneTab.RemoveButton(0) ?? throw new ScenarioFailure("no Remove button for board slot 1")),
                "press Remove on board slot 1")
            .WaitUntil(20, "the rune is back in the bag", ctx =>
                Skills(ctx).Message.Text == $"{TownWindowBench.NameOf(TownWindowBench.Rune)} is back in the inventory."
                && TownWindowBench.Items.RuneBoard.Slots[0] is null, NetSeconds);
        ServerState(s, 21, r => TownWindowBench.Part(r, 2) == "" && TownWindowBench.Part(r, 0).Contains(TownWindowBench.Rune, StringComparison.Ordinal), "the rune is in the bag");

        // The skill tree tab: rank Rising Strike up, then put it in slot 3.
        s.At(22, ctx => Skills(ctx).ShowSkills(), "show the skill tree tab")
            .At(23, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, TownWindowBench.Launcher).RankUpButton), "press Rank up on Rising Strike")
            .WaitUntil(23, "Rising Strike is rank 2", ctx =>
                Skills(ctx).Message.Text.EndsWith(" ranked up.", StringComparison.Ordinal)
                && PlayerController.Local!.SkillProgress!.Tree.Find(TownWindowBench.Launcher)?.Rank == 2, NetSeconds);
        ServerState(s, 24, r => TownWindowBench.Part(r, 4).Contains($"{TownWindowBench.Launcher}:2", StringComparison.Ordinal), "Rising Strike is rank 2");
        s.At(25, ctx =>
            {
                SkillWindowBench.Press(SkillWindowBench.Row(ctx, TownWindowBench.Launcher).SelectButton);
                Skills(ctx).AssignSelected(3);
            }, "select Rising Strike and press 3")
            .WaitUntil(25, "Rising Strike is in slot 3", ctx => PlayerController.Local!.SkillProgress!.Bar.SkillAt(3) == TownWindowBench.Launcher
                && Skills(ctx).Message.Text.EndsWith(" is in slot 3.", StringComparison.Ordinal), NetSeconds);
        ServerState(s, 26, r => TownWindowBench.Part(r, 5) == $"3:{TownWindowBench.Launcher}" && (_serverFinal = r).Length > 0, "Rising Strike is in skillbar slot 3");
        s.At(27, ctx => Skills(ctx).Close(), "close the skill window");
        WaitRoutine(s, 27, () => $"stored_state {Hero}", r => r == _serverFinal, "the store holds the town's last state once the save interval passed");
        s.Check(28, "no request is out, and no item read reached the backend since Enter world", ctx =>
                OwnRequests.Pending == 0 && Fake.Calls(FakeAccountService.Items) == _itemReads && InTown(ctx))
            .End(28);
    }
}

/// <summary>
/// A request the town refuses leaves the window on the server's unchanged state with the reason: splitting a whole stack of
/// 5 stones is refused for its count, and Drop in town (its button disabled, the call made anyway) is refused because nothing
/// drops in town. Nothing waits for a save.
/// </summary>
public sealed class TownWindowRequestRefusedScenario : EnterWorldScenario
{
    private string _before = "";

    public override string Name => "town_window_request_refused";

    public override void Build(ScenarioScript s)
    {
        var stoneName = "";
        SetUpAndLogIn(s, "vic", "Vida", 5, 1, extra: $"{TownWindowBench.Stone}:5");
        EnterTown(s, 4);
        WaitRoutine(s, 5, () => $"server_state {Hero}", r => TownWindowBench.Stones(r) == 5 && (_before = r).Length > 0, "the town holds the 5 stones");
        s.At(6, ctx =>
            {
                stoneName = TownWindowBench.NameOf(TownWindowBench.Stone);
                InventoryBench.Window(ctx).Open();
            }, "open the inventory window")
            .At(7, ctx =>
            {
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Stone));
                InventoryBench.Window(ctx).SetCount(5);
                InventoryBench.Window(ctx).SplitSelected();
            }, "select the stones and split all 5 off")
            .WaitUntil(7, "the window shows the town's refusal and the stack of 5", ctx =>
                InventoryBench.Window(ctx).Message.Text == $"{stoneName} can't be split: choose a count that leaves at least one in the stack."
                && TownWindowBench.Items.Inventory.CountOf(TownWindowBench.Stone) == 5
                && TownWindowBench.Items.Inventory.Slots.Count(i => i?.DefinitionId == TownWindowBench.Stone) == 1, NetSeconds)
            .Check(8, "Drop is disabled in town with the reason", ctx =>
                InventoryBench.Window(ctx).DropButton is { Disabled: true } b && b.TooltipText == "Nothing can be dropped in town")
            .Screenshot(8, "drop_in_town")
            .At(8, ctx => InventoryBench.Window(ctx).DropSelected(), "drop the stones anyway")
            .WaitUntil(8, "the window shows the town's refusal: nothing drops in town", ctx =>
                InventoryBench.Window(ctx).Message.Text == $"{stoneName} can't be dropped: {RequestText.DropInTownText}."
                && TownWindowBench.Items.Inventory.CountOf(TownWindowBench.Stone) == 5, NetSeconds);
        s.Screenshot(9, "drop_refused");
        WaitRoutine(s, 9, () => $"server_state {Hero}", r => r == _before, "the town's state is unchanged");
        WaitRoutine(s, 9, () => "change_saves_waiting", r => r == "ok 0", "no change waits for a save");
        s.At(10, ctx => InventoryBench.Window(ctx).Close(), "close the window")
            .End(10);
    }
}

/// <summary>
/// The town refuses every chest with "inventory full" when none fits, so the window tells the cases apart from the bag: with
/// 39 single stones in a 40-slot bag and one waiting chest of a helm and a shield, Open chest puts the notice that no waiting
/// chest has enough free slots in the chat, and the button stays disabled with that reason until the bag changes.
/// </summary>
public sealed class TownWindowChestNoRoomScenario : EnterWorldScenario
{
    private const int Stacks = 39;

    public override string Name => "town_window_chest_no_room";

    public override void Build(ScenarioScript s)
    {
        var reason = InventoryWindow.NoRoomForChestText;
        SetUpAndLogIn(s, "nora", "Nell", 5, 0, extra: string.Join(",", Enumerable.Repeat($"{TownWindowBench.Stone}:1", Stacks)),
            chests: "gear.worn_helm:1+gear.worn_shield:1");
        EnterTown(s, 4);
        s.At(5, ctx => InventoryBench.Window(ctx).Open(), "open the inventory window")
            .WaitUntil(5, "the window shows the 39 stones with one slot free and the 1 waiting chest", ctx =>
                InventoryBench.Window(ctx).Shown is { } shown && TownWindowBench.Items.Inventory.FreeSlots == 1
                && shown.Slots.Count(r => r.Item is not null) == Stacks && InventoryBench.Window(ctx).ChestsLabel.Text == "Pending chests: 1", NetSeconds, setup: true)
            .At(6, ctx => SkillWindowBench.Press(InventoryBench.Window(ctx).OpenChestButton), "press Open chest")
            .WaitUntil(6, "the answer came", _ => OwnRequests.Pending == 0, NetSeconds)
            .Check(7, "the chat's notice names the missing free slots, not a full bag, and the window's message doesn't repeat it", ctx =>
                ChatBench.Shows(ctx, Online.Chat.ChatChannel.System, "", InventoryWindow.NoRoomNoticeText)
                && !ChatBench.Shows(ctx, Online.Chat.ChatChannel.System, "", InventoryWindow.FullBagNoticeText)
                && InventoryBench.Window(ctx).Message.Text == "")
            .Check(7, "the chest line and the disabled button give the same reason", ctx =>
                InventoryBench.Window(ctx).ChestsLabel.Text == $"Pending chests: 1 · none can be opened: {reason}"
                && InventoryBench.Window(ctx).OpenChestButton is { Disabled: true } b && b.TooltipText == reason)
            .Screenshot(7, "chest_no_room")
            .At(8, ctx => InventoryBench.Window(ctx).Close(), "close the window")
            .End(8);
    }
}

/// <summary>
/// A chest refused for a freeze doesn't keep Open chest off: with the bag's stones frozen for a trade, Open chest on a chest of
/// stones says a stack it would add to is offered in a trade; the thaw sends no state, yet the button is on again and the next press opens the chest.
/// </summary>
public sealed class TownChestRefusalNotStickyScenario : EnterWorldScenario
{
    public override string Name => "town_chest_refusal_not_sticky";

    public override void Build(ScenarioScript s)
    {
        var states = 0;
        SetUpAndLogIn(s, "tess", "Tova", 5, 0, extra: $"{TownWindowBench.Stone}:5", chests: $"{TownWindowBench.Stone}:3");
        EnterTown(s, 4);
        WaitRoutine(s, 5, () => $"freeze_item {Hero} {TownWindowBench.Stone}", r => r == "ok 1", "the town freezes the bag's stone stack");
        s.At(6, ctx => InventoryBench.Window(ctx).Open(), "open the inventory window")
            .WaitUntil(6, "the window shows the 1 waiting chest", ctx => InventoryBench.Window(ctx).ChestsLabel.Text == "Pending chests: 1", NetSeconds, setup: true)
            .At(7, ctx => SkillWindowBench.Press(InventoryBench.Window(ctx).OpenChestButton), "press Open chest")
            .WaitUntil(7, "the window says a stack the chest would add to is offered", ctx => OwnRequests.Pending == 0
                && InventoryBench.Window(ctx).Message.Text == $"The chest stays shut: {RequestText.ChestStackOfferedText}.", NetSeconds)
            .At(8, _ => states = OwnRequests.StatesApplied, "note the states applied so far");
        WaitRoutine(s, 9, () => $"thaw_item {Hero} {TownWindowBench.Stone}", r => r == "ok 1", "the town thaws the stones");
        s.Check(11, "the thaw sent no state, and Open chest is on again", ctx =>
                OwnRequests.StatesApplied == states && InventoryBench.Window(ctx).OpenChestButton.Disabled == false
                && InventoryBench.Window(ctx).ChestsLabel.Text == "Pending chests: 1")
            .At(12, ctx => SkillWindowBench.Press(InventoryBench.Window(ctx).OpenChestButton), "press Open chest again")
            .WaitUntil(12, "the chest opens", ctx => InventoryBench.Window(ctx).Message.Text.StartsWith("Chest opened: ", StringComparison.Ordinal)
                && OwnRequests.ChestCount == 0, NetSeconds)
            .At(13, ctx => InventoryBench.Window(ctx).Close(), "close the window")
            .End(13);
    }
}

/// <summary>
/// A second press while a request is out is ignored: Enhance on the +0 gloves pressed on two frames in a row, before the town
/// answers, sends one request and shows the waiting line; once answered the gloves are +1 and one of the 5 stones is spent.
/// </summary>
public sealed class TownWindowDoubleClickScenario : EnterWorldScenario
{
    public override string Name => "town_window_double_click";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "dora", "Dita", 5, 2, extra: $"{TownWindowBench.Stone}:5");
        EnterTown(s, 4);
        s.At(5, ctx => InventoryBench.Window(ctx).Open(), "open the inventory window")
            .WaitUntil(5, "the window shows the gloves and the 5 stones", ctx => InventoryBench.Window(ctx).Shown is not null
                && TownWindowBench.Items.Inventory.CountOf(TownWindowBench.Stone) == 5, NetSeconds, setup: true)
            .At(6, ctx =>
            {
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Gloves));
                SkillWindowBench.Press(InventoryBench.Window(ctx).EnhanceButton);
            }, "select the gloves and press Enhance")
            .At(7, ctx =>
            {
                if (OwnRequests.Pending == 0) throw new ScenarioSetupError("the town answered within one frame; the second press can't land while the first is out");
                SkillWindowBench.Press(InventoryBench.Window(ctx).EnhanceButton);
            }, "press Enhance again before the answer")
            .Check(7, "one request is out and the window shows the waiting line", ctx =>
                OwnRequests.Pending == 1 && InventoryBench.Window(ctx).Message.Text == RequestText.WaitingText)
            .Screenshot(7, "waiting")
            .WaitUntil(7, "the town's answer is shown: success, now +1", ctx => OwnRequests.Pending == 0
                && InventoryBench.Window(ctx).Message.Text.Contains("success, now +1", StringComparison.Ordinal), NetSeconds);
        s.Check(8, "the client shows one level up and one stone spent", _ =>
                TownWindowBench.Items.Inventory.Slots.First(i => i?.DefinitionId == TownWindowBench.Gloves)!.Level == 1
                && TownWindowBench.Items.Inventory.CountOf(TownWindowBench.Stone) == 4);
        WaitRoutine(s, 9, () => $"server_state {Hero}", r =>
            TownWindowBench.Part(r, 0).Contains($":{TownWindowBench.Gloves}:1:+1", StringComparison.Ordinal) && TownWindowBench.Stones(r) == 4,
            "the town holds the gloves at +1 and 4 stones");
        s.At(10, ctx => InventoryBench.Window(ctx).Close(), "close the window")
            .End(10);
    }
}
#endif
