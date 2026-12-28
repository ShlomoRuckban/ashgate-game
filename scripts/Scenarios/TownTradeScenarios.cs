#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Dungeon;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Town;
using Ashgate.Online.Trading;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Trades in town between the game (Ana) and a bot: a second connection joined as Bo, placed by the server's <c>place</c>
/// routine and sending no pose reports, so it stays where it was put. The bot answers and acts through its own connection.
/// </summary>
public abstract class TownTradeScenario : EnterWorldScenario
{
    protected const string BotName = "Bo";
    protected Guid BotHero;
    protected long BotId;
    protected ClientConnection? Bot;
    protected TradeViewMessage? BotView;
    protected TradeEndedMessage? BotEnded;
    protected readonly List<TradeRefusedMessage> BotRefusals = [];
    protected string? BotAskedBy;
    private Vector3 _at;

    protected static TradeWindow Trade(ScenarioContext ctx) => TradeWindow.In(ctx.Tree) ?? throw new ScenarioSetupError("no trade window autoload");

    /// <summary>Seeds Bo on frame 3 (<paramref name="items"/> gear, <paramref name="extra"/> stacks), as Seed takes them.</summary>
    protected void SeedBot(ScenarioScript s, string token, int items, string extra = "-") =>
        Seed(s, 3, "bo", token, BotName, 5, items, id => BotHero = id, extra: extra);

    /// <summary>From frame 5 to 8: connects and joins the bot, and places it <paramref name="metres"/> from the game's player.</summary>
    protected void AddBot(ScenarioScript s, string token, float metres)
    {
        s.At(5, ctx =>
            {
                // Under the root: the scene the scenario started in is gone.
                Bot = new ClientConnection { Name = "TradeBot" };
                ctx.Tree.Root.AddChild(Bot);
                Bot.TreeExiting += () => Bot = null;
                Bot.MessageReceived += m =>
                {
                    switch (m)
                    {
                        case TradeViewMessage view: BotView = view; break;
                        case TradeEndedMessage ended: BotEnded = ended; break;
                        case TradeRefusedMessage refused: BotRefusals.Add(refused); break;
                        case TradeAskedMessage asked: BotAskedBy = asked.FromName; break;
                    }
                };
                Bot.ConnectTo("127.0.0.1", Server!.Port);
            }, "connect the bot")
            .WaitUntil(5, "the bot is welcomed", _ => Bot!.Status == ConnectionStatus.Connected, NetSeconds);
        Join(s, 6, () => Bot!, token, () => BotHero);
        s.Check(7, "the bot joined", _ => Bot!.JoinResult is { Joined: true } && Bot.OwnItems is not null)
            .At(7, _ => BotId = Bot!.JoinResult!.PlayerId, "note the bot's player id");
        WaitRoutine(s, 7, () => $"pose {WorldEntry.PlayerId}", r =>
        {
            if (r.Split(' ') is not ["ok", var x, var y, var z, ..]) return false;
            _at = new Vector3(F(x), F(y), F(z));
            return PlayerController.Local is { } p && _at.DistanceTo(p.GlobalPosition) < 0.05f;
        }, "the server holds the game's player where it stands");
        Place(s, 8, metres, $"{metres} m");
    }

    protected void Place(ScenarioScript s, int frame, float metres, string what) =>
        WaitRoutine(s, frame, () => string.Create(CultureInfo.InvariantCulture, $"place {BotId} {_at.X + metres} {_at.Y} {_at.Z}"),
            r => r == "ok placed", $"the server puts the bot {what} from the game's player");

    /// <summary>
    /// From <paramref name="frame"/> to frame + 2: the bot asks with <c>/trade Ana</c>, the game's prompt shows, the game presses
    /// Accept and the window opens on both sides with nothing offered.
    /// </summary>
    protected void Open(ScenarioScript s, int frame, string? screenshot = null)
    {
        s.Check(frame, "the bot sends /trade Ana", _ => Bot!.SendChat(ChatChannel.Nearby, $"/{TownTrades.CommandName} Ana"))
            .WaitUntil(frame, "the game shows Bo's prompt with Accept, and its chat line", ctx =>
                Trade(ctx).PromptButton(BotName, true) is not null && Trade(ctx).PromptPanel.IsVisibleInTree()
                && ChatBench.Shows(ctx, ChatChannel.System, "", TradeText.Asked(BotName)), NetSeconds);
        if (screenshot is not null) s.Screenshot(frame + 1, screenshot);
        s.At(frame + 1, ctx => SkillWindowBench.Press(Trade(ctx).PromptButton(BotName, true)!), "press Accept on Bo's prompt")
        .WaitUntil(frame + 1, "the trade window opened on the game and the bot has its view", ctx =>
            Trade(ctx) is { IsOpen: true, View: { PartnerName: BotName, Mine.Count: 0, Theirs.Count: 0 } } && BotView is { PartnerName: "Ana" }
            && !Trade(ctx).PromptPanel.IsVisibleInTree(), NetSeconds)
        .Check(frame + 2, "the bot was refused nothing", _ => BotRefusals.Count == 0);
    }

    /// <summary>Presses the game's bag button holding item <paramref name="id"/> in the trade window.</summary>
    protected static void OfferFromBag(ScenarioContext ctx, long id)
    {
        var slot = InventoryBench.SlotOf(TownWindowBench.Items, id);
        SkillWindowBench.Press(Trade(ctx).BagButton(slot) ?? throw new ScenarioFailure($"the trade window has no bag button for item {id} (slot {slot})"));
    }

    /// <summary>Waits out the moment Lock and Confirm stay off after the partner's offer changed.</summary>
    protected static ScenarioScript LockFree(ScenarioScript s, int frame) =>
        s.WaitUntil(frame, "Lock is no longer held off after the partner's last change", ctx => !Trade(ctx).LockHeld, NetSeconds);

    protected long BotItem(int slot) => Bot?.OwnItems?.Bag.FirstOrDefault(b => b.Slot == slot)?.Item.Id ?? throw new ScenarioFailure($"the bot holds nothing in slot {slot}");

    protected static string Ids(string reply) => reply.StartsWith("ok ", StringComparison.Ordinal) ? reply[3..] : "";

