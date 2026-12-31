using Ashgate.Combat.Damage;

namespace Ashgate.Online.Protocol;

/// <summary>The hits' wire values: the channel claims and closes travel on, and the limits their messages share.</summary>
public static class HitWire
{
    /// <summary>
    /// Reliable ordered, apart from channel 0 and the presence, chat and enemy snapshot channels (1 to 4): an activation's close
    /// arrives after every claim its owner sent for it, and claims never queue behind item or skill states.
    /// </summary>
    public const int Channel = 5;

    /// <summary>The most hits (activations) one start may open; a hit index travels as one byte below it.</summary>
    public const int MaxHits = 32;

    internal static bool EnemyInRange(int room, int enemyId) => room is >= 0 and <= RoomWire.MaxRoom && enemyId is >= 1 and <= RoomWire.MaxEnemyId;

    internal static void Enemy(PacketWriter w, int room, int enemyId)
    {
        w.U8((byte)Math.Clamp(room, 0, RoomWire.MaxRoom));
        w.U16((ushort)Math.Clamp(enemyId, 0, RoomWire.MaxEnemyId));
    }

    internal static bool Enemy(PacketReader r, out int room, out int enemyId)
    {
        room = enemyId = 0;
        if (!r.U8(out var rawRoom) || !r.U16(out var rawEnemy)) return false;
        room = rawRoom;
        enemyId = rawEnemy;
        return true;
    }
}

/// <summary>Why the server dropped a claim. Values never change meaning; later versions may add some.</summary>
public enum ClaimVerdict : byte
{
    /// <summary>No activation of that start and hit index was opened (the start wasn't taken, or the data has no such hit).</summary>
    UnknownActivation = 1,

    /// <summary>The claim names another attack than the one its activation was opened with.</summary>
    AttackMismatch = 2,

    /// <summary>Its activation was closed (by its owner or its cap) before the claim arrived.</summary>
    Closed = 3,

    /// <summary>A forced state took its start back, or its player left or joined again.</summary>
    Cancelled = 4,

    /// <summary>Its own tick is outside its activation's window (the data's length plus the owner's hit-stop).</summary>
    OutsideWindow = 5,

    /// <summary>Its own tick is inside a forced state's cancel window, or at or after the cancel tick of a forced state that ended its swing.</summary>
    ForcedWindow = 6,

    /// <summary>No accepted report at or after its own tick arrived within the hold.</summary>
    NoPose = 7,

    /// <summary>The target was further from the attacker's pose at its own tick than the action reaches.</summary>
    OutOfReach = 8,

    /// <summary>The target didn't exist at its view tick.</summary>
    UnknownTarget = 9,

    /// <summary>Its player had too many claims waiting.</summary>
    TooMany = 10,

    /// <summary>The resolver passed over the target (its posture, its HP, its team): no hit event.</summary>
    PassedOver = 11,

    /// <summary>The player took another start (a dodge, an attack, a skill) after the activation's start and by the claim's own tick, which ended the swing.</summary>
    Superseded = 12,

    /// <summary>Its own or view tick is older than the server's history of the attacker or the target still keeps.</summary>
    PastHistory = 13,

    /// <summary>An enemy's hit put its player in a reaction (or killed it) at or before the claim's own tick, which ended the swing.</summary>
    Hitstun = 14,
}

/// <summary>One target of a claim: an enemy by room and id, and the posture the client showed it in at the claim's view tick.</summary>
public readonly record struct ClaimTarget(int Room, int EnemyId, TargetPosture SeenPosture)
{
    public const int Bytes = 1 + 2 + 1;

    internal bool IsInRange => HitWire.EnemyInRange(Room, EnemyId) && RoomWire.Defined(SeenPosture);
}

/// <summary>
/// A client's claim that hit <see cref="Hit"/> (its index in the action's hits) of its start on own tick <see cref="StartTick"/>
/// (as the client reported the start) touched <see cref="Targets"/>: attack <see cref="AttackId"/>, stamped with the player's own
/// tick and view tick when it touched (question 1). It decides nothing; the server checks and resolves it (ADR 0004). Reliable on
/// <see cref="HitWire.Channel"/>, with <see cref="ActivationClosedMessage"/>.
/// </summary>
public sealed record HitClaimMessage(long StartTick, int Hit, string AttackId, long OwnTick, long ViewTick, ValueList<ClaimTarget> Targets) : IMessage
{
    /// <summary>The most targets one claim names (one hitbox's overlaps on one tick).</summary>
    public const int MaxTargets = 16;

    public const int MaxBytes = 1 + 8 + 1 + 2 + ItemWire.MaxIdBytes + 8 + 8 + 1 + MaxTargets * ClaimTarget.Bytes;

    public MessageKind Kind => MessageKind.HitClaim;

