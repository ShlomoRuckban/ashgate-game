#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Protocol;
using Ashgate.Run;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the chat scenarios: the chat window, typing into it with real key events, and its lines.</summary>
internal static class ChatBench
{
    public static ChatWindow Window(ScenarioContext ctx) => ChatWindow.In(ctx.Tree) ?? throw new ScenarioSetupError("no chat window autoload");

    /// <summary>
    /// Types <paramref name="text"/> as key presses and releases, each letter on its physical key, so a letter bound to a gameplay
    /// action (h, f, r, q, the digits, space) presses that action too: only the input gate keeps gameplay from reading it.
    /// </summary>
    public static void Type(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var key = KeyOf(rune.Value);
            Input.ParseInputEvent(new InputEventKey { Pressed = true, Keycode = key, PhysicalKeycode = key, Unicode = rune.Value });
            Input.ParseInputEvent(new InputEventKey { Pressed = false, Keycode = key, PhysicalKeycode = key });
        }
    }

    private static Key KeyOf(int c) => c switch
    {
        >= 'a' and <= 'z' => Key.A + (c - 'a'),
        >= 'A' and <= 'Z' => Key.A + (c - 'A'),
        >= '0' and <= '9' => Key.Key0 + (c - '0'),
        ' ' => Key.Space,
        _ => Key.None,
    };

    /// <summary>Opens the input line, types <paramref name="text"/> and sends it, as a player would.</summary>
    public static void Say(ScenarioContext ctx, string text)
    {
        var window = Window(ctx);
        window.Open();
        if (!window.IsOpen) throw new ScenarioFailure("the chat didn't open");
        window.InputLine.Text = text;
        window.Submit();
    }

    public static bool Shows(ScenarioContext ctx, ChatChannel channel, string sender, string text) =>
        Window(ctx).Lines.Any(l => l.Channel == channel && l.SenderName == sender && l.Text == text);

    /// <summary>The window size the project runs at when it sets none (the layout under test); anything else is a setup error.</summary>
    public static void RequireDefaultScreen(ScenarioContext ctx)
    {
        var size = ctx.Tree.Root.GetVisibleRect().Size;
        if (size != new Vector2(1152, 648)) throw new ScenarioSetupError($"the screen is {size}, not 1152x648");
    }

    /// <summary>
    /// The chat covers no part of <paramref name="window"/>: its panel is hidden or clear of it, and so is its notice strip, which
    /// also lies wholly on screen.
    /// </summary>
    public static bool ClearOf(ScenarioContext ctx, Control window)
    {
        var chat = Window(ctx);
        Rect2 rect = window.GetGlobalRect(), panel = chat.Panel.GetGlobalRect(), strip = chat.NoticeStrip.GetGlobalRect();
        bool panelShown = chat.Panel.IsVisibleInTree(), stripShown = chat.NoticeStrip.IsVisibleInTree();
        ctx.Log($"window {rect}; chat panel {panel} shown {panelShown}; strip {strip} shown {stripShown}");
        return !(panelShown && panel.Intersects(rect)) && !(stripShown && (strip.Intersects(rect) || !ctx.Tree.Root.GetVisibleRect().Encloses(strip)));
    }

    /// <summary>
    /// Open over a panel that takes no keys: the log shows above the input line, scrolled to its newest line, with room for at
    /// least two lines.
    /// </summary>
    public static bool ShowsNewestOverInput(ScenarioContext ctx)
    {
        var chat = Window(ctx);
        Rect2 log = chat.Log.GetGlobalRect(), input = chat.InputLine.GetGlobalRect();
        var bar = chat.Log.GetVScrollBar();
        ctx.Log($"log {log} shown {chat.Log.IsVisibleInTree()}; input {input}; visible lines {chat.Log.GetVisibleLineCount()} of {chat.Log.GetLineCount()}; "
            + $"scroll {bar.Value} page {bar.Page} max {bar.MaxValue}");
        return chat is { IsOpen: true, Covered: true } && chat.Log.IsVisibleInTree() && chat.InputLine.IsVisibleInTree() && log.End.Y <= input.Position.Y
            && log.Size.Y >= TwoLinesHeight && bar.Value + bar.Page >= bar.MaxValue - 1;
    }

    /// <summary>Two lines of the log's 13 px font with their spacing (estimate).</summary>
    private const float TwoLinesHeight = 36f;

    /// <summary>Whether the chat's panel draws a background (anything but an empty style box).</summary>
    public static bool BoxDrawn(ChatWindow chat) => chat.Panel.IsVisibleInTree() && chat.Panel.GetThemeStylebox("panel") is not StyleBoxEmpty;

    public static string Describe(ScenarioContext ctx) =>
        string.Join(" | ", Window(ctx).Lines.Select(l => $"{l.Channel} {l.SenderName}: {l.Text}"));
}