    private static float F(string text) => float.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>
/// A whole trade: Bo (one gear item) asks Ana (5 stones) with <c>/trade Ana</c>; Ana accepts from the prompt, offers the stones
/// from the window's bag and Bo offers the gear; both lock and confirm. Both get the completed end, the game's window closes
/// and its bag holds the gear, Bo's state holds the stones, and the store holds each item once, in its new owner's record, with
/// the ids it had (the town's state the same). With <see cref="FailWrites"/>, each character's item writes of the trade's two
/// phases fail once on the store first: the resends land, and the store ends the same.
/// </summary>
public abstract class TownTradeSwapBase : TownTradeScenario
{
    private long _stones, _gear;
    private string _gearDef = "";

    protected abstract string Token { get; }

    protected virtual bool FailWrites => false;

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5");
        SeedBot(s, Token, 1);
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        s.At(9, _ =>
        {
            _stones = TownWindowBench.IdOf(TownWindowBench.Stone);
            _gear = BotItem(0);
            _gearDef = Bot!.OwnItems!.Bag[0].Item.DefinitionId;
        }, "note the stones' and the gear's ids");
        Open(s, 10, FailWrites ? null : "prompt");
        s.At(13, ctx => OfferFromBag(ctx, _stones), "the game offers its stones from the window's bag")
            .WaitUntil(13, "the bot sees the stones offered", _ => BotView is { Theirs: [{ } i] } && i.Id == _stones && i.Count == 5, NetSeconds)
            .Check(14, "the bot offers its gear", _ => Bot!.SendTradeAction(TradeAction.Offer, _gear, BotView!.OfferRevision))
            .WaitUntil(14, "the game's window shows both offers", ctx =>
                Trade(ctx).View is { Mine: [{ } m], Theirs: [{ } t] } && m.Id == _stones && t.Id == _gear, NetSeconds);
        Shot(s, 15, "both_offers");
        LockFree(s, 15);
        s.At(15, ctx => SkillWindowBench.Press(Trade(ctx).LockButton), "the game presses Lock")
            .Check(15, "the bot locks", _ => Bot!.SendTradeAction(TradeAction.Lock, 0, BotView!.OfferRevision))
            .WaitUntil(15, "both sides are locked on the game's window and Confirm is enabled", ctx =>
                Trade(ctx).View is { MineLocked: true, TheirsLocked: true } && !Trade(ctx).ConfirmButton.Disabled, NetSeconds);
        Shot(s, 16, "locked");
        if (FailWrites)
        {
            WaitRoutine(s, 16, () => $"fail_item_writes {Hero} 2", r => r == "ok failing 2", "Ana's next two item write versions fail once each");
            WaitRoutine(s, 16, () => $"fail_item_writes {BotHero} 2", r => r == "ok failing 2", "Bo's next two item write versions fail once each");
        }
        s.At(17, ctx => SkillWindowBench.Press(Trade(ctx).ConfirmButton), "the game presses Confirm")
            .Check(17, "the bot confirms", _ => Bot!.SendTradeAction(TradeAction.Confirm, 0, BotView!.OfferRevision))
            .WaitUntil(17, "both got the completed end and the game's window closed", ctx =>
                BotEnded is { Reason: TradeEnd.Completed } && !Trade(ctx).IsOpen && Trade(ctx).View is null
                && ChatBench.Shows(ctx, ChatChannel.System, "", TradeText.Ended(TradeEnd.Completed)), NetSeconds * 2)
            .WaitUntil(18, "the game's bag holds the gear and not the stones; Bo's holds the stones and not the gear", _ =>
                TownWindowBench.Items.Inventory.Slots.Any(i => i?.Id == _gear) && TownWindowBench.Items.Inventory.Slots.All(i => i?.Id != _stones)
                && Bot!.OwnItems!.Bag.Any(b => b.Item.Id == _stones && b.Item.Count == 5) && Bot.OwnItems.Bag.All(b => b.Item.Id != _gear), NetSeconds)
            .Check(19, "no trade refusal came on either side", ctx =>
                BotRefusals.Count == 0 && Trade(ctx).Message.Text == "");
        Shot(s, 19, "completed");
        WaitRoutine(s, 19, () => $"item_ids {Hero} store", r => Ids(r) == $"{_gear}:{_gearDef}:1", "the store holds the gear, with its id, in Ana's record only");
        WaitRoutine(s, 19, () => $"item_ids {BotHero} store", r => Ids(r) == $"{_stones}:{TownWindowBench.Stone}:5", "the store holds the stones, with their id, in Bo's record only");
        WaitRoutine(s, 19, () => $"item_ids {Hero} server", r => Ids(r) == $"{_gear}:{_gearDef}:1", "the town holds Ana with the gear");
        WaitRoutine(s, 19, () => $"item_ids {BotHero} server", r => Ids(r) == $"{_stones}:{TownWindowBench.Stone}:5", "the town holds Bo with the stones");
        if (FailWrites)
        {
            WaitRoutine(s, 20, () => $"item_writes {Hero}", r => r.Split(' ') is ["ok", "2", var n] && int.Parse(n, CultureInfo.InvariantCulture) >= 2,
                "two of Ana's item writes failed once and their resends were stored");
            WaitRoutine(s, 20, () => $"item_writes {BotHero}", r => r.Split(' ') is ["ok", "2", var n] && int.Parse(n, CultureInfo.InvariantCulture) >= 2,
                "two of Bo's item writes failed once and their resends were stored");
        }
        s.At(21, _ => Bot?.QueueFree(), "close the bot")
            .End(22);
    }

    private void Shot(ScenarioScript s, int frame, string label)
    {
        if (!FailWrites) s.Screenshot(frame, label);
    }
}

public sealed class TownTradeSwapScenario : TownTradeSwapBase
{
    public override string Name => "town_trade_swap";

    protected override string Token => "token_trade_swap_bo";
}

public sealed class TownTradeStoreFailureScenario : TownTradeSwapBase
{
    public override string Name => "town_trade_store_failure";

    protected override string Token => "token_trade_fail_bo";

    protected override bool FailWrites => true;
}

/// <summary>
/// With both offers in, Bo is moved 9 m away (past the 8 m a trade keeps): the trade ends for both as out of range, the game's
/// window closes with the chat line, and nothing moved: both bags, the town's state and the store hold what they held.
/// </summary>
public sealed class TownTradeOutOfRangeScenario : TownTradeScenario
{
    private const string Token = "token_trade_range_bo";
    private long _stones, _gear;
    private string _gearDef = "";

