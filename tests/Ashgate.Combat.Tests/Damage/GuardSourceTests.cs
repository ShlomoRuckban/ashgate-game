using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Damage;

public class GuardSourceTests
{
    private const ulong Caster = 1;
    private const ulong Arrow = 2;
    private const ulong Player = 100;
    private const float Arc = 120f;
    private const float BodyRadius = 0.4f;

    private readonly Dictionary<ulong, BodyPose> _poses = [];
    private readonly HitResolver _resolver;
    private TargetSnapshot _player = Guarding();
    private long _activation;

    public GuardSourceTests()
    {
        _resolver = new HitResolver(
            id => id == Player ? _player : null,
            id => _poses.TryGetValue(id, out var p) ? p : null);
        _resolver.RegisterAttack(new AttackSpec("red_zone", 10));
        _resolver.RegisterAttack(new AttackSpec("orange_zone", 20, GuardBreak: true));
        _resolver.RegisterAttack(new AttackSpec("arrow", 5, Source: GuardSource.Projectile));
        // The player at the origin; the caster 3 m in front of it (-Z), facing it.
        _poses[Player] = new BodyPose(Vector2.Zero, 0f);
        _poses[Caster] = new BodyPose(new Vector2(0, -3f), MathF.PI);
    }

    private static TargetSnapshot Guarding() => new(false, false, Team.Players, Guard: new GuardSnapshot(-1, 8, Arc));

    /// <summary>The player guards facing the caster (yaw 0, toward -Z) or away from it (yaw pi).</summary>
    private void GuardFacing(bool caster) => _poses[Player] = _poses[Player] with { Yaw = caster ? 0f : MathF.PI };

    private HitEvent? Hit(string attack, ulong? source = null, BodyPose? fixedSource = null)
    {
        _activation++;
        Assert.True(_resolver.BeginActivation(Caster, attack, _activation, Team.Enemies, source, fixedSource));
        _resolver.Submit(new HitClaim(Caster, Player, attack, _activation, 50, _player));
        var events = _resolver.Resolve();
        return events.Count == 0 ? null : Assert.Single(events);
    }

    private bool PlayerInside(PlacedZone zone) => zone.Contains(_poses[Player].Position, 0f, BodyRadius);

    [Fact]
    public void A_landed_zone_hit_carries_its_reaction_but_never_stops_the_caster()
    {
        var zoneSpec = new TelegraphZone(ZoneShape.Circle(2f), WarningColour.Red, 24, 6)
            .HitSpec(new AttackSpec("frozen_zone", 10, Reaction: new HitReaction(6, 0.5f, 8)), out _);
        Assert.True(_resolver.RegisterAttack(zoneSpec));
        _player = new TargetSnapshot(false, false, Team.Players);
        var hit = Hit("frozen_zone")!.Value;
        Assert.Equal(HitOutcome.Hit, hit.Outcome);
        Assert.Equal(6, hit.Reaction.HitStopTicks);
        Assert.False(hit.StopsAttacker);
        // A melee swing's first landed hit still stops its attacker.
        _resolver.RegisterAttack(new AttackSpec("swing", 10, Reaction: new HitReaction(6, 0.5f, 8)));
        Assert.True(Hit("swing")!.Value.StopsAttacker);
    }

    [Fact]
    public void A_zone_on_the_players_own_spot_is_blocked_facing_the_caster_and_lands_facing_away()
    {
        // The caster chose the player's spot as the anchor.
        var zone = PlacedZone.At(ZoneShape.Circle(1.5f), new BodyPose(_poses[Player].Position, MathF.PI));
        Assert.True(PlayerInside(zone));

        GuardFacing(caster: true);
        Assert.Equal(HitOutcome.Blocked, Hit("red_zone")!.Value.Outcome);
        GuardFacing(caster: false);
        Assert.Equal(HitOutcome.Hit, Hit("red_zone")!.Value.Outcome);
    }

    [Fact]
    public void A_guard_facing_the_caster_blocks_a_zone_centred_behind_the_player()
    {
        var zone = PlacedZone.At(ZoneShape.Circle(2f), new BodyPose(new Vector2(0, 1.5f), 0f));
        Assert.True(PlayerInside(zone));
        GuardFacing(caster: true);
        Assert.Equal(HitOutcome.Blocked, Hit("red_zone")!.Value.Outcome);
    }