/// <summary>
/// Nearby chat in town between the game and a bot (a second connection joined as Bo, placed by the server and sending no
/// reports, so it stays where it was put). With Bo 10 m from the game's player, the game opens the chat with Enter, holds W and
/// types a line through real key presses (letters on gameplay keys, digits, space, brackets and a non-ASCII letter): the player
/// stands still and the gate holds while typing; Enter sends, the gate lets go and the held W walks the player. Bo gets the line
/// (nearby, from Ana) and the game shows its own line as the server sent it, the bracketed part as plain text. With Bo moved to
/// 40 m a second line doesn't reach Bo; moved back to 10 m, a third one does, and Bo never got the second.
/// </summary>
public sealed class TownChatNearbyScenario : EnterWorldScenario
{
    private const string BotToken = "token_chat_bo";
    private const string Typed = "hi from the square 1 [color=red]x[/color] [img]res://icon.svg[/img] Ññ é";
    private const string Far = "too far for bo";
    private const string Near = "near again";
    private ClientConnection? _bot;
    private Guid _botHero;
    private long _botId;
    private Vector3 _at;
    private readonly List<ChatLineMessage> _botLines = [];
    private int _botRefusals;

    public override string Name => "town_chat_nearby";

    private static PlayerController Player => PlayerController.Local ?? throw new ScenarioFailure("no local player");

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 1, 0);
        Seed(s, 3, "bo", BotToken, "Bo", 1, 0, id => _botHero = id);
        EnterTown(s, 4);
        s.At(5, ctx =>
            {
                // Under the root: the scene the scenario started in is gone.
                _bot = new ClientConnection { Name = "ChatBot" };
                ctx.Tree.Root.AddChild(_bot);
                _bot.TreeExiting += () => _bot = null;
                _bot.MessageReceived += m =>
                {
                    if (m is ChatLineMessage line) _botLines.Add(line);
                    else if (m is ChatRefusedMessage) _botRefusals++;
                };
                _bot.ConnectTo("127.0.0.1", Server!.Port);
            }, "connect the bot")
            .WaitUntil(5, "the bot is welcomed", _ => _bot!.Status == ConnectionStatus.Connected, NetSeconds);
        Join(s, 6, () => _bot!, BotToken, () => _botHero);
        s.Check(7, "the bot joined", _ => _bot!.JoinResult is { Joined: true })
            .At(7, _ => _botId = _bot!.JoinResult!.PlayerId, "note the bot's player id");
        WaitRoutine(s, 7, () => $"pose {WorldEntry.PlayerId}", r =>
        {
            if (r.Split(' ') is not ["ok", var x, var y, var z, ..]) return false;
            _at = new Vector3(F(x), F(y), F(z));
            return _at.DistanceTo(Player.GlobalPosition) < 0.05f;
        }, "the server holds the game's player where it stands");
        Place(s, 8, 10, "10 m");

        // The typed line: Enter opens the chat, W is held, the keys are typed over a few frames.
        var start = Vector3.Zero;
        s.Tap(10, InputActions.Chat)
            .Check(11, "Enter opened the chat with its input line focused, holding the input gate", ctx =>
                ChatBench.Window(ctx).IsOpen && UiInputGate.IsOpenBy(ChatBench.Window(ctx)) && ChatBench.Window(ctx).InputLine.HasFocus())
            .At(11, _ => start = Player.GlobalPosition, "note where the player stands")
            .Press(12, InputActions.MoveForward)
            .At(14, _ => ChatBench.Type(Typed[..20]), "type the first part")
            .At(16, _ => ChatBench.Type(Typed[20..]), "type the rest")
            .Screenshot(18, "typing")
            .Check(30, "the input line holds the typed text", ctx => ChatBench.Window(ctx).InputLine.Text == Typed)
            .Check(30, "the player stood still while typing with W held", _ => Player.GlobalPosition.DistanceTo(start) < 0.001f)
            .Check(30, "the input gate still holds", _ => UiInputGate.IsHeld)
            .Tap(31, InputActions.Chat)
            .Check(32, "Enter sent the line and closed the chat, letting the gate go", ctx =>
                !ChatBench.Window(ctx).IsOpen && !UiInputGate.IsHeld && ChatBench.Window(ctx).Sent == 1 && ChatBench.Window(ctx).InputLine.Text == "")
            .Check(52, "with the gate gone the held W walks the player", _ => Player.GlobalPosition.DistanceTo(start) > 0.3f)
            .Release(52, InputActions.MoveForward)
            .WaitUntil(53, "the bot got the line, nearby from Ana", _ =>
                _botLines.Any(l => l is { Channel: ChatChannel.Nearby, SenderName: "Ana", Text: Typed }), NetSeconds)
            .WaitUntil(53, "the game shows its own line as the server sent it", ctx => ChatBench.Shows(ctx, ChatChannel.Nearby, "Ana", Typed), NetSeconds)
            .Check(54, "the bracketed text shows as typed, not as markup", ctx =>
            {
                var shown = ChatBench.Window(ctx).Log.GetParsedText();
                ctx.Log($"log: {shown}");
                return shown.Contains($"[Nearby] Ana: {Typed}", StringComparison.Ordinal);
            })
            .Screenshot(55, "line_shown");

        Place(s, 56, 40, "40 m");
        s.At(58, ctx => ChatBench.Say(ctx, Far), "say a line with the bot 40 m away")
            .WaitUntil(58, "the game shows its own far line", ctx => ChatBench.Shows(ctx, ChatChannel.Nearby, "Ana", Far), NetSeconds);
        Place(s, 59, 10, "10 m again");
        s.At(61, ctx => ChatBench.Say(ctx, Near), "say a line with the bot back at 10 m")
            .WaitUntil(61, "the bot got the near line", _ => _botLines.Any(l => l.Text == Near), NetSeconds)
            .Check(62, "the bot never got the far line (one ordered channel: it would have come first)", _ => _botLines.All(l => l.Text != Far))
            .Check(62, "the bot got exactly the two near lines and no refusal", _ => _botLines.Count == 2 && _botRefusals == 0)
            .At(63, _ => _bot?.QueueFree(), "close the bot")
            .End(64);
    }

    private void Place(ScenarioScript s, int frame, float metres, string what) =>
        WaitRoutine(s, frame, () => string.Create(CultureInfo.InvariantCulture, $"place {_botId} {_at.X + metres} {_at.Y} {_at.Z}"),
            r => r == "ok placed", $"the server puts the bot {what} from the game's player");

    private static float F(string text) => float.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>