    public override string Name => "town_trade_out_of_range";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5");
        SeedBot(s, Token, 1);
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        s.At(9, _ =>
        {
            _stones = TownWindowBench.IdOf(TownWindowBench.Stone);
            _gear = BotItem(0);
            _gearDef = Bot!.OwnItems!.Bag[0].Item.DefinitionId;
        }, "note the stones' and the gear's ids");
        Open(s, 10);
        s.At(13, ctx => OfferFromBag(ctx, _stones), "the game offers its stones")
            .WaitUntil(13, "the bot sees the stones offered", _ => BotView is { Theirs.Count: 1 }, NetSeconds)
            .Check(14, "the bot offers its gear", _ => Bot!.SendTradeAction(TradeAction.Offer, _gear, BotView!.OfferRevision))
            .WaitUntil(14, "the game's window shows both offers", ctx => Trade(ctx).View is { Mine.Count: 1, Theirs.Count: 1 }, NetSeconds);
        Place(s, 15, 9, "9 m");
        s.WaitUntil(16, "the trade ended out of range for both and the game's window closed with the chat line", ctx =>
                BotEnded is { Reason: TradeEnd.OutOfRange } && !Trade(ctx).IsOpen
                && ChatBench.Shows(ctx, ChatChannel.System, "", TradeText.Ended(TradeEnd.OutOfRange)), NetSeconds)
            .Check(17, "nothing moved: Ana holds the stones, Bo the gear", _ =>
                TownWindowBench.Items.Inventory.Slots.Any(i => i?.Id == _stones) && TownWindowBench.Items.Inventory.Slots.All(i => i?.Id != _gear)
                && Bot!.OwnItems!.Bag.Any(b => b.Item.Id == _gear) && Bot.OwnItems.Bag.All(b => b.Item.Id != _stones))
            .Screenshot(17, "ended");
        WaitRoutine(s, 17, () => $"item_ids {Hero} server", r => Ids(r) == $"{_stones}:{TownWindowBench.Stone}:5", "the town holds Ana with her stones");
        WaitRoutine(s, 17, () => $"item_ids {BotHero} server", r => Ids(r) == $"{_gear}:{_gearDef}:1", "the town holds Bo with his gear");
        WaitRoutine(s, 17, () => $"item_ids {Hero} store", r => Ids(r) == $"{_stones}:{TownWindowBench.Stone}:5", "the store holds Ana with her stones");
        WaitRoutine(s, 17, () => $"item_ids {BotHero} store", r => Ids(r) == $"{_gear}:{_gearDef}:1", "the store holds Bo with his gear");
        s.At(18, _ => Bot?.QueueFree(), "close the bot")
            .End(19);
    }
}

/// <summary>
/// Enhancing while trading: Ana (boots, gloves and 5 stones) offers the gloves; Enhance on the gloves is refused because they
/// are offered. With the stones offered too, Enhance on the unoffered boots is refused because the material is offered.
/// Cancel trade ends the trade for both.
/// </summary>
public sealed class TownTradeOfferedEnhanceScenario : TownTradeScenario
{
    private const string Token = "token_trade_enhance_bo";

    public override string Name => "town_trade_offered_enhance";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 2, extra: $"{TownWindowBench.Stone}:5");
        SeedBot(s, Token, 0);
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        Open(s, 10);
        s.At(13, ctx => OfferFromBag(ctx, TownWindowBench.IdOf(TownWindowBench.Gloves)), "the game offers its gloves")
            .WaitUntil(13, "the gloves are offered", ctx => Trade(ctx).View is { Mine: [{ } m] } && m.Id == TownWindowBench.IdOf(TownWindowBench.Gloves), NetSeconds)
            .At(14, ctx =>
            {
                InventoryBench.Window(ctx).Open();
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Gloves));
                SkillWindowBench.Press(InventoryBench.Window(ctx).EnhanceButton);
            }, "open the inventory, select the gloves and press Enhance")
            .WaitUntil(14, "the inventory says the gloves are held as offered in a trade", ctx =>
                InventoryBench.Window(ctx).Message.Text == $"{TownWindowBench.NameOf(TownWindowBench.Gloves)} can't be enhanced: it is held ({RequestText.Frozen(FreezeReason.Trade)}).", NetSeconds)
            .Screenshot(15, "offered_item")
            .At(15, ctx => OfferFromBag(ctx, TownWindowBench.IdOf(TownWindowBench.Stone)), "the game offers its stones too")
            .WaitUntil(15, "both are offered", ctx => Trade(ctx).View is { Mine.Count: 2 }, NetSeconds)
            .At(16, ctx =>
            {
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Boots));
                SkillWindowBench.Press(InventoryBench.Window(ctx).EnhanceButton);
            }, "select the unoffered boots and press Enhance")
            .WaitUntil(16, "the inventory says the material is offered in a trade", ctx =>
                InventoryBench.Window(ctx).Message.Text == $"{TownWindowBench.NameOf(TownWindowBench.Boots)} can't be enhanced: {RequestText.MaterialOfferedText}.", NetSeconds)
            .Check(17, "the boots and gloves are still +0 and the 5 stones all there", _ =>
                TownWindowBench.Items.Inventory.Slots.Where(i => i?.DefinitionId is TownWindowBench.Boots or TownWindowBench.Gloves).All(i => i!.Level == 0)
                && TownWindowBench.Items.Inventory.CountOf(TownWindowBench.Stone) == 5)
            .Screenshot(17, "offered_material")
            .At(17, ctx =>
            {
                InventoryBench.Window(ctx).Close();
                SkillWindowBench.Press(Trade(ctx).CancelButton);
            }, "close the inventory and press Cancel trade")
            .WaitUntil(17, "the trade ended as cancelled for both and the window is closed", ctx =>
                BotEnded is { Reason: TradeEnd.Cancelled } && !Trade(ctx).IsOpen
                && ChatBench.Shows(ctx, ChatChannel.System, "", TradeText.Ended(TradeEnd.Cancelled)), NetSeconds)
            .At(18, _ => Bot?.QueueFree(), "close the bot")
            .End(19);
    }
}

/// <summary>
/// Offer changes show. Bo holds two identical boots and gloves; Ana offers her stones. Right after Bo offers the first boots
/// (nobody locked), Lock is held off and a press sends nothing. Bo adds the gloves and both lock; each line names the item's
/// rarity in text, tooltip and colour. Bo takes the gloves back: the note names them. Bo then offers the second boots: their
/// line is marked new, so it differs from the first pair's, and the note still names the gloves. Ana's own lock clears the
/// note and the mark.
/// </summary>
public sealed class TownTradeOfferChangedScenario : TownTradeScenario
{
    private const string Token = "token_trade_changed_bo";
    private long _first, _second, _gloves;
    private int _actions;
    private string _firstLine = "", _glovesLine = "";