    // A hit can't touch before its start; each target once.
    private bool IsInRange => StartTick >= 0 && Hit is >= 0 and < HitWire.MaxHits && AttackId.Length > 0 && OwnTick >= StartTick && ViewTick >= 0
        && Targets.Count is >= 1 and <= MaxTargets && Targets.All(t => t.IsInRange)
        && Targets.Select(t => (t.Room, t.EnemyId)).Distinct().Count() == Targets.Count;

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(StartTick);
        w.U8((byte)Math.Clamp(Hit, 0, HitWire.MaxHits - 1));
        w.Text(AttackId, 1, ItemWire.MaxIdBytes);
        w.I64(OwnTick);
        w.I64(ViewTick);
        w.U8((byte)Math.Min(Targets.Count, MaxTargets));
        foreach (var t in Targets.Take(MaxTargets))
        {
            HitWire.Enemy(w, t.Room, t.EnemyId);
            w.U8((byte)Math.Clamp((int)t.SeenPosture, 0, byte.MaxValue));
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var start) || !r.U8(out var hit) || !r.Text(1, ItemWire.MaxIdBytes, out var attack) || !r.I64(out var own)
            || !r.I64(out var view) || !r.U8(out var count)) return null;
        if (count > MaxTargets) { r.Fail(RefusalReason.OutOfRange); return null; }
        var targets = new ClaimTarget[count];
        for (var i = 0; i < count; i++)
        {
            if (!HitWire.Enemy(r, out var room, out var enemy) || !r.U8(out var posture)) return null;
            targets[i] = new ClaimTarget(room, enemy, (TargetPosture)posture);
        }
        var message = new HitClaimMessage(start, hit, attack, own, view, new ValueList<ClaimTarget>(targets));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

/// <summary>
/// The owner's hitbox of hit <see cref="Hit"/> of its start on own tick <see cref="StartTick"/> turned off on own tick
/// <see cref="OwnTick"/>: the server closes that activation once the claims sent before it are resolved. Reliable on
/// <see cref="HitWire.Channel"/>, after the claims.
/// </summary>
public sealed record ActivationClosedMessage(long StartTick, int Hit, long OwnTick) : IMessage
{
    public const int MaxBytes = 1 + 8 + 1 + 8;

    public MessageKind Kind => MessageKind.ActivationClosed;

    private bool IsInRange => StartTick >= 0 && Hit is >= 0 and < HitWire.MaxHits && OwnTick >= StartTick;

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(StartTick);
        w.U8((byte)Math.Clamp(Hit, 0, HitWire.MaxHits - 1));
        w.I64(OwnTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var start) || !r.U8(out var hit) || !r.I64(out var own)) return null;
        var message = new ActivationClosedMessage(start, hit, own);
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

[Flags]
public enum HitEventFlags : byte
{
    None = 0,

    /// <summary>The swing's first landed hit: it freezes its attacker (<see cref="HitEvent.StopsAttacker"/>).</summary>
    StopsAttacker = 1 << 0,

    /// <summary>It landed on super armor (<see cref="HitEvent.SuperArmored"/>).</summary>
    SuperArmored = 1 << 1,

    /// <summary>The target had no HP to lose, so no number shows (<see cref="HitEvent.TargetHadNoHp"/>).</summary>
    TargetHadNoHp = 1 << 2,
}

