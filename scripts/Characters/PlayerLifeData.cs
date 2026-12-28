using Ashgate.Combat.Players;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The player's HP and revive numbers, as a text resource (<c>config/player_life.tres</c>), editable in the inspector.
/// Ticks are world ticks (60 per second; hit-stop doesn't pause them). Mirrors <see cref="PlayerLifeTuning"/>, which holds the rules
/// and the validation.
/// </summary>
public partial class PlayerLifeData : Resource
{
    public const string Path = "res://config/player_life.tres";

    private static readonly PlayerLifeTuning Defaults = new();

    // Kept for the session: a loaded file owned by its C# wrapper alone is freed by its finalizer on the GC's thread (see SceneCache).
    private static PlayerLifeData? _kept;

    /// <summary>The tuning from <see cref="Path"/> (the town server's party frame HP); a missing file gives the defaults with a warning.</summary>
    public static PlayerLifeTuning Load(string tag)
    {
        var data = ResourceLoader.Exists(Path) ? ResourceLoader.Load<PlayerLifeData>(Path) : null;
        if (data is null) GD.PushWarning($"{tag} {Path} is missing; using the default player life numbers");
        else _kept = data;
        return data?.ToTuning() ?? new PlayerLifeTuning();
    }

    [Export(PropertyHint.Range, "1,100000,1")] public int MaxHp { get; set; } = Defaults.MaxHp;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int ReviveInvulnerableTicks { get; set; } = Defaults.ReviveInvulnerableTicks;
    [Export(PropertyHint.Range, "0,99,1")] public int RevivesPerRun { get; set; } = Defaults.RevivesPerRun;
    [Export] public bool RefillOnBossRoom { get; set; } = Defaults.RefillOnBossRoom;

    public PlayerLifeTuning ToTuning() => new()
    {
        MaxHp = MaxHp,
        ReviveInvulnerableTicks = ReviveInvulnerableTicks,
        RevivesPerRun = RevivesPerRun,
        RefillOnBossRoom = RefillOnBossRoom,
    };
}
