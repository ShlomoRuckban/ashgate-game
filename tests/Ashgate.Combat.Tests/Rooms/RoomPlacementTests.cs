using System.Numerics;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Rooms;

public class RoomTuningTests
{
    [Fact]
    public void Good_values_are_kept()
    {
        var tuning = new RoomTuning { GateCloseTicks = 12, GateOpenTicks = 40, StuckTicks = 90, StuckDistance = 0.3f, OutOfBoundsTicks = 5, SpawnClearance = 2f };
        Assert.Equal(tuning, tuning.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(nameof(RoomTuning.GateCloseTicks))]
    [InlineData(nameof(RoomTuning.GateOpenTicks))]
    [InlineData(nameof(RoomTuning.StuckTicks))]
    [InlineData(nameof(RoomTuning.OutOfBoundsTicks))]
    public void Timers_outside_their_range_fall_back_to_the_default(string name)
    {
        var defaults = new RoomTuning();
        foreach (var bad in new[] { 0, -5, RoomTuning.MaxTicks + 1 })
        {
            var tuning = name switch
            {
                nameof(RoomTuning.GateCloseTicks) => defaults with { GateCloseTicks = bad },
                nameof(RoomTuning.GateOpenTicks) => defaults with { GateOpenTicks = bad },
                nameof(RoomTuning.StuckTicks) => defaults with { StuckTicks = bad },
                _ => defaults with { OutOfBoundsTicks = bad },
            };
            Assert.Equal(defaults, tuning.Sanitized(out var problems));
            Assert.Single(problems);
            Assert.Contains(name, problems[0]);
        }
    }

    [Fact]
    public void Distances_outside_their_range_fall_back_to_the_default()
    {
        var defaults = new RoomTuning();
        Assert.Equal(defaults, (defaults with { StuckDistance = 0f }).Sanitized(out var p1));
        Assert.Single(p1);
        Assert.Equal(defaults, (defaults with { StuckDistance = float.NaN }).Sanitized(out var p2));
        Assert.Single(p2);
        Assert.Equal(defaults, (defaults with { SpawnClearance = -1f }).Sanitized(out var p3));
        Assert.Single(p3);
        Assert.Equal(defaults, (defaults with { SpawnClearance = RoomTuning.MaxDistance + 1f }).Sanitized(out var p4));
        Assert.Single(p4);
        Assert.Equal(0f, (defaults with { SpawnClearance = 0f }).Sanitized(out var p5).SpawnClearance);
        Assert.Empty(p5);
        Assert.Equal(defaults, (defaults with { GateApproachMargin = -0.1f }).Sanitized(out var p6));
        Assert.Single(p6);
        Assert.Equal(defaults, (defaults with { GateApproachMargin = RoomTuning.MaxApproachMargin + 0.1f }).Sanitized(out var p7));
        Assert.Single(p7);
        Assert.Equal(defaults, (defaults with { SpawnRingStep = 0f }).Sanitized(out var p8));
        Assert.Single(p8);
        Assert.Equal(defaults, (defaults with { SpawnRingStep = float.NaN }).Sanitized(out var p9));
        Assert.Single(p9);
        Assert.Equal(defaults, (defaults with { SpawnMaxPush = RoomTuning.MaxDistance + 1f }).Sanitized(out var p10));
        Assert.Single(p10);
    }

    [Fact]
    public void A_max_push_under_one_ring_falls_back()
    {
        var sanitized = new RoomTuning { SpawnRingStep = 1f, SpawnMaxPush = 0.5f }.Sanitized(out var problems);
        Assert.Equal(1f, sanitized.SpawnRingStep);
        Assert.Equal(new RoomTuning().SpawnMaxPush, sanitized.SpawnMaxPush);
        Assert.Single(problems);
        Assert.Contains(nameof(RoomTuning.SpawnMaxPush), problems[0]);
    }

    [Fact]
    public void A_stuck_time_longer_than_a_kinds_slot_timeout_is_reported()
    {
        var tuning = new RoomTuning { StuckTicks = 181 };
        var problems = tuning.SlotTimeoutProblems(new Dictionary<string, int> { ["grunt"] = 180, ["heavy"] = 240 });
        Assert.Single(problems);
        Assert.Contains("grunt", problems[0]);
        // Equal is fine: the stuck check fires on the tick before the slot runs out.
        Assert.Empty((tuning with { StuckTicks = 180 }).SlotTimeoutProblems(new Dictionary<string, int> { ["grunt"] = 180 }));
    }
}

public class StuckWatchTests
{
    private static readonly RoomTuning Tuning = new() { StuckTicks = 10, StuckDistance = 0.5f };