/// The chat's limits and commands in town, alone, on a town that takes lines of at most 120 characters: Tab can't pick party
/// without a party (party greyed out); Esc drops a typed line and lets the gate go; 300 typed characters stop at the town's
/// 120 and go through, so no line is lost as too long; with four more lines a sixth inside the rate window shows the
/// rate-limit line; an unknown <c>/</c> command shows its system line (commands have their own window, so the rate limit
/// doesn't stop it).
/// </summary>
public sealed class TownChatLimitsScenario : EnterWorldScenario
{
    private const int TownMax = 120;
    private static readonly string Long = string.Concat(Enumerable.Repeat("abcdefghij", 30));

    public override string Name => "town_chat_limits";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "cara", "Cara", 1, 0, config: $$"""{ "port": {port}, "store": "memory", "chat_max_chars": {{TownMax}} }""");
        EnterTown(s, 4);
        s.Tap(5, InputActions.Chat)
            .Tap(7, InputActions.ChatChannel)
            .Check(8, "Tab keeps nearby without a party, the party tab greyed out", ctx =>
                ChatBench.Window(ctx) is { IsOpen: true, Channel: ChatChannel.Nearby } w && w.PartyTab.TooltipText == ChatWindow.NotInPartyTip
                && w.PartyTab.Modulate != ChatWindow.PartyColor)
            .At(9, _ => ChatBench.Type("never sent"), "type a line")
            .At(11, _ => Input.ParseInputEvent(new InputEventKey { Pressed = true, Keycode = Key.Escape, PhysicalKeycode = Key.Escape }), "press Esc")
            .At(12, _ => Input.ParseInputEvent(new InputEventKey { Pressed = false, Keycode = Key.Escape, PhysicalKeycode = Key.Escape }), "release Esc")
            .Check(13, "Esc closed the chat without sending, the gate let go, the system menu not opened", ctx =>
                !ChatBench.Window(ctx).IsOpen && ChatBench.Window(ctx).Sent == 0 && !UiInputGate.IsHeld && !SystemMenu.IsOpenIn(ctx.Tree)
                && ChatBench.Window(ctx).InputLine.Text == "");
        s.WaitUntil(14, "the town's chat setup came", ctx => ChatBench.Window(ctx).MaxChars == TownMax, NetSeconds, setup: true)
            .Tap(14, InputActions.Chat)
            .At(15, _ => ChatBench.Type(Long), $"type {Long.Length} characters")
            .Check(16, "the input line stopped at the town's limit", ctx =>
            {
                ctx.Log($"typed {ChatBench.Window(ctx).InputLine.Text.Length} of {Long.Length}");
                return ChatBench.Window(ctx).InputLine.Text == Long[..TownMax];
            })
            .Tap(17, InputActions.Chat)
            .WaitUntil(18, "the capped line came back whole", ctx => ChatBench.Shows(ctx, ChatChannel.Nearby, "Cara", Long[..TownMax]), NetSeconds);
        for (var i = 2; i <= ChatLimits.DefaultMaxPerWindow; i++)
        {
            var line = $"line {i}";
            s.At(17 + i, ctx => ChatBench.Say(ctx, line), $"say line {i}");
        }
        s.WaitUntil(23, "the four lines came back", ctx => Enumerable.Range(2, 4).All(i => ChatBench.Shows(ctx, ChatChannel.Nearby, "Cara", $"line {i}")), NetSeconds)
            .At(24, ctx => ChatBench.Say(ctx, "line 6"), "say a sixth line inside the window")
            .WaitUntil(24, "the rate-limit line shows", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", ChatWindow.RefusalText(ChatRefusal.RateLimited)), NetSeconds)
            .Check(25, "the sixth line wasn't shown", ctx => !ChatBench.Shows(ctx, ChatChannel.Nearby, "Cara", "line 6"))
            .At(25, ctx => ChatBench.Say(ctx, "/dance now"), "send an unknown command")
            .WaitUntil(25, "the unknown command's system line shows", ctx =>
                ChatBench.Shows(ctx, ChatChannel.System, "", ChatRules.UnknownCommandText("dance")), NetSeconds)
            .At(26, ctx => ctx.Log($"lines: {ChatBench.Describe(ctx)}"), "log the lines")
            .Check(26, "no line was refused as too long", ctx => !ChatBench.Shows(ctx, ChatChannel.System, "", ChatWindow.RefusalText(ChatRefusal.TooLong)))
            .Screenshot(27, "limits")
            .End(27);
    }
}

