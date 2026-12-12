using System;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The training dummy: a <see cref="Hurtbox"/> target driven by the engine-free
/// <see cref="TargetStateMachine"/>, stepped once per physics tick on the
/// dummy's own clock (<see cref="TargetStateMachine.Tick"/>; hit-stop can
/// pause it). It only counts hits; HP comes later.
/// </summary>
public partial class TrainingDummy : Node3D, IHittable
{
    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int FlinchTicks { get; set; } = 12;

    private TargetStateMachine _state = new(new TargetTuning());

    public TargetStateMachine State => _state;

    public bool IsInvulnerable => false;

    public bool GodMode => false;

    public Team Team => Team.Enemies;

    public int HitsTaken { get; private set; }

    public int DamageTaken { get; private set; }

    public HitEvent? LastHit { get; private set; }

    /// <summary>The dummy's own tick when <see cref="LastHit"/> was applied.</summary>
    public long LastHitOwnTick { get; private set; } = -1;

    /// <summary>Raised for every resolved hit on this dummy.</summary>
    public event Action<HitEvent>? HitReceived;

    public override void _Ready()
    {
        var tuning = new TargetTuning { FlinchTicks = FlinchTicks }.Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[dummy] {Name}: {p}");
        _state = new TargetStateMachine(tuning);
    }

    public override void _PhysicsProcess(double delta) => _state.Step();

    public void ApplyHit(HitEvent hit)
    {
        if (hit.Outcome == HitOutcome.Hit)
        {
            HitsTaken++;
            DamageTaken += hit.Damage;
        }
        LastHit = hit;
        LastHitOwnTick = _state.Tick;
        _state.TakeHit(hit.Outcome);
        HitReceived?.Invoke(hit);
    }
}