    public override string Name => "town_trade_offer_changed";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5");
        SeedBot(s, Token, 0, $"{TownWindowBench.Boots}:1,{TownWindowBench.Boots}:1,{TownWindowBench.Gloves}:1");
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        s.At(9, _ =>
        {
            _first = BotItem(0);
            _second = BotItem(1);
            _gloves = BotItem(2);
        }, "note the boots' and the gloves' ids");
        Open(s, 10);
        s.At(13, ctx => OfferFromBag(ctx, TownWindowBench.IdOf(TownWindowBench.Stone)), "Ana offers her stones")
            .WaitUntil(13, "the bot sees the stones", _ => BotView is { Theirs.Count: 1 }, NetSeconds)
            .Check(14, "the bot offers the first boots", _ => Bot!.SendTradeAction(TradeAction.Offer, _first, BotView!.OfferRevision))
            .WaitUntil(14, "Ana sees the first boots", ctx => Trade(ctx).TheirsLabel(_first) is not null, NetSeconds)
            .Check(15, "with nobody locked, Lock is held off right after Bo's offer", ctx => Trade(ctx).LockHeld && Trade(ctx).LockButton.Disabled)
            .At(15, ctx =>
            {
                _actions = Trade(ctx).ActionsSent;
                SkillWindowBench.Press(Trade(ctx).LockButton);
            }, "Ana presses Lock at once")
            .Check(16, "the press sent nothing", ctx => Trade(ctx).ActionsSent == _actions && Trade(ctx).View is { MineLocked: false })
            .Check(16, "the bot offers its gloves", _ => Bot!.SendTradeAction(TradeAction.Offer, _gloves, BotView!.OfferRevision))
            .WaitUntil(16, "Ana sees the gloves", ctx => Trade(ctx).TheirsLabel(_gloves) is not null, NetSeconds);
        LockFree(s, 17);
        s.At(17, ctx => SkillWindowBench.Press(Trade(ctx).LockButton), "Ana locks")
            .Check(17, "the bot locks", _ => Bot!.SendTradeAction(TradeAction.Lock, 0, BotView!.OfferRevision))
            .WaitUntil(17, "both are locked", ctx => Trade(ctx).View is { MineLocked: true, TheirsLocked: true }, NetSeconds)
            .At(18, ctx =>
            {
                var label = Trade(ctx).TheirsLabel(_first)!;
                _firstLine = label.Text;
                _glovesLine = Trade(ctx).TheirsLabel(_gloves)!.Text;
                var data = TownWindowBench.Data(TownWindowBench.Boots);
                var rarity = Bot!.OwnItems!.Bag[0].Item.Rarity;
                ctx.Log($"first line '{_firstLine}', tooltip '{label.TooltipText}', gloves '{_glovesLine}'");
                if (!_firstLine.Contains($"{data.Name} ({rarity})", StringComparison.Ordinal) || !label.TooltipText.Contains($"({rarity})", StringComparison.Ordinal)
                    || label.GetThemeColor("font_color") != InventoryWindow.RarityColor(rarity))
                    ScenarioContext.Fail("the partner's line doesn't show the rarity in its text, tooltip and colour");
                if (Trade(ctx).OfferNote.Text != "") ScenarioContext.Fail($"a note shows before any change: '{Trade(ctx).OfferNote.Text}'");
            }, "the first boots' line names its rarity, and no note shows")
            .Check(19, "the bot takes the gloves back", _ => Bot!.SendTradeAction(TradeAction.Withdraw, _gloves, BotView!.OfferRevision))
            .WaitUntil(19, "Ana's window is unlocked with only the first boots from Bo", ctx =>
                Trade(ctx).View is { Theirs: [{ } t], MineLocked: false, TheirsLocked: false } && t.Id == _first, NetSeconds)
            .Check(20, "the note names the gloves taken back", ctx =>
            {
                ctx.Log($"note '{Trade(ctx).OfferNote.Text}'");
                return Trade(ctx).OfferNote.Text == TradeText.OfferChanged(BotName, [_glovesLine]) && Trade(ctx).OfferNote.IsVisibleInTree();
            })
            .Check(20, "the bot offers the second boots", _ => Bot!.SendTradeAction(TradeAction.Offer, _second, BotView!.OfferRevision))
            .WaitUntil(20, "Ana sees the second boots", ctx => Trade(ctx).TheirsLabel(_second) is not null, NetSeconds)
            .Check(21, "the second boots' line is marked new and differs from the first's, and the note still names the gloves", ctx =>
            {
                ctx.Log($"second line '{Trade(ctx).TheirsLabel(_second)!.Text}', note '{Trade(ctx).OfferNote.Text}'");
                return Trade(ctx).TheirsLabel(_second)!.Text is var line && line != _firstLine && line.EndsWith(" · new", StringComparison.Ordinal)
                    && Trade(ctx).OfferNote.Text == TradeText.OfferChanged(BotName, [_glovesLine]);
            })
            .Screenshot(22, "offer_changed");
        LockFree(s, 22);
        s.At(22, ctx => SkillWindowBench.Press(Trade(ctx).LockButton), "Ana locks again")
            .WaitUntil(22, "Ana's lock cleared the note and the mark", ctx =>
                Trade(ctx).View is { MineLocked: true } && Trade(ctx).OfferNote.Text == "" && Trade(ctx).TheirsLabel(_second)?.Text == _firstLine, NetSeconds)
            .At(23, ctx => SkillWindowBench.Press(Trade(ctx).CancelButton), "cancel the trade")
            .WaitUntil(23, "the trade ended for the bot", _ => BotEnded is { Reason: TradeEnd.Cancelled }, NetSeconds)
            .At(24, _ => Bot?.QueueFree(), "close the bot")
            .End(25);
    }
}

/// <summary>
/// A full offer fits: at the default 1152x648, with Ana's 12 single stones all offered (the most an offer holds), the trade
/// panel lies inside the screen and its Lock button is on screen.
/// </summary>
public sealed class TownTradeFullOfferScenario : TownTradeScenario
{
    private const string Token = "token_trade_full_bo";
    private readonly System.Diagnostics.Stopwatch _since = new();