    [Fact]
    public void It_counts_as_stuck_on_the_stuck_ticks_tick_in_a_row_without_progress()
    {
        var watch = new StuckWatch(Tuning);
        for (var t = 1; t < 10; t++) Assert.False(watch.Step(new Vector2(0.01f * t, 0f), wantsToWalk: true), $"tick {t}");
        Assert.True(watch.Step(new Vector2(0.1f, 0f), wantsToWalk: true));
        // The count starts again after a stuck report.
        Assert.False(watch.Step(new Vector2(0.1f, 0f), wantsToWalk: true));
        Assert.Equal(1, watch.Count);
    }

    [Fact]
    public void Walking_the_stuck_distance_starts_the_count_again()
    {
        var watch = new StuckWatch(Tuning);
        for (var t = 0; t < 9; t++) watch.Step(Vector2.Zero, true);
        Assert.False(watch.Step(new Vector2(0.5f, 0f), true));
        Assert.Equal(1, watch.Count);
        for (var t = 0; t < 8; t++) Assert.False(watch.Step(new Vector2(0.6f, 0f), true));
        Assert.True(watch.Step(new Vector2(0.6f, 0f), true));
    }

    [Fact]
    public void Walking_steadily_never_counts_as_stuck()
    {
        var watch = new StuckWatch(Tuning);
        for (var t = 0; t < 600; t++) Assert.False(watch.Step(new Vector2(0.06f * t, 0f), true), $"tick {t}");
    }

    [Fact]
    public void Jittering_on_one_spot_counts_as_stuck()
    {
        var watch = new StuckWatch(Tuning);
        var stuck = false;
        for (var t = 0; t < 10; t++) stuck |= watch.Step(new Vector2(t % 2 == 0 ? 0.4f : -0.4f, 0f) * 0.5f, true);
        Assert.True(stuck);
    }

    [Fact]
    public void A_tick_it_does_not_want_to_walk_starts_the_count_again()
    {
        var watch = new StuckWatch(Tuning);
        for (var t = 0; t < 9; t++) watch.Step(Vector2.Zero, true);
        Assert.False(watch.Step(Vector2.Zero, false));
        Assert.Equal(0, watch.Count);
        for (var t = 0; t < 9; t++) Assert.False(watch.Step(Vector2.Zero, true));
        Assert.True(watch.Step(Vector2.Zero, true));
    }

    [Fact]
    public void Standing_still_on_purpose_for_a_long_time_is_never_stuck()
    {
        var watch = new StuckWatch(Tuning);
        var target = new Vector2(5f, 0f);
        foreach (var phase in new[] { BrainPhase.Windup, BrainPhase.Attack, BrainPhase.Recover, BrainPhase.Idle, BrainPhase.Interrupted })
            for (var t = 0; t < 100; t++)
                Assert.False(watch.Step(Vector2.Zero, StuckWatch.WantsToWalk(TargetState.Standing, phase, target, Vector2.Zero, 0.5f)), $"{phase}");
        // Waiting for a slot at its hold point: the move target is where it stands.
        for (var t = 0; t < 100; t++)
            Assert.False(watch.Step(Vector2.Zero, StuckWatch.WantsToWalk(TargetState.Standing, BrainPhase.Chase, new Vector2(0.3f, 0f), Vector2.Zero, 0.5f)), "at its hold point");
    }

    [Fact]
    public void A_wedged_enemy_whose_slot_runs_out_is_still_caught_walking_to_its_hold_point()
    {
        // It walks at the player with a slot, then waits for one with its hold point far off: one count all along.
        var watch = new StuckWatch(Tuning);
        var stuck = false;
        for (var t = 0; t < 5; t++) stuck |= watch.Step(Vector2.Zero, StuckWatch.WantsToWalk(TargetState.Standing, BrainPhase.Chase, new Vector2(5f, 0f), Vector2.Zero, 0.5f));
        for (var t = 0; t < 5; t++) stuck |= watch.Step(Vector2.Zero, StuckWatch.WantsToWalk(TargetState.Standing, BrainPhase.Chase, new Vector2(3f, 1f), Vector2.Zero, 0.5f));
        Assert.True(stuck);
    }

