using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Storage;
using Ashgate.Online.Town;
using GameRarity = Ashgate.Combat.Items.Rarity;
using Rarity = Ashgate.BackendClient.Rarity;

namespace Ashgate.Online.Tests.Town;

public class TownJoinsTests
{
    private static void GiveOre(TownLease lease, TownWorld world)
    {
        var added = lease.Player.Items.Inventory.TryAdd(world.Session.Ids.Issue(TownWorld.Ore, GameRarity.Uncommon, 3));
        Assert.Equal(ItemRefusal.None, added.Refusal);
    }

    [Fact]
    public void A_checked_join_loads_the_character_once_and_sends_its_own_state()
    {
        using var world = new TownWorld();
        var hero = world.Character("Hero", level: 7);
        var (token, account) = world.Account("ann", hero);

        world.Join(2, token, hero);
        world.Run();

        var joined = world.Single<PlayerJoined>();
        Assert.Equal(2, joined.PeerId);
        Assert.False(joined.Resumed);
        Assert.True(joined.Result.Joined);
        Assert.Equal(joined.Lease.PlayerId, joined.Result.PlayerId);
        Assert.Equal(hero, joined.Result.CharacterId);
        Assert.Equal("Hero", joined.Result.CharacterName);
        Assert.Equal(7, joined.Skills.Level);
        Assert.Equal([SaveWorld.Sword.Id, TownWorld.Ore.Id], joined.Items.Bag.Select(b => b.Item.DefinitionId));
        Assert.Equal(account, joined.Lease.Account);
        Assert.Same(joined.Lease, world.Joins.LeaseOf(2));
        Assert.Same(joined.Lease, world.Joins.OnlineLeaseOf(account.AccountId));
        // The one ServerPlayer is built on the record and the session's generator.
        Assert.Same(joined.Lease.Record.Items, joined.Lease.Player.Items);
        Assert.Same(joined.Lease.Record.Tree, joined.Lease.Player.Tree);
        Assert.Same(world.Session.EnhancementOf(joined.Lease.PlayerId), joined.Lease.Player.Enhancement);
        Assert.Equal(3, world.ReadsOf(hero));
        Assert.Equal(1, world.Check.Checks);
    }

    [Fact]
    public void Joins_are_refused_until_the_item_ids_start_and_taken_once_they_did()
    {
        using var world = new TownWorld(idStart: StoreInjection.Fail(BackendFailure.Unreachable));
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);

        world.Run();
        Assert.False(world.Joins.Ready);
        world.Join(2, token, hero);
        world.Run();
        Assert.Equal(JoinRefusal.ServerStarting, world.Single<JoinRefused>().Result.Refusal);
        Assert.Equal(0, world.Check.Checks);

