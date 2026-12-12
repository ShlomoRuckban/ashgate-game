using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;

namespace Ashgate.Combat.Tests.Attacks;

public class AttackDataTests
{
    [Fact]
    public void Phases_follow_startup_then_active_then_recovery()
    {
        var a = AttackSim.Attack("L1");
        Assert.Equal(19, a.TotalTicks);
        Assert.Equal(AttackPhase.None, a.PhaseAt(-1));
        for (var t = 0; t <= 3; t++) Assert.Equal(AttackPhase.Startup, a.PhaseAt(t));
        for (var t = 4; t <= 6; t++) Assert.Equal(AttackPhase.Active, a.PhaseAt(t));
        for (var t = 7; t <= 18; t++) Assert.Equal(AttackPhase.Recovery, a.PhaseAt(t));
        Assert.Equal(AttackPhase.None, a.PhaseAt(19));
    }

    [Fact]
    public void Chain_and_cancel_windows_are_inclusive_and_cancels_need_the_flag()
    {
        var a = AttackSim.Attack("L1", chain: new TickWindow(7, 18), cancel: new TickWindow(10, 12));
        Assert.False(a.InChainWindow(6));
        Assert.True(a.InChainWindow(7));
        Assert.True(a.InChainWindow(18));
        Assert.False(a.InChainWindow(19));

        Assert.False(a.CanCancel(9, AttackCancels.Dodge));
        Assert.True(a.CanCancel(10, AttackCancels.Dodge));
        Assert.True(a.CanCancel(12, AttackCancels.Dodge));
        Assert.False(a.CanCancel(13, AttackCancels.Dodge));
        Assert.False((a with { CancelledBy = AttackCancels.None }).CanCancel(11, AttackCancels.Dodge));
        Assert.False(a.CanCancel(11, AttackCancels.None));
    }

    [Fact]
    public void An_empty_window_contains_no_tick()
    {
        var a = AttackSim.Attack("L3", chain: TickWindow.None);
        Assert.True(TickWindow.None.IsEmpty);
        Assert.DoesNotContain(Enumerable.Range(-1, 21), a.InChainWindow);
    }

    [Fact]
    public void Lunge_is_spread_over_startup_and_active_ticks()
    {
        var a = AttackSim.Attack("L1") with { LungeDistance = 0.7f };
        Assert.Equal(0.1f, a.LungePerTick, 6);
    }

    [Fact]
    public void Sanitized_keeps_valid_data()
    {
        var a = AttackSim.Attack("L1") with { MoveSpeedFactor = 0.25f, TurnSpeedFactor = 1f };
        Assert.Equal(a, a.Sanitized(out var problems));
        Assert.Empty(problems);

        var chains = new AttackChainTuning();
        var clean = chains.Sanitized(out var chainProblems);
        Assert.Empty(chainProblems);
        Assert.Equal(chains.BufferTicks, clean.BufferTicks);
        Assert.Equal(chains.Left, clean.Left);
        Assert.Equal(chains.Right, clean.Right);
    }

    [Fact]
    public void Sanitized_fixes_hit_stop_and_knockback()
    {
        var d = new AttackData();
        var bad = new AttackData { Id = "X", HitStopTicks = -2, KnockbackDistance = float.NaN, KnockbackTicks = 0 }.Sanitized(out var problems);
        Assert.Equal((d.HitStopTicks, d.KnockbackDistance, d.KnockbackTicks), (bad.HitStopTicks, bad.KnockbackDistance, bad.KnockbackTicks));
        Assert.Equal(3, problems.Count);

        var big = new AttackData { HitStopTicks = 90, KnockbackDistance = 12f, KnockbackTicks = 200 }.Sanitized(out var bigProblems);
        Assert.Equal((AttackData.MaxHitStopTicks, AttackData.MaxKnockbackDistance, AttackData.MaxKnockbackTicks),
            (big.HitStopTicks, big.KnockbackDistance, big.KnockbackTicks));
        Assert.Equal(3, bigProblems.Count);

        var good = new AttackData { HitStopTicks = 8, KnockbackDistance = 0.8f, KnockbackTicks = 10 };
        Assert.Equal(new HitReaction(8, 0.8f, 10), good.Sanitized(out var none).Reaction);
        Assert.Empty(none);
    }

