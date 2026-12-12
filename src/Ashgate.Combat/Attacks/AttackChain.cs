namespace Ashgate.Combat.Attacks;

/// <summary>
/// The attack a character is in and where its chain is. <see cref="Movement.CharacterMotor"/>
/// drives it; presentation reads <see cref="Attack"/>, <see cref="Phase"/> and
/// <see cref="Step"/> after each motor step.
/// </summary>
public sealed class AttackChain(AttackChainTuning tuning)
{
    public AttackChainTuning Tuning { get; } = tuning;

    public bool IsAttacking => Tick >= 0;

    /// <summary>The current chain step, or null when not attacking or in the launcher or down attack.</summary>
    public ChainStep? Step { get; private set; }

    /// <summary>In the launcher (<see cref="AttackChainTuning.Launcher"/>), which is no chain step.</summary>
    public bool IsLauncher { get; private set; }

    /// <summary>In the down attack (<see cref="AttackChainTuning.DownAttack"/>), which is no chain step.</summary>
    public bool IsDownAttack { get; private set; }

    /// <summary>The current attack's frame data, or null when not attacking.</summary>
    public AttackData? Attack => IsLauncher ? Tuning.Launcher : IsDownAttack ? Tuning.DownAttack : Step is { } s ? Tuning[s] : null;

    /// <summary>Tick of the current attack (0 = the tick it started), or -1 when not attacking.</summary>
    public int Tick { get; private set; } = -1;

    public AttackPhase Phase => Attack?.PhaseAt(Tick) ?? AttackPhase.None;

    public bool InChainWindow => Attack?.InChainWindow(Tick) ?? false;

    public bool CanCancel(AttackCancels cancel) => Attack?.CanCancel(Tick, cancel) ?? false;

    /// <summary>
    /// The step a click of <paramref name="click"/> would start now: the next chain step inside the chain window,
    /// step 1 inside the launcher's or down attack's chain window or when free, else null.
    /// </summary>
    public ChainStep? NextFor(AttackButton click)
    {
        if (IsLauncher || IsDownAttack) return InChainWindow ? new ChainStep(click, 1) : null;
        if (Step is not { } current) return new ChainStep(click, 1);
        return InChainWindow ? Tuning.Next(current, click) : null;
    }

    public void Start(ChainStep step)
    {
        var chain = Tuning.ChainOf(step.Button);
        ArgumentOutOfRangeException.ThrowIfLessThan(step.Step, 1, nameof(step));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(step.Step, chain.Count, nameof(step));
        Step = step;
        IsLauncher = false;
        IsDownAttack = false;
        Tick = 0;
    }

    /// <summary>Starts the launcher on tick 0; it ends any chain.</summary>
    public void StartLauncher()
    {
        Step = null;
        IsLauncher = true;
        IsDownAttack = false;
        Tick = 0;
    }

    /// <summary>Starts the down attack on tick 0; it ends any chain.</summary>
    public void StartDownAttack()
    {
        Step = null;
        IsLauncher = false;
        IsDownAttack = true;
        Tick = 0;
    }

    /// <summary>Moves to the next tick; returns true when the attack just ran out (the character is free on this tick).</summary>
    public bool Advance()
    {
        if (Attack is not { } a) return false;
        if (++Tick < a.TotalTicks) return false;
        Stop();
        return true;
    }

    public void Stop()
    {
        Step = null;
        IsLauncher = false;
        IsDownAttack = false;
        Tick = -1;
    }
}