    [Fact]
    public void An_orange_zone_breaks_a_guard_facing_the_caster()
    {
        GuardFacing(caster: true);
        Assert.Equal(HitOutcome.GuardBroken, Hit("orange_zone")!.Value.Outcome);
    }

    [Fact]
    public void Away_points_from_the_caster_not_from_the_zone()
    {
        // Caster off to the player's side, the zone behind the player: the push goes away from the caster.
        _poses[Caster] = new BodyPose(new Vector2(-3f, 0), 0f);
        _player = _player with { Guard = null };
        var e = Hit("red_zone")!.Value;
        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Equal(1f, e.Away.X, 4);
        Assert.Equal(0f, e.Away.Y, 4);
    }

    [Fact]
    public void A_missing_caster_position_blocks()
    {
        _poses.Remove(Caster);
        GuardFacing(caster: false);
        var e = Hit("red_zone")!.Value;
        Assert.Equal(HitOutcome.Blocked, e.Outcome);
        Assert.Equal(Vector2.Zero, e.Away);
    }

    [Fact]
    public void A_projectile_is_guarded_by_facing_the_projectile_not_the_archer()
    {
        // The archer is in front of the player, but its arrow arrives from behind.
        _poses[Arrow] = new BodyPose(new Vector2(0, 0.5f), 0f);
        GuardFacing(caster: true);
        var e = Hit("arrow", Arrow)!.Value;
        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Equal(0f, e.Away.X, 4);
        Assert.Equal(-1f, e.Away.Y, 4);

        GuardFacing(caster: false);
        Assert.Equal(HitOutcome.Blocked, Hit("arrow", Arrow)!.Value.Outcome);
    }

    [Fact]
    public void A_grazing_shot_from_the_front_is_blocked_by_its_travel_not_its_live_position()
    {
        // Live position 77 degrees off the guard's facing (outside a 120 degree arc), but the shot travels along +Z,
        // so it comes from straight in front.
        _poses[Arrow] = new BodyPose(new Vector2(0.45f, -0.1f), MathF.PI);
        GuardFacing(caster: true);
        var e = Hit("arrow", Arrow)!.Value;
        Assert.Equal(HitOutcome.Blocked, e.Outcome);
        Assert.Equal(0f, e.Away.X, 4);
        Assert.Equal(1f, e.Away.Y, 4);
    }

    [Fact]
    public void An_attack_with_an_undefined_guard_source_is_refused()
    {
        Assert.False(_resolver.RegisterAttack(new AttackSpec("odd", 5, Source: (GuardSource)7)));
        Assert.Null(_resolver.Attack("odd"));
    }

    [Fact]
    public void A_projectile_attack_refuses_a_fixed_source()
    {
        Assert.False(_resolver.BeginActivation(Caster, "arrow", 98, Team.Enemies, Arrow, new BodyPose(Vector2.Zero, 0f)));
    }

    [Fact]
    public void A_zone_measures_from_where_its_caster_stood_when_the_lead_started()
    {
        // The caster winds up in front of the player, then moves behind it before the zone hits.
        var run = new TelegraphRun(new TelegraphZone(ZoneShape.Circle(2f), WarningColour.Red, 24, 3), _poses[Caster], _poses[Player]);
        _poses[Caster] = new BodyPose(new Vector2(0, 3f), 0f);
        GuardFacing(caster: true);
        var e = Hit("red_zone", fixedSource: run.CasterPose)!.Value;
        Assert.Equal(HitOutcome.Blocked, e.Outcome);
        Assert.Equal(1f, e.Away.Y, 4);

        // Gone from the world entirely: the locked pose still decides.
        _poses.Remove(Caster);
        GuardFacing(caster: false);
        Assert.Equal(HitOutcome.Hit, Hit("red_zone", fixedSource: run.CasterPose)!.Value.Outcome);
    }

