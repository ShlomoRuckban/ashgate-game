#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Controls;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the dungeon start scenarios: walking the game's player into the archway and the server's view of it.</summary>
internal static class StartBench
{
    /// <summary>The archway's trigger along the town's Z axis, as authored in Town.tscn (the server reads the same box).</summary>
    public const float TriggerMinZ = 13.4f, TriggerMaxZ = 15.0f;

    public static PartyHud Hud(ScenarioContext ctx) => PartyHud.In(ctx.Tree) ?? throw new ScenarioSetupError("no party HUD autoload");

    /// <summary>A "pose" routine reply whose Z is inside the archway's trigger.</summary>
    public static bool InArchway(string reply) =>
        reply.Split(' ') is ["ok", _, _, var z, ..] && float.TryParse(z, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
        && v >= TriggerMinZ && v <= TriggerMaxZ;

    public static string DescribeStart(ScenarioContext ctx)
    {
        var hud = Hud(ctx);
        return $"start {hud.View.Start} id {hud.View.StartId} countdown {hud.View.CountdownTicks} opened {hud.View.ReadyChecksOpened}; panel "
            + $"{hud.ReadyPanel.IsVisibleInTree()} '{hud.ReadyMembers.Text.Replace('\n', '|')}' '{hud.ReadyStatus.Text}'";
    }
}

/// <summary>
/// Ana leads Bo and walks into the dungeon's archway: the ready check opens for both, the game shows its panel (title, both
/// members waiting, Ready and Not now, no input gate) and both players are frozen for the start. Bo says not now: the check
/// ends for both, the chat says who, the freeze ends and the party stays. Ana goes on standing in the archway for 3 s, past
/// the town's 1 s cooldown: no second check opens for anyone, and the server still has her inside the trigger.
/// </summary>
public sealed class TownReadyCheckNotNowScenario : TownPartyScenario
{
    private const int CooldownTicks = 60;
    private const ulong StandMs = 3000;
    private ulong _standFrom;

    public override string Name => "town_ready_check_not_now";

