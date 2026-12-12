using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Targets;

/// <summary>Enemy health that dies at 0, the Spawning and Dead states, and the resolver passing over both.</summary>
public class EnemyLifeTests
{
    private static TargetHealth Mortal(int max = 100) => new(new HealthTuning { MaxHp = max, AtZero = HealthAtZero.Die });

    [Fact]
    public void Damage_to_zero_dies_once_on_that_tick()
    {
        var h = Mortal();
        h.TakeDamage(60, worldTick: 10);
        Assert.False(h.IsDead);
        Assert.Null(h.DiedAtTick);

        Assert.Equal(40, h.TakeDamage(75, worldTick: 11));
        Assert.True(h.IsDead);
        Assert.Equal(11, h.DiedAtTick);
        Assert.Equal(0, h.Hp);
    }

    [Fact]
    public void Damage_after_death_does_nothing()
    {
        var h = Mortal();
        h.TakeDamage(100, worldTick: 5);
        Assert.Equal(0, h.TakeDamage(30, worldTick: 6));
        Assert.Equal(0, h.Hp);
        Assert.Equal(5, h.DiedAtTick);
    }

    [Fact]
    public void A_dead_target_never_refills()
    {
        var h = Mortal();
        h.TakeDamage(100, worldTick: 5);
        for (var i = 0; i < 1000; i++) h.Step();
        Assert.Equal(0, h.Hp);
        Assert.True(h.IsDead);
        Assert.Equal(0, h.RefillTicksLeft);
    }