    [Fact]
    public void The_hp_cap_and_the_locked_caster_pose_hold_in_one_batch()
    {
        const ulong other = 101;
        var lockedCaster = _poses[Caster];
        // Player 1 has 15 HP and guards facing the locked caster; player 2 stands to its right and does the same.
        var world = new Dictionary<ulong, TargetSnapshot>
        {
            [Player] = Guarding() with { HpLeft = 15 },
            [other] = Guarding() with { HpLeft = 30 },
        };
        var poses = new Dictionary<ulong, BodyPose>
        {
            [Player] = new(Vector2.Zero, 0f),
            [other] = new(new Vector2(2f, 0f), MathF.Atan2(2f, 3f)),
            // The caster has since moved behind both players: judged from here, player 2's guard would miss it.
            [Caster] = new(new Vector2(0f, 3f), 0f),
        };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null, id => poses.TryGetValue(id, out var p) ? p : null);
        resolver.RegisterAttack(new AttackSpec("orange_zone", 20, GuardBreak: true));
        resolver.RegisterAttack(new AttackSpec("red_zone", 10));
        Assert.True(resolver.BeginActivation(Caster, "orange_zone", 1, Team.Enemies, fixedSource: lockedCaster));
        Assert.True(resolver.BeginActivation(Caster, "red_zone", 2, Team.Enemies, fixedSource: lockedCaster));
        resolver.Submit(new HitClaim(Caster, other, "red_zone", 2, 50, world[other]));
        resolver.Submit(new HitClaim(Caster, Player, "red_zone", 2, 50, world[Player]));
        resolver.Submit(new HitClaim(Caster, Player, "orange_zone", 1, 50, world[Player]));

        var events = resolver.Resolve();
        Assert.Equal(2, events.Count);
        // The orange zone breaks player 1's guard and is capped at its 15 HP; the red zone then passes over it.
        Assert.Equal((Player, HitOutcome.GuardBroken, 15), (events[0].TargetId, events[0].Outcome, events[0].Damage));
        Assert.Contains(resolver.Problems, p => p.Kind == ClaimProblemKind.PassedOver && p.Claim.TargetId == Player);
        // Player 2's guard is judged from the locked pose, so it blocks, and the push points from there.
        Assert.Equal((other, HitOutcome.Blocked, 0), (events[1].TargetId, events[1].Outcome, events[1].Damage));
        var expectedAway = Vector2.Normalize(new Vector2(2f, 3f));
        Assert.Equal(expectedAway.X, events[1].Away.X, 4);
        Assert.Equal(expectedAway.Y, events[1].Away.Y, 4);
    }

    [Fact]
    public void A_missing_projectile_position_blocks()
    {
        GuardFacing(caster: false);
        Assert.Equal(HitOutcome.Blocked, Hit("arrow", Arrow)!.Value.Outcome);
    }

    [Fact]
    public void A_projectile_attack_needs_a_source_to_open()
    {
        Assert.False(_resolver.BeginActivation(Caster, "arrow", 99, Team.Enemies));
        Assert.Equal(0, _resolver.OpenActivations);
    }

    [Fact]
    public void A_caster_sourced_attack_ignores_a_source_id()
    {
        _poses[Arrow] = new BodyPose(new Vector2(0, 0.5f), 0f);
        GuardFacing(caster: true);
        Assert.Equal(HitOutcome.Blocked, Hit("red_zone", Arrow)!.Value.Outcome);
    }

    [Fact]
    public void A_red_zone_run_through_the_resolver_hits_only_on_its_active_ticks()
    {
        // The zone node's flow: claims only while the run is active, for the targets it contains.
        _player = _player with { Guard = null };
        var run = new TelegraphRun(new TelegraphZone(ZoneShape.Circle(1f), WarningColour.Red, 24, 3), _poses[Caster], _poses[Player]);
        _activation++;
        Assert.True(_resolver.BeginActivation(Caster, "red_zone", _activation, Team.Enemies, fixedSource: run.CasterPose));
        var hits = 0;
        for (var tick = 1; tick < 40; tick++)
        {
            run.Step(tick);
            if (run.Hits && PlayerInside(run.Zone))
                _resolver.Submit(new HitClaim(Caster, Player, "red_zone", _activation, tick, _player));
            hits += _resolver.Resolve().Count;
        }
        Assert.Equal(1, hits);
    }
}