    public override string Name => "town_trade_full_offer";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: string.Join(",", Enumerable.Repeat($"{TownWindowBench.Stone}:1", TradeLimits.DefaultMaxOfferItems)));
        SeedBot(s, Token, 0);
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        Open(s, 10);
        // One offer each 150 ms, after the last one landed: under the rules' 10 actions a second.
        s.WaitUntil(13, $"all {TradeLimits.DefaultMaxOfferItems} stones are offered", ctx =>
            {
                var w = Trade(ctx);
                if (w.View is not { } view) throw new ScenarioFailure("the trade ended");
                if (view.Mine.Count == TradeLimits.DefaultMaxOfferItems) return true;
                if (_since.IsRunning && _since.ElapsedMilliseconds < 150) return false;
                var next = TownWindowBench.Items.Inventory.Slots.Select((item, slot) => (item, slot)).FirstOrDefault(p => p.item is not null && !w.Offered(p.item.Id));
                if (next.item is not null && w.BagButton(next.slot) is { } button)
                {
                    SkillWindowBench.Press(button);
                    _since.Restart();
                }
                return false;
            }, NetSeconds)
            .At(14, ChatBench.RequireDefaultScreen, "the screen is the default 1152x648")
            .Check(15, "the panel lies inside the screen and Lock is on screen", ctx =>
            {
                var screen = ctx.Tree.Root.GetVisibleRect();
                Rect2 panel = Trade(ctx).Panel.GetGlobalRect(), button = Trade(ctx).LockButton.GetGlobalRect();
                ctx.Log($"screen {screen}; panel {panel}; lock {button}");
                return screen.Encloses(panel) && screen.Encloses(button) && Trade(ctx).LockButton.IsVisibleInTree();
            })
            .Screenshot(16, "full_offer")
            .At(16, ctx => SkillWindowBench.Press(Trade(ctx).CancelButton), "cancel the trade")
            .WaitUntil(16, "the trade ended for the bot", _ => BotEnded is { Reason: TradeEnd.Cancelled }, NetSeconds)
            .At(17, _ => Bot?.QueueFree(), "close the bot")
            .End(18);
    }
}

/// <summary>
/// The party frame asks for a trade: Bo invites Ana with <c>/invite Ana</c> and she accepts from the party prompt; her frame
/// shows Bo's row with a Trade button. She presses it: Bo gets her request, as from <c>/trade Bo</c>, accepts, and the trade
/// window opens on both sides.
/// </summary>
public sealed class TownTradeFromPartyFrameScenario : TownTradeScenario
{
    private const string Token = "token_trade_party_bo";

    public override string Name => "town_trade_from_party_frame";

    private static PartyHud Hud(ScenarioContext ctx) => PartyHud.In(ctx.Tree) ?? throw new ScenarioSetupError("no party HUD autoload");

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 1);
        SeedBot(s, Token, 1);
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        s.Check(9, "the bot sends /invite Ana", _ => Bot!.SendChat(ChatChannel.Nearby, "/invite Ana"))
            .WaitUntil(9, "Ana's party prompt shows", ctx => Hud(ctx).View.Invites.Count > 0 && Hud(ctx).Prompt.IsVisibleInTree(), NetSeconds)
            .At(10, ctx => SkillWindowBench.Press(Hud(ctx).AcceptButton), "Ana accepts the invite")
            .WaitUntil(10, "Ana's frame shows Bo's row with a Trade button", ctx => Hud(ctx).View.InParty && Hud(ctx).TradeButton(BotId) is { } b && b.IsVisibleInTree(), NetSeconds)
            .Screenshot(11, "party_frame_trade")
            .At(11, ctx =>
            {
                BotAskedBy = null;
                SkillWindowBench.Press(Hud(ctx).TradeButton(BotId)!);
            }, "Ana presses Trade on Bo's row")
            .WaitUntil(11, "Bo got Ana's trade request and her chat says it was sent", ctx =>
                BotAskedBy == "Ana" && ChatBench.Shows(ctx, ChatChannel.System, "", TownTrades.SentText(BotName)), NetSeconds)
            .Check(12, "the bot accepts", _ => Bot!.SendTradeAnswer("Ana", true))
            .WaitUntil(12, "the trade window opened on Ana's side with Bo and the bot has its view", ctx =>
                Trade(ctx) is { IsOpen: true, View.PartnerName: BotName } && BotView is { PartnerName: "Ana" }, NetSeconds)
            .At(13, ctx => SkillWindowBench.Press(Trade(ctx).CancelButton), "cancel the trade")
            .WaitUntil(13, "the trade ended for the bot", _ => BotEnded is { Reason: TradeEnd.Cancelled }, NetSeconds)
            .At(14, _ => Bot?.QueueFree(), "close the bot")
            .End(15);
    }
}

/// <summary>
/// Trade prompts and the party invite share the top of the screen: Cy and Di ask Ana with <c>/trade Ana</c>, then Bartholomew
/// invites her. At 1152x648 the party prompt lies clear of the trade prompts and of every control in them that takes a click
/// (a rect check, not a real click). Ana accepts from the party prompt; Bartholomew's row shows his whole lead mark.
/// </summary>
public sealed class TownTradePromptsWithPartyInviteScenario : EnterWorldScenario
{
    private readonly PartyBot _leader = new("Bartholomew"), _cy = new("Cy"), _di = new("Di");

    public override string Name => "town_trade_prompts_with_party_invite";

    private static PartyHud Hud(ScenarioContext ctx) => PartyHud.In(ctx.Tree) ?? throw new ScenarioSetupError("no party HUD autoload");

