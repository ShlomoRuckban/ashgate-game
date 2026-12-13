namespace Ashgate.Combat.Targets;

/// <summary>Where a target's poise is: whether hits can move the target.</summary>
public enum PoiseState
{
    /// <summary>Max poise 0: never armored, every landed hit moves the target.</summary>
    Unarmored,

    /// <summary>Hits lower the current poise but don't flinch, knock back or launch the target.</summary>
    Armored,

    /// <summary>Poise reached 0: for <see cref="PoiseTuning.BrokenTicks"/> hits move the target again.</summary>
    Broken,

    /// <summary>After <see cref="Broken"/>: armored again from <see cref="PoiseTuning.RefillFloor"/>, climbing back to max over <see cref="PoiseTuning.RefillTicks"/>.</summary>
    Refilling,
}

/// <summary>What decides whether a launcher launches a target.</summary>
public enum LaunchRule
{
    /// <summary>Launchers always launch it (grunts, ranged).</summary>
    Always,

    /// <summary>Only while its poise lets hits move it: <see cref="PoiseState.Broken"/>, or a target with no poise (heavy).</summary>
    WhilePoiseBroken,

    /// <summary>Only while its break gauge is broken (<see cref="TargetStateMachine.GaugeBroken"/>; bosses).</summary>
    WhileGaugeBroken,
}

/// <summary>Tunable poise numbers. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record PoiseTuning
{
    /// <summary>Full poise (0 = never armored).</summary>
    public int MaxPoise { get; init; }

    /// <summary>Ticks of the target's clock without a landed hit after which partial poise damage refills to max.</summary>
    public int RecoverDelayTicks { get; init; } = 90;

    /// <summary>Ticks of the target's clock poise stays <see cref="PoiseState.Broken"/>.</summary>
    public int BrokenTicks { get; init; } = 120;

    /// <summary>Ticks of the target's clock <see cref="PoiseState.Refilling"/> takes from its floor to max (0 = full at once).</summary>
    public int RefillTicks { get; init; } = 60;

    /// <summary>
    /// Share of max poise <see cref="PoiseState.Refilling"/> starts at (0 to 1, rounded to whole poise, halves up), so steady
    /// light hits can't keep a broken target broken for good.
    /// </summary>
    public float RefillFloor { get; init; } = 0.5f;

    /// <summary>Highest <see cref="MaxPoise"/> sanitizing allows.</summary>
    public const int MaxMaxPoise = 100_000;

    /// <summary>Longest timer sanitizing allows (a minute at 60 ticks).</summary>
    public const int MaxTicks = 3600;

    public PoiseTuning Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var defaults = new PoiseTuning();
        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }
        var result = this with
        {
            MaxPoise = Range(MaxPoise, 0, MaxMaxPoise, defaults.MaxPoise, nameof(MaxPoise)),
            RecoverDelayTicks = Range(RecoverDelayTicks, 1, MaxTicks, defaults.RecoverDelayTicks, nameof(RecoverDelayTicks)),
            BrokenTicks = Range(BrokenTicks, 1, MaxTicks, defaults.BrokenTicks, nameof(BrokenTicks)),
            RefillTicks = Range(RefillTicks, 0, MaxTicks, defaults.RefillTicks, nameof(RefillTicks)),
        };
        if (!(RefillFloor >= 0f && RefillFloor <= 1f))
        {
            found.Add($"{nameof(RefillFloor)} {RefillFloor} must be 0 to 1; using {defaults.RefillFloor}");
            result = result with { RefillFloor = defaults.RefillFloor };
        }
        problems = found;
        return result;
    }
}

