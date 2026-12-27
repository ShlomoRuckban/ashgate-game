using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Requests;
using SkillbarRules = Ashgate.Combat.Skills.Skillbar;

namespace Ashgate.Online.Protocol;

/// <summary>A player's item or skill request; the server answers with a <see cref="RequestResultMessage"/> of the same sequence.</summary>
public sealed record PlayerRequestMessage(uint Sequence, PlayerRequest Request) : IMessage
{
    public const int MaxBytes = 1 + 4 + 1 + PlayerRequest.MaxPayloadBytes;

    public MessageKind Kind => MessageKind.PlayerRequest;

    public void Write(PacketWriter w)
    {
        w.U32(Sequence);
        w.Enum8(Request.Kind);
        Request.WritePayload(w);
    }

    public static IMessage? Read(PacketReader r) =>
        r.U32(out var sequence) && PlayerRequest.Read(r) is { } request ? new PlayerRequestMessage(sequence, request) : null;
}

/// <summary>
/// The server's answer to one request: done or the refusal (with the freeze reason for a frozen player or item), the
/// player's revision after it, and what the client shows about it (a new slot, an enhancement roll, an opened chest's
/// items). A request that changed something is followed by the new state.
/// </summary>
public sealed record RequestResultMessage(
    uint Sequence,
    RequestKind RequestKind,
    RequestRefusal Refusal,
    FreezeReason Freeze,
    long Revision,
    int Slot,
    EnhanceOutcome? Enhance,
    IReadOnlyList<ItemInstance> Opened) : IMessage
{
    /// <summary>A chest holds at most one item per inventory slot (chest table sanitizing).</summary>
    public const int MaxOpenedItems = ItemTuning.MaxInventorySlots;

    public const int MaxBytes = 1 + 4 + 1 + 1 + 1 + 8 + 4 + 1 + (1 + 1 + 1 + 4) + 2 + MaxOpenedItems * ItemWire.ItemBytes;

    public IReadOnlyList<ItemInstance> Opened { get; init; } = ValueList<ItemInstance>.Of(Opened);

    public MessageKind Kind => MessageKind.RequestResult;

    public void Write(PacketWriter w)
    {
        if (Revision < 0 || Slot < -1) w.Fail(RefusalReason.OutOfRange);
        w.U32(Sequence);
        w.Enum8(RequestKind);
        w.Enum8(Refusal);
        w.Enum8(Freeze);
        w.I64(Revision);
        w.I32(Slot);
        if (Enhance is { } e)
        {
            if (!Level(e.LevelBefore) || !Level(e.LevelAfter) || e.MaterialsUsed < 0) w.Fail(RefusalReason.OutOfRange);
            w.U8(1);
            w.U8(e.Succeeded ? (byte)1 : (byte)0);
            w.U8((byte)Math.Clamp(e.LevelBefore, 0, byte.MaxValue));
            w.U8((byte)Math.Clamp(e.LevelAfter, 0, byte.MaxValue));
            w.I32(e.MaterialsUsed);
        }
        else w.U8(0);
        ItemWire.Count(w, Opened.Count, MaxOpenedItems);
        foreach (var item in Opened) ItemWire.Item(w, item);
    }

    private static bool Level(int level) => level >= 0 && level <= EnhancementTuning.MaxMaxLevel;

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var sequence) || !r.Enum8<RequestKind>(out var kind) || !r.Enum8<RequestRefusal>(out var refusal)
            || !r.Enum8<FreezeReason>(out var freeze) || !r.I64(out var revision) || !r.I32(out var slot) || !r.U8(out var hasEnhance)) return null;
        if (revision < 0 || slot < -1 || hasEnhance > 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        EnhanceOutcome? enhance = null;
        if (hasEnhance == 1)
        {
            if (!r.U8(out var succeeded) || !r.U8(out var before) || !r.U8(out var after) || !r.I32(out var materials)) return null;
            if (succeeded > 1 || !Level(before) || !Level(after) || materials < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
            enhance = new EnhanceOutcome(succeeded == 1, before, after, materials);
        }
        if (!ItemWire.Count(r, MaxOpenedItems, out var count)) return null;
        var opened = new ItemInstance[count];
        for (var i = 0; i < count; i++)
            if (ItemWire.Item(r) is { } item) opened[i] = item; else return null;
        return new RequestResultMessage(sequence, kind, refusal, freeze, revision, slot, enhance, new ValueList<ItemInstance>(opened));
    }
}

