using Ashgate.Combat.Timing;
using Godot;

namespace Ashgate.Hits;

/// <summary>
/// The freeze budget as a text resource (<c>config/freeze_budget.tres</c>): how many world ticks hits a
/// character receives may keep it frozen per window. Mirrors <see cref="FreezeBudget"/>, which holds the validation.
/// </summary>
public partial class FreezeBudgetData : Resource
{
    private static readonly FreezeBudget Defaults = new();

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int FrozenTicks { get; set; } = Defaults.FrozenTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int WindowTicks { get; set; } = Defaults.WindowTicks;

    public FreezeBudget ToBudget() => new() { FrozenTicks = FrozenTicks, WindowTicks = WindowTicks };
}
