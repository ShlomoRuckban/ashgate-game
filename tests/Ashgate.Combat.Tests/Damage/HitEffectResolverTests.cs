using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

/// <summary>The skill hit effects on the resolver side: pull-in, knock-aside and the launch height factor.</summary>
public class HitEffectResolverTests
{
    private const ulong Attacker = 1;
    private const ulong Target = 100;
    private const float Stop = 1.2f;

    // Facing -Z (yaw 0): forward (0, -1), right (1, 0).
    private static readonly BodyPose Facing = new(Vector2.Zero, 0f);
    private static readonly HitReaction Pull = new(0, 5f, 10, Mode: KnockbackMode.PullIn, PullStopDistance: Stop);
    private static readonly HitReaction Aside = new(0, 2f, 10, Mode: KnockbackMode.Aside);

    private readonly Dictionary<ulong, BodyPose> _poses = [];
    private readonly HitResolver _resolver;
    private TargetSnapshot _target = new(false, false, Team.Enemies);
    private long _activation;

    public HitEffectResolverTests()
    {
        _resolver = new HitResolver(id => id == Target ? _target : null, id => _poses.TryGetValue(id, out var p) ? p : null);
        _poses[Attacker] = Facing;
    }

    private HitEvent Hit(string attack)
    {
        _activation++;
        Assert.True(_resolver.BeginActivation(Attacker, attack, _activation, Team.Players));
        _resolver.Submit(new HitClaim(Attacker, Target, attack, _activation, 10, _target));
        return Assert.Single(_resolver.Resolve());
    }

    private static Vector2 End(Vector2 target, (Vector2 Direction, float Distance, int Ticks) push) => target + push.Direction * push.Distance;

    [Fact]
    public void A_pull_in_ends_the_target_at_the_stop_distance_in_front_of_the_attacker()
    {
        var target = new Vector2(0f, -4f);
        var push = KnockbackRules.Resolve(Pull, Facing, target);
        Assert.Equal(new Vector2(0f, 1f), push.Direction);
        Assert.Equal(4f - Stop, push.Distance, 5);
        var end = End(target, push);
        Assert.Equal(0f, end.X, 5);
        Assert.Equal(-Stop, end.Y, 5);
    }

    [Theory]
    [InlineData(0f, -1.2f)]
    [InlineData(0f, -0.8f)]
    [InlineData(0.5f, -0.3f)]
    [InlineData(0f, 0f)]
    public void A_target_already_at_or_inside_the_stop_distance_doesnt_move(float x, float z)
    {
        var push = KnockbackRules.Resolve(Pull, Facing, new Vector2(x, z));
        Assert.Equal(0f, push.Distance, 5);
    }

    [Theory]
    [InlineData(0f, -2f)]
    [InlineData(3f, -1f)]
    [InlineData(-2.5f, -4f)]
    [InlineData(1.3f, 0.4f)]
    [InlineData(0f, -9f)]
    public void A_pull_in_never_ends_behind_the_attacker_or_nearer_than_the_stop(float x, float z)
    {
        var target = new Vector2(x, z);
        var push = KnockbackRules.Resolve(Pull, Facing, target);
        var end = End(target, push);
        Assert.True(end.Length() >= Stop - 1e-4f, $"ended {end.Length()} m from the attacker");
        Assert.True(Vector2.Dot(end, target) > 0f, "ended on the attacker's far side");
        Assert.True(push.Distance <= Pull.KnockbackDistance + 1e-5f, "pulled further than the knockback distance");
    }

    [Theory]
    [InlineData(0.5f, -2f, 1f)]
    [InlineData(-0.5f, -2f, -1f)]
    [InlineData(0f, -2f, 1f)]
    [InlineData(0f, 3f, 1f)]
    public void A_knock_aside_pushes_perpendicular_to_the_facing_away_from_its_line(float x, float z, float side)
    {
        var push = KnockbackRules.Resolve(Aside, Facing, new Vector2(x, z));
        Assert.Equal(new Vector2(side, 0f), push.Direction);
        Assert.Equal(Aside.KnockbackDistance, push.Distance, 5);
    }