    public override void Build(ScenarioScript s)
    {
        SetUp(s, config: $$"""{ "port": {port}, "store": "memory", "party_ready_check_cooldown_ticks": {{CooldownTicks}} }""");
        s.At(11, ctx => ChatBench.Say(ctx, "/invite Bo"), "Ana types /invite Bo")
            .WaitUntil(11, "Bo got Ana's invite", _ => Bo.HasInviteFrom(AnaId), NetSeconds, setup: true)
            .At(12, _ => Bo.Answer(AnaId, accept: true), "Bo accepts")
            .WaitUntil(12, "Ana and Bo are a party", ctx => Hud(ctx).View.State.Members.Count == 2 && Bo.View.State.Members.Count == 2, NetSeconds, setup: true)
            .Check(13, "no ready check yet", ctx => Hud(ctx).View.Start == StartView.None && !Hud(ctx).ReadyPanel.IsVisibleInTree())
            .Press(14, InputActions.MoveForward)
            .WaitUntil(15, "walking into the archway opened the ready check for Ana and Bo", ctx =>
                Hud(ctx).View.Start == StartView.ReadyCheck && Bo.View.Start == StartView.ReadyCheck, NetSeconds)
            .Release(16, InputActions.MoveForward);
        WaitRoutine(s, 17, () => $"pose {AnaId}", StartBench.InArchway, "the server has Ana inside the archway's trigger");
        s.At(18, ctx => ctx.Log(StartBench.DescribeStart(ctx)), "log the start")
            .Check(18, "the game's panel shows the check: both waiting, Ready and Not now, no input gate", ctx =>
            {
                var hud = Hud(ctx);
                return hud.ReadyPanel.IsVisibleInTree() && hud.ReadyButton.IsVisibleInTree() && !hud.ReadyButton.Disabled
                    && hud.NotNowButton.IsVisibleInTree() && !UiInputGate.IsHeld && hud.ReadyStatus.Text == PartyHud.ReadyHint
                    && hud.ReadyMembers.Text == $"{PartyText.MemberAnswer("You", false)}\n{PartyText.MemberAnswer("Bo", false)}";
            })
            .Check(18, "the chat says Ana opened it, and Bo was told who", ctx =>
                ShowsSystem(ctx, "You opened the dungeon's ready check.") && Bo.Notices.Contains("Ana opened the dungeon's ready check."))
            .Screenshot(19, "ready_check");
        WaitRoutine(s, 19, () => $"freeze {AnaId}", r => r == "ok DungeonStart", "the town froze Ana for the start");
        WaitRoutine(s, 19, () => $"freeze {Bo.Id}", r => r == "ok DungeonStart", "the town froze Bo for the start");

        s.At(20, _ =>
            {
                if (Bo.Connection?.SendPartyCommand(PartyCommand.NotNow, Bo.View.StartId) is null) throw new ScenarioFailure("Bo couldn't answer");
            }, "Bo says not now")
            .WaitUntil(20, "the check ended for Ana and Bo", ctx => Hud(ctx).View.Start == StartView.None && Bo.View.Start == StartView.None, NetSeconds)
            .WaitUntil(21, "the game's chat says Bo said not now", ctx => ShowsSystem(ctx, "Bo said not now. The dungeon start is cancelled."), NetSeconds)
            .Check(22, "the panel went and the party stayed", ctx =>
                !Hud(ctx).ReadyPanel.IsVisibleInTree() && Ids(Hud(ctx).View).SequenceEqual([AnaId, Bo.Id]) && Ids(Bo.View).SequenceEqual([AnaId, Bo.Id]))
            .Screenshot(23, "after_not_now");
        WaitRoutine(s, 23, () => $"freeze {AnaId}", r => r == "ok None", "Ana's freeze ended");
        WaitRoutine(s, 23, () => $"freeze {Bo.Id}", r => r == "ok None", "Bo's freeze ended");

        // The server ticks in real time while the game runs faster, so the standing is timed on the real clock: the server checks
        // every report meanwhile, and only an entry may open a check.
        s.At(24, _ => _standFrom = Time.GetTicksMsec(), "note when the standing began")
            .WaitUntil(24, $"{StandMs} ms of real time standing in the trigger, past the {CooldownTicks}-tick cooldown",
                _ => Time.GetTicksMsec() - _standFrom >= StandMs, NetSeconds)
            .Check(25, "no second check opened for Ana or Bo, and no refusal was shown", ctx =>
            {
                ctx.Log(StartBench.DescribeStart(ctx));
                return Hud(ctx).View is { Start: StartView.None, ReadyChecksOpened: 1 } && Bo.View is { Start: StartView.None, ReadyChecksOpened: 1 }
                    && !ShowsSystem(ctx, PartyText.Refusal(PartyRefusal.ReadyCheckCooldown));
            });
        WaitRoutine(s, 26, () => $"pose {AnaId}", StartBench.InArchway, "the server still has Ana inside the trigger");
        CloseBots(s, 27);
        s.End(28);
    }
}

/// <summary>
/// Ana, alone with 5 Enhancement Stones, walks into the archway and presses Ready: the countdown runs and the panel counts it
/// down. Splitting the stones during it is refused with the freeze's reason and changes nothing; the server then grants her
/// 5 EXP, not saved yet. At the countdown's end the launch saves her character (the store then holds the 5 EXP and the single
/// stack of 5), and with no dungeon server yet the start is cancelled with its reason. Afterwards the split goes through.
/// </summary>
public sealed class TownReadyCountdownSplitScenario : EnterWorldScenario
{
    private const int Exp = 5;
    private string _stoneName = "";

    public override string Name => "town_ready_countdown_split";

