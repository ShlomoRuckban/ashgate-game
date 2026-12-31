using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Guards;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Guards;

public class FreshPressBudgetTests
{
    private const int Fresh = 20;

    private static FreshPressBudget Budget(int freshTicks = Fresh) => new(new GuardTuning { FreshPressTicks = freshTicks });

    /// <summary>Solo's count, as <c>CharacterMotor.TrackGuardInput</c> and a perfect-guard skill's start in <c>TryStartSkill</c> keep it.</summary>
    private sealed class SoloCounter(int freshTicks)
    {
        private int _released = int.MaxValue / 2;

        public bool Input(bool held, bool pressed)
        {
            var fresh = pressed && _released >= freshTicks;
            _released = held || pressed ? 0 : Math.Min(_released + 1, int.MaxValue / 2);
            return fresh;
        }

        public bool SkillStart()
        {
            var fresh = _released >= freshTicks;
            _released = 0;
            return fresh;
        }
    }

    [Fact]
    public void A_press_after_the_fresh_ticks_released_is_fresh_and_one_sooner_is_not()
    {
        var budget = Budget();
        Assert.True(budget.Frame(100, guardHeld: true, guardPressed: true));
        for (var t = 101; t <= 120; t++) Assert.False(budget.Frame(t, false, false));
        Assert.True(budget.Frame(121, true, true));
        Assert.Equal(121, budget.LastFreshPressTick);
        budget.Frame(122, false, false);
        for (var t = 123; t <= 140; t++) budget.Frame(t, false, false);
        // Released 122 to 140 is 19 ticks: one short.
        Assert.False(budget.Frame(141, true, true));
        Assert.Equal(121, budget.LastFreshPressTick);
    }

    [Fact]
    public void Ticks_missing_after_a_held_frame_count_as_held()
    {
        var budget = Budget();
        budget.Frame(100, true, false);
        // Frames 101 to 129 never arrived: Q stays held through them, so 130 is released for 1 tick only.
        Assert.False(budget.Frame(130, true, true));
        var other = Budget();
        other.Frame(100, false, false);
        Assert.True(other.Frame(130, true, true));
    }

    [Fact]
    public void A_skill_start_is_fresh_after_the_ticks_released_through_its_own_tick_and_counts_as_a_press()
    {
        var budget = Budget();
        budget.Frame(100, true, true);
        for (var t = 101; t <= 120; t++) budget.Frame(t, false, false);
        Assert.True(budget.SkillStart(120));
        // The start held the budget: a Q press soon after is not fresh, nor a second start.
        for (var t = 121; t <= 130; t++) budget.Frame(t, false, false);
        Assert.False(budget.Frame(131, true, true));
        Assert.False(budget.SkillStart(135));
    }

    [Fact]
    public void A_skill_start_on_a_tick_with_q_held_is_not_fresh()
    {
        var budget = Budget();
        for (var t = 100; t <= 140; t++) budget.Frame(t, false, false);
        budget.Frame(141, true, false);
        Assert.False(budget.SkillStart(141));
    }

    [Fact]
    public void Questions_may_ask_about_a_tick_before_frames_already_taken()
    {
        var budget = Budget();
        for (var t = 100; t <= 130; t++) budget.Frame(t, false, false);
        budget.Frame(131, true, true);
        budget.Frame(132, false, false);
        // A start stamped on 125 (its report carried later frames too) is judged on the ticks up to 125.
        Assert.True(budget.SkillStart(125));
    }

    [Fact]
    public void With_no_fresh_ticks_every_press_and_start_is_fresh()
    {
        var budget = Budget(0);
        Assert.True(budget.Frame(1, true, true));
        Assert.True(budget.Frame(2, true, true));
        Assert.True(budget.SkillStart(2));
    }

    [Fact]
    public void A_frame_older_than_the_newest_is_ignored_and_reset_forgets_everything()
    {
        var budget = Budget();
        budget.Frame(100, false, false);
        Assert.False(budget.Frame(90, true, true));
        budget.Frame(101, true, false);
        budget.Reset();
        Assert.Null(budget.LastFreshPressTick);
        Assert.True(budget.Frame(102, true, true));
    }

    [Fact]
    public void Frames_from_a_report_read_the_guard_bit_and_the_guard_press()
    {
        var budget = Budget();
        var press = new ValueList<ReportedPress>([new ReportedPress(CommandKind.Guard, Direction.None, 0)]);
        var none = ValueList<ReportedPress>.Empty;
        var frames = new List<ReportedInput> { new(100, 0, 0, 0, HeldButtons.Guard, 0, press) };
        for (var t = 101; t <= 121; t++) frames.Add(new ReportedInput(t, 0, 0, 0, HeldButtons.None, 0, none));
        frames.Add(new ReportedInput(122, 0, 0, 0, HeldButtons.Guard, 0, press));
        Assert.Equal([100L, 122L], budget.Frames(frames));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Random_input_with_skill_starts_matches_the_solo_count(int seed)
    {
        var rng = new Random(seed);
        var budget = Budget();
        var solo = new SoloCounter(Fresh);
        var held = false;
        for (var t = 1; t <= 5000; t++)
        {
            if (rng.Next(12) == 0) held = !held;
            var pressed = !held && rng.Next(40) == 0;
            Assert.Equal(solo.Input(held, pressed), budget.Frame(t, held, pressed));
            if (rng.Next(30) == 0) Assert.Equal(solo.SkillStart(), budget.SkillStart(t));
        }
    }

    [Fact]
    public void The_fresh_press_at_or_before_a_tick_is_the_one_the_player_had_made_by_then()
    {
        var budget = new FreshPressBudget(new GuardTuning());
        Assert.True(budget.Frame(100, true, true));
        for (var t = 101; t <= 105; t++) budget.Frame(t, true, false);
        for (var t = 106; t <= 130; t++) budget.Frame(t, false, false);
        Assert.True(budget.Frame(131, true, true));
        Assert.Null(budget.FreshPressAtOrBefore(99));
        Assert.Equal(100, budget.FreshPressAtOrBefore(130));
        Assert.Equal(131, budget.FreshPressAtOrBefore(131));
        budget.Reset();
        Assert.Null(budget.FreshPressAtOrBefore(200));
    }
}
