using Ashgate.Combat.Damage;
using Ashgate.Combat.Feedback;

namespace Ashgate.Combat.Tests.Feedback;

public class ScreenShakeTests
{
    private static float Length((float X, float Y) o) => MathF.Sqrt(o.X * o.X + o.Y * o.Y);

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(20)]
    public void Offset_is_non_zero_for_exactly_the_duration_then_zero(int duration)
    {
        var shake = new ScreenShake(new ShakeTuning { DurationTicks = duration });
        shake.Step();
        Assert.Equal(0f, Length(shake.Offset));
        shake.Trigger(0.1f);
        for (var i = 0; i < duration; i++)
        {
            shake.Step();
            Assert.True(Length(shake.Offset) > 0f, $"step {i + 1} of {duration} should shake");
        }
        shake.Step();
        Assert.Equal(0f, Length(shake.Offset));
        Assert.False(shake.Active);
    }

    [Fact]
    public void First_step_uses_the_full_strength_and_the_offset_fades()
    {
        var shake = new ScreenShake(new ShakeTuning { DurationTicks = 4 });
        shake.Trigger(0.2f);
        var lengths = new List<float>();
        for (var i = 0; i < 4; i++)
        {
            shake.Step();
            lengths.Add(Length(shake.Offset));
        }
        Assert.Equal(0.2f, lengths[0], 5);
        for (var i = 1; i < lengths.Count; i++) Assert.True(lengths[i] < lengths[i - 1]);
    }

    [Fact]
    public void Overlapping_triggers_take_the_max_never_the_sum_and_restart_the_duration()
    {
        var shake = new ScreenShake(new ShakeTuning { DurationTicks = 4 });
        shake.Trigger(0.2f);
        shake.Step();
        shake.Trigger(0.1f);
        Assert.Equal(4, shake.TicksLeft);
        shake.Step();
        // The current amplitude (0.2 * 3/4) beats the weaker new trigger.
        Assert.Equal(0.15f, Length(shake.Offset), 5);

        shake.Trigger(0.3f);
        shake.Step();
        Assert.Equal(0.3f, Length(shake.Offset), 5);
    }

    [Fact]
    public void Same_tick_triggers_do_not_add_up()
    {
        var shake = new ScreenShake(new ShakeTuning { DurationTicks = 6 });
        shake.Trigger(0.1f);
        shake.Trigger(0.1f);
        shake.Trigger(0.1f);
        shake.Step();
        Assert.Equal(0.1f, Length(shake.Offset), 5);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    public void A_zero_or_bad_strength_does_nothing(float strength)
    {
        var shake = new ScreenShake(new ShakeTuning());
        shake.Trigger(strength);
        shake.Step();
        Assert.False(shake.Active);
        Assert.Equal(0f, Length(shake.Offset));
    }

    [Fact]
    public void Zero_duration_turns_shake_off()
    {
        var shake = new ScreenShake(new ShakeTuning { DurationTicks = 0 });
        shake.Trigger(0.1f);
        shake.Step();
        Assert.Equal(0f, Length(shake.Offset));
    }

    [Fact]
    public void Strength_is_capped()
    {
        var shake = new ScreenShake(new ShakeTuning());
        shake.Trigger(5f);
        shake.Step();
        Assert.Equal(ShakeTuning.MaxStrength, Length(shake.Offset), 5);
    }

    [Fact]
    public void Stop_zeroes_the_offset_at_once()
    {
        var shake = new ScreenShake(new ShakeTuning());
        shake.Trigger(0.1f);
        shake.Step();
        shake.Stop();
        Assert.Equal(0f, Length(shake.Offset));
        shake.Step();
        Assert.Equal(0f, Length(shake.Offset));
    }

    [Fact]
    public void Strength_comes_from_the_attack_entry_or_the_default()
    {
        var tuning = new ShakeTuning { DefaultStrength = 0.05f, PerAttack = new Dictionary<string, float> { ["heavy"] = 0.2f } };
        Assert.Equal(0.2f, tuning.StrengthFor("heavy"));
        Assert.Equal(0.05f, tuning.StrengthFor("scripted"));
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0.5f, 0.1f)]
    [InlineData(1f, 0.2f)]
    public void Scale_multiplies_every_strength(float scale, float expected)
    {
        var tuning = new ShakeTuning { Scale = scale, DefaultStrength = 0.2f, PerAttack = new Dictionary<string, float> { ["heavy"] = 0.2f } };
        Assert.Equal(expected, tuning.StrengthFor("heavy"), 5);
        Assert.Equal(expected, tuning.StrengthFor("scripted"), 5);
    }

    [Theory]
    [InlineData(-0.1f)]
    [InlineData(1.5f)]
    [InlineData(float.NaN)]
    public void Sanitized_replaces_a_bad_scale(float scale)
    {
        var fixedTuning = new ShakeTuning { Scale = scale }.Sanitized(out var problems);
        Assert.Equal(1f, fixedTuning.Scale);
        Assert.Single(problems);
    }

    [Fact]
    public void Direction_turns_smoothly_between_ticks()
    {
        var shake = new ScreenShake(new ShakeTuning { DurationTicks = 60 });
        shake.Trigger(0.2f);
        shake.Step();
        var previous = MathF.Atan2(shake.Offset.Y, shake.Offset.X);
        for (var i = 1; i < 60; i++)
        {
            shake.Step();
            var angle = MathF.Atan2(shake.Offset.Y, shake.Offset.X);
            var turn = MathF.Abs(MathF.IEEERemainder(angle - previous, 2 * MathF.PI));
            Assert.InRange(turn, 0.5f, 1.05f);
            previous = angle;
        }
    }

    [Fact]
    public void Sanitized_replaces_bad_values()
    {
        var bad = new ShakeTuning
        {
            DefaultStrength = -1f,
            DurationTicks = -3,
            PerAttack = new Dictionary<string, float> { ["ok"] = 0.1f, ["nan"] = float.NaN, ["huge"] = 9f },
        };
        var fixedTuning = bad.Sanitized(out var problems);
        var defaults = new ShakeTuning();
        Assert.Equal(defaults.DefaultStrength, fixedTuning.DefaultStrength);
        Assert.Equal(defaults.DurationTicks, fixedTuning.DurationTicks);
        Assert.Equal(0.1f, fixedTuning.StrengthFor("ok"));
        Assert.Equal(defaults.DefaultStrength, fixedTuning.StrengthFor("nan"));
        Assert.Equal(defaults.DefaultStrength, fixedTuning.StrengthFor("huge"));
        Assert.Equal(4, problems.Count);
        Assert.Empty(defaults.Sanitized(out var none).PerAttack);
        Assert.Empty(none);
    }
}