    private static long AnaId => WorldEntry.PlayerId;

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5",
            config: """{ "port": {port}, "store": "memory", "party_start_countdown_ticks": 600, "save_change_interval_ticks": 36000 }""");
        EnterTown(s, 4);
        s.Press(6, InputActions.MoveForward)
            .WaitUntil(7, "walking into the archway opened Ana's ready check", ctx => StartBench.Hud(ctx).View.Start == StartView.ReadyCheck, NetSeconds)
            .Release(8, InputActions.MoveForward)
            .Check(9, "the panel shows Ana alone, waiting", ctx =>
                StartBench.Hud(ctx).ReadyPanel.IsVisibleInTree() && StartBench.Hud(ctx).ReadyMembers.Text == PartyText.MemberAnswer("You", false))
            .At(9, ctx => LoginSteps.Press(StartBench.Hud(ctx).ReadyButton), "Ana presses Ready")
            .WaitUntil(9, "the countdown runs", ctx => StartBench.Hud(ctx).View.Start == StartView.Countdown, NetSeconds)
            .Check(10, "the panel counts down, with Not now and no Ready", ctx =>
            {
                var hud = StartBench.Hud(ctx);
                ctx.Log(StartBench.DescribeStart(ctx));
                return hud.ReadyStatus.Text.StartsWith("Starting in ", StringComparison.Ordinal) && !hud.ReadyButton.IsVisibleInTree()
                    && hud.NotNowButton.IsVisibleInTree() && hud.ReadyMembers.Text == PartyText.MemberAnswer("You", true);
            })
            .Check(10, "the chat says everyone is ready", ctx => ChatBench.Shows(ctx, Online.Chat.ChatChannel.System, "", "Everyone is ready. The dungeon starts after the countdown."))
            .Screenshot(11, "countdown")
            .At(11, ctx =>
            {
                _stoneName = TownWindowBench.NameOf(TownWindowBench.Stone);
                InventoryBench.Window(ctx).Open();
            }, "open the inventory window")
            .At(12, ctx =>
            {
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Stone));
                InventoryBench.Window(ctx).SetCount(2);
                InventoryBench.Window(ctx).SplitSelected();
            }, "select the stones and split 2 off")
            .WaitUntil(12, "the town answered the split", ctx =>
                InventoryBench.Window(ctx).Message.Text is { Length: > 0 } text && text != RequestText.WaitingText, NetSeconds)
            .At(13, ctx => ctx.Log($"window: '{InventoryBench.Window(ctx).Message.Text}'"), "log the window's message")
            .Check(13, "the window shows the town's refusal: the dungeon is starting", ctx =>
                InventoryBench.Window(ctx).Message.Text == $"{_stoneName} can't be split: {RequestText.Server(RequestRefusal.PlayerFrozen, FreezeReason.DungeonStart)}.")
            .Check(13, "the bag still holds one stack of 5", _ =>
                TownWindowBench.Items.Inventory.Slots.Count(i => i?.DefinitionId == TownWindowBench.Stone) == 1 && TownWindowBench.Items.Inventory.CountOf(TownWindowBench.Stone) == 5)
            .Screenshot(14, "split_refused")
            .At(14, ctx => InventoryBench.Window(ctx).Close(), "close the window");
        // A server grant while frozen (requests are refused, not the server's own changes): the launch save must write it.
        WaitRoutine(s, 14, () => $"add_exp {Hero} {Exp}", r => r.StartsWith("ok ", StringComparison.Ordinal), $"Ana gains {Exp} EXP during the countdown");
        WaitRoutine(s, 14, () => $"store {Hero}", r => r.Split(' ') is ["ok", _, "5", "0", "1"], "the store holds no EXP yet, and one stack");
        s.Check(15, "the countdown still runs", ctx => StartBench.Hud(ctx).View.Start == StartView.Countdown)
            .WaitUntil(15, "the launch began, then the start was cancelled: no dungeon could be started", ctx =>
                ChatBench.Shows(ctx, Online.Chat.ChatChannel.System, "", "The dungeon start is cancelled: no dungeon could be started. Try again later."), NetSeconds)
            .Check(16, "the panel went", ctx => StartBench.Hud(ctx).View.Start == StartView.None && !StartBench.Hud(ctx).ReadyPanel.IsVisibleInTree());
        WaitRoutine(s, 16, () => $"store {Hero}", r => r.Split(' ') is ["ok", _, "5", var xp, "1"] && xp == $"{Exp}", "the launch saved the 5 EXP and the one stack");
        WaitRoutine(s, 16, () => $"stored_state {Hero}", r => TownWindowBench.Stones(r) == 5, "the store holds the 5 stones");
        WaitRoutine(s, 16, () => $"freeze {AnaId}", r => r == "ok None", "Ana's freeze ended");
        s.At(17, ctx =>
            {
                InventoryBench.Window(ctx).Open();
                TownWindowBench.SelectBag(ctx, TownWindowBench.IdOf(TownWindowBench.Stone));
                InventoryBench.Window(ctx).SetCount(2);
                InventoryBench.Window(ctx).SplitSelected();
            }, "split 2 off again")
            .WaitUntil(17, "the split went through", _ => TownWindowBench.Items.Inventory.Slots.Count(i => i?.DefinitionId == TownWindowBench.Stone) == 2, NetSeconds)
            .At(18, ctx => InventoryBench.Window(ctx).Close(), "close the window")
            .End(19);
    }
}