/// <summary>
/// Opening a chest with a full bag in town: a 40-slot bag of single stones and one waiting chest of a helm. Open chest puts the full-bag
/// notice in the chat as a system line (not in the window's message), the chest line keeps the reason, and the chest stays
/// pending on the server. At the default 1152x648 the chat covers neither the inventory nor the skill window: its panel hides
/// while one is open and a new line shows in the strip under the window; closed, the panel is back.
/// </summary>
public sealed class TownChatFullBagNoticeScenario : EnterWorldScenario
{
    private const int Stacks = 40;

    public override string Name => "town_chat_full_bag_notice";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "fay", "Fay", 5, 0, extra: string.Join(",", Enumerable.Repeat($"{TownWindowBench.Stone}:1", Stacks)),
            chests: "gear.worn_helm:1");
        EnterTown(s, 4);
        s.At(5, ctx => InventoryBench.Window(ctx).Open(), "open the inventory window")
            .WaitUntil(5, "the window shows a full bag and the 1 waiting chest", ctx =>
                InventoryBench.Window(ctx).Shown is not null && TownWindowBench.Items.Inventory.FreeSlots == 0
                && InventoryBench.Window(ctx).ChestsLabel.Text == "Pending chests: 1", NetSeconds, setup: true)
            .At(6, ctx => SkillWindowBench.Press(InventoryBench.Window(ctx).OpenChestButton), "press Open chest")
            .WaitUntil(6, "the full-bag notice shows in the chat", ctx =>
                ChatBench.Shows(ctx, ChatChannel.System, "", InventoryWindow.FullBagNoticeText), NetSeconds)
            .Check(7, "the window's message doesn't repeat it", ctx => InventoryBench.Window(ctx).Message.Text == "")
            .Check(7, "the chest line keeps the reason and the chest still waits", ctx =>
                InventoryBench.Window(ctx).ChestsLabel.Text == $"Pending chests: 1 · none can be opened: {InventoryWindow.Refusal(Combat.Items.ItemRefusal.InventoryFull)}"
                && OwnRequests.ChestCount == 1)
            .At(7, ChatBench.RequireDefaultScreen, "the screen is the default 1152x648")
            .Check(7, "the chat covers none of the inventory window", ctx => ChatBench.ClearOf(ctx, InventoryBench.Window(ctx).Panel))
            .Check(7, "the chat's panel hides under the window and the notice shows in the strip below it", ctx =>
                ChatBench.Window(ctx) is { Covered: true } chat && !chat.Panel.IsVisibleInTree() && chat.NoticeStrip.IsVisibleInTree()
                && chat.NoticeStrip.Text == ChatWindow.Plain(new ChatLineMessage(ChatChannel.System, "", InventoryWindow.FullBagNoticeText)))
            .Screenshot(8, "full_bag_notice");
        WaitRoutine(s, 8, () => $"server_state {Hero}", r => TownWindowBench.Part(r, 3) == "1", "the server still holds the chest pending");
        s.At(9, ctx => InventoryBench.Window(ctx).Close(), "close the window")
            .Check(10, "with the window closed the chat's panel is back and the strip gone", ctx =>
                ChatBench.Window(ctx) is { Covered: false } chat && chat.Panel.IsVisibleInTree() && !chat.NoticeStrip.Visible)
            .At(10, ctx => SkillWindowBench.Window(ctx).Open(), "open the skill window")
            .Check(11, "the skill window opened", ctx => SkillWindowBench.Window(ctx).IsOpen)
            .At(11, ctx => ChatWindow.SystemLine(ctx.Tree, "a notice over the skill window"), "post a notice")
            .Check(12, "the chat covers none of the skill window", ctx => ChatBench.ClearOf(ctx, SkillWindowBench.Window(ctx).GetNode<Control>("Root/Panel")))
            .Check(12, "the chat's panel hides under the skill window and the notice shows in the strip", ctx =>
                ChatBench.Window(ctx) is { Covered: true } chat && !chat.Panel.IsVisibleInTree() && chat.NoticeStrip.IsVisibleInTree()
                && chat.NoticeStrip.Text == "[System] a notice over the skill window")
            .Screenshot(13, "skill_window_notice")
            .At(13, ctx => SkillWindowBench.Window(ctx).Close(), "close the skill window")
            .End(13);
    }
}

