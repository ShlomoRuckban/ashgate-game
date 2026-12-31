using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;

namespace Ashgate.Online.Protocol;

/// <summary>How a hit on a player moves it. Values never change meaning.</summary>
public enum ReactionKind : byte
{
    /// <summary>A flinch, pushed by the hit's knockback.</summary>
    Flinch = 1,

    /// <summary>Knocked down (<see cref="HitReaction.KnocksDown"/>), then the get-up: every attack passes over it meanwhile.</summary>
    Knockdown = 2,
}

/// <summary>
/// A player's hit reaction as the server holds it: its kind, the own tick it starts on (the hit's tick on the player's own
/// timeline), the hit-stop, the knockback's ground direction (unit length, or zero), metres and ticks after the hit-stop, and its
/// whole length in own ticks (hit-stop, knockback or knockdown, get-up). While it runs the player starts nothing (hitstun).
/// </summary>
public readonly record struct ReactionState(ReactionKind Kind, long FromTick, int HitStopTicks, float PushX, float PushZ, float Distance, int KnockbackTicks, int Ticks)
{
    public const int Bytes = 1 + 8 + 1 + 4 + 4 + 4 + 1 + 2;

    /// <summary>The longest reaction: the longest hit-stop, knockback, knockdown and get-up together, rounded up.</summary>
    public const int MaxTicks = 2 * ReactionTuning.MaxTicks + HitReaction.MaxHitStopTicks + HitReaction.MaxKnockbackTicks;

    /// <summary>The first own tick after the reaction.</summary>
    public long EndTick => FromTick + Ticks;

    /// <summary>
    /// The metres of knockback done by the end of own tick <paramref name="tick"/>, spread evenly over the knockback's ticks after the
    /// hit-stop (its first tick moves).
    /// </summary>
    public float DistanceAt(long tick)
    {
        if (KnockbackTicks <= 0) return Distance;
        var moving = tick - FromTick - HitStopTicks + 1;
        return Distance * Math.Clamp(moving / (float)KnockbackTicks, 0f, 1f);
    }

    internal bool IsInRange => Enum.IsDefined(Kind) && FromTick >= 0 && HitStopTicks is >= 0 and <= HitReaction.MaxHitStopTicks
        && float.IsFinite(PushX) && float.IsFinite(PushZ) && PushX * PushX + PushZ * PushZ <= 1.0001f
        && float.IsFinite(Distance) && Distance is >= 0 and <= HitReaction.MaxKnockbackDistance
        && KnockbackTicks is >= 0 and <= HitReaction.MaxKnockbackTicks && Ticks is >= 1 and <= MaxTicks;

    internal void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Kind);
        w.I64(FromTick);
        w.U8((byte)Math.Clamp(HitStopTicks, 0, byte.MaxValue));
        w.F32(PushX);
        w.F32(PushZ);
        w.F32(Distance);
        w.U8((byte)Math.Clamp(KnockbackTicks, 0, byte.MaxValue));
        w.U16((ushort)Math.Clamp(Ticks, 0, ushort.MaxValue));
    }

    internal static ReactionState? Read(PacketReader r)
    {
        if (!r.Enum8<ReactionKind>(out var kind) || !r.I64(out var from) || !r.U8(out var stop) || !r.F32(out var x) || !r.F32(out var z)
            || !r.F32(out var distance) || !r.U8(out var knock) || !r.U16(out var ticks)) return null;
        var state = new ReactionState(kind, from, stop, x, z, distance, knock, ticks);
        if (!state.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return state;
    }

    // An optional reaction: a byte saying whether one follows.
    internal static void WriteOptional(PacketWriter w, ReactionState? reaction)
    {
        w.U8(reaction is null ? (byte)0 : (byte)1);
        reaction?.Write(w);
    }

    internal static bool ReadOptional(PacketReader r, out ReactionState? reaction)
    {
        reaction = null;
        if (!r.U8(out var present)) return false;
        if (present > 1) return r.Fail(RefusalReason.OutOfRange);
        if (present == 0) return true;
        reaction = Read(r);
        return reaction is not null;
    }
}

[Flags]
public enum PlayerHitFlags : byte
{
    None = 0,

    /// <summary>It landed on the player's super armor: reduced damage and no reaction. The client's own super armor never decides this.</summary>
    SuperArmored = 1 << 0,

