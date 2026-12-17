using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

public class HitResolverTests
{
    private static readonly TargetSnapshot Open = new(false, false, Team.Enemies);
    private static readonly TargetSnapshot Dodging = new(true, false, Team.Enemies);
    private static readonly TargetSnapshot God = new(false, true, Team.Enemies);

    private readonly Dictionary<ulong, TargetSnapshot> _world = [];
    private readonly HitResolver _resolver;

    public HitResolverTests()
    {
        _resolver = new HitResolver(id => _world.TryGetValue(id, out var s) ? s : null);
        _resolver.RegisterAttack(new AttackSpec("slash", 10));
        _resolver.RegisterAttack(new AttackSpec("stab", 25));
        _world[100] = Open;
        _world[200] = Open;
    }

    /// <summary>A claim for an activation the authority opened (opening it if needed).</summary>
    private HitClaim Claim(ulong attacker, ulong target, long activation = 1, long tick = 5, string attack = "slash", TargetSnapshot? seen = null, Team team = Team.Players)
    {
        _resolver.BeginActivation(attacker, attack, activation, team);
        return Raw(attacker, target, activation, tick, attack, seen);
    }

    /// <summary>A claim the authority did nothing for.</summary>
    private static HitClaim Raw(ulong attacker, ulong target, long activation = 1, long tick = 5, string attack = "slash", TargetSnapshot? seen = null) =>
        new(attacker, target, attack, activation, tick, seen ?? Open);

    private List<HitEvent> Resolve(params HitClaim[] claims)
    {
        foreach (var c in claims) _resolver.Submit(c);
        return [.. _resolver.Resolve()];
    }

    [Theory]
    [InlineData(false, false, HitOutcome.Hit, 10)]
    [InlineData(true, false, HitOutcome.Invulnerable, 0)]
    [InlineData(false, true, HitOutcome.GodMode, 0)]
    [InlineData(true, true, HitOutcome.Invulnerable, 0)]
    public void Outcome_and_damage_follow_the_hit_rules(bool invulnerable, bool godMode, HitOutcome outcome, int damage)
    {
        var state = new TargetSnapshot(invulnerable, godMode, Team.Enemies);
        _world[100] = state;
        var e = Assert.Single(Resolve(Claim(1, 100, seen: state)));
        Assert.Equal(outcome, e.Outcome);
        Assert.Equal(damage, e.Damage);
    }

    [Fact]
    public void Event_carries_attacker_target_attack_damage_outcome_and_tick()
    {
        var e = Assert.Single(Resolve(Claim(7, 200, activation: 3, tick: 42, attack: "stab")));
        Assert.Equal(new HitEvent(7, 200, "stab", 25, HitOutcome.Hit, 42, default, StopsAttacker: true, PoiseDamage: 25), e);
    }

