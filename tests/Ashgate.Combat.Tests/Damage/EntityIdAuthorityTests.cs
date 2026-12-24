using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

public class EntityIdAuthorityTests
{
    [Fact]
    public void Issued_ids_start_above_every_player_id_and_never_repeat()
    {
        var ids = new EntityIdAuthority();
        var issued = Enumerable.Range(0, 1000).Select(_ => ids.Issue()).ToList();
        Assert.Equal(EntityIdAuthority.FirstIssued, issued[0]);
        Assert.Equal(issued.Count, issued.Distinct().Count());
        Assert.All(issued, id => Assert.False(EntityIdAuthority.IsPlayer(id)));
        Assert.All(issued, id => Assert.True(id > (ulong)EntityIdAuthority.MaxPlayerId));
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(2L)]
    [InlineData(123456789L)]
    [InlineData(EntityIdAuthority.MaxPlayerId)]
    public void A_players_entity_id_is_its_player_id(long playerId)
    {
        Assert.True(EntityIdAuthority.IsPlayerIdUsable(playerId));
        var id = EntityIdAuthority.ForPlayer(playerId);
        Assert.Equal((ulong)playerId, id);
        Assert.True(EntityIdAuthority.IsPlayer(id));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(EntityIdAuthority.MaxPlayerId + 1)]
    [InlineData(long.MaxValue)]
    public void A_player_id_outside_the_player_range_has_no_entity_id(long playerId)
    {
        Assert.False(EntityIdAuthority.IsPlayerIdUsable(playerId));
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityIdAuthority.ForPlayer(playerId));
    }

    [Fact]
    public void Zero_is_never_an_entity()
    {
        Assert.False(EntityIdAuthority.IsPlayer(0));
        Assert.NotEqual(0UL, new EntityIdAuthority().Issue());
    }
}