/// <summary>
/// Chat with no server (the debug test room): closed with no lines it draws nothing; the input line opens with the box and
/// takes the gate, and a sent line shows the no-connection system line instead of going anywhere; the gate lets go, and
/// the closed chat shows the line without the box.
/// </summary>
public sealed class ChatOfflineScenario : Scenario
{
    public override string Name => "chat_offline";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx => ChatWindow.ClearIn(ctx.Tree), "start from an empty chat")
        .Check(2, "closed with no lines, the chat draws no box and no log", ctx =>
            ChatBench.Window(ctx) is { IsOpen: false } w && !ChatBench.BoxDrawn(w) && !w.Log.Visible)
        .Screenshot(3, "closed_empty")
        .Tap(3, InputActions.Chat)
        .Check(4, "the chat opened with its box and log, and holds the gate", ctx =>
            ChatBench.Window(ctx) is { IsOpen: true } w && ChatBench.BoxDrawn(w) && w.Log.IsVisibleInTree() && UiInputGate.IsHeld)
        .At(5, _ => ChatBench.Type("hello"), "type a line")
        .Tap(7, InputActions.Chat)
        .Check(8, "the line wasn't sent: the no-connection line shows and the gate let go", ctx =>
            ChatBench.Window(ctx).Lines is [{ Channel: ChatChannel.System, Text: ChatWindow.NoConnectionText }] && !UiInputGate.IsHeld
            && ChatBench.Window(ctx).Sent == 0)
        .Check(8, "closed again, the line shows without the box", ctx =>
            ChatBench.Window(ctx) is { IsOpen: false } w && !ChatBench.BoxDrawn(w) && w.Log.IsVisibleInTree())
        .Screenshot(9, "closed_line")
        .End(9);
}

