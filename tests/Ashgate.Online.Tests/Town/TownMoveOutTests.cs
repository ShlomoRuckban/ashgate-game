using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>A lease moving to a dungeon: frozen, saved, let go, and joins refused while a dungeon holds the character.</summary>
public class TownMoveOutTests
{
    private static (TownWorld World, Guid Hero, string Token, TownLease Lease) Online()
    {
        var world = new TownWorld();
        var hero = world.Character("Hero", level: 5);
        var (token, _) = world.Account("ann", hero);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        world.Events.Clear();
        return (world, hero, token, lease);
    }

    [Fact]
    public void A_moved_lease_is_frozen_then_saved_then_let_go_and_keeps_its_connection_for_the_handoff()
    {
        var (world, hero, _, lease) = Online();
        using var _ = world;
        lease.Player.AddExp(25);
        var writes = world.Writes(hero);

        Assert.True(world.Joins.MoveOut(hero));
        Assert.Equal(LeaseState.Moving, lease.State);
        // Frozen for leaving before the save is taken: a change after it would be lost.
        Assert.Null(lease.Player.AddExp(1));
        Assert.Empty(world.Events.OfType<LeaseMoved>());

        world.Run(3);

        var moved = world.Single<LeaseMoved>();
        Assert.Same(lease, moved.Lease);
        Assert.Equal(LeaseState.Moved, lease.State);
        Assert.Equal(2, lease.PeerId);
        Assert.False(world.Joins.Saves.IsHeld(hero));
        Assert.True(world.Writes(hero) > writes);
        Assert.Empty(world.Events.OfType<PlayerDeparted>());
        Assert.Empty(world.Events.OfType<LeaseEnded>());

        world.Leave(2);

        var departed = world.Single<PlayerDeparted>();
        Assert.True(departed.ToDungeon);
        Assert.DoesNotContain(world.Joins.Leases, l => l.CharacterId == hero);
        Assert.Null(world.Joins.LeaseOf(2));
    }

    [Fact]
    public void Only_an_online_lease_with_a_connection_moves()
    {
        var (world, hero, _, _) = Online();
        using var _ = world;
        Assert.False(world.Joins.MoveOut(Guid.NewGuid()));
        Assert.True(world.Joins.MoveOut(hero));
        Assert.False(world.Joins.MoveOut(hero));
    }

    [Fact]
    public void A_join_for_a_moving_or_moved_character_is_refused_in_dungeon_and_takes_nothing_away()
    {
        var (world, hero, token, lease) = Online();
        using var _ = world;
        world.Joins.MoveOut(hero);
        world.Join(3, token, hero);
        world.Run();
        Assert.Equal(JoinRefusal.InDungeon, world.Single<JoinRefused>().Result.Refusal);
        Assert.Empty(world.Events.OfType<PeerKicked>());
        Assert.Equal(2, lease.PeerId);

        world.Events.Clear();
        world.Run(3);
        Assert.Equal(LeaseState.Moved, lease.State);
        world.Join(4, token, hero);
        world.Run();
        Assert.Equal(JoinRefusal.InDungeon, world.Single<JoinRefused>().Result.Refusal);
        Assert.Same(lease, world.Joins.LeaseOf(2));
    }

    [Fact]
    public void Once_its_lease_is_gone_a_character_a_dungeon_holds_is_refused_until_the_dungeon_lets_it_go()
    {
        var (world, hero, token, _) = Online();
        using var _ = world;
        var inDungeon = true;
        world.Joins.HeldByDungeon = id => inDungeon && id == hero;
        world.Joins.MoveOut(hero);
        world.Run(3);
        world.Leave(2);
        world.Events.Clear();

        world.Join(3, token, hero);
        world.Run();
        Assert.Equal(JoinRefusal.InDungeon, world.Single<JoinRefused>().Result.Refusal);

        inDungeon = false;
        world.Events.Clear();
        world.Join(4, token, hero);
        world.Run();
        Assert.Equal(4, world.Single<PlayerJoined>().PeerId);
    }