/// <summary>
/// One resolved hit of a player on an enemy, as every client presents it: the attacker, the activation it came from (its start's own
/// tick as the attacker sent it and the hit index, so the attacker snaps its provisional number to it), the target, the attack, the
/// tick it was judged at (the claim's view tick), the damage dealt, the outcome, the attack's kind, the hit-stop and the flags.
/// </summary>
public readonly record struct HitEventEntry(
    long AttackerId,
    long StartTick,
    int Hit,
    int Room,
    int EnemyId,
    string AttackId,
    long Tick,
    int Damage,
    HitOutcome Outcome,
    AttackKind AttackKind,
    int HitStopTicks,
    HitEventFlags Flags)
{
    public const int MaxBytes = 8 + 8 + 1 + 1 + 2 + 2 + ItemWire.MaxIdBytes + 8 + 4 + 1 + 1 + 1 + 1;

    private const HitEventFlags KnownFlags = HitEventFlags.StopsAttacker | HitEventFlags.SuperArmored | HitEventFlags.TargetHadNoHp;

    internal bool IsInRange => AttackerId >= 1 && StartTick >= 0 && Hit is >= 0 and < HitWire.MaxHits && HitWire.EnemyInRange(Room, EnemyId)
        && AttackId.Length > 0 && Tick >= 0 && Damage >= 0 && RoomWire.Defined(Outcome) && RoomWire.Defined(AttackKind)
        && HitStopTicks is >= 0 and <= HitReaction.MaxHitStopTicks && (Flags & ~KnownFlags) == 0;

    internal void Write(PacketWriter w)
    {
        w.I64(AttackerId);
        w.I64(StartTick);
        w.U8((byte)Math.Clamp(Hit, 0, HitWire.MaxHits - 1));
        HitWire.Enemy(w, Room, EnemyId);
        w.Text(AttackId, 1, ItemWire.MaxIdBytes);
        w.I64(Tick);
        w.I32(Damage);
        w.U8((byte)Math.Clamp((int)Outcome, 0, byte.MaxValue));
        w.U8((byte)Math.Clamp((int)AttackKind, 0, byte.MaxValue));
        w.U8((byte)Math.Clamp(HitStopTicks, 0, byte.MaxValue));
        w.U8((byte)Flags);
    }

    internal static HitEventEntry? Read(PacketReader r)
    {
        if (!r.I64(out var attacker) || !r.I64(out var start) || !r.U8(out var hit) || !HitWire.Enemy(r, out var room, out var enemy)
            || !r.Text(1, ItemWire.MaxIdBytes, out var attack) || !r.I64(out var tick) || !r.I32(out var damage)
            || !r.U8(out var outcome) || !r.U8(out var kind) || !r.U8(out var stop) || !r.U8(out var flags)) return null;
        return new HitEventEntry(attacker, start, hit, room, enemy, attack, tick, damage, (HitOutcome)outcome, (AttackKind)kind, stop, (HitEventFlags)flags);
    }
}

/// <summary>The hit events the server resolved on <see cref="ServerTick"/>, sent to every client in the dungeon; at most <see cref="MaxEvents"/>.</summary>
public sealed record HitEventsMessage(long ServerTick, ValueList<HitEventEntry> Events) : IMessage
{
    public const int MaxEvents = 32;

    public const int MaxBytes = 1 + 8 + 1 + MaxEvents * HitEventEntry.MaxBytes;

    public MessageKind Kind => MessageKind.HitEvents;

    private bool IsInRange => ServerTick >= 0 && Events.Count is >= 1 and <= MaxEvents && Events.All(e => e.IsInRange);

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(ServerTick);
        w.U8((byte)Math.Min(Events.Count, MaxEvents));
        foreach (var e in Events.Take(MaxEvents)) e.Write(w);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.U8(out var count)) return null;
        if (count > MaxEvents) { r.Fail(RefusalReason.OutOfRange); return null; }
        var events = new HitEventEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (HitEventEntry.Read(r) is not { } e) return null;
            events[i] = e;
        }
        var message = new HitEventsMessage(tick, new ValueList<HitEventEntry>(events));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

/// <summary>One dropped claim on one target, as its attacker hears of it: the activation, the target and why.</summary>
public readonly record struct RefusedClaim(long StartTick, int Hit, int Room, int EnemyId, ClaimVerdict Verdict)
{
    public const int Bytes = 8 + 1 + 1 + 2 + 1;

    internal bool IsInRange => StartTick >= 0 && Hit is >= 0 and < HitWire.MaxHits && HitWire.EnemyInRange(Room, EnemyId) && Enum.IsDefined(Verdict);
}

/// <summary>
/// The attacker's claims the server dropped (at most <see cref="MaxClaims"/>), sent only to the attacker, so it removes their
/// provisional numbers.
/// </summary>
public sealed record ClaimsRefusedMessage(ValueList<RefusedClaim> Claims) : IMessage
{
    public const int MaxClaims = 32;

    public const int MaxBytes = 1 + 1 + MaxClaims * RefusedClaim.Bytes;

    public MessageKind Kind => MessageKind.ClaimsRefused;

    private bool IsInRange => Claims.Count is >= 1 and <= MaxClaims && Claims.All(c => c.IsInRange);

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Min(Claims.Count, MaxClaims));
        foreach (var c in Claims.Take(MaxClaims))
        {
            w.I64(c.StartTick);
            w.U8((byte)Math.Clamp(c.Hit, 0, HitWire.MaxHits - 1));
            HitWire.Enemy(w, c.Room, c.EnemyId);
            w.Enum8(c.Verdict);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U8(out var count)) return null;
        if (count > MaxClaims) { r.Fail(RefusalReason.OutOfRange); return null; }
        var claims = new RefusedClaim[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.I64(out var start) || !r.U8(out var hit) || !HitWire.Enemy(r, out var room, out var enemy) || !r.Enum8<ClaimVerdict>(out var verdict)) return null;
            claims[i] = new RefusedClaim(start, hit, room, enemy, verdict);
        }
        var message = new ClaimsRefusedMessage(new ValueList<RefusedClaim>(claims));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}
