using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

public class GuardResolverTests
{
    private const ulong Attacker = 1;
    private const ulong Player = 100;
    private const int PerfectTicks = 8;
    private const float Arc = 120f;

    private readonly Dictionary<ulong, TargetSnapshot> _world = [];
    private readonly Dictionary<ulong, BodyPose> _poses = [];
    private readonly HitResolver _resolver;
    private long _activation;

    public GuardResolverTests()
    {
        _resolver = new HitResolver(
            id => _world.TryGetValue(id, out var s) ? s : null,
            id => _poses.TryGetValue(id, out var p) ? p : null);
        _resolver.RegisterAttack(new AttackSpec("red", 10));
        _resolver.RegisterAttack(new AttackSpec("orange", 20, GuardBreak: true));
        // The player at the origin faces -Z (yaw 0); the attacker stands 1.5 m in front of it.
        _poses[Player] = new BodyPose(Vector2.Zero, 0f);
        _poses[Attacker] = new BodyPose(new Vector2(0, -1.5f), MathF.PI);
        _world[Player] = Guarding(-1);
    }

    private static TargetSnapshot Guarding(long freshPress, bool godMode = false) =>
        new(false, godMode, Team.Players, Guard: new GuardSnapshot(freshPress, PerfectTicks, Arc));

    private static readonly TargetSnapshot Open = new(false, false, Team.Players);

    /// <summary>Opens a new activation of <paramref name="attack"/> and returns its id.</summary>
    private long Swing(string attack = "red")
    {
        _activation++;
        Assert.True(_resolver.BeginActivation(Attacker, attack, _activation, Team.Enemies));
        return _activation;
    }

    private HitEvent? Touch(long activation, long tick, string attack = "red")
    {
        _resolver.Submit(new HitClaim(Attacker, Player, attack, activation, tick, _world[Player]));
        var events = _resolver.Resolve();
        return events.Count == 0 ? null : Assert.Single(events);
    }

    private void PlaceAttackerAtDegrees(float degrees, float distance = 1.5f)
    {
        // Degrees off the player's facing (-Z), positive to the player's left (yaw convention).
        var yaw = degrees * MathF.PI / 180f;
        _poses[Attacker] = new BodyPose(new Vector2(-MathF.Sin(yaw), -MathF.Cos(yaw)) * distance, 0f);
    }

    [Fact]
    public void A_guard_facing_the_attacker_blocks_with_no_damage()
    {
        var e = Touch(Swing(), 50);
        Assert.Equal(HitOutcome.Blocked, e!.Value.Outcome);
        Assert.Equal(0, e.Value.Damage);
    }

    [Fact]
    public void Without_a_guard_the_same_hit_lands()
    {
        _world[Player] = Open;
        var e = Touch(Swing(), 50);
        Assert.Equal(HitOutcome.Hit, e!.Value.Outcome);
        Assert.Equal(10, e.Value.Damage);
    }

    [Theory]
    [InlineData(0f, HitOutcome.Blocked)]
    [InlineData(59.5f, HitOutcome.Blocked)]
    [InlineData(60f, HitOutcome.Blocked)]
    [InlineData(-60f, HitOutcome.Blocked)]
    [InlineData(60.5f, HitOutcome.Hit)]
    [InlineData(-60.5f, HitOutcome.Hit)]
    [InlineData(90f, HitOutcome.Hit)]
    [InlineData(180f, HitOutcome.Hit)]
    public void The_frontal_arc_edges_are_half_the_arc_either_side_of_the_facing(float degrees, HitOutcome expected)
    {
        PlaceAttackerAtDegrees(degrees);
        Assert.Equal(expected, Touch(Swing(), 50)!.Value.Outcome);
    }

    [Fact]
    public void The_arc_follows_the_guards_facing_not_the_world()
    {
        // Attacker behind in world terms (+Z), the player turned around to face it.
        _poses[Attacker] = new BodyPose(new Vector2(0, 1.5f), 0f);
        _poses[Player] = new BodyPose(Vector2.Zero, MathF.PI);
        Assert.Equal(HitOutcome.Blocked, Touch(Swing(), 50)!.Value.Outcome);
        _poses[Player] = new BodyPose(Vector2.Zero, 0f);
        Assert.Equal(HitOutcome.Hit, Touch(Swing(), 60)!.Value.Outcome);
    }

    [Theory]
    [InlineData(-1, false)] // touch one tick before the press
    [InlineData(0, true)] // touch on the press tick
    [InlineData(PerfectTicks - 1, true)] // the last tick inside the window
    [InlineData(PerfectTicks, false)] // one tick past it
    public void The_perfect_guard_window_is_measured_from_the_fresh_press(int touchAfterPress, bool perfect)
    {
        const long press = 200;
        _world[Player] = Guarding(press);
        var e = Touch(Swing(), press + touchAfterPress);
        Assert.Equal(perfect ? HitOutcome.PerfectGuard : HitOutcome.Blocked, e!.Value.Outcome);
        Assert.Equal(0, e.Value.Damage);
    }

