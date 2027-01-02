using Ashgate.Combat.Input;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

/// <summary>
/// A scripted owner for <see cref="DungeonMotion"/> tests: each step advances its own tick and the server's tick, moves along x,
/// and reports with its last few input frames (<see cref="MotionTuning.RedundantInputFrames"/>), as a client would.
/// </summary>
internal sealed class MotionBot(DungeonMotion motion, long id = 1)
{
    private readonly List<ReportedInput> _frames = [];
    private readonly List<ReportedStart> _starts = [];

    public long Id { get; } = id;
    public uint Sequence { get; set; }
    public long Own { get; set; } = 1000;
    public long Server { get; set; } = 1000;
    public float X { get; set; }
    public float Y { get; set; }
    public uint Applied { get; set; }

    /// <summary>The own tick the report after the last applied forced state was built on, as a client names it (0 for none).</summary>
    public long AppliedTick { get; set; }

    private bool _appliedUnstamped;

    public static PresencePose Pose(float x, float y = 0) => new(x, y, 0, 0, PoseState.Moving, PoseFlags.None);

    public static ReportedInput Frame(long tick, params CommandKind[] presses) =>
        new(tick, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>(presses.Select(k => new ReportedPress(k, Direction.None, 0))));

    public uint Join() => motion.Join(Id, Pose(X, Y), Server);

    /// <summary>The server, on its tick now, runs <paramref name="behind"/> ticks late (a hitch it will catch up) and lost <paramref name="lost"/> (<see cref="DungeonMotion.ServerClock"/>).</summary>
    public void ServerLate(int behind, int lost = 0) => motion.ServerClock(Server, behind, lost);

    /// <summary>One report after <paramref name="ticks"/> own ticks (and as many server ticks unless <paramref name="serverTicks"/> says otherwise).</summary>
    public MotionResult Step(float dx, MotorKind motor = MotorKind.Walk, int ticks = 1, int? serverTicks = null, CommandKind[]? presses = null,
        StartKind? start = null, string actionId = "", float dy = 0, MotionFlags flags = MotionFlags.None) =>
        Send(Build(dx, motor, ticks, serverTicks, presses, start, actionId, dy, flags));

    public MotionResult Send(PlayerReportMessage report) => motion.Report(Id, report, Server);

    /// <summary>The next report without sending it (the harness holds it, or a test edits it).</summary>
    public PlayerReportMessage Build(float dx, MotorKind motor = MotorKind.Walk, int ticks = 1, int? serverTicks = null, CommandKind[]? presses = null,
        StartKind? start = null, string actionId = "", float dy = 0, MotionFlags flags = MotionFlags.None)
    {
        Own += ticks;
        Server += serverTicks ?? ticks;
        if (_appliedUnstamped)
        {
            AppliedTick = Own;
            _appliedUnstamped = false;
        }
        X += dx;
        Y += dy;
        _frames.Add(Frame(Own, presses ?? []));
        if (_frames.Count > motion.Tuning.RedundantInputFrames) _frames.RemoveAt(0);
        if (start is { } kind) _starts.Add(new ReportedStart(Own, kind, kind == StartKind.Dodge ? "" : actionId));
        _starts.RemoveAll(s => s.OwnTick <= Own - motion.Tuning.RedundantInputFrames);
        return new PlayerReportMessage(++Sequence, Own, Own, Applied, Pose(X, Y), motor, flags,
            new ValueList<ReportedInput>(_frames), new ValueList<ReportedStart>(_starts), AppliedTick);
    }

    /// <summary>A well-behaved client applying a forced state: back to its pose, naming its id from now on.</summary>
    public void Apply(ForcedStateMessage forced)
    {
        X = forced.Pose.X;
        Y = forced.Pose.Y;
        Applied = forced.Id;
        _appliedUnstamped = true;
    }
}