    /// <summary>It took the player's last HP.</summary>
    Fatal = 1 << 1,
}

/// <summary>
/// One resolved enemy hit on a player, as every client presents it: the player, the enemy (room and id), the attack, the impact's
/// server tick (the enemy's attack timing) and the player's own tick it was judged at, the damage dealt, the outcome (a dodge, a
/// block, a perfect guard), the attack's kind, the hit-stop, the flags, the player's HP after it, and its reaction (none unless it
/// lands without super armor). The client applies it at once and cancels any action it started from <see cref="OwnTick"/> on.
/// </summary>
public readonly record struct PlayerHitEntry(
    long PlayerId,
    int Room,
    int EnemyId,
    string AttackId,
    long ImpactTick,
    long OwnTick,
    int Damage,
    HitOutcome Outcome,
    AttackKind AttackKind,
    int HitStopTicks,
    PlayerHitFlags Flags,
    int HpLeft,
    ReactionState? Reaction)
{
    public const int MaxBytes = 8 + 1 + 2 + 2 + ItemWire.MaxIdBytes + 8 + 8 + 4 + 1 + 1 + 1 + 1 + 4 + 1 + ReactionState.Bytes;

    private const PlayerHitFlags KnownFlags = PlayerHitFlags.SuperArmored | PlayerHitFlags.Fatal;

    internal bool IsInRange => PlayerId >= 1 && HitWire.EnemyInRange(Room, EnemyId) && AttackId.Length > 0 && ImpactTick >= 0 && OwnTick >= 0
        && Damage >= 0 && RoomWire.Defined(Outcome) && RoomWire.Defined(AttackKind) && HitStopTicks is >= 0 and <= HitReaction.MaxHitStopTicks
        && (Flags & ~KnownFlags) == 0 && HpLeft >= 0 && (Reaction is null || Reaction.Value.IsInRange);

    internal void Write(PacketWriter w)
    {
        w.I64(PlayerId);
        HitWire.Enemy(w, Room, EnemyId);
        w.Text(AttackId, 1, ItemWire.MaxIdBytes);
        w.I64(ImpactTick);
        w.I64(OwnTick);
        w.I32(Damage);
        w.U8((byte)Math.Clamp((int)Outcome, 0, byte.MaxValue));
        w.U8((byte)Math.Clamp((int)AttackKind, 0, byte.MaxValue));
        w.U8((byte)Math.Clamp(HitStopTicks, 0, byte.MaxValue));
        w.U8((byte)Flags);
        w.I32(HpLeft);
        ReactionState.WriteOptional(w, Reaction);
    }

    internal static PlayerHitEntry? Read(PacketReader r)
    {
        if (!r.I64(out var player) || !HitWire.Enemy(r, out var room, out var enemy) || !r.Text(1, ItemWire.MaxIdBytes, out var attack)
            || !r.I64(out var impact) || !r.I64(out var own) || !r.I32(out var damage) || !r.U8(out var outcome) || !r.U8(out var kind)
            || !r.U8(out var stop) || !r.U8(out var flags) || !r.I32(out var hp) || !ReactionState.ReadOptional(r, out var reaction)) return null;
        return new PlayerHitEntry(player, room, enemy, attack, impact, own, damage, (HitOutcome)outcome, (AttackKind)kind, stop, (PlayerHitFlags)flags, hp, reaction);
    }
}

/// <summary>
/// The enemy hits on players the server resolved on <see cref="ServerTick"/>, sent to every client in the dungeon; at most
/// <see cref="MaxHits"/>. Reliable on <see cref="HitWire.Channel"/>, in order with the players' hits on enemies.
/// </summary>
public sealed record PlayerHitsMessage(long ServerTick, ValueList<PlayerHitEntry> Hits) : IMessage
{
    public const int MaxHits = 32;

    public const int MaxBytes = 1 + 8 + 1 + MaxHits * PlayerHitEntry.MaxBytes;

    public MessageKind Kind => MessageKind.PlayerHits;

    private bool IsInRange => ServerTick >= 0 && Hits.Count is >= 1 and <= MaxHits && Hits.All(h => h.IsInRange);

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(ServerTick);
        w.U8((byte)Math.Min(Hits.Count, MaxHits));
        foreach (var h in Hits.Take(MaxHits)) h.Write(w);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.U8(out var count)) return null;
        if (count > MaxHits) { r.Fail(RefusalReason.OutOfRange); return null; }
        var hits = new PlayerHitEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (PlayerHitEntry.Read(r) is not { } h) return null;
            hits[i] = h;
        }
        var message = new PlayerHitsMessage(tick, new ValueList<PlayerHitEntry>(hits));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

