using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Targets;

/// <summary>Launch, pops, landing downed, getting up, and the airtime bound.</summary>
public class LaunchJuggleTests
{
    private const float Dt = TargetStateMachine.DefaultTickSeconds;

    /// <summary>A target on a flat floor at y = 0 (or <paramref name="floor"/>): the machine moves a 1-D body each tick.</summary>
    private sealed class Body
    {
        private readonly float _floor;

        public Body(TargetTuning? tuning = null, float floor = 0f)
        {
            _floor = floor;
            Y = floor;
            M = new TargetStateMachine(tuning ?? new TargetTuning());
            for (var i = 0; i < 3; i++) Tick();
        }

        public TargetStateMachine M { get; }
        public float Y;
        public float MaxY;
        public int Ticks;

        public void Tick()
        {
            M.Step(Dt);
            var v = M.Velocity;
            Y += v.Y * Dt;
            var onFloor = Y <= _floor && v.Y <= 0f;
            if (onFloor) Y = _floor;
            MaxY = MathF.Max(MaxY, Y);
            Ticks++;
            M.SyncAfterMove(onFloor ? v with { Y = 0f } : v, onFloor, Y);
        }

        /// <summary>Ticks until it lands downed (or <paramref name="limit"/>), with <paramref name="hitEvery"/> basic hits.</summary>
        public int AirtimeTicks(int? hitEvery = null, int limit = 2000)
        {
            var start = Ticks;
            while (M.State == TargetState.Airborne && Ticks - start < limit)
            {
                Tick();
                if (hitEvery is { } n && (Ticks - start) % n == 0) M.TakeHit(HitOutcome.Hit);
            }
            return Ticks - start;
        }
    }