    [Fact]
    public void A_knock_aside_follows_a_turned_facing()
    {
        // Facing -X: right is -Z.
        var turned = new BodyPose(new Vector2(2f, 2f), MathF.PI / 2f);
        var onLine = KnockbackRules.Resolve(Aside, turned, new Vector2(0f, 2f));
        Assert.Equal(0f, Vector2.Dot(onLine.Direction, turned.Forward), 5);
        Assert.Equal(-1f, onLine.Direction.Y, 5);
        var leftSide = KnockbackRules.Resolve(Aside, turned, new Vector2(0f, 2.5f));
        Assert.Equal(1f, leftSide.Direction.Y, 5);
    }

    [Fact]
    public void A_landed_pull_carries_the_pull_and_its_length_and_keeps_away_for_guards()
    {
        _resolver.RegisterAttack(new AttackSpec("pull", 10, Reaction: Pull));
        _poses[Target] = new BodyPose(new Vector2(0f, -3f), 0f);
        var e = Hit("pull");
        Assert.Equal(new Vector2(0f, 1f), e.Push);
        Assert.Equal(new Vector2(0f, -1f), e.Away);
        Assert.Equal(3f - Stop, e.Reaction.KnockbackDistance, 5);
        Assert.Equal(KnockbackMode.PullIn, e.Reaction.Mode);
    }

    [Fact]
    public void A_landed_knock_aside_carries_the_sideways_push()
    {
        _resolver.RegisterAttack(new AttackSpec("charge", 10, Reaction: Aside));
        _poses[Target] = new BodyPose(new Vector2(-0.3f, -1f), 0f);
        var e = Hit("charge");
        Assert.Equal(new Vector2(-1f, 0f), e.Push);
        Assert.Equal(Aside.KnockbackDistance, e.Reaction.KnockbackDistance, 5);
    }

    [Fact]
    public void A_pull_without_both_poses_moves_nothing()
    {
        _resolver.RegisterAttack(new AttackSpec("pull", 10, Reaction: Pull));
        var e = Hit("pull");
        Assert.Equal(Vector2.Zero, e.Push);
        Assert.False(e.Reaction.HasKnockback);
    }

    [Fact]
    public void A_guarded_pull_carries_no_reaction_and_pushes_along_away()
    {
        _resolver.RegisterAttack(new AttackSpec("pull", 10, Reaction: Pull));
        _poses[Target] = new BodyPose(new Vector2(0f, -3f), MathF.PI);
        _target = new TargetSnapshot(false, false, Team.Enemies, Guard: new GuardSnapshot(-100, 8, 120f));
        var e = Hit("pull");
        Assert.Equal(HitOutcome.Blocked, e.Outcome);
        Assert.Equal(default, e.Reaction);
        Assert.Null(e.PushDirection);
        Assert.Equal(e.Away, e.Push);
    }

    [Fact]
    public void A_push_away_hit_leaves_the_push_on_away()
    {
        _resolver.RegisterAttack(new AttackSpec("shove", 10, Reaction: new HitReaction(0, 1f, 8)));
        _poses[Target] = new BodyPose(new Vector2(1f, -1f), 0f);
        var e = Hit("shove");
        Assert.Null(e.PushDirection);
        Assert.Equal(e.Away, e.Push);
        Assert.Equal(1f, e.Reaction.KnockbackDistance);
    }

    [Theory]
    [InlineData(1.5f, 1.5f)]
    [InlineData(10f, AttackSpec.MaxLaunchHeightFactor)]
    [InlineData(0.1f, AttackSpec.MinLaunchHeightFactor)]
    [InlineData(-2f, AttackSpec.MinLaunchHeightFactor)]
    [InlineData(float.NaN, 1f)]
    [InlineData(float.PositiveInfinity, 1f)]
    public void The_resolver_keeps_the_launch_height_factor_inside_its_limits(float registered, float kept)
    {
        Assert.True(_resolver.RegisterAttack(new AttackSpec("launch", 10, Kind: AttackKind.Launcher, LaunchHeightFactor: registered)));
        Assert.Equal(kept, _resolver.Attack("launch")!.LaunchHeightFactor);
        Assert.Equal(kept, Hit("launch").LaunchHeightFactor);
    }

