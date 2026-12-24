using Ashgate.BackendClient;

namespace Ashgate.Online.Storage;

/// <summary>
/// Where a game server reads and writes characters: the backend's game-server calls (<see cref="BackendCharacterStore"/>)
/// or an in-memory stand-in for scenarios and CI (<see cref="MemoryCharacterStore"/>). The answers and their meanings are
/// <see cref="GameServerBackendClient"/>'s: progress, skill and item writes share one character version, a stale one is a
/// <see cref="BackendFailure.Conflict"/>, and only the failures that client names mean nothing was stored. Server code
/// writes through <see cref="CharacterSaves"/>, which keeps one write in flight per character and settles lost answers;
/// <see cref="CharacterStoreReads.ReadAllAsync"/> reads all three parts at one version. A call returns its outcome; only a
/// bad argument, the caller's cancellation or a disposed store throws.
/// </summary>
public interface ICharacterStore
{
    Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default);

    Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default);

    Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default);

    Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default);

    Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest skills, CancellationToken ct = default);

    Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest items, CancellationToken ct = default);

    /// <summary>Where a new item id issuer starts: above every id stored on any character, now or before.</summary>
    Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default);
}

/// <summary>The store over the backend: each call is the same <see cref="GameServerBackendClient"/> call. Doesn't own the client.</summary>
public sealed class BackendCharacterStore(GameServerBackendClient client) : ICharacterStore
{
    private readonly GameServerBackendClient _client = client ?? throw new ArgumentNullException(nameof(client));

    public Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default) => _client.GetCharacterAsync(id, ct);

    public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) => _client.GetSkillsAsync(id, ct);

    public Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default) => _client.GetItemsAsync(id, ct);

    public Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default) =>
        _client.SetProgressAsync(id, progress, ct);

    public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest skills, CancellationToken ct = default) =>
        _client.SetSkillsAsync(id, skills, ct);

    public Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest items, CancellationToken ct = default) =>
        _client.SetItemsAsync(id, items, ct);

    public Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default) => _client.GetNextItemIdAsync(ct);
}