    [Fact]
    public void A_launch_peaks_at_the_launch_height_and_lands_downed()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
        b.AirtimeTicks();
        Assert.Equal(TargetState.Downed, b.M.State);
        Assert.InRange(b.MaxY, b.M.Tuning.LaunchHeight - 0.01f, b.M.Tuning.LaunchHeight + 1e-4f);
    }

    [Fact]
    public void The_launch_height_counts_from_the_floor_the_target_stood_on()
    {
        var b = new Body(floor: 2f);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        Assert.InRange(b.MaxY, 2f + b.M.Tuning.LaunchHeight - 0.01f, 2f + b.M.Tuning.LaunchHeight + 1e-4f);
    }

    [Fact]
    public void A_floor_contact_while_still_rising_keeps_the_upward_speed_and_the_launch()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.M.Step(Dt);
        var rising = b.M.Velocity;
        Assert.True(rising.Y > 0f);
        b.M.SyncAfterMove(rising, onFloor: true, 0.05f);
        Assert.Equal(rising.Y, b.M.Velocity.Y);
        Assert.Equal(TargetState.Airborne, b.M.State);
        b.M.Step(Dt);
        Assert.True(b.M.Velocity.Y > 0f);
    }

    [Fact]
    public void Basic_attacks_never_launch_a_standing_target()
    {
        var b = new Body();
        for (var i = 0; i < 10; i++)
        {
            b.M.TakeHit(HitOutcome.Hit);
            b.Tick();
            Assert.NotEqual(TargetState.Airborne, b.M.State);
            Assert.Equal(0f, b.Y);
        }
        Assert.Equal(TargetState.Flinch, b.M.State);
    }

    [Fact]
    public void An_avoided_launch_does_nothing()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Invulnerable, AttackKind.Launcher);
        Assert.Equal(TargetState.Standing, b.M.State);
    }

    [Fact]
    public void A_pop_sets_the_upward_speed_and_never_adds_to_it()
    {
        var tuning = new TargetTuning { LaunchHeight = 3f, PopHeight = 0.6f, PopCount = 4 };
        var b = new Body(tuning);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        FallBelow(b, 1.5f);
        b.M.TakeHit(HitOutcome.Hit);
        var popSpeed = SpeedForRise(tuning, 0.6f);
        Assert.Equal(popSpeed, b.M.Velocity.Y, 3);
        b.M.TakeHit(HitOutcome.Hit);
        Assert.Equal(popSpeed, b.M.Velocity.Y, 3);
        Assert.Equal(1, b.M.PopsUsed);
    }

    private static float SpeedForRise(TargetTuning t, float rise) => MathF.Sqrt(2f * t.Gravity * rise) + t.Gravity * Dt / 2f;

    /// <summary>Ticks until the target falls and its feet are below <paramref name="height"/>.</summary>
    private static void FallBelow(Body b, float height)
    {
        for (var i = 0; i < 2000 && (b.M.Velocity.Y >= 0f || b.M.Height >= height); i++) b.Tick();
        Assert.Equal(TargetState.Airborne, b.M.State);
    }

    /// <summary>
    /// Launches, then hits every <paramref name="every"/> ticks from tick <paramref name="first"/> until it
    /// lands. Returns the airtime and <see cref="TargetStateMachine.LastPeak"/> after the launch and
    /// after each hit that popped. Every tick it checks that the feet stay at or below the peak in force.
    /// </summary>
    private static (int Airtime, List<float> Peaks) JuggleOnABeat(TargetTuning tuning, int first, int every)
    {
        var b = new Body(tuning);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        var peaks = new List<float> { b.M.LastPeak };
        var t = 0;
        while (b.M.State == TargetState.Airborne && t < 2000)
        {
            if (t >= first && (t - first) % every == 0)
            {
                var pops = b.M.PopsUsed;
                b.M.TakeHit(HitOutcome.Hit);
                if (b.M.PopsUsed > pops) peaks.Add(b.M.LastPeak);
            }
            var peak = b.M.LastPeak;
            b.Tick();
            t++;
            Assert.True(b.Y <= peak + 1e-4f, $"tick {t}: feet {b.Y} above the peak {peak}");
        }
        Assert.Equal(TargetState.Downed, b.M.State);
        return (t, peaks);
    }

    private static int LaunchAloneTicks(TargetTuning tuning)
    {
        var b = new Body(tuning);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        return b.AirtimeTicks();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(3, 6)]
    [InlineData(8, 4)]
    [InlineData(12, 10)]
    [InlineData(16, 14)]
    [InlineData(20, 12)]
    [InlineData(25, 3)]
    [InlineData(5, 24)]
    public void Each_pop_peaks_lower_than_the_one_before_and_never_shortens_the_airtime(int first, int every)
    {
        var t = new TargetTuning();
        var (airtime, peaks) = JuggleOnABeat(t, first, every);
        var shown = $"airtime {airtime}, peaks {string.Join(", ", peaks.Select(p => p.ToString("0.000")))}";
        Assert.Equal(t.LaunchHeight, peaks[0], 4);
        Assert.True(peaks.Count >= 2, shown);
        for (var i = 1; i < peaks.Count; i++) Assert.True(peaks[i] <= peaks[i - 1] - t.PopPeakDrop + 1e-4f, shown);
        Assert.True(airtime >= LaunchAloneTicks(t), shown);
    }

    [Fact]
    public void No_single_hit_shortens_a_launch()
    {
        var t = new TargetTuning();
        var alone = LaunchAloneTicks(t);
        for (var hitAt = 0; hitAt < alone; hitAt++)
        {
            var (airtime, _) = JuggleOnABeat(t, hitAt, 10000);
            Assert.True(airtime >= alone, $"hit on tick {hitAt}: {airtime} ticks against {alone}");
        }
    }

    [Fact]
    public void A_hit_on_a_rise_already_heading_higher_than_its_pop_changes_nothing()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.Tick();
        b.Tick();
        var rising = b.M.Velocity.Y;
        b.M.TakeHit(HitOutcome.Hit);
        Assert.Equal(rising, b.M.Velocity.Y);
        Assert.Equal(0, b.M.PopsUsed);
        Assert.Equal(b.M.PeakHeight, b.M.LastPeak);
        b.AirtimeTicks();
        Assert.InRange(b.MaxY, b.M.Tuning.LaunchHeight - 0.01f, b.M.Tuning.LaunchHeight + 1e-4f);
    }

    [Fact]
    public void A_hit_near_the_top_leaves_the_motion_and_the_pops_alone()
    {
        var t = new TargetTuning();
        var b = new Body(t);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        while (b.M.Height < t.LaunchHeight - t.PopPeakDrop / 2f) b.Tick();
        var rising = b.M.Velocity.Y;
        Assert.True(rising > 0f);
        b.M.TakeHit(HitOutcome.Hit);
        Assert.Equal(rising, b.M.Velocity.Y);
        FallBelow(b, t.LaunchHeight - t.PopPeakDrop / 2f);
        var falling = b.M.Velocity.Y;
        b.M.TakeHit(HitOutcome.Hit);
        Assert.Equal(falling, b.M.Velocity.Y);
        Assert.Equal(0, b.M.PopsUsed);
    }

    [Fact]
    public void Each_pop_peaks_the_drop_below_the_one_before_or_its_rise_above_the_hit()
    {
        var t = new TargetTuning();
        var b = new Body(t);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        var lastPeak = b.M.PeakHeight;
        for (var i = 0; i < t.PopCount; i++)
        {
            FallBelow(b, lastPeak - t.PopPeakDrop - t.MinPopLift - 0.05f);
            var height = b.M.Height;
            b.M.TakeHit(HitOutcome.Hit);
            Assert.Equal(i + 1, b.M.PopsUsed);
            Assert.Equal(MathF.Min(height + t.PopRise(i), lastPeak - t.PopPeakDrop), b.M.LastPeak, 4);
            Assert.Equal(SpeedForRise(t, b.M.LastPeak - height), b.M.Velocity.Y, 3);
            lastPeak = b.M.LastPeak;
        }
    }

    [Fact]
    public void A_drop_as_large_as_the_launch_height_means_hits_never_pop()
    {
        var t = new TargetTuning { PopPeakDrop = 1.4f, LaunchHeight = 1.4f };
        var (airtime, peaks) = JuggleOnABeat(t, 1, 3);
        Assert.Single(peaks);
        Assert.Equal(LaunchAloneTicks(t), airtime);
    }

    [Fact]
    public void A_launch_off_a_ledge_counts_from_where_the_target_is_now()
    {
        var m = new TargetStateMachine(new TargetTuning());
        m.SyncAfterMove(Vector3.Zero, true, 2f);
        m.SyncAfterMove(new Vector3(0f, -4f, 0f), false, 0.5f);
        m.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.Equal(0.5f + m.Tuning.LaunchHeight, m.PeakHeight, 4);
    }

    [Fact]
    public void A_launch_while_above_the_last_floor_still_counts_from_that_floor()
    {
        var m = new TargetStateMachine(new TargetTuning());
        m.SyncAfterMove(Vector3.Zero, true, 2f);
        m.SyncAfterMove(new Vector3(0f, 3f, 0f), false, 2.3f);
        m.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.Equal(2f + m.Tuning.LaunchHeight, m.PeakHeight, 4);
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(5, 0)]
    public void After_getting_up_a_launcher_only_flinches_for_the_guard_ticks(int getUpTicks, int invulnerableTicks)
    {
        var b = new Body(new TargetTuning
        {
            DownedTicks = 3, GetUpTicks = getUpTicks, GetUpInvulnerableTicks = invulnerableTicks, RelaunchGuardTicks = 5,
        });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        while (b.M.IsInvulnerable || b.M.Posture != TargetPosture.Upright) b.Tick();
        // Ticks down, getting up or invulnerable don't use up the guard.
        Assert.Equal(5, b.M.RelaunchGuardTicksLeft);
        for (var i = 0; i < 5; i++)
        {
            b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
            Assert.Equal(TargetState.Flinch, b.M.State);
            b.Tick();
        }
        Assert.Equal(0, b.M.RelaunchGuardTicksLeft);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
    }

    private static readonly HitReaction Push = new(4, 0.8f, 10);
    private static readonly Vector3 East = new(1f, 0f, 0f);

    [Fact]
    public void A_launcher_with_knockback_sends_the_target_straight_up()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, East, Push, Dt, AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
        Assert.Equal(0, b.M.DriveTicksLeft);
        b.Tick();
        Assert.Equal(0f, b.M.Velocity.X);
        Assert.True(b.M.Velocity.Y > 0f);
    }

    [Fact]
    public void A_basic_hit_on_an_airborne_target_pops_it_without_knockback()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        FallBelow(b, 1f);
        b.M.TakeHit(HitOutcome.Hit, East, Push, Dt);
        Assert.Equal(1, b.M.PopsUsed);
        Assert.Equal(0, b.M.DriveTicksLeft);
        Assert.Equal(0f, b.M.Velocity.X);
    }

    [Fact]
    public void A_launch_stops_a_knockback_still_running()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, East, Push, Dt);
        b.Tick();
        Assert.True(b.M.DriveTicksLeft > 0);
        b.M.TakeHit(HitOutcome.Hit, East, Push, Dt, AttackKind.Launcher);
        Assert.Equal(0, b.M.DriveTicksLeft);
        Assert.Equal(0f, b.M.Velocity.X);
    }

    [Fact]
    public void A_basic_hit_on_the_ground_still_knocks_back()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, East, Push, Dt);
        Assert.Equal(TargetState.Flinch, b.M.State);
        Assert.Equal(10, b.M.DriveTicksLeft);
        Assert.True(b.M.Velocity.X > 0f);
    }

    [Fact]
    public void A_launcher_launches_a_staggered_target_without_knockback()
    {
        var b = new Body();
        b.M.Stagger();
        b.M.TakeHit(HitOutcome.Hit, East, Push, Dt, AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
        Assert.Equal(0, b.M.DriveTicksLeft);
    }

    [Fact]
    public void A_target_that_never_got_up_has_no_relaunch_guard()
    {
        var b = new Body();
        Assert.Equal(0, b.M.RelaunchGuardTicksLeft);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.Equal(TargetState.Airborne, b.M.State);
    }

    [Fact]
    public void Each_pop_in_one_airtime_rises_less_and_they_run_out()
    {
        var t = new TargetTuning { PopHeight = 0.6f, PopCount = 4 };
        Assert.Equal([0.6f, 0.45f, 0.3f, 0.15f, 0f, 0f], Enumerable.Range(0, 6).Select(i => MathF.Round(t.PopRise(i), 4)));
        var b = new Body(t with { LaunchHeight = 5f });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        for (var i = 0; i < 4; i++)
        {
            FallBelow(b, b.M.LastPeak - t.PopPeakDrop - t.MinPopLift - 0.05f);
            b.M.TakeHit(HitOutcome.Hit);
        }
        Assert.Equal(4, b.M.PopsUsed);
        b.Tick();
        var falling = b.M.Velocity.Y;
        b.M.TakeHit(HitOutcome.Hit);
        Assert.Equal(falling, b.M.Velocity.Y);
    }

    [Fact]
    public void Pops_never_take_the_target_above_its_launch_height()
    {
        foreach (var every in new[] { 1, 2, 3, 5, 8, 13, 20 })
        {
            var b = new Body();
            b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
            b.AirtimeTicks(every);
            Assert.True(b.MaxY <= b.M.Tuning.LaunchHeight + 1e-4f, $"every {every}: peak {b.MaxY}");
        }
    }

    [Fact]
    public void A_new_launch_in_the_air_restores_the_pops_and_the_full_height()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        for (var i = 0; i < 2; i++)
        {
            FallBelow(b, b.M.LastPeak - b.M.Tuning.PopPeakDrop - b.M.Tuning.MinPopLift - 0.05f);
            b.M.TakeHit(HitOutcome.Hit);
        }
        Assert.Equal(2, b.M.PopsUsed);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.Equal(0, b.M.PopsUsed);
        Assert.Equal(b.M.Tuning.LaunchHeight, b.M.PeakHeight, 4);
        Assert.Equal(b.M.PeakHeight, b.M.LastPeak, 4);
    }

    [Fact]
    public void Landing_resets_the_pops_for_the_next_launch()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.Tick();
        b.M.TakeHit(HitOutcome.Hit);
        b.AirtimeTicks();
        Assert.Equal(0, b.M.PopsUsed);
    }

    [Fact]
    public void The_airtime_bound_is_the_launch_airtime_plus_each_pops_airtime()
    {
        var t = new TargetTuning();
        var launch = JuggleMath.LaunchAirtimeSeconds(t);
        Assert.Equal(2 * Math.Sqrt(2 * t.LaunchHeight / t.Gravity), launch, 6);
        var pops = Enumerable.Range(0, t.PopCount).Sum(i => JuggleMath.PopAirtimeSeconds(t, i));
        var seconds = launch + pops;
        var ticks = JuggleMath.AirtimeBoundTicks(t);
        Assert.InRange(ticks, seconds / Dt, seconds / Dt + 2 * (t.PopCount + 1));
        Assert.InRange(JuggleMath.AirtimeBoundTicks(t with { PopCount = 0 }), launch / Dt, launch / Dt + 2);
    }

    [Fact]
    public void Each_pops_airtime_falls_from_its_lowered_peak()
    {
        var t = new TargetTuning();
        for (var i = 0; i < t.PopCount; i++)
        {
            var peak = t.LaunchHeight - (i + 1) * t.PopPeakDrop;
            var expected = JuggleMath.RiseSeconds(t, Math.Min(t.PopRise(i), peak)) + JuggleMath.FallSeconds(t, peak);
            Assert.Equal(expected, JuggleMath.PopAirtimeSeconds(t, i), 6);
        }
        Assert.True(JuggleMath.AirtimeBoundTicks(t) < JuggleMath.AirtimeBoundTicks(t with { PopPeakDrop = TargetTuning.MinPopPeakDrop }));
        var noLift = t with { PopPeakDrop = t.LaunchHeight };
        Assert.All(Enumerable.Range(0, t.PopCount), i => Assert.Equal(0, JuggleMath.PopAirtimeSeconds(noLift, i)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(15)]
    [InlineData(20)]
    [InlineData(30)]
    public void Hitting_on_a_steady_beat_never_keeps_it_up_past_the_bound(int every)
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        var air = b.AirtimeTicks(every);
        Assert.Equal(TargetState.Downed, b.M.State);
        Assert.True(air <= JuggleMath.AirtimeBoundTicks(b.M.Tuning), $"every {every}: {air} ticks, bound {JuggleMath.AirtimeBoundTicks(b.M.Tuning)}");
    }

    [Fact]
    public void A_launch_with_no_hits_lands_within_a_tick_of_its_own_airtime()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        var air = b.AirtimeTicks();
        Assert.InRange(air, JuggleMath.LaunchAirtimeSeconds(b.M.Tuning) / Dt - 1, JuggleMath.LaunchAirtimeSeconds(b.M.Tuning) / Dt + 1);
    }

    [Fact]
    public void Downed_lasts_its_ticks_then_getting_up_then_standing()
    {
        var t = new TargetTuning { DownedTicks = 30, GetUpTicks = 10, GetUpInvulnerableTicks = 15 };
        var b = new Body(t);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        Assert.Equal(TargetState.Downed, b.M.State);
        Assert.Equal(TargetPosture.Downed, b.M.Posture);
        for (var i = 1; i < 30; i++)
        {
            b.Tick();
            Assert.Equal(TargetState.Downed, b.M.State);
            Assert.False(b.M.IsInvulnerable);
        }
        b.Tick();
        Assert.Equal(TargetState.GettingUp, b.M.State);
        Assert.Equal(TargetPosture.GettingUp, b.M.Posture);
        Assert.True(b.M.IsInvulnerable);
        for (var i = 1; i < 10; i++) b.Tick();
        Assert.Equal(TargetState.GettingUp, b.M.State);
        b.Tick();
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(TargetPosture.Upright, b.M.Posture);
        // Invulnerable for 15 ticks from the first get-up tick: 5 more standing.
        for (var i = 0; i < 4; i++)
        {
            Assert.True(b.M.IsInvulnerable);
            b.Tick();
        }
        Assert.True(b.M.IsInvulnerable);
        b.Tick();
        Assert.False(b.M.IsInvulnerable);
    }

    [Fact]
    public void Hits_do_nothing_to_a_target_down_or_getting_up()
    {
        var b = new Body(new TargetTuning { DownedTicks = 5, GetUpTicks = 5 });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        b.M.TakeHit(HitOutcome.Hit);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.Equal(TargetState.Downed, b.M.State);
        for (var i = 0; i < 5; i++) b.Tick();
        Assert.Equal(TargetState.GettingUp, b.M.State);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.M.Stagger();
        Assert.Equal(TargetState.GettingUp, b.M.State);
    }

    [Fact]
    public void A_down_attack_hit_neither_relaunches_a_downed_target_nor_extends_or_moves_it()
    {
        var b = new Body(new TargetTuning { DownedTicks = 10, GetUpTicks = 5 });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        Assert.Equal(TargetState.Downed, b.M.State);
        b.Tick();
        b.Tick();
        var left = b.M.StateTicksLeft;
        b.M.TakeHit(HitOutcome.Hit, new Vector3(1f, 0f, 0f), new HitReaction(5, 2f, 8), Dt, AttackKind.DownAttack);
        Assert.Equal(TargetState.Downed, b.M.State);
        Assert.Equal(left, b.M.StateTicksLeft);
        Assert.Equal(Vector3.Zero, b.M.Velocity);
        Assert.Equal(0, b.M.DriveTicksLeft);
        for (var i = 1; i < left; i++) b.Tick();
        Assert.Equal(TargetState.Downed, b.M.State);
        b.Tick();
        Assert.Equal(TargetState.GettingUp, b.M.State);
    }

    [Fact]
    public void Only_a_downed_target_takes_no_hit_stop()
    {
        var b = new Body(new TargetTuning { DownedTicks = 10, GetUpTicks = 5, GetUpInvulnerableTicks = 0 });
        Assert.True(b.M.TakesHitStop);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        Assert.True(b.M.TakesHitStop);
        b.AirtimeTicks();
        Assert.Equal(TargetState.Downed, b.M.State);
        Assert.False(b.M.TakesHitStop);
        for (var i = 0; i < 10; i++) b.Tick();
        Assert.Equal(TargetState.GettingUp, b.M.State);
        Assert.True(b.M.TakesHitStop);
    }

    [Fact]
    public void Zero_downed_and_get_up_ticks_stand_up_on_landing()
    {
        var b = new Body(new TargetTuning { DownedTicks = 0, GetUpTicks = 0, GetUpInvulnerableTicks = 0 });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.False(b.M.IsInvulnerable);
    }

    [Fact]
    public void Frozen_pauses_the_downed_timer_and_the_invulnerability()
    {
        var b = new Body(new TargetTuning { DownedTicks = 3, GetUpTicks = 2, GetUpInvulnerableTicks = 4 });
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.AirtimeTicks();
        b.M.Frozen = true;
        for (var i = 0; i < 10; i++) b.M.Step();
        Assert.Equal(TargetState.Downed, b.M.State);
        Assert.Equal(3, b.M.StateTicksLeft);
    }

    [Fact]
    public void Teleporting_a_launched_target_stops_the_launch()
    {
        var b = new Body();
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        b.Tick();
        b.M.Stop();
        Assert.Equal(TargetState.Standing, b.M.State);
        Assert.Equal(Vector3.Zero, b.M.Velocity);
    }

    [Fact]
    public void Without_a_reported_height_it_tracks_the_height_from_its_speed()
    {
        var m = new TargetStateMachine(new TargetTuning());
        m.SyncAfterMove(Vector3.Zero, true);
        m.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        var y = 0f;
        var peak = 0f;
        for (var i = 0; i < 200 && m.State == TargetState.Airborne; i++)
        {
            m.Step(Dt);
            var v = m.Velocity;
            y += v.Y * Dt;
            var onFloor = y <= 0f && v.Y <= 0f;
            if (onFloor) y = 0f;
            peak = MathF.Max(peak, y);
            m.SyncAfterMove(onFloor ? v with { Y = 0f } : v, onFloor);
            // On the landing tick the floor clamps the body, which the machine can't see without a reported height.
            if (!onFloor) Assert.Equal(y, m.Height, 3);
        }
        Assert.Equal(TargetState.Downed, m.State);
        Assert.InRange(peak, m.Tuning.LaunchHeight - 0.01f, m.Tuning.LaunchHeight + 1e-4f);
    }

    [Fact]
    public void Sanitizing_fixes_bad_launch_and_downed_values()
    {
        var bad = new TargetTuning
        {
            LaunchHeight = 0f, PopHeight = float.NaN, PopCount = -1, DownedTicks = -2, GetUpTicks = -3, GetUpInvulnerableTicks = -4,
            RelaunchGuardTicks = -5, MinPopLift = -0.1f,
        }.Sanitized(out var problems);
        Assert.Equal(new TargetTuning() with { }, bad);
        Assert.Equal(8, problems.Count);
        new TargetTuning { LaunchHeight = TargetTuning.MaxLaunchHeight + 1 }.Sanitized(out var tooHigh);
        Assert.Single(tooHigh);
        foreach (var drop in new[] { float.NaN, float.PositiveInfinity, TargetTuning.MaxLaunchHeight + 0.1f })
        {
            Assert.Equal(new TargetTuning().PopPeakDrop, new TargetTuning { PopPeakDrop = drop }.Sanitized(out var dropProblems).PopPeakDrop);
            Assert.Single(dropProblems);
        }
        foreach (var lift in new[] { float.NaN, float.NegativeInfinity, TargetTuning.MaxLaunchHeight + 0.1f })
        {
            Assert.Equal(new TargetTuning().MinPopLift, new TargetTuning { MinPopLift = lift }.Sanitized(out var liftProblems).MinPopLift);
            Assert.Single(liftProblems);
        }
        Assert.Equal(0f, new TargetTuning { MinPopLift = 0f }.Sanitized(out var noLift).MinPopLift);
        Assert.Empty(noLift);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.3f)]
    [InlineData(0.049f)]
    public void Sanitizing_raises_a_pop_peak_drop_below_the_minimum_to_it(float drop)
    {
        var sane = new TargetTuning { PopPeakDrop = drop }.Sanitized(out var problems);
        Assert.Equal(TargetTuning.MinPopPeakDrop, sane.PopPeakDrop);
        Assert.Single(problems);
        Assert.Equal(TargetTuning.MinPopPeakDrop, new TargetTuning { PopPeakDrop = TargetTuning.MinPopPeakDrop }.Sanitized(out var atMin).PopPeakDrop);
        Assert.Empty(atMin);
    }

    [Fact]
    public void A_hit_that_would_lift_less_than_the_minimum_is_not_a_pop()
    {
        var t = new TargetTuning();
        var b = new Body(t);
        b.M.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        FallBelow(b, b.M.LastPeak - t.PopPeakDrop - 0.01f);
        var falling = b.M.Velocity.Y;
        var lastPeak = b.M.LastPeak;
        b.M.TakeHit(HitOutcome.Hit);
        Assert.Equal(0, b.M.PopsUsed);
        Assert.Equal(falling, b.M.Velocity.Y);
        Assert.Equal(lastPeak, b.M.LastPeak);
    }
}
