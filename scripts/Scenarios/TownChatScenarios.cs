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
/// The chat's limits and commands in town, alone: Tab can't pick party without a party (party greyed out); Esc drops a typed
/// line and lets the gate go; five lines go through and a sixth inside the rate window shows the rate-limit line; an unknown
/// <c>/</c> command shows its system line (commands have their own window, so the rate limit doesn't stop it).
/// </summary>
public sealed class TownChatLimitsScenario : EnterWorldScenario
{
    public override string Name => "town_chat_limits";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "cara", "Cara", 1, 0);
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
        for (var i = 1; i <= ChatLimits.DefaultMaxPerWindow; i++)
        {
            var line = $"line {i}";
            s.At(13 + i, ctx => ChatBench.Say(ctx, line), $"say line {i}");
        }
        s.WaitUntil(19, "the five lines came back", ctx => Enumerable.Range(1, 5).All(i => ChatBench.Shows(ctx, ChatChannel.Nearby, "Cara", $"line {i}")), NetSeconds)
            .At(20, ctx => ChatBench.Say(ctx, "line 6"), "say a sixth line inside the window")
            .WaitUntil(20, "the rate-limit line shows", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", ChatWindow.RefusalText(ChatRefusal.RateLimited)), NetSeconds)
            .Check(21, "the sixth line wasn't shown", ctx => !ChatBench.Shows(ctx, ChatChannel.Nearby, "Cara", "line 6"))
            .At(21, ctx => ChatBench.Say(ctx, "/dance now"), "send an unknown command")
            .WaitUntil(21, "the unknown command's system line shows", ctx =>
                ChatBench.Shows(ctx, ChatChannel.System, "", ChatRules.UnknownCommandText("dance")), NetSeconds)
            .At(22, ctx => ctx.Log($"lines: {ChatBench.Describe(ctx)}"), "log the lines")
            .Screenshot(23, "limits")
            .End(23);
    }
}

/// <summary>
/// Opening a chest with a full bag in town: a 40-slot bag of single stones and one waiting chest of a helm. Open chest puts the full-bag
/// notice in the chat as a system line (not in the window's message), the chest line keeps the reason, and the chest stays
/// pending on the server.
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
            .Screenshot(8, "full_bag_notice");
        WaitRoutine(s, 8, () => $"server_state {Hero}", r => TownWindowBench.Part(r, 3) == "1", "the server still holds the chest pending");
        s.At(9, ctx => InventoryBench.Window(ctx).Close(), "close the window")
            .End(9);
    }
}

/// <summary>
/// Chat with no server (the debug test room): the input line opens and takes the gate, and a sent line shows the
/// no-connection system line instead of going anywhere; the gate lets go.
/// </summary>
public sealed class ChatOfflineScenario : Scenario
{
    public override string Name => "chat_offline";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx => ChatWindow.ClearIn(ctx.Tree), "start from an empty chat")
        .Tap(2, InputActions.Chat)
        .Check(3, "the chat opened and holds the gate", ctx => ChatBench.Window(ctx).IsOpen && UiInputGate.IsHeld)
        .At(4, _ => ChatBench.Type("hello"), "type a line")
        .Tap(6, InputActions.Chat)
        .Check(7, "the line wasn't sent: the no-connection line shows and the gate let go", ctx =>
            ChatBench.Window(ctx).Lines is [{ Channel: ChatChannel.System, Text: ChatWindow.NoConnectionText }] && !UiInputGate.IsHeld
            && ChatBench.Window(ctx).Sent == 0)
        .End(8);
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
            .Screenshot(Last, "cap_notice")
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }
}
#endif