/// <summary>
/// A target's poise, stepped once per tick of the target's own clock (so hit-stop pauses it).
/// With max poise 0 it stays <see cref="PoiseState.Unarmored"/>. Otherwise it starts
/// <see cref="PoiseState.Armored"/> at max; landed hits lower it, and partial damage refills after
/// <see cref="PoiseTuning.RecoverDelayTicks"/> without a hit. The hit that takes it to 0 breaks it:
/// <see cref="PoiseState.Broken"/> for <see cref="PoiseTuning.BrokenTicks"/>, then
/// <see cref="PoiseState.Refilling"/>, armored from <see cref="PoiseTuning.RefillFloor"/> with the poise it has climbed back to.
/// A hit with no poise damage never breaks it.
/// </summary>
public sealed class Poise
{
    // Poise in units of 1 / Scale, so a refill climbs by whole units and reaches max on the exact tick.
    private long _scaled;
    private int _ticksSinceHit;

    public Poise(PoiseTuning tuning)
    {
        Tuning = tuning.Sanitized(out _);
        Reset();
    }

    public PoiseTuning Tuning { get; }

    public PoiseState State { get; private set; }

    /// <summary>Steps left in <see cref="PoiseState.Broken"/> (0 in the other states).</summary>
    public int BrokenTicksLeft { get; private set; }

    /// <summary>Current poise, 0 to <see cref="PoiseTuning.MaxPoise"/>.</summary>
    public float Current => (float)_scaled / Scale;

    /// <summary>Hits don't flinch, knock back or launch the target (<see cref="PoiseState.Armored"/> or <see cref="PoiseState.Refilling"/>).</summary>
    public bool IsArmored => State is PoiseState.Armored or PoiseState.Refilling;

    private long Scale => Math.Max(1, Tuning.RefillTicks);

    private long MaxScaled => Tuning.MaxPoise * Scale;

    // Whole poise Refilling starts at; it climbs by (max - floor) units per step, so it reaches max after exactly RefillTicks.
    private int FloorPoise => (int)Math.Round(Tuning.MaxPoise * (double)Tuning.RefillFloor, MidpointRounding.AwayFromZero);

    /// <summary>Back to full poise (or unarmored).</summary>
    public void Reset()
    {
        State = Tuning.MaxPoise > 0 ? PoiseState.Armored : PoiseState.Unarmored;
        _scaled = MaxScaled;
        _ticksSinceHit = 0;
        BrokenTicksLeft = 0;
    }

    /// <summary>
    /// A landed hit dealing <paramref name="poiseDamage"/>. Returns whether it moves the target
    /// (flinch, knockback, launch): unarmored, broken, or this hit took the poise to 0 and broke it.
    /// </summary>
    /// <param name="keepOne">The hit can't take poise below 1 (it never breaks it): an uninterruptible windup holds its poise.</param>
    public bool TakeHit(int poiseDamage, bool keepOne = false)
    {
        if (!IsArmored) return true;
        _ticksSinceHit = 0;
        if (poiseDamage <= 0) return false;
        if (keepOne)
        {
            _scaled = Math.Max(_scaled - poiseDamage * Scale, Math.Min(_scaled, Scale));
            return false;
        }
        _scaled -= poiseDamage * Scale;
        if (_scaled > 0) return false;
        _scaled = 0;
        State = PoiseState.Broken;
        BrokenTicksLeft = Tuning.BrokenTicks;
        return true;
    }

    /// <summary>One tick of the target's clock.</summary>
    public void Step()
    {
        switch (State)
        {
            case PoiseState.Armored:
                if (_scaled < MaxScaled && ++_ticksSinceHit >= Tuning.RecoverDelayTicks) _scaled = MaxScaled;
                break;
            case PoiseState.Broken:
                if (--BrokenTicksLeft > 0) break;
                State = PoiseState.Refilling;
                _scaled = FloorPoise * Scale;
                if (Tuning.RefillTicks == 0 || FloorPoise >= Tuning.MaxPoise) Refilled();
                break;
            case PoiseState.Refilling:
                _scaled += Tuning.MaxPoise - FloorPoise;
                if (_scaled >= MaxScaled) Refilled();
                break;
        }
    }

    private void Refilled()
    {
        _scaled = MaxScaled;
        _ticksSinceHit = 0;
        State = PoiseState.Armored;
    }
}
