using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Attacks;

public class AttackChainBalanceTests
{
    private static readonly ChainStep L1 = new(AttackButton.Left, 1);
    private static readonly ChainStep L2 = new(AttackButton.Left, 2);
    private static readonly ChainStep R1 = new(AttackButton.Right, 1);
    private static readonly ChainStep R2 = new(AttackButton.Right, 2);

    [Fact]
    public void Default_data_passes_every_check_over_five_seconds()
    {
        Assert.Empty(AttackChainBalance.Problems(new AttackChainTuning(), 300));
    }

    [Fact]
    public void Alternating_paths_switch_button_on_every_click()
    {
        var t = new AttackChainTuning();
        Assert.Equal([L1, R2], AttackChainBalance.Alternating(t, AttackButton.Left));
        Assert.Equal([R1, L2, R2], AttackChainBalance.Alternating(t, AttackButton.Right));
    }

    [Fact]
    public void Damage_over_time_matches_the_motor_clicking_on_each_chain_window()
    {
        // The helper's model of perfect timing, checked against the real motor over 5 s.
        var t = new AttackChainTuning();
        foreach (var path in new[] { AttackChainBalance.Plain(t, AttackButton.Left), AttackChainBalance.Alternating(t, AttackButton.Right) }.Select(p => p.ToList()))
        {
            var sim = new AttackSim(t);
            var start = sim.Now + 1;
            var damage = 0;
            var started = 1;
            sim.Tick(Click(path[0]));
            var starts = new List<(int, ChainStep)> { (0, sim.Motor.Chain.Step!.Value) };
            while (sim.Now < start + 299)
            {
                var chain = sim.Motor.Chain;
                var i = chain.Step is { } step ? path.IndexOf(step) : -1;
                // Click so it lands on the tick the chain window opens, or on the tick the path's last step ends.
                var click = i >= 0 && chain.Attack is { } a
                    && chain.Tick + 1 == (i < path.Count - 1 ? a.ChainWindow.Start : a.TotalTicks);
                var events = click ? sim.Tick(Click(path[(i + 1) % path.Count])) : sim.Tick();
                if (events.HasFlag(MotorEvents.AttackStarted))
                {
                    started++;
                    starts.Add(((int)(sim.Now - start), sim.Motor.Chain.Step!.Value));
                }
                if (sim.Motor.Chain is { Phase: AttackPhase.Active, Attack: { } live } c && c.Tick == live.StartupTicks) damage += live.Damage;
            }
            Assert.True(started > path.Count, $"{AttackChainBalance.Name(path)} started only {started} attacks");
            // The first attack started on `start`, so its first active tick counts like the helper's tick StartupTicks.
            if (t[path[0]].StartupTicks == 0) damage += t[path[0]].Damage;
            Assert.Equal(AttackChainBalance.Starts(t, path, 300), starts);
            Assert.Equal(AttackChainBalance.DamageOver(t, path, 300), damage);
        }
    }

    [Fact]
    public void Alternating_that_outdamages_plain_LMB_is_reported()
    {
        var t = new AttackChainTuning();
        var strongR2 = t with { Right = [t.Right[0], t.Right[1] with { Damage = 60 }] };
        var problems = AttackChainBalance.Problems(strongR2, 300);
        Assert.Contains(problems, p => p.StartsWith("alternating L1>R2", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("L1>R2 deals", StringComparison.Ordinal));
    }

    [Fact]
    public void Hit_stop_lengthens_each_attack_in_world_ticks()
    {
        var t = new AttackChainTuning();
        var plain = AttackChainBalance.Plain(t, AttackButton.Left);
        var gameplay = AttackChainBalance.Starts(t, plain, 300);
        var world = AttackChainBalance.Starts(t, plain, 300, withHitStop: true);
        Assert.Equal(gameplay[1].Tick + t.Left[0].HitStopTicks, world[1].Tick);
        Assert.Equal(gameplay[2].Tick + t.Left[0].HitStopTicks + t.Left[1].HitStopTicks, world[2].Tick);
        Assert.True(AttackChainBalance.DamagePerTick(t, plain, withHitStop: true) < AttackChainBalance.DamagePerTick(t, plain));
    }

    [Fact]
    public void A_mixed_path_stronger_only_once_hit_stop_counts_is_reported()
    {
        var t = new AttackChainTuning();
        // A long hit-stop on the LMB finisher slows plain LMB in world time only.
        var slowL3 = t with { Left = [t.Left[0], t.Left[1], t.Left[2] with { HitStopTicks = 30 }] };
        var problems = AttackChainBalance.Problems(slowL3, 300);
        Assert.Contains(problems, p => p.Contains("with hit-stop", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => !p.Contains("with hit-stop", StringComparison.Ordinal));
    }

    [Fact]
    public void A_finisher_cancellable_early_in_its_recovery_is_reported()
    {
        var t = new AttackChainTuning();
        var l3 = t.Left[2];
        var early = t with { Left = [t.Left[0], t.Left[1], l3 with { CancelWindow = new TickWindow(l3.StartupTicks + l3.ActiveTicks, l3.TotalTicks - 1) }] };
        Assert.Contains(AttackChainBalance.Problems(early, 300), p => p.StartsWith("finisher L3", StringComparison.Ordinal));
    }

    [Fact]
    public void Damage_over_counts_hits_only_on_active_ticks_inside_the_time()
    {
        var t = new AttackChainTuning();
        var l1 = t.Left[0];
        Assert.Equal(0, AttackChainBalance.DamageOver(t, [L1], l1.StartupTicks));
        Assert.Equal(l1.Damage, AttackChainBalance.DamageOver(t, [L1], l1.StartupTicks + 1));
        Assert.Equal(2 * l1.Damage, AttackChainBalance.DamageOver(t, [L1], l1.TotalTicks + l1.StartupTicks + 1));
    }

    private static CommandKind Click(ChainStep step) => step.Button == AttackButton.Left ? CommandKind.AttackLeft : CommandKind.AttackRight;
}
