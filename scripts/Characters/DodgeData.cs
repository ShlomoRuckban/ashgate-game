using Ashgate.Combat.Movement;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Dodge frame data as a text resource (<c>config/dodge.tres</c>), editable in
/// the inspector. Ticks are physics ticks (60 per second). Mirrors
/// <see cref="DodgeTuning"/>, which holds the rules and the validation.
/// </summary>
public partial class DodgeData : Resource
{
    private static readonly DodgeTuning Defaults = new();

    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int StartupTicks { get; set; } = Defaults.StartupTicks;
    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int InvulnerableTicks { get; set; } = Defaults.InvulnerableTicks;
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int RecoveryTicks { get; set; } = Defaults.RecoveryTicks;
    [Export(PropertyHint.Range, "0,12,0.1,suffix:m")] public float Distance { get; set; } = Defaults.Distance;
    [Export(PropertyHint.Range, "0,10,1,suffix:ticks")] public int DirectionLenienceTicks { get; set; } = Defaults.DirectionLenienceTicks;
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int BufferTicks { get; set; } = Defaults.BufferTicks;

    [ExportGroup("Sprint (Dodge held through the recovery)")]
    [Export(PropertyHint.Range, "0.5,30,0.1,suffix:m/s")] public float SprintSpeed { get; set; } = Defaults.SprintSpeed;
    [Export(PropertyHint.Range, "1,200,1,suffix:m/s²")] public float SprintAcceleration { get; set; } = Defaults.SprintAcceleration;

    public DodgeTuning ToTuning() => new()
    {
        StartupTicks = StartupTicks,
        InvulnerableTicks = InvulnerableTicks,
        RecoveryTicks = RecoveryTicks,
        Distance = Distance,
        DirectionLenienceTicks = DirectionLenienceTicks,
        BufferTicks = BufferTicks,
        SprintSpeed = SprintSpeed,
        SprintAcceleration = SprintAcceleration,
    };
}
