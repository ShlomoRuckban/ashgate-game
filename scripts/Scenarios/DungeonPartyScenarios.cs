#if DEBUG
using System;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Ashgate.UI;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the dungeon party scenarios: Ana (the game) and the bot Bo, a party, both in one dungeon process.</summary>
public abstract class DungeonPartyScenario : DungeonHandoffScenario
{
    private protected readonly PartyBot _bo = new("Bo");
    private protected DungeonHandoffMessage? _boHandoff;
    private protected long _anaTownId, _boTownId;

    /// <summary>Ana's and Bo's extra stored bag items (<c>Seed</c>'s form); none by default.</summary>
    protected virtual string AnaExtra => "-";
    protected virtual string BoExtra => "-";

    /// <summary>Ana's level as seeded.</summary>
    protected virtual int AnaLevel => 3;

    private protected static PartyHud Hud(ScenarioContext ctx) => StartBench.Hud(ctx);

    private protected static bool InDungeonScene(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene is DungeonRun { Online: true } && WorldEntry.InDungeon && PlayerController.Local is { } p && p.IsNodeReady()
        && !WorldTravel.Active(ctx.Tree);

    private protected static bool BackInTown(ScenarioContext ctx) => InTown(ctx) && WorldEntry.InTown && !WorldTravel.Active(ctx.Tree);

    private protected bool BoGot(ChatChannel channel, string sender, string text) => _bo.Lines.Any(l => l.Channel == channel && l.SenderName == sender && l.Text == text);

    private protected string DescribeAll(ScenarioContext ctx) =>
        $"Ana: party {Hud(ctx).View.State.PartyId} members [{string.Join(", ", Hud(ctx).View.State.Members.Select(m => $"{m.Name}#{m.Player}@{m.Place}"))}] "
        + $"stale {Hud(ctx).Stale} header '{Hud(ctx).Header.Text.Replace('\n', '|')}' rows [{string.Join(" | ", Hud(ctx).RowTexts)}]; "
        + $"Bo: party {_bo.View.State.PartyId} members [{string.Join(", ", _bo.View.State.Members.Select(m => $"{m.Name}#{m.Player}@{m.Place}"))}]";

    /// <summary>The dungeon's own reply line to a routine relayed by the town (the latest one), or null.</summary>
    private protected string? DungeonReply(string routine) =>
        Server!.Lines.LastOrDefault(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal) && l.Contains($"{DungeonRoutines.ReplyPrefix} {routine} ", StringComparison.Ordinal));

    /// <summary>
    /// Frames 0 to 16: Ana leads Bo, her chat on the party tab; both ready, and both are in the one dungeon process. With
    /// <paramref name="boJoins"/> false Bo's connection reaches the dungeon but holds its join, so the dungeon holds Ana alone.
    /// </summary>
    /// <summary>Steps on <paramref name="frame"/>, after the seeds and before Ana enters the town (her account's role, for one).</summary>
    protected virtual void BeforeEnter(ScenarioScript s, int frame)
    {
    }

    /// <summary>Steps on <paramref name="frame"/>, the first after Ana's game entered the dungeon, before Bo hops there.</summary>
    protected virtual void AnaEntered(ScenarioScript s, int frame)
    {
    }

