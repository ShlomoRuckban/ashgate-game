using Ashgate.Combat.Movement;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Guard data as a text resource (<c>config/guard.tres</c>), editable in the
/// inspector. Ticks are physics ticks (60 per second). Mirrors
/// <see cref="GuardTuning"/>, which holds the rules and the validation.
/// </summary>
public partial class GuardData : Resource
{
    private static readonly GuardTuning Defaults = new();

    [Export(PropertyHint.Range, "0,1,0.05")] public float MoveSpeedFactor { get; set; } = Defaults.MoveSpeedFactor;
    [Export(PropertyHint.Range, "0,360,1,suffix:°")] public float ArcDegrees { get; set; } = Defaults.ArcDegrees;
    [Export(PropertyHint.Range, "0,10,0.05,suffix:m")] public float PushbackDistance { get; set; } = Defaults.PushbackDistance;
    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int PushbackTicks { get; set; } = Defaults.PushbackTicks;
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int PerfectGuardTicks { get; set; } = Defaults.PerfectGuardTicks;
    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int FreshPressTicks { get; set; } = Defaults.FreshPressTicks;
    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int GuardReleaseTicks { get; set; } = Defaults.GuardReleaseTicks;

    public GuardTuning ToTuning() => new()
    {
        MoveSpeedFactor = MoveSpeedFactor,
        ArcDegrees = ArcDegrees,
        PushbackDistance = PushbackDistance,
        PushbackTicks = PushbackTicks,
        PerfectGuardTicks = PerfectGuardTicks,
        FreshPressTicks = FreshPressTicks,
        GuardReleaseTicks = GuardReleaseTicks,
    };
}
