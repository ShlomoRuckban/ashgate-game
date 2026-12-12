using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Targets;

public class TargetStateMachineTests
{
    private static TargetStateMachine Machine(int flinch = 12) => new(new TargetTuning { FlinchTicks = flinch });

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(30)]
    public void A_hit_flinches_for_exactly_the_flinch_ticks(int flinch)
    {
        var m = Machine(flinch);
        m.TakeHit(HitOutcome.Hit);
        Assert.Equal(TargetState.Flinch, m.State);
        for (var i = 1; i < flinch; i++)
        {
            m.Step();
            Assert.Equal(TargetState.Flinch, m.State);
        }
        m.Step();
        Assert.Equal(TargetState.Standing, m.State);
        Assert.Equal(0, m.StateTicksLeft);
    }

    [Theory]
    [InlineData(HitOutcome.Invulnerable)]
    [InlineData(HitOutcome.GodMode)]
    public void An_avoided_hit_does_not_flinch(HitOutcome outcome)
    {
        var m = Machine();
        m.TakeHit(outcome);
        Assert.Equal(TargetState.Standing, m.State);
    }

    [Fact]
    public void A_hit_while_flinching_restarts_the_flinch()
    {
        var m = Machine(10);
        m.TakeHit(HitOutcome.Hit);
        for (var i = 0; i < 6; i++) m.Step();
        m.TakeHit(HitOutcome.Hit);
        Assert.Equal(10, m.StateTicksLeft);
    }

    [Fact]
    public void Zero_flinch_ticks_never_flinches()
    {
        var m = Machine(0);
        m.TakeHit(HitOutcome.Hit);
        Assert.Equal(TargetState.Standing, m.State);
    }

    [Fact]
    public void Each_step_advances_the_targets_own_tick()
    {
        var m = Machine();
        for (var i = 0; i < 5; i++) m.Step();
        Assert.Equal(5, m.Tick);
    }

    [Fact]
    public void Frozen_pauses_the_tick_and_the_flinch_and_both_resume_after()
    {
        var m = Machine(10);
        m.TakeHit(HitOutcome.Hit);
        m.Step();
        m.Step();
        m.Frozen = true;
        for (var i = 0; i < 50; i++) m.Step();
        Assert.Equal((TargetState.Flinch, 8, 2L), (m.State, m.StateTicksLeft, m.Tick));
        m.Frozen = false;
        for (var i = 0; i < 8; i++) m.Step();
        Assert.Equal((TargetState.Standing, 10L), (m.State, m.Tick));
    }

    [Fact]
    public void A_hit_while_frozen_still_flinches()
    {
        var m = Machine(4);
        m.Frozen = true;
        m.TakeHit(HitOutcome.Hit);
        m.Step();
        Assert.Equal((TargetState.Flinch, 4), (m.State, m.StateTicksLeft));
    }

    [Fact]
    public void Sanitized_replaces_a_negative_flinch()
    {
        var t = new TargetTuning { FlinchTicks = -1 }.Sanitized(out var problems);
        Assert.Equal(new TargetTuning().FlinchTicks, t.FlinchTicks);
        Assert.Single(problems);
        new TargetTuning { FlinchTicks = 0 }.Sanitized(out var none);
        Assert.Empty(none);
    }
}