    [Fact]
    public void The_window_is_measured_from_the_swings_first_touch_not_the_deciding_one()
    {
        const long press = 200;
        var swing = Swing();
        // First touch while dodging, 2 ticks before the press: an avoid, the swing isn't used up.
        _world[Player] = new TargetSnapshot(true, false, Team.Players);
        Assert.Equal(HitOutcome.Invulnerable, Touch(swing, press - 2)!.Value.Outcome);
        // The guard is up with a fresh press; the deciding touch is inside the window from the press, the first isn't.
        _world[Player] = Guarding(press);
        Assert.Equal(HitOutcome.Blocked, Touch(swing, press + 1)!.Value.Outcome);
    }

    [Fact]
    public void A_late_press_after_the_first_touch_is_not_perfect_even_inside_the_window()
    {
        // First touch while not guarding, avoided through god mode (so the swing stays live); the press comes after.
        var swing = Swing();
        _world[Player] = new TargetSnapshot(false, true, Team.Players);
        Assert.Equal(HitOutcome.GodMode, Touch(swing, 100)!.Value.Outcome);
        _world[Player] = Guarding(101);
        Assert.Equal(HitOutcome.Blocked, Touch(swing, 102)!.Value.Outcome);
    }

    [Fact]
    public void No_fresh_press_is_never_perfect() =>
        Assert.Equal(HitOutcome.Blocked, Touch(Swing(), 0)!.Value.Outcome);

    [Fact]
    public void A_zero_tick_window_is_never_perfect()
    {
        _world[Player] = new TargetSnapshot(false, false, Team.Players, Guard: new GuardSnapshot(50, 0, Arc));
        Assert.Equal(HitOutcome.Blocked, Touch(Swing(), 50)!.Value.Outcome);
    }

    [Fact]
    public void A_guard_breaking_attack_goes_through_the_guard_and_deals_its_damage()
    {
        var e = Touch(Swing("orange"), 50, "orange");
        Assert.Equal(HitOutcome.GuardBroken, e!.Value.Outcome);
        Assert.Equal(20, e.Value.Damage);
    }

    [Fact]
    public void A_guard_breaking_attack_also_goes_through_a_perfect_guard()
    {
        _world[Player] = Guarding(50);
        var e = Touch(Swing("orange"), 50, "orange");
        Assert.Equal(HitOutcome.GuardBroken, e!.Value.Outcome);
        Assert.Equal(20, e.Value.Damage);
    }

    [Fact]
    public void A_guard_breaking_attack_from_behind_is_a_plain_hit()
    {
        PlaceAttackerAtDegrees(180f);
        Assert.Equal(HitOutcome.Hit, Touch(Swing("orange"), 50, "orange")!.Value.Outcome);
    }

    [Theory]
    [InlineData(HitOutcome.Blocked)]
    [InlineData(HitOutcome.PerfectGuard)]
    [InlineData(HitOutcome.GuardBroken)]
    public void A_guarded_swing_is_used_up_and_does_not_hit_later_in_the_same_activation(HitOutcome first)
    {
        var attack = first == HitOutcome.GuardBroken ? "orange" : "red";
        _world[Player] = Guarding(first == HitOutcome.PerfectGuard ? 50 : -1);
        var swing = Swing(attack);
        Assert.Equal(first, Touch(swing, 50, attack)!.Value.Outcome);
        // The guard comes down while the hitbox is still live: nothing more from this swing.
        _world[Player] = Open;
        Assert.Null(Touch(swing, 51, attack));
        Assert.Null(Touch(swing, 52, attack));
        // The next swing hits.
        Assert.Equal(HitOutcome.Hit, Touch(Swing(attack), 53, attack)!.Value.Outcome);
    }

    [Fact]
    public void Invulnerability_beats_the_guard()
    {
        _world[Player] = new TargetSnapshot(true, false, Team.Players, Guard: new GuardSnapshot(-1, PerfectTicks, Arc));
        Assert.Equal(HitOutcome.Invulnerable, Touch(Swing(), 50)!.Value.Outcome);
    }

    [Fact]
    public void A_block_is_credited_over_god_mode_but_god_mode_still_stops_a_guard_break()
    {
        _world[Player] = Guarding(-1, godMode: true);
        Assert.Equal(HitOutcome.Blocked, Touch(Swing(), 50)!.Value.Outcome);
        Assert.Equal(HitOutcome.GodMode, Touch(Swing("orange"), 51, "orange")!.Value.Outcome);
    }