        world.Run(SaveTuning.DefaultIdStartRetryTicks);
        Assert.True(world.Joins.Ready);
        Assert.Equal(TownWorld.NextItemId, world.Session.Ids.Next);
        world.Join(3, token, hero);
        world.Run();
        Assert.Equal(3, world.Single<PlayerJoined>().PeerId);
    }

    [Fact]
    public void A_join_for_another_accounts_character_is_refused_and_nothing_is_read()
    {
        using var world = new TownWorld();
        var hers = world.Character("Hers");
        var mine = world.Character("Mine");
        world.Account("ann", hers);
        var (token, _) = world.Account("bob", mine);

        world.Join(2, token, hers);
        world.Run();

        var refused = world.Single<JoinRefused>();
        Assert.Equal(JoinRefusal.NotYourCharacter, refused.Result.Refusal);
        Assert.Equal(0, world.ReadsOf(hers));
        Assert.Empty(world.Joins.Leases);
        Assert.Null(world.Joins.LeaseOf(2));
    }

    [Theory]
    [InlineData("unknown_token", JoinRefusal.BadSession)]
    [InlineData("has a space", JoinRefusal.BadSession)]
    public void A_join_with_a_token_the_check_doesnt_know_is_a_bad_session(string token, JoinRefusal expected)
    {
        using var world = new TownWorld();
        var hero = world.Character();
        world.Account("ann", hero);

        world.Join(2, token, hero);
        world.Run();

        Assert.Equal(expected, world.Single<JoinRefused>().Result.Refusal);
        Assert.Equal(0, world.ReadsOf(hero));
    }

    [Fact]
    public void An_unreachable_check_refuses_the_join_without_trusting_it()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Check.FailNext();

        world.Join(2, token, hero);
        world.Run();

        Assert.Equal(JoinRefusal.CheckUnavailable, world.Single<JoinRefused>().Result.Refusal);
        Assert.Empty(world.Joins.Leases);
    }

    [Fact]
    public void A_check_that_throws_refuses_the_join_instead_of_throwing_out_of_the_tick()
    {
        var store = new MemoryCharacterStore();
        var session = new ItemSession(new ItemCatalog([SaveWorld.Sword]), () => 1);
        using var joins = new TownJoins(store, new ThrowingCheck(), session, SaveWorld.Rules);
        joins.Update(1);
        joins.Join(2, new JoinTownMessage("token_x", Guid.NewGuid()), 1);
        joins.Update(2);

        var refused = Assert.IsType<JoinRefused>(Assert.Single(joins.TakeEvents()));
        Assert.Equal(JoinRefusal.CheckUnavailable, refused.Result.Refusal);
        Assert.Contains("InvalidOperationException", refused.Detail);
    }

    private sealed class ThrowingCheck : IJoinCheck
    {
        public Task<JoinCheckResult> CheckAsync(string sessionToken, Guid characterId, CancellationToken ct) => throw new InvalidOperationException("broken check");
    }

    [Fact]
    public void A_deleted_character_is_gone_and_a_load_the_record_refuses_is_unavailable()
    {
        using var world = new TownWorld();
        var gone = world.Character("Gone");
        var broken = Guid.NewGuid();
        // Two items in one bag slot: a shape no save can have, which the load refuses.
        world.Store.Add(new CharacterResponse(broken, "Broken", CharacterClass.Warrior, null, 3, 0, 0, DateTimeOffset.UnixEpoch, 2),
            new SkillStateResponse(null, [], [], 2),
            new ItemStateResponse(
                [
                    new InventorySlotState(0, new ItemState(20, SaveWorld.Sword.Id, Rarity.Rare, 0, 1)),
                    new InventorySlotState(0, new ItemState(21, SaveWorld.Sword.Id, Rarity.Rare, 0, 1)),
                ], [], [], [], null, 2));
        var (token, _) = world.Account("ann", gone, broken);

        // Deleted after the check passed, before its read: the read finds it gone.
        world.Reads.HoldReads();
        world.Join(2, token, gone);
        world.Run();
        Assert.Equal(1, world.Joins.PendingJoins);
        world.Store.Delete(gone);
        world.Reads.ReleaseReads();
        world.RunUntil(() => world.Events.OfType<JoinRefused>().Any());
        world.Join(3, token, broken);
        world.Run();

        var refusals = world.Events.OfType<JoinRefused>().ToDictionary(r => r.PeerId, r => r.Result.Refusal);
        Assert.Equal(JoinRefusal.CharacterGone, refusals[2]);
        Assert.Equal(JoinRefusal.CharacterUnavailable, refusals[3]);
        Assert.Empty(world.Joins.Leases);
        Assert.Equal(0, world.Joins.PendingJoins);
    }

    [Fact]
    public void A_character_deleted_before_the_join_is_refused_by_the_check_as_the_backends_list_would()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, account) = world.Account("ann", hero);
        world.Store.Delete(hero);

        world.Join(2, token, hero);
        world.Run();

        // The backend's GET /characters no longer lists it, so SessionJoinCheck refuses it the same way.
        Assert.Equal(JoinRefusal.NotYourCharacter, world.Single<JoinRefused>().Result.Refusal);
        Assert.Equal(0, world.ReadsOf(hero));

        // A character made for the account after its session started is listed at the next check.
        var made = Guid.NewGuid();
        world.Store.AddNew(made, "Made");
        world.Store.SetOwner(made, account.AccountId);
        world.Join(3, token, made);
        world.Run();
        Assert.Equal(3, world.Single<PlayerJoined>().PeerId);
    }

    [Fact]
    public void A_second_join_on_the_same_connection_is_refused_and_the_first_goes_on()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);

        world.Join(2, token, hero);
        world.Join(2, token, hero);
        world.Run();
        world.Join(2, token, hero);
        world.Run();

        var already = world.Events.OfType<JoinRefused>().Where(r => r.Result.Refusal == JoinRefusal.AlreadyJoining).ToList();
        Assert.Equal(2, already.Count);
        // The first join goes on, so the glue must not close the connection for these.
        Assert.All(already, r => Assert.False(r.Close));
        Assert.Equal(2, world.Single<PlayerJoined>().PeerId);
        Assert.Equal(1, world.Check.Checks);
    }

    [Fact]
    public void Of_two_joins_of_one_account_checked_on_the_same_tick_the_newer_arrival_wins()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        var (other, _) = world.Account("bob", world.Character("Other"));
        // Two joins that left before a check: their freed slots put the later join first in the pending table's order.
        world.Join(7, other, hero);
        world.Join(8, other, hero);
        world.Leave(7);
        world.Leave(8);

        world.Join(2, token, hero);
        world.Join(3, token, hero);
        world.Run();

        Assert.Equal(3, world.Single<PlayerJoined>().PeerId);
        var refused = Assert.Single(world.Events.OfType<JoinRefused>());
        Assert.Equal((2, JoinRefusal.Replaced), (refused.PeerId, refused.Result.Refusal));
        Assert.Empty(world.Events.OfType<PeerKicked>());
    }

    [Fact]
    public void A_flood_of_extra_joins_from_a_joined_player_gets_a_few_answers_then_closes_the_connection_and_logs_once()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        Assert.True(world.Single<PlayerJoined>().Result.Joined);
        var linesBefore = world.Lines.Count;

        for (var i = 0; i < 500; i++) world.Join(2, token, hero);

        var already = world.Events.OfType<JoinRefused>().ToList();
        Assert.Equal(TownJoins.MaxExtraJoins + 1, already.Count);
        Assert.All(already, r => Assert.Equal(JoinRefusal.AlreadyJoining, r.Result.Refusal));
        Assert.All(already.Take(TownJoins.MaxExtraJoins), r => Assert.False(r.Close));
        Assert.True(already[^1].Close);
        Assert.True(world.Lines.Count - linesBefore <= 2, string.Join(" | ", world.Lines.Skip(linesBefore)));
        Assert.Equal(1, world.Check.Checks);
        // The player is still held until the close reaches the town, then it leaves as on any drop.
        Assert.NotNull(world.Joins.LeaseOf(2));
        world.Leave(2);
        world.Run();
        Assert.Single(world.Events.OfType<PlayerDeparted>());
        Assert.Equal(0, world.Joins.ClosingPeers);
    }

    [Fact]
    public void A_flood_of_extra_joins_while_joining_drops_the_join_and_closes_the_connection()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);

        for (var i = 0; i <= TownJoins.MaxExtraJoins + 1; i++) world.Join(2, token, hero);
        world.Run();

        Assert.Single(world.Events.OfType<JoinRefused>(), r => r.Close);
        Assert.Empty(world.Events.OfType<PlayerJoined>());
        Assert.Equal(0, world.Joins.PendingJoins);
        Assert.Equal(0, world.ReadsOf(hero));
    }

    [Fact]
    public void Each_joins_cancellation_source_is_disposed_once_its_call_ended()
    {
        TownWorld.TokenCheck? check = null;
        using var world = new TownWorld(wrapCheck: inner => check = new TownWorld.TokenCheck(inner));
        var hero = world.Character("Hero");
        var other = world.Character("Other");
        var (token, _) = world.Account("ann", hero);
        var (late, _) = world.Account("bob", other);

        // A join that settles disposes its source.
        world.Join(2, token, hero);
        world.Run();
        Assert.True(world.Single<PlayerJoined>().Result.Joined);
        Assert.True(TownWorld.IsDisposed(check!.Tokens[0]));

        // A join dropped mid-check is cancelled at once, and disposed only once its check came back.
        check.Hold();
        world.Join(3, late, other);
        world.Run();
        world.Leave(3);
        Assert.True(check.Tokens[1].IsCancellationRequested);
        Assert.False(TownWorld.IsDisposed(check.Tokens[1]));
        check.Release();
        world.RunUntil(() => TownWorld.IsDisposed(check.Tokens[1]));
        Assert.Equal(0, world.ReadsOf(other));
    }

    [Theory]
    [InlineData("")]
    [InlineData("A_name_that_is_much_longer_than_32_bytes")]
    public void A_stored_name_the_join_answer_cant_carry_refuses_the_join_and_loads_nothing(string name)
    {
        using var world = new TownWorld();
        var bad = world.Character(name);
        var (token, _) = world.Account("ann", bad);

        world.Join(2, token, bad);
        world.Run();

        Assert.Equal(JoinRefusal.CharacterUnavailable, world.Single<JoinRefused>().Result.Refusal);
        Assert.Empty(world.Events.OfType<PlayerJoined>());
        Assert.Empty(world.Joins.Leases);
        Assert.Empty(world.Session.Players);
    }

    [Fact]
    public void Exp_and_level_changes_after_the_leave_save_are_refused_and_the_stored_state_keeps_the_save()
    {
        using var world = new TownWorld();
        var hero = world.Character(level: 7);
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        var revision = lease.Player.Revision;

        world.Leave(2);

        Assert.Null(lease.Player.AddExp(1_000_000));
        Assert.False(lease.Player.SetLevel(9, 0));
        Assert.Equal((7, 0L), (lease.Player.Level.Level, lease.Player.Level.Exp));
        Assert.Equal(revision, lease.Player.Revision);
        world.RunUntil(() => world.Events.OfType<LeaseEnded>().Any());
        Assert.True(world.Single<LeaseEnded>().Saved);
        Assert.Equal((7, 0L), (world.Store.Stored(hero)!.Value.Character.Level, world.Store.Stored(hero)!.Value.Character.Xp));
    }

    [Fact]
    public void A_connection_that_leaves_is_frozen_saved_and_let_go_once_the_save_settled()
    {
        using var world = new TownWorld();
        var hero = world.Character(version: 3);
        var (token, account) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        GiveOre(lease, world);
        world.Store.HoldWrites();

        world.Leave(2);

        Assert.Equal(LeaseState.Leaving, lease.State);
        Assert.Equal(FreezeReason.Leaving, lease.Player.PlayerFreeze);
        Assert.Same(lease, world.Single<PlayerDeparted>().Lease);
        Assert.Null(world.Joins.LeaseOf(2));
        Assert.Null(world.Joins.OnlineLeaseOf(account.AccountId));
        // A request after the leave save was taken is refused, so nothing unsaved can change.
        var late = new RequestHandler().Handle(lease.Player, new DropRequest(lease.Player.Items.Inventory.Slots[0]!.Id, 1), new RequestContext(world.Tick));
        Assert.Equal(RequestRefusal.PlayerFrozen, late.Refusal);

        world.Run();
        Assert.Empty(world.Events.OfType<LeaseEnded>());
        world.Store.ReleaseHeld();
        world.RunUntil(() => world.Events.OfType<LeaseEnded>().Any());

        var ended = world.Single<LeaseEnded>();
        Assert.True(ended.Saved);
        Assert.Empty(world.Joins.Leases);
        Assert.DoesNotContain(world.Session.Players, p => p.PlayerId == lease.PlayerId);
        var stored = world.Store.Stored(hero)!.Value;
        Assert.True(stored.Character.Version > 3);
        // The 3 ore given online stack onto the 5 stored, so the leave save holds 8.
        Assert.Equal(8, stored.Items.Inventory.Where(s => s.Item.DefinitionId == TownWorld.Ore.Id).Sum(s => s.Item.Count));
    }

    [Fact]
    public void Requests_the_ServerPlayer_handled_are_what_the_leave_save_stores()
    {
        using var world = new TownWorld();
        var hero = world.Character(level: 7);
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        var handler = new RequestHandler();
        var sword = lease.Player.Items.Inventory.Slots[0]!;
        var tick = world.Tick;

        Assert.Equal(RequestRefusal.None, handler.Handle(lease.Player, new EnhanceRequest(sword.Id), new RequestContext(++tick)).Refusal);
        Assert.Equal(RequestRefusal.None, handler.Handle(lease.Player, new UnlockRequest("warrior.cut"), new RequestContext(++tick)).Refusal);
        Assert.Equal(RequestRefusal.None, handler.Handle(lease.Player, new SetSkillbarSlotRequest(3, "warrior.cut"), new RequestContext(++tick)).Refusal);
        var expected = lease.Record.ItemWrite(0);
        world.Leave(2);
        world.Run();

        Assert.True(world.Single<LeaseEnded>().Saved);
        var stored = world.Store.Stored(hero)!.Value;
        Assert.NotEqual(SaveWorld.Generator, stored.Items.EnhancementRng);
        Assert.Equal(expected.EnhancementRng, stored.Items.EnhancementRng);
        Assert.Contains(stored.Skills.Skills, s => s.SkillId == "warrior.cut" && s.Rank == 1);
        Assert.Contains(stored.Skills.Skillbar, s => s.Slot == 3 && s.SkillId == "warrior.cut");
        Assert.Equal(expected.Inventory, stored.Items.Inventory);
    }

    [Fact]
    public void A_newer_join_for_the_same_character_takes_over_the_lease_and_reads_nothing()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, account) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var first = world.Single<PlayerJoined>();
        var reads = world.ReadsOf(hero);

        world.Join(3, token, hero);
        world.Run();

        Assert.Equal(new PeerKicked(2, DisconnectReason.ReplacedByNewerJoin), world.Single<PeerKicked>());
        var second = world.Events.OfType<PlayerJoined>().Last();
        Assert.Equal(3, second.PeerId);
        Assert.True(second.Resumed);
        Assert.Same(first.Lease, second.Lease);
        Assert.Equal(first.Lease.PlayerId, second.Result.PlayerId);
        Assert.Empty(world.Events.OfType<PlayerDeparted>());
        Assert.Equal(reads, world.ReadsOf(hero));
        Assert.Null(world.Joins.LeaseOf(2));
        Assert.Same(first.Lease, world.Joins.LeaseOf(3));
        Assert.Same(first.Lease, world.Joins.OnlineLeaseOf(account.AccountId));

        // The kicked connection's own disconnect later doesn't touch the lease.
        world.Leave(2);
        world.Run();
        Assert.Equal(LeaseState.Online, first.Lease.State);
    }

    [Fact]
    public void A_join_while_the_leave_save_is_pending_keeps_the_record_and_never_reads_it_again()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        GiveOre(lease, world);
        world.Store.HoldWrites();
        world.Leave(2);
        world.Run();
        var reads = world.ReadsOf(hero);

        world.Join(3, token, hero);
        world.Run();

        var back = world.Events.OfType<PlayerJoined>().Last();
        Assert.True(back.Resumed);
        Assert.Same(lease, back.Lease);
        Assert.Equal(LeaseState.Online, lease.State);
        Assert.Equal(FreezeReason.None, lease.Player.PlayerFreeze);
        Assert.Equal(reads, world.ReadsOf(hero));

        world.Store.ReleaseHeld();
        world.RunUntil(() => world.Joins.Saves.IsSettled(hero));
        world.Run(5);
        Assert.Empty(world.Events.OfType<LeaseEnded>());
        Assert.True(world.Joins.Saves.IsHeld(hero));
        Assert.Equal(reads, world.ReadsOf(hero));
    }

    [Fact]
    public void A_newer_join_for_another_character_lets_the_first_leave_and_reads_only_the_second()
    {
        using var world = new TownWorld();
        var first = world.Character("First");
        var second = world.Character("Second");
        var (token, account) = world.Account("ann", first, second);
        world.Join(2, token, first);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        GiveOre(lease, world);
        world.Store.HoldWrites();
        var firstReads = world.ReadsOf(first);

        world.Join(3, token, second);
        world.Run();

        Assert.Equal(new PeerKicked(2, DisconnectReason.ReplacedByNewerJoin), world.Single<PeerKicked>());
        Assert.Same(lease, world.Single<PlayerDeparted>().Lease);
        var joined = world.Events.OfType<PlayerJoined>().Last();
        Assert.Equal(second, joined.Lease.CharacterId);
        Assert.NotEqual(lease.PlayerId, joined.Lease.PlayerId);
        Assert.Same(joined.Lease, world.Joins.OnlineLeaseOf(account.AccountId));
        Assert.Equal(firstReads, world.ReadsOf(first));

        world.Store.ReleaseHeld();
        world.RunUntil(() => world.Events.OfType<LeaseEnded>().Any());
        Assert.True(world.Single<LeaseEnded>().Saved);
        Assert.Equal(firstReads, world.ReadsOf(first));
        Assert.Equal(1, world.Writes(first));
    }

    [Fact]
    public void A_newer_checked_join_refuses_an_older_one_still_reading_and_loads_once()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Reads.HoldReads();
        world.Join(2, token, hero);
        world.Run();
        Assert.Equal(1, world.Joins.PendingJoins);

        world.Join(3, token, hero);
        world.Run();
        var refused = world.Single<JoinRefused>();
        Assert.Equal(2, refused.PeerId);
        Assert.Equal(JoinRefusal.Replaced, refused.Result.Refusal);

        world.Reads.ReleaseReads();
        world.RunUntil(() => world.Events.OfType<PlayerJoined>().Any());
        Assert.Equal(3, world.Single<PlayerJoined>().PeerId);
        Assert.Single(world.Joins.Leases);
        Assert.Equal(0, world.Joins.PendingJoins);
    }

    [Fact]
    public void A_connection_that_leaves_while_its_character_is_read_loads_nothing()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Reads.HoldReads();
        world.Join(2, token, hero);
        world.Run();

        world.Leave(2);
        world.Reads.ReleaseReads();
        world.Run(5);

        Assert.Empty(world.Events);
        Assert.Empty(world.Joins.Leases);
        Assert.Empty(world.Session.Players);
    }

    [Fact]
    public void A_connection_that_leaves_while_its_join_is_checked_loads_nothing()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);

        world.Join(2, token, hero);
        world.Leave(2);
        world.Run();

        Assert.Empty(world.Events);
        Assert.Equal(0, world.Joins.PendingJoins);
        Assert.Equal(0, world.ReadsOf(hero));
        Assert.Empty(world.Joins.Leases);
    }

    [Fact]
    public void A_character_whose_leave_save_cant_go_through_stays_held_and_refuses_joins()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        GiveOre(lease, world);
        world.Store.Inject(hero, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Invalid, 400));

        world.Leave(2);
        world.Run();

        var ended = world.Single<LeaseEnded>();
        Assert.False(ended.Saved);
        Assert.Equal(LeaseState.Held, lease.State);
        Assert.Equal(FreezeReason.Leaving, lease.Player.PlayerFreeze);
        Assert.Contains(lease, world.Joins.Leases);
        var reads = world.ReadsOf(hero);

        world.Join(3, token, hero);
        world.Run();
        Assert.Equal(JoinRefusal.HeldUntilRestart, world.Single<JoinRefused>().Result.Refusal);
        Assert.Equal(reads, world.ReadsOf(hero));
    }

    [Fact]
    public void A_character_deleted_while_online_removes_the_player_with_a_notice()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        GiveOre(lease, world);
        world.Store.Delete(hero);

        world.Joins.Saves.Save(hero);
        world.Run();

        Assert.Equal(new PeerKicked(2, DisconnectReason.CharacterGone), world.Single<PeerKicked>());
        Assert.Same(lease, world.Single<PlayerDeparted>().Lease);
        Assert.False(world.Single<LeaseEnded>().Saved);
        Assert.Empty(world.Joins.Leases);
        Assert.DoesNotContain(world.Session.Players, p => p.PlayerId == lease.PlayerId);
    }

    [Theory]
    [InlineData(BackendFailure.Invalid, 400)]
    [InlineData(BackendFailure.Invalid, 422)]
    [InlineData(BackendFailure.Conflict, 409)]
    public void A_character_whose_writes_stop_while_online_is_removed_and_kept_held(BackendFailure failure, int status)
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        GiveOre(lease, world);
        if (failure == BackendFailure.Conflict) world.Store.ForeignWrite(hero);
        else world.Store.Inject(hero, StoreCall.SetItems, StoreInjection.Fail(failure, status));
        var alerts = new List<SaveAlert>();
        world.Joins.Saves.Alerted += alerts.Add;

        world.Joins.Saves.Save(hero);
        world.Run(100);

        // A data refusal is told apart from "right now": the backend refuses the same data after a restart too.
        var (expected, reason) = failure == BackendFailure.Conflict
            ? (SaveAlertKind.UnexplainedConflict, DisconnectReason.ProgressNotSaved)
            : (SaveAlertKind.Rejected, DisconnectReason.SaveRefused);
        Assert.Contains(alerts, a => a.CharacterId == hero && a.Kind == expected);
        Assert.Equal(new PeerKicked(2, reason), world.Single<PeerKicked>());
        Assert.Same(lease, world.Single<PlayerDeparted>().Lease);
        Assert.Equal(LeaseState.Held, lease.State);
        Assert.Equal(FreezeReason.Leaving, lease.Player.PlayerFreeze);
        Assert.Null(world.Joins.LeaseOf(2));
    }

    [Fact]
    public void A_bad_answer_to_a_write_is_not_taken_for_a_data_refusal()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        Assert.NotNull(lease.Player.AddExp(10));
        world.Store.Inject(hero, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.BadResponse, 200));
        var alerts = new List<SaveAlert>();
        world.Joins.Saves.Alerted += alerts.Add;

        world.Joins.Saves.Save(hero);
        world.Run(100);

        // A contract or proxy fault says nothing about the data, so it is "not saved right now", not "refused for good".
        var alert = Assert.Single(alerts);
        Assert.Equal(SaveAlertKind.Refused, alert.Kind);
        Assert.DoesNotContain("on every try", alert.Text, StringComparison.Ordinal);
        Assert.Equal(new PeerKicked(2, DisconnectReason.ProgressNotSaved), world.Single<PeerKicked>());
    }

    [Fact]
    public void A_kicked_connection_cannot_join_again_before_it_closes()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(1, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        world.Join(2, token, hero);
        world.Run();
        Assert.Equal(new PeerKicked(1, DisconnectReason.ReplacedByNewerJoin), world.Single<PeerKicked>());
        var checks = world.Check.Checks;

        world.Join(1, token, hero);
        world.Run();

        Assert.Equal(2, lease.PeerId);
        Assert.Single(world.Events.OfType<PeerKicked>());
        Assert.Equal(checks, world.Check.Checks);

        // Once it closed, the same connection id may be a new connection, which joins like any other.
        world.Leave(1);
        world.Join(1, token, hero);
        world.Run();
        Assert.Equal(1, lease.PeerId);
        Assert.Equal(new PeerKicked(2, DisconnectReason.ReplacedByNewerJoin), world.Events.OfType<PeerKicked>().Last());
    }

    [Fact]
    public void A_join_for_a_held_character_doesnt_kick_the_accounts_other_character()
    {
        using var world = new TownWorld();
        var held = world.Character("Held");
        var other = world.Character("Other");
        var (token, account) = world.Account("ann", held, other);
        world.Join(1, token, held);
        world.Run();
        GiveOre(world.Single<PlayerJoined>().Lease, world);
        world.Store.Inject(held, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Invalid, 400));
        world.Leave(1);
        world.Run();
        Assert.Equal(LeaseState.Held, world.Single<LeaseEnded>().Lease.State);
        world.Join(2, token, other);
        world.Run();
        var online = world.Events.OfType<PlayerJoined>().Last().Lease;
        world.Events.Clear();

        world.Join(3, token, held);
        world.Run();

        var refused = world.Single<JoinRefused>();
        Assert.Equal((3, JoinRefusal.HeldUntilRestart), (refused.PeerId, refused.Result.Refusal));
        Assert.Empty(world.Events.OfType<PeerKicked>());
        Assert.Empty(world.Events.OfType<PlayerDeparted>());
        Assert.Same(online, world.Joins.OnlineLeaseOf(account.AccountId));
        Assert.Equal(2, online.PeerId);
        Assert.Equal(LeaseState.Online, online.State);
    }

    [Fact]
    public void A_refused_connection_cannot_join_again_before_it_closes()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Check.FailNext(1);
        world.Join(2, token, hero);
        world.Run();
        Assert.Equal(JoinRefusal.CheckUnavailable, world.Single<JoinRefused>().Result.Refusal);
        var checks = world.Check.Checks;

        // The refusal closes the connection; a join sent before the close is ignored, not checked.
        world.Join(2, token, hero);
        world.Run();
        Assert.Equal(checks, world.Check.Checks);
        Assert.Empty(world.Events.OfType<PlayerJoined>());
        Assert.Single(world.Events.OfType<JoinRefused>());

        world.Leave(2);
        world.Join(2, token, hero);
        world.Run();
        Assert.Equal(2, world.Single<PlayerJoined>().PeerId);
    }

    [Fact]
    public void A_shutdown_refuses_joins_being_checked_and_saves_every_player()
    {
        using var world = new TownWorld();
        var hero = world.Character("Hero");
        var other = world.Character("Other");
        var (token, _) = world.Account("ann", hero);
        var (otherToken, _) = world.Account("bob", other);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        GiveOre(lease, world);
        world.Join(3, otherToken, other);

        world.Joins.BeginShutdown(world.Tick);
        world.Events.AddRange(world.Joins.TakeEvents());
        world.Join(4, otherToken, other);
        world.Run();

        var refusals = world.Events.OfType<JoinRefused>().ToDictionary(r => r.PeerId, r => r.Result.Refusal);
        Assert.Equal(JoinRefusal.ServerStopping, refusals[3]);
        Assert.Equal(JoinRefusal.ServerStopping, refusals[4]);
        Assert.All(world.Events.OfType<JoinRefused>(), r => Assert.True(r.Close));
        Assert.Equal(new PeerKicked(2, DisconnectReason.ServerShutdown), world.Single<PeerKicked>());
        Assert.Same(lease, world.Single<PlayerDeparted>().Lease);
        Assert.True(world.Single<LeaseEnded>().Saved);
        Assert.True(world.Joins.ShutdownDone);
        Assert.Equal(0, world.ReadsOf(other));
    }

    [Fact]
    public void The_role_and_name_come_from_the_latest_checked_join()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, account) = world.Account("ann", AccountRole.Moderator, hero);
        world.Join(2, token, hero);
        world.Run();
        Assert.Equal(AccountRole.Moderator, world.Single<PlayerJoined>().Lease.Account.Role);

        var promoted = account with { Role = AccountRole.Admin };
        world.Check.Add(token, promoted, [hero]);
        world.Join(3, token, hero);
        world.Run();
        Assert.Equal(promoted, world.Events.OfType<PlayerJoined>().Last().Lease.Account);
    }

    [Fact]
    public void Of_two_joins_for_an_online_character_checked_on_the_same_tick_the_older_is_refused_without_being_joined()
    {
        using var world = new TownWorld();
        var hero = world.Character();
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        world.Events.Clear();

        // Both would resume the held lease at once, with no read: the older one must not be sent "joined" and then kicked.
        world.Join(3, token, hero);
        world.Join(4, token, hero);
        world.Run();

        Assert.DoesNotContain(world.Events.OfType<PlayerJoined>(), j => j.PeerId == 3);
        var joined = world.Single<PlayerJoined>();
        Assert.Equal((4, true), (joined.PeerId, joined.Resumed));
        Assert.Same(lease, joined.Lease);
        var refused = world.Single<JoinRefused>();
        Assert.Equal((3, JoinRefusal.Replaced, true), (refused.PeerId, refused.Result.Refusal, refused.Close));
        Assert.Equal(new PeerKicked(2, DisconnectReason.ReplacedByNewerJoin), world.Single<PeerKicked>());
        Assert.Same(lease, world.Joins.LeaseOf(4));
    }

    [Fact]
    public void An_older_join_whose_check_finishes_after_a_newer_one_went_online_is_refused_and_kicks_nobody()
    {
        TownWorld.OneTokenGate? gate = null;
        using var world = new TownWorld(wrapCheck: inner => gate = new TownWorld.OneTokenGate(inner));
        var hero = world.Character();
        var (slow, account) = world.Account("ann", hero);
        var fast = "token_ann_second_device";
        world.Check.Add(fast, account, [hero]);
        gate!.HeldToken = slow;

        world.Join(2, slow, hero);
        world.Join(3, fast, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        Assert.Equal(3, lease.PeerId);

        gate.Release();
        world.RunUntil(() => world.Events.OfType<JoinRefused>().Any());

        var refused = world.Single<JoinRefused>();
        Assert.Equal((2, JoinRefusal.Replaced), (refused.PeerId, refused.Result.Refusal));
        Assert.Empty(world.Events.OfType<PeerKicked>());
        Assert.Single(world.Events.OfType<PlayerJoined>());
        Assert.Same(lease, world.Joins.LeaseOf(3));
        Assert.Equal(LeaseState.Online, lease.State);
    }

    [Fact]
    public void A_flood_of_made_up_joins_never_has_more_checks_out_than_the_cap_and_logs_a_count()
    {
        TownWorld.TokenCheck? held = null;
        using var world = new TownWorld(wrapCheck: inner => held = new TownWorld.TokenCheck(inner), limits: new JoinLimits { MaxPendingJoins = 16 });
        held!.Hold();
        var linesBefore = world.Lines.Count;

        for (var peer = 2; peer < 202; peer++)
        {
            world.Join(peer, $"token_made_up_{peer}", Guid.NewGuid(), address: $"10.0.{peer / 256}.{peer % 256}");
            Assert.True(world.Joins.PendingJoins <= 16, $"{world.Joins.PendingJoins} joins pending after peer {peer}");
        }
        world.Run(61);

        Assert.Equal(16, world.Joins.PendingJoins);
        Assert.Equal(16, held.Tokens.Count);
        var refused = world.Events.OfType<JoinRefused>().ToList();
        Assert.Equal(184, refused.Count);
        Assert.All(refused, r => Assert.Equal((JoinRefusal.CheckUnavailable, true), (r.Result.Refusal, r.Close)));
        // One line for the first refusal and one count line, not a line each.
        Assert.InRange(world.Lines.Count - linesBefore, 1, 3);
        Assert.Contains(world.Lines, l => l.Contains("joins refused (CheckUnavailable) at the join caps", StringComparison.Ordinal));
        held.Release();
    }

    [Fact]
    public void Joins_from_one_address_past_its_budget_are_refused_until_the_window_passes()
    {
        using var world = new TownWorld(limits: new JoinLimits { JoinsPerAddress = 3, JoinWindowTicks = 600 });
        var heroes = Enumerable.Range(0, 5).Select(i => world.Character($"Hero{i}")).ToList();
        var tokens = heroes.Select((h, i) => world.Account($"acc{i}", h).Token).ToList();

        for (var i = 0; i < 4; i++) world.Join(2 + i, tokens[i], heroes[i], address: "203.0.113.5");
        world.Join(9, tokens[4], heroes[4], address: "198.51.100.7");
        world.Run();

        var refused = world.Single<JoinRefused>();
        Assert.Equal((5, JoinRefusal.CheckUnavailable), (refused.PeerId, refused.Result.Refusal));
        Assert.Equal([2, 3, 4, 9], world.Events.OfType<PlayerJoined>().Select(j => j.PeerId).Order());

        world.Leave(5);
        world.Run(600);
        world.Events.Clear();
        world.Join(10, tokens[3], heroes[3], address: "203.0.113.5");
        world.Run();
        Assert.Equal(10, world.Single<PlayerJoined>().PeerId);
    }

    [Fact]
    public void A_character_whose_kept_rows_pass_the_backends_limits_is_refused_at_load_and_nothing_is_held()
    {
        using var world = new TownWorld();
        var id = Guid.NewGuid();
        // 65 skills the tree doesn't know: all kept as stored, so every skill write would pass the backend's 64.
        world.Store.Add(new CharacterResponse(id, "Hoarder", CharacterClass.Warrior, null, 7, 0, 0, DateTimeOffset.UnixEpoch, 3),
            new SkillStateResponse(null, [.. Enumerable.Range(0, BackendLimits.MaxSkills + 1).Select(i => new LearnedSkillState($"warrior.old_{i}", 1, []))], [], 3),
            new ItemStateResponse([], [], [], [], SaveWorld.Generator, 3));
        var (token, _) = world.Account("ann", id);

        world.Join(2, token, id);
        world.Run();

        var refused = world.Single<JoinRefused>();
        Assert.Equal(JoinRefusal.CantBeSaved, refused.Result.Refusal);
        Assert.Contains($"at most {BackendLimits.MaxSkills} learned skills", refused.Detail);
        Assert.Empty(world.Joins.Leases);
        Assert.Null(world.Joins.Saves.RecordOf(id));
        Assert.Equal(0, world.Writes(id));

        // Nothing is left behind for the player id it was loading under: the next join loads cleanly.
        var hero = world.Character();
        var (heroToken, _) = world.Account("bob", hero);
        world.Join(3, heroToken, hero);
        world.Run();
        Assert.Equal(3, world.Single<PlayerJoined>().PeerId);
    }

    [Fact]
    public void Join_limits_out_of_range_take_their_fallbacks_or_caps()
    {
        var limits = new JoinLimits { MaxPendingJoins = 0, JoinsPerAddress = -5, JoinWindowTicks = int.MaxValue }.Sanitized();
        Assert.Equal(JoinLimits.DefaultMaxPendingJoins, limits.MaxPendingJoins);
        Assert.Equal(JoinLimits.DefaultJoinsPerAddress, limits.JoinsPerAddress);
        Assert.Equal(JoinLimits.MaxJoinWindowTicks, limits.JoinWindowTicks);
    }
}