/// <summary>One player's HP and life as the server holds them; <see cref="RevivesLeft"/> as <see cref="StartPoseMessage"/> counts them.</summary>
public readonly record struct PlayerVitals(long PlayerId, int Hp, int MaxHp, StartLife Life, int? RevivesLeft)
{
    public const int Bytes = 8 + 4 + 4 + 1 + 1;

    internal bool IsInRange => PlayerId >= 1 && MaxHp >= 1 && Hp >= 0 && Hp <= MaxHp && StartPoseMessage.Fits(Life, RevivesLeft)
        && (Life == StartLife.Living) == (Hp > 0);
}

/// <summary>
/// Every player's HP and life in the dungeon (the party frame, the revive panel), sent to every client when one changes; at most
/// <see cref="MaxPlayers"/>. Reliable on channel 0.
/// </summary>
public sealed record PlayerVitalsMessage(ValueList<PlayerVitals> Players) : IMessage
{
    public const int MaxPlayers = 8;

    public const int MaxBytes = 1 + 1 + MaxPlayers * PlayerVitals.Bytes;

    public MessageKind Kind => MessageKind.PlayerVitals;

    private bool IsInRange => Players.Count is >= 1 and <= MaxPlayers && Players.All(p => p.IsInRange)
        && Players.Select(p => p.PlayerId).Distinct().Count() == Players.Count;

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Min(Players.Count, MaxPlayers));
        foreach (var p in Players.Take(MaxPlayers))
        {
            w.I64(p.PlayerId);
            w.I32(p.Hp);
            w.I32(p.MaxHp);
            w.U8((byte)p.Life);
            w.U8(p.RevivesLeft is { } left ? (byte)Math.Clamp(left, 0, StartPoseMessage.MaxRevives) : StartPoseMessage.NotCounted);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U8(out var count)) return null;
        if (count > MaxPlayers) { r.Fail(RefusalReason.OutOfRange); return null; }
        var players = new PlayerVitals[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.I64(out var id) || !r.I32(out var hp) || !r.I32(out var max) || !r.U8(out var life) || !r.U8(out var left)) return null;
            players[i] = new PlayerVitals(id, hp, max, (StartLife)life, left == StartPoseMessage.NotCounted ? null : left);
        }
        var message = new PlayerVitalsMessage(new ValueList<PlayerVitals>(players));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

/// <summary>The revive panel's Revive, sent on the player's own tick <see cref="OwnTick"/>: the server decides it. Reliable on channel 0.</summary>
public sealed record ReviveRequestMessage(long OwnTick) : IMessage
{
    public const int MaxBytes = 1 + 8;

    public MessageKind Kind => MessageKind.ReviveRequest;

    public void Write(PacketWriter w)
    {
        if (OwnTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.I64(OwnTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var own)) return null;
        if (own < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new ReviveRequestMessage(own);
    }
}

/// <summary>Why the server refused a revive. Values never change meaning; later versions may add some.</summary>
public enum ReviveRefusal : byte
{
    /// <summary>The player isn't dead (living, or a revive already taken).</summary>
    NotDead = 1,

    /// <summary>Out: no revive is left this run.</summary>
    Out = 2,

    /// <summary>The run is over (cleared or failed).</summary>
    RunOver = 3,

    /// <summary>The server holds no life for the player in this run.</summary>
    NotInRun = 4,
}

/// <summary>The server refused the player's revive; the panel shows the server's life (<see cref="PlayerVitalsMessage"/>). Reliable on channel 0.</summary>
public sealed record ReviveRefusedMessage(ReviveRefusal Reason) : IMessage
{
    public const int MaxBytes = 1 + 1;

    public MessageKind Kind => MessageKind.ReviveRefused;

    public void Write(PacketWriter w)
    {
        if (!Enum.IsDefined(Reason)) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Reason);
    }

    public static IMessage? Read(PacketReader r) => r.Enum8<ReviveRefusal>(out var reason) ? new ReviveRefusedMessage(reason) : null;
}
