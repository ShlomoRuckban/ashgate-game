using Ashgate.Combat.Movement;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// How the player reacts to landed enemy hits, as a text resource (<c>config/player_reactions.tres</c>),
/// editable in the inspector. Ticks are the player's gameplay ticks (60 per second). Mirrors
/// <see cref="ReactionTuning"/>, which holds the rules and the validation.
/// </summary>
public partial class ReactionData : Resource
{
    private static readonly ReactionTuning Defaults = new();

    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int FlinchTicks { get; set; } = Defaults.FlinchTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int KnockdownTicks { get; set; } = Defaults.KnockdownTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int GetUpTicks { get; set; } = Defaults.GetUpTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int GetUpInvulnerableTicks { get; set; } = Defaults.GetUpInvulnerableTicks;
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int KnockdownGuardTicks { get; set; } = Defaults.KnockdownGuardTicks;

    public ReactionTuning ToTuning() => new()
    {
        FlinchTicks = FlinchTicks,
        KnockdownTicks = KnockdownTicks,
        GetUpTicks = GetUpTicks,
        GetUpInvulnerableTicks = GetUpInvulnerableTicks,
        KnockdownGuardTicks = KnockdownGuardTicks,
    };
}
