using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Requests;

/// <summary>
/// What a player asks the server to do with their items or skills. Fixed ids: an id is never reused. Changing the branch
/// is not a request (it is a Dev command), so a client can't send it.
/// </summary>
public enum RequestKind : byte
{
    Equip = 1,
    Unequip = 2,
    Split = 3,
    Drop = 4,
    Enhance = 5,
    OpenChest = 6,
    PlaceRune = 7,
    RemoveRune = 8,
    Unlock = 9,
    RankUp = 10,
    PickModifier = 11,
    ChooseBranch = 12,
    ResetTree = 13,
    SetSkillbarSlot = 14,
    ClearSkillbarSlot = 15,
}

/// <summary>
/// One request. Items are named by their instance id, never by a slot, and the server checks the id against the sender's
/// own items. Nothing in a request says whether a run is going, where the player is or what level they are: the server
/// takes those from its own state.
/// </summary>
public abstract record PlayerRequest
{
    public abstract RequestKind Kind { get; }

    /// <summary>Bytes of the largest request payload (a modifier pick with two full ids).</summary>
    public const int MaxPayloadBytes = 2 * (2 + ItemWire.MaxIdBytes);

    internal abstract void WritePayload(PacketWriter w);

    internal static PlayerRequest? Read(PacketReader r)
    {
        if (!r.Enum8<RequestKind>(out var kind)) return null;
        switch (kind)
        {
            case RequestKind.Equip: return ReadId(r, id => new EquipRequest(id));
            case RequestKind.Unequip: return ReadId(r, id => new UnequipRequest(id));
            case RequestKind.Enhance: return ReadId(r, id => new EnhanceRequest(id));
            case RequestKind.PlaceRune: return ReadId(r, id => new PlaceRuneRequest(id));
            case RequestKind.RemoveRune: return ReadId(r, id => new RemoveRuneRequest(id));
            case RequestKind.Split: return ReadId(r, id => r.I32(out var count) ? new SplitRequest(id, count) : null);
            case RequestKind.Drop: return ReadId(r, id => r.I32(out var count) ? new DropRequest(id, count) : null);
            case RequestKind.OpenChest:
                if (!r.I32(out var index)) return null;
                if (index < -1) { r.Fail(RefusalReason.OutOfRange); return null; }
                return new OpenChestRequest(index == -1 ? null : index);
            case RequestKind.Unlock: return r.Text(1, ItemWire.MaxIdBytes, out var unlock) ? new UnlockRequest(unlock) : null;
            case RequestKind.RankUp: return r.Text(1, ItemWire.MaxIdBytes, out var rankUp) ? new RankUpRequest(rankUp) : null;
            case RequestKind.PickModifier:
                return r.Text(1, ItemWire.MaxIdBytes, out var skill) && r.Text(1, ItemWire.MaxIdBytes, out var modifier)
                    ? new PickModifierRequest(skill, modifier) : null;
            case RequestKind.ChooseBranch:
                if (!r.U8(out var section)) return null;
                if (!Enum.IsDefined((SkillSection)section)) { r.Fail(RefusalReason.OutOfRange); return null; }
                return new ChooseBranchRequest((SkillSection)section);
            case RequestKind.ResetTree: return new ResetTreeRequest();
            case RequestKind.SetSkillbarSlot:
                return r.U8(out var slot) && r.Text(1, ItemWire.MaxIdBytes, out var skillId) ? new SetSkillbarSlotRequest(slot, skillId) : null;
            case RequestKind.ClearSkillbarSlot: return r.U8(out var cleared) ? new ClearSkillbarSlotRequest(cleared) : null;
            default:
                r.Fail(RefusalReason.OutOfRange);
                return null;
        }
    }

    private static PlayerRequest? ReadId(PacketReader r, Func<long, PlayerRequest?> make)
    {
        if (!r.I64(out var id)) return null;
        if (id < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return make(id);
    }

    private protected static void WriteId(PacketWriter w, long id)
    {
        if (id < 1) w.Fail(RefusalReason.OutOfRange);
        w.I64(id);
    }

    private protected static void WriteSlot(PacketWriter w, int slot)
    {
        if (slot < 0 || slot > byte.MaxValue) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Clamp(slot, 0, byte.MaxValue));
    }
}

/// <summary>Wear the bag item <paramref name="ItemId"/>; gear already in its slot goes into the bag slot it came from.</summary>
public sealed record EquipRequest(long ItemId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.Equip;
    internal override void WritePayload(PacketWriter w) => WriteId(w, ItemId);
}

