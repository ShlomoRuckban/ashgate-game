using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Timing;

namespace Ashgate.Combat.Tests.Timing;

public class GameplayClockTests
{
    private const int DodgeWindow = 9;

    private static void AdvanceBy(GameplayClock clock, int worldTicks)
    {
        for (var i = 0; i < worldTicks; i++) clock.Advance();
    }

    [Fact]
    public void Advances_one_tick_per_call_and_holds_while_paused()
    {
        var clock = new GameplayClock(start: 10);
        Assert.True(clock.Advance());
        Assert.Equal(11, clock.Tick);

        clock.Paused = true;
        Assert.False(clock.Advance());
        AdvanceBy(clock, 30);
        Assert.Equal(11, clock.Tick);

        clock.Paused = false;
        Assert.True(clock.Advance());
        Assert.Equal(12, clock.Tick);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(4, 25)]
    [InlineData(9, 60)]
    public void A_press_buffered_before_a_pause_stays_live_for_the_same_gameplay_ticks(int ticksBeforePause, int pauseWorldTicks)
    {
        var clock = new GameplayClock();
        var buffer = new InputBuffer(18);
        var actions = new BufferedMotorActions(buffer, jumpBufferTicks: 6, dodgeBufferTicks: DodgeWindow);
        buffer.Add(new InputCommand(clock.Tick, CommandKind.Dodge, Direction.None));
        var pressTick = clock.Tick;

        AdvanceBy(clock, ticksBeforePause);
        clock.Paused = true;
        AdvanceBy(clock, pauseWorldTicks);
        clock.Paused = false;

        // The pause didn't age it: live up to DodgeWindow gameplay ticks after the press, not one more.
        AdvanceBy(clock, DodgeWindow - ticksBeforePause + 1);
        actions.Now = clock.Tick;
        Assert.Equal(pressTick + DodgeWindow + 1, clock.Tick);
        Assert.False(actions.TryTakeDodge(out _));
        actions.Now = clock.Tick - 1;
        Assert.True(actions.TryTakeDodge(out var press));
        Assert.Equal(pressTick, press.Tick);
    }

    [Fact]
    public void A_press_made_during_a_pause_ages_from_the_resume()
    {
        var clock = new GameplayClock(start: 100);
        var buffer = new InputBuffer(18);
        var actions = new BufferedMotorActions(buffer, jumpBufferTicks: 6, dodgeBufferTicks: DodgeWindow);
        clock.Paused = true;
        AdvanceBy(clock, 5);
        buffer.Add(new InputCommand(clock.Tick, CommandKind.Jump, Direction.None));
        AdvanceBy(clock, 20);
        clock.Paused = false;

        // Live for exactly the 6-tick jump window counted from the resume, not one tick more.
        AdvanceBy(clock, 7);
        actions.Now = clock.Tick;
        Assert.Equal(107, clock.Tick);
        Assert.False(actions.TryTakeJump());
        actions.Now = clock.Tick - 1;
        Assert.True(actions.TryTakeJump());
    }
}