    /// <summary>An attack kept out of the combo (a run blast) says so on its events, also through a use spec; a use can't change it.</summary>
    [Fact]
    public void An_attack_kept_out_of_the_combo_carries_that_on_its_events()
    {
        var blast = new AttackSpec("blast", 1) { CountsForCombo = false };
        _resolver.RegisterAttack(blast);
        Assert.False(Assert.Single(Resolve(Claim(1, 100, attack: "blast"))).CountsForCombo);
        Assert.True(_resolver.BeginActivation(1, "blast", 2, Team.Players, use: blast with { Damage = 2 }));
        Assert.False(Assert.Single(Resolve(Raw(1, 100, activation: 2, attack: "blast"))).CountsForCombo);
        Assert.False(_resolver.BeginActivation(1, "blast", 3, Team.Players, use: blast with { CountsForCombo = true }));
        Assert.True(Assert.Single(Resolve(Claim(1, 100, activation: 4))).CountsForCombo);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void A_landed_hit_carries_the_attacks_hit_stop_and_knockback_and_an_avoided_one_none(bool invulnerable, bool godMode, bool landed)
    {
        var reaction = new HitReaction(6, 0.4f, 8);
        _resolver.RegisterAttack(new AttackSpec("bash", 10, Reaction: reaction));
        var state = new TargetSnapshot(invulnerable, godMode, Team.Enemies);
        _world[100] = state;
        var e = Assert.Single(Resolve(Claim(1, 100, attack: "bash", seen: state)));
        Assert.Equal(landed ? reaction : default, e.Reaction);
    }

    [Fact]
    public void Only_the_first_landed_hit_of_an_activation_stops_the_attacker()
    {
        _world[300] = Open;
        // Two targets on one tick, then a third on a later tick, all in one swing.
        var first = Resolve(Claim(1, 200, tick: 5), Claim(1, 100, tick: 5));
        // Resolved in target-id order, so target 100 is the swing's first landed hit.
        Assert.Equal([true, false], first.OrderBy(e => e.TargetId).Select(e => e.StopsAttacker));
        Assert.False(Assert.Single(Resolve(Claim(1, 300, tick: 9))).StopsAttacker);
        // A new swing stops the attacker again.
        Assert.True(Assert.Single(Resolve(Claim(1, 100, activation: 2, tick: 20))).StopsAttacker);
    }

    [Fact]
    public void An_avoided_first_touch_leaves_the_attacker_stop_for_the_first_landed_hit()
    {
        _world[100] = Dodging;
        Assert.False(Assert.Single(Resolve(Claim(1, 100, tick: 5, seen: Dodging))).StopsAttacker);
        Assert.True(Assert.Single(Resolve(Claim(1, 200, tick: 6))).StopsAttacker);
    }

    [Fact]
    public void The_resolver_clamps_a_registered_reaction_to_the_limits()
    {
        Assert.True(_resolver.RegisterAttack(new AttackSpec("wild", 10, Reaction: new HitReaction(500, float.PositiveInfinity, 9000))));
        Assert.Equal(new HitReaction(HitReaction.MaxHitStopTicks, 0f, HitReaction.MaxKnockbackTicks), _resolver.Attack("wild")!.Reaction);
        Assert.True(_resolver.RegisterAttack(new AttackSpec("far", 10, Reaction: new HitReaction(-4, 50f, 0))));
        Assert.Equal(new HitReaction(0, HitReaction.MaxKnockbackDistance, 0), _resolver.Attack("far")!.Reaction);
        var e = Assert.Single(Resolve(Claim(1, 100, attack: "wild")));
        Assert.Equal(HitReaction.MaxHitStopTicks, e.Reaction.HitStopTicks);
        // The same unclamped spec registered again (another hitbox with the same data) is still accepted.
        Assert.True(_resolver.RegisterAttack(new AttackSpec("wild", 10, Reaction: new HitReaction(500, float.PositiveInfinity, 9000))));
    }

    [Fact]
    public void An_attack_registered_again_with_another_reaction_is_refused()
    {
        Assert.True(_resolver.RegisterAttack(new AttackSpec("bash", 10, Reaction: new HitReaction(6, 0.4f, 8))));
        Assert.False(_resolver.RegisterAttack(new AttackSpec("bash", 10, Reaction: new HitReaction(7, 0.4f, 8))));
        Assert.False(_resolver.RegisterAttack(new AttackSpec("bash", 10, Reaction: new HitReaction(6, 0.4f, 8, KnocksDown: true))));
    }

    [Fact]
    public void The_knocks_down_flag_survives_clamping_and_reaches_a_landed_hits_event_only()
    {
        Assert.True(_resolver.RegisterAttack(new AttackSpec("sweep", 10, Reaction: new HitReaction(500, 1f, 8, KnocksDown: true))));
        Assert.True(_resolver.Attack("sweep")!.Reaction.KnocksDown);
        Assert.True(Assert.Single(Resolve(Claim(1, 100, attack: "sweep"))).Reaction.KnocksDown);
        _world[200] = Dodging;
        Assert.False(Assert.Single(Resolve(Claim(1, 200, activation: 2, attack: "sweep", seen: Dodging))).Reaction.KnocksDown);
    }

    public static TheoryData<TargetPosture, AttackKind> FlooredOrGettingUpByEveryKind()
    {
        var data = new TheoryData<TargetPosture, AttackKind>();
        foreach (var posture in new[] { TargetPosture.Floored, TargetPosture.GettingUp })
            foreach (var kind in Enum.GetValues<AttackKind>())
                data.Add(posture, kind);
        return data;
    }

    [Theory]
    [MemberData(nameof(FlooredOrGettingUpByEveryKind))]
    public void A_player_floored_or_getting_up_is_passed_over_by_every_attack_kind(TargetPosture posture, AttackKind kind)
    {
        _resolver.RegisterAttack(new AttackSpec("enemy", 10, Kind: kind));
        var player = new TargetSnapshot(false, false, Team.Players, posture);
        _world[100] = player;
        Assert.Empty(Resolve(Claim(1, 100, attack: "enemy", seen: player, team: Team.Enemies)));
        Assert.Equal(ClaimProblemKind.PassedOver, Assert.Single(_resolver.Problems).Kind);
    }

    [Fact]
    public void A_target_is_hit_once_per_activation()
    {
        Assert.Single(Resolve(Claim(1, 100, tick: 5)));
        Assert.Empty(Resolve(Claim(1, 100, tick: 6)));
        Assert.Empty(Resolve(Claim(1, 100, tick: 7), Claim(1, 100, tick: 7)));
        Assert.Single(Resolve(Claim(1, 200, tick: 7)));
    }

    [Fact]
    public void Two_claims_on_one_tick_for_the_same_activation_and_target_give_one_event() =>
        Assert.Single(Resolve(Claim(1, 100), Claim(1, 100)));

    [Fact]
    public void A_new_activation_can_hit_the_same_target_again()
    {
        Assert.Single(Resolve(Claim(1, 100, activation: 1)));
        Assert.Single(Resolve(Claim(1, 100, activation: 2, tick: 6)));
    }

    [Fact]
    public void Activations_of_different_attackers_are_separate()
    {
        var events = Resolve(Claim(1, 100, activation: 1), Claim(2, 100, activation: 1));
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void An_avoided_hit_is_reported_once_and_the_same_activation_hits_once_the_target_is_vulnerable()
    {
        _world[100] = Dodging;
        Assert.Equal(HitOutcome.Invulnerable, Assert.Single(Resolve(Claim(1, 100, tick: 5, seen: Dodging))).Outcome);
        Assert.Empty(Resolve(Claim(1, 100, tick: 6, seen: Dodging)));
        _world[100] = Open;
        var hit = Assert.Single(Resolve(Claim(1, 100, tick: 7)));
        Assert.Equal((HitOutcome.Hit, 10, 7L), (hit.Outcome, hit.Damage, hit.Tick));
        Assert.Empty(Resolve(Claim(1, 100, tick: 8)));
    }

    [Fact]
    public void The_resolvers_own_state_wins_over_a_mismatching_claim_and_the_mismatch_is_reported()
    {
        _world[100] = Dodging;
        var claim = Claim(1, 100, seen: Open);
        var e = Assert.Single(Resolve(claim));
        Assert.Equal(HitOutcome.Invulnerable, e.Outcome);
        Assert.Equal(0, e.Damage);
        Assert.Equal(new ClaimProblem(claim, ClaimProblemKind.StateMismatch, Dodging), Assert.Single(_resolver.Problems));
    }

    [Fact]
    public void A_claim_that_the_target_is_invulnerable_does_not_save_it()
    {
        var e = Assert.Single(Resolve(Claim(1, 100, seen: God)));
        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Equal(ClaimProblemKind.StateMismatch, Assert.Single(_resolver.Problems).Kind);
    }

    [Fact]
    public void A_matching_claim_reports_no_problem()
    {
        Resolve(Claim(1, 100));
        Assert.Empty(_resolver.Problems);
    }

    [Fact]
    public void Claims_on_one_world_tick_are_ordered_by_attacker_then_target()
    {
        var events = Resolve(
            Claim(9, 200, tick: 5),
            Claim(3, 200, tick: 5),
            Claim(9, 100, tick: 5),
            Claim(3, 100, tick: 5));
        Assert.Equal(
            [(3UL, 100UL), (3UL, 200UL), (9UL, 100UL), (9UL, 200UL)],
            events.Select(e => (e.AttackerId, e.TargetId)).ToArray());
    }

    [Fact]
    public void Earlier_world_ticks_come_first()
    {
        var events = Resolve(Claim(1, 100, tick: 6), Claim(9, 200, tick: 5));
        Assert.Equal([5L, 6L], events.Select(e => e.Tick).ToArray());
    }

    [Fact]
    public void Order_decides_which_of_two_activations_hits_first()
    {
        var events = Resolve(Claim(2, 100, activation: 1, attack: "stab"), Claim(1, 100, activation: 1, attack: "slash"));
        Assert.Equal(["slash", "stab"], events.Select(e => e.AttackId).ToArray());
    }

    [Fact]
    public void Gone_targets_are_dropped_and_reported()
    {
        Assert.Empty(Resolve(Claim(1, 999)));
        Assert.Equal(ClaimProblemKind.UnknownTarget, Assert.Single(_resolver.Problems).Kind);
    }

    [Fact]
    public void An_activation_cannot_be_opened_for_an_unknown_attack_or_twice()
    {
        Assert.False(_resolver.BeginActivation(1, "nope", 1, Team.Players));
        Assert.True(_resolver.BeginActivation(1, "slash", 1, Team.Players));
        Assert.False(_resolver.BeginActivation(1, "stab", 1, Team.Players));
        Assert.Equal(1, _resolver.OpenActivations);
    }

    [Fact]
    public void A_claim_for_an_activation_the_authority_never_opened_is_dropped()
    {
        Assert.Empty(Resolve(Raw(1, 100, activation: 1), Raw(1, 100, activation: 2), Raw(1, 100, activation: 3)));
        Assert.All(_resolver.Problems, p => Assert.Equal(ClaimProblemKind.UnknownActivation, p.Kind));
        Assert.Equal(3, _resolver.Problems.Count);
        Assert.Equal(0, _resolver.OpenActivations);
    }

    [Fact]
    public void A_late_claim_after_the_activation_ended_does_not_hit_again_or_reopen_it()
    {
        var claim = Claim(1, 100, tick: 5);
        Assert.Single(Resolve(claim));
        _resolver.EndActivation(1, 1);
        Assert.Empty(Resolve(claim with { Tick = 6 }));
        Assert.Equal(ClaimProblemKind.UnknownActivation, Assert.Single(_resolver.Problems).Kind);
        Assert.Equal(0, _resolver.OpenActivations);
    }

    [Fact]
    public void A_claim_naming_another_attack_than_its_activation_is_dropped()
    {
        _resolver.BeginActivation(1, "slash", 1, Team.Players);
        Assert.Empty(Resolve(Raw(1, 100, attack: "stab")));
        Assert.Equal(ClaimProblemKind.AttackMismatch, Assert.Single(_resolver.Problems).Kind);
    }

    [Fact]
    public void An_attacker_cannot_hit_itself()
    {
        _world[1] = Open;
        Assert.Empty(Resolve(Claim(1, 1)));
        Assert.Equal(ClaimProblemKind.SelfHit, Assert.Single(_resolver.Problems).Kind);
    }

    [Theory]
    [InlineData(Team.Enemies, Team.Enemies)]
    [InlineData(Team.Players, Team.Players)]
    public void A_claim_on_the_attackers_own_team_is_dropped_and_reported(Team attacker, Team target)
    {
        _world[100] = Open with { Team = target };
        Assert.Empty(Resolve(Claim(1, 100, team: attacker, seen: _world[100])));
        var p = Assert.Single(_resolver.Problems);
        Assert.Equal((ClaimProblemKind.SameTeam, _world[100]), (p.Kind, p.ActualState));
    }

    [Theory]
    [InlineData(Team.Enemies, Team.Players)]
    [InlineData(Team.Players, Team.Enemies)]
    public void A_claim_on_the_other_team_hits(Team attacker, Team target)
    {
        _world[100] = Open with { Team = target };
        Assert.Equal(HitOutcome.Hit, Assert.Single(Resolve(Claim(1, 100, team: attacker, seen: _world[100]))).Outcome);
        Assert.Empty(_resolver.Problems);
    }

    [Fact]
    public void The_team_comes_from_the_resolvers_view_not_the_claim()
    {
        _world[100] = Open with { Team = Team.Enemies };
        Assert.Empty(Resolve(Claim(1, 100, team: Team.Enemies, seen: Open with { Team = Team.Players })));
        Assert.Equal(ClaimProblemKind.SameTeam, Assert.Single(_resolver.Problems).Kind);
    }

    [Fact]
    public void Resolve_consumes_the_pending_claims()
    {
        _resolver.Submit(Claim(1, 100));
        Assert.Equal(1, _resolver.PendingCount);
        _resolver.Resolve();
        Assert.Equal(0, _resolver.PendingCount);
        Assert.Empty(_resolver.Resolve());
    }

    [Fact]
    public void Ending_an_activation_forgets_it()
    {
        Resolve(Claim(1, 100, activation: 1), Claim(1, 100, activation: 2));
        Assert.Equal(2, _resolver.OpenActivations);
        _resolver.EndActivation(1, 1);
        Assert.Equal(1, _resolver.OpenActivations);
        _resolver.EndActivation(1, 2);
        Assert.Equal(0, _resolver.OpenActivations);
    }

    [Fact]
    public void Registering_an_attack_id_twice_keeps_the_first_spec_unless_identical()
    {
        Assert.True(_resolver.RegisterAttack(new AttackSpec("slash", 10)));
        Assert.False(_resolver.RegisterAttack(new AttackSpec("slash", 99)));
        Assert.Equal(10, _resolver.Attack("slash")!.Damage);
    }

    [Fact]
    public void A_landed_hit_carries_its_poise_damage_which_defaults_to_its_damage()
    {
        _resolver.RegisterAttack(new AttackSpec("shove", 4, PoiseDamage: 30));
        _resolver.RegisterAttack(new AttackSpec("tickle", 4, PoiseDamage: -5));
        Assert.Equal(10, Assert.Single(Resolve(Claim(1, 100, activation: 1))).PoiseDamage);
        Assert.Equal(30, Assert.Single(Resolve(Claim(1, 100, activation: 2, attack: "shove"))).PoiseDamage);
        Assert.Equal(0, Assert.Single(Resolve(Claim(1, 100, activation: 3, attack: "tickle"))).PoiseDamage);
    }

    [Fact]
    public void An_avoided_hit_carries_no_poise_damage()
    {
        _world[100] = Dodging;
        var e = Assert.Single(Resolve(Claim(1, 100, seen: Dodging)));
        Assert.Equal(HitOutcome.Invulnerable, e.Outcome);
        Assert.Equal(0, e.PoiseDamage);
    }

    [Fact]
    public void A_landed_hit_carries_its_break_damage_which_defaults_to_its_damage()
    {
        _resolver.RegisterAttack(new AttackSpec("crack", 4, BreakDamage: 30));
        _resolver.RegisterAttack(new AttackSpec("brush", 4, BreakDamage: -5));
        var unset = Assert.Single(Resolve(Claim(1, 100, activation: 1)));
        Assert.Null(unset.BreakDamage);
        Assert.Equal(10, unset.BreakDamageDealt);
        Assert.Equal(30, Assert.Single(Resolve(Claim(1, 100, activation: 2, attack: "crack"))).BreakDamageDealt);
        Assert.Equal(0, Assert.Single(Resolve(Claim(1, 100, activation: 3, attack: "brush"))).BreakDamageDealt);

        _world[100] = Dodging;
        var avoided = Assert.Single(Resolve(Claim(1, 100, activation: 4, attack: "crack", seen: Dodging)));
        Assert.Equal(0, avoided.BreakDamageDealt);
    }

    [Fact]
    public void A_claim_deals_the_use_numbers_the_authority_opened_the_activation_with()
    {
        var use = new AttackSpec("slash", 40, PoiseDamage: 55, BreakDamage: 60);
        Assert.True(_resolver.BeginActivation(1, "slash", 1, Team.Players, use: use));
        var hit = Assert.Single(Resolve(Raw(1, 100, activation: 1)));
        Assert.Equal(40, hit.Damage);
        Assert.Equal(55, hit.PoiseDamage);
        Assert.Equal(60, hit.BreakDamageDealt);

        // Another activation without a use, and the registered spec itself, keep the registered numbers.
        Assert.Equal(10, Assert.Single(Resolve(Claim(1, 200, activation: 2))).Damage);
        Assert.Equal(10, _resolver.Attack("slash")!.Damage);
    }

    [Fact]
    public void A_use_is_kept_inside_the_fixed_limits()
    {
        Assert.True(_resolver.RegisterAttack(new AttackSpec("rise", 10, Kind: AttackKind.Launcher)));
        var wild = new HitReaction(999, float.PositiveInfinity, 9000);
        Assert.True(_resolver.BeginActivation(1, "rise", 1, Team.Players,
            use: new AttackSpec("rise", 10, Reaction: wild, Kind: AttackKind.Launcher, LaunchHeightFactor: 9f)));
        var hit = Assert.Single(Resolve(Raw(1, 100, activation: 1, attack: "rise")));
        Assert.Equal(wild.Clamped(), hit.Reaction);
        Assert.Equal(AttackSpec.MaxLaunchHeightFactor, hit.LaunchHeightFactor);
    }

    [Fact]
    public void A_use_that_names_another_attack_or_changes_more_than_numbers_opens_nothing()
    {
        Assert.False(_resolver.BeginActivation(1, "slash", 1, Team.Players, use: new AttackSpec("stab", 40)));
        Assert.False(_resolver.BeginActivation(1, "slash", 2, Team.Players, use: new AttackSpec("slash", 40, Kind: AttackKind.Launcher)));
        Assert.False(_resolver.BeginActivation(1, "slash", 3, Team.Players, sourceId: 9, use: new AttackSpec("slash", 40, Source: GuardSource.Projectile)));
        Assert.False(_resolver.BeginActivation(1, "nothing", 4, Team.Players, use: new AttackSpec("nothing", 40)));
        Assert.False(_resolver.BeginActivation(1, "slash", 5, Team.Players, use: new AttackSpec("slash", 40, GuardBreak: true)));
        Assert.False(_resolver.BeginActivation(1, "slash", 6, Team.Players, use: new AttackSpec("slash", 40, FreezesAttacker: false)));
        Assert.False(_resolver.BeginActivation(1, "slash", 7, Team.Players, use: new AttackSpec("slash", 40, Reaction: new HitReaction(0, 0f, 0, KnocksDown: true))));
        Assert.Empty(Resolve(Raw(1, 100, activation: 1), Raw(1, 100, activation: 2), Raw(1, 100, activation: 3),
            Raw(1, 100, activation: 5), Raw(1, 100, activation: 6), Raw(1, 100, activation: 7)));
        // A pull-in pick turns the push into a pull: the mode may become a pull, nothing else.
        Assert.True(_resolver.BeginActivation(1, "slash", 8, Team.Players,
            use: new AttackSpec("slash", 40, Reaction: new HitReaction(0, 1f, 8, Mode: KnockbackMode.PullIn, PullStopDistance: 1f))));
        Assert.False(_resolver.BeginActivation(1, "slash", 9, Team.Players,
            use: new AttackSpec("slash", 40, Reaction: new HitReaction(0, 1f, 8, Mode: KnockbackMode.Aside))));
    }
}
