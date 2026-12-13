using Ashgate.Combat.Skills;
using Ashgate.Combat.Timing;

namespace Ashgate.Combat.Tests.Skills;

public class SkillCooldownsTests
{
    private static void Advance(SkillCooldowns c, int ticks)
    {
        for (var i = 0; i < ticks; i++) c.Advance();
    }

    [Fact]
    public void A_cooldown_set_on_tick_t_is_ready_on_t_plus_its_length_exactly()
    {
        var c = new SkillCooldowns();
        Advance(c, 7);
        c.Start("warrior.lunge", 120);
        Assert.Equal(120, c.TicksLeft("warrior.lunge"));
        Advance(c, 119);
        Assert.Equal(7 + 119, c.Now);
        Assert.Equal(1, c.TicksLeft("warrior.lunge"));
        Assert.False(c.IsReady("warrior.lunge"));
        c.Advance();
        Assert.Equal(7 + 120, c.Now);
        Assert.True(c.IsReady("warrior.lunge"));
        Assert.Equal(0, c.TicksLeft("warrior.lunge"));
    }

    [Fact]
    public void A_held_gameplay_clock_pauses_the_cooldown()
    {
        var clock = new GameplayClock();
        var c = new SkillCooldowns();
        c.Start("warrior.lunge", 60);
        long readyWorldTick = -1;
        for (long world = 1; world <= 200 && readyWorldTick < 0; world++)
        {
            if (clock.Advance(world)) c.Advance();
            // A hit on world tick 10 holds the clock on world ticks 11 to 18.
            if (world == 10) clock.HitStop.Start(hitTick: 10, ticks: 8);
            if (c.IsReady("warrior.lunge")) readyWorldTick = world;
        }
        Assert.Equal(60 + 8, readyWorldTick);
        Assert.Equal(60, clock.Tick);
    }

    [Fact]
    public void The_fraction_left_runs_from_one_to_zero()
    {
        var c = new SkillCooldowns();
        c.Start("a", 100);
        Assert.Equal(1f, c.FractionLeft("a"));
        Advance(c, 25);
        Assert.Equal(0.75f, c.FractionLeft("a"));
        Advance(c, 75);
        Assert.Equal(0f, c.FractionLeft("a"));
        Advance(c, 10);
        Assert.Equal(0f, c.FractionLeft("a"));
    }

    [Fact]
    public void A_skill_never_started_is_ready()
    {
        var c = new SkillCooldowns();
        Assert.True(c.IsReady("never"));
        Assert.Equal(0, c.TicksLeft("never"));
        Assert.Equal(0f, c.FractionLeft("never"));
    }

    [Fact]
    public void Skills_count_on_their_own_and_a_restart_replaces_the_running_cooldown()
    {
        var c = new SkillCooldowns();
        c.Start("a", 100);
        Advance(c, 30);
        c.Start("b", 50);
        Assert.Equal(70, c.TicksLeft("a"));
        Assert.Equal(50, c.TicksLeft("b"));
        c.Start("a", 40);
        Assert.Equal(40, c.TicksLeft("a"));
        Assert.Equal(1f, c.FractionLeft("a"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_cooldown_of_zero_or_less_leaves_the_skill_ready(int ticks)
    {
        var c = new SkillCooldowns();
        c.Start("a", 100);
        c.Start("a", ticks);
        Assert.True(c.IsReady("a"));
        Assert.Equal(0f, c.FractionLeft("a"));
    }
}
