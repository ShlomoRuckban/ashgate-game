using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Ashgate.BackendClient.Tests;

/// <summary>Runs only when ASHGATE_BACKEND_URL is set; otherwise it shows as skipped, never as passed.</summary>
public sealed class LiveBackendFactAttribute : FactAttribute
{
    public const string UrlVariable = "ASHGATE_BACKEND_URL";
    public const string KeyVariable = "ASHGATE_BACKEND_SERVER_KEY";

    public LiveBackendFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UrlVariable)))
        {
            Skip = $"Live backend check: set {UrlVariable} (and {KeyVariable}) to run it against a local backend.";
        }
    }
}

/// <summary>
/// The client against a running backend (local PostgreSQL, dev login on, a game server key). Each run uses a new account
/// and character and deletes the character afterwards; the backend has no account delete, so the account stays.
/// </summary>
public sealed class LiveBackendTests
{
    [LiveBackendFact]
    public async Task The_client_works_against_a_local_backend()
    {
        var url = new Uri(Environment.GetEnvironmentVariable(LiveBackendFactAttribute.UrlVariable)!);
        var key = Environment.GetEnvironmentVariable(LiveBackendFactAttribute.KeyVariable);
        Assert.False(string.IsNullOrWhiteSpace(key), $"setup: {LiveBackendFactAttribute.KeyVariable} is required with {LiveBackendFactAttribute.UrlVariable}.");
        var options = new BackendClientOptions { BaseUrl = url };
        var suffix = Guid.NewGuid().ToString("N")[..8];

        using var player = new PlayerBackendClient(options);
        using var server = new GameServerBackendClient(options, key!);
        using var raw = new HttpClient { BaseAddress = options.NormalizedBaseUrl() };

        var login = await player.DevLoginAsync($"live_{suffix}");
        Assert.True(login.IsOk, $"dev login: {login}");
        var me = await player.GetMeAsync();
        Assert.True(me.IsOk, $"me: {me}");
        // A first login answers createdAt to 100 ns; PostgreSQL stores microseconds, so later reads can differ by under 1 µs.
        Assert.Equal(login.Value! with { CreatedAt = default }, me.Value! with { CreatedAt = default });
        Assert.True((login.Value!.CreatedAt - me.Value!.CreatedAt).Duration() < TimeSpan.FromMicroseconds(1), $"createdAt: {login.Value.CreatedAt:O} vs {me.Value.CreatedAt:O}");

        var token = player.SessionToken!;
        var created = await player.CreateCharacterAsync($"c{suffix}", CharacterClass.Warrior);
        Assert.True(created.IsOk, $"create: {created}");
        Assert.Equal(201, created.Status);
        var id = created.Value!.Id;
        BackendResult? deleted = null;
        try
        {
            Assert.Equal(1, created.Value.Level);
            var taken = await player.CreateCharacterAsync($"C{suffix}", CharacterClass.Warrior);
            Assert.True(taken.Failure == BackendFailure.Conflict, $"name taken (names ignore case): {taken}");

            var list = await player.ListCharactersAsync();
            Assert.True(list.IsOk, $"list: {list}");
            var listed = Assert.Single(list.Value!);
            Assert.Equal(id, listed.Id);
            Assert.Equal(1, listed.Level);

            var read = await player.GetCharacterAsync(id);
            Assert.True(read.IsOk, $"player read: {read}");
            Assert.Equal(listed, read.Value);

            var serverRead = await server.GetCharacterAsync(id);
            Assert.True(serverRead.IsOk, $"server read: {serverRead}");
            Assert.Equal(listed, serverRead.Value);

            var write = await server.SetProgressAsync(id, new ProgressRequest(2, 10, 5, serverRead.Value!.Version));
            Assert.True(write.IsOk, $"progress write: {write}");
            Assert.NotEqual(serverRead.Value.Version, write.Value!.Version);
            var stored = await player.GetCharacterAsync(id);
            Assert.Equal((2, 10L, 5L), (stored.Value!.Level, stored.Value.Xp, stored.Value.Currency));

            var stale = await server.SetProgressAsync(id, new ProgressRequest(3, 0, 0, serverRead.Value.Version));
            Assert.Equal(BackendFailure.Conflict, stale.Failure);

            var invalid = await server.SetProgressAsync(id, new ProgressRequest(21, 0, 0, write.Value.Version));
            Assert.Equal(BackendFailure.Invalid, invalid.Failure);
            Assert.True(invalid.Errors.ContainsKey("level"), invalid.ToString());

            var missing = await server.GetCharacterAsync(Guid.NewGuid());
            Assert.Equal(BackendFailure.NotFound, missing.Failure);

            var playerWrite = await Send(raw, HttpMethod.Put, $"characters/{id}/progress", new { level = 4, xp = 0, currency = 0, version = write.Value.Version }, bearer: token);
            Assert.Equal(HttpStatusCode.Forbidden, playerWrite.StatusCode);
            var keyOnMe = await Send(raw, HttpMethod.Get, "accounts/me", null, serverKey: key);
            Assert.Equal(HttpStatusCode.Unauthorized, keyOnMe.StatusCode);

            using var wrongKey = new GameServerBackendClient(options, "wrong-" + key);
            Assert.Equal(BackendFailure.Unauthorized, (await wrongKey.GetCharacterAsync(id)).Failure);

            // Skills: a new character has none; a branch needs level 10, and dropping below 10 needs the branch cleared first.
            var noSkills = await player.GetSkillsAsync(id);
            Assert.True(noSkills.IsOk, $"player skills read: {noSkills}");
            Assert.Null(noSkills.Value!.AdvancedClass);
            Assert.Empty(noSkills.Value.Skills);
            var level10 = await server.SetProgressAsync(id, new ProgressRequest(10, 0, 5, noSkills.Value.Version));
            Assert.True(level10.IsOk, $"level 10: {level10}");
            var lunge = new LearnedSkillState("warrior.lunge", 2, []);
            var branch = await server.SetSkillsAsync(id, new SkillStateRequest(AdvancedBranch.BranchA, [lunge], [new SkillbarSlot(1, "warrior.lunge")], level10.Value!.Version));
            Assert.True(branch.IsOk, $"skill write: {branch}");
            Assert.Equal(AdvancedBranch.BranchA, branch.Value!.AdvancedClass);
            var serverSkills = await server.GetSkillsAsync(id);
            Assert.True(serverSkills.IsOk, $"server skills read: {serverSkills}");
            Assert.Equal(branch.Value.Version, serverSkills.Value!.Version);
            Assert.Equal([new SkillbarSlot(1, "warrior.lunge")], serverSkills.Value.Skillbar);
            Assert.Equal("BranchA", (await player.GetCharacterAsync(id)).Value!.AdvancedClass);

            var staleSkills = await server.SetSkillsAsync(id, new SkillStateRequest(null, [], [], level10.Value.Version));
            Assert.Equal(BackendFailure.Conflict, staleSkills.Failure);
            var levelDown = await server.SetProgressAsync(id, new ProgressRequest(5, 0, 5, branch.Value.Version));
            Assert.Equal(BackendFailure.Rejected, levelDown.Failure);
            var cleared = await server.SetSkillsAsync(id, new SkillStateRequest(null, [lunge], [], branch.Value.Version));
            Assert.True(cleared.IsOk, $"clear branch: {cleared}");
            var levelDownAfter = await server.SetProgressAsync(id, new ProgressRequest(5, 0, 5, cleared.Value!.Version));
            Assert.True(levelDownAfter.IsOk, $"level down after clearing: {levelDownAfter}");
            var badSkill = await server.SetSkillsAsync(id, new SkillStateRequest(null, [new LearnedSkillState("Not An Id", 1, [])], [], levelDownAfter.Value!.Version));
            Assert.Equal(BackendFailure.Invalid, badSkill.Failure);

            var playerSkillWrite = await Send(raw, HttpMethod.Put, $"characters/{id}/skills", new { advancedClass = (string?)null, skills = Array.Empty<object>(), skillbar = Array.Empty<object>(), version = levelDownAfter.Value.Version }, bearer: token);
            Assert.Equal(HttpStatusCode.Forbidden, playerSkillWrite.StatusCode);

            // Items: a new character has none and no generator; a write needs the version read, and players see no chest
            // contents or generator.
            var noItems = await server.GetItemsAsync(id);
            Assert.True(noItems.IsOk, $"server items read: {noItems}");
            Assert.Empty(noItems.Value!.Inventory);
            Assert.Null(noItems.Value.EnhancementRng);
            var next = await server.GetNextItemIdAsync();
            Assert.True(next.IsOk, $"next id: {next}");
            var firstId = next.Value!.NextId;
            var state = new ItemStateRequest(
                [new InventorySlotState(3, new ItemState(firstId, "mat.stone", Rarity.Common, 0, 12))],
                [new EquipmentSlotState("weapon", new ItemState(firstId + 1, "gear.sword", Rarity.Rare, 2, 1))],
                [],
                [new ChestState([new ChestItemState("mat.stone", Rarity.Uncommon, 2)])],
                new RngState(ulong.MaxValue, 1UL << 63, 7, 0),
                noItems.Value.Version);
            var itemWrite = await server.SetItemsAsync(id, state);
            Assert.True(itemWrite.IsOk, $"item write: {itemWrite}");
            Assert.NotEqual(noItems.Value.Version, itemWrite.Value!.Version);
            var staleItems = await server.SetItemsAsync(id, state);
            Assert.Equal(BackendFailure.Conflict, staleItems.Failure);
            var playerItems = await player.GetItemsAsync(id);
            Assert.True(playerItems.IsOk, $"player items read: {playerItems}");
            Assert.Equal(state.Inventory, playerItems.Value!.Inventory);
            Assert.Empty(Assert.Single(playerItems.Value.PendingChests).Contents);
            Assert.Null(playerItems.Value.EnhancementRng);
            var serverItems = await server.GetItemsAsync(id);
            Assert.Equal(state.EnhancementRng, serverItems.Value!.EnhancementRng);
            var nextAfter = await server.GetNextItemIdAsync();
            Assert.True(nextAfter.Value!.NextId > firstId + 1, $"next id after the write: {nextAfter.Value.NextId}, wrote up to {firstId + 1}");
            var playerItemWrite = await Send(raw, HttpMethod.Put, $"characters/{id}/items", new { inventory = Array.Empty<object>(), equipment = Array.Empty<object>(), runeBoard = Array.Empty<object>(), pendingChests = Array.Empty<object>(), enhancementRng = new { s0 = 1, s1 = 1, s2 = 0, s3 = 0 }, version = itemWrite.Value.Version }, bearer: token);
            Assert.Equal(HttpStatusCode.Forbidden, playerItemWrite.StatusCode);

            // A server checking a joining player with the player's own token.
            using (var joinCheck = PlayerTokenClient.Create(options, token))
            {
                var joinMe = await joinCheck.GetMeAsync();
                Assert.True(joinMe.IsOk, $"token client me: {joinMe}");
                Assert.Equal(login.Value.Id, joinMe.Value!.Id);
                var joinList = await joinCheck.ListCharactersAsync();
                Assert.True(joinList.IsOk, $"token client list: {joinList}");
                Assert.Equal(id, Assert.Single(joinList.Value!).Id);
            }
        }
        finally
        {
            // Asserted below, so a failure in the steps above isn't hidden by a failed cleanup.
            deleted = await player.DeleteCharacterAsync(id);
        }
        Assert.True(deleted!.IsOk, $"delete: {deleted}");
        Assert.Equal(BackendFailure.NotFound, (await player.GetCharacterAsync(id)).Failure);
        Assert.Equal(BackendFailure.NotFound, (await player.DeleteCharacterAsync(id)).Failure);

        var logout = await player.LogoutAsync();
        Assert.True(logout.IsOk, $"logout: {logout}");
        var revoked = await Send(raw, HttpMethod.Get, "accounts/me", null, bearer: token);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient raw, HttpMethod method, string path, object? body, string? bearer = null, string? serverKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }
        if (serverKey is not null)
        {
            request.Headers.Add(GameServerBackendClient.KeyHeader, serverKey);
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        return await raw.SendAsync(request);
    }
}
