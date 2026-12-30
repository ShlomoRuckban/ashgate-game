using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;

namespace Ashgate.Online.Requests;

/// <summary>
/// Why the server refused a request (<see cref="None"/>: it was done), sent to the client to show. The server's own reasons
/// come first, then one value for every reason the item, enhancement, skill tree and skillbar rules give. Fixed numbers: a
/// value is never reused.
/// </summary>
public enum RequestRefusal : byte
{
    None = 0,

    /// <summary>The player sent more requests in the last second than <see cref="RequestLimits.MaxPerSecond"/>.</summary>
    RateLimited = 1,

    /// <summary>The player is frozen (<see cref="FreezeReason"/> says why): every request is refused.</summary>
    PlayerFrozen = 2,

    /// <summary>The request would change a frozen item (<see cref="FreezeReason"/> says why).</summary>
    ItemFrozen = 3,

    /// <summary>The item id isn't one of this player's items (another player's, or none at all).</summary>
    ItemNotHeld = 4,

    /// <summary>The item is the player's but not where the request needs it (a worn item to equip, a bag item to take off).</summary>
    WrongPlace = 5,

    /// <summary>Nothing can be dropped in town (trading is the way to give an item).</summary>
    DropInTown = 6,

    /// <summary>The floor is about to be cleared (the run ended or failed), so a drop would be lost.</summary>
    FloorClosing = 7,

    // 8 was NewItemInDungeon (a dungeon made no new items before its id ranges); not reused.

    /// <summary>Nothing can be dropped in a networked dungeon yet (M8.6h's reserved slot).</summary>
    DropInDungeon = 9,

    /// <summary>
    /// The request would make new items (a split, a chest opening) and the server has too few item ids left for them: a dungeon
    /// whose ranges ran out while the town couldn't hand it another.
    /// </summary>
    NoItemIds = 10,

    /// <summary>
    /// The character's writes can't land (they stopped, or wait for good behind a blocked trade,
    /// <see cref="Storage.SaveAlertKind.TradeBlocked"/>), so no item may leave it: one given away now would exist twice after a restart.
    /// </summary>
    SavesBlocked = 11,

    // Item rules (ItemRefusal).
    UnknownItem = 20,
    InvalidItem = 21,
    AlreadyHeld = 22,
    InventoryFull = 23,
    NoSuchSlot = 24,
    EmptySlot = 25,
    BadCount = 26,
    NotEnough = 27,
    NotMaterial = 28,
    NotGear = 29,

    /// <summary>The player's level is below what the item, rune or skill needs.</summary>
    LevelTooLow = 30,
    UnknownEquipmentSlot = 31,
    NotRune = 32,
    SkillOnBoard = 33,
    BoardFull = 34,

    /// <summary>Not during a dungeon run (the rune board, enhancement and the tree reset).</summary>
    RunActive = 35,
    NoSuchChest = 36,
    ThrowLimit = 37,
    NoGroundHere = 38,

    /// <summary>A stored item that doesn't fit the current data (a loaded character's): it stays as stored and can't be used.</summary>
    Unusable = 39,

    /// <summary>The player already holds the most unopened reward chests.</summary>
    ChestCap = 40,

    // Enhancement rules (EnhanceRefusal) not shared with the item rules.
    MaxLevel = 50,
    NoChance = 51,
    UnknownMaterial = 52,
    NotEnoughMaterials = 53,

    // Skill tree rules (SkillTreeResult) not shared with the item rules.
    UnknownSkill = 60,
    AlreadyLearned = 61,
    NotLearned = 62,
    BranchLocked = 63,
    PrerequisiteMissing = 64,
    MaxRank = 65,
    PickNeeded = 66,
    NotEnoughPoints = 67,
    UnknownModifier = 68,
    MilestoneNotReached = 69,
    AlreadyPicked = 70,
    BranchAlreadyChosen = 71,
    NotABranch = 72,

    // Skillbar rules (SkillbarResult) not shared with the tree's.
    BadSlot = 80,
    NotSlottable = 81,

