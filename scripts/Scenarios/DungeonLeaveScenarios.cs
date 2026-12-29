#if DEBUG
using System;
using System.Linq;
using Ashgate.Controls;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Ashgate.UI;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the leave scenarios: the system menu, and the dungeon's own log lines.</summary>
public abstract class DungeonLeaveScenario : DungeonPartyScenario
{
    private protected static SystemMenu Menu(ScenarioContext ctx) => SystemMenuScenario.Menu(ctx);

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
/// which shows Leave run, and presses it: the dungeon saves her and says goodbye (returned to town), and her game joins the town again
/// on its own under her old id, still leading the party, with Bo shown in the dungeon. Bo stays in the run, connected, and the dungeon
/// holds him alone. Back in town Ana types <c>/remove Bo</c>: the town tells the dungeon, which sends Bo back to town too, the party
/// ends, and the dungeon exits cleanly once both left.
/// </summary>
public sealed class DungeonLeaveRunScenario : DungeonLeaveScenario
{
    public override string Name => "dungeon_leave_run";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        OpenMenuWithLeaveRun(s, 17);
        s.Screenshot(19, "menu_leave_run")
            .At(19, ctx => LoginSteps.Press(Menu(ctx).LeaveRunButton), "Ana presses Leave run")
            .Check(19, "the menu closed", ctx => !Menu(ctx).IsOpen)
            .WaitUntil(20, "Ana's game joined the town again on its own", BackInTown, NetSeconds)
            .Check(21, "under the id she had in town", _ => WorldEntry.PlayerId == _anaTownId)
            .WaitUntil(21, "the dungeon logged her Leave run", _ => DungeonLogged("used Leave run"), NetSeconds)
            .WaitUntil(21, "her frame shows her leading in town and Bo still in the dungeon", ctx =>
                Hud(ctx).View.State.Leader == _anaTownId
                && Hud(ctx).View.State.Members.Select(m => (m.Player, m.Place)).SequenceEqual([(_anaTownId, MemberPlace.Town), (_boTownId, MemberPlace.Dungeon)]), NetSeconds)
            .At(22, ctx => ctx.Log(DescribeAll(ctx)), "log both views")
            .Check(22, "Bo is still in the run: connected to the dungeon, no goodbye", _ => _bo.Connection!.Status == ConnectionStatus.Connected && _bo.Connection.Goodbye is null)
            .At(22, ctx => Menu(ctx).Open(), "open the system menu in town")
            .Check(22, "in town it shows Log out but no Leave run", ctx => Menu(ctx).IsOpen && !Menu(ctx).LeaveRunButton.Visible && Menu(ctx).LogoutButton.Visible)
            .At(22, ctx => Menu(ctx).Close(), "close it")
            .Screenshot(23, "back_in_town");
        WaitPlayersIn(s, 23, players: 1);
        s.At(24, ctx => ChatBench.Say(ctx, "/remove Bo"), "Ana removes Bo from the party in town")
            .WaitUntil(24, "the dungeon sent Bo back: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds)
            .WaitUntil(25, "the dungeon logged it", _ => DungeonLogged("left the party during the run"), NetSeconds)
            .WaitUntil(25, "Ana's frame shows no party any more", ctx => Hud(ctx).View.State.PartyId == 0, NetSeconds);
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