    private static TradeWindow Trade(ScenarioContext ctx) => TradeWindow.In(ctx.Tree) ?? throw new ScenarioSetupError("no trade window autoload");

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 3, 0);
        var bots = new[] { _leader, _cy, _di };
        foreach (var bot in bots) Seed(s, 3, bot.Name.ToLowerInvariant(), bot.Token, bot.Name, 4, 0, id => bot.Character = id);
        EnterTown(s, 4);
        var frame = 5;
        foreach (var bot in bots)
        {
            s.At(frame, ctx => bot.Connect(ctx, Server!.Port), $"connect {bot.Name}")
                .WaitUntil(frame, $"{bot.Name} is welcomed", _ => bot.Connection!.Status == ConnectionStatus.Connected, NetSeconds, setup: true);
            Join(s, frame + 1, () => bot.Connection!, bot.Token, () => bot.Character);
            s.Check(frame + 1, $"{bot.Name} joined the town", _ => bot.Connection!.JoinResult is { Joined: true });
            frame += 2;
        }
        s.At(11, _ =>
            {
                _cy.Say($"/{TownTrades.CommandName} Ana");
                _di.Say($"/{TownTrades.CommandName} Ana");
            }, "Cy and Di ask Ana to trade")
            .WaitUntil(11, "Ana shows both trade prompts", ctx => Trade(ctx).Prompts.Count == 2 && Trade(ctx).PromptPanel.IsVisibleInTree(), NetSeconds)
            .At(12, _ => _leader.Say("/invite Ana"), "Bartholomew invites Ana")
            .WaitUntil(12, "Ana's party prompt shows", ctx => Hud(ctx).View.Invites.Count > 0 && Hud(ctx).Prompt.IsVisibleInTree(), NetSeconds)
            .At(13, ChatBench.RequireDefaultScreen, "the screen is the default 1152x648")
            .Check(14, "the party prompt and its Accept lie clear of the trade prompts and everything in them that takes a click", ctx =>
            {
                Rect2 party = Hud(ctx).Prompt.GetGlobalRect(), accept = Hud(ctx).AcceptButton.GetGlobalRect(), trade = Trade(ctx).PromptPanel.GetGlobalRect();
                var clickable = new[] { Trade(ctx).PromptPanel }.Concat(Trade(ctx).PromptPanel.FindChildren("*", "Control", true, false).OfType<Control>())
                    .Where(c => c.IsVisibleInTree() && c.MouseFilter != Control.MouseFilterEnum.Ignore).ToList();
                ctx.Log($"party prompt {party}, accept {accept}; trade prompts {trade}; clickable {string.Join("; ", clickable.Select(c => $"{c.Name} {c.GetGlobalRect()}"))}");
                return !party.Intersects(trade) && clickable.All(c => !c.GetGlobalRect().Intersects(party));
            })
            .Screenshot(15, "trade_prompts_with_invite")
            .At(15, ctx => SkillWindowBench.Press(Hud(ctx).AcceptButton), "Ana accepts the invite")
            .WaitUntil(15, "Ana's frame shows Bartholomew leading", ctx => Hud(ctx).View.InParty && Hud(ctx).View.State.Leader == _leader.Id
                && Hud(ctx).RowTexts.Count == 1, NetSeconds)
            .Check(16, "Bartholomew's row shows his whole lead mark", ctx =>
            {
                var name = Hud(ctx).Frame.FindChildren("Name", "Label", true, false).OfType<Label>().First();
                var width = name.GetThemeFont("font").GetStringSize(name.Text, HorizontalAlignment.Left, -1, name.GetThemeFontSize("font_size")).X;
                Rect2 label = name.GetGlobalRect(), frameRect = Hud(ctx).Frame.GetGlobalRect();
                ctx.Log($"row '{name.Text}' needs {width:0.#} px, label {label}, frame {frameRect}, clip {name.ClipText}");
                return name.Text.EndsWith("(leader)", StringComparison.Ordinal) && width <= label.Size.X + 0.5f && frameRect.Encloses(label)
                    && ctx.Tree.Root.GetVisibleRect().Encloses(label);
            })
            .Screenshot(17, "long_leader_name")
            .At(17, _ =>
            {
                foreach (var bot in bots) bot.Connection?.QueueFree();
            }, "close the bots")
            .End(18);
    }
}

/// <summary>
/// A long change note keeps the window usable: both lock, then Bo offers 12 single stones and takes all 12 back. The note
/// names the first few and counts the rest, the bag still shows at least one row and Lock is on screen.
/// </summary>
public sealed class TownTradeTakenBackCapScenario : TownTradeScenario
{
    private const string Token = "token_trade_cap_bo";
    private readonly System.Diagnostics.Stopwatch _since = new();
    private readonly List<long> _stones = [];
    private bool _offeredAll;

    public override string Name => "town_trade_taken_back_cap";

    public override void Build(ScenarioScript s)
    {
        var count = TradeLimits.DefaultMaxOfferItems;
        // One gear item stays in the bag, so the bag shows a row to measure.
        SetUpAndLogIn(s, "ana", "Ana", 5, 1, extra: $"{TownWindowBench.Stone}:5");
        SeedBot(s, Token, 0, string.Join(",", Enumerable.Repeat($"{TownWindowBench.Stone}:1", count)));
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        s.At(9, _ => _stones.AddRange(Enumerable.Range(0, count).Select(BotItem)), "note the bot's stones");
        Open(s, 10);
        s.At(13, ctx => OfferFromBag(ctx, TownWindowBench.IdOf(TownWindowBench.Stone)), "Ana offers her stones")
            .WaitUntil(13, "the bot sees the stones", _ => BotView is { Theirs.Count: 1 }, NetSeconds);
        LockFree(s, 14);
        s.At(14, ctx => SkillWindowBench.Press(Trade(ctx).LockButton), "Ana locks")
            .Check(14, "the bot locks", _ => Bot!.SendTradeAction(TradeAction.Lock, 0, BotView!.OfferRevision))
            .WaitUntil(14, "both are locked", ctx => Trade(ctx).View is { MineLocked: true, TheirsLocked: true }, NetSeconds)
            // One action each 150 ms, after the last one landed: under the rules' 10 actions a second.
            .WaitUntil(15, $"the bot offered all {count} stones and took them all back", _ =>
            {
                if (BotView is not { } view || BotEnded is not null) throw new ScenarioFailure("the trade ended");
                if (view.Mine.Count == count) _offeredAll = true;
                if (_offeredAll && view.Mine.Count == 0) return true;
                if (_since.IsRunning && _since.ElapsedMilliseconds < 150) return false;
                var mine = view.Mine.Select(i => i.Id).ToHashSet();
                var sent = _offeredAll
                    ? Bot!.SendTradeAction(TradeAction.Withdraw, _stones.First(mine.Contains), view.OfferRevision)
                    : Bot!.SendTradeAction(TradeAction.Offer, _stones.First(id => !mine.Contains(id)), view.OfferRevision);
                if (!sent) throw new ScenarioFailure("the bot couldn't send its action");
                _since.Restart();
                return false;
            }, NetSeconds * 4)
            .WaitUntil(16, "Ana sees nothing from Bo", ctx => Trade(ctx).View is { Theirs.Count: 0 }, NetSeconds)
            .At(17, ChatBench.RequireDefaultScreen, "the screen is the default 1152x648")
            .Check(17, $"the note names {TradeText.NamedTakenBack} stones and counts the rest; the bag shows a row and Lock is on screen", ctx =>
            {
                var w = Trade(ctx);
                var screen = ctx.Tree.Root.GetVisibleRect();
                var bag = w.Panel.GetNode<Control>("Box/BagScroll").GetGlobalRect();
                var row = w.Panel.GetNode("Box/BagScroll").FindChildren("Bag_*", "Button", true, false).OfType<Button>().FirstOrDefault()?.Size.Y
                    ?? throw new ScenarioFailure("Ana's bag shows no item");
                Rect2 lockRect = w.LockButton.GetGlobalRect();
                ctx.Log($"note '{w.OfferNote.Text}' ({w.OfferNote.Size.Y} px); bag {bag}, row {row}; lock {lockRect}; screen {screen}");
                return w.OfferNote.Text.Contains($" and {count - TradeText.NamedTakenBack} more", StringComparison.Ordinal)
                    && bag.Size.Y >= row && screen.Encloses(lockRect) && w.LockButton.IsVisibleInTree();
            })
            .Screenshot(18, "taken_back_cap")
            .At(18, ctx => SkillWindowBench.Press(Trade(ctx).CancelButton), "cancel the trade")
            .WaitUntil(18, "the trade ended for the bot", _ => BotEnded is { Reason: TradeEnd.Cancelled }, NetSeconds)
            .At(19, _ => Bot?.QueueFree(), "close the bot")
            .End(20);
    }
}