    [Theory]
    [InlineData(BrainPhase.Windup)]
    [InlineData(BrainPhase.Attack)]
    [InlineData(BrainPhase.Recover)]
    [InlineData(BrainPhase.Idle)]
    [InlineData(BrainPhase.Interrupted)]
    [InlineData(BrainPhase.Dead)]
    public void Only_a_chase_wants_to_walk(BrainPhase phase)
    {
        var target = new Vector2(5f, 0f);
        Assert.True(StuckWatch.WantsToWalk(TargetState.Standing, BrainPhase.Chase, target, Vector2.Zero, 0.5f));
        Assert.False(StuckWatch.WantsToWalk(TargetState.Standing, phase, target, Vector2.Zero, 0.5f));
    }

    [Fact]
    public void A_body_reaction_no_target_or_a_near_target_does_not_want_to_walk()
    {
        var far = new Vector2(5f, 0f);
        foreach (var state in new[] { TargetState.Flinch, TargetState.Staggered, TargetState.Airborne, TargetState.Downed, TargetState.GettingUp, TargetState.Spawning, TargetState.Dead })
            Assert.False(StuckWatch.WantsToWalk(state, BrainPhase.Chase, far, Vector2.Zero, 0.5f), $"{state}");
        Assert.False(StuckWatch.WantsToWalk(TargetState.Standing, BrainPhase.Chase, null, Vector2.Zero, 0.5f));
        Assert.False(StuckWatch.WantsToWalk(TargetState.Standing, BrainPhase.Chase, new Vector2(0.4f, 0f), Vector2.Zero, 0.5f));
    }
}

public class OutOfBoundsWatchTests
{
    private static readonly RoomTuning Tuning = new() { OutOfBoundsTicks = 5 };

    [Fact]
    public void It_counts_as_out_on_the_out_of_bounds_ticks_tick_in_a_row_outside()
    {
        var watch = new OutOfBoundsWatch(Tuning);
        for (var t = 1; t < 5; t++) Assert.False(watch.Step(inside: false), $"tick {t}");
        Assert.True(watch.Step(inside: false));
        Assert.Equal(0, watch.Count);
    }

    [Fact]
    public void A_tick_inside_starts_the_count_again()
    {
        var watch = new OutOfBoundsWatch(Tuning);
        for (var t = 0; t < 4; t++) watch.Step(false);
        Assert.False(watch.Step(true));
        Assert.Equal(0, watch.Count);
        for (var t = 0; t < 4; t++) Assert.False(watch.Step(false));
        Assert.True(watch.Step(false));
    }

    [Fact]
    public void Clear_starts_the_count_again()
    {
        var watch = new OutOfBoundsWatch(Tuning);
        for (var t = 0; t < 4; t++) watch.Step(false);
        watch.Clear();
        Assert.False(watch.Step(false));
        Assert.Equal(1, watch.Count);
    }
}

public class SpawnClearanceTests
{
    private static bool Anywhere(Vector2 _) => true;

    [Fact]
    public void A_clear_spawn_point_is_kept()
    {
        Assert.True(SpawnClearance.TryPlace(new Vector2(3f, 4f), [new Vector2(0f, 0f)], 1.5f, Anywhere, out var placed));
        Assert.Equal(new Vector2(3f, 4f), placed);
    }

    [Fact]
    public void A_player_on_the_point_pushes_the_spawn_clear_of_them_by_the_nearest_ring()
    {
        var point = new Vector2(2f, 2f);
        Assert.True(SpawnClearance.TryPlace(point, [point], 1.5f, Anywhere, out var placed));
        Assert.True(Vector2.Distance(placed, point) >= 1.5f - 1e-4f);
        Assert.True(Vector2.Distance(placed, point) <= 1.5f + 1e-4f, $"pushed {Vector2.Distance(placed, point)} m, more than needed");
    }

