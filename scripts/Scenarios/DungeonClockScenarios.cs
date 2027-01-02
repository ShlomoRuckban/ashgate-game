#if DEBUG
using System;
using System.Globalization;
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Online.Testing;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>
/// Ana (the game) and Bo (a bot connection), a party in one dungeon process, at real time. Bo walks, reporting by hand every
/// frame; then his link stalls for 30 frames (the harness holds every packet he sends) while he sprints, lets them go together, and
/// he walks on. The dungeon counts the stall, holds his newest report and pose within the stall recovery ticks (data) of the release,
/// breaks no limit and sends him no forced state. Its recovery number is 0 here by construction: the newest held report was sent
/// just before the release, so it is current (a client whose own frames stall is <see cref="DungeonClientStallScenario"/>).
/// <see cref="DelayMs"/> puts a one-way delay on Bo's connection.
/// </summary>
public class DungeonStallScenario : DungeonDropScenario
{
    private const int Walk = 60;
    private const int StallFrames = 30;
    private const float Step = 0.05f;
    private HandReporter? _hand;

    public override string Name => "dungeon_stall";

    /// <summary>The one-way delay on Bo's connection (0 for none).</summary>
    protected virtual int DelayMs => 0;

    protected override void AnaEntered(ScenarioScript s, int frame)
    {
        if (DelayMs > 0) s.At(frame, _ => _bo.Connection!.Conditions = new NetworkConditions(DelayMs, 0, 0, 1), $"{DelayMs} ms one way on Bo's dungeon connection");
    }

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, _ =>
        {
            _hand = new HandReporter(_bo.Connection!);
            _hand.Watch();
        }, "Bo reports by hand from his start pose");
        var f = 18;
        f = Walks(s, f, Walk);
        s.At(f, _ => _bo.Connection!.HoldSendsForTest = true, "Bo's link stalls: everything he sends is held");
        f = Walks(s, f, StallFrames, sprint: true);
        s.At(f, _ => _bo.Connection!.HoldSendsForTest = false, "Bo's link comes back: the held reports go out together");
        var limit = DungeonMotionData.Load("[scenario]").StallRecoveryTicks;
        f = Walks(s, f, limit);
        HoldsNewest(s, f, $"within {limit} frames of the release the dungeon holds Bo's newest report and pose");
        f = Walks(s, f, Walk - limit);
        WaitDungeon(s, f, () => $"motion {_bo.Character}", r => r.Split(' ') is ["ok", "0", _, "0", "0", _, _, _, _, var stalls, var recovery, ..]
                && int.TryParse(stalls, CultureInfo.InvariantCulture, out var n) && n >= 1
                && int.TryParse(recovery, CultureInfo.InvariantCulture, out var ticks) && ticks >= 0 && ticks <= limit,
            $"the dungeon counted the stall and took a current report within {limit} ticks of it, with no limit broken and no forced state");
        HoldsNewest(s, f, "the dungeon holds Bo's newest report and pose");
        s.Check(f, "Bo was sent no forced state", _ => _hand!.Forced.Count == 0);
        AnaLeavesRun(s, f + 1);
        WaitRoutine(s, f + 4, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, f + 5);
        s.At(f + 6, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(f + 7);
    }

    // A presence query holds the timeline, so Bo sends nothing more until it is answered.
    private void HoldsNewest(ScenarioScript s, int frame, string description) =>
        WaitDungeon(s, frame, () => $"presence {_bo.Character}", r => r.Split(' ') is ["ok", var x, _, var z, var seq, ..]
                && seq == _hand!.Sequence.ToString(CultureInfo.InvariantCulture)
                && Math.Abs(P(x) - _hand.Pose.X) < 0.01f && Math.Abs(P(z) - _hand.Pose.Z) < 0.01f,
            description);

    // Bo walks (or sprints, three times as fast) along -z for `frames` frames, a report each; returns the frame after.
    private int Walks(ScenarioScript s, int from, int frames, bool sprint = false)
    {
        for (var i = 0; i < frames; i++)
            s.At(from + i, _ =>
            {
                _hand!.Pose = _hand.Pose with { Z = _hand.Pose.Z - (sprint ? 3 * Step : Step), State = PoseState.Moving };
                _hand.Send(motor: sprint ? MotorKind.Sprint : MotorKind.Walk);
            }, sprint ? "Bo sprints" : "Bo walks");
        return from + frames;
    }

    private static float P(string text) => float.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>
/// Ana (the game) walks in the dungeon at real time while her game's frame stalls for about half a second (the frame pacing then
/// starts again, as Godot drops physics time past its steps per frame): she sends nothing meanwhile and her own tick comes back about
/// 30 ticks behind the server's. Her client sees it behind the newest snapshot, pings at once and catches its own tick up on that pong,
/// so the dungeon takes a current report of hers within the stall recovery ticks (data) of her first report after the stall, with no
/// limit broken and no forced state. <see cref="DelayMs"/> puts a one-way delay on her connection.
/// </summary>
public class DungeonClientStallScenario : DungeonHitchScenario
{
    private const int StallAt = 60;
    private const int StallMs = 500;
    private string _motion = "";

    public override string Name => "dungeon_client_stall";

