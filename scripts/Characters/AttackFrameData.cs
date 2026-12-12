using Ashgate.Combat.Attacks;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Frame data of one basic attack as a text resource (a sub-resource of
/// <see cref="AttackChainData"/>). Ticks are physics ticks (60 per second),
/// counted from the attack's first tick (0). A window whose end is below its
/// start is empty. Mirrors <see cref="AttackData"/>, which holds the rules and
/// the validation.
/// </summary>
public partial class AttackFrameData : Resource
{
    private static readonly AttackData Defaults = new();

    /// <summary>Name for logs and the debug overlay, for example "L1".</summary>
    [Export] public string Id { get; set; } = Defaults.Id;

    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int StartupTicks { get; set; } = Defaults.StartupTicks;
    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int ActiveTicks { get; set; } = Defaults.ActiveTicks;
    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int RecoveryTicks { get; set; } = Defaults.RecoveryTicks;

    [ExportGroup("Windows")]
    [Export(PropertyHint.Range, "0,240,1,suffix:tick")] public int ChainWindowStart { get; set; } = Defaults.ChainWindow.Start;
    [Export(PropertyHint.Range, "-1,240,1,suffix:tick")] public int ChainWindowEnd { get; set; } = Defaults.ChainWindow.End;
    [Export(PropertyHint.Range, "0,240,1,suffix:tick")] public int CancelWindowStart { get; set; } = Defaults.CancelWindow.Start;
    [Export(PropertyHint.Range, "-1,240,1,suffix:tick")] public int CancelWindowEnd { get; set; } = Defaults.CancelWindow.End;

    /// <summary>What may cut the attack short inside the cancel window (<see cref="AttackCancels"/>).</summary>
    [Export(PropertyHint.Flags, "Dodge,Launcher,Guard,DownAttack,Slam")] public int CancelledBy { get; set; } = (int)Defaults.CancelledBy;

    [ExportGroup("Hit")]
    [Export(PropertyHint.Range, "0,1000,1")] public int Damage { get; set; } = Defaults.Damage;

    /// <summary>Hitbox centre in body space: X right, Y up, -Z forward.</summary>
    [Export(PropertyHint.None, "suffix:m")] public Vector3 HitboxOffset { get; set; } = ToGodot(Defaults.HitboxOffset);

    /// <summary>Hitbox size (full extents).</summary>
    [Export(PropertyHint.None, "suffix:m")] public Vector3 HitboxSize { get; set; } = ToGodot(Defaults.HitboxSize);

    /// <summary>World ticks a landed hit freezes the attacker and the target.</summary>
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int HitStopTicks { get; set; } = Defaults.HitStopTicks;

    /// <summary>How far a landed hit pushes the target away from the attacker.</summary>
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float KnockbackDistance { get; set; } = Defaults.KnockbackDistance;

    /// <summary>Ticks of the target's clock the push takes, after the hit-stop.</summary>
    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int KnockbackTicks { get; set; } = Defaults.KnockbackTicks;

    [ExportGroup("Movement")]
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float LungeDistance { get; set; } = Defaults.LungeDistance;
    [Export(PropertyHint.Range, "0,1,0.05")] public float MoveSpeedFactor { get; set; } = Defaults.MoveSpeedFactor;
    [Export(PropertyHint.Range, "0,1,0.05")] public float TurnSpeedFactor { get; set; } = Defaults.TurnSpeedFactor;

    public AttackData ToData() => new()
    {
        Id = Id,
        StartupTicks = StartupTicks,
        ActiveTicks = ActiveTicks,
        RecoveryTicks = RecoveryTicks,
        ChainWindow = new TickWindow(ChainWindowStart, ChainWindowEnd),
        CancelWindow = new TickWindow(CancelWindowStart, CancelWindowEnd),
        CancelledBy = (AttackCancels)CancelledBy,
        Damage = Damage,
        HitboxOffset = new System.Numerics.Vector3(HitboxOffset.X, HitboxOffset.Y, HitboxOffset.Z),
        HitboxSize = new System.Numerics.Vector3(HitboxSize.X, HitboxSize.Y, HitboxSize.Z),
        HitStopTicks = HitStopTicks,
        KnockbackDistance = KnockbackDistance,
        KnockbackTicks = KnockbackTicks,
        LungeDistance = LungeDistance,
        MoveSpeedFactor = MoveSpeedFactor,
        TurnSpeedFactor = TurnSpeedFactor,
    };

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
