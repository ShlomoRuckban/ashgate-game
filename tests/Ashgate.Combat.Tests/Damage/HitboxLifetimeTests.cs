using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Tests.Damage;

public class HitboxLifetimeTests
{
    [Fact]
    public void Live_for_exactly_the_activated_number_of_steps()
    {
        var l = new HitboxLifetime();
        Assert.False(l.IsActive);
        Assert.False(l.Step());
        l.Activate(3, 7);
        Assert.Equal(7, l.ActivationId);
        Assert.True(l.Step());
        Assert.True(l.Step());
        Assert.True(l.Step());
        Assert.False(l.IsActive);
        Assert.False(l.Step());
    }

    [Fact]
    public void An_owner_that_stops_stepping_keeps_the_hitbox_active_for_the_remaining_ticks_once_it_resumes()
    {
        var l = new HitboxLifetime();
        l.Activate(5, 1);
        l.Step();
        l.Step();
        // The owner is frozen for a while: nobody steps. Nothing about the lifetime changes.
        Assert.True(l.IsActive);
        Assert.Equal(3, l.TicksLeft);
        var live = 0;
        while (l.Step()) live++;
        Assert.Equal(3, live);
    }

    [Fact]
    public void Activating_again_restarts_with_the_new_id()
    {
        var l = new HitboxLifetime();
        l.Activate(2, 1);
        l.Step();
        l.Activate(4, 2);
        Assert.Equal((4, 2L), (l.TicksLeft, l.ActivationId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void At_least_one_tick(int ticks)
    {
        var l = new HitboxLifetime();
        l.Activate(ticks, 1);
        Assert.True(l.Step());
        Assert.False(l.Step());
    }

    [Fact]
    public void Cancel_switches_it_off()
    {
        var l = new HitboxLifetime();
        l.Activate(5, 1);
        l.Cancel();
        Assert.False(l.Step());
    }
}
