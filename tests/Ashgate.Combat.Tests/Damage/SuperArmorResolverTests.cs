using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

/// <summary>Super armor and skill guard windows as the resolver decides them (design.md Skills and Combat, ADR 0004).</summary>
public class SuperArmorResolverTests
{
    private const ulong Attacker = 1;
    private const ulong Player = 100;
    private const float Arc = 120f;

    private static readonly HitReaction Heavy = new(6, 2f, 10, KnocksDown: false);

    private readonly Dictionary<ulong, TargetSnapshot> _world = [];
    private readonly Dictionary<ulong, BodyPose> _poses = [];
    private readonly HitResolver _resolver;
    private long _activation;

    public SuperArmorResolverTests()
    {
        _resolver = new HitResolver(
            id => _world.TryGetValue(id, out var s) ? s : null,
            id => _poses.TryGetValue(id, out var p) ? p : null);
        _resolver.RegisterAttack(new AttackSpec("red", 10, Reaction: Heavy));
        _resolver.RegisterAttack(new AttackSpec("orange", 20, GuardBreak: true, Reaction: Heavy));
        _resolver.RegisterAttack(new AttackSpec("floor", 10, Reaction: Heavy with { KnocksDown = true }));
        _resolver.RegisterAttack(new AttackSpec("lift", 10, Reaction: Heavy, Kind: AttackKind.Launcher, LaunchHeightFactor: 1.5f));
        _resolver.RegisterAttack(new AttackSpec("reel", 10, Reaction: Heavy with { Mode = KnockbackMode.PullIn, PullStopDistance = 1f }));
        _resolver.RegisterAttack(new AttackSpec("one", 1, Reaction: Heavy));
        // The player at the origin faces -Z (yaw 0); the attacker stands 3 m in front of it.
        _poses[Player] = new BodyPose(Vector2.Zero, 0f);
        _poses[Attacker] = new BodyPose(new Vector2(0, -3f), MathF.PI);
        _world[Player] = Open;
    }

    private static readonly TargetSnapshot Open = new(false, false, Team.Players, HpLeft: 100);

    private static TargetSnapshot Armored(int resistance) => Open with { SuperArmor = resistance };

    private static TargetSnapshot SkillGuard(long skillStart, int perfectTicks) =>
        Open with { Guard = new GuardSnapshot(skillStart, perfectTicks, Arc, HoldsGuardBreak: true) };

    private HitEvent Hit(string attack, long tick = 50, TargetSnapshot? seen = null)
    {
        _activation++;
        Assert.True(_resolver.BeginActivation(Attacker, attack, _activation, Team.Enemies));
        _resolver.Submit(new HitClaim(Attacker, Player, attack, _activation, tick, seen ?? _world[Player]));
        return Assert.Single(_resolver.Resolve());
    }

    private static void AssertNoEffect(HitEvent e)
    {
        Assert.True(e.SuperArmored);
        Assert.False(e.Reaction.KnocksDown);
        Assert.False(e.Reaction.HasKnockback);
        Assert.Equal(KnockbackMode.Away, e.Reaction.Mode);
        Assert.Null(e.PushDirection);
        Assert.Equal(1f, e.LaunchHeightFactor);
    }

    [Fact]
    public void In_super_armor_a_hit_of_10_at_30_percent_deals_7_with_no_effect_but_the_attackers_freeze()
    {
        _world[Player] = Armored(30);
        var e = Hit("red");

        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Equal(7, e.Damage);
        AssertNoEffect(e);
        // The attacker's own freeze is unchanged: the event still stops it for the attack's hit-stop.
        Assert.True(e.StopsAttacker);
        Assert.Equal(Heavy.HitStopTicks, e.Reaction.HitStopTicks);
    }

    [Theory]
    [InlineData("orange", 14)]
    [InlineData("floor", 7)]
    [InlineData("lift", 7)]
    [InlineData("reel", 7)]
    public void In_super_armor_orange_knockdown_launch_and_pull_hits_deal_reduced_damage_and_have_no_effect(string attack, int damage)
    {
        _world[Player] = Armored(30);
        var e = Hit(attack);

        Assert.True(e.Outcome.Lands());
        Assert.Equal(damage, e.Damage);
        AssertNoEffect(e);
    }

    [Theory]
    [InlineData("red", 10)]
    [InlineData("orange", 20)]
    [InlineData("floor", 10)]
    public void Outside_super_armor_the_same_hits_act_as_before(string attack, int damage)
    {
        var e = Hit(attack);

        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Equal(damage, e.Damage);
        Assert.False(e.SuperArmored);
        Assert.True(e.Reaction.HasKnockback);
        Assert.Equal(attack == "floor", e.Reaction.KnocksDown);
    }

    [Fact]
    public void Outside_super_armor_launch_and_pull_hits_keep_their_effects()
    {
        Assert.Equal(1.5f, Hit("lift").LaunchHeightFactor);
        Assert.NotNull(Hit("reel").PushDirection);
    }