    [Fact]
    public void A_connection_lost_while_moving_still_moves_the_lease_with_no_one_to_hand_off_to()
    {
        var (world, hero, _, lease) = Online();
        using var _ = world;
        world.Store.HoldWrites();
        lease.Player.AddExp(5);
        world.Joins.MoveOut(hero);
        world.Run();
        world.Leave(2);

        Assert.True(world.Single<PlayerDeparted>().ToDungeon);
        Assert.Equal(LeaseState.Moving, lease.State);
        Assert.Contains(world.Joins.Leases, l => l.CharacterId == hero);

        world.Store.ReleaseHeld();
        world.RunUntil(() => world.Events.OfType<LeaseMoved>().Any());
        var moved = world.Single<LeaseMoved>();
        Assert.Null(moved.Lease.PeerId);
        Assert.DoesNotContain(world.Joins.Leases, l => l.CharacterId == hero);
    }

    [Fact]
    public void A_moving_lease_whose_save_fails_stays_held_and_is_never_moved_and_its_connection_is_told_and_closed()
    {
        var (world, hero, _, lease) = Online();
        using var _ = world;
        var added = lease.Player.Items.Inventory.TryAdd(world.Session.Ids.Issue(TownWorld.Ore, Ashgate.Combat.Items.Rarity.Uncommon, 3));
        Assert.Equal(ItemRefusal.None, added.Refusal);
        world.Store.Inject(hero, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Invalid, 400));
        world.Joins.MoveOut(hero);
        world.Run(5);

        Assert.Empty(world.Events.OfType<LeaseMoved>());
        Assert.False(world.Single<LeaseEnded>().Saved);
        Assert.Equal(LeaseState.Held, lease.State);
        // Not left frozen in town: the connection is closed with the save's reason, and the held lease keeps no peer.
        var kicked = world.Single<PeerKicked>();
        Assert.Equal(2, kicked.PeerId);
        Assert.Equal(DisconnectReason.ProgressNotSaved, kicked.Reason);
        Assert.Null(lease.PeerId);
        Assert.Null(world.Joins.LeaseOf(2));
        // The player leaves the town too (presence, chat, trades, party), not a normal leave's save: the lease is held already.
        Assert.False(world.Single<PlayerDeparted>().ToDungeon);
    }

    [Theory]
    [InlineData(LeaseState.Moved)]
    [InlineData(LeaseState.Moving)]
    public void A_newer_join_for_another_character_departs_a_moving_or_moved_lease_and_the_character_joins_again_once_let_go(LeaseState state)
    {
        var world = new TownWorld();
        using var _ = world;
        var hero = world.Character("Hero", level: 5);
        var alt = world.Character("Alt", level: 2);
        var (token, _) = world.Account("ann", hero, alt);
        world.Join(2, token, hero);
        world.Run();
        var lease = world.Single<PlayerJoined>().Lease;
        var inDungeon = true;
        world.Joins.HeldByDungeon = id => inDungeon && id == hero;
        if (state == LeaseState.Moving)
        {
            // A change to save, held: the lease stays moving.
            world.Store.HoldWrites();
            lease.Player.AddExp(5);
        }
        world.Joins.MoveOut(hero);
        world.Run(3);
        Assert.Equal(state, lease.State);
        world.Events.Clear();

        world.Join(3, token, alt);
        world.Run();

        Assert.Equal(new PeerKicked(2, DisconnectReason.ReplacedByNewerJoin), world.Single<PeerKicked>());
        var departed = world.Single<PlayerDeparted>();
        Assert.Same(lease, departed.Lease);
        Assert.True(departed.ToDungeon);
        Assert.Equal(3, world.Single<PlayerJoined>().PeerId);
        Assert.Null(world.Joins.LeaseOf(2));
        if (state == LeaseState.Moving)
        {
            world.Store.ReleaseHeld();
            world.RunUntil(() => world.Events.OfType<LeaseMoved>().Any());
        }
        Assert.DoesNotContain(world.Joins.Leases, l => l.CharacterId == hero);

        // The dungeon lets the character go: the account's next join for it is taken, not refused in dungeon.
        inDungeon = false;
        world.Events.Clear();
        world.Join(4, token, hero);
        world.Run();
        Assert.Equal(4, world.Single<PlayerJoined>().PeerId);
    }
}
