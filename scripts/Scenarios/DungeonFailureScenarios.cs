#if DEBUG
using System;
using System.Linq;
using System.Text.RegularExpressions;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Protocol;
using Ashgate.Online.Town;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the failed dungeon scenarios: the dungeon's process id, kept so it is killed with the scenario if it outlives a failure.</summary>
internal static class DungeonFailureBench
{
    /// <summary>The process the town started for <paramref name="instanceId"/>, read from its start line, handed to the scenario's cleanup.</summary>
    public static int Watch(ServerProcess town, long instanceId)
    {
        var started = new Regex($@"dungeon process (\d+) started for instance {instanceId} ");
        var line = town.Lines.LastOrDefault(l => started.IsMatch(l)) ?? throw new ScenarioSetupError($"no start line for instance {instanceId}");
        var pid = int.Parse(started.Match(line).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (!ScenarioChildren.AddForeign(pid, $"dungeon process (instance {instanceId})")) throw new ScenarioSetupError($"dungeon process {pid} isn't running");
        return pid;
    }

    /// <summary>The index of the first town line holding every one of <paramref name="parts"/>, or -1.</summary>
    public static int IndexOf(ServerProcess town, params string[] parts)
    {
        for (var i = 0; i < town.Lines.Count; i++)
            if (parts.All(p => town.Lines[i].Contains(p, StringComparison.Ordinal))) return i;
        return -1;
    }
}

/// <summary>
/// The dungeon process dies mid-run (the scenario kills it, as a crash would) while Ana (the game) and Bo (a bot) play in it. The
/// town sees the process gone and, once its link drained, gives both characters back unsaved (the store holds their last saves).
/// Ana's game loses its dungeon connection without a goodbye and goes back to town on its own; Bo's connection, lost too, joins the
/// town again. Each is read in town and told why with the placeholder notice in its chat, and the town holds no instance any more.
/// </summary>
public sealed class DungeonProcessKilledScenario : DungeonPartyScenario
{
    private int _pid;

    public override string Name => "dungeon_process_killed";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        s.At(17, _ => _pid = DungeonFailureBench.Watch(Server!, InstanceId), "note the dungeon's process")
            .Check(18, "the dungeon process is killed", _ => ScenarioChildren.KillForeign(_pid))
            .WaitUntil(18, "the town saw it exit", _ => DungeonFailureBench.IndexOf(Server!, $"(instance {InstanceId}) exited with code") >= 0, NetSeconds)
            .WaitUntil(18, "the town gave both characters back unsaved", _ =>
                DungeonFailureBench.IndexOf(Server!, $"character {Hero} is the town's again (not saved by the dungeon") >= 0
                && DungeonFailureBench.IndexOf(Server!, $"character {_bo.Character} is the town's again (not saved by the dungeon") >= 0, NetSeconds)
            .WaitUntil(19, "Ana's game went back to town on its own", BackInTown, BootSeconds)
            .Check(20, "she is Ana in town", ctx => WorldEntry.CharacterId == Hero && Connection(ctx).JoinResult is { Joined: true, CharacterName: "Ana" })
            .WaitUntil(20, "her chat tells her why", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", TownDungeons.FailedNotice), NetSeconds)
            .WaitUntil(21, "Bo's dungeon connection is lost too", _ => _bo.Connection!.Status is not (ConnectionStatus.Connected or ConnectionStatus.Connecting), BootSeconds)
            .At(22, _ => _bo.Connection!.HopTo("127.0.0.1", Server!.Port), "Bo's connection goes back to the town")
            .WaitUntil(22, "the town welcomed Bo", _ => _bo.Connection!.Status == ConnectionStatus.Connected, NetSeconds);
        Join(s, 23, () => _bo.Connection!, _bo.Token, () => _bo.Character);
        s.Check(24, "Bo is in town", _ => _bo.Connection!.JoinResult is { Joined: true, CharacterName: "Bo" })
            .WaitUntil(24, "Bo is told why", _ => BoGot(ChatChannel.System, "", TownDungeons.FailedNotice), NetSeconds)
            .Check(25, "each was told once", ctx => _bo.Lines.Count(l => l.Text == TownDungeons.FailedNotice) == 1
                && ChatBench.Window(ctx).Lines.Count(l => l.Text == TownDungeons.FailedNotice) == 1);
        WaitRoutine(s, 25, () => "instances", r => r == "ok 0", "the town holds no instance any more");
        s.At(26, _ => _bo.Connection?.QueueFree(), "close Bo's connection")
            .End(27);
    }
}

/// <summary>
/// The dungeon process stops answering while Ana plays in it: a server test routine makes its main loop block for good. Before
/// that, a join with a forged token for Ana is refused by the dungeon and Ana plays on. The town's pings over the control link go
/// unanswered; past the silence limit the instance fails as not answering, the town kills the process and confirms it gone, and
/// only then gives Ana back (unsaved) and reads her in town: her game loses its dungeon connection, goes back to town on its own
/// and its chat tells her why. The store saw no town read of Ana between the dungeon's reads and the kill.
/// </summary>
public sealed class DungeonProcessHungScenario : DungeonHandoffScenario
{
    private const int SilenceTicks = 120;
    private int _pid;
    private ClientConnection? _forger;