    /// <summary>The skillbar slot to clear is already empty.</summary>
    SlotAlreadyEmpty = 82,

    /// <summary>A rule gave a reason this table doesn't know yet (a new rule value): never expected, the tests catch it.</summary>
    Unmapped = 255,
}

/// <summary>Why an item or a player is frozen. Freezes of different reasons are held apart, so one owner can't lift another's.</summary>
public enum FreezeReason : byte
{
    None = 0,

    /// <summary>Offered in an open trade (M8.7a).</summary>
    Trade = 1,

    /// <summary>A thrown item's reserved bag slot, until someone takes it (M8.6h).</summary>
    ThrownDrop = 2,

    /// <summary>The archway's ready check and countdown, until the dungeon handoff (M8.5b).</summary>
    DungeonStart = 3,

    /// <summary>The player left and its leave save was taken: nothing after it would be stored. Lifted only if the player comes back before the save settled.</summary>
    Leaving = 4,
}

/// <summary>Turns each rule's refusal into the <see cref="RequestRefusal"/> the client is sent.</summary>
public static class RefusalMap
{
    public static RequestRefusal From(ItemRefusal refusal) => refusal switch
    {
        ItemRefusal.None => RequestRefusal.None,
        ItemRefusal.UnknownItem => RequestRefusal.UnknownItem,
        ItemRefusal.InvalidItem => RequestRefusal.InvalidItem,
        ItemRefusal.AlreadyHeld => RequestRefusal.AlreadyHeld,
        ItemRefusal.InventoryFull => RequestRefusal.InventoryFull,
        ItemRefusal.NoSuchSlot => RequestRefusal.NoSuchSlot,
        ItemRefusal.EmptySlot => RequestRefusal.EmptySlot,
        ItemRefusal.BadCount => RequestRefusal.BadCount,
        ItemRefusal.NotEnough => RequestRefusal.NotEnough,
        ItemRefusal.NotMaterial => RequestRefusal.NotMaterial,
        ItemRefusal.NotGear => RequestRefusal.NotGear,
        ItemRefusal.LevelTooLow => RequestRefusal.LevelTooLow,
        ItemRefusal.UnknownEquipmentSlot => RequestRefusal.UnknownEquipmentSlot,
        ItemRefusal.NotRune => RequestRefusal.NotRune,
        ItemRefusal.SkillOnBoard => RequestRefusal.SkillOnBoard,
        ItemRefusal.BoardFull => RequestRefusal.BoardFull,
        ItemRefusal.RunActive => RequestRefusal.RunActive,
        ItemRefusal.NoSuchChest => RequestRefusal.NoSuchChest,
        ItemRefusal.ThrowLimit => RequestRefusal.ThrowLimit,
        ItemRefusal.NoGroundHere => RequestRefusal.NoGroundHere,
        ItemRefusal.Unusable => RequestRefusal.Unusable,
        ItemRefusal.ChestCap => RequestRefusal.ChestCap,
        _ => RequestRefusal.Unmapped,
    };

    public static RequestRefusal From(EnhanceRefusal refusal) => refusal switch
    {
        EnhanceRefusal.None => RequestRefusal.None,
        EnhanceRefusal.DuringRun => RequestRefusal.RunActive,
        EnhanceRefusal.NoSuchSlot => RequestRefusal.NoSuchSlot,
        EnhanceRefusal.UnknownEquipmentSlot => RequestRefusal.UnknownEquipmentSlot,
        EnhanceRefusal.EmptySlot => RequestRefusal.EmptySlot,
        EnhanceRefusal.UnknownItem => RequestRefusal.UnknownItem,
        EnhanceRefusal.NotGear => RequestRefusal.NotGear,
        EnhanceRefusal.MaxLevel => RequestRefusal.MaxLevel,
        EnhanceRefusal.NoChance => RequestRefusal.NoChance,
        EnhanceRefusal.UnknownMaterial => RequestRefusal.UnknownMaterial,
        EnhanceRefusal.NotEnoughMaterials => RequestRefusal.NotEnoughMaterials,
        EnhanceRefusal.Unusable => RequestRefusal.Unusable,
        _ => RequestRefusal.Unmapped,
    };

