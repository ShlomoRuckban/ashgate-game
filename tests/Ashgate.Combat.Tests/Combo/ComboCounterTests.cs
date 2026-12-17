using Ashgate.Combat.Combo;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Combo;

public class ComboCounterTests
{
    private const ulong Player = 1;
    private const ulong Dummy = 2;
    private const ulong OtherEnemy = 3;
    private const ulong Stranger = 9;

    private static ComboCounter Counter(int timeout = 120) => new(Player, new ComboTuning { TimeoutTicks = timeout });

    private static HitEvent Hit(ulong attacker = Player, ulong target = Dummy, HitOutcome outcome = HitOutcome.Hit) =>
        new(attacker, target, "strike", outcome == HitOutcome.Hit ? 10 : 0, outcome, 0);

    [Fact]
    public void Each_hit_from_the_owner_adds_one()
    {
        var c = Counter();
        for (var i = 1; i <= 5; i++)
        {
            Assert.True(c.Register(Hit(), i * 10));
            Assert.Equal(i, c.Count);
        }
        Assert.Equal(5, c.Max);
    }

    [Fact]
    public void Hits_on_different_enemies_all_add()
    {
        var c = Counter();
        c.Register(Hit(target: Dummy), 5);
        c.Register(Hit(target: OtherEnemy), 5);
        Assert.Equal(2, c.Count);
    }

    /// <summary>A hit kept out of the combo (the movement skill's run blast) neither adds nor keeps the combo alive.</summary>
    [Fact]
    public void Hits_kept_out_of_the_combo_do_not_add()
    {
        var c = Counter();
        c.Register(Hit(), 0);
        Assert.False(c.Register(Hit() with { CountsForCombo = false }, 1));
        Assert.Equal(1, c.Count);
        Assert.Equal(0, c.LastHitTick);
    }

    [Theory]
    [InlineData(HitOutcome.Invulnerable)]
    [InlineData(HitOutcome.GodMode)]
    public void Avoided_hits_do_not_add(HitOutcome outcome)
    {
        var c = Counter();
        c.Register(Hit(), 0);
        Assert.False(c.Register(Hit(outcome: outcome), 1));
        Assert.Equal(1, c.Count);
        Assert.Equal(0, c.LastHitTick);
    }

    [Theory]
    [InlineData(HitOutcome.Blocked)]
    [InlineData(HitOutcome.PerfectGuard)]
    public void A_guarded_hit_does_not_add(HitOutcome outcome)
    {
        var c = Counter();
        c.Register(Hit(), 0);
        Assert.False(c.Register(Hit(outcome: outcome), 1));
        Assert.Equal(1, c.Count);
        Assert.Equal(0, c.LastHitTick);
    }

    [Fact]
    public void Hits_by_other_attackers_do_not_add()
    {
        var c = Counter();
        Assert.False(c.Register(Hit(attacker: Stranger), 0));
        Assert.False(c.Register(Hit(attacker: Dummy, target: Player), 1));
        Assert.Equal(0, c.Count);
        Assert.Equal(0, c.Max);
    }

