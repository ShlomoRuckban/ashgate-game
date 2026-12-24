using Ashgate.Characters;
using Ashgate.Combat.Combo;
using Ashgate.Combat.Damage;
using Ashgate.Controls;
using Ashgate.World;
using Godot;

namespace Ashgate.Hits;

/// <summary>
/// The player's combo: feeds every resolved hit event from the
/// <see cref="HitPipeline"/> into an engine-free <see cref="ComboCounter"/>
/// owned by the player, timed on the player's gameplay tick
/// (<see cref="PlayerInput.Clock"/>), so hit-stop pauses the timeout.
/// <see cref="Max"/> is the run's max combo.
/// </summary>
public partial class ComboTracker : Node
{
    /// <summary>Group every combo tracker is in, so a dungeon run can reset each player's combo when it starts.</summary>
    public const string Group = "combo_trackers";

    [Export] public NodePath PlayerPath { get; set; } = "../Player";

    [Export] public NodePath PlayerInputPath { get; set; } = "../PlayerInput";

    /// <summary>Player ticks without a landed hit before the combo resets.</summary>
    [Export(PropertyHint.Range, "1,1200,1,suffix:ticks")] public int TimeoutTicks { get; set; } = 120;

    private PlayerInput? _input;
    private HitPipeline? _pipeline;

    private ComboCounter _counter = new(0, new ComboTuning());

    /// <summary>The counter, owned by the player's entity id as it is now (a body that takes over an id keeps its combo).</summary>
    public ComboCounter Counter
    {
        get
        {
            if (_player is { } p && p.EntityId != 0 && p.EntityId != _counter.OwnerId) _counter.UseOwner(p.EntityId);
            return _counter;
        }
    }

    public int Count => Counter.Count;

    public int Max => Counter.Max;

    /// <summary>The player's gameplay tick the combo is timed on (0 without a <see cref="PlayerInput"/>).</summary>
    public long PlayerTick => _input?.Clock.Tick ?? 0;

    public override void _EnterTree()
    {
        AddToGroup(Group);
        _pipeline = HitPipeline.Instance;
        if (_pipeline is not null) _pipeline.HitResolved += OnHit;
        if (_player is not null) _player.Died += Counter.EndCombo;
    }

    // HitPipeline is an autoload: a subscriber that leaves the tree must let go, or it stays referenced.
    public override void _ExitTree()
    {
        if (_pipeline is not null) _pipeline.HitResolved -= OnHit;
        _pipeline = null;
        if (_player is not null) _player.Died -= Counter.EndCombo;
    }

    public override void _Ready()
    {
        var tuning = new ComboTuning { TimeoutTicks = TimeoutTicks }.Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[combo] {Name}: {p}");
        _input = GetNodeOrNull<PlayerInput>(PlayerInputPath);
        var player = GetNodeOrNull(PlayerPath);
        if (_input is null || player is null)
            GD.PushError($"[combo] {Name}: no player at '{PlayerPath}' or no PlayerInput at '{PlayerInputPath}'; the combo won't count");
        if (_pipeline is null) GD.PushError($"[combo] {Name}: no HitPipeline autoload; the combo won't count");
        // Id 0 is no entity, so a counter without a player never counts.
        _counter = new ComboCounter(player is null ? 0 : Entities.Of(player), tuning);
        // Dying ends the current combo; the max is kept.
        _player = player as PlayerController;
        if (_player is not null) _player.Died += Counter.EndCombo;
    }

    private PlayerController? _player;

    public override void _PhysicsProcess(double delta) => Counter.Advance(PlayerTick);

    private void OnHit(HitEvent hit) => Counter.Register(hit, PlayerTick);
}