    protected void SetUpPartyInDungeon(ScenarioScript s, bool boJoins = true)
    {
        // The game, link and dungeon ports picked as one distinct set: picked one at a time, two came out equal on CI.
        var ports = ServerProcess.FreeUdpPorts(3);
        var link = ports[1];
        DungeonPort = ports[2];
        SetUpAndLogIn(s, "ana", "Ana", AnaLevel, 0, extra: AnaExtra, port: ports[0], config: $$"""
            { "port": {port}, "store": "memory", "dungeons": true, "link_port": {{link}}, "dungeon_first_port": {{DungeonPort}},
              "dungeon_last_port": {{DungeonPort}}, "party_start_countdown_ticks": 240{{ExtraConfig}} }
            """);
        Seed(s, 3, "bo", _bo.Token, "Bo", 4, 0, id => _bo.Character = id, extra: BoExtra);
        s.At(3, _ => WorldTravel.FollowHandoffs = true, "Ana's game follows handoffs");
        BeforeEnter(s, 3);
        EnterTown(s, 4);
        s.At(5, ctx => _bo.Connect(ctx, Server!.Port), "connect Bo")
            .WaitUntil(5, "Bo is welcomed", _ => _bo.Connection!.Status == ConnectionStatus.Connected, NetSeconds, setup: true);
        Join(s, 6, () => _bo.Connection!, _bo.Token, () => _bo.Character);
        s.Check(6, "Bo joined the town", _ => _bo.Connection!.JoinResult is { Joined: true })
            .At(7, ctx => ChatBench.Say(ctx, "/invite Bo"), "Ana types /invite Bo")
            .WaitUntil(7, "Bo got Ana's invite", _ => _bo.HasInviteFrom(AnaId), NetSeconds, setup: true)
            .At(8, _ => _bo.Answer(AnaId, accept: true), "Bo accepts")
            .WaitUntil(8, "Ana and Bo are a party", ctx => Hud(ctx).View.State.Members.Count == 2 && _bo.View.State.Members.Count == 2, NetSeconds, setup: true)
            .At(9, ctx =>
            {
                _anaTownId = AnaId;
                _boTownId = _bo.Id;
                var chat = ChatBench.Window(ctx);
                chat.Open();
                chat.SwitchChannel();
                chat.Cancel();
                _bo.Connection!.MessageReceived += m =>
                {
                    if (m is DungeonHandoffMessage h) _boHandoff = h;
                };
            }, "note the town ids, put Ana's chat on the party tab, and watch Bo's connection for its handoff")
            .Check(9, "Ana's chat is on the party tab", ctx => ChatBench.Window(ctx).TownChannel == ChatChannel.Party)
            .Press(10, InputActions.MoveForward)
            .WaitUntil(10, "walking into the archway opened the ready check for Ana and Bo", ctx =>
                Hud(ctx).View.Start == StartView.ReadyCheck && _bo.View.Start == StartView.ReadyCheck, NetSeconds)
            .Release(11, InputActions.MoveForward)
            .At(12, ctx =>
            {
                LoginSteps.Press(Hud(ctx).ReadyButton);
                if (_bo.Connection?.SendPartyCommand(PartyCommand.Ready, _bo.View.StartId) is null) throw new ScenarioFailure("Bo couldn't answer");
            }, "Ana presses Ready and Bo answers Ready")
            .WaitUntil(12, "the countdown runs for both", ctx => Hud(ctx).View.Start == StartView.Countdown && _bo.View.Start == StartView.Countdown, NetSeconds)
            .WaitUntil(13, "Bo's connection was handed its dungeon", _ => _boHandoff is not null, BootSeconds)
            .WaitUntil(13, "Ana's game followed its handoff into the dungeon", InDungeonScene, NetSeconds);
        AnaEntered(s, 14);
        s.Check(14, "Bo's handoff names the town's address and the one dungeon port", _ => _boHandoff is { Address: "" } h && h.Port == DungeonPort)
            .At(14, _ => _bo.Connection!.Hop("127.0.0.1", _boHandoff!.Port), "Bo's connection hops to the dungeon")
            .WaitUntil(14, "the dungeon welcomed Bo", _ => _bo.Connection!.Status == ConnectionStatus.Connected, NetSeconds);
        if (boJoins)
            s.Check(15, "Bo's dungeon join is sent with his token", _ => _bo.Connection!.SendJoinDungeon(_bo.Character, _boHandoff!.Token))
                .WaitUntil(15, "the dungeon let Bo in", _ => _bo.Connection!.JoinResult is { Joined: true, CharacterName: "Bo" }, NetSeconds);
        WaitRoutine(s, 16, () => "instances", r =>
        {
            var parts = r.Split(' ');
            if (parts.Length != 3 || parts[1] != "1" || parts[2].Split(':') is not [var id, "Running", "None", var port] || port != $"{DungeonPort}") return false;
            InstanceId = long.Parse(id, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }, "the town runs one instance for the party");
        WaitRoutine(s, 16, () => $"dungeon_routine {InstanceId} players", r => r == "ok sent", "ask the dungeon who is in");
        s.WaitUntil(16, boJoins ? "both are in that one dungeon process" : "Ana is in that one dungeon process, Bo not yet", _ =>
            DungeonReply("players") is { } reply && reply.EndsWith($" players ok 1 {(boJoins ? 2 : 1)} 0", StringComparison.Ordinal), NetSeconds);
    }
}

/// <summary>
/// Ana (the game) leads Bo (a bot connection) and picks the chat's party tab. She walks into the archway; both press Ready, and
/// at the countdown's end both are handed the same dungeon process: her game follows on its own, Bo's connection hops there with
/// its token. In the dungeon her party frame stays, greyed as last seen in town, and party chat works both ways. The dungeon
/// sends Bo back first: his connection joins the town again under the town id he had, the town sends him the party with Ana
/// still in the dungeon. Then it sends Ana back: her game rejoins the town on its own under her old id, her frame shows the
/// party again, no longer greyed, both in town, and her chat is still on the party tab. The dungeon process exits once both
/// left, and a party line in town reaches Bo.
/// </summary>
public sealed class DungeonPartyHandoffScenario : DungeonPartyScenario
{
    private const string AnaLine = "ana in the dungeon";
    private const string BoLine = "bo in the dungeon";
    private const string HomeLine = "ana back home";

