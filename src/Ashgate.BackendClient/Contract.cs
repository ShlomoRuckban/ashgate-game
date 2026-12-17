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
/// <see cref="BackendFailure.Invalid"/>), and the character <see cref="Version"/> the server read.
/// </summary>
public sealed record ProgressRequest(int Level, long Xp, long Currency, uint Version);
