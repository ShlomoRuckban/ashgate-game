using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Hits;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Hits;

public class PlayerLivesTests
{
    private readonly List<string> _log = [];
    private readonly PlayerLives _lives;

    public PlayerLivesTests()
    {
        _lives = new PlayerLives(new PlayerLifeTuning(), _log.Add);
        _lives.Start(0, [1, 2]);
    }

    private static HitEvent Landed(int damage, int? carry = null) =>
        new(9, 1, "grunt.swing", damage, HitOutcome.Hit, 10) { DamageCarry = carry };

    [Fact]
    public void A_landed_hit_takes_its_damage_and_keeps_its_carry_on_the_server()
    {
        var events = _lives.Damage(1, Landed(30, carry: 1234), 10);
        Assert.True(events.HasFlag(LifeEvents.DamageTaken));
        Assert.Equal(170, _lives.Of(1)!.Hp);
        Assert.Equal(1234, _lives.Of(1)!.DamageCarry);
        Assert.Equal(new PlayerVitals(1, 170, 200, StartLife.Living, 3), _lives.VitalsOf(1));
        Assert.Equal(LifeEvents.None, _lives.Damage(1, new HitEvent(9, 1, "grunt.swing", 0, HitOutcome.Invulnerable, 11), 11));
        Assert.Equal(170, _lives.Of(1)!.Hp);
    }

    [Fact]
    public void A_death_offers_a_revive_the_server_grants_and_each_counts_until_the_player_is_out()
    {
        Assert.Equal(ReviveRefusal.NotDead, _lives.Revive(1, 5));
        Assert.True(_lives.Damage(1, Landed(500), 10).HasFlag(LifeEvents.Died));
        Assert.Equal(new DungeonLife(StartLife.Dead, 2), _lives.HeldLife(1));
        Assert.Null(_lives.Revive(1, 20));
        Assert.Equal(new DungeonLife(StartLife.Living, 2), _lives.HeldLife(1));
        Assert.Equal(200, _lives.Of(1)!.Hp);
        Assert.Equal(ReviveRefusal.NotDead, _lives.Revive(1, 21));

        for (var i = 0; i < 2; i++)
        {
            _lives.Damage(1, Landed(500), 100 + i * 10);
            Assert.Null(_lives.Revive(1, 105 + i * 10));
        }
        Assert.True(_lives.Damage(1, Landed(500), 200).HasFlag(LifeEvents.Out));
        Assert.Equal(new DungeonLife(StartLife.Out, 0), _lives.HeldLife(1));
        Assert.Equal(ReviveRefusal.Out, _lives.Revive(1, 210));
        Assert.Equal(new PlayerVitals(1, 0, 200, StartLife.Out, 0), _lives.VitalsOf(1));
    }

    [Fact]
    public void A_revive_is_refused_for_a_player_the_run_doesnt_hold_and_once_the_run_is_over()
    {
        Assert.Equal(ReviveRefusal.NotInRun, _lives.Revive(3, 5));
        _lives.Damage(2, Landed(500), 10);
        _lives.Run!.RecordCleared(20);
        Assert.Equal(ReviveRefusal.RunOver, _lives.Revive(2, 30));
        Assert.Null(_lives.HeldLife(3));
        Assert.Null(_lives.VitalsOf(3));
        Assert.Null(_lives.SnapshotOf(3));
    }

    [Fact]
    public void The_snapshot_carries_hp_the_revive_window_and_death()
    {
        Assert.Equal(new TargetSnapshot(false, false, Team.Players, TargetPosture.Upright, HpLeft: 200), _lives.SnapshotOf(1));
        _lives.Damage(1, Landed(500), 10);
        Assert.Equal(TargetPosture.Dead, _lives.SnapshotOf(1)!.Value.Posture);
        _lives.Revive(1, 20);
        Assert.True(_lives.SnapshotOf(1)!.Value.Invulnerable);
    }
}