    [Fact]
    public void Sanitized_replaces_bad_values_with_defaults()
    {
        var d = new AttackData();
        var bad = new AttackData
        {
            Id = "X",
            StartupTicks = -1,
            ActiveTicks = 0,
            RecoveryTicks = -3,
            Damage = -5,
            LungeDistance = float.NaN,
            MoveSpeedFactor = 1.5f,
            TurnSpeedFactor = -0.1f,
            HitboxSize = new Vector3(1, 0, 1),
            HitboxOffset = new Vector3(float.PositiveInfinity, 0, 0),
            ChainWindow = TickWindow.None,
            CancelWindow = TickWindow.None,
        };
        var fixedData = bad.Sanitized(out var problems);

        Assert.Equal(d.StartupTicks, fixedData.StartupTicks);
        Assert.Equal(d.ActiveTicks, fixedData.ActiveTicks);
        Assert.Equal(d.RecoveryTicks, fixedData.RecoveryTicks);
        Assert.Equal(d.Damage, fixedData.Damage);
        Assert.Equal(d.LungeDistance, fixedData.LungeDistance);
        Assert.Equal(d.MoveSpeedFactor, fixedData.MoveSpeedFactor);
        Assert.Equal(d.TurnSpeedFactor, fixedData.TurnSpeedFactor);
        Assert.Equal(d.HitboxSize, fixedData.HitboxSize);
        Assert.Equal(d.HitboxOffset, fixedData.HitboxOffset);
        Assert.Equal(9, problems.Count);
        Assert.All(problems, p => Assert.StartsWith("X ", p));
    }

    [Fact]
    public void Sanitized_clips_windows_to_the_attack_and_keeps_empty_ones_empty()
    {
        var a = AttackSim.Attack("L1", chain: new TickWindow(-2, 30), cancel: new TickWindow(25, 30));
        var fixedData = a.Sanitized(out var problems);

        Assert.Equal(new TickWindow(7, 18), fixedData.ChainWindow);
        Assert.True(fixedData.CancelWindow.IsEmpty);
        Assert.Equal(2, problems.Count);

        var empty = AttackSim.Attack("L3", chain: new TickWindow(5, 2)).Sanitized(out var none);
        Assert.Equal(TickWindow.None, empty.ChainWindow);
        Assert.Empty(none);
    }