    public override string Name => "dungeon_party_handoff";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        s.At(17, ctx => ctx.Log(DescribeAll(ctx)), "log both views")
            .Check(17, "Ana's party frame stays in the dungeon, greyed as last seen in town, with Bo on it", ctx =>
                Hud(ctx).Frame.IsVisibleInTree() && Hud(ctx).Stale && Hud(ctx).Header.Text.EndsWith(PartyHud.StaleNote, StringComparison.Ordinal)
                && Hud(ctx).RowTexts.Count == 1 && Hud(ctx).RowTexts[0].StartsWith("Bo ", StringComparison.Ordinal))
            .At(18, ctx => ChatBench.Say(ctx, AnaLine), "Ana says a line in the dungeon")
            .WaitUntil(18, "Bo got it as a party line from Ana", _ => BoGot(ChatChannel.Party, "Ana", AnaLine), NetSeconds)
            .WaitUntil(18, "Ana's chat shows her own party line", ctx => ChatBench.Shows(ctx, ChatChannel.Party, "Ana", AnaLine), NetSeconds)
            .At(19, _ =>
            {
                if (_bo.Connection?.SendChat(ChatChannel.Nearby, BoLine) != true) throw new ScenarioFailure("Bo couldn't send");
            }, "Bo says a line in the dungeon (on nearby: a dungeon makes every line a party line)")
            .WaitUntil(19, "Ana's chat shows it as a party line from Bo", ctx => ChatBench.Shows(ctx, ChatChannel.Party, "Bo", BoLine), NetSeconds)
            .At(20, _ =>
            {
                if (_bo.Connection?.SendChat(ChatChannel.Party, "/invite Ana") != true) throw new ScenarioFailure("Bo couldn't send");
            }, "Bo types /invite Ana in the dungeon")
            .WaitUntil(20, "he is told that works only in town", _ => BoGot(ChatChannel.System, "", DungeonChat.TownOnlyText), NetSeconds);

