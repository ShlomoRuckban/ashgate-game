using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

/// <summary>The resolver passes over targets that are down or getting up, and stamps each event with the attack's kind.</summary>
public class DownedFilterTests
{
    private readonly Dictionary<ulong, TargetSnapshot> _world = [];
    private readonly HitResolver _resolver;

    public DownedFilterTests()
    {
        _resolver = new HitResolver(id => _world.TryGetValue(id, out var s) ? s : null);
        _resolver.RegisterAttack(new AttackSpec("slash", 10));
        _resolver.RegisterAttack(new AttackSpec("launcher", 14, Kind: AttackKind.Launcher));
        _resolver.RegisterAttack(new AttackSpec("slam", 16, Kind: AttackKind.Slam));
        _world[100] = Snapshot(TargetPosture.Upright);
    }

    private static TargetSnapshot Snapshot(TargetPosture posture) => new(false, false, Team.Enemies, posture);

    private List<HitEvent> Swing(string attack, long activation, long tick = 5)
    {
        _resolver.BeginActivation(1, attack, activation, Team.Players);
        _resolver.Submit(new HitClaim(1, 100, attack, activation, tick, _world[100]));
        return [.. _resolver.Resolve()];
    }

    [Theory]
    [InlineData("slash", TargetPosture.Downed)]
    [InlineData("slash", TargetPosture.GettingUp)]
    [InlineData("launcher", TargetPosture.Downed)]
    [InlineData("launcher", TargetPosture.GettingUp)]
    [InlineData("slam", TargetPosture.Downed)]
    [InlineData("slam", TargetPosture.GettingUp)]
    public void Basic_attacks_and_the_launcher_pass_over_a_target_down_or_getting_up(string attack, TargetPosture posture)
    {
        _world[100] = Snapshot(posture);
        Assert.Empty(Swing(attack, 1));
        var problem = Assert.Single(_resolver.Problems);
        Assert.Equal(ClaimProblemKind.PassedOver, problem.Kind);
    }

    [Fact]
    public void Passing_over_does_not_use_the_target_up_for_the_activation()
    {
        _world[100] = Snapshot(TargetPosture.GettingUp);
        Assert.Empty(Swing("slash", 1, tick: 5));
        _world[100] = Snapshot(TargetPosture.Upright);
        _resolver.Submit(new HitClaim(1, 100, "slash", 1, 6, _world[100]));
        var e = Assert.Single(_resolver.Resolve());
        Assert.Equal(HitOutcome.Hit, e.Outcome);
    }

    [Fact]
    public void Events_carry_the_attacks_kind()
    {
        Assert.Equal(AttackKind.Basic, Assert.Single(Swing("slash", 1)).Kind);
        Assert.Equal(AttackKind.Launcher, Assert.Single(Swing("launcher", 2)).Kind);
        Assert.Equal(AttackKind.Slam, Assert.Single(Swing("slam", 3)).Kind);
    }
}