/// <summary>
/// A cleared run for a player already holding the most unopened chests: the results panel says none were given, and the chest
/// cap notice shows once in the chat as a system line, naming how many of this run's chests weren't given. In the dungeon the
/// chat's channel is party.
/// </summary>
public sealed class ChestCapNoticeScenario : Scenario
{
    private const int Last = 600;
    private readonly ChestRun _r = new();
    private int _refused = -1;

    public override string Name => "chest_cap_notice";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            ChatWindow.ClearIn(ctx.Tree);
            LootBench.NoDrops();
            var run = DungeonBench.Run(ctx);
            var items = GearBench.Items(ResultsBench.Player(run));
            if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) ScenarioContext.Fail("setup: no stone item");
            var pending = items.PendingChests;
            while (pending.Chests.Count < pending.Cap)
                if (pending.Add([new Combat.Loot.RewardChest([new Combat.Loot.LootDrop(LootBench.Stone, stone!.Rarity, 1)])]) != 1)
                    ScenarioContext.Fail("setup: a chest under the cap wasn't added");
            _r.Attach(ctx, run);
        }, "no kill drops, the pending chests at the cap, W held");
        for (var f = 1; f < Last; f++) s.At(f, ctx =>
        {
            _r.Step(ctx);
            if (_refused < 0 && _r.Run?.Chests?.ClaimedRefusedForCap(ResultsBench.Player(_r.Run).PlayerId) is { } refused && ChestRun.Results(_r.Run).IsOpen)
                _refused = refused;
        }, "run");
        s.Check(Last, "the claim refused this run's chests for the cap", ctx =>
            {
                ctx.Log($"refused for the cap: {_refused}; lines: {ChatBench.Describe(ctx)}");
                return _refused > 0;
            })
            .Check(Last, "the results panel says none were given", ctx => ChestRun.Results(_r.Run!).ChestsLabel.Text == "Reward chests: none, too many unopened chests")
            .Check(Last, "the chat shows the cap notice once, as a system line", ctx =>
                ChatBench.Window(ctx).Lines.Count(l => l is { Channel: ChatChannel.System, SenderName: "" } && l.Text == RunResultsPanel.ChestCapNoticeText(_refused)) == 1)
            .Check(Last, "in the dungeon the chat's channel is party", ctx => ChatBench.Window(ctx).Channel == ChatChannel.Party)
            .At(Last, ChatBench.RequireDefaultScreen, "the screen is the default 1152x648")
            .Check(Last, "the chat covers none of the results panel", ctx => ChatBench.ClearOf(ctx, ChestRun.Results(_r.Run!).Frame))
            .Check(Last, "the cap notice shows in the strip under the panel", ctx =>
                ChatBench.Window(ctx) is { Covered: true } chat && chat.NoticeStrip.IsVisibleInTree()
                && chat.NoticeStrip.Text == ChatWindow.Plain(new ChatLineMessage(ChatChannel.System, "", RunResultsPanel.ChestCapNoticeText(_refused))))
            .Screenshot(Last, "cap_notice")
            .Tap(Last + 1, InputActions.Chat)
            .Check(Last + 2, "Enter opened the chat over the results panel, its input line shown and clear of the panel", ctx =>
                ChatBench.Window(ctx) is { IsOpen: true } chat && chat.InputLine.IsVisibleInTree() && chat.InputLine.HasFocus()
                && ChatBench.ClearOf(ctx, ChestRun.Results(_r.Run!).Frame))
            .Check(Last + 2, "the cap notice still shows above the input line while typing", ctx => ChatBench.ShowsNewestOverInput(ctx))
            .At(Last + 2, _ => ChatBench.Type("gg"), "type gg")
            .Check(Last + 3, "the input line holds gg", ctx => ChatBench.Window(ctx).InputLine.Text == "gg")
            .Screenshot(Last + 4, "typing_over_results")
            .Tap(Last + 4, InputActions.Chat)
            .Check(Last + 5, "Enter closed the chat; its answer shows in the strip, still clear of the panel", ctx =>
                ChatBench.Window(ctx) is { IsOpen: false, Covered: true } chat && chat.NoticeStrip.IsVisibleInTree()
                && chat.NoticeStrip.Text == ChatWindow.Plain(new ChatLineMessage(ChatChannel.System, "", ChatWindow.NoConnectionText))
                && ChatBench.ClearOf(ctx, ChestRun.Results(_r.Run!).Frame))
            .At(Last + 5, _ => RunState.Leave(), "leave the run")
            .End(Last + 5);
    }
}