    [Fact]
    public void Sanitized_opens_windows_no_earlier_than_the_end_of_the_active_ticks()
    {
        var a = AttackSim.Attack("L1", chain: new TickWindow(2, 18), cancel: new TickWindow(0, 5));
        var fixedData = a.Sanitized(out var problems);

        Assert.Equal(new TickWindow(7, 18), fixedData.ChainWindow);
        Assert.True(fixedData.CancelWindow.IsEmpty);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("using none", StringComparison.Ordinal));
    }

    [Fact]
    public void Sanitized_drops_unknown_cancel_flags_and_caps_lunge_and_hitbox_offset()
    {
        var a = AttackSim.Attack("L1") with
        {
            CancelledBy = AttackCancels.Dodge | (AttackCancels)(1 << 9),
            LungeDistance = 40f,
            HitboxOffset = new Vector3(0f, 1f, -30f),
        };
        var fixedData = a.Sanitized(out var problems);

        Assert.Equal(AttackCancels.Dodge, fixedData.CancelledBy);
        Assert.Equal(AttackData.MaxLungeDistance, fixedData.LungeDistance);
        Assert.Equal(new Vector3(0f, 1f, -AttackData.MaxHitboxReach), fixedData.HitboxOffset);
        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void Chain_tuning_sanitizing_cuts_the_buffer_to_the_input_window()
    {
        var tuning = new AttackChainTuning { BufferTicks = 25 };
        Assert.Equal(18, tuning.Sanitized(out var problems, inputWindowTicks: 18).BufferTicks);
        Assert.Single(problems);
        Assert.Equal(25, tuning.Sanitized(out var none).BufferTicks);
        Assert.Empty(none);
    }

    [Fact]
    public void Default_finishers_cannot_be_cancelled_early_in_their_recovery()
    {
        var t = new AttackChainTuning();
        foreach (var finisher in new[] { t.Left[^1], t.Right[^1] })
        {
            var recoveryStart = finisher.StartupTicks + finisher.ActiveTicks;
            Assert.True(finisher.CancelWindow.Start >= recoveryStart + finisher.RecoveryTicks / 3,
                $"{finisher.Id} cancel window opens on tick {finisher.CancelWindow.Start}, recovery starts on {recoveryStart}");
        }
    }

    [Fact]
    public void Default_data_mixing_buttons_deals_clearly_less_per_tick_than_the_plain_LMB_chain()
    {
        // Perfect timing: each step is cut at its chain window's first tick, the last runs to its end.
        var t = new AttackChainTuning();
        double Rate(IReadOnlyList<ChainStep> path)
        {
            var ticks = 0;
            var damage = 0;
            for (var i = 0; i < path.Count; i++)
            {
                var a = t[path[i]];
                ticks += i < path.Count - 1 ? a.ChainWindow.Start : a.TotalTicks;
                damage += a.Damage;
            }
            return (double)damage / ticks;
        }

        IEnumerable<List<ChainStep>> Paths(List<ChainStep> path)
        {
            yield return path;
            foreach (var b in new[] { AttackButton.Left, AttackButton.Right })
                if (t.Next(path[^1], b) is { } next)
                    foreach (var p in Paths([.. path, next])) yield return p;
        }

        var plain = Rate([new(AttackButton.Left, 1), new(AttackButton.Left, 2), new(AttackButton.Left, 3)]);
        var others = new[] { AttackButton.Left, AttackButton.Right }
            .SelectMany(b => Paths([new ChainStep(b, 1)]))
            .Where(p => p.Count < 3 || p.Any(s => s.Button == AttackButton.Right))
            .ToList();
        Assert.NotEmpty(others);
        Assert.All(others, p => Assert.True(Rate(p) <= plain * 0.95,
            $"{string.Join(">", p.Select(s => $"{s.Button}{s.Step}"))} deals {Rate(p):F3}/tick vs plain LMB {plain:F3}"));
    }

    [Fact]
    public void Chain_tuning_sanitizing_fixes_the_buffer_empty_chains_and_each_attack()
    {
        var tuning = new AttackChainTuning
        {
            BufferTicks = -1,
            Left = [],
            Right = [AttackSim.Attack("R1") with { ActiveTicks = 0 }],
        };
        var fixedTuning = tuning.Sanitized(out var problems);

        Assert.Equal(new AttackChainTuning().BufferTicks, fixedTuning.BufferTicks);
        Assert.Equal(new AttackChainTuning().Left, fixedTuning.Left);
        Assert.Equal(new AttackData().ActiveTicks, fixedTuning.Right[0].ActiveTicks);
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("R chain: R1 ActiveTicks", StringComparison.Ordinal));
    }

    [Fact]
    public void Default_chains_have_three_LMB_and_two_RMB_steps_and_finishers_without_chain_windows()
    {
        var t = new AttackChainTuning();
        Assert.Equal(3, t.Left.Count);
        Assert.Equal(2, t.Right.Count);
        Assert.True(t.Left[^1].ChainWindow.IsEmpty);
        Assert.True(t.Right[^1].ChainWindow.IsEmpty);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 3)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(4, 1)]
    [InlineData(4, 4)]
    public void Next_continues_the_same_chain_and_a_switch_never_gives_step_1(int left, int right)
    {
        var t = AttackSim.Chain(left, right);
        foreach (var button in new[] { AttackButton.Left, AttackButton.Right })
        {
            var count = t.ChainOf(button).Count;
            for (var step = 1; step <= count; step++)
            {
                var current = new ChainStep(button, step);
                var same = t.Next(current, button);
                var other = t.Next(current, button.Other());
                if (step == count)
                {
                    Assert.Null(same);
                    Assert.Null(other);
                    continue;
                }
                Assert.Equal(new ChainStep(button, step + 1), same);
                var otherCount = t.ChainOf(button.Other()).Count;
                if (otherCount < 2) Assert.Null(other);
                else Assert.Equal(new ChainStep(button.Other(), Math.Min(step + 1, otherCount)), other);
            }
        }
    }

    [Fact]
    public void Attack_buttons_come_from_click_commands_only()
    {
        Assert.Equal(AttackButton.Left, AttackButtons.Of(CommandKind.AttackLeft));
        Assert.Equal(AttackButton.Right, AttackButtons.Of(CommandKind.AttackRight));
        Assert.Null(AttackButtons.Of(CommandKind.Dodge));
        Assert.Null(AttackButtons.Of(CommandKind.DownAttack));
    }
}