    [Theory]
    [InlineData(10, 30, 7)]
    [InlineData(10, 100, 0)]
    [InlineData(1, 99, 1)]
    [InlineData(5, 30, 4)]
    [InlineData(10, 0, 10)]
    [InlineData(0, 30, 0)]
    [InlineData(10, 150, 0)]
    [InlineData(10, -20, 10)]
    public void Super_armor_damage_rounds_to_the_nearest_point_and_keeps_at_least_1_under_100_percent(int damage, int resistance, int expected) =>
        Assert.Equal(expected, HitResolver.SuperArmorDamage(damage, resistance));

    [Fact]
    public void A_resistance_of_100_deals_0_and_99_on_a_1_damage_hit_still_deals_1()
    {
        _world[Player] = Armored(100);
        Assert.Equal(0, Hit("red").Damage);
        _world[Player] = Armored(99);
        Assert.Equal(1, Hit("one").Damage);
    }

    [Fact]
    public void A_claim_saying_the_target_has_super_armor_is_reported_and_the_resolvers_state_wins()
    {
        var e = Hit("red", seen: Armored(30));

        Assert.Equal(10, e.Damage);
        Assert.False(e.SuperArmored);
        Assert.True(e.Reaction.HasKnockback);
        var problem = Assert.Single(_resolver.Problems);
        Assert.Equal(ClaimProblemKind.StateMismatch, problem.Kind);
        Assert.Null(problem.ActualState!.Value.SuperArmor);
    }

    [Fact]
    public void A_claim_hiding_the_targets_super_armor_is_reported_and_the_resolvers_state_wins()
    {
        _world[Player] = Armored(30);
        var e = Hit("red", seen: Open);

        Assert.Equal(7, e.Damage);
        Assert.True(e.SuperArmored);
        Assert.Equal(ClaimProblemKind.StateMismatch, Assert.Single(_resolver.Problems).Kind);
    }

    [Fact]
    public void Super_armor_damage_still_stops_at_the_hp_left()
    {
        _world[Player] = Armored(30) with { HpLeft = 5 };
        Assert.Equal(5, Hit("orange").Damage);
    }

    [Theory]
    [InlineData("red")]
    [InlineData("orange")]
    public void A_skills_guard_window_blocks_frontal_red_and_orange_hits(string attack)
    {
        _world[Player] = SkillGuard(skillStart: 10, perfectTicks: 6);
        var e = Hit(attack, tick: 16);

        Assert.Equal(HitOutcome.Blocked, e.Outcome);
        Assert.Equal(0, e.Damage);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    public void A_frontal_red_hit_inside_a_skills_perfect_guard_window_is_a_perfect_guard(long tick)
    {
        _world[Player] = SkillGuard(skillStart: 10, perfectTicks: 6);
        Assert.Equal(HitOutcome.PerfectGuard, Hit("red", tick).Outcome);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    public void A_frontal_orange_hit_inside_a_skills_perfect_guard_window_is_only_blocked(long tick)
    {
        _world[Player] = SkillGuard(skillStart: 10, perfectTicks: 6);
        var e = Hit("orange", tick);

        Assert.Equal(HitOutcome.Blocked, e.Outcome);
        Assert.Equal(0, e.Damage);
        Assert.Equal(0, e.PoiseDamage);
        Assert.Null(e.BreakDamage);
    }

    [Fact]
    public void A_skills_guard_window_without_perfect_ticks_never_gives_a_perfect_guard()
    {
        _world[Player] = SkillGuard(skillStart: 10, perfectTicks: 0);
        Assert.Equal(HitOutcome.Blocked, Hit("red", tick: 10).Outcome);
    }

    [Theory]
    [InlineData("red", 10)]
    [InlineData("orange", 20)]
    public void A_hit_from_behind_a_skills_guard_window_lands(string attack, int damage)
    {
        _world[Player] = SkillGuard(skillStart: 10, perfectTicks: 6);
        _poses[Attacker] = new BodyPose(new Vector2(0, 3f), 0f);
        var e = Hit(attack, tick: 12);

        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Equal(damage, e.Damage);
    }

    [Fact]
    public void From_behind_a_skill_with_a_guard_and_super_armor_the_hit_lands_on_the_armor()
    {
        _world[Player] = SkillGuard(skillStart: 10, perfectTicks: 6) with { SuperArmor = 30 };
        Assert.Equal(HitOutcome.Blocked, Hit("orange", tick: 20).Outcome);
        _poses[Attacker] = new BodyPose(new Vector2(0, 3f), 0f);
        var e = Hit("orange", tick: 20);

        Assert.Equal(14, e.Damage);
        Assert.True(e.SuperArmored);
    }

    [Fact]
    public void The_guard_q_is_still_broken_by_an_orange_hit_and_perfect_guards_red_ones()
    {
        _world[Player] = Open with { Guard = new GuardSnapshot(10, 6, Arc) };
        Assert.Equal(HitOutcome.GuardBroken, Hit("orange", tick: 12).Outcome);
        Assert.Equal(HitOutcome.PerfectGuard, Hit("red", tick: 12).Outcome);
        Assert.Equal(HitOutcome.Blocked, Hit("red", tick: 16).Outcome);
    }
}
