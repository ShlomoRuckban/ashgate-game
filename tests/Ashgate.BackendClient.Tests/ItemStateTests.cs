using System.Net;

namespace Ashgate.BackendClient.Tests;

public sealed class ItemStateTests
{
    private const string ItemsUrl = "http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/items";

    private static readonly ItemStateRequest Write = new(
        [
            new InventorySlotState(0, new ItemState(9_007_199_254_740_991, "gear.sword", Rarity.Mythic, 10, 1)),
            new InventorySlotState(7, new ItemState(5, "mat.stone", Rarity.Common, 0, 250)),
        ],
        [new EquipmentSlotState("weapon", new ItemState(3, "gear.blade", Rarity.Rare, 4, 1))],
        [new RuneBoardSlotState(2, new ItemState(4, "rune.ember", Rarity.Epic, 0, 1))],
        [new ChestState([new ChestItemState("mat.stone", Rarity.Common, 3), new ChestItemState("gear.helm", Rarity.Uncommon, 1)])],
        new RngState(ulong.MaxValue, 1UL << 63, 1, 0),
        21);

    [Fact]
    public async Task A_player_reads_items_with_the_session_and_sees_no_chest_contents_or_generator()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, Samples.PlayerItems);

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        var items = result.Value!;
        Assert.Equal(9_007_199_254_740_991, items.Inventory[0].Item.Id);
        Assert.Equal([0, 7], items.Inventory.Select(s => s.Slot));
        Assert.Equal(new EquipmentSlotState("weapon", new ItemState(3, "gear.blade", Rarity.Rare, 4, 1)), Assert.Single(items.Equipment));
        Assert.Empty(Assert.Single(items.PendingChests).Contents);
        Assert.Null(items.EnhancementRng);
        Assert.Equal(21u, items.Version);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal($"GET {ItemsUrl}", $"{sent.Method} {sent.Url}");
        Assert.Equal($"Bearer {Samples.Token}", sent.Headers["Authorization"]);
        Assert.False(sent.Headers.ContainsKey(GameServerBackendClient.KeyHeader));
        Assert.Null(sent.Body);
    }

    [Fact]
    public async Task A_player_reading_items_before_login_is_unauthorized_without_a_request()
    {
        var fake = new FakeBackend();
        using var client = fake.Player();

        Assert.Equal(BackendFailure.Unauthorized, (await client.GetItemsAsync(Samples.CharacterId)).Failure);
        Assert.Empty(fake.Sent);
    }

    [Fact]
    public async Task A_server_reads_items_with_the_key_and_every_generator_word_in_full()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.ServerItems);
        using var client = fake.Server();

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        var items = result.Value!;
        Assert.Equal(new RngState(ulong.MaxValue, 1UL << 63, 1, 0), items.EnhancementRng);
        Assert.Equal(Write.PendingChests[0].Contents, Assert.Single(items.PendingChests).Contents);
        Assert.Equal(Write.Inventory, items.Inventory);
        Assert.Equal(Write.RuneBoard, items.RuneBoard);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal($"GET {ItemsUrl}", $"{sent.Method} {sent.Url}");
        Assert.Equal(Samples.ServerKey, sent.Headers[GameServerBackendClient.KeyHeader]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
        Assert.Null(sent.Body);
    }

    [Fact]
    public async Task A_character_with_nothing_stored_reads_as_empty_lists_and_no_generator()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, """{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":1}""");
        using var client = fake.Server();

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        Assert.Empty(result.Value!.Inventory);
        Assert.Null(result.Value.EnhancementRng);
    }

    public static TheoryData<string, string> BadItemBodies => new()
    {
        { "generator word negative", Samples.ServerItems.Replace("\"s2\":1", "\"s2\":-1") },
        { "generator word above 64 bits", Samples.ServerItems.Replace("18446744073709551615", "18446744073709551616") },
        { "generator word as a string", Samples.ServerItems.Replace("\"s2\":1", "\"s2\":\"1\"") },
        { "generator word missing", Samples.ServerItems.Replace(",\"s3\":0", "") },
        { "generator missing", Samples.ServerItems.Replace("\"enhancementRng\":{\"s0\":18446744073709551615,\"s1\":9223372036854775808,\"s2\":1,\"s3\":0},", "") },
        { "unknown rarity", Samples.ServerItems.Replace("\"Mythic\"", "\"Legendary\"") },
        { "rarity in another case", Samples.ServerItems.Replace("\"Mythic\"", "\"mythic\"") },
        { "item id above 64 bits", Samples.ServerItems.Replace("9007199254740991", "9223372036854775808") },
        { "item id with a fraction", Samples.ServerItems.Replace("\"id\":5", "\"id\":5.5") },
        { "null slot entry", Samples.ServerItems.Replace("\"runeBoard\":[", "\"runeBoard\":[null,") },
        { "null item", Samples.ServerItems.Replace("{\"slot\":2,\"item\":{\"id\":4,\"definitionId\":\"rune.ember\",\"rarity\":\"Epic\",\"level\":0,\"count\":1}}", "{\"slot\":2,\"item\":null}") },
        { "null chest row", Samples.ServerItems.Replace("\"contents\":[", "\"contents\":[null,") },
        { "chest contents null", Samples.ServerItems.Replace("\"contents\":[{\"definitionId\":\"mat.stone\",\"rarity\":\"Common\",\"count\":3},{\"definitionId\":\"gear.helm\",\"rarity\":\"Uncommon\",\"count\":1}]", "\"contents\":null") },
        { "equipment slot as a number", Samples.ServerItems.Replace("\"slot\":\"weapon\"", "\"slot\":1") },
        { "missing version", Samples.ServerItems.Replace(",\"version\":21", "") },
        { "missing list", Samples.ServerItems.Replace("\"runeBoard\":", "\"runes\":") },
    };

    [Theory]
    [MemberData(nameof(BadItemBodies))]
    public async Task An_item_body_that_breaks_the_contract_is_a_bad_response(string what, string body)
    {
        Assert.NotEqual(Samples.ServerItems, body);
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, body);
        using var client = fake.Server();

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task An_item_write_puts_the_whole_state_and_the_version_read()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Echo);
        using var client = fake.Server();

        var result = await client.SetItemsAsync(Samples.CharacterId, Write);

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(22u, result.Value!.Version);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal($"PUT {ItemsUrl}", $"{sent.Method} {sent.Url}");
        Assert.Equal(Samples.ServerItems, sent.Body);
        Assert.StartsWith("application/json", sent.ContentType);
        Assert.Equal(Samples.ServerKey, sent.Headers[GameServerBackendClient.KeyHeader]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
    }

    private static readonly string Echo = Samples.ServerItems.Replace("\"version\":21", "\"version\":22");

    [Fact]
    public async Task An_item_answer_with_the_slots_in_another_order_holds_the_write()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Echo);
        using var client = fake.Server();
        var reversed = Write with { Inventory = Write.Inventory.Reverse().ToArray() };

        var result = await client.SetItemsAsync(Samples.CharacterId, reversed);

        Assert.True(result.IsOk, result.ToString());
    }

    [Theory]
    [InlineData("\"rarity\":\"Mythic\"", "\"rarity\":\"Epic\"", "another rarity")]
    [InlineData("\"level\":10", "\"level\":9", "another level")]
    [InlineData("\"count\":250", "\"count\":249", "another count")]
    [InlineData("\"id\":5,", "\"id\":6,", "another id")]
    [InlineData("\"definitionId\":\"gear.blade\"", "\"definitionId\":\"gear.axe\"", "another definition")]
    [InlineData("\"slot\":7", "\"slot\":8", "another inventory slot")]
    [InlineData("\"slot\":\"weapon\"", "\"slot\":\"offhand\"", "another equipment slot")]
    [InlineData("\"slot\":2", "\"slot\":3", "another rune slot")]
    [InlineData(",{\"definitionId\":\"gear.helm\",\"rarity\":\"Uncommon\",\"count\":1}", "", "a dropped chest row")]
    [InlineData("{\"definitionId\":\"mat.stone\",\"rarity\":\"Common\",\"count\":3},{\"definitionId\":\"gear.helm\",\"rarity\":\"Uncommon\",\"count\":1}", "{\"definitionId\":\"gear.helm\",\"rarity\":\"Uncommon\",\"count\":1},{\"definitionId\":\"mat.stone\",\"rarity\":\"Common\",\"count\":3}", "chest rows in another order")]
    [InlineData("\"pendingChests\":[{", "\"pendingChests\":[{\"contents\":[{\"definitionId\":\"mat.stone\",\"rarity\":\"Common\",\"count\":1}]},{", "an extra chest")]
    [InlineData("\"s3\":0", "\"s3\":2", "another generator word")]
    [InlineData("{\"s0\":18446744073709551615,\"s1\":9223372036854775808,\"s2\":1,\"s3\":0}", "null", "no generator")]
    [InlineData(",{\"slot\":7,\"item\":{\"id\":5,\"definitionId\":\"mat.stone\",\"rarity\":\"Common\",\"level\":0,\"count\":250}}", "", "a dropped item")]
    [InlineData("\"version\":22", "\"version\":21", "the version sent")]
    public async Task An_item_answer_that_doesnt_hold_the_write_is_a_bad_response(string from, string to, string what)
    {
        Assert.Contains(from, Echo);
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Echo.Replace(from, to));
        using var client = fake.Server();

        var result = await client.SetItemsAsync(Samples.CharacterId, Write);

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task A_stale_item_write_is_a_conflict_with_the_backends_reason()
    {
        var problem = """{"title":"Character changed.","status":409,"detail":"The character was written or deleted since this version was read. Read it again and retry."}""";
        var fake = new FakeBackend().Answer(HttpStatusCode.Conflict, problem, "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetItemsAsync(Samples.CharacterId, Write);

        Assert.Equal(BackendFailure.Conflict, result.Failure);
        Assert.Contains("Character changed.", result.Message);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task A_refused_item_write_is_invalid_with_every_field_error()
    {
        var problem = """{"title":"One or more validation errors occurred.","status":400,"errors":{"inventory[0].item.level":["Enhancement level must be 0 to 20."],"pendingChests":["At most 200 pending chests, or no more than the 200 already stored."]}}""";
        var fake = new FakeBackend().Answer(HttpStatusCode.BadRequest, problem, "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetItemsAsync(Samples.CharacterId, Write);

        Assert.Equal(BackendFailure.Invalid, result.Failure);
        Assert.Equal(["inventory[0].item.level", "pendingChests"], result.Errors.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, BackendFailure.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, BackendFailure.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, BackendFailure.NotFound)]
    [InlineData(HttpStatusCode.UnprocessableEntity, BackendFailure.Rejected)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, BackendFailure.Invalid)]
    [InlineData(HttpStatusCode.RequestUriTooLong, BackendFailure.Invalid)]
    [InlineData(HttpStatusCode.RequestHeaderFieldsTooLarge, BackendFailure.Invalid)]
    [InlineData(HttpStatusCode.InternalServerError, BackendFailure.UnexpectedStatus)]
    [InlineData(HttpStatusCode.Created, BackendFailure.UnexpectedStatus)]
    public async Task Item_write_failures_map_to_their_kind(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend().Answer(status);
        using var client = fake.Server();

        var result = await client.SetItemsAsync(Samples.CharacterId, Write);

        Assert.Equal(expected, result.Failure);
        Assert.Equal((int)status, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, BackendFailure.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound, BackendFailure.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable, BackendFailure.UnexpectedStatus)]
    public async Task Item_read_failures_map_to_their_kind(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend().Answer(status).Answer(status);
        using var server = fake.Server();
        var player = new FakeBackend();
        using var playerClient = Samples.LoggedIn(player);
        player.Answer(status);

        Assert.Equal(expected, (await server.GetItemsAsync(Samples.CharacterId)).Failure);
        Assert.Equal(expected, (await playerClient.GetItemsAsync(Samples.CharacterId)).Failure);
    }

    [Fact]
    public async Task An_item_write_that_gets_no_answer_is_unreachable()
    {
        var fake = new FakeBackend().Throw(new HttpRequestException("connection refused"));
        using var client = fake.Server();

        var result = await client.SetItemsAsync(Samples.CharacterId, Write);

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.Null(result.Status);
    }

    public static TheoryData<string, ItemStateRequest> BadWrites => new()
    {
        { "null inventory", Write with { Inventory = null! } },
        { "null equipment", Write with { Equipment = null! } },
        { "null rune board", Write with { RuneBoard = null! } },
        { "null chests", Write with { PendingChests = null! } },
        { "null generator", Write with { EnhancementRng = null! } },
        { "null slot entry", Write with { Inventory = [null!] } },
        { "null item", Write with { RuneBoard = [new RuneBoardSlotState(1, null!)] } },
        { "null definition", Write with { Inventory = [new InventorySlotState(1, new ItemState(1, null!, Rarity.Common, 0, 1))] } },
        { "null equipment slot", Write with { Equipment = [new EquipmentSlotState(null!, new ItemState(1, "gear.a", Rarity.Common, 0, 1))] } },
        { "undefined rarity", Write with { Equipment = [new EquipmentSlotState("weapon", new ItemState(1, "gear.a", (Rarity)9, 0, 1))] } },
        { "null chest", Write with { PendingChests = [null!] } },
        { "null chest contents", Write with { PendingChests = [new ChestState(null!)] } },
        { "null chest row", Write with { PendingChests = [new ChestState([null!])] } },
        { "undefined chest rarity", Write with { PendingChests = [new ChestState([new ChestItemState("mat.a", (Rarity)(-1), 1)])] } },
    };

    [Theory]
    [MemberData(nameof(BadWrites))]
    public async Task A_bad_item_write_throws_before_sending(string what, ItemStateRequest state)
    {
        var fake = new FakeBackend();
        using var client = fake.Server();

        await Assert.ThrowsAsync<ArgumentException>(() => client.SetItemsAsync(Samples.CharacterId, state));
        Assert.True(fake.Sent.Count == 0, what);
    }

    [Fact]
    public async Task A_null_item_write_throws()
    {
        using var client = new FakeBackend().Server();

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.SetItemsAsync(Samples.CharacterId, null!));
    }

    [Fact]
    public async Task The_next_item_id_is_read_with_the_key()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, """{"nextId":9007199254740991}""");
        using var client = fake.Server();

        var result = await client.GetNextItemIdAsync();

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(9_007_199_254_740_991, result.Value!.NextId);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("GET http://backend.test/items/next-id", $"{sent.Method} {sent.Url}");
        Assert.Equal(Samples.ServerKey, sent.Headers[GameServerBackendClient.KeyHeader]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
        Assert.Null(sent.Body);
    }

    [Theory]
    [InlineData("""{"nextId":0}""", "zero")]
    [InlineData("""{"nextId":-4}""", "negative")]
    [InlineData("""{"nextId":"5"}""", "a string")]
    [InlineData("""{"next":5}""", "missing")]
    [InlineData("""{"nextId":null}""", "null")]
    [InlineData("""{"nextId":9223372036854775808}""", "above 64 bits")]
    [InlineData("""{"nextId":9007199254740993}""", "above 2^53")]
    [InlineData("""{"nextId":9223372036854775807}""", "the largest 64-bit value")]
    public async Task A_next_id_answer_that_cant_start_an_issuer_is_a_bad_response(string body, string what)
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, body);
        using var client = fake.Server();

        var result = await client.GetNextItemIdAsync();

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(9_007_199_254_740_992L)]
    public async Task A_next_id_from_1_to_2_to_the_53_is_accepted(long next)
    {
        Assert.Equal(9_007_199_254_740_992L, GameServerBackendClient.MaxNextItemId);
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, $$"""{"nextId":{{next}}}""");
        using var client = fake.Server();

        var result = await client.GetNextItemIdAsync();

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(next, result.Value!.NextId);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, BackendFailure.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, BackendFailure.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError, BackendFailure.UnexpectedStatus)]
    public async Task Next_id_failures_map_to_their_kind(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend().Answer(status);
        using var client = fake.Server();

        var result = await client.GetNextItemIdAsync();

        Assert.Equal(expected, result.Failure);
        Assert.Equal((int)status, result.Status);
    }

    [Theory]
    [InlineData("""{"contents":[]}""", """{"contents":[{"definitionId":"mat.stone","rarity":"Common","count":3}]}""", "chest contents")]
    [InlineData("""
        "enhancementRng":null
        """, """
        "enhancementRng":{"s0":1,"s1":2,"s2":0,"s3":0}
        """, "a generator")]
    public async Task A_player_item_read_holding_what_players_never_get_is_a_bad_response(string from, string to, string what)
    {
        Assert.Contains(from, Samples.PlayerItems);
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, Samples.PlayerItems.Replace(from, to));

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
        Assert.Null(result.Value);
    }

    // 600 chests of 500 rows with 64-character ids: about 35 MB, past the backend's 30,000,000-byte request limit.
    private static ItemStateRequest OverTheWriteLimit()
    {
        var row = new ChestItemState("mat." + new string('a', 60), Rarity.Uncommon, 9999);
        var chest = new ChestState(Enumerable.Repeat(row, 500).ToArray());
        return Write with { PendingChests = Enumerable.Repeat(chest, 600).ToArray() };
    }

    [Fact]
    public async Task An_item_write_over_the_backends_request_limit_sends_nothing_and_names_the_limit()
    {
        var fake = new FakeBackend();
        using var client = fake.Server();

        var result = await client.SetItemsAsync(Samples.CharacterId, OverTheWriteLimit());

        Assert.Equal(BackendFailure.Invalid, result.Failure);
        Assert.Null(result.Status);
        Assert.Contains("30000000-byte", result.Message);
        Assert.Empty(fake.Sent);
    }

    // An item state answer of about the given size: one chest of repeated rows.
    private static string ItemsOfSize(int bytes)
    {
        const string row = """{"definitionId":"mat.stone","rarity":"Common","count":3}""";
        var rows = string.Join(",", Enumerable.Repeat(row, bytes / (row.Length + 1)));
        return $$"""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[{{rows}}]}],"enhancementRng":null,"version":4}""";
    }

    [Fact]
    public async Task An_item_answer_above_the_general_limit_but_within_the_item_limit_is_read()
    {
        var body = ItemsOfSize(3 * BackendHttp.MaxAnswerBytes);
        Assert.InRange(body.Length, BackendHttp.MaxAnswerBytes + 1, BackendHttp.MaxItemAnswerBytes);
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, body);
        using var client = fake.Server();

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
    }

    [Fact]
    public async Task An_item_answer_over_the_item_limit_is_cut_off()
    {
        var body = ItemsOfSize(BackendHttp.MaxItemAnswerBytes + 1000);
        Assert.True(body.Length > BackendHttp.MaxItemAnswerBytes);
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, body);
        using var client = fake.Server();

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
    }

    [Fact]
    public async Task Other_answers_keep_the_general_limit_though_the_buffer_is_larger()
    {
        var huge = Samples.Character.Replace("Ember", new string('x', 2 * BackendHttp.MaxAnswerBytes));
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, huge);
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.Contains($"over {BackendHttp.MaxAnswerBytes} bytes", result.Message);
    }
}