/// <summary>Take the worn item <paramref name="ItemId"/> off into the first free bag slot.</summary>
public sealed record UnequipRequest(long ItemId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.Unequip;
    internal override void WritePayload(PacketWriter w) => WriteId(w, ItemId);
}

/// <summary>Split <paramref name="Count"/> off the bag stack <paramref name="ItemId"/> into the first free slot.</summary>
public sealed record SplitRequest(long ItemId, int Count) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.Split;
    internal override void WritePayload(PacketWriter w)
    {
        WriteId(w, ItemId);
        w.I32(Count);
    }
}

/// <summary>Drop <paramref name="Count"/> of the bag item <paramref name="ItemId"/> to the floor at the player's feet.</summary>
public sealed record DropRequest(long ItemId, int Count) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.Drop;
    internal override void WritePayload(PacketWriter w)
    {
        WriteId(w, ItemId);
        w.I32(Count);
    }
}

/// <summary>One enhancement attempt on the gear <paramref name="ItemId"/>, in the bag or worn.</summary>
public sealed record EnhanceRequest(long ItemId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.Enhance;
    internal override void WritePayload(PacketWriter w) => WriteId(w, ItemId);
}

/// <summary>
/// Open the pending reward chest at <paramref name="Index"/> (oldest first, 0-based), or with null the oldest one that fits
/// and touches no frozen stack, as the inventory window's Open chest button did. When none does, null answers the frozen
/// stack's refusal if one stopped a chest that fits, else <see cref="RequestRefusal.InventoryFull"/> if any chest lacks only
/// room, else the oldest chest's own refusal.
/// </summary>
public sealed record OpenChestRequest(int? Index) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.OpenChest;
    internal override void WritePayload(PacketWriter w)
    {
        if (Index < 0) w.Fail(RefusalReason.OutOfRange);
        w.I32(Index ?? -1);
    }
}

/// <summary>Place the bag rune <paramref name="ItemId"/> on the rune board.</summary>
public sealed record PlaceRuneRequest(long ItemId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.PlaceRune;
    internal override void WritePayload(PacketWriter w) => WriteId(w, ItemId);
}

/// <summary>Take the placed rune <paramref name="ItemId"/> off the board into the first free bag slot.</summary>
public sealed record RemoveRuneRequest(long ItemId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.RemoveRune;
    internal override void WritePayload(PacketWriter w) => WriteId(w, ItemId);
}

public sealed record UnlockRequest(string SkillId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.Unlock;
    internal override void WritePayload(PacketWriter w) => w.Text(SkillId, 1, ItemWire.MaxIdBytes);
}

public sealed record RankUpRequest(string SkillId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.RankUp;
    internal override void WritePayload(PacketWriter w) => w.Text(SkillId, 1, ItemWire.MaxIdBytes);
}

/// <summary>Pick one of a reached milestone's modifiers for <paramref name="SkillId"/>.</summary>
public sealed record PickModifierRequest(string SkillId, string ModifierId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.PickModifier;
    internal override void WritePayload(PacketWriter w)
    {
        w.Text(SkillId, 1, ItemWire.MaxIdBytes);
        w.Text(ModifierId, 1, ItemWire.MaxIdBytes);
    }
}

/// <summary>Choose the advanced branch (final: a second choice is refused).</summary>
public sealed record ChooseBranchRequest(SkillSection Branch) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.ChooseBranch;
    internal override void WritePayload(PacketWriter w)
    {
        if (!Enum.IsDefined(Branch) || (int)Branch > byte.MaxValue) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Clamp((int)Branch, 0, byte.MaxValue));
    }
}

/// <summary>Refund every point and clear every pick (refused during a run).</summary>
public sealed record ResetTreeRequest : PlayerRequest
{
    public override RequestKind Kind => RequestKind.ResetTree;
    internal override void WritePayload(PacketWriter w) { }
}

/// <summary>Put the learned <paramref name="SkillId"/> in skillbar slot <paramref name="Slot"/> (1 to 9).</summary>
public sealed record SetSkillbarSlotRequest(int Slot, string SkillId) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.SetSkillbarSlot;
    internal override void WritePayload(PacketWriter w)
    {
        WriteSlot(w, Slot);
        w.Text(SkillId, 1, ItemWire.MaxIdBytes);
    }
}

/// <summary>Empty skillbar slot <paramref name="Slot"/> (1 to 9).</summary>
public sealed record ClearSkillbarSlotRequest(int Slot) : PlayerRequest
{
    public override RequestKind Kind => RequestKind.ClearSkillbarSlot;
    internal override void WritePayload(PacketWriter w) => WriteSlot(w, Slot);
}
