namespace Ashgate.BackendClient;

// Request and response bodies of the backend contract v1 (contract/backend-openapi-v1.json). Type and enum names match
// the contract's schema names, and ContractConformanceTests holds them to it.

public enum AccountRole
{
    Player,
    Moderator,
    Dev,
    Admin,
}

public enum CharacterClass
{
    Warrior,
}

public sealed record AccountResponse(Guid Id, string Name, AccountRole Role, DateTimeOffset CreatedAt);

/// <summary>The dev login's answer. The token stays inside <see cref="PlayerBackendClient"/>.</summary>
internal sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, AccountResponse Account);

/// <summary>
/// A character as the backend stores it. <see cref="Xp"/> is passed through as the backend has it.
/// <see cref="Version"/> changes with every write; a progress write sends back the one it read.
/// </summary>
public sealed record CharacterResponse(
    Guid Id,
    string Name,
    CharacterClass Class,
    string? AdvancedClass,
    int Level,
    long Xp,
    long Currency,
    DateTimeOffset CreatedAt,
    uint Version);

internal sealed record DevLoginRequest(string Name);

/// <summary>
/// A progress write: level 1 to 20, no negative XP or currency (the backend checks; a bad value is
/// <see cref="BackendFailure.Invalid"/>), and the character <see cref="Version"/> the server read. A level below 10 while
/// the character has an advanced class is <see cref="BackendFailure.Rejected"/> (the design makes the class final; a dev or
/// admin level-down clears it with a skill write first).
/// </summary>
public sealed record ProgressRequest(int Level, long Xp, long Currency, uint Version);

/// <summary>The advanced class chosen at level 10, one per skill tree branch.</summary>
public enum AdvancedBranch
{
    BranchA,
    BranchB,
}

/// <summary>A learned skill: its id, rank and the milestone modifiers picked for it.</summary>
public sealed record LearnedSkillState(string SkillId, int Rank, IReadOnlyList<string> Modifiers);

/// <summary>A filled skillbar slot (1 to 9); empty slots are left out.</summary>
public sealed record SkillbarSlot(int Slot, string SkillId);

/// <summary>
/// A character's skill tree state as stored: the advanced class, every learned skill (the basic set included) and the
/// filled skillbar slots. <see cref="Version"/> is the character's, shared with progress writes.
/// </summary>
public sealed record SkillStateResponse(AdvancedBranch? AdvancedClass, IReadOnlyList<LearnedSkillState> Skills, IReadOnlyList<SkillbarSlot> Skillbar, uint Version);

/// <summary>
/// A skill write: the whole state, every learned skill included, and the character <see cref="Version"/> last read.
/// The backend checks shape only (ids, ranks, slots, the level-10 rule); tree rules are the game server's.
/// </summary>
public sealed record SkillStateRequest(AdvancedBranch? AdvancedClass, IReadOnlyList<LearnedSkillState> Skills, IReadOnlyList<SkillbarSlot> Skillbar, uint Version);

/// <summary>A new character: a name the backend checks (unique across accounts, ignoring case) and its class.</summary>
internal sealed record CreateCharacterRequest(string Name, CharacterClass Class);

/// <summary>An item's rarity, lowest first, as the backend stores it.</summary>
public enum Rarity
{
    Common,
    Uncommon,
    Rare,
    Epic,
    Mythic,
}

/// <summary>
/// One stored item. <see cref="Id"/> is 1 to 2^53 − 1 and unique across a character's inventory, equipment and rune board;
/// <see cref="Level"/> is the enhancement level (0 for runes), <see cref="Count"/> the stack size (1 for worn gear and runes).
/// </summary>
public sealed record ItemState(long Id, string DefinitionId, Rarity Rarity, int Level, int Count);

/// <summary>A filled inventory slot (0 to 499); a slot that isn't listed is empty.</summary>
public sealed record InventorySlotState(int Slot, ItemState Item);

/// <summary>A worn item in an equipment slot (the game's slot id, such as <c>weapon</c>); a slot that isn't listed is empty.</summary>
public sealed record EquipmentSlotState(string Slot, ItemState Item);

/// <summary>A placed rune (board slot 0 to 99); a slot that isn't listed is empty.</summary>
public sealed record RuneBoardSlotState(int Slot, ItemState Item);

/// <summary>One row of an unopened reward chest. Chest items get their ids when the chest is opened.</summary>
public sealed record ChestItemState(string DefinitionId, Rarity Rarity, int Count);

/// <summary>An unopened reward chest: its rows on a game server's read (the backend stores 1 to 500), none on a player's.</summary>
public sealed record ChestState(IReadOnlyList<ChestItemState> Contents);

/// <summary>The four words of the enhancement generator, each a full unsigned 64-bit value.</summary>
public sealed record RngState(ulong S0, ulong S1, ulong S2, ulong S3);

/// <summary>
/// A character's whole item state: slots in order, pending chests oldest first. A player's read has every chest's
/// contents empty and no <see cref="EnhancementRng"/> (it would let a player predict attempts); a game server's read
/// has both, though a character that never stored a generator has none. <see cref="Version"/> is the character's,
/// shared with progress and skill writes.
/// </summary>
public sealed record ItemStateResponse(
    IReadOnlyList<InventorySlotState> Inventory,
    IReadOnlyList<EquipmentSlotState> Equipment,
    IReadOnlyList<RuneBoardSlotState> RuneBoard,
    IReadOnlyList<ChestState> PendingChests,
    RngState? EnhancementRng,
    uint Version);

/// <summary>
/// An item write: the whole state, replacing what is stored, and the character <see cref="Version"/> last read. The
/// backend checks shape and hard limits only (slot ranges, unique ids, levels, counts, the chest cap); game rules are the
/// game server's. The contract requires a generator here, so a write always sends one.
/// </summary>
public sealed record ItemStateRequest(
    IReadOnlyList<InventorySlotState> Inventory,
    IReadOnlyList<EquipmentSlotState> Equipment,
    IReadOnlyList<RuneBoardSlotState> RuneBoard,
    IReadOnlyList<ChestState> PendingChests,
    RngState EnhancementRng,
    uint Version);

/// <summary>The first item id a game server may issue: above every id any character stores, now or before.</summary>
public sealed record NextItemIdResponse(long NextId);
