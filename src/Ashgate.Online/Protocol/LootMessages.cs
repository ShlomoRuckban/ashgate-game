using Ashgate.Combat.Items;

namespace Ashgate.Online.Protocol;

/// <summary>What the server did with one R press. Fixed numbers: a value is never reused; later versions may add values.</summary>
public enum PickupVerdict : byte
{
    /// <summary>The player took a drop, whole or in part.</summary>
    Took = 1,

    /// <summary>A drop in range didn't fit the bag ("Inventory full"); it stays for the others.</summary>
    InventoryFull = 2,

    /// <summary>No drop was in pickup range of the player's pose at its own tick.</summary>
    OutOfRange = 3,

    /// <summary>Every drop in range landed after the tick the player saw (its <c>LandedTick</c> is later than the view tick).</summary>
    NotLanded = 4,

    /// <summary>Nothing taken: the drops in range went to nearer players first, or none could be taken by this player (its own throw, a frozen stack).</summary>
    Nothing = 5,

    /// <summary>Taking the drop needed a new item id and the dungeon has none left.</summary>
    NoItemIds = 6,

    /// <summary>The player left or dropped before the press settled.</summary>
    Voided = 7,

    /// <summary>The player already had a press on that view tick (the earliest is kept).</summary>
    Duplicate = 8,

    /// <summary>The player's press on a later view tick settled already.</summary>
    Late = 9,

    /// <summary>The player is frozen (leaving), so nothing can reach its bag.</summary>
    PlayerFrozen = 10,

    /// <summary>Too many of the player's presses are waiting to settle.</summary>
    TooMany = 11,
}

/// <summary>
/// The client pressed pick up (R) on its own tick <see cref="OwnTick"/> while showing the server's world as of
/// <see cref="ViewTick"/> (plan assumption 16). The server clamps both, judges the press against its own pose at the own tick,
/// and answers with a <see cref="PickUpResultMessage"/>.
/// </summary>
public sealed record PickUpMessage(long OwnTick, long ViewTick) : IMessage
{
    public const int MaxBytes = 1 + 8 + 8;

    public MessageKind Kind => MessageKind.PickUp;

    public void Write(PacketWriter w)
    {
        if (OwnTick < 0 || ViewTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.I64(OwnTick);
        w.I64(ViewTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var own) || !r.I64(out var view)) return null;
        if (own < 0 || view < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PickUpMessage(own, view);
    }
}

/// <summary>
/// The answer to the press of <see cref="OwnTick"/>: the verdict and, when it took something, the drop and how many of it
/// went into the bag (the item state follows on the same channel).
/// </summary>
public sealed record PickUpResultMessage(long OwnTick, PickupVerdict Verdict, long DropId, int Taken) : IMessage
{
    public const int MaxBytes = 1 + 8 + 1 + 8 + 4;

    public MessageKind Kind => MessageKind.PickUpResult;

    public void Write(PacketWriter w)
    {
        if (OwnTick < 0 || !Shaped(Verdict, DropId, Taken)) w.Fail(RefusalReason.OutOfRange);
        w.I64(OwnTick);
        w.Enum8(Verdict);
        w.I64(DropId);
        w.I32(Taken);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var own) || !r.Enum8<PickupVerdict>(out var verdict) || !r.I64(out var drop) || !r.I32(out var taken)) return null;
        if (own < 0 || !Shaped(verdict, drop, taken)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PickUpResultMessage(own, verdict, drop, taken);
    }

    // A take names its drop and a count; anything else names neither.
    private static bool Shaped(PickupVerdict verdict, long drop, int taken) =>
        verdict == PickupVerdict.Took ? drop >= 1 && taken >= 1 : drop == 0 && taken == 0;
}

/// <summary>One drop on the floor as clients see it: its id, the item, where it lies, the tick it landed and who threw it (0: a kill drop).</summary>
public sealed record DropEntry(long Id, ItemInstance Item, float X, float Y, float Z, long LandedTick, long ThrownBy)
{
    public const int Bytes = 8 + ItemWire.ItemBytes + 3 * 4 + 8 + 8;

