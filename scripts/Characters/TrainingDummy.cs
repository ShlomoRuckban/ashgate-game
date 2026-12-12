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
/// pause it). Landed hits lower its <see cref="Health"/>, shown over it; at
/// 0 it refills after a while on the same clock instead of dying.
/// </summary>
public partial class TrainingDummy : Node3D, IHittable
{
    [Export(PropertyHint.Range, "0,120,1,suffix:ticks")] public int FlinchTicks { get; set; } = 12;

    [Export(PropertyHint.Range, "1,100000,1")] public int MaxHp { get; set; } = 500;

    /// <summary>Dummy ticks it stays at 0 HP before refilling.</summary>
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int HpRefillTicks { get; set; } = 90;

    private TargetStateMachine _state = new(new TargetTuning());

    public TargetStateMachine State => _state;

    public TargetHealth Health { get; private set; } = new(new HealthTuning());

    private Label3D? _hpLabel;

    public bool IsInvulnerable => false;

    public bool GodMode => false;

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
        Health = new TargetHealth(new HealthTuning { MaxHp = MaxHp, RefillTicks = HpRefillTicks }.Sanitized(out var hpProblems));
        foreach (var p in hpProblems) GD.PushWarning($"[dummy] {Name}: {p}");
        _hpLabel = GetNodeOrNull<Label3D>("HpLabel");
    }

    public override void _PhysicsProcess(double delta)
    {
        var tick = _state.Tick;
        _state.Step();
        if (_state.Tick != tick) Health.Step();
    }

    public override void _Process(double delta)
    {
        if (_hpLabel is not null) _hpLabel.Text = HpText(Health);
    }

    /// <summary>The text over the dummy (placeholder, see PROVENANCE.md).</summary>
    public static string HpText(TargetHealth health) => $"HP {health.Hp} / {health.MaxHp}";

    public void ApplyHit(HitEvent hit)
    {
        if (hit.Outcome == HitOutcome.Hit)
        {
            HitsTaken++;
            DamageTaken += hit.Damage;
            Health.TakeDamage(hit.Damage);
        }
        LastHit = hit;
        LastHitOwnTick = _state.Tick;
        _state.TakeHit(hit.Outcome);
        HitReceived?.Invoke(hit);
    }
}