    /// <summary>The one-way delay on Ana's connection (0 for none).</summary>
    protected virtual int DelayMs => 0;

    protected override void BeforeEnter(ScenarioScript s, int frame)
    {
        if (DelayMs > 0) s.At(frame, ctx => Connection(ctx).Conditions = new NetworkConditions(DelayMs, 0, 0, 1), $"{DelayMs} ms one way on Ana's connection");
    }

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        AnaReports(s);
        var limit = DungeonMotionData.Load("[scenario]").StallRecoveryTicks;
        s.Press(20, InputActions.MoveForward)
            .At(StallAt, ctx => LongFrame.Hold(StallMs, Connection(ctx), _bo.Connection), $"Ana's game's frame stalls for {StallMs} ms")
            .Release(140, InputActions.MoveForward);
        AskDungeon(s, 150, () => $"motion {Hero}", r => (_motion = r).Split(' ') is ["ok", "0", _, "0", "0", _, _, _, _, var stalls, var recovery, ..]
                && int.TryParse(stalls, CultureInfo.InvariantCulture, out var n) && n >= 1
                && int.TryParse(recovery, CultureInfo.InvariantCulture, out var ticks) && ticks >= 0 && ticks <= limit,
            $"the dungeon counted Ana's stall and took a current report of hers within {limit} ticks of it, with no limit broken and no forced state");
        s.At(150, ctx => ctx.Measured($"Ana's motion (breaks clamps forced pending resends refused ignored starts stalls recovery rtt): {_motion[3..]}; "
                + $"resync pings {AnaDungeon(ctx)?.Resyncs}"), "log Ana's motion and resyncs")
            .Check(150, "Ana's client sent a resync ping and applied no forced state", ctx => AnaDungeon(ctx) is { Resyncs: >= 1 } && AnaNeverForced(ctx));
        Finish(s, 151);
    }

    private static ReportBuilder? AnaDungeon(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon;
}

/// <summary>Ana's client frame stall with 50 ms one way on her connection.</summary>
public sealed class DungeonClientStallDelayScenario : DungeonClientStallScenario
{
    public override string Name => "dungeon_client_stall_delay";

    protected override int DelayMs => 50;
}

/// <summary>One long frame of the game for a scenario step.</summary>
internal static class LongFrame
{
    /// <summary>
    /// Holds the frame for <paramref name="ms"/> while <paramref name="connections"/> still take in what arrives, about once a
    /// millisecond, stamped with its real arrival (a real socket buffers it meanwhile; the test link's delay counts from when a
    /// connection takes a packet in). Nothing reaches the game before its next tick.
    /// </summary>
    public static void Hold(int ms, params ClientConnection?[] connections)
    {
        var until = Godot.Time.GetTicksMsec() + (ulong)Math.Max(ms, 0);
        while (Godot.Time.GetTicksMsec() < until)
        {
            foreach (var c in connections) c?.Service();
            Godot.OS.DelayUsec(500);
        }
    }
}

/// <summary>The 30-frame stall with 50 ms one way on Bo's connection.</summary>
public sealed class DungeonStallDelayScenario : DungeonStallScenario
{
    public override string Name => "dungeon_stall_delay";

    protected override int DelayMs => 50;
}

/// <summary>
/// Ana (the game) and Bo (a bot connection), a party in one dungeon process, at real time. Bo stands and reports by hand, first on
/// an honest clock, then on one that runs 1.5 times as fast. The dungeon sends him forced states and logs the own-tick limit he
/// broke; he applies each one and his clock stays fast, so more follow.
/// </summary>
public sealed class DungeonFastClockScenario : DungeonDropScenario
{
    private const int Honest = 60;
    private const int Fast = 240;
    private HandReporter? _hand;
    private int _honestForced = -1;

    public override string Name => "dungeon_fast_clock";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        s.At(17, _ =>
        {
            _hand = new HandReporter(_bo.Connection!);
            _hand.Watch();
        }, "Bo reports by hand from his start pose");
        var f = 18;
        for (var i = 0; i < Honest; i++, f++) s.At(f, _ => _hand!.Send(), "Bo stands, on an honest clock");
        s.At(f, _ =>
        {
            _honestForced = _hand!.Forced.Count;
            _hand.RunClock(1.5);
        }, "Bo's clock runs 1.5 times fast from now on");
        for (var i = 0; i < Fast; i++, f++) s.At(f, _ => _hand!.Send(), "Bo stands, on his fast clock");
        s.Check(f, "no forced state came while Bo's clock was honest", _ => _honestForced == 0);
        s.WaitUntil(f, "Bo was sent forced states, more than one", _ => _hand!.Forced.Count >= 2, NetSeconds)
            .WaitUntil(f, "the dungeon logged the own-tick limit he broke", _ => DungeonLogged($"player {_boDungeonId} {DungeonMotion.ForcedLine}: OwnTick"), NetSeconds)
            .At(f, ctx => ctx.Measured($"Bo's clock was {_hand!.Shift()} own ticks ahead; he was sent {_hand.Forced.Count} forced states"), "log Bo's lead");
        AnaLeavesRun(s, f + 1);
        WaitRoutine(s, f + 4, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, f + 5);
        s.At(f + 6, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(f + 7);
    }
}
#endif