    [Fact]
    public void A_hit_on_the_owner_does_not_add()
    {
        var c = Counter();
        Assert.False(c.Register(Hit(attacker: Player, target: Player), 0));
        Assert.Equal(0, c.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(120)]
    public void The_combo_resets_on_the_exact_timeout_tick(int timeout)
    {
        var c = Counter(timeout);
        c.Register(Hit(), 100);
        c.Advance(100 + timeout - 1);
        Assert.Equal(1, c.Count);
        Assert.Equal(1, c.TicksLeft(100 + timeout - 1));
        c.Advance(100 + timeout);
        Assert.Equal(0, c.Count);
        Assert.Equal(0, c.TicksLeft(100 + timeout));
    }

    [Fact]
    public void A_hit_before_the_timeout_keeps_the_combo_and_restarts_the_timer()
    {
        var c = Counter(10);
        c.Register(Hit(), 0);
        c.Register(Hit(), 9);
        c.Advance(18);
        Assert.Equal(2, c.Count);
        c.Advance(19);
        Assert.Equal(0, c.Count);
    }

    [Fact]
    public void A_hit_on_the_timeout_tick_starts_a_new_combo()
    {
        var c = Counter(10);
        c.Register(Hit(), 0);
        c.Register(Hit(), 1);
        c.Register(Hit(), 11);
        Assert.Equal(1, c.Count);
        Assert.Equal(2, c.Max);
    }

    [Fact]
    public void Ignored_hits_do_not_restart_the_timer()
    {
        var c = Counter(10);
        c.Register(Hit(), 0);
        c.Register(Hit(attacker: Stranger), 9);
        c.Register(Hit(outcome: HitOutcome.Invulnerable), 9);
        c.Advance(10);
        Assert.Equal(0, c.Count);
    }

    [Fact]
    public void Max_combo_is_kept_after_a_reset()
    {
        var c = Counter(10);
        for (var i = 0; i < 4; i++) c.Register(Hit(), i);
        c.Advance(50);
        Assert.Equal(0, c.Count);
        Assert.Equal(4, c.Max);
        c.Register(Hit(), 60);
        c.Register(Hit(), 61);
        Assert.Equal(2, c.Count);
        Assert.Equal(4, c.Max);
        for (var i = 62; i < 65; i++) c.Register(Hit(), i);
        Assert.Equal(5, c.Max);
    }

    [Fact]
    public void A_new_run_clears_the_combo_and_the_max()
    {
        var c = Counter(10);
        for (var i = 0; i < 3; i++) c.Register(Hit(), i);
        c.ResetRun();
        Assert.Equal(0, c.Count);
        Assert.Equal(0, c.Max);
        Assert.Equal(-1, c.LastHitTick);
        c.Register(Hit(), 5);
        Assert.Equal(1, c.Count);
        Assert.Equal(1, c.Max);
        c.Advance(14);
        Assert.Equal(1, c.Count);
        c.Advance(15);
        Assert.Equal(0, c.Count);
    }

    [Fact]
    public void Ending_the_combo_keeps_the_max()
    {
        var c = Counter();
        for (var i = 0; i < 4; i++) c.Register(Hit(), i);
        c.EndCombo();
        Assert.Equal(0, c.Count);
        Assert.Equal(4, c.Max);
        Assert.Equal(0, c.TicksLeft(5));
        c.Register(Hit(), 6);
        Assert.Equal(1, c.Count);
        Assert.Equal(4, c.Max);
    }

    [Fact]
    public void A_hit_on_another_player_does_not_add()
    {
        const ulong otherPlayer = 4;
        var world = new Dictionary<ulong, TargetSnapshot>
        {
            [Player] = new(false, false, Team.Players),
            [otherPlayer] = new(false, false, Team.Players),
            [Dummy] = new(false, false, Team.Enemies),
        };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var state) ? state : null);
        resolver.RegisterAttack(new AttackSpec("strike", 10));
        resolver.BeginActivation(Player, "strike", 1, Team.Players);
        resolver.Submit(new HitClaim(Player, otherPlayer, "strike", 1, 5, world[otherPlayer]));
        resolver.Submit(new HitClaim(Player, Dummy, "strike", 1, 5, world[Dummy]));
        var c = Counter();
        foreach (var hit in resolver.Resolve()) c.Register(hit, 5);
        Assert.Equal(1, c.Count);
        Assert.Contains(resolver.Problems, p => p.Kind == ClaimProblemKind.SameTeam && p.Claim.TargetId == otherPlayer);
    }

    [Fact]
    public void Several_hits_on_one_tick_each_add()
    {
        var c = Counter();
        c.Register(Hit(target: Dummy), 7);
        c.Register(Hit(target: OtherEnemy), 7);
        c.Register(Hit(target: Dummy), 7);
        Assert.Equal(3, c.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_bad_timeout_is_replaced(int timeout)
    {
        var t = new ComboTuning { TimeoutTicks = timeout }.Sanitized(out var problems);
        Assert.Equal(new ComboTuning().TimeoutTicks, t.TimeoutTicks);
        Assert.Single(problems);
    }
}