/// <summary>
/// Ana leads Bo; both are ready and the countdown runs. Bo's connection closes: Ana hears the start cancelled for Bo's
/// disconnect before she hears her party ended (Bo was its last other member), her freeze ends and she is in no party.
/// </summary>
public sealed class TownReadyCountdownDisconnectScenario : TownPartyScenario
{
    private readonly List<PartyNoticeMessage> _notices = [];
    private Action<IMessage>? _watch;

    public override string Name => "town_ready_countdown_disconnect";

    public override void Build(ScenarioScript s)
    {
        SetUp(s, config: """{ "port": {port}, "store": "memory", "party_start_countdown_ticks": 1800 }""");
        s.At(11, ctx => ChatBench.Say(ctx, "/invite Bo"), "Ana types /invite Bo")
            .WaitUntil(11, "Bo got Ana's invite", _ => Bo.HasInviteFrom(AnaId), NetSeconds, setup: true)
            .At(12, _ => Bo.Answer(AnaId, accept: true), "Bo accepts")
            .WaitUntil(12, "Ana and Bo are a party", ctx => Hud(ctx).View.State.Members.Count == 2 && Bo.View.State.Members.Count == 2, NetSeconds, setup: true)
            .Press(13, InputActions.MoveForward)
            .WaitUntil(14, "the ready check opened for both", ctx => Hud(ctx).View.Start == StartView.ReadyCheck && Bo.View.Start == StartView.ReadyCheck, NetSeconds)
            .Release(15, InputActions.MoveForward)
            .At(16, ctx =>
            {
                LoginSteps.Press(Hud(ctx).ReadyButton);
                if (Bo.Connection?.SendPartyCommand(PartyCommand.Ready, Bo.View.StartId) is null) throw new ScenarioFailure("Bo couldn't answer");
            }, "Ana presses Ready and Bo answers ready")
            .WaitUntil(16, "the countdown runs for both", ctx => Hud(ctx).View.Start == StartView.Countdown && Bo.View.Start == StartView.Countdown, NetSeconds)
            .Screenshot(17, "countdown_both")
            .At(17, ctx =>
            {
                _watch = m =>
                {
                    if (m is PartyNoticeMessage n) _notices.Add(n);
                };
                Connection(ctx).MessageReceived += _watch;
                Bo.Connection!.QueueFree();
            }, "Bo's connection closes")
            .WaitUntil(17, "Ana is in no party and the start ended", ctx => !Hud(ctx).View.InParty && Hud(ctx).View.Start == StartView.None, NetSeconds)
            .At(18, ctx =>
            {
                Connection(ctx).MessageReceived -= _watch;
                ctx.Log($"notices: {string.Join(", ", _notices.Select(n => $"{n.Event}/{n.Reason}/{n.PlayerName}"))}");
            }, "log Ana's notices")
            .Check(18, "Ana heard the start cancelled for Bo's disconnect, then her party ended", _ =>
                _notices.Select(n => (n.Event, n.Reason, n.PlayerName)).SequenceEqual(
                [
                    (PartyEventKind.StartCancelled, PartyReason.Disconnected, "Bo"),
                    (PartyEventKind.Dissolved, PartyReason.None, "Ana"),
                ]))
            .Check(18, "the chat says why", ctx => ShowsSystem(ctx, "The dungeon start is cancelled: Bo disconnected."))
            .Screenshot(19, "after_disconnect");
        WaitRoutine(s, 19, () => $"freeze {AnaId}", r => r == "ok None", "Ana's freeze ended");
        CloseBots(s, 20);
        s.End(21);
    }
}

