namespace Ashgate.Combat.Feedback;

/// <summary>Tunable numbers for <see cref="ScreenShake"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record ShakeTuning
{
    /// <summary>Peak offset in metres for an attack with no entry in <see cref="PerAttack"/> (scripted hits).</summary>
    public float DefaultStrength { get; init; } = 0.06f;

    /// <summary>Ticks a shake lasts, counting the tick of the hit (0 = shake off).</summary>
    public int DurationTicks { get; init; } = 8;

    /// <summary>Peak offset per attack id, in metres.</summary>
    public IReadOnlyDictionary<string, float> PerAttack { get; init; } = new Dictionary<string, float>();

    /// <summary>Multiplies every strength (0 = no shake, 1 = as authored); the hook for an accessibility setting.</summary>
    public float Scale { get; init; } = 1f;

    /// <summary>Upper bound for any strength, so a typo in data can't throw the camera across the room.</summary>
    public const float MaxStrength = 0.5f;

    public float StrengthFor(string attackId) =>
        (PerAttack.TryGetValue(attackId, out var s) ? s : DefaultStrength) * Scale;

    public ShakeTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new ShakeTuning();
        var result = this;
        if (!ValidStrength(DefaultStrength))
        {
            problems.Add($"{nameof(DefaultStrength)} {DefaultStrength} must be 0 to {MaxStrength}; using {defaults.DefaultStrength}");
            result = result with { DefaultStrength = defaults.DefaultStrength };
        }
        if (DurationTicks < 0)
        {
            problems.Add($"{nameof(DurationTicks)} {DurationTicks} must be 0 or more; using {defaults.DurationTicks}");
            result = result with { DurationTicks = defaults.DurationTicks };
        }
        if (!float.IsFinite(Scale) || Scale is < 0f or > 1f)
        {
            problems.Add($"{nameof(Scale)} {Scale} must be 0 to 1; using {defaults.Scale}");
            result = result with { Scale = defaults.Scale };
        }
        var perAttack = new Dictionary<string, float>();
        foreach (var (id, strength) in PerAttack)
        {
            if (ValidStrength(strength)) perAttack[id] = strength;
            else problems.Add($"shake for attack '{id}' {strength} must be 0 to {MaxStrength}; using {nameof(DefaultStrength)}");
        }
        return result with { PerAttack = perAttack };
    }

    private static bool ValidStrength(float s) => float.IsFinite(s) && s is >= 0f and <= MaxStrength;
}

/// <summary>
/// A camera shake counted in world ticks. <see cref="Trigger"/> starts one;
/// each <see cref="Step"/> gives the offset for one tick. The offset fades
/// linearly to zero over <see cref="ShakeTuning.DurationTicks"/> steps, so it is
/// non-zero on exactly that many steps after a trigger. A trigger during a
/// shake restarts the duration with the stronger of the new strength and the
/// current amplitude (max, never the sum).
/// </summary>
public sealed class ScreenShake(ShakeTuning tuning)
{
    // The direction turns 33 to 59 degrees per tick (a smooth wobble, not a jump), and the radius is the amplitude, so the offset is never zero.
    private const float TurnPerStep = 0.8f;
    private const float TurnWobble = 0.5f;
    private const float WobbleRate = 0.45f;

    private float _peak;
    private long _step;

    public ShakeTuning Tuning { get; } = tuning;

    /// <summary>Steps left with a non-zero offset.</summary>
    public int TicksLeft { get; private set; }

    public bool Active => TicksLeft > 0;

    /// <summary>The offset of the latest <see cref="Step"/>, in metres (camera right, camera up).</summary>
    public (float X, float Y) Offset { get; private set; }

    /// <summary>The amplitude the next <see cref="Step"/> would use.</summary>
    public float Amplitude => Tuning.DurationTicks <= 0 ? 0f : _peak * TicksLeft / Tuning.DurationTicks;

    public void Trigger(float strength)
    {
        if (!(strength > 0f) || Tuning.DurationTicks <= 0) return;
        _peak = MathF.Max(MathF.Min(strength, ShakeTuning.MaxStrength), Amplitude);
        TicksLeft = Tuning.DurationTicks;
    }

    public void Step()
    {
        if (TicksLeft <= 0)
        {
            Offset = (0f, 0f);
            return;
        }
        var amplitude = Amplitude;
        var angle = Angle(_step++);
        Offset = (amplitude * MathF.Cos(angle), amplitude * MathF.Sin(angle));
        TicksLeft--;
    }

    /// <summary>Direction of the offset on step <paramref name="step"/>, in radians.</summary>
    public static float Angle(long step) => step * TurnPerStep + TurnWobble * MathF.Sin(step * WobbleRate);

    /// <summary>Stops at once; the next offset is zero.</summary>
    public void Stop()
    {
        TicksLeft = 0;
        Offset = (0f, 0f);
    }
}
