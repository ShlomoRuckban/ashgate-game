#if DEBUG
using System;
using System.Linq;
using Ashgate.Controls;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Ashgate.Testing;
using Ashgate.UI;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the leave scenarios: the system menu, and the dungeon's own log lines.</summary>
public abstract class DungeonLeaveScenario : DungeonPartyScenario
{
    private protected static SystemMenu Menu(ScenarioContext ctx) => SystemMenuScenario.Menu(ctx);

    private protected const string RemovedText = "You were removed from the party.";

    /// <summary>The dungeon process logged a line holding <paramref name="text"/> (its lines are copied into the town's log).</summary>
    /// <remarks>Those lines pass two stdout pipes and can trail the network goodbye, so wait for them rather than check on a frame.</remarks>
    private protected bool DungeonLogged(string text) =>
        Server!.Lines.Any(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal) && l.Contains(text, StringComparison.Ordinal));

    /// <summary>Asks the dungeon who is in, and waits for its reply to be <paramref name="players"/> players with none leaving.</summary>
    private protected void WaitPlayersIn(ScenarioScript s, int frame, int players)
    {
        var before = 0;
        s.At(frame, _ => before = Server!.CountLinesWith($"{DungeonRoutines.ReplyPrefix} players "), "count the dungeon's replies so far");
        WaitRoutine(s, frame, () => $"dungeon_routine {InstanceId} players", r => r == "ok sent", "ask the dungeon who is in");
        s.WaitUntil(frame, $"the dungeon holds {players} player(s), none leaving", _ =>
            Server!.CountLinesWith($"{DungeonRoutines.ReplyPrefix} players ") > before
            && DungeonReply("players") is { } reply && reply.EndsWith($" players ok 1 {players} 0", StringComparison.Ordinal), NetSeconds);
    }

    /// <summary>Ana opens the system menu with its key on <paramref name="frame"/>; it shows Leave run in the dungeon.</summary>
    private protected static void OpenMenuWithLeaveRun(ScenarioScript s, int frame) =>
        s.Tap(frame, InputActions.SystemMenu)
            .Check(frame + 1, "the system menu is open and shows Leave run and Log out", ctx =>
                Menu(ctx) is { IsOpen: true } menu && menu.LeaveRunButton.IsVisibleInTree() && menu.LogoutButton.IsVisibleInTree());
}

