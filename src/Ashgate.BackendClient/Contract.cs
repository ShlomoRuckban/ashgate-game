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
