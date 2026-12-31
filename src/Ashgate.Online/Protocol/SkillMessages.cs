using Ashgate.Combat.Skills;

namespace Ashgate.Online.Protocol;

/// <summary>Why the dungeon server refused a skill start, in the order it checks them. Values never change meaning.</summary>
public enum SkillRefusalReason : byte
{
    /// <summary>Stamped inside an unacknowledged or just-acknowledged forced state's cancel window.</summary>
    ForcedState = 1,

    /// <summary>
    /// Not learned on the server's record, a passive, or an id the class doesn't have. A skill of the branch not chosen is never
    /// learned: the tree forgets a branch's skills when the branch changes.
    /// </summary>
    NotLearned = 2,

    Cooldown = 3,

    /// <summary>An ultimate without a full Wrath gauge.</summary>
    WrathNotFull = 4,

    /// <summary>Not enough MP for this use's cost.</summary>
    ShortMp = 5,
}

/// <summary>
/// The server refused the skill start the owner reported on its own tick <see cref="OwnTick"/>: the client cancels its prediction
/// of that use (no hits land) and shows "Not ready". The server's MP, cooldowns and Wrath follow in a <see cref="SkillResourcesMessage"/>.
/// </summary>
public sealed record SkillRefusedMessage(long OwnTick, string SkillId, SkillRefusalReason Reason) : IMessage
{
    public const int MaxBytes = 1 + 8 + 2 + ItemWire.MaxIdBytes + 1;

    public MessageKind Kind => MessageKind.SkillRefused;

    public void Write(PacketWriter w)
    {
        if (OwnTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.I64(OwnTick);
        w.Text(SkillId, 1, ItemWire.MaxIdBytes);
        w.Enum8(Reason);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var own) || !r.Text(1, ItemWire.MaxIdBytes, out var id) || !r.Enum8<SkillRefusalReason>(out var reason)) return null;
        if (own < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new SkillRefusedMessage(own, id, reason);
    }
}

/// <summary>A running skill cooldown: server ticks left (at least 1) of its whole length.</summary>
public sealed record CooldownEntry(string SkillId, int TicksLeft, int Length)
{
    public const int Bytes = 2 + ItemWire.MaxIdBytes + 4 + 4;

    internal bool IsInRange => SkillId.Length > 0 && TicksLeft >= 1 && Length >= TicksLeft;
}

/// <summary>
/// The server's MP, running cooldowns and Wrath for one player as of server tick <see cref="ServerTick"/>: sent with a reconnect's
/// welcome, after a refused skill and whenever the client's copy may have drifted, so the client shows the server's values (a fresh
/// client starts with full MP, an empty gauge and every cooldown ready). The buff names its ultimate (empty without one).
/// </summary>
public sealed record SkillResourcesMessage(
    long ServerTick,
    int Mp,
    int MaxMp,
    bool WrathUnlocked,
    int Wrath,
    int WrathMax,
    string BuffSkillId,
    int BuffTicksLeft,
    ValueList<CooldownEntry> Cooldowns) : IMessage
{
    /// <summary>Most cooldowns one message carries (a class has fewer skills than this).</summary>
    public const int MaxCooldowns = SkillStateMessage.MaxLearned;

    public const int MaxBytes = 1 + 8 + 4 + 4 + 1 + 4 + 4 + 2 + ItemWire.MaxIdBytes + 4 + 1 + MaxCooldowns * CooldownEntry.Bytes;

    public MessageKind Kind => MessageKind.SkillResources;

    private bool IsInRange =>
        ServerTick >= 0 && MaxMp >= 0 && Mp >= 0 && Mp <= MaxMp && WrathMax >= 1 && Wrath >= 0 && Wrath <= WrathMax && (WrathUnlocked || Wrath == 0)
        && BuffTicksLeft >= 0 && BuffTicksLeft <= UltimateBuff.MaxDurationTicks && (BuffSkillId.Length == 0) == (BuffTicksLeft == 0)
        && Cooldowns.Count <= MaxCooldowns && Cooldowns.All(c => c.IsInRange)
        && Cooldowns.Select(c => c.SkillId).Distinct(StringComparer.Ordinal).Count() == Cooldowns.Count;

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(ServerTick);
        w.I32(Mp);
        w.I32(MaxMp);
        w.U8(WrathUnlocked ? (byte)1 : (byte)0);
        w.I32(Wrath);
        w.I32(WrathMax);
        w.Text(BuffSkillId, 0, ItemWire.MaxIdBytes);
        w.I32(BuffTicksLeft);
        w.U8((byte)Math.Min(Cooldowns.Count, MaxCooldowns));
        foreach (var c in Cooldowns.Take(MaxCooldowns))
        {
            w.Text(c.SkillId, 1, ItemWire.MaxIdBytes);
            w.I32(c.TicksLeft);
            w.I32(c.Length);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.I32(out var mp) || !r.I32(out var maxMp) || !r.U8(out var unlocked) || !r.I32(out var wrath)
            || !r.I32(out var wrathMax) || !r.Text(0, ItemWire.MaxIdBytes, out var buff) || !r.I32(out var buffTicks) || !r.U8(out var count)) return null;
        if (unlocked > 1 || count > MaxCooldowns) { r.Fail(RefusalReason.OutOfRange); return null; }
        var cooldowns = new CooldownEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.Text(1, ItemWire.MaxIdBytes, out var id) || !r.I32(out var left) || !r.I32(out var length)) return null;
            cooldowns[i] = new CooldownEntry(id, left, length);
        }
        var message = new SkillResourcesMessage(tick, mp, maxMp, unlocked == 1, wrath, wrathMax, buff, buffTicks, new ValueList<CooldownEntry>(cooldowns));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}
