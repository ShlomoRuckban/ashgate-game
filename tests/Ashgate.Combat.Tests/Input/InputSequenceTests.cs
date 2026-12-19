using Ashgate.Combat.Input;

namespace Ashgate.Combat.Tests.Input;

public class InputSequenceTests
{
    private static InputCommand L(Direction d = Direction.None, long tick = 0) => new(tick, CommandKind.AttackLeft, d);
    private static InputCommand R(Direction d = Direction.None, long tick = 0) => new(tick, CommandKind.AttackRight, d);
    private static InputCommand Jump(long tick = 0) => new(tick, CommandKind.Jump, Direction.None);

    [Theory]
    [InlineData("S+LMB", "S+L")]
    [InlineData("L L R", "L L R")]
    [InlineData("Jump → L → L → S+R", "Jump L L S+R")]
    [InlineData("jump -> l, w+rmb", "Jump L W+R")]
    [InlineData("N+L", "N+L")]
    public void Parse_reads_the_design_notation(string text, string expected)
    {
        Assert.Equal(expected, InputSequence.Parse(text).ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("X")]
    [InlineData("Q+L")]
    [InlineData("S+")]
    public void Parse_rejects_bad_text(string text)
    {
        Assert.Throws<FormatException>(() => InputSequence.Parse(text));
    }

    [Fact]
    public void Undirected_step_accepts_any_direction()
    {
        var seq = InputSequence.Parse("L");

        Assert.True(seq.MatchesEndOf([L(Direction.Forward)]));
        Assert.True(seq.MatchesEndOf([L()]));
    }

    [Fact]
    public void Directed_step_needs_that_direction()
    {
        var seq = InputSequence.Parse("S+L");

        Assert.True(seq.MatchesEndOf([L(Direction.Back)]));
        Assert.False(seq.MatchesEndOf([L(Direction.Forward)]));
        Assert.False(seq.MatchesEndOf([L()]));
    }

    [Fact]
    public void Neutral_step_needs_no_direction_held()
    {
        var seq = InputSequence.Parse("N+L");

        Assert.True(seq.MatchesEndOf([L()]));
        Assert.False(seq.MatchesEndOf([L(Direction.Back)]));
    }

    [Fact]
    public void Sequence_must_end_on_the_newest_press()
    {
        var seq = InputSequence.Parse("L L R");

        Assert.True(seq.MatchesEndOf([R(), L(), L(), R()]));
        Assert.False(seq.MatchesEndOf([L(), L(), R(), L()]));
        Assert.False(seq.MatchesEndOf([L(), R()]));
    }

    [Fact]
    public void Another_press_in_between_breaks_the_sequence()
    {
        var seq = InputSequence.Parse("L R");
        var dodge = new InputCommand(0, CommandKind.Dodge, Direction.None);

        Assert.False(seq.MatchesEndOf([L(), dodge, R()]));
    }

    [Fact]
    public void Jump_is_a_step()
    {
        var seq = InputSequence.Parse("Jump L L S+R");

        Assert.True(seq.MatchesEndOf([Jump(), L(), L(), R(Direction.Back)]));
        Assert.False(seq.MatchesEndOf([L(), L(), L(), R(Direction.Back)]));
    }

    [Fact]
    public void Sequences_with_the_same_steps_are_equal()
    {
        Assert.Equal(InputSequence.Parse("S+LMB L"), InputSequence.Parse("s+l, l"));
        Assert.NotEqual(InputSequence.Parse("S+L"), InputSequence.Parse("L"));
    }

    private static bool Any(string id) => true;

    private static SequenceMatcher<string> Matcher(params (string Id, string Seq)[] entries) =>
        new(entries.Select(e => KeyValuePair.Create(e.Id, InputSequence.Parse(e.Seq))));

    [Fact]
    public void Matcher_finds_the_completed_sequence()
    {
        var m = Matcher(("rising", "S+L"), ("triple", "L L R"));

        Assert.True(m.TryMatch([L(), L(), R()], out var id));
        Assert.Equal("triple", id);
    }

    [Fact]
    public void Matcher_reports_no_match()
    {
        var m = Matcher(("triple", "L L R"));

        Assert.False(m.TryMatch([L(), R()], out _));
        Assert.False(m.TryMatch([], out _));
    }

    [Fact]
    public void Longest_sequence_wins()
    {
        var m = Matcher(("short", "L R"), ("long", "L L R"));

        Assert.True(m.TryMatch([L(), L(), R()], out var id));
        Assert.Equal("long", id);
        Assert.True(m.TryMatch([R(), L(), R()], out id));
        Assert.Equal("short", id);
    }

    [Fact]
    public void On_equal_length_the_more_directed_sequence_wins()
    {
        var m = Matcher(("plain", "L R"), ("directed", "L S+R"));

        Assert.True(m.TryMatch([L(), R(Direction.Back)], out var id));
        Assert.Equal("directed", id);
        Assert.True(m.TryMatch([L(), R(Direction.Forward)], out id));
        Assert.Equal("plain", id);
    }

    [Fact]
    public void On_a_full_tie_the_first_registered_wins()
    {
        var m = Matcher(("first", "S+L L"), ("second", "L S+L"));

        Assert.True(m.TryMatch([L(Direction.Back), L(Direction.Back)], out var id));
        Assert.Equal("first", id);
    }

    [Fact]
    public void Two_entries_cannot_share_a_sequence()
    {
        Assert.Throws<ArgumentException>(() => Matcher(("a", "S+L"), ("b", "s+lmb")));
    }

    [Fact]
    public void An_id_cannot_be_listed_twice()
    {
        Assert.Throws<ArgumentException>(() => Matcher(("a", "S+L"), ("a", "L R")));
    }

    [Fact]
    public void Matcher_works_on_a_buffer_chain()
    {
        var buffer = new InputBuffer(18);
        buffer.Add(L(Direction.Back, 100));
        buffer.Add(L(tick: 110));
        buffer.Add(R(tick: 125));
        var m = Matcher(("triple", "S+L L R"), ("pair", "L R"));

        Assert.True(m.TryMatch(buffer.Chain(125), out var id));
        Assert.Equal("triple", id);
    }

    [Fact]
    public void A_gap_longer_than_the_buffer_window_breaks_a_sequence()
    {
        var buffer = new InputBuffer(18);
        buffer.Add(L(tick: 100));
        buffer.Add(L(tick: 119)); // 19 ticks: one past the window
        buffer.Add(R(tick: 125));
        var m = Matcher(("triple", "L L R"), ("pair", "L R"));

        Assert.True(m.TryMatch(buffer.Chain(125), out var id));
        Assert.Equal("pair", id);
    }
    [Fact]
    public void A_fired_sequence_is_used_up()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("double", "L L"));
        buffer.Add(L(tick: 0));
        buffer.Add(L(tick: 5));

