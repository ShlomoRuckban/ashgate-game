using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Combo;

/// <summary>Tunable numbers for a <see cref="ComboCounter"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record ComboTuning
{
    /// <summary>Ticks of the owner's clock without a landed hit after which the combo resets.</summary>
    public int TimeoutTicks { get; init; } = 120;

    public ComboTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new ComboTuning();
        if (TimeoutTicks >= 1) return this;
        problems.Add($"{nameof(TimeoutTicks)} {TimeoutTicks} must be 1 or more; using {defaults.TimeoutTicks}");
        return this with { TimeoutTicks = defaults.TimeoutTicks };
    }
}

/// <summary>
/// One character's combo: every resolved hit event with outcome
/// <see cref="HitOutcome.Hit"/> whose attacker is the owner, on any target but
/// the owner, adds 1. The combo resets once <see cref="ComboTuning.TimeoutTicks"/>
/// ticks of the owner's clock pass without such a hit. <see cref="Max"/> keeps
/// the highest combo reached (the dungeon grade's max combo).
/// </summary>
public sealed class ComboCounter(ulong ownerId, ComboTuning tuning)
{
    public ulong OwnerId { get; private set; } = ownerId;

    /// <summary>Counts hits by <paramref name="ownerId"/> from now on (the owner's body took over another id); the combo and <see cref="Max"/> stay.</summary>
    public void UseOwner(ulong ownerId) => OwnerId = ownerId;

    public ComboTuning Tuning { get; } = tuning;

    /// <summary>The current combo (0 when none is running).</summary>
    public int Count { get; private set; }

    /// <summary>The highest <see cref="Count"/> reached since this counter was made.</summary>
    public int Max { get; private set; }

    /// <summary>The owner's tick of the latest hit that added (-1 before the first).</summary>
    public long LastHitTick { get; private set; } = -1;

    /// <summary>
    /// Counts a resolved hit at <paramref name="ownerTick"/> (the owner's tick
    /// when the event arrived). Returns whether it added to the combo.
    /// </summary>
    public bool Register(in HitEvent hit, long ownerTick)
    {
        Advance(ownerTick);
        if (hit.Outcome != HitOutcome.Hit || hit.AttackerId != OwnerId || hit.TargetId == OwnerId) return false;
        Count++;
        if (Count > Max) Max = Count;
        LastHitTick = ownerTick;
        return true;
    }

    /// <summary>
    /// Brings the combo up to <paramref name="ownerTick"/>: it resets on the
    /// tick exactly <see cref="ComboTuning.TimeoutTicks"/> after the last hit.
    /// </summary>
    public void Advance(long ownerTick)
    {
        if (Count > 0 && ownerTick - LastHitTick >= Tuning.TimeoutTicks) Count = 0;
    }

    /// <summary>Ends the current combo now (the owner died); <see cref="Max"/> is kept.</summary>
    public void EndCombo() => Count = 0;

    /// <summary>Starts a new run (a new dungeon): the combo and <see cref="Max"/> go back to 0.</summary>
    public void ResetRun()
    {
        Count = 0;
        Max = 0;
        LastHitTick = -1;
    }

    /// <summary>Owner ticks left before the combo resets (0 when none is running).</summary>
    public long TicksLeft(long ownerTick) =>
        Count == 0 ? 0 : Math.Max(0, Tuning.TimeoutTicks - (ownerTick - LastHitTick));
}