/// <summary>
/// An S run that gives 6 chests, so the results panel's chest list is at its tallest (5 rows shown): with four lines in the chat,
/// Enter opens it over the panel, and while typing the newest lines show above the input line without covering any of the panel.
/// </summary>
public sealed class ChatOverResultsWithChestsScenario : Scenario
{
    private const int Last = 600;
    private const int Chests = 6;
    private readonly ChestRun _r = new();

    public override string Name => "chat_over_results_with_chests";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            ChatWindow.ClearIn(ctx.Tree);
            LootBench.NoDrops();
            var run = DungeonBench.Run(ctx);
            run.UseGrades(run.Grades with { RewardS = run.Grades.RewardS with { Chests = Chests } });
            _r.Attach(ctx, run);
        }, "no kill drops, an S grade gives 6 chests, W held");
        for (var f = 1; f < Last; f++) s.At(f, ctx => _r.Step(ctx), "run");
        s.Check(Last, "the results panel is open with its 6 chests", ctx =>
                ChestRun.Results(_r.Run!) is { IsOpen: true } results && results.ShownChests.Count == Chests)
            .At(Last, ctx =>
            {
                for (var i = 1; i <= 4; i++) ChatWindow.SystemLine(ctx.Tree, $"line {i}");
            }, "four lines reach the chat")
            .At(Last, ChatBench.RequireDefaultScreen, "the screen is the default 1152x648")
            .Tap(Last + 1, InputActions.Chat)
            .Check(Last + 3, "Enter opened the chat over the results panel", ctx => ChatBench.Window(ctx) is { IsOpen: true } chat && chat.InputLine.HasFocus())
            .Check(Last + 3, "the chat covers none of the results panel", ctx => ChatBench.ClearOf(ctx, ChestRun.Results(_r.Run!).Frame))
            .Check(Last + 3, "the newest lines show above the input line", ctx => ChatBench.ShowsNewestOverInput(ctx))
            .Screenshot(Last + 4, "typing_over_results")
            .Tap(Last + 4, InputActions.SystemMenu)
            .Check(Last + 5, "Esc closed the chat", ctx => !ChatBench.Window(ctx).IsOpen)
            .Check(Last + 5, "the notice strip shows line 4, clear of the results panel", ctx =>
            {
                var strip = ChatBench.Window(ctx).NoticeStrip;
                ctx.Log($"strip text '{strip.Text}' shown {strip.IsVisibleInTree()}");
                return strip.Text.EndsWith("line 4", System.StringComparison.Ordinal) && strip.IsVisibleInTree()
                    && ChatBench.ClearOf(ctx, ChestRun.Results(_r.Run!).Frame);
            })
            .Screenshot(Last + 6, "strip_beside_results")
            .At(Last + 6, _ => RunState.Leave(), "leave the run")
            .End(Last + 6);
    }
}

