using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Ashgate.BackendClient;

namespace Ashgate.Login;

/// <summary>The real <see cref="IAccountService"/>: one long-lived <see cref="PlayerBackendClient"/>, disposed with this.</summary>
public sealed class BackendAccountService(PlayerBackendClient client) : IAccountService
{
    public AccountResponse? Account => client.IsLoggedIn ? client.Account : null;

    public string? SessionToken => client.SessionToken;

    public async Task<AccountResult<AccountResponse>> DevLoginAsync(string name, CancellationToken ct) =>
        AccountResult<AccountResponse>.From(await client.DevLoginAsync(name, ct));

    public async Task<AccountResult> LogoutAsync(CancellationToken ct) => AccountResult.From(await client.LogoutAsync(ct));

    public async Task<AccountResult<IReadOnlyList<CharacterResponse>>> ListCharactersAsync(CancellationToken ct) =>
        AccountResult<IReadOnlyList<CharacterResponse>>.From(await client.ListCharactersAsync(ct));

    public async Task<AccountResult<CharacterResponse>> CreateCharacterAsync(string name, CharacterClass characterClass, CancellationToken ct) =>
        AccountResult<CharacterResponse>.From(await client.CreateCharacterAsync(name, characterClass, ct));

    public async Task<AccountResult> DeleteCharacterAsync(Guid id, CancellationToken ct) =>
        AccountResult.From(await client.DeleteCharacterAsync(id, ct));

    public async Task<AccountResult<ItemStateResponse>> GetItemsAsync(Guid characterId, CancellationToken ct) =>
        AccountResult<ItemStateResponse>.From(await client.GetItemsAsync(characterId, ct));

    public void Dispose() => client.Dispose();
}