/// <summary>
/// The trade window never opens under a panel that holds the keys. Ana asks Bo and opens the inventory; when Bo accepts the
/// inventory closes and the trade window is open on top. Ana cancels, asks Bo again (the town's prompt cooldown is one tick
/// here) and opens the system menu; Bo accepts: the window waits (a chat line says the trade is open) and the menu keeps the
/// keys. Esc closes the menu, not the trade: the trade window opens on top and Bo's trade is still open.
/// </summary>
public sealed class TownTradeOpensOverWindowsScenario : TownTradeScenario
{
    private const string Token = "token_trade_over_bo";

    public override string Name => "town_trade_opens_over_windows";

    private static SystemMenu Menu(ScenarioContext ctx) => ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group) as SystemMenu ?? throw new ScenarioSetupError("no system menu");

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5",
            config: """{ "port": {port}, "store": "memory", "trade_prompt_cooldown_ticks": 1 }""");
        SeedBot(s, Token, 1);
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        s.At(10, ctx => ChatBench.Say(ctx, $"/trade {BotName}"), "Ana types /trade Bo")
            .WaitUntil(10, "the bot was asked by Ana", _ => BotAskedBy == "Ana", NetSeconds)
            .At(11, ctx => InventoryBench.Window(ctx).Open(), "Ana opens the inventory")
            .Check(12, "the inventory is open and on top", ctx => InventoryWindow.IsOpenIn(ctx.Tree) && InventoryBench.Window(ctx).IsTop)
            .Check(12, "the bot accepts", _ => Bot!.SendTradeAnswer("Ana", true))
            .WaitUntil(12, "the inventory closed and the trade window is open on top", ctx =>
                !InventoryWindow.IsOpenIn(ctx.Tree) && Trade(ctx) is { IsOpen: true, IsTop: true } && BotView is not null, NetSeconds)
            .Screenshot(13, "over_inventory")
            .At(13, ctx => SkillWindowBench.Press(Trade(ctx).CancelButton), "Ana cancels the trade")
            .WaitUntil(13, "the trade ended for the bot", ctx => BotEnded is { Reason: TradeEnd.Cancelled } && !Trade(ctx).IsOpen, NetSeconds)
            .At(14, _ =>
            {
                BotEnded = null;
                BotView = null;
                BotAskedBy = null;
            }, "forget the first trade")
            .At(14, ctx => ChatBench.Say(ctx, $"/trade {BotName}"), "Ana types /trade Bo again")
            .WaitUntil(14, "the bot was asked by Ana again", _ => BotAskedBy == "Ana", NetSeconds)
            .At(15, ctx => Menu(ctx).Open(), "Ana opens the system menu")
            .Check(16, "the menu is open and on top", ctx => SystemMenu.IsOpenIn(ctx.Tree) && Menu(ctx).IsTop)
            .Check(16, "the bot accepts", _ => Bot!.SendTradeAnswer("Ana", true))
            .WaitUntil(16, "the trade is open, the window waits under the menu and the chat says so", ctx =>
                BotView is not null && Trade(ctx).View is not null && !Trade(ctx).IsOpen && SystemMenu.IsOpenIn(ctx.Tree) && Menu(ctx).IsTop
                && ChatBench.Shows(ctx, ChatChannel.System, "", TradeText.Waiting(BotName)), NetSeconds)
            .At(17, _ => Input.ParseInputEvent(new InputEventKey { Pressed = true, Keycode = Key.Escape, PhysicalKeycode = Key.Escape }), "press Esc")
            .At(18, _ => Input.ParseInputEvent(new InputEventKey { Pressed = false, Keycode = Key.Escape, PhysicalKeycode = Key.Escape }), "release Esc")
            .WaitUntil(19, "Esc closed the menu and the trade window opened on top", ctx =>
                !SystemMenu.IsOpenIn(ctx.Tree) && Trade(ctx) is { IsOpen: true, IsTop: true }, NetSeconds)
            .Check(20, "the trade is still open for Bo, as the window shows", ctx => BotEnded is null && BotView is { PartnerName: "Ana" } && Trade(ctx).View is { PartnerName: BotName })
            .Screenshot(21, "after_menu")
            .At(21, ctx => SkillWindowBench.Press(Trade(ctx).CancelButton), "cancel the trade")
            .WaitUntil(21, "the trade ended for the bot", _ => BotEnded is { Reason: TradeEnd.Cancelled }, NetSeconds)
            .At(22, _ => Bot?.QueueFree(), "close the bot")
            .End(23);
    }
}