    public override string Name => "dungeon_process_hung";

    protected override string ExtraConfig => $", \"dungeon_link_ping_ticks\": 30, \"dungeon_link_silence_ticks\": {SilenceTicks}";

    public override void Build(ScenarioScript s)
    {
        SetUpToHandoff(s);
        s.WaitUntil(13, "Ana's game followed the handoff into the dungeon", ctx =>
                ctx.Tree.CurrentScene is Dungeon.DungeonRun { Online: true } && WorldEntry.InDungeon && !WorldTravel.Active(ctx.Tree), NetSeconds)
            .At(14, _ => _pid = DungeonFailureBench.Watch(Server!, InstanceId), "note the dungeon's process")
            .At(14, ctx => _forger = RootClient(ctx, "Forger", DungeonPort), "another connection reaches the dungeon")
            .WaitUntil(14, "the dungeon welcomed it", _ => _forger!.Status == ConnectionStatus.Connected, NetSeconds)
            .Check(15, "it asks to join as Ana with a forged token", _ => _forger!.SendJoinDungeon(Hero, new string('f', Online.Instances.Secrets.TextLength)))
            .WaitUntil(15, "the dungeon answered", _ => _forger!.JoinResult is not null, NetSeconds)
            .Check(16, "the forged token is refused", _ => _forger!.JoinResult is { Joined: false, Refusal: JoinRefusal.BadToken })
            .Check(16, "Ana's game is still in the dungeon", ctx => Connection(ctx).Status == ConnectionStatus.Connected && WorldEntry.InDungeon)
            .At(16, _ => _forger?.QueueFree(), "close the forger's connection");
        WaitRoutine(s, 17, () => $"dungeon_routine {InstanceId} hang", r => r == "ok sent", "ask the dungeon to hang");
        s.WaitUntil(17, "the dungeon hangs", _ => Server!.Lines.Any(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal)
                && l.Contains("hanging now (test)", StringComparison.Ordinal)), NetSeconds)
            .WaitUntil(18, "the town counted it as not answering", _ => DungeonFailureBench.IndexOf(Server!, $"instance {InstanceId} (", "failed: NotAnswering") >= 0, NetSeconds)
            .WaitUntil(18, "the town killed the process and saw it gone", _ => DungeonFailureBench.IndexOf(Server!, $"(instance {InstanceId}) was stopped and is gone") >= 0, NetSeconds)
            .Check(19, "the process is gone", _ => ChildProcess.IsGone(_pid))
            .WaitUntil(19, "the town gave Ana back unsaved", _ => DungeonFailureBench.IndexOf(Server!, $"character {Hero} is the town's again (not saved by the dungeon") >= 0, NetSeconds)
            .Check(19, "only after the process was confirmed gone", _ =>
                DungeonFailureBench.IndexOf(Server!, "failed: NotAnswering") < DungeonFailureBench.IndexOf(Server!, $"(instance {InstanceId}) was stopped and is gone")
                && DungeonFailureBench.IndexOf(Server!, $"(instance {InstanceId}) was stopped and is gone") < DungeonFailureBench.IndexOf(Server!, $"character {Hero} is the town's again"))
            .WaitUntil(20, "Ana's game went back to town on its own", ctx => InTown(ctx) && WorldEntry.InTown && !WorldTravel.Active(ctx.Tree), BootSeconds)
            .WaitUntil(21, "her chat tells her why", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", TownDungeons.FailedNotice), NetSeconds)
            .Check(21, "the town read her in town only after the kill", _ =>
                DungeonFailureBench.IndexOf(Server!, $"(instance {InstanceId}) was stopped and is gone") < Server!.Lines.ToList().FindLastIndex(l => l.Contains("joined the town as player", StringComparison.Ordinal)));
        // The town's reads, its saves before the handoff, the dungeon's reads, then the town's reads again: nothing in between.
        WaitRoutine(s, 22, () => $"store_log {Hero}", r => Regex.IsMatch(Calls(r), "^RRRW+RRRRRR$"), "the store log: no write after the dungeon's reads, then the town's reads");
        WaitRoutine(s, 22, () => "instances", r => r == "ok 0", "the town holds no instance any more");
        s.End(23);
    }
}
#endif
