using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Targets;

/// <summary>States of something that gets hit (training dummy, later enemies).</summary>
public enum TargetState
{
    Standing,

    /// <summary>Reeling from a hit for <see cref="TargetTuning.FlinchTicks"/>.</summary>
    Flinch,
}

/// <summary>Tunable numbers for a <see cref="TargetStateMachine"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record TargetTuning
{
    /// <summary>Ticks a landed hit keeps the target flinching (0 = never flinches).</summary>
    public int FlinchTicks { get; init; } = 12;

    public TargetTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new TargetTuning();
        if (FlinchTicks >= 0) return this;
        problems.Add($"{nameof(FlinchTicks)} {FlinchTicks} must be 0 or more; using {defaults.FlinchTicks}");
        return this with { FlinchTicks = defaults.FlinchTicks };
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

    /// <summary>Applies a resolved hit. A landed hit (re)starts the flinch; an avoided one changes nothing.</summary>
    public void TakeHit(HitOutcome outcome)
    {
        if (outcome != HitOutcome.Hit || Tuning.FlinchTicks <= 0) return;
        State = TargetState.Flinch;
        StateTicksLeft = Tuning.FlinchTicks;
    }

    /// <summary>One tick of the target's clock. The flinch ends after <see cref="TargetTuning.FlinchTicks"/> steps.</summary>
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
