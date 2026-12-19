using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Attacks;

/// <summary>
/// The attack a character is in and where its chain is. <see cref="Movement.CharacterMotor"/>
/// drives it; presentation reads <see cref="Attack"/>, <see cref="Phase"/> and
/// <see cref="Step"/> (or <see cref="Skill"/>, <see cref="IsLauncher"/>, <see cref="AirStep"/>, <see cref="IsSlam"/>) after each motor step.
/// </summary>
public sealed class AttackChain(AttackChainTuning tuning)
{
    public AttackChainTuning Tuning { get; } = tuning;

    public bool IsAttacking => Tick >= 0;

    /// <summary>The current ground chain step, or null when not attacking or in a skill, the down attack, an aerial attack or the slam.</summary>
    public ChainStep? Step { get; private set; }

    /// <summary>The skill running (its frames are <see cref="Attack"/>), which is no chain step; null otherwise.</summary>
    public ResolvedSkill? Skill { get; private set; }

    /// <summary>In a skill.</summary>
    public bool IsSkill => Skill is not null;

    /// <summary>In the launch skill (the <c>S+LMB</c> launcher), a <see cref="Skill"/>.</summary>
    public bool IsLauncher { get; private set; }

    /// <summary>True when hit <paramref name="index"/> of the running skill (<see cref="ResolvedSkill.Hits"/>) is live on this tick.</summary>
    public bool IsSkillHitLive(int index) =>
        Skill is { } s && index >= 0 && index < s.Hits.Count && s.Hits[index].Hit.Window.Contains(Tick);

    /// <summary>Inside the running skill's cancel window, where it may cancel into one of its <see cref="SkillData.CancelInto"/> skills.</summary>
    public bool InSkillCancelWindow => Skill is { } s && Phase != AttackPhase.None && s.Frames.CancelWindow.Contains(Tick);

    /// <summary>The current aerial chain step (1 = the first, see <see cref="AttackChainTuning.Air"/>), or null.</summary>
    public int? AirStep { get; private set; }

    /// <summary>In an aerial attack.</summary>
    public bool IsAerial => AirStep is not null;

    /// <summary>In the air slam (<see cref="AttackChainTuning.Slam"/>).</summary>
    public bool IsSlam { get; private set; }

    /// <summary>In the down attack (<see cref="AttackChainTuning.DownAttack"/>), which is no chain step.</summary>
    public bool IsDownAttack { get; private set; }

    /// <summary>The current attack's frame data, or null when not attacking.</summary>
    public AttackData? Attack =>
        Skill is { } skill ? skill.Frames
        : IsDownAttack ? Tuning.DownAttack
        : IsSlam ? Tuning.Slam
        : AirStep is { } a ? Tuning.Air[a - 1]
        : Step is { } s ? Tuning[s] : null;

    /// <summary>Tick of the current attack (0 = the tick it started), or -1 when not attacking.</summary>
    public int Tick { get; private set; } = -1;

    public AttackPhase Phase => Attack?.PhaseAt(Tick) ?? AttackPhase.None;

    public bool InChainWindow => Attack?.InChainWindow(Tick) ?? false;

    public bool CanCancel(AttackCancels cancel) => Attack?.CanCancel(Tick, cancel) ?? false;

    /// <summary>
    /// The ground step a click of <paramref name="click"/> would start now: the next chain step inside the chain window,
    /// step 1 inside the down attack's chain window, inside a skill's when its data lets that button cancel it
    /// (<see cref="SkillData.CancelledByAttacks"/>), or when free, else null. Nothing follows an aerial attack or the slam on the ground.
    /// </summary>
    public ChainStep? NextFor(AttackButton click)
    {
        if (IsAerial || IsSlam) return null;
        if (Skill is { } skill) return InChainWindow && skill.Data.CancelledByAttacks.Allows(click) ? new ChainStep(click, 1) : null;
        if (IsDownAttack) return InChainWindow ? new ChainStep(click, 1) : null;
        if (Step is not { } current) return new ChainStep(click, 1);
        return InChainWindow ? Tuning.Next(current, click) : null;
    }

    /// <summary>
    /// The aerial step a click of <paramref name="click"/> would start now: step 1 when free, the next step inside an
    /// aerial attack's chain window, else null. Only LMB attacks in the air.
    /// </summary>
    public int? NextAirFor(AttackButton click)
    {
        if (click != AttackButton.Left) return null;
        if (!IsAttacking) return 1;
        if (AirStep is not { } current || !InChainWindow || current >= Tuning.Air.Count) return null;
        return current + 1;
    }

    public void Start(ChainStep step)
    {
        var chain = Tuning.ChainOf(step.Button);
        ArgumentOutOfRangeException.ThrowIfLessThan(step.Step, 1, nameof(step));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(step.Step, chain.Count, nameof(step));
        Stop();
        Step = step;
        Tick = 0;
    }

    /// <summary>Starts <paramref name="skill"/> on tick 0, on its frames; it ends any chain or skill. <paramref name="isLauncher"/> marks the launch skill.</summary>
    public void StartSkill(ResolvedSkill skill, bool isLauncher = false)
    {
        ArgumentNullException.ThrowIfNull(skill);
        Stop();
        Skill = skill;
        IsLauncher = isLauncher;
        Tick = 0;
    }

    /// <summary>Starts the down attack on tick 0; it ends any chain.</summary>
    public void StartDownAttack()
    {
        Stop();
        IsDownAttack = true;
        Tick = 0;
    }

    /// <summary>Starts aerial step <paramref name="step"/> (1-based) on tick 0.</summary>
    public void StartAir(int step)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(step, 1, nameof(step));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(step, Tuning.Air.Count, nameof(step));
        Stop();
        AirStep = step;
        Tick = 0;
    }

    /// <summary>Starts the air slam on tick 0; it ends any chain.</summary>
    public void StartSlam()
    {
        Stop();
        IsSlam = true;
        Tick = 0;
    }

    /// <summary>
    /// The slam reached the floor: from its startup or drop it goes to its first recovery tick.
    /// Returns true when it has no recovery and so ended.
    /// </summary>
    public bool LandSlam()
    {
        if (!IsSlam || Phase == AttackPhase.Recovery) return false;
        var slam = Tuning.Slam;
        Tick = slam.StartupTicks + slam.ActiveTicks;
        if (slam.RecoveryTicks > 0) return false;
        Stop();
        return true;
    }

    /// <summary>
    /// A running skill goes straight to its recovery: the next <see cref="Advance"/> lands on its first recovery tick (or ends
    /// it when it has none). This tick keeps its phase. Does nothing for a chain step or a skill already in its recovery.
    /// </summary>
    public void SkipToRecovery()
    {
        if (Skill is not { } skill) return;
        var recovery = skill.Frames.StartupTicks + skill.Frames.ActiveTicks;
        Tick = Math.Max(Tick, recovery - 1);
    }

    /// <summary>
    /// Moves to the next tick; returns true when the attack just ran out (the character is free on this tick).
    /// A slam whose drop outlasts its active ticks goes into its recovery in the air.
    /// </summary>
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
        Skill = null;
        IsLauncher = false;
        IsDownAttack = false;
        AirStep = null;
        IsSlam = false;
        Tick = -1;
    }
}