/// <summary>
/// Ana (the game) and Bo (a bot connection), a party, both reach the one dungeon process. In the dungeon Ana opens the system menu,
/// which shows Leave run, and presses it while the store holds every write: her chat says she is returning to town and the menu,
/// opened again, shows Leave run disabled, with her still in the dungeon. Once the writes go through the dungeon has saved her and
/// says goodbye (returned to town). While the town holds her join check on the way back, the menu still shows Leave run disabled
/// and pressing it sends nothing. Her game then joins the town again on its own under her old id (her chat said "Returning to
/// town..." once), still leading the party, with
/// Bo shown in the dungeon. Bo stays in the run, connected, and the dungeon holds him alone. Back in town Ana types
/// <c>/remove Bo</c>: the town tells the dungeon, Bo is told he was removed, the dungeon sends him back to town too, the party
/// ends, and the dungeon exits cleanly once both left.
/// </summary>
public sealed class DungeonLeaveRunScenario : DungeonLeaveScenario
{
    public override string Name => "dungeon_leave_run";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        OpenMenuWithLeaveRun(s, 17);
        WaitRoutine(s, 18, () => "hold_writes", r => r == "ok holding", "the store holds every write, so Ana's save waits");
        s.Screenshot(19, "menu_leave_run")
            .At(19, ctx => LoginSteps.Press(Menu(ctx).LeaveRunButton), "Ana presses Leave run")
            .Check(19, "the menu closed", ctx => !Menu(ctx).IsOpen)
            .Check(20, "her chat says she is returning to town", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", WorldTravel.ToTownText))
            .At(20, ctx => Menu(ctx).Open(), "open the system menu again")
            .Check(20, "it shows Leave run disabled", ctx => Menu(ctx).IsOpen && Menu(ctx).LeaveRunButton.Visible && Menu(ctx).LeaveRunButton.Disabled)
            .At(20, ctx => Menu(ctx).Close(), "close it")
            .Check(20, "Ana is still in the dungeon while her save waits", InDungeonScene);
        WaitRoutine(s, 21, () => "hold_checks", r => r == "ok holding", "the town holds join checks, so her way back waits at the town's join");
        WaitRoutine(s, 21, () => "release_writes", r => r == "ok released", "let the writes go through");
        s.WaitUntil(21, "the dungeon said goodbye and her game, travelling back, is connected to the town and waits for its join", ctx =>
                WorldTravel.In(ctx.Tree) is { Leg: TravelLeg.ToTown } && WorldEntry.Connection(ctx.Tree) is { Status: ConnectionStatus.Connected, JoinResult: null }
                && WorldEntry.InDungeon, NetSeconds)
            .At(21, ctx => Menu(ctx).Open(), "open the system menu during the trip")
            .Check(21, "it shows Leave run disabled", ctx => Menu(ctx).IsOpen && Menu(ctx).LeaveRunButton.Visible && Menu(ctx).LeaveRunButton.Disabled)
            .At(21, ctx => LoginSteps.Press(Menu(ctx).LeaveRunButton), "press it anyway")
            .Check(21, "the menu closed", ctx => !Menu(ctx).IsOpen);
        WaitRoutine(s, 21, () => "release_checks", r => r == "ok released", "let the join checks go through");
        s.WaitUntil(22, "Ana's game joined the town again on its own", BackInTown, NetSeconds)
            .Check(22, "her chat said she was returning to town exactly once", ctx => ChatBench.Window(ctx).Lines.Count(l => l.Channel == ChatChannel.System && l.Text == WorldTravel.ToTownText) == 1)
            .Check(23, "under the id she had in town", _ => WorldEntry.PlayerId == _anaTownId)
            .WaitUntil(23, "the dungeon logged her Leave run", _ => DungeonLogged("used Leave run"), NetSeconds)
            .WaitUntil(23, "her frame shows her leading in town and Bo still in the dungeon", ctx =>
                Hud(ctx).View.State.Leader == _anaTownId
                && Hud(ctx).View.State.Members.Select(m => (m.Player, m.Place)).SequenceEqual([(_anaTownId, MemberPlace.Town), (_boTownId, MemberPlace.Dungeon)]), NetSeconds)
            .At(24, ctx => ctx.Log(DescribeAll(ctx)), "log both views")
            .Check(24, "Bo is still in the run: connected to the dungeon, no goodbye", _ => _bo.Connection!.Status == ConnectionStatus.Connected && _bo.Connection.Goodbye is null)
            .At(24, ctx => Menu(ctx).Open(), "open the system menu in town")
            .Check(24, "in town it shows Log out but no Leave run", ctx => Menu(ctx).IsOpen && !Menu(ctx).LeaveRunButton.Visible && Menu(ctx).LogoutButton.Visible)
            .At(24, ctx => Menu(ctx).Close(), "close it")
            .Screenshot(25, "back_in_town");
        WaitPlayersIn(s, 25, players: 1);
        s.At(26, ctx => ChatBench.Say(ctx, "/remove Bo"), "Ana removes Bo from the party in town")
            .WaitUntil(26, "the dungeon sent Bo back: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds)
            .WaitUntil(27, "Bo was told he was removed", _ => BoGot(ChatChannel.System, "", RemovedText), NetSeconds)
            .WaitUntil(27, "the dungeon logged it", _ => DungeonLogged("left the party during the run"), NetSeconds)
            .WaitUntil(27, "Ana's frame shows no party any more", ctx => Hud(ctx).View.State.PartyId == 0, NetSeconds);
        WaitInstanceEnded(s, 28);
        s.At(29, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(30);
    }
}

/// <summary>
/// Ana (the game) and Bo (a bot connection), a party, are handed the one dungeon process; Bo's connection reaches it but holds its
/// join, so the dungeon holds Ana alone. Ana types <c>/remove Bo</c> in the dungeon: the town tells the dungeon, which lets Bo's
/// character go unloaded, and the town has him back. Bo then sends his join with his token: the dungeon refuses it, back to town.
/// His connection joins the town again under the town id he had; the dungeon still holds only Ana. She leaves with
/// Leave run and the dungeon exits cleanly.
/// </summary>
public sealed class DungeonRemoveBeforeJoinScenario : DungeonLeaveScenario
{
    public override string Name => "dungeon_remove_before_join";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s, boJoins: false);
        s.At(17, ctx => ChatBench.Say(ctx, "/remove Bo"), "Ana removes Bo from the party in the dungeon, before his join")
            .WaitUntil(17, "Ana is told Bo was removed", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", "Bo was removed from the party."), NetSeconds)
            .WaitUntil(17, "the dungeon let Bo's character go before it joined", _ => DungeonLogged("left the party before it joined"), NetSeconds)
            .WaitUntil(17, "the town has Bo back", _ => Server!.LineWith($"character {_bo.Character} is the town's again") is not null, NetSeconds)
            .Check(18, "Bo's held dungeon join is sent with his token", _ => _bo.Connection!.SendJoinDungeon(_bo.Character, _boHandoff!.Token))
            .WaitUntil(18, "the dungeon refused it: back to town", _ => _bo.Connection!.JoinResult is { Joined: false, Refusal: JoinRefusal.BackToTown }, NetSeconds);
        WaitPlayersIn(s, 19, players: 1);
        s.At(20, _ => _bo.Connection!.HopTo("127.0.0.1", Server!.Port), "Bo's connection hops back to the town")
            .WaitUntil(20, "the town welcomed Bo", _ => _bo.Connection!.Status == ConnectionStatus.Connected, NetSeconds);
        Join(s, 21, () => _bo.Connection!, _bo.Token, () => _bo.Character);
        s.Check(21, "Bo is in the town again under the id he had there", _ => _bo.Connection!.JoinResult is { Joined: true } r && r.PlayerId == _boTownId)
            .Check(22, "Ana is still in the dungeon", InDungeonScene);
        OpenMenuWithLeaveRun(s, 23);
        s.At(25, ctx => LoginSteps.Press(Menu(ctx).LeaveRunButton), "Ana presses Leave run")
            .WaitUntil(25, "Ana's game joined the town again on its own", BackInTown, NetSeconds);
        WaitInstanceEnded(s, 26);
        s.At(27, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(28);
    }
}

/// <summary>
/// Ana (the game) and Bo (a bot connection), a party, both reach the one dungeon process. Bo types <c>/leave</c> in the dungeon: the
/// town takes him out of the party, he is told so, and the dungeon sends him back to town (returned to town). Ana stays in the run,
/// alone in the dungeon; her own <c>/leave</c> there is answered that she is in no party any more. She leaves with Leave run, her game
/// joins the town again, and the dungeon exits cleanly.
/// </summary>
public sealed class DungeonPartyLeaveInRunScenario : DungeonLeaveScenario
{
    public override string Name => "dungeon_party_leave_in_run";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        s.At(17, _ => _bo.Say("/leave"), "Bo types /leave in the dungeon")
            .WaitUntil(17, "Bo is told he left the party", _ => BoGot(ChatChannel.System, "", "You left the party."), NetSeconds)
            .WaitUntil(17, "the dungeon sent Bo back: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds)
            .WaitUntil(18, "the dungeon logged why", _ => DungeonLogged("left the party during the run"), NetSeconds)
            .Check(18, "Ana is still in the dungeon", InDungeonScene);
        WaitPlayersIn(s, 18, players: 1);
        s.At(19, ctx => ChatBench.Say(ctx, "/leave"), "Ana types /leave in the dungeon")
            .WaitUntil(19, "she is told she is in no party", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", PartyText.Refusal(PartyRefusal.NotInParty)), NetSeconds)
            .Check(20, "and stays in the dungeon", InDungeonScene);
        OpenMenuWithLeaveRun(s, 21);
        s.At(23, ctx => LoginSteps.Press(Menu(ctx).LeaveRunButton), "Ana presses Leave run")
            .WaitUntil(23, "Ana's game joined the town again on its own", BackInTown, NetSeconds)
            .Check(24, "under the id she had in town", _ => WorldEntry.PlayerId == _anaTownId);
        WaitInstanceEnded(s, 25);
        s.At(26, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(27);
    }
}
#endif
