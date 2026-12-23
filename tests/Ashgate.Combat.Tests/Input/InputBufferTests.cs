using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Input;

public class InputBufferTests
{
    private const int Window = 18; // 0.3 s at 60 ticks per second

    private static InputCommand Cmd(long tick, CommandKind kind = CommandKind.AttackLeft, Direction dir = Direction.None) =>
        new(tick, kind, dir);

    [Theory]
    [InlineData(0.3, 60, 18)]
    [InlineData(0.3, 30, 9)]
    [InlineData(0.25, 60, 15)]
    [InlineData(0.0, 60, 0)]
    public void TicksFor_converts_seconds_to_ticks(double seconds, int tps, int expected)
    {
        Assert.Equal(expected, InputBuffer.TicksFor(seconds, tps));
    }

    [Fact]
    public void Press_is_consumable_at_the_last_tick_of_the_window()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));

        Assert.True(buffer.TryConsume(100 + Window, CommandKind.AttackLeft, out var got));
        Assert.Equal(100, got.Tick);
    }

    [Fact]
    public void Press_expires_one_tick_after_the_window()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));

        Assert.False(buffer.TryConsume(100 + Window + 1, CommandKind.AttackLeft, out _));
    }

    [Fact]
    public void Press_is_consumable_on_its_own_tick()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));

        Assert.True(buffer.TryConsume(100, CommandKind.AttackLeft, out _));
    }

    [Fact]
    public void A_press_is_consumed_only_once()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));

        Assert.True(buffer.TryConsume(105, CommandKind.AttackLeft, out _));
        Assert.False(buffer.TryConsume(106, CommandKind.AttackLeft, out _));
    }

    [Fact]
    public void Consume_takes_the_oldest_live_press_first()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));
        buffer.Add(Cmd(104));

        Assert.True(buffer.TryConsume(110, CommandKind.AttackLeft, out var first));
        Assert.True(buffer.TryConsume(110, CommandKind.AttackLeft, out var second));
        Assert.Equal(100, first.Tick);
        Assert.Equal(104, second.Tick);
    }

    [Fact]
    public void Consume_skips_expired_presses_and_takes_a_live_one()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));
        buffer.Add(Cmd(130));

        Assert.True(buffer.TryConsume(135, CommandKind.AttackLeft, out var got));
        Assert.Equal(130, got.Tick);
    }

    [Fact]
    public void Consume_only_takes_the_asked_kind()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100, CommandKind.Jump));

        Assert.False(buffer.TryConsume(101, CommandKind.Dodge, out _));
        Assert.True(buffer.TryConsume(101, CommandKind.Jump, out _));
    }

    [Fact]
    public void Consume_with_a_predicate_sees_direction_and_slot()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(new InputCommand(100, CommandKind.Skill, Direction.None, 3));
        buffer.Add(new InputCommand(101, CommandKind.Skill, Direction.None, 7));

        Assert.True(buffer.TryConsume(102, c => c.Kind == CommandKind.Skill && c.Slot == 7, out var got));
        Assert.Equal(101, got.Tick);
    }

    [Fact]
    public void Press_from_the_future_is_not_live()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));

        Assert.False(buffer.TryConsume(99, CommandKind.AttackLeft, out _));
        Assert.Empty(buffer.Chain(99));
    }

    [Fact]
    public void Ticks_cannot_go_backwards()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));

        Assert.Throws<ArgumentException>(() => buffer.Add(Cmd(99)));
    }

    [Fact]
    public void Several_presses_on_one_tick_are_allowed()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100, CommandKind.Jump));
        buffer.Add(Cmd(100, CommandKind.AttackLeft));

        Assert.Equal([CommandKind.Jump, CommandKind.AttackLeft], buffer.Chain(100).Select(c => c.Kind));
    }

    [Fact]
    public void Chain_links_presses_within_the_window_of_each_other()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));
        buffer.Add(Cmd(100 + Window));
        buffer.Add(Cmd(100 + 2 * Window));

        // Spans more than one window in total, but every gap is within it.
        Assert.Equal(3, buffer.Chain(100 + 2 * Window).Count);
    }

    [Fact]
    public void Chain_breaks_at_a_gap_longer_than_the_window()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100, CommandKind.AttackRight));
        buffer.Add(Cmd(100 + Window + 1));
        buffer.Add(Cmd(100 + Window + 5));

        var chain = buffer.Chain(100 + Window + 5);
        Assert.Equal([100 + Window + 1, 100 + Window + 5], chain.Select(c => c.Tick));
    }

    [Fact]
    public void Chain_is_empty_once_the_newest_press_expires()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));

        Assert.Single(buffer.Chain(100 + Window));
        Assert.Empty(buffer.Chain(100 + Window + 1));
    }

    [Fact]
    public void Consumed_presses_stay_in_the_chain()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));
        buffer.TryConsume(100, CommandKind.AttackLeft, out _);

        Assert.Single(buffer.Chain(101));
    }

    [Fact]
    public void Capacity_drops_the_oldest_press()
    {
        var buffer = new InputBuffer(Window, capacity: 3);
        for (var t = 100; t < 104; t++) buffer.Add(Cmd(t));

        Assert.Equal(3, buffer.Count);
        Assert.Equal([101L, 102L, 103L], buffer.Chain(103).Select(c => c.Tick));
    }

    [Fact]
    public void Clear_forgets_everything()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100));
        buffer.Clear();

        Assert.Equal(0, buffer.Count);
        Assert.False(buffer.TryConsume(100, CommandKind.AttackLeft, out _));
    }

    [Fact]
    public void Zero_window_only_accepts_the_same_tick()
    {
        var buffer = new InputBuffer(0);
        buffer.Add(Cmd(100));

        Assert.False(buffer.TryConsume(101, CommandKind.AttackLeft, out _));
        Assert.True(buffer.TryConsume(100, CommandKind.AttackLeft, out _));
    }

    [Fact]
    public void Bad_arguments_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InputBuffer(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InputBuffer(Window, capacity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InputBuffer(Window, sequenceGapTicks: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InputBuffer.TicksFor(-0.1, 60));
        Assert.Throws<ArgumentOutOfRangeException>(() => InputBuffer.TicksFor(0.3, 0));
    }
    [Fact]
    public void Sequence_gap_is_independent_of_the_press_window()
    {
        var buffer = new InputBuffer(Window, sequenceGapTicks: 5);
        buffer.Add(Cmd(100));
        buffer.Add(Cmd(110));

        Assert.Equal(5, buffer.SequenceGapTicks);
        Assert.Equal([110L], buffer.Chain(110).Select(c => c.Tick));
        Assert.True(buffer.TryConsume(116, c => c.Tick == 100, out _));
    }

    [Fact]
    public void Sequence_gap_can_be_longer_than_the_press_window()
    {
        var buffer = new InputBuffer(5, sequenceGapTicks: 30);
        buffer.Add(Cmd(100));
        buffer.Add(Cmd(125));

        Assert.Equal(2, buffer.Chain(125).Count);
        Assert.False(buffer.TryConsume(125, c => c.Tick == 100, out _));
    }

    [Fact]
    public void Sequence_gap_defaults_to_the_press_window()
    {
        Assert.Equal(Window, new InputBuffer(Window).SequenceGapTicks);
    }

    [Fact]
    public void EndChain_consumes_only_the_matched_presses_and_starts_a_new_chain()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(99, CommandKind.Dodge));
        buffer.Add(Cmd(100));
        buffer.Add(Cmd(104, CommandKind.Jump));
        buffer.EndChain(2);
        buffer.Add(Cmd(104, CommandKind.AttackRight));

        Assert.False(buffer.TryConsume(105, CommandKind.AttackLeft, out _));
        Assert.False(buffer.TryConsume(105, CommandKind.Jump, out _));
        Assert.Equal([CommandKind.AttackRight], buffer.Chain(105).Select(c => c.Kind));
        Assert.True(buffer.TryConsume(105, CommandKind.AttackRight, out _));
        Assert.True(buffer.TryConsume(105, CommandKind.Dodge, out _));
    }

    [Fact]
    public void NewestIsConsumed_follows_the_newest_press()
    {
        var buffer = new InputBuffer(Window);
        Assert.False(buffer.NewestIsConsumed);
        buffer.Add(Cmd(100));
        Assert.False(buffer.NewestIsConsumed);
        Assert.True(buffer.TryConsume(100, CommandKind.AttackLeft, out _));
        Assert.True(buffer.NewestIsConsumed);
        buffer.Add(Cmd(101, CommandKind.AttackRight));
        Assert.False(buffer.NewestIsConsumed);
    }
    [Fact]
    public void Last_step_age_uses_the_press_window_not_the_gap()
    {
        var buffer = new InputBuffer(18, sequenceGapTicks: 6);
        buffer.Add(Cmd(0));
        buffer.Add(Cmd(4, CommandKind.AttackRight));

        Assert.True(InputSequence.Parse("L R").MatchesEndOf(buffer.Chain(20)));
        Assert.True(InputSequence.Parse("L R").MatchesEndOf(buffer.Chain(22)));
        Assert.Empty(buffer.Chain(23));
    }

    [Fact]
    public void EndChain_holds_when_a_full_buffer_drops_its_oldest_press()
    {
        var buffer = new InputBuffer(Window, capacity: 2);
        buffer.Add(Cmd(100));
        buffer.Add(Cmd(101));
        buffer.EndChain(2);
        buffer.Add(Cmd(102, CommandKind.AttackRight));

        Assert.Equal(2, buffer.Count);
        Assert.Equal([102L], buffer.Chain(102).Select(c => c.Tick));
        buffer.Add(Cmd(103));
        Assert.Equal([102L, 103L], buffer.Chain(103).Select(c => c.Tick));
    }

    [Fact]
    public void Skill_keys_take_no_part_in_a_chain()
    {
        var buffer = new InputBuffer(Window);
        buffer.Add(new InputCommand(10, CommandKind.AttackLeft, Direction.Back));
        buffer.Add(new InputCommand(10, CommandKind.Skill, Direction.Back, 2));
        buffer.Add(new InputCommand(12, CommandKind.Skill, Direction.None, 5));

        Assert.Equal([CommandKind.AttackLeft], buffer.Chain(12).Select(c => c.Kind));
        Assert.False(buffer.NewestIsConsumed);
        buffer.EndChain(1);
        Assert.True(buffer.NewestIsConsumed);
        Assert.False(buffer.TryConsume(12, CommandKind.AttackLeft, out _));
        Assert.True(buffer.TryConsume(12, c => c.Kind == CommandKind.Skill && c.Slot == 2, out _));
        Assert.True(buffer.TryConsume(12, c => c.Kind == CommandKind.Skill && c.Slot == 5, out _));
    }

    [Fact]
    public void Asking_for_the_chain_with_no_live_press_allocates_nothing()
    {
        // The motor asks every tick; a full buffer whose newest press has aged out is the usual case.
        var buffer = new InputBuffer(Window);
        for (var t = 0; t < InputBuffer.DefaultCapacity; t++)
            buffer.Add(new InputCommand(t, t % 3 == 0 ? CommandKind.Skill : CommandKind.AttackLeft, Direction.Back, t % 3 == 0 ? 1 : 0));
        Assert.Empty(buffer.Chain(200));

        Assert.Equal(0, Allocations.PerRun(() => buffer.Chain(200)));
    }

    [Fact]
    public void Asking_again_for_a_live_chain_with_nothing_new_allocates_nothing_and_a_new_press_or_end_shows_at_once()
    {
        // Several motor paths ask for the chain every tick while a press is live; only a change makes a new one.
        var buffer = new InputBuffer(Window);
        buffer.Add(Cmd(100, CommandKind.Jump));
        buffer.Add(Cmd(101));
        Assert.Equal([CommandKind.Jump, CommandKind.AttackLeft], buffer.Chain(102).Select(c => c.Kind));
        Assert.Equal(0, Allocations.PerRun(() => buffer.Chain(102)));

        buffer.Add(Cmd(103, CommandKind.AttackRight));
        Assert.Equal([CommandKind.Jump, CommandKind.AttackLeft, CommandKind.AttackRight], buffer.Chain(103).Select(c => c.Kind));
        buffer.EndChain(1);
        Assert.Empty(buffer.Chain(103));
        buffer.Add(Cmd(104, CommandKind.Dodge));
        Assert.Equal([CommandKind.Dodge], buffer.Chain(104).Select(c => c.Kind));
        buffer.Clear();
        buffer.Add(Cmd(105, CommandKind.Dodge));
        Assert.Equal([105L], buffer.Chain(105).Select(c => c.Tick));
    }

    [Fact]
    public void The_motor_presses_and_clicks_read_every_tick_allocate_nothing()
    {
        var buffer = new InputBuffer(60);
        for (var t = 0; t < InputBuffer.DefaultCapacity; t++) buffer.Add(Cmd(100 + t, t % 2 == 0 ? CommandKind.AttackLeft : CommandKind.Jump));
        var motor = new BufferedMotorActions(buffer, 6, 9) { Now = 200 };
        var attacks = new BufferedAttackActions(buffer, 9, 18) { Now = 200 };
        var down = new BufferedDownAttackActions(buffer, 9) { Now = 200 };

        Assert.Equal(0, Allocations.PerRun(() => motor.TryTakeDodge(out _)));
        Assert.Equal(0, Allocations.PerRun(() => motor.TryTakeJump()));
        Assert.Equal(0, Allocations.PerRun(() => motor.TryTakeHolster()));
        Assert.Equal(0, Allocations.PerRun(() => attacks.TryPeekAttack(out _)));
        Assert.Equal(0, Allocations.PerRun(attacks.ExpireAttacks));
        Assert.Equal(0, Allocations.PerRun(() => down.TryTakeDownAttack(out _)));
    }

    [Fact]
    public void A_chain_skips_skill_keys_between_its_presses_and_stops_at_a_gap()
    {
        var buffer = new InputBuffer(Window, sequenceGapTicks: 5);
        buffer.Add(Cmd(1));
        buffer.Add(Cmd(10, CommandKind.Dodge));
        buffer.Add(new InputCommand(12, CommandKind.Skill, Direction.None, 3));
        buffer.Add(Cmd(14, CommandKind.AttackRight));
        buffer.Add(new InputCommand(15, CommandKind.Skill, Direction.None, 4));

        Assert.Equal([10L, 14L], buffer.Chain(16).Select(c => c.Tick));
    }
}