        Assert.True(m.TryFire(buffer, 5, Any, out var id));
        Assert.Equal("double", id);

        buffer.Add(L(tick: 10));
        Assert.False(m.TryFire(buffer, 10, Any, out _));
        Assert.Equal([10L], buffer.Chain(10).Select(c => c.Tick));
    }

    [Fact]
    public void The_press_that_fires_a_sequence_is_not_also_a_buffered_attack()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("double", "L L"));
        buffer.Add(L(tick: 0));
        buffer.Add(L(tick: 5));

        Assert.True(m.TryFire(buffer, 5, Any, out var id));
        Assert.Equal("double", id);
        Assert.False(buffer.TryConsume(6, CommandKind.AttackLeft, out _));
    }

    [Fact]
    public void A_match_that_cannot_fire_gives_way_to_the_next_best()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("pair", "L R"), ("triple", "L L R"));
        buffer.Add(L(tick: 0));
        buffer.Add(L(tick: 5));
        buffer.Add(R(tick: 10));

        Assert.True(m.TryFire(buffer, 10, id => id != "triple", out var fired));
        Assert.Equal("pair", fired);
        Assert.Empty(buffer.Chain(10));
    }

    [Fact]
    public void When_nothing_can_fire_the_presses_stay_for_basic_attacks()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("pair", "L R"), ("triple", "L L R"));
        buffer.Add(L(tick: 0));
        buffer.Add(L(tick: 5));
        buffer.Add(R(tick: 10));

        Assert.False(m.TryFire(buffer, 10, _ => false, out _));
        Assert.Equal(3, buffer.Chain(10).Count);
        Assert.True(buffer.TryConsume(10, CommandKind.AttackRight, out var r));
        Assert.Equal(10, r.Tick);
    }

    [Fact]
    public void TryFire_without_a_match_leaves_the_buffer_alone()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("triple", "L L R"));
        buffer.Add(L(tick: 0));
        buffer.Add(L(tick: 5));

        Assert.False(m.TryFire(buffer, 5, Any, out _));
        Assert.Equal(2, buffer.Chain(5).Count);
        Assert.True(buffer.TryConsume(5, CommandKind.AttackLeft, out _));
    }

    private static InputCommand Dodge(long tick) => new(tick, CommandKind.Dodge, Direction.None);

    [Fact]
    public void Press_taken_as_basic_attack_not_reused()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("rising", "S+L"));
        buffer.Add(L(Direction.Back, tick: 0));

        // The launcher can't fire, and the press is already taken as a basic attack.
        Assert.False(m.TryFire(buffer, 0, _ => false, out _));
        Assert.True(buffer.TryConsume(0, CommandKind.AttackLeft, out _));

        // Off cooldown a few ticks later, the same press must not fire the launcher.
        Assert.False(m.TryFire(buffer, 3, Any, out _));
        buffer.Add(L(Direction.Back, tick: 5));
        Assert.True(m.TryFire(buffer, 5, Any, out var id));
        Assert.Equal("rising", id);
    }

    [Fact]
    public void Earlier_steps_may_be_consumed_presses()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("pair", "L R"));
        buffer.Add(L(tick: 0));
        Assert.True(buffer.TryConsume(0, CommandKind.AttackLeft, out _));
        buffer.Add(R(tick: 5));

        Assert.True(m.TryFire(buffer, 5, Any, out var id));
        Assert.Equal("pair", id);
    }

    [Fact]
    public void sequence_keeps_buffered_dodge()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("rising", "S+L"));
        buffer.Add(Dodge(tick: 0));
        buffer.Add(L(Direction.Back, tick: 2));

        Assert.True(m.TryFire(buffer, 2, Any, out var id));
        Assert.Equal("rising", id);
        Assert.False(buffer.TryConsume(3, CommandKind.AttackLeft, out _));
        Assert.True(buffer.TryConsume(3, CommandKind.Dodge, out var dodge));
        Assert.Equal(0, dodge.Tick);
    }

    [Fact]
    public void A_fired_sequence_keeps_a_buffered_jump_but_uses_up_a_jump_step()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("air", "Jump L"));
        buffer.Add(Jump(tick: 0));
        buffer.Add(Dodge(tick: 1));
        buffer.Add(Jump(tick: 2));
        buffer.Add(L(tick: 4));

        Assert.True(m.TryFire(buffer, 4, Any, out _));
        Assert.True(buffer.TryConsume(5, CommandKind.Jump, out var jump));
        Assert.Equal(0, jump.Tick);
        Assert.False(buffer.TryConsume(5, CommandKind.Jump, out _));
        Assert.True(buffer.TryConsume(5, CommandKind.Dodge, out _));
    }

    [Fact]
    public void sequence_drops_older_clicks()
    {
        var buffer = new InputBuffer(18);
        var m = Matcher(("rising", "S+L"));
        buffer.Add(R(tick: 0));
        buffer.Add(new InputCommand(0, CommandKind.Guard, Direction.None));
        buffer.Add(L(tick: 1));
        buffer.Add(Dodge(tick: 1));
        buffer.Add(L(Direction.Back, tick: 2));

        Assert.True(m.TryFire(buffer, 2, Any, out _));
        Assert.False(buffer.TryConsume(3, CommandKind.AttackLeft, out _));
        Assert.False(buffer.TryConsume(3, CommandKind.AttackRight, out _));
        Assert.True(buffer.TryConsume(3, CommandKind.Dodge, out _));
        Assert.True(buffer.TryConsume(3, CommandKind.Guard, out _));
    }
}