    [Fact]
    public void A_player_near_the_point_pushes_it_away_from_them()
    {
        var point = new Vector2(0f, 0f);
        var player = new Vector2(-0.5f, 0f);
        Assert.True(SpawnClearance.TryPlace(point, [player], 1.5f, Anywhere, out var placed));
        Assert.True(Vector2.Distance(placed, player) >= 1.5f - 1e-4f);
        Assert.True(placed.X > 0.9f, $"placed at {placed}, not away from the player");
        Assert.True(MathF.Abs(placed.Y) < 1e-3f);
    }

    [Fact]
    public void Of_several_spots_on_the_nearest_ring_the_one_straight_away_from_the_player_wins()
    {
        // On the 1 m ring most directions are clear of a player 0.2 m off the point; the push must go straight away.
        Assert.True(SpawnClearance.TryPlace(Vector2.Zero, [new Vector2(-0.2f, 0f)], 1f, Anywhere, out var placed));
        Assert.Equal(1f, placed.X, 3);
        Assert.Equal(0f, placed.Y, 3);
    }

    [Fact]
    public void Every_player_is_kept_clear()
    {
        var point = Vector2.Zero;
        Vector2[] players = [new(-0.5f, 0f), new(1.2f, 0f), new(0f, 1.2f)];
        Assert.True(SpawnClearance.TryPlace(point, players, 1.5f, Anywhere, out var placed));
        foreach (var p in players) Assert.True(Vector2.Distance(placed, p) >= 1.5f - 1e-4f, $"{placed} is {Vector2.Distance(placed, p)} m from {p}");
    }

    [Fact]
    public void Spots_the_room_refuses_are_skipped()
    {
        var point = Vector2.Zero;
        // A wall at x >= 0.2: the push away from the player at -0.5 must turn aside instead.
        Assert.True(SpawnClearance.TryPlace(point, [new Vector2(-0.5f, 0f)], 1.5f, s => s.X < 0.2f, out var placed));
        Assert.True(placed.X < 0.2f);
        Assert.True(Vector2.Distance(placed, new Vector2(-0.5f, 0f)) >= 1.5f - 1e-4f);
    }

    [Fact]
    public void A_refused_point_moves_even_with_no_player()
    {
        Assert.True(SpawnClearance.TryPlace(Vector2.Zero, [], 1.5f, s => s.Length() > 0.9f, out var placed));
        Assert.Equal(1f, placed.Length(), 3);
    }

    [Fact]
    public void No_spot_left_keeps_the_point_and_says_so()
    {
        Assert.False(SpawnClearance.TryPlace(new Vector2(1f, 1f), [new Vector2(1f, 1f)], 1.5f, _ => false, out var placed));
        Assert.Equal(new Vector2(1f, 1f), placed);
    }

    [Fact]
    public void Bad_clearance_means_none()
    {
        Assert.True(SpawnClearance.TryPlace(Vector2.Zero, [Vector2.Zero], float.NaN, Anywhere, out var placed));
        Assert.Equal(Vector2.Zero, placed);
    }

    [Fact]
    public void The_ring_step_sets_where_the_push_lands()
    {
        // Clearance 1 from a player on the point: the nearest ring at or past 1 m.
        Assert.True(SpawnClearance.TryPlace(Vector2.Zero, [Vector2.Zero], 1f, Anywhere, out var placed, ringStep: 0.3f, maxPush: 5f));
        Assert.Equal(1.2f, placed.Length(), 3);
    }

    [Fact]
    public void The_max_push_limits_how_far_it_goes()
    {
        Assert.False(SpawnClearance.TryPlace(Vector2.Zero, [Vector2.Zero], 3f, Anywhere, out var placed, ringStep: 0.5f, maxPush: 2f));
        Assert.Equal(Vector2.Zero, placed);
        Assert.True(SpawnClearance.TryPlace(Vector2.Zero, [Vector2.Zero], 3f, Anywhere, out placed, ringStep: 0.5f, maxPush: 3f));
        Assert.Equal(3f, placed.Length(), 3);
    }

    [Fact]
    public void A_bad_ring_step_uses_the_default()
    {
        Assert.True(SpawnClearance.TryPlace(Vector2.Zero, [Vector2.Zero], 1f, Anywhere, out var placed, ringStep: float.NaN));
        Assert.Equal(1f, placed.Length(), 3);
        Assert.True(SpawnClearance.TryPlace(Vector2.Zero, [Vector2.Zero], 1f, Anywhere, out placed, ringStep: 0f));
        Assert.Equal(1f, placed.Length(), 3);
    }
}