public class HitFeedbackRulesTests
{
    private const ulong Player = 7;
    private const ulong Other = 9;
    private static readonly ShakeTuning Tuning = new() { DefaultStrength = 0.05f, PerAttack = new Dictionary<string, float> { ["heavy"] = 0.2f } };

    private static HitEvent Event(ulong attacker, HitOutcome outcome, string attack = "scripted", ulong target = 3) =>
        new(attacker, target, attack, outcome == HitOutcome.Hit ? 10 : 0, outcome, 100);

    [Fact]
    public void Landed_hits_show_impact_avoided_ones_do_not()
    {
        Assert.True(HitFeedbackRules.ShowsImpact(Event(Other, HitOutcome.Hit)));
        Assert.False(HitFeedbackRules.ShowsImpact(Event(Other, HitOutcome.Invulnerable)));
        Assert.False(HitFeedbackRules.ShowsImpact(Event(Other, HitOutcome.GodMode)));
    }

    [Fact]
    public void Guarded_hits_show_no_impact_or_number_and_a_guard_break_shows_both()
    {
        foreach (var guarded in new[] { HitOutcome.Blocked, HitOutcome.PerfectGuard })
        {
            Assert.False(HitFeedbackRules.ShowsImpact(Event(Other, guarded)));
            Assert.False(HitFeedbackRules.ShowsNumber(Event(Player, guarded), Player));
            Assert.Equal(0f, HitFeedbackRules.ShakeStrength(Event(Player, guarded), Player, Tuning));
        }
        var broken = Event(Player, HitOutcome.GuardBroken) with { Damage = 20 };
        Assert.True(HitFeedbackRules.ShowsImpact(broken));
        Assert.True(HitFeedbackRules.ShowsNumber(broken, null));
    }