/// <summary>
/// One placed or held item and its slot (a bag or rune board slot number, 0-based); <paramref name="Unusable"/>: a loaded item
/// that doesn't fit the current data, kept as stored (it can't be used, moved or counted).
/// </summary>
public sealed record SlotItem(int Slot, ItemInstance Item, bool Unusable = false);

/// <summary>One worn item and its equipment slot id; <paramref name="Unusable"/> as in <see cref="SlotItem"/>.</summary>
public sealed record WornItem(string Slot, ItemInstance Item, bool Unusable = false);

/// <summary>
/// A player's items as the server holds them, blanked as the backend blanks them for players (assumption 19): bag, worn gear
/// and rune board with every item's id, level, count and whether it is unusable, and the pending chests as a count only (no
/// contents before a chest is opened, no enhancement generator). Slots are listed in increasing order, each once.
/// <paramref name="KeptAside"/> counts the stored items a load kept aside past the data's slot counts (bag, worn and board),
/// which aren't sent: they can't be used, but they stay stored.
/// </summary>
public sealed record ItemStateMessage(long Revision, IReadOnlyList<SlotItem> Bag, IReadOnlyList<WornItem> Equipment, IReadOnlyList<SlotItem> Runes, int ChestCount,
    int KeptAside = 0) : IMessage
{
    public const int MaxEquipmentSlots = 32;

    /// <summary>About 53 KB (the largest player state the M8.1a catalog limit was sized for).</summary>
    public const int MaxBytes = 1 + 8
        + 2 + ItemTuning.MaxInventorySlots * (2 + ItemWire.ItemBytes + 1)
        + 1 + MaxEquipmentSlots * (2 + ItemWire.MaxEquipmentSlotIdBytes + ItemWire.ItemBytes + 1)
        + 1 + ItemTuning.MaxRuneBoardSlots * (2 + ItemWire.ItemBytes + 1)
        + 2 + 2;

    public IReadOnlyList<SlotItem> Bag { get; init; } = ValueList<SlotItem>.Of(Bag);
    public IReadOnlyList<WornItem> Equipment { get; init; } = ValueList<WornItem>.Of(Equipment);
    public IReadOnlyList<SlotItem> Runes { get; init; } = ValueList<SlotItem>.Of(Runes);

    public MessageKind Kind => MessageKind.ItemState;

    public void Write(PacketWriter w)
    {
        if (Revision < 0 || ChestCount < 0 || ChestCount > ushort.MaxValue || KeptAside < 0 || KeptAside > ushort.MaxValue) w.Fail(RefusalReason.OutOfRange);
        w.I64(Revision);
        WriteSlots(w, Bag, ItemTuning.MaxInventorySlots);
        ItemWire.Count(w, Equipment.Count, MaxEquipmentSlots);
        if (Equipment.Select(e => e.Slot).Distinct(StringComparer.Ordinal).Count() != Equipment.Count) w.Fail(RefusalReason.OutOfRange);
        foreach (var worn in Equipment)
        {
            w.Text(worn.Slot, 1, ItemWire.MaxEquipmentSlotIdBytes);
            ItemWire.Item(w, worn.Item);
            w.U8(worn.Unusable ? (byte)1 : (byte)0);
        }
        WriteSlots(w, Runes, ItemTuning.MaxRuneBoardSlots);
        w.U16((ushort)Math.Clamp(ChestCount, 0, ushort.MaxValue));
        w.U16((ushort)Math.Clamp(KeptAside, 0, ushort.MaxValue));
    }

    private static void WriteSlots(PacketWriter w, IReadOnlyList<SlotItem> slots, int max)
    {
        ItemWire.Count(w, slots.Count, max);
        var last = -1;
        foreach (var (slot, item, unusable) in slots)
        {
            if (slot <= last || slot >= max) w.Fail(RefusalReason.OutOfRange);
            last = slot;
            w.U16((ushort)Math.Clamp(slot, 0, ushort.MaxValue));
            ItemWire.Item(w, item);
            w.U8(unusable ? (byte)1 : (byte)0);
        }
    }

    private static ValueList<SlotItem>? ReadSlots(PacketReader r, int max)
    {
        if (!ItemWire.Count(r, max, out var count)) return null;
        var slots = new SlotItem[count];
        var last = -1;
        for (var i = 0; i < count; i++)
        {
            if (!r.U16(out var slot) || ItemWire.Item(r) is not { } item || !r.U8(out var unusable)) return null;
            if (slot <= last || slot >= max || unusable > 1) { r.Fail(RefusalReason.OutOfRange); return null; }
            last = slot;
            slots[i] = new SlotItem(slot, item, unusable == 1);
        }
        return new ValueList<SlotItem>(slots);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var revision)) return null;
        if (revision < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        if (ReadSlots(r, ItemTuning.MaxInventorySlots) is not { } bag) return null;
        if (!ItemWire.Count(r, MaxEquipmentSlots, out var wornCount)) return null;
        var worn = new WornItem[wornCount];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < wornCount; i++)
        {
            if (!r.Text(1, ItemWire.MaxEquipmentSlotIdBytes, out var slot) || ItemWire.Item(r) is not { } item || !r.U8(out var unusable)) return null;
            if (!seen.Add(slot) || unusable > 1) { r.Fail(RefusalReason.OutOfRange); return null; }
            worn[i] = new WornItem(slot, item, unusable == 1);
        }
        if (ReadSlots(r, ItemTuning.MaxRuneBoardSlots) is not { } runes || !r.U16(out var chests) || !r.U16(out var keptAside)) return null;
        return new ItemStateMessage(revision, bag, new ValueList<WornItem>(worn), runes, chests, keptAside);
    }
}