    [Fact]
    public void An_avoided_hit_carries_factor_1()
    {
        _resolver.RegisterAttack(new AttackSpec("launch", 10, Kind: AttackKind.Launcher, LaunchHeightFactor: 2f));
        _target = new TargetSnapshot(true, false, Team.Enemies);
        var e = Hit("launch");
        Assert.Equal(HitOutcome.Invulnerable, e.Outcome);
        Assert.Equal(1f, e.LaunchHeightFactor);
    }

    [Fact]
    public void The_resolver_keeps_the_mode_and_pull_stop_inside_their_limits()
    {
        _resolver.RegisterAttack(new AttackSpec("far", 1, Reaction: Pull with { PullStopDistance = 9f }));
        _resolver.RegisterAttack(new AttackSpec("nan", 1, Reaction: Pull with { PullStopDistance = float.NaN }));
        _resolver.RegisterAttack(new AttackSpec("odd", 1, Reaction: Pull with { Mode = (KnockbackMode)99 }));
        Assert.Equal(HitReaction.MaxPullStopDistance, _resolver.Attack("far")!.Reaction.PullStopDistance);
        Assert.Equal(HitReaction.MinPullStopDistance, _resolver.Attack("nan")!.Reaction.PullStopDistance);
        Assert.Equal(KnockbackMode.Away, _resolver.Attack("odd")!.Reaction.Mode);
        Assert.Equal(KnockbackMode.PullIn, _resolver.Attack("far")!.Reaction.Mode);
    }

    [Fact]
    public void A_pull_never_stops_nearer_than_the_minimum_stop()
    {
        var zero = Pull with { PullStopDistance = 0f };
        Assert.Equal(HitReaction.MinPullStopDistance, zero.Clamped().PullStopDistance);
        var target = new Vector2(0f, -4f);
        var end = End(target, KnockbackRules.Resolve(zero, Facing, target));
        Assert.Equal(HitReaction.MinPullStopDistance, end.Length(), 4);
        // Push-away and knock-aside reactions keep a stop of 0, so their events stay as they were.
        Assert.Equal(0f, new HitReaction(0, 1f, 8).Clamped().PullStopDistance);
        Assert.Equal(0f, Aside.Clamped().PullStopDistance);
    }

    [Fact]
    public void A_pull_too_short_to_matter_moves_nothing()
    {
        var push = KnockbackRules.Resolve(Pull, Facing, new Vector2(0f, -(Stop + KnockbackRules.MinPullTravel / 2f)));
        Assert.Equal(0f, push.Distance);
        Assert.Equal(0, push.Ticks);
    }

    [Fact]
    public void A_projectile_pull_reels_the_target_in_to_the_shooter()
    {
        const ulong arrow = 2;
        _resolver.RegisterAttack(new AttackSpec("hook", 5, Reaction: Pull, Source: GuardSource.Projectile));
        // The shooter at the origin, the target 4 m east, the hook flying east past the target.
        _poses[Target] = new BodyPose(new Vector2(4f, 0f), 0f);
        _poses[arrow] = new BodyPose(new Vector2(4.5f, 0f), -MathF.PI / 2f);
        _activation++;
        Assert.True(_resolver.BeginActivation(Attacker, "hook", _activation, Team.Players, arrow));
        _resolver.Submit(new HitClaim(Attacker, Target, "hook", _activation, 10, _target));
        var e = Assert.Single(_resolver.Resolve());
        Assert.Equal(-1f, e.Push.X, 5);
        Assert.Equal(0f, e.Push.Y, 5);
        Assert.Equal(4f - Stop, e.Reaction.KnockbackDistance, 4);
    }
}