    [Fact]
    public void Only_guarded_hits_flash_the_shield_and_a_perfect_guard_flashes_brighter()
    {
        Assert.Equal(GuardFlash.Block, HitFeedbackRules.GuardFlashFor(Event(Other, HitOutcome.Blocked)));
        Assert.Equal(GuardFlash.Perfect, HitFeedbackRules.GuardFlashFor(Event(Other, HitOutcome.PerfectGuard)));
        foreach (var other in new[] { HitOutcome.Hit, HitOutcome.GuardBroken, HitOutcome.Invulnerable, HitOutcome.GodMode })
            Assert.Equal(GuardFlash.None, HitFeedbackRules.GuardFlashFor(Event(Other, other)));
    }

    [Fact]
    public void Landed_hits_show_a_number_except_on_the_local_player()
    {
        Assert.True(HitFeedbackRules.ShowsNumber(Event(Player, HitOutcome.Hit), Player));
        Assert.True(HitFeedbackRules.ShowsNumber(Event(Other, HitOutcome.Hit), null));
        Assert.False(HitFeedbackRules.ShowsNumber(Event(Other, HitOutcome.Hit, target: Player), Player));
        Assert.False(HitFeedbackRules.ShowsNumber(Event(Player, HitOutcome.Invulnerable), Player));
        Assert.False(HitFeedbackRules.ShowsNumber(Event(Player, HitOutcome.GodMode), Player));
    }

    [Fact]
    public void A_landed_hit_on_a_target_with_no_hp_to_lose_shows_no_number_but_a_floor_held_zero_does()
    {
        var zero = Event(Player, HitOutcome.Hit) with { Damage = 0 };
        // The emptied dummy: no number, but its spark and shake stay.
        var empty = zero with { TargetHadNoHp = true };
        Assert.False(HitFeedbackRules.ShowsNumber(empty, Player));
        Assert.True(HitFeedbackRules.ShowsImpact(empty));
        Assert.Equal(0.05f, HitFeedbackRules.ShakeStrength(empty, Player, Tuning));
        // A boss held at a phase floor still has HP: its 0 shows, so the player knows to stop.
        Assert.True(HitFeedbackRules.ShowsNumber(zero, Player));
    }

    [Fact]
    public void Only_landed_hits_by_the_local_player_shake()
    {
        Assert.Equal(0.05f, HitFeedbackRules.ShakeStrength(Event(Player, HitOutcome.Hit), Player, Tuning));
        Assert.Equal(0.2f, HitFeedbackRules.ShakeStrength(Event(Player, HitOutcome.Hit, "heavy"), Player, Tuning));
        Assert.Equal(0f, HitFeedbackRules.ShakeStrength(Event(Other, HitOutcome.Hit), Player, Tuning));
        Assert.Equal(0f, HitFeedbackRules.ShakeStrength(Event(Player, HitOutcome.Invulnerable), Player, Tuning));
        Assert.Equal(0f, HitFeedbackRules.ShakeStrength(Event(Player, HitOutcome.GodMode), Player, Tuning));
        Assert.Equal(0f, HitFeedbackRules.ShakeStrength(Event(Player, HitOutcome.Hit), null, Tuning));
    }
}