        WaitRoutine(s, 21, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        s.WaitUntil(21, "the dungeon said goodbye to Bo: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds)
            .WaitUntil(21, "the town has Bo back", _ => Server!.LineWith($"character {_bo.Character} is the town's again (saved by the dungeon)") is not null, NetSeconds)
            .At(22, _ => _bo.Connection!.HopTo("127.0.0.1", Server!.Port), "Bo's connection hops back to the town")
            .WaitUntil(22, "the town welcomed Bo", _ => _bo.Connection!.Status == ConnectionStatus.Connected, NetSeconds);
        Join(s, 23, () => _bo.Connection!, _bo.Token, () => _bo.Character);
        s.Check(23, "Bo is in the town again under the id he had there", _ => _bo.Connection!.JoinResult is { Joined: true } r && r.PlayerId == _boTownId)
            .WaitUntil(23, "the town sent Bo the party: him in town, Ana still in the dungeon", _ =>
                _bo.View.State.Members.Select(m => (m.Player, m.Place)).SequenceEqual([(_anaTownId, MemberPlace.Dungeon), (_boTownId, MemberPlace.Town)]), NetSeconds);

        WaitRoutine(s, 24, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.WaitUntil(25, "Ana's game joined the town again on its own", BackInTown, NetSeconds)
            .Check(26, "under the id she had in town", _ => WorldEntry.PlayerId == _anaTownId)
            .WaitUntil(26, "her frame shows the party again, both in town, no longer greyed", ctx =>
                Hud(ctx).Frame.IsVisibleInTree() && !Hud(ctx).Stale && Hud(ctx).View.State.Members.Count == 2
                && Hud(ctx).View.State.Members.All(m => m.Place == MemberPlace.Town) && Hud(ctx).Header.Text == PartyHud.HeaderText(2, true), NetSeconds)
            .At(27, ctx => ctx.Log(DescribeAll(ctx)), "log both views")
            .Check(27, "Ana's chat is still on the party tab", ctx => ChatBench.Window(ctx).TownChannel == ChatChannel.Party && ChatBench.Window(ctx).Channel == ChatChannel.Party);
        WaitInstanceEnded(s, 28);
        s.At(29, ctx => ChatBench.Say(ctx, HomeLine), "Ana says a line back in town")
            .WaitUntil(29, "Bo got it as a party line", _ => BoGot(ChatChannel.Party, "Ana", HomeLine), NetSeconds)
            .At(30, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(31);
    }
}

/// <summary>
/// Ana (the game) and Bo (a bot connection), a party, both reach the one dungeon process; the dungeon sends Ana back first. With
/// Ana in town and Bo still in the dungeon, party lines cross over the control link: Ana's line from town reaches Bo as a party
/// line from her, and Bo's line from the dungeon reaches Ana's game as a party line from him, each once. Then Bo goes back too
/// and the dungeon process exits cleanly.
/// </summary>
public sealed class DungeonPartyLinesAcrossScenario : DungeonPartyScenario
{
    private const string FromTown = "ana from the town";
    private const string FromDungeon = "bo from the dungeon";

    public override string Name => "dungeon_party_lines_across";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        WaitRoutine(s, 17, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.WaitUntil(18, "Ana's game joined the town again on its own", BackInTown, NetSeconds)
            .Check(19, "under the id she had in town", _ => WorldEntry.PlayerId == _anaTownId)
            .WaitUntil(19, "her frame shows Bo still in the dungeon", ctx =>
                Hud(ctx).View.State.Members.Select(m => (m.Player, m.Place)).SequenceEqual([(_anaTownId, MemberPlace.Town), (_boTownId, MemberPlace.Dungeon)]), NetSeconds)
            .At(20, ctx => ctx.Log(DescribeAll(ctx)), "log both views")
            .Check(20, "Ana's chat is on the party tab in town", ctx => ChatBench.Window(ctx).Channel == ChatChannel.Party)
            .At(21, ctx => ChatBench.Say(ctx, FromTown), "Ana says a party line in town")
            .WaitUntil(21, "Bo, in the dungeon, got it as a party line from Ana", _ => BoGot(ChatChannel.Party, "Ana", FromTown), NetSeconds)
            .WaitUntil(21, "Ana's chat shows her own line", ctx => ChatBench.Shows(ctx, ChatChannel.Party, "Ana", FromTown), NetSeconds)
            .At(22, _ => _bo.Say(FromDungeon), "Bo says a line in the dungeon")
            .WaitUntil(22, "Ana's chat, in town, shows it as a party line from Bo", ctx => ChatBench.Shows(ctx, ChatChannel.Party, "Bo", FromDungeon), NetSeconds)
            .WaitUntil(22, "Bo's own line came back to him from the dungeon", _ => BoGot(ChatChannel.Party, "Bo", FromDungeon), NetSeconds)
            .Check(23, "each line arrived once on each side", ctx =>
            {
                ctx.Log($"Ana: {ChatBench.Describe(ctx)}; Bo: {string.Join(" | ", _bo.Lines.Select(l => $"{l.Channel} {l.SenderName}: {l.Text}"))}");
                return ChatBench.Window(ctx).Lines.Count(l => l.Text == FromTown) == 1 && ChatBench.Window(ctx).Lines.Count(l => l.Text == FromDungeon) == 1
                    && _bo.Lines.Count(l => l.Text == FromTown) == 1 && _bo.Lines.Count(l => l.Text == FromDungeon) == 1;
            });

        WaitRoutine(s, 24, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        s.WaitUntil(24, "the dungeon said goodbye to Bo: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds);
        WaitInstanceEnded(s, 25);
        s.At(26, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(27);
    }
}
#endif
