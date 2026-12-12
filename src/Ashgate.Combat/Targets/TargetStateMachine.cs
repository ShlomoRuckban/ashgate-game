using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Targets;

/// <summary>States of something that gets hit (training dummy, later enemies).</summary>
public enum TargetState
{
    Standing,

    /// <summary>Reeling from a hit for <see cref="TargetTuning.FlinchTicks"/>.</summary>
    Flinch,

    /// <summary>Knocked off balance for <see cref="TargetTuning.StaggerTicks"/>; an attacker doesn't swing.</summary>
    Staggered,
}

/// <summary>Tunable numbers for a <see cref="TargetStateMachine"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record TargetTuning
{
    /// <summary>Ticks a landed hit keeps the target flinching (0 = never flinches).</summary>
    public int FlinchTicks { get; init; } = 12;

    /// <summary>Ticks a stagger lasts (0 = never staggers).</summary>
    public int StaggerTicks { get; init; } = 90;

    public TargetTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new TargetTuning();
        var result = this;
        if (FlinchTicks < 0)
        {
            problems.Add($"{nameof(FlinchTicks)} {FlinchTicks} must be 0 or more; using {defaults.FlinchTicks}");
            result = result with { FlinchTicks = defaults.FlinchTicks };
        }
        if (StaggerTicks < 0)
        {
            problems.Add($"{nameof(StaggerTicks)} {StaggerTicks} must be 0 or more; using {defaults.StaggerTicks}");
            result = result with { StaggerTicks = defaults.StaggerTicks };
        }
        return result;
    }
}

/// <summary>
/// The engine-free state of a target, stepped once per tick of the target's
/// own clock. While <see cref="Frozen"/> (hit-stop) a step does nothing, so
/// the target's tick and its state timers pause together.
/// </summary>
public sealed class TargetStateMachine
{
    public TargetStateMachine(TargetTuning tuning)
    {
        Tuning = tuning;
    }

    public TargetTuning Tuning { get; }

    public TargetState State { get; private set; } = TargetState.Standing;

    /// <summary>Steps left in the current timed state (0 when <see cref="TargetState.Standing"/>).</summary>
    public int StateTicksLeft { get; private set; }

    /// <summary>The target's own tick: steps taken while not frozen.</summary>
    public long Tick { get; private set; }

    public bool Frozen { get; set; }

    /// <summary>
    /// Applies a resolved hit. A landed hit (re)starts the flinch; an avoided
    /// one changes nothing, and a hit doesn't cut a stagger short.
    /// </summary>
    public void TakeHit(HitOutcome outcome)
    {
        if (outcome != HitOutcome.Hit || Tuning.FlinchTicks <= 0 || State == TargetState.Staggered) return;
        State = TargetState.Flinch;
        StateTicksLeft = Tuning.FlinchTicks;
    }

    /// <summary>(Re)starts a stagger of <see cref="TargetTuning.StaggerTicks"/>, replacing a flinch.</summary>
    public void Stagger()
    {
        if (Tuning.StaggerTicks <= 0) return;
        State = TargetState.Staggered;
        StateTicksLeft = Tuning.StaggerTicks;
    }

    /// <summary>One tick of the target's clock. A flinch or stagger ends after its ticks.</summary>
    public void Step()
    {
        if (Frozen) return;
        Tick++;
        if (State == TargetState.Standing) return;
        if (--StateTicksLeft > 0) return;
        State = TargetState.Standing;
        StateTicksLeft = 0;
    }
}
