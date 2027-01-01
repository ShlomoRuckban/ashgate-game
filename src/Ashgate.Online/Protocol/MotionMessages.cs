namespace Ashgate.Online.Protocol;

/// <summary>
/// The motor state a dungeon report names, which picks its speed cap (<see cref="Motion.MotionTuning"/>). Values never
/// change meaning; later versions may add some.
/// </summary>
public enum MotorKind : byte
{
    /// <summary>On the ground, not sprinting: idle, running, the landing's recovery, guarding.</summary>
    Walk = 1,

    /// <summary>The holstered sprint.</summary>
    Sprint = 2,

    /// <summary>A jump or a fall.</summary>
    Air = 3,

    Dodge = 4,

    /// <summary>A basic attack or a skill, with its lunge.</summary>
    Attack = 5,

    /// <summary>A movement skill's run (the shield charge).</summary>
    ChargeRun = 6,

    /// <summary>Rising with the launcher.</summary>
    Launch = 7,

    /// <summary>A skill's air hover.</summary>
    Hover = 8,

    /// <summary>A flinch moved by a hit's knockback.</summary>
    Knockback = 9,

    /// <summary>Knocked down, getting up or dead.</summary>
    Other = 10,
}

[Flags]
public enum MotionFlags : byte
{
    None = 0,

    /// <summary>The guard (Q) is raised.</summary>
    Guarding = 1 << 0,
}

/// <summary>What a reported start begins. Values never change meaning.</summary>
public enum StartKind : byte
{
    Dodge = 1,
    Attack = 2,
    Skill = 3,
}

/// <summary>
/// An action the owner's motor started on its own tick <see cref="OwnTick"/>: a dodge (no id), or an attack or skill named by
/// its attack or skill id. A report repeats the starts of its last few ticks, so a lost report loses none.
/// </summary>
public sealed record ReportedStart(long OwnTick, StartKind Kind, string ActionId)
{
    public const int MaxBytes = 8 + 1 + 2 + ItemWire.MaxIdBytes;

    internal bool IsInRange => OwnTick >= 0 && Enum.IsDefined(Kind) && (Kind == StartKind.Dodge ? ActionId.Length == 0 : ActionId.Length > 0);

    internal void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(OwnTick);
        w.Enum8(Kind);
        w.Text(ActionId, 0, ItemWire.MaxIdBytes);
    }

    internal static ReportedStart? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.Enum8<StartKind>(out var kind) || !r.Text(0, ItemWire.MaxIdBytes, out var id)) return null;
        var start = new ReportedStart(tick, kind, id);
        if (!start.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return start;
    }
}