    [Fact]
    public void Without_the_attackers_position_the_hit_counts_as_from_the_front()
    {
        _poses.Remove(Attacker);
        var e = Touch(Swing(), 50);
        Assert.Equal(HitOutcome.Blocked, e!.Value.Outcome);
        Assert.Equal(Vector2.Zero, e.Value.Away);
    }

    [Fact]
    public void Without_the_targets_position_the_guard_cannot_face_the_attacker_so_the_hit_lands()
    {
        _poses.Remove(Player);
        var e = Touch(Swing(), 50);
        Assert.Equal(HitOutcome.Hit, e!.Value.Outcome);
        Assert.Equal(Vector2.Zero, e.Value.Away);
    }

    [Fact]
    public void The_event_points_away_from_the_attacker_from_the_resolvers_positions()
    {
        _poses[Attacker] = new BodyPose(new Vector2(3, -4), 0f);
        var e = Touch(Swing(), 50)!.Value;
        Assert.Equal(-0.6f, e.Away.X, 4);
        Assert.Equal(0.8f, e.Away.Y, 4);
    }

    [Fact]
    public void The_guard_check_uses_the_resolvers_state_not_the_claims()
    {
        // The claim says "guarding", the resolver's own state says not: the hit lands, and the mismatch is reported.
        var swing = Swing();
        _resolver.Submit(new HitClaim(Attacker, Player, "red", swing, 50, Guarding(-1)));
        _world[Player] = Open;
        var e = Assert.Single(_resolver.Resolve());
        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Contains(_resolver.Problems, p => p.Kind == ClaimProblemKind.StateMismatch);
    }

    [Fact]
    public void Guarded_hits_carry_no_hit_stop_or_knockback_and_a_guard_break_carries_the_attacks()
    {
        var reaction = new HitReaction(6, 0.5f, 8);
        _resolver.RegisterAttack(new AttackSpec("heavy", 10, Reaction: reaction));
        _resolver.RegisterAttack(new AttackSpec("heavy_break", 20, GuardBreak: true, Reaction: reaction));

        var blocked = Touch(Swing("heavy"), 50, "heavy")!.Value;
        Assert.Equal(HitOutcome.Blocked, blocked.Outcome);
        Assert.Equal(default, blocked.Reaction);
        Assert.False(blocked.StopsAttacker);

        _world[Player] = Guarding(55);
        var perfect = Touch(Swing("heavy"), 57, "heavy")!.Value;
        Assert.Equal(HitOutcome.PerfectGuard, perfect.Outcome);
        Assert.Equal(default, perfect.Reaction);
        Assert.False(perfect.StopsAttacker);

        var broken = Touch(Swing("heavy_break"), 90, "heavy_break")!.Value;
        Assert.Equal(HitOutcome.GuardBroken, broken.Outcome);
        Assert.Equal(reaction, broken.Reaction);
        Assert.True(broken.StopsAttacker);
    }

    [Fact]
    public void A_guard_break_is_the_swings_one_attacker_stop()
    {
        const ulong other = 200;
        _world[other] = Open;
        _poses[other] = new BodyPose(new Vector2(0.3f, 0), 0f);
        _resolver.RegisterAttack(new AttackSpec("heavy_break", 20, GuardBreak: true, Reaction: new HitReaction(6, 0.5f, 8)));
        var swing = Swing("heavy_break");
        Assert.True(Touch(swing, 50, "heavy_break")!.Value.StopsAttacker);
        _resolver.Submit(new HitClaim(Attacker, other, "heavy_break", swing, 51, Open));
        var second = Assert.Single(_resolver.Resolve());
        Assert.Equal(HitOutcome.Hit, second.Outcome);
        Assert.False(second.StopsAttacker);
    }
}

public class GuardRulesTests
{
    [Fact]
    public void An_attacker_on_the_targets_spot_counts_as_in_front() =>
        Assert.True(GuardRules.InFront(new BodyPose(Vector2.One, 1f), Vector2.One, 120f));

    [Theory]
    [InlineData(0f, 0f, true)]
    [InlineData(1f, 0f, false)] // a zero-width arc blocks only dead ahead
    [InlineData(179f, 360f, true)]
    [InlineData(180f, 360f, true)] // a full circle blocks from behind
    public void Arc_extremes(float attackerDegrees, float arc, bool inFront)
    {
        var yaw = attackerDegrees * MathF.PI / 180f;
        var attacker = new Vector2(-MathF.Sin(yaw), -MathF.Cos(yaw));
        Assert.Equal(inFront, GuardRules.InFront(new BodyPose(Vector2.Zero, 0f), attacker, arc));
    }

    [Fact]
    public void Away_from_an_attacker_on_the_same_spot_is_the_attackers_forward()
    {
        var away = GuardRules.Away(new BodyPose(Vector2.Zero, MathF.PI / 2), Vector2.Zero);
        Assert.Equal(-1f, away.X, 4);
        Assert.Equal(0f, away.Y, 4);
    }
}