/// <summary>
/// Prompts draw over the item windows and survive a refused accept. With Ana's inventory open, Bo asks: the prompt shows
/// above the inventory (its own layer over the window's, the two overlapping), counting down from the town's request
/// timeout (set to 10 s here), and nothing in it takes a click meant for the window (no Accept while the window holds the
/// keys). Ana closes the inventory; Bo is moved 6 m away (the start range is 5 m) and Ana accepts: the out-of-range line
/// shows and the prompt is back. Bo is moved back to 2 m and Ana accepts again: the trade opens.
/// </summary>
public sealed class TownTradeRefusedAcceptScenario : TownTradeScenario
{
    private const string Token = "token_trade_refused_bo";
    // A town request timeout other than the default, so the prompt's countdown shows it follows the town's.
    private const int TimeoutTicks = 600;
    private const double TimeoutSeconds = TimeoutTicks / (double)Ashgate.Combat.Players.MpTuning.TicksPerSecond;

    public override string Name => "town_trade_refused_accept";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5",
            config: $$"""{ "port": {port}, "store": "memory", "trade_request_timeout_ticks": {{TimeoutTicks}} }""");
        SeedBot(s, Token, 1);
        EnterTown(s, 4);
        AddBot(s, Token, 2);
        s.At(10, ctx => InventoryBench.Window(ctx).Open(), "Ana opens the inventory")
            .Check(11, "the inventory is open", ctx => InventoryWindow.IsOpenIn(ctx.Tree))
            .Check(11, "the bot sends /trade Ana", _ => Bot!.SendChat(ChatChannel.Nearby, $"/{TownTrades.CommandName} Ana"))
            .WaitUntil(11, "Ana's prompt shows", ctx => Trade(ctx).Prompts.Any(p => p.Name == BotName) && Trade(ctx).PromptPanel.IsVisibleInTree(), NetSeconds)
            .Check(12, "the prompt draws above the inventory it overlaps, counting down from the town's timeout", ctx =>
            {
                var inventory = InventoryBench.Window(ctx);
                Rect2 prompt = Trade(ctx).PromptPanel.GetGlobalRect(), window = inventory.Panel.GetGlobalRect();
                var layer = Trade(ctx).PromptPanel.GetCanvasLayerNode()?.Layer ?? Trade(ctx).Layer;
                var left = Trade(ctx).Prompts.Single(p => p.Name == BotName).SecondsLeft;
                ctx.Log($"prompt {prompt} on layer {layer}; inventory {window} on layer {inventory.Layer}; {left:0.00} s left");
                return InventoryWindow.IsOpenIn(ctx.Tree) && prompt.Intersects(window) && layer > inventory.Layer
                    && left <= TimeoutSeconds && left > TimeoutSeconds - 2;
            })
            // A rect check, not a real click: every shown control of the prompts that would take a click lies clear of the window.
            .Check(12, "over the open inventory nothing in the prompts takes a click on the window, and Accept isn't offered", ctx =>
            {
                var window = InventoryBench.Window(ctx).Panel.GetGlobalRect();
                var clickable = Controls(Trade(ctx).PromptPanel).Where(c => c.IsVisibleInTree() && c.MouseFilter != Control.MouseFilterEnum.Ignore)
                    .Select(c => $"{c.Name} {c.GetGlobalRect()}").ToList();
                ctx.Log($"clickable prompt controls: {(clickable.Count == 0 ? "none" : string.Join("; ", clickable))}; window {window}");
                return Controls(Trade(ctx).PromptPanel).Where(c => c.IsVisibleInTree() && c.MouseFilter != Control.MouseFilterEnum.Ignore)
                    .All(c => !c.GetGlobalRect().Intersects(window)) && Trade(ctx).PromptButton(BotName, true) is null;
            })
            .Screenshot(13, "prompt_over_inventory")
            .At(13, ctx => InventoryBench.Window(ctx).Close(), "Ana closes the inventory")
            .Check(14, "with the window closed the prompt offers Accept", ctx => Trade(ctx).PromptButton(BotName, true) is not null);
        Place(s, 14, 6, "6 m");
        s.At(14, ctx => SkillWindowBench.Press(Trade(ctx).PromptButton(BotName, true)!), "Ana accepts")
            .WaitUntil(14, "the out-of-range line shows and the prompt is back", ctx =>
                ChatBench.Shows(ctx, ChatChannel.System, "", Trade(ctx).RefusalText(TradeRefusal.OutOfRange))
                && Trade(ctx).PromptButton(BotName, true) is not null && Trade(ctx).View is null, NetSeconds)
            .Check(15, "no trade opened for the bot", _ => BotView is null)
            .Screenshot(16, "accept_refused");
        // Self and every descendant.
        static IEnumerable<Control> Controls(Control root) => new[] { root }.Concat(root.FindChildren("*", "Control", true, false).OfType<Control>());
        Place(s, 16, 2, "2 m");
        s.At(17, ctx => SkillWindowBench.Press(Trade(ctx).PromptButton(BotName, true)!), "Ana accepts again")
            .WaitUntil(17, "the trade opened on both sides", ctx => Trade(ctx) is { IsOpen: true, View.PartnerName: BotName } && BotView is not null, NetSeconds)
            .At(18, ctx => SkillWindowBench.Press(Trade(ctx).CancelButton), "cancel the trade")
            .WaitUntil(18, "the trade ended for the bot", _ => BotEnded is { Reason: TradeEnd.Cancelled }, NetSeconds)
            .At(19, _ => Bot?.QueueFree(), "close the bot")
            .End(20);
    }
}

/// <summary>In a dungeon (offline), <c>/trade Bo</c> isn't sent: the chat shows that trades work only in town.</summary>
public sealed class TradeInDungeonRefusedScenario : Scenario
{
    public override string Name => "trade_in_dungeon_refused";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s) => s
        .At(1, ctx => ChatWindow.ClearIn(ctx.Tree), "start from an empty chat")
        .Check(2, "the dungeon run is on", _ => DungeonRun.Current is not null)
        .At(3, ctx => ChatBench.Say(ctx, "/trade Bo"), "type /trade Bo")
        .Check(4, "the town-only line shows and nothing was sent", ctx =>
            ChatBench.Window(ctx).Lines.Count(l => l is { Channel: ChatChannel.System, Text: TradeText.NotInTownText }) == 1 && ChatBench.Window(ctx).Sent == 0)
        .At(4, ctx => ChatBench.Say(ctx, "/TRADE  Bo"), "type it in capitals with two spaces")
        .Check(5, "the same line shows again and nothing was sent", ctx =>
            ChatBench.Window(ctx).Lines.Count(l => l.Text == TradeText.NotInTownText) == 2 && ChatBench.Window(ctx).Sent == 0)
        .Screenshot(6, "refused")
        .End(6);
}
#endif