/// <summary>
/// A client's report of its own player in a dungeon, sent every gameplay tick (question 1, answer (B): the owner simulates its
/// player). <see cref="Sequence"/> counts from 1 per join, as in town. <see cref="OwnTick"/> is the client's estimate of the
/// server's tick when it stepped, <see cref="ViewTick"/> the server tick of the snapshot it was showing then.
/// <see cref="AppliedForcedId"/> is the last forced state the client applied (0 for none). The report carries the pose, the
/// motor state behind its speed cap, whether the guard is raised, the last few input frames (stamped with own ticks, oldest
/// first, the newest at most <see cref="OwnTick"/>) and the starts of those ticks. <see cref="AppliedTick"/> is the own tick of the
/// first report the client built after applying <see cref="AppliedForcedId"/> (0 for none, at most <see cref="OwnTick"/>), so the
/// server finds the acknowledging own tick even when that report was lost.
/// </summary>
public sealed record PlayerReportMessage(
    uint Sequence,
    long OwnTick,
    long ViewTick,
    uint AppliedForcedId,
    PresencePose Pose,
    MotorKind Motor,
    MotionFlags Flags,
    ValueList<ReportedInput> Frames,
    ValueList<ReportedStart> Starts,
    long AppliedTick = 0) : IMessage
{
    /// <summary>The most input frames one report repeats (the tuning's count is at most this).</summary>
    public const int MaxFrames = 8;

    public const int MaxStarts = 8;

    public const int MaxBytes = 1 + 4 + 8 + 8 + 4 + PresencePose.Bytes + 1 + 1
        + 1 + MaxFrames * ReportedInput.MaxBytes + 1 + MaxStarts * ReportedStart.MaxBytes + 8;

    public MessageKind Kind => MessageKind.PlayerReport;

    // Frames and starts are oldest first and none is newer than the report; frame ticks never repeat.
    private bool IsInRange
    {
        get
        {
            if (Sequence == 0 || OwnTick < 0 || ViewTick < 0 || AppliedTick < 0 || AppliedTick > OwnTick || (Flags & ~MotionFlags.Guarding) != 0 || !Enum.IsDefined(Motor)) return false;
            if (Frames.Count < 1 || Frames.Count > MaxFrames || Starts.Count > MaxStarts) return false;
            for (var i = 0; i < Frames.Count; i++)
                if (Frames[i].Tick > OwnTick || (i > 0 && Frames[i].Tick <= Frames[i - 1].Tick)) return false;
            for (var i = 0; i < Starts.Count; i++)
                if (!Starts[i].IsInRange || Starts[i].OwnTick > OwnTick || (i > 0 && Starts[i].OwnTick < Starts[i - 1].OwnTick)) return false;
            return true;
        }
    }

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.U32(Sequence);
        w.I64(OwnTick);
        w.I64(ViewTick);
        w.U32(AppliedForcedId);
        Pose.Write(w);
        w.Enum8(Motor);
        w.U8((byte)Flags);
        w.U8((byte)Math.Min(Frames.Count, MaxFrames));
        foreach (var f in Frames.Take(MaxFrames)) f.Write(w);
        w.U8((byte)Math.Min(Starts.Count, MaxStarts));
        foreach (var s in Starts.Take(MaxStarts)) s.Write(w);
        w.I64(AppliedTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var sequence) || !r.I64(out var ownTick) || !r.I64(out var viewTick) || !r.U32(out var applied)
            || !PresencePose.Read(r, out var pose) || !r.Enum8<MotorKind>(out var motor) || !r.U8(out var flags)
            || !r.U8(out var frameCount)) return null;
        if (frameCount > MaxFrames) { r.Fail(RefusalReason.OutOfRange); return null; }
        var frames = new ReportedInput[frameCount];
        for (var i = 0; i < frameCount; i++)
            if ((frames[i] = ReportedInput.Read(r)!) is null) return null;
        if (!r.U8(out var startCount)) return null;
        if (startCount > MaxStarts) { r.Fail(RefusalReason.OutOfRange); return null; }
        var starts = new ReportedStart[startCount];
        for (var i = 0; i < startCount; i++)
            if ((starts[i] = ReportedStart.Read(r)!) is null) return null;
        if (!r.I64(out var appliedTick)) return null;
        var report = new PlayerReportMessage(sequence, ownTick, viewTick, applied, pose, motor, (MotionFlags)flags,
            new ValueList<ReportedInput>(frames), new ValueList<ReportedStart>(starts), appliedTick);
        if (!report.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return report;
    }
}

/// <summary>
/// The server moves a player's owner to <see cref="Pose"/> (a report broke a limit, or the server moved it), numbered by
/// <see cref="Id"/> (from 1, per player per run; a re-send keeps its id and pose). The client applies it at once: it ends every
/// action that is running (a dodge, an attack, a skill, whenever it started) and stands at the pose with no velocity, takes back
/// the actions it started from own tick <see cref="CancelFromTick"/> on (the server refuses them), and names the id in its
/// reports from then on. The server judges the next report from that pose with no action running. With <see cref="Reaction"/> the
/// player is in that hit reaction (hitstun): <see cref="Pose"/> is where the reaction starts, and the client plays it on from its
/// <see cref="ReactionState.FromTick"/>.
/// </summary>
public sealed record ForcedStateMessage(uint Id, long ServerTick, long CancelFromTick, PresencePose Pose, ReactionState? Reaction = null) : IMessage
{
    public const int MaxBytes = 1 + 4 + 8 + 8 + PresencePose.Bytes + 1 + ReactionState.Bytes;

    public MessageKind Kind => MessageKind.ForcedState;

    private bool IsInRange => Id >= 1 && ServerTick >= 0 && CancelFromTick >= 0 && CancelFromTick <= ServerTick
        && (Reaction is null || Reaction.Value.IsInRange);

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.U32(Id);
        w.I64(ServerTick);
        w.I64(CancelFromTick);
        Pose.Write(w);
        ReactionState.WriteOptional(w, Reaction);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var id) || !r.I64(out var tick) || !r.I64(out var cancelFrom) || !PresencePose.Read(r, out var pose)
            || !ReactionState.ReadOptional(r, out var reaction)) return null;
        var message = new ForcedStateMessage(id, tick, cancelFrom, pose, reaction);
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}
