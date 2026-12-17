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
    public void Death_lets_a_running_drive_finish_and_ignores_new_drives()
    {
        var sm = Standing();
        sm.TakeHit(HitOutcome.Hit, Vector3.UnitX, new HitReaction(4, 2f, 10));
        var left = sm.DriveTicksLeft;
        sm.Die();
        Assert.Equal(left, sm.DriveTicksLeft);
        sm.Drive(new Vector3(0f, 0f, 5f), 30);
        Assert.Equal(left, sm.DriveTicksLeft);
        Assert.Equal(0f, sm.Velocity.Z);
        for (var i = 0; i < left; i++) sm.Step();
        Assert.Equal(0, sm.DriveTicksLeft);
        sm.Step();
        Assert.Equal(Vector3.Zero, sm.Velocity);
    }

    [Fact]
    public void A_spawning_target_ignores_drives()
    {
        var sm = new TargetStateMachine(new TargetTuning(), 10);
        sm.Drive(Vector3.UnitX * 5f, 10);
        Assert.Equal(0, sm.DriveTicksLeft);
        Assert.Equal(0f, sm.Velocity.X);
    }

    [Fact]
    public void Stop_keeps_a_spawning_or_dead_target_so()
    {
        var spawning = new TargetStateMachine(new TargetTuning(), 10);
        spawning.Step();
        spawning.Stop();
        Assert.Equal(TargetState.Spawning, spawning.State);
        Assert.Equal(9, spawning.StateTicksLeft);

        var dead = Standing();
        dead.Launch();
        dead.Die();
        dead.Stop();
        Assert.Equal(TargetState.Dead, dead.State);
        Assert.Equal(Vector3.Zero, dead.Velocity);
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
        Assert.Equal(t.Target.Sanitized(out _), sm.Tuning);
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

    [Fact]
    public void Enemy_timers_and_the_death_multiplier_are_capped()
    {
        var t = new EnemyTuning { SpawnInTicks = 601, DespawnTicks = 9999, DeathKnockbackMultiplier = float.NaN }.Sanitized(out var problems);
        Assert.Equal(EnemyTuning.MaxTimerTicks, t.SpawnInTicks);
        Assert.Equal(EnemyTuning.MaxTimerTicks, t.DespawnTicks);
        Assert.Equal(1f, t.DeathKnockbackMultiplier);
        Assert.Equal(3, problems.Count);
        Assert.Equal(1f, new EnemyTuning { DeathKnockbackMultiplier = 3.5f }.Sanitized(out _).DeathKnockbackMultiplier);
        Assert.Equal(0f, new EnemyTuning { DeathKnockbackMultiplier = 0f }.Sanitized(out _).DeathKnockbackMultiplier);
    }

    [Theory]
    [InlineData(-1, 0, 1)]
    [InlineData(EnemyTuning.MaxKillExp + 1, 0, 1)]
    [InlineData(0, 0, 0)]
    [InlineData(25, 25, 0)]
    [InlineData(EnemyTuning.MaxKillExp, EnemyTuning.MaxKillExp, 0)]
    public void Kill_exp_outside_its_range_falls_back_to_none(int exp, int kept, int problemCount)
    {
        var t = new EnemyTuning { KillExp = exp }.Sanitized(out var problems);
        Assert.Equal(kept, t.KillExp);
        Assert.Equal(problemCount, problems.Count);
    }

    [Fact]
    public void The_factories_sanitize_so_an_enemy_can_always_be_killed()
    {
        var bad = new EnemyTuning { MaxHp = 0, SpawnInTicks = 5000 };
        Assert.Equal(new EnemyTuning().MaxHp, bad.Health.MaxHp);
        Assert.Equal(EnemyTuning.MaxTimerTicks, bad.CreateStateMachine().StateTicksLeft);
        var life = new EnemyLife(bad);
        Assert.Equal(2, life.Problems.Count);
        Assert.Equal(new EnemyTuning().MaxHp, life.Health.MaxHp);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void A_health_built_from_unsanitized_tuning_still_dies(int max)
    {
        var h = new TargetHealth(new HealthTuning { MaxHp = max, AtZero = HealthAtZero.Die });
        Assert.Equal(1, h.MaxHp);
        h.TakeDamage(1, worldTick: 3);
        Assert.Equal(3, h.DiedAtTick);
    }

    // Same-tick claims: the resolver counts lethal damage within one batch.

    private static HitResolver HpWorld(Dictionary<ulong, TargetSnapshot> world)
    {
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        resolver.RegisterAttack(new AttackSpec("ten", 10));
        resolver.RegisterAttack(new AttackSpec("big", 25));
        return resolver;
    }

    [Fact]
    public void Two_lethal_claims_on_the_same_tick_give_one_hit_and_one_pass_over()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [Enemy] = new(false, false, Team.Enemies, HpLeft: 10) };
        var resolver = HpWorld(world);
        resolver.BeginActivation(1, "ten", 1, Team.Players);
        resolver.BeginActivation(2, "ten", 1, Team.Players);
        resolver.Submit(new HitClaim(2, Enemy, "ten", 1, 7, world[Enemy]));
        resolver.Submit(new HitClaim(1, Enemy, "ten", 1, 7, world[Enemy]));
        var e = Assert.Single(resolver.Resolve());
        Assert.Equal(1ul, e.AttackerId);
        Assert.Equal(HitOutcome.Hit, e.Outcome);
        Assert.Equal(10, e.Damage);
        var p = Assert.Single(resolver.Problems);
        Assert.Equal(ClaimProblemKind.PassedOver, p.Kind);
        Assert.Equal(2ul, p.Claim.AttackerId);
    }

    [Fact]
    public void Non_lethal_claims_in_one_batch_all_land_until_the_hp_runs_out()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [Enemy] = new(false, false, Team.Enemies, HpLeft: 25) };
        var resolver = HpWorld(world);
        for (ulong a = 1; a <= 4; a++)
        {
            resolver.BeginActivation(a, "ten", 1, Team.Players);
            resolver.Submit(new HitClaim(a, Enemy, "ten", 1, 7, world[Enemy]));
        }
        var events = resolver.Resolve();
        Assert.Equal([10, 10, 5], events.Select(e => e.Damage));
        Assert.Equal(ClaimProblemKind.PassedOver, Assert.Single(resolver.Problems).Kind);
    }

    [Fact]
    public void Damage_is_capped_at_the_hp_left()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [Enemy] = new(false, false, Team.Enemies, HpLeft: 10) };
        var resolver = HpWorld(world);
        resolver.BeginActivation(1, "big", 1, Team.Players);
        resolver.Submit(new HitClaim(1, Enemy, "big", 1, 7, world[Enemy]));
        Assert.Equal(10, Assert.Single(resolver.Resolve()).Damage);
    }

    [Fact]
    public void Lethal_damage_counts_only_within_one_batch()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [Enemy] = new(false, false, Team.Enemies, HpLeft: 10) };
        var resolver = HpWorld(world);
        resolver.BeginActivation(1, "ten", 1, Team.Players);
        resolver.Submit(new HitClaim(1, Enemy, "ten", 1, 7, world[Enemy]));
        Assert.Single(resolver.Resolve());
        // The snapshot is unchanged here, so the next batch starts from the same HP.
        resolver.BeginActivation(1, "ten", 2, Team.Players);
        resolver.Submit(new HitClaim(1, Enemy, "ten", 2, 8, world[Enemy]));
        Assert.Single(resolver.Resolve());
    }

    [Fact]
    public void A_target_without_hp_is_hit_by_every_claim_for_full_damage()
    {
        var world = new Dictionary<ulong, TargetSnapshot> { [Enemy] = new(false, false, Team.Enemies) };
        var resolver = HpWorld(world);
        for (ulong a = 1; a <= 3; a++)
        {
            resolver.BeginActivation(a, "big", 1, Team.Players);
            resolver.Submit(new HitClaim(a, Enemy, "big", 1, 7, world[Enemy]));
        }
        Assert.Equal([25, 25, 25], resolver.Resolve().Select(e => e.Damage));
        Assert.Empty(resolver.Problems);
    }

    // EnemyLife: one owner applies the damage, then the reaction, and the death.

    private static EnemyLife Life(int hp = 10, float multiplier = 1f)
    {
        var life = new EnemyLife(new EnemyTuning { MaxHp = hp, SpawnInTicks = 0, DeathKnockbackMultiplier = multiplier });
        life.State.SyncAfterMove(Vector3.Zero, onFloor: true, height: 0f);
        return life;
    }

    private static HitEvent Hit(int damage, long tick = 5, AttackKind kind = AttackKind.Basic) =>
        new(1, Enemy, "a", damage, HitOutcome.Hit, tick, new HitReaction(4, 2f, 10), true, kind, Vector2.UnitX);

    [Fact]
    public void A_lethal_event_leaves_the_enemy_dead_and_reports_the_death_once()
    {
        var life = Life();
        Assert.False(life.ApplyHit(Hit(4)).Killed);
        Assert.Equal(TargetPosture.Upright, life.State.Posture);
        Assert.True(life.ApplyHit(Hit(6, tick: 9)).Killed);
        Assert.Equal(TargetPosture.Dead, life.State.Posture);
        Assert.Equal(9, life.Health.DiedAtTick);
        Assert.False(life.ApplyHit(Hit(6, tick: 10)).Killed);
        Assert.Equal(9, life.Health.DiedAtTick);
        Assert.Equal(0, life.HitState(Team.Enemies).HpLeft);
    }

    [Fact]
    public void Apply_hit_reports_the_hp_actually_removed()
    {
        var life = Life(hp: 60);
        Assert.Equal(50, life.ApplyHit(Hit(50)).HpRemoved);
        // Overkill: a 50-damage hit on 10 HP left removes 10.
        Assert.Equal(10, life.ApplyHit(Hit(50, tick: 6)).HpRemoved);
        Assert.Equal(0, life.ApplyHit(Hit(50, tick: 7)).HpRemoved);
    }

    [Fact]
    public void A_hit_held_at_the_phase_floor_reports_what_it_removed()
    {
        var life = Life(hp: 100);
        life.Health.MinHp = 70;
        Assert.Equal(30, life.ApplyHit(Hit(50)).HpRemoved);
        Assert.Equal(0, life.ApplyHit(Hit(50, tick: 6)).HpRemoved);
        Assert.Equal(70, life.Health.Hp);
    }

    [Fact]
    public void A_guarded_event_removes_no_hp()
    {
        var life = Life();
        Assert.Equal(0, life.ApplyHit(Hit(99) with { Outcome = HitOutcome.Blocked }).HpRemoved);
    }

    [Fact]
    public void A_guarded_event_deals_no_damage_and_does_not_kill()
    {
        var life = Life();
        Assert.False(life.ApplyHit(Hit(99) with { Outcome = HitOutcome.Blocked }).Killed);
        Assert.Equal(10, life.Health.Hp);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void A_ground_kill_slides_by_the_knockback_scaled_by_the_multiplier_then_lies_still(float multiplier)
    {
        var plain = Life(hp: 100);
        plain.ApplyHit(Hit(10));
        var life = Life(multiplier: multiplier);
        Assert.True(life.ApplyHit(Hit(10)).Killed);
        Assert.Equal(TargetState.Dead, life.State.State);
        Assert.Equal(plain.State.DriveTicksLeft, life.State.DriveTicksLeft);
        Assert.Equal(plain.State.Velocity.X * multiplier, life.State.Velocity.X, 4);
        for (var i = 0; i <= 10; i++) life.State.Step();
        Assert.Equal(Vector3.Zero, life.State.Velocity);
        Assert.Equal(TargetState.Dead, life.State.State);
    }

    [Fact]
    public void A_zero_multiplier_drops_the_body_in_place()
    {
        var life = Life(multiplier: 0f);
        Assert.True(life.ApplyHit(Hit(10, kind: AttackKind.Launcher)).Killed);
        Assert.Equal(TargetState.Dead, life.State.State);
        Assert.Equal(Vector3.Zero, life.State.Velocity);
    }

    [Fact]
    public void A_killing_launcher_still_launches_the_body_which_lands_dead()
    {
        var plain = Life(hp: 100);
        plain.ApplyHit(Hit(10, kind: AttackKind.Launcher));
        var life = Life();
        Assert.True(life.ApplyHit(Hit(10, kind: AttackKind.Launcher)).Killed);
        Assert.Equal(TargetState.Dead, life.State.State);
        Assert.Equal(plain.State.Velocity.Y, life.State.Velocity.Y, 4);
        Assert.True(life.State.Velocity.Y > 0f);
        Assert.True(Fly(life.State));
        Assert.Equal(TargetState.Dead, life.State.State);
    }

    [Fact]
    public void An_air_kill_still_pops_the_body_which_lands_dead()
    {
        var life = Life(hp: 100);
        life.ApplyHit(Hit(10, kind: AttackKind.Launcher));
        // Fall well below the next pop's peak cap (launch peak minus the drop), then kill it with a basic hit.
        var height = 0f;
        do
        {
            life.State.Step();
            height += life.State.Velocity.Y * TargetStateMachine.DefaultTickSeconds;
            life.State.SyncAfterMove(life.State.Velocity, onFloor: false, height);
        }
        while (life.State.Velocity.Y > 0f || height > 0.6f);
        Assert.Equal(TargetState.Airborne, life.State.State);
        Assert.True(life.ApplyHit(Hit(90)).Killed);
        Assert.Equal(TargetState.Dead, life.State.State);
        Assert.True(life.State.Velocity.Y > 0f);
        Assert.True(Fly(life.State, height));
        Assert.Equal(TargetState.Dead, life.State.State);
    }

    /// <summary>Steps a body through the air until it is back on the floor at height 0; false if it never lands.</summary>
    private static bool Fly(TargetStateMachine sm, float height = 0f)
    {
        for (var i = 0; i < 600; i++)
        {
            sm.Step();
            height += sm.Velocity.Y * TargetStateMachine.DefaultTickSeconds;
            var landed = height <= 0f && sm.Velocity.Y <= 0f;
            if (landed) height = 0f;
            sm.SyncAfterMove(landed ? sm.Velocity with { Y = 0f } : sm.Velocity, landed, height);
            if (landed && i > 0) return true;
        }
        return false;
    }
}