    internal bool IsInRange => Id >= 1 && LandedTick >= 0 && ThrownBy >= 0 && Math.Abs(X) <= PresencePose.MaxCoordinate
        && Math.Abs(Y) <= PresencePose.MaxCoordinate && Math.Abs(Z) <= PresencePose.MaxCoordinate;
}

/// <summary>
/// Drops that landed in the client's room (kill drops with the server's scatter, thrown items), each named once. A thrown
/// item keeps its id, so the thrower's client can show the reserved bag slot as on the floor.
/// </summary>
public sealed record DropsLandedMessage(ValueList<DropEntry> Drops) : IMessage
{
    public const int MaxDrops = 64;

    public const int MaxBytes = 1 + 1 + MaxDrops * DropEntry.Bytes;

    public MessageKind Kind => MessageKind.DropsLanded;

    public void Write(PacketWriter w)
    {
        if (Drops.Count is < 1 or > MaxDrops || !Distinct(Drops.Select(d => d.Id)) || Drops.Any(d => !d.IsInRange)) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Min(Drops.Count, MaxDrops));
        foreach (var d in Drops.Take(MaxDrops))
        {
            w.I64(d.Id);
            ItemWire.Item(w, d.Item);
            w.F32(d.X);
            w.F32(d.Y);
            w.F32(d.Z);
            w.I64(d.LandedTick);
            w.I64(d.ThrownBy);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U8(out var count)) return null;
        if (count is < 1 or > MaxDrops) { r.Fail(RefusalReason.OutOfRange); return null; }
        var drops = new DropEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.I64(out var id) || ItemWire.Item(r) is not { } item || !r.F32(out var x) || !r.F32(out var y) || !r.F32(out var z)
                || !r.I64(out var landed) || !r.I64(out var thrownBy)) return null;
            drops[i] = new DropEntry(id, item, x, y, z, landed, thrownBy);
            if (!drops[i].IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        }
        if (!Distinct(drops.Select(d => d.Id))) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new DropsLandedMessage(new ValueList<DropEntry>(drops));
    }

    internal static bool Distinct(IEnumerable<long> ids)
    {
        var seen = new HashSet<long>();
        return ids.All(seen.Add);
    }
}

/// <summary>
/// One drop changed: <see cref="Left"/> of it stays on the floor (0: it is gone), taken by player <see cref="By"/> (0: nobody
/// took it, such as a thrown item back in its thrower's slot).
/// </summary>
public readonly record struct DropChange(long DropId, int Left, long By)
{
    public const int Bytes = 8 + 4 + 8;
}

/// <summary>Drops in the client's room that were taken, partly taken or removed, each named once.</summary>
public sealed record DropsChangedMessage(ValueList<DropChange> Changes) : IMessage
{
    public const int MaxChanges = 64;

    public const int MaxBytes = 1 + 1 + MaxChanges * DropChange.Bytes;

    public MessageKind Kind => MessageKind.DropsChanged;

    public void Write(PacketWriter w)
    {
        if (Changes.Count is < 1 or > MaxChanges || !Valid(Changes)) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Min(Changes.Count, MaxChanges));
        foreach (var c in Changes.Take(MaxChanges))
        {
            w.I64(c.DropId);
            w.I32(c.Left);
            w.I64(c.By);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U8(out var count)) return null;
        if (count is < 1 or > MaxChanges) { r.Fail(RefusalReason.OutOfRange); return null; }
        var changes = new DropChange[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.I64(out var id) || !r.I32(out var left) || !r.I64(out var by)) return null;
            changes[i] = new DropChange(id, left, by);
        }
        if (!Valid(changes)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new DropsChangedMessage(new ValueList<DropChange>(changes));
    }

    // A drop left in part was taken by someone; ids are drop ids, each once.
    private static bool Valid(IReadOnlyList<DropChange> changes) =>
        changes.All(c => c.DropId >= 1 && c.Left >= 0 && c.By >= 0 && (c.Left == 0 || c.By >= 1))
        && DropsLandedMessage.Distinct(changes.Select(c => c.DropId));
}