/// <summary>
/// Ana, alone, walks into the archway and the town freezes her for the start. A second connection of her account joins as Ana
/// while the check is open: the town takes the lease over for it, and since the old connection ended the start is cancelled as a
/// disconnect would cancel it. Within 2 s Ana's freeze is over and the new connection was told the start was cancelled.
/// </summary>
public sealed class TownStartSoloReplacedJoinScenario : EnterWorldScenario
{
    private const double WithinSeconds = 2;
    private readonly List<PartyNoticeMessage> _notices = [];
    private ClientConnection? _twin;
    private long _ana;

    public override string Name => "town_start_solo_replaced_join";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "ana", "Ana", 3, 0);
        EnterTown(s, 4);
        s.Press(6, InputActions.MoveForward)
            .WaitUntil(7, "walking into the archway opened Ana's ready check", ctx => StartBench.Hud(ctx).View.Start == StartView.ReadyCheck, NetSeconds)
            .Release(8, InputActions.MoveForward)
            .At(8, _ => _ana = WorldEntry.PlayerId, "note Ana's player id");
        WaitRoutine(s, 9, () => $"freeze {_ana}", r => r == "ok DungeonStart", "the town froze Ana for the start");
        // Under the root, as the party bots: the game's scene changes when the town sends the first connection back.
        s.At(10, ctx =>
            {
                _twin = new ClientConnection { Name = "AnaTwin" };
                ctx.Tree.Root.AddChild(_twin);
                _twin.MessageReceived += m =>
                {
                    if (m is PartyNoticeMessage n) _notices.Add(n);
                };
                _twin.ConnectTo("127.0.0.1", Server!.Port);
            }, "connect a second connection of Ana's account")
            .WaitUntil(10, "the second connection is welcomed", _ => _twin!.Status == ConnectionStatus.Connected, NetSeconds, setup: true);
        Join(s, 11, () => _twin!, FakeAccountService.TokenOf("ana"), () => Hero);
        s.Check(11, "the second connection joined as Ana on her lease", _ => _twin!.JoinResult is { Joined: true } r && r.PlayerId == _ana)
            .WaitUntil(12, $"within {WithinSeconds} s the new connection was told the start was cancelled", _ =>
                _notices.Any(n => n.Event == PartyEventKind.StartCancelled), WithinSeconds);
        WaitRoutine(s, 12, () => $"freeze {_ana}", r => r == "ok None", "Ana's freeze ended", WithinSeconds);
        s.At(13, ctx => ctx.Log($"notices: {string.Join(", ", _notices.Select(n => $"{n.Event}/{n.Reason}/{n.PlayerName}"))}"), "log the new connection's notices")
            .Check(13, "the cancel names Ana's disconnect", _ =>
                _notices.Single(n => n.Event == PartyEventKind.StartCancelled) is { Reason: PartyReason.Disconnected } n && n.Player == _ana)
            .At(14, _ => _twin?.QueueFree(), "close the second connection")
            .End(15);
    }
}
#endif