/// <summary>One learned skill: its rank and its picked modifier ids.</summary>
public sealed record LearnedSkillView(string SkillId, int Rank, IReadOnlyList<string> Modifiers)
{
    public IReadOnlyList<string> Modifiers { get; init; } = ValueList<string>.Of(Modifiers);
}

/// <summary>Points a skill's kept row holds (<c>SkillTree.Reserved</c>), at least 1.</summary>
public sealed record HeldPoints(string SkillId, int Points);

/// <summary>
/// A player's level and skill state as the server holds it: level and EXP toward the next level, points spent, the chosen
/// branch (null before the choice), every learned skill with its rank and picks (sorted by id), the skillbar's
/// <see cref="SkillbarRules.SlotCount"/> slots (null: empty), and the points held by stored rows kept as stored: each known
/// skill's share (sorted by id) and the sum for skill ids the tree doesn't know (<paramref name="HeldOther"/>). The points
/// left to spend are the level's earned points minus <paramref name="PointsSpent"/> and every held point.
/// </summary>
public sealed record SkillStateMessage(
    long Revision,
    int Level,
    long Exp,
    int PointsSpent,
    SkillSection? Branch,
    IReadOnlyList<LearnedSkillView> Learned,
    IReadOnlyList<string?> Skillbar,
    IReadOnlyList<HeldPoints>? Held = null,
    int HeldOther = 0) : IMessage
{
    /// <summary>Most learned skills one player can have (a class has fewer than this).</summary>
    public const int MaxLearned = 64;

    /// <summary>Most skills with held points: kept rows of known skills (no more than a class has).</summary>
    public const int MaxHeld = 64;

    public const int MaxModifiers = SkillLimits.MaxMilestonesCap;

    private const int IdBytes = 2 + ItemWire.MaxIdBytes;

    public const int MaxBytes = 1 + 8 + 1 + 8 + 4 + 1 + 1 + MaxLearned * (IdBytes + 1 + 1 + MaxModifiers * IdBytes) + SkillbarRules.SlotCount * IdBytes
        + 1 + MaxHeld * (IdBytes + 4) + 4;

    public IReadOnlyList<LearnedSkillView> Learned { get; init; } = ValueList<LearnedSkillView>.Of(Learned);
    public IReadOnlyList<string?> Skillbar { get; init; } = ValueList<string?>.Of(Skillbar);
    public IReadOnlyList<HeldPoints> Held { get; init; } = ValueList<HeldPoints>.Of(Held);

    /// <summary>Every held point: <see cref="Held"/>'s shares and <see cref="HeldOther"/>.</summary>
    public long HeldTotal => Held.Sum(h => (long)h.Points) + HeldOther;

    public MessageKind Kind => MessageKind.SkillState;

    public void Write(PacketWriter w)
    {
        if (Revision < 0 || Level < 1 || Level > LevelTuning.LevelCap || Exp < 0 || PointsSpent < 0
            || Branch is { } b && b is not (SkillSection.BranchA or SkillSection.BranchB)
            || Skillbar.Count != SkillbarRules.SlotCount) w.Fail(RefusalReason.OutOfRange);
        w.I64(Revision);
        w.U8((byte)Math.Clamp(Level, 0, byte.MaxValue));
        w.I64(Exp);
        w.I32(PointsSpent);
        w.U8(Branch switch { SkillSection.BranchA => 1, SkillSection.BranchB => 2, _ => 0 });
        ItemWire.Count(w, Learned.Count, MaxLearned);
        if (Learned.Select(l => l.SkillId).Distinct(StringComparer.Ordinal).Count() != Learned.Count) w.Fail(RefusalReason.OutOfRange);
        foreach (var learned in Learned)
        {
            if (learned.Rank < 1 || learned.Rank > byte.MaxValue) w.Fail(RefusalReason.OutOfRange);
            w.Text(learned.SkillId, 1, ItemWire.MaxIdBytes);
            w.U8((byte)Math.Clamp(learned.Rank, 0, byte.MaxValue));
            ItemWire.Count(w, learned.Modifiers.Count, MaxModifiers);
            foreach (var modifier in learned.Modifiers) w.Text(modifier, 1, ItemWire.MaxIdBytes);
        }
        foreach (var slot in Skillbar.Take(SkillbarRules.SlotCount)) w.Text(slot ?? "", 0, ItemWire.MaxIdBytes);
        ItemWire.Count(w, Held.Count, MaxHeld);
        if (Held.Select(h => h.SkillId).Distinct(StringComparer.Ordinal).Count() != Held.Count || HeldOther < 0) w.Fail(RefusalReason.OutOfRange);
        foreach (var held in Held)
        {
            if (held.Points < 1) w.Fail(RefusalReason.OutOfRange);
            w.Text(held.SkillId, 1, ItemWire.MaxIdBytes);
            w.I32(held.Points);
        }
        w.I32(HeldOther);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var revision) || !r.U8(out var level) || !r.I64(out var exp) || !r.I32(out var points) || !r.U8(out var branch)) return null;
        if (revision < 0 || level < 1 || level > LevelTuning.LevelCap || exp < 0 || points < 0 || branch > 2) { r.Fail(RefusalReason.OutOfRange); return null; }
        if (!ItemWire.Count(r, MaxLearned, out var count)) return null;
        var learned = new LearnedSkillView[count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            if (!r.Text(1, ItemWire.MaxIdBytes, out var id) || !r.U8(out var rank) || !ItemWire.Count(r, MaxModifiers, out var modifierCount)) return null;
            var modifiers = new string[modifierCount];
            for (var m = 0; m < modifierCount; m++)
                if (!r.Text(1, ItemWire.MaxIdBytes, out modifiers[m])) return null;
            if (rank < 1 || !seen.Add(id)) { r.Fail(RefusalReason.OutOfRange); return null; }
            learned[i] = new LearnedSkillView(id, rank, new ValueList<string>(modifiers));
        }
        var bar = new string?[SkillbarRules.SlotCount];
        for (var i = 0; i < bar.Length; i++)
        {
            if (!r.Text(0, ItemWire.MaxIdBytes, out var slot)) return null;
            bar[i] = slot.Length == 0 ? null : slot;
        }
        if (!ItemWire.Count(r, MaxHeld, out var heldCount)) return null;
        var held = new HeldPoints[heldCount];
        var heldSeen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < heldCount; i++)
        {
            if (!r.Text(1, ItemWire.MaxIdBytes, out var id) || !r.I32(out var share)) return null;
            if (share < 1 || !heldSeen.Add(id)) { r.Fail(RefusalReason.OutOfRange); return null; }
            held[i] = new HeldPoints(id, share);
        }
        if (!r.I32(out var other)) return null;
        if (other < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        SkillSection? section = branch switch { 1 => SkillSection.BranchA, 2 => SkillSection.BranchB, _ => null };
        return new SkillStateMessage(revision, level, exp, points, section, new ValueList<LearnedSkillView>(learned), new ValueList<string?>(bar),
            new ValueList<HeldPoints>(held), other);
    }
}