    [Fact]
    public void The_refilling_mode_still_refills_and_never_dies()
    {
        var h = new TargetHealth(new HealthTuning { MaxHp = 100, RefillTicks = 3 });
        Assert.Equal(HealthAtZero.Refill, h.Tuning.AtZero);
        h.TakeDamage(100, worldTick: 5);
        Assert.False(h.IsDead);
        Assert.Null(h.DiedAtTick);
        for (var i = 0; i < 3; i++) h.Step();
        Assert.Equal(100, h.Hp);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(45)]
    public void Spawning_lasts_its_ticks_then_stands(int ticks)
    {
        var sm = new TargetStateMachine(new TargetTuning(), ticks);
        for (var i = 0; i < ticks; i++)
        {
            Assert.Equal(TargetState.Spawning, sm.State);
            Assert.Equal(TargetPosture.Spawning, sm.Posture);
            sm.Step();
        }
        Assert.Equal(TargetState.Standing, sm.State);
        Assert.Equal(TargetPosture.Upright, sm.Posture);
        Assert.Equal(ticks, sm.Tick);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void No_spawn_ticks_starts_standing(int ticks)
    {
        Assert.Equal(TargetState.Standing, new TargetStateMachine(new TargetTuning(), ticks).State);
    }

    [Fact]
    public void Hit_stop_pauses_the_spawn_in()
    {
        var sm = new TargetStateMachine(new TargetTuning(), 2) { Frozen = true };
        for (var i = 0; i < 10; i++) sm.Step();
        Assert.Equal(TargetState.Spawning, sm.State);
        sm.Frozen = false;
        sm.Step();
        sm.Step();
        Assert.Equal(TargetState.Standing, sm.State);
    }

    [Fact]
    public void A_spawning_target_ignores_hits_launches_and_staggers()
    {
        var sm = new TargetStateMachine(new TargetTuning(), 10);
        sm.TakeHit(HitOutcome.Hit, Vector3.UnitX, new HitReaction(4, 1f, 8), kind: AttackKind.Launcher);
        sm.TakeHit(HitOutcome.Hit);
        sm.Launch();
        sm.Stagger();
        Assert.Equal(TargetState.Spawning, sm.State);
        Assert.Equal(10, sm.StateTicksLeft);
        Assert.Equal(0, sm.DriveTicksLeft);
    }

    [Theory]
    [InlineData(TargetState.Standing)]
    [InlineData(TargetState.Flinch)]
    [InlineData(TargetState.Staggered)]
    [InlineData(TargetState.Downed)]
    [InlineData(TargetState.GettingUp)]
    [InlineData(TargetState.Spawning)]
    public void Dead_never_changes(TargetState from)
    {
        var sm = Reach(from);
        sm.Die();
        Assert.Equal(TargetState.Dead, sm.State);
        Assert.Equal(TargetPosture.Dead, sm.Posture);
        Assert.False(sm.IsInvulnerable);

        for (var i = 0; i < 300; i++)
        {
            sm.TakeHit(HitOutcome.Hit, Vector3.UnitX, new HitReaction(4, 1f, 8), kind: i % 2 == 0 ? AttackKind.Launcher : AttackKind.Basic);
            sm.Launch();
            sm.Stagger();
            if (i == 100) sm.Stop();
            sm.Step();
            sm.SyncAfterMove(sm.Velocity, onFloor: true, height: 0f);
            Assert.Equal(TargetState.Dead, sm.State);
            Assert.Equal(0, sm.DriveTicksLeft);
        }
    }

    [Fact]
    public void Death_stops_a_knockback_drive()
    {
        var sm = Standing();
        sm.TakeHit(HitOutcome.Hit, Vector3.UnitX, new HitReaction(4, 2f, 10));
        Assert.True(sm.DriveTicksLeft > 0);
        sm.Die();
        Assert.Equal(0, sm.DriveTicksLeft);
        Assert.Equal(0f, sm.Velocity.X);
    }

    [Fact]
    public void A_target_killed_in_the_air_falls_to_the_floor_and_stays_dead()
    {
        var sm = Standing();
        sm.Launch();
        sm.Step();
        var height = 0f;
        // Rise a little, then die.
        for (var i = 0; i < 10; i++)
        {
            height += sm.Velocity.Y * TargetStateMachine.DefaultTickSeconds;
            sm.SyncAfterMove(sm.Velocity, onFloor: false, height);
            sm.Step();
        }
        Assert.True(height > 0.3f);
        sm.Die();
        var landed = false;
        for (var i = 0; i < 300 && !landed; i++)
        {
            height += sm.Velocity.Y * TargetStateMachine.DefaultTickSeconds;
            landed = height <= 0f;
            if (landed) height = 0f;
            sm.SyncAfterMove(landed ? sm.Velocity with { Y = 0f } : sm.Velocity, landed, height);
            sm.Step();
        }
        Assert.True(landed);
        Assert.True(sm.OnFloor);
        Assert.Equal(TargetState.Dead, sm.State);
    }

    private static TargetStateMachine Standing()
    {
        var sm = new TargetStateMachine(new TargetTuning());
        sm.SyncAfterMove(Vector3.Zero, onFloor: true, height: 0f);
        return sm;
    }

    private static TargetStateMachine Reach(TargetState state)
    {
        if (state == TargetState.Spawning) return new TargetStateMachine(new TargetTuning(), 30);
        var sm = Standing();
        switch (state)
        {
            case TargetState.Flinch:
                sm.TakeHit(HitOutcome.Hit);
                break;
            case TargetState.Staggered:
                sm.Stagger();
                break;
            case TargetState.Downed:
            case TargetState.GettingUp:
                sm.Launch();
                sm.SyncAfterMove(new Vector3(0f, -1f, 0f), onFloor: true, height: 0f);
                if (state == TargetState.GettingUp)
                {
                    while (sm.State == TargetState.Downed) sm.Step();
                }
                break;
        }
        Assert.Equal(state, sm.State);
        return sm;
    }

    // The resolver reads posture from the target's state machine, as the game does.

    private const ulong Attacker = 1;
    private const ulong Enemy = 100;

    private static (HitResolver Resolver, TargetStateMachine State) World(int spawnTicks)
    {
        var sm = new TargetStateMachine(new TargetTuning(), spawnTicks);
        var resolver = new HitResolver(id => id == Enemy ? new TargetSnapshot(false, false, Team.Enemies, sm.Posture) : null);
        resolver.RegisterAttack(new AttackSpec("slash", 10));
        resolver.RegisterAttack(new AttackSpec("down", 12, Kind: AttackKind.DownAttack));
        return (resolver, sm);
    }

    private static IReadOnlyList<HitEvent> Claim(HitResolver resolver, TargetStateMachine sm, string attack, long activation, long tick)
    {
        resolver.Submit(new HitClaim(Attacker, Enemy, attack, activation, tick, new TargetSnapshot(false, false, Team.Enemies, sm.Posture)));
        return resolver.Resolve();
    }

    [Fact]
    public void Attacks_pass_over_a_spawning_target_without_using_it_up_and_land_on_the_tick_it_stands()
    {
        const int spawn = 3;
        var (resolver, sm) = World(spawn);
        resolver.BeginActivation(Attacker, "slash", 1, Team.Players);
        for (var tick = 0; tick < spawn; tick++)
        {
            Assert.Empty(Claim(resolver, sm, "slash", 1, tick));
            Assert.Equal(ClaimProblemKind.PassedOver, Assert.Single(resolver.Problems).Kind);
            sm.Step();
        }
        Assert.Equal(TargetState.Standing, sm.State);
        var hit = Assert.Single(Claim(resolver, sm, "slash", 1, spawn));
        Assert.Equal(HitOutcome.Hit, hit.Outcome);
        Assert.Equal(10, hit.Damage);
        Assert.Empty(resolver.Problems);
    }

    [Theory]
    [InlineData("slash")]
    [InlineData("down")]
    public void Attacks_pass_over_a_dead_target(string attack)
    {
        var (resolver, sm) = World(0);
        sm.Die();
        resolver.BeginActivation(Attacker, attack, 1, Team.Players);
        for (var tick = 0; tick < 5; tick++)
        {
            Assert.Empty(Claim(resolver, sm, attack, 1, tick));
            Assert.Equal(ClaimProblemKind.PassedOver, Assert.Single(resolver.Problems).Kind);
        }
    }

    [Fact]
    public void A_target_killed_while_downed_is_passed_over_by_the_down_attack()
    {
        var (resolver, sm) = World(0);
        sm.SyncAfterMove(Vector3.Zero, onFloor: true, height: 0f);
        sm.Launch();
        sm.SyncAfterMove(new Vector3(0f, -1f, 0f), onFloor: true, height: 0f);
        Assert.Equal(TargetState.Downed, sm.State);
        resolver.BeginActivation(Attacker, "down", 1, Team.Players);
        Assert.Single(Claim(resolver, sm, "down", 1, 0));
        sm.Die();
        resolver.BeginActivation(Attacker, "down", 2, Team.Players);
        Assert.Empty(Claim(resolver, sm, "down", 2, 1));
        Assert.Equal(ClaimProblemKind.PassedOver, Assert.Single(resolver.Problems).Kind);
    }

    [Fact]
    public void Enemy_tuning_builds_a_dying_health_and_a_spawning_state_machine()
    {
        var t = new EnemyTuning { MaxHp = 80, SpawnInTicks = 7 };
        Assert.Equal(new HealthTuning { MaxHp = 80, AtZero = HealthAtZero.Die }, t.Health);
        var sm = t.CreateStateMachine();
        Assert.Equal(TargetState.Spawning, sm.State);
        Assert.Equal(7, sm.StateTicksLeft);
        Assert.Same(t.Target, sm.Tuning);
    }

    [Fact]
    public void Good_enemy_tuning_is_kept()
    {
        var t = new EnemyTuning { MaxHp = 1, SpawnInTicks = 0, DespawnTicks = 1, Target = new TargetTuning { FlinchTicks = 3 } };
        Assert.Equal(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Bad_enemy_tuning_is_replaced()
    {
        var t = new EnemyTuning { MaxHp = 0, SpawnInTicks = -1, DespawnTicks = 0, Target = new TargetTuning { FlinchTicks = -2 } }.Sanitized(out var problems);
        Assert.Equal(new EnemyTuning(), t);
        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("Target.FlinchTicks", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_target_tuning_is_replaced()
    {
        var t = new EnemyTuning { Target = null! }.Sanitized(out var problems);
        Assert.Equal(new TargetTuning(), t.Target);
        Assert.Single(problems);
    }

    [Fact]
    public void An_unknown_health_mode_is_replaced()
    {
        var t = new HealthTuning { AtZero = (HealthAtZero)7 }.Sanitized(out var problems);
        Assert.Equal(HealthAtZero.Refill, t.AtZero);
        Assert.Single(problems);
    }
}
