using Ashgate.Combat.Items;

namespace Ashgate.Online.Protocol;

/// <summary>
/// How an item and the other shared fields of the request and state messages go on the wire. An item is its id, definition
/// id, rarity, enhancement level and count, like the backend's item rows.
/// </summary>
public static class ItemWire
{
    /// <summary>Definition, skill and modifier ids (the backend's definition id limit).</summary>
    public const int MaxIdBytes = 64;

    /// <summary>Equipment slot ids (the backend's limit).</summary>
    public const int MaxEquipmentSlotIdBytes = 32;

    /// <summary>Bytes of one item: id, definition id with its length, rarity, level, count.</summary>
    public const int ItemBytes = 8 + 2 + MaxIdBytes + 1 + 1 + 4;

    public static void Item(PacketWriter w, ItemInstance item)
    {
        if (item.Id < 1 || !Enum.IsDefined(item.Rarity) || item.Level < 0 || item.Level > EnhancementTuning.MaxMaxLevel || item.Count < 1)
            w.Fail(RefusalReason.OutOfRange);
        w.I64(item.Id);
        w.Text(item.DefinitionId, 1, MaxIdBytes);
        w.U8((byte)item.Rarity);
        w.U8((byte)Math.Clamp(item.Level, 0, byte.MaxValue));
        w.I32(item.Count);
    }

    public static ItemInstance? Item(PacketReader r)
    {
        if (!r.I64(out var id) || !r.Text(1, MaxIdBytes, out var definition) || !r.U8(out var rarity) || !r.U8(out var level)
            || !r.I32(out var count)) return null;
        if (id < 1 || !Enum.IsDefined((Rarity)rarity) || level > EnhancementTuning.MaxMaxLevel || count < 1)
        {
            r.Fail(RefusalReason.OutOfRange);
            return null;
        }
        return new ItemInstance(id, definition, (Rarity)rarity) { Level = level, Count = count };
    }

    /// <summary>A count field that must be at most <paramref name="max"/> (one byte when <paramref name="max"/> fits one, else two).</summary>
    public static void Count(PacketWriter w, int count, int max)
    {
        if (count < 0 || count > max) w.Fail(RefusalReason.OutOfRange);
        var clamped = Math.Clamp(count, 0, max);
        if (max <= byte.MaxValue) w.U8((byte)clamped);
        else w.U16((ushort)clamped);
    }

    public static bool Count(PacketReader r, int max, out int count)
    {
        count = 0;
        if (max <= byte.MaxValue)
        {
            if (!r.U8(out var small)) return false;
            count = small;
        }
        else
        {
            if (!r.U16(out var wide)) return false;
            count = wide;
        }
        return count <= max || r.Fail(RefusalReason.OutOfRange);
    }
}