/// <summary>
/// Dead with the revive panel open and four lines in the chat: Enter opens the chat over the panel, and while typing the newest
/// lines show above the input line, clear of the panel. Esc cancels; the player revives.
/// </summary>
public sealed class ChatOverRevivePanelScenario : Scenario
{
    private const int KillAt = 5;
    private const int ReviveAt = 60;
    private readonly LifeBench _b = new();
    private Hits.Hitbox? _kill;

    public override string Name => "chat_over_revive_panel";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static Control ReviveFrame(ScenarioContext ctx) =>
        LifeBench.Panel(ctx).TitleLabel.GetParent()?.GetParent() as PanelContainer ?? throw new ScenarioSetupError("no revive panel frame");

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            ChatWindow.ClearIn(ctx.Tree);
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _kill = LifeBench.Strike(ctx, "scenario_chat_kill", 100_000);
        }, "an empty chat, the player in the clear, a killing hit ready")
        .At(KillAt, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "kill the player")
        .Check(KillAt + 1, "dead: the revive panel is open and covers the chat", ctx =>
            LifeBench.Panel(ctx).IsOpen && ChatBench.Window(ctx).Covered)
        .At(KillAt + 2, ctx =>
        {
            for (var i = 1; i <= 4; i++) ChatWindow.SystemLine(ctx.Tree, $"line {i}");
        }, "four lines reach the chat")
        .Tap(KillAt + 3, InputActions.Chat)
        .At(KillAt + 5, ChatBench.RequireDefaultScreen, "the screen is the default 1152x648")
        .Check(KillAt + 5, "Enter opened the chat over the revive panel", ctx =>
            ChatBench.Window(ctx) is { IsOpen: true } chat && chat.InputLine.HasFocus() && LifeBench.Panel(ctx).IsOpen)
        .Check(KillAt + 5, "the newest lines show above the input line", ctx => ChatBench.ShowsNewestOverInput(ctx))
        .Check(KillAt + 5, "the chat covers none of the revive panel", ctx => ChatBench.ClearOf(ctx, ReviveFrame(ctx)))
        .Screenshot(KillAt + 6, "typing_over_revive")
        .Tap(KillAt + 6, InputActions.SystemMenu)
        .Check(KillAt + 7, "Esc closed the chat; the revive panel is still open", ctx =>
            !ChatBench.Window(ctx).IsOpen && LifeBench.Panel(ctx).IsOpen)
        .At(ReviveAt, LifeBench.PressRevive, "press Revive")
        .Check(ReviveAt + 1, "revived", ctx => LifeBench.Player(ctx).IsLiving && !LifeBench.Panel(ctx).IsOpen)
        .End(ReviveAt + 1);
}
#endif