    public static RequestRefusal From(SkillTreeResult result) => result switch
    {
        SkillTreeResult.Done => RequestRefusal.None,
        SkillTreeResult.UnknownSkill => RequestRefusal.UnknownSkill,
        SkillTreeResult.AlreadyLearned => RequestRefusal.AlreadyLearned,
        SkillTreeResult.NotLearned => RequestRefusal.NotLearned,
        SkillTreeResult.BranchLocked => RequestRefusal.BranchLocked,
        SkillTreeResult.LevelTooLow => RequestRefusal.LevelTooLow,
        SkillTreeResult.PrerequisiteMissing => RequestRefusal.PrerequisiteMissing,
        SkillTreeResult.MaxRank => RequestRefusal.MaxRank,
        SkillTreeResult.PickNeeded => RequestRefusal.PickNeeded,
        SkillTreeResult.NotEnoughPoints => RequestRefusal.NotEnoughPoints,
        SkillTreeResult.UnknownModifier => RequestRefusal.UnknownModifier,
        SkillTreeResult.MilestoneNotReached => RequestRefusal.MilestoneNotReached,
        SkillTreeResult.AlreadyPicked => RequestRefusal.AlreadyPicked,
        SkillTreeResult.RunActive => RequestRefusal.RunActive,
        SkillTreeResult.BranchAlreadyChosen => RequestRefusal.BranchAlreadyChosen,
        SkillTreeResult.NotABranch => RequestRefusal.NotABranch,
        _ => RequestRefusal.Unmapped,
    };

    public static RequestRefusal From(SkillbarResult result) => result switch
    {
        SkillbarResult.Done => RequestRefusal.None,
        SkillbarResult.BadSlot => RequestRefusal.BadSlot,
        SkillbarResult.NotLearned => RequestRefusal.NotLearned,
        SkillbarResult.NotSlottable => RequestRefusal.NotSlottable,
        _ => RequestRefusal.Unmapped,
    };

    private static readonly Dictionary<RequestRefusal, ItemRefusal> ItemBack = Back<ItemRefusal>(From);
    private static readonly Dictionary<RequestRefusal, EnhanceRefusal> EnhanceBack = Back<EnhanceRefusal>(From);
    private static readonly Dictionary<RequestRefusal, SkillTreeResult> TreeBack = Back<SkillTreeResult>(From);
    private static readonly Dictionary<RequestRefusal, SkillbarResult> BarBack = Back<SkillbarResult>(From);

    // Each rule maps to its own value, so the way back is one to one.
    private static Dictionary<RequestRefusal, T> Back<T>(Func<T, RequestRefusal> from) where T : struct, Enum =>
        Enum.GetValues<T>().Select(v => (From: from(v), Value: v)).Where(p => p.From != RequestRefusal.Unmapped)
            .GroupBy(p => p.From).ToDictionary(g => g.Key, g => g.First().Value);

    /// <summary>The item rule's reason that maps to <paramref name="refusal"/> (so the client can show the rule's text), or null.</summary>
    public static ItemRefusal? ToItem(RequestRefusal refusal) => ItemBack.TryGetValue(refusal, out var v) ? v : null;

    /// <summary>The enhancement rule's reason that maps to <paramref name="refusal"/>, or null.</summary>
    public static EnhanceRefusal? ToEnhance(RequestRefusal refusal) => EnhanceBack.TryGetValue(refusal, out var v) ? v : null;

    /// <summary>The skill tree rule's result that maps to <paramref name="refusal"/>, or null.</summary>
    public static SkillTreeResult? ToTree(RequestRefusal refusal) => TreeBack.TryGetValue(refusal, out var v) ? v : null;

    /// <summary>The skillbar rule's result that maps to <paramref name="refusal"/>, or null.</summary>
    public static SkillbarResult? ToSkillbar(RequestRefusal refusal) => BarBack.TryGetValue(refusal, out var v) ? v : null;
}
