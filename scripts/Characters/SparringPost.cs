using System;
using System.Collections.Generic;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Hits;
using Ashgate.Telegraphs;
using Ashgate.World;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// A test-room post that swings at its front (-Z) on a cycle (<see cref="SparringCycle"/>): each swing is a
/// red or orange rectangular telegraph zone (<see cref="TelegraphZoneNode"/>) that warns for the swing's lead
/// and hits whoever it contains on its active ticks. Orange swings break guards. Its own clock is
/// its <see cref="TargetStateMachine"/> (one tick per physics tick, paused
/// while frozen); while <see cref="TargetState.Staggered"/> it doesn't swing
/// and leans back with its arm dropped. A perfect guard against its swing
/// staggers it. A landed swing freezes, flinches and pushes back the player by its
/// hit reaction data. On the enemies' team. A stand-in for enemies.
/// </summary>
public partial class SparringPost : Node3D
{
    private bool _cycleEnabled = true;

    /// <summary>
    /// Runs the swing cycle. Switching it either way cancels a live swing and
    /// restarts with a full rest, so a zone never comes back mid-warning.
    /// </summary>
    [Export]
    public bool CycleEnabled
    {
        get => _cycleEnabled;
        set
        {
            if (_cycleEnabled == value) return;
            _cycleEnabled = value;
            _zone?.Cancel();
            _cycle.Restart();
            if (IsNodeReady()) UpdateVisuals();
        }
    }

    /// <summary>The data minimum lead time; raised to <see cref="SparringTuning.MinLeadTicksFloor"/> (0.4 s) if lower.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int MinLeadTicks { get; set; } = SparringTuning.MinLeadTicksFloor;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RestTicks { get; set; } = 60;

    /// <summary>Swing order, repeated: R = red, O = orange (guard-breaking).</summary>
    [Export] public string Pattern { get; set; } = "RO";

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RedLeadTicks { get; set; } = 36;

    /// <summary>Raised to <see cref="TelegraphZone.MinOrangeLeadTicks"/> if lower.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int OrangeLeadTicks { get; set; } = 48;

    [Export(PropertyHint.Range, "1,120,1,suffix:ticks")] public int ActiveTicks { get; set; } = 6;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RecoveryTicks { get; set; } = 30;

    [Export(PropertyHint.Range, "0,1000,1")] public int RedDamage { get; set; } = 10;

    [Export(PropertyHint.Range, "0,1000,1")] public int OrangeDamage { get; set; } = 20;

    /// <summary>
    /// The attack id is this plus the damage (<c>sparring_red_10</c>), so posts with other damage get their own id.
    /// A post with the same damage but another hit reaction needs its own prefix: one id is one set of attack data.
    /// </summary>
    [Export] public string RedAttackPrefix { get; set; } = "sparring_red";

    [Export] public string OrangeAttackPrefix { get; set; } = "sparring_orange";

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int StaggerTicks { get; set; } = 90;

    /// <summary>The zone's width across the post's front, in metres.</summary>
    [Export(PropertyHint.Range, "0.1,10,0.01,suffix:m")] public float ZoneWidth { get; set; } = 1.6f;

    /// <summary>The zone's length forward from its near edge, in metres.</summary>
    [Export(PropertyHint.Range, "0.1,10,0.01,suffix:m")] public float ZoneLength { get; set; } = 1.4f;

    /// <summary>How far in front of the post's centre the zone starts, in metres.</summary>
    [Export(PropertyHint.Range, "0,10,0.01,suffix:m")] public float ZoneNearEdge { get; set; } = 0.3f;

    /// <summary>How high above the floor the zone reaches (<see cref="ZoneShape.Height"/>).</summary>
    [Export(PropertyHint.Range, "2,20,0.1,suffix:m")] public float ZoneHeight { get; set; } = ZoneShape.DefaultHeight;

    /// <summary>World ticks a landed red swing freezes the player (<see cref="HitReaction"/>).</summary>
    [ExportGroup("Hit reaction")]
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int RedHitStopTicks { get; set; } = 8;

    /// <summary>How far a landed red swing pushes the player away from the post.</summary>
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float RedKnockbackDistance { get; set; } = 0.6f;

    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int RedKnockbackTicks { get; set; } = 8;

    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int OrangeHitStopTicks { get; set; } = 10;

    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float OrangeKnockbackDistance { get; set; } = 1.0f;

    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int OrangeKnockbackTicks { get; set; } = 10;

    private const float ArmSwingDegrees = 70f;
    private const float StaggerLeanDegrees = 14f;
    private const float StaggerWobbleDegrees = 4f;
    private const float StaggerArmDropDegrees = -65f;

    private TargetStateMachine _state = new(new TargetTuning());
    private SparringCycle _cycle = new(new SparringTuning());
    private TelegraphZoneNode? _zone;
    private Node3D? _upper;
    private Node3D? _arm;

    public TargetStateMachine State => _state;

    public SparringCycle Cycle => _cycle;

    /// <summary>The post's telegraph zone: one node, restarted for every swing.</summary>
    public TelegraphZoneNode? Zone => _zone;

    /// <summary>The zone's footprint in the post's frame: a rectangle in front of it.</summary>
    public ZoneShape ZoneShape => ZoneShape.Rectangle(ZoneWidth, ZoneLength) with
    {
        Offset = new System.Numerics.Vector2(0f, ZoneNearEdge),
        Height = ZoneHeight,
    };

    public string RedAttackId => $"{RedAttackPrefix}_{RedDamage}";

    public string OrangeAttackId => $"{OrangeAttackPrefix}_{OrangeDamage}";

    public string AttackIdFor(WarningColour colour) => colour == WarningColour.Orange ? OrangeAttackId : RedAttackId;

    /// <summary>Column and arm; leans back while staggered.</summary>
    public Node3D? Upper => _upper;

    public Node3D? Arm => _arm;

    /// <summary>Swings whose active frames started.</summary>
    public int SwingsStarted { get; private set; }

    /// <summary>Raised on the tick a swing's active frames start, after its zone's activation opened.</summary>
    public event Action<SparringSwing>? SwingStarted;

    public override void _Ready()
    {
        var tuning = new SparringTuning
        {
            MinLeadTicks = MinLeadTicks,
            RestTicks = RestTicks,
            Swings = ParsePattern(),
        }.Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[sparring] {Name}: {p}");
        _cycle = new SparringCycle(tuning);

        var targetTuning = new TargetTuning { StaggerTicks = StaggerTicks }.Sanitized(out var targetProblems);
        foreach (var p in targetProblems) GD.PushWarning($"[sparring] {Name}: {p}");
        _state = new TargetStateMachine(targetTuning);

        _zone = new TelegraphZoneNode { Name = "Zone" };
        AddChild(_zone);
        _upper = GetNodeOrNull<Node3D>("Upper");
        _arm = GetNodeOrNull<Node3D>("Upper/Arm");
        UpdateVisuals();
    }

    public override void _EnterTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved += OnHitResolved;
    }

    public override void _ExitTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= OnHitResolved;
    }

    /// <summary>Perfect guards come from the resolver's events, never from what the client saw.</summary>
    private void OnHitResolved(HitEvent hit)
    {
        if (hit.AttackerId == Entities.Of(this) && hit.Outcome == HitOutcome.PerfectGuard) Stagger();
    }

    /// <summary>
    /// Staggers the post for its stagger ticks: the swing being warned or
    /// swung (or else the next one) is skipped. A resolved perfect guard against
    /// one of its swings calls this (scenarios may too). A stagger while staggered only restarts it.
    /// </summary>
    public void Stagger()
    {
        var wasStaggered = _state.State == TargetState.Staggered;
        _state.Stagger();
        if (_state.State != TargetState.Staggered || wasStaggered) return;
        _cycle.SkipSwing();
        _zone?.Cancel();
        UpdateVisuals();
    }

    public override void _PhysicsProcess(double delta)
    {
        var before = _state.Tick;
        _state.Step();
        if (_state.Tick == before)
        {
            // Frozen: the zone's lead waits for the post's clock, its active ticks don't.
            _zone?.Step(casterTicked: false);
            return;
        }

        if (CycleEnabled && _state.State != TargetState.Staggered)
        {
            var phaseBefore = _cycle.Phase;
            var swingStarts = _cycle.Step();
            if (_cycle.Phase == SparringPhase.Warning && phaseBefore != SparringPhase.Warning) StartZone(_cycle.Swing);
            else _zone?.Step();
            if (swingStarts)
            {
                var swing = _cycle.Swing;
                if (_zone is not { IsLive: true })
                    GD.PushError($"[sparring] {Name}: the {swing.Colour} swing started but its zone isn't live");
                SwingsStarted++;
                SwingStarted?.Invoke(swing);
            }
        }
        else
        {
            _zone?.Step();
        }
        UpdateVisuals();
    }

    /// <summary>Starts the swing's zone on the first tick of its warning, so the zone's lead is the swing's.</summary>
    private void StartZone(SparringSwing swing)
    {
        var data = new TelegraphZone(ZoneShape, swing.Colour, swing.LeadTicks, swing.ActiveTicks);
        var damage = swing.Colour == WarningColour.Orange ? OrangeDamage : RedDamage;
        var reaction = swing.Colour == WarningColour.Orange
            ? new HitReaction(OrangeHitStopTicks, OrangeKnockbackDistance, OrangeKnockbackTicks)
            : new HitReaction(RedHitStopTicks, RedKnockbackDistance, RedKnockbackTicks);
        var spec = new AttackSpec(AttackIdFor(swing.Colour), damage, swing.GuardBreak, reaction);
        _zone?.Start(data, spec, this, Team.Enemies);
    }

    private List<SparringSwing> ParsePattern()
    {
        var swings = new List<SparringSwing>();
        foreach (var c in Pattern ?? "")
        {
            switch (char.ToUpperInvariant(c))
            {
                case 'R': swings.Add(new SparringSwing(WarningColour.Red, ZoneLead(WarningColour.Red, RedLeadTicks), ActiveTicks, RecoveryTicks)); break;
                case 'O': swings.Add(new SparringSwing(WarningColour.Orange, ZoneLead(WarningColour.Orange, OrangeLeadTicks), ActiveTicks, RecoveryTicks)); break;
                case ' ' or ',': break;
                default: GD.PushWarning($"[sparring] {Name}: unknown swing '{c}' in pattern '{Pattern}' (use R or O); skipped"); break;
            }
        }
        return swings;
    }

    /// <summary>A lead below the zone minimum for its colour is raised here, so the swing's warning and its zone's agree.</summary>
    private int ZoneLead(WarningColour colour, int lead)
    {
        var min = TelegraphZone.MinLeadTicks(colour);
        if (lead >= min) return lead;
        GD.PushWarning($"[sparring] {Name}: {colour} lead {lead} ticks is below the zone minimum {min}; raised to {min}");
        return min;
    }

    private void UpdateVisuals()
    {
        var staggered = _state.State == TargetState.Staggered;
        if (_upper is not null) _upper.Rotation = new Vector3(staggered ? Mathf.DegToRad(StaggerLean()) : 0f, 0, 0);
        if (_arm is not null)
            _arm.Rotation = staggered
                ? new Vector3(Mathf.DegToRad(StaggerArmDropDegrees), 0, 0)
                : new Vector3(0, Mathf.DegToRad(ArmAngle()), 0);
    }

    /// <summary>Leaning back (away from its front) with a slow wobble, counted on the post's own ticks.</summary>
    private float StaggerLean() =>
        StaggerLeanDegrees + StaggerWobbleDegrees * Mathf.Sin(_state.StateTicksLeft * 0.35f);

    /// <summary>0 when the warning starts, 1 from the first active tick.</summary>
    private float Progress()
    {
        if (_cycle.Phase != SparringPhase.Warning) return 1f;
        var lead = Math.Max(1, _cycle.Swing.LeadTicks);
        return 1f - (float)_cycle.PhaseTicksLeft / lead;
    }

    /// <summary>Placeholder motion: winds up over the warning, sweeps across during the active ticks.</summary>
    private float ArmAngle()
    {
        if (!CycleEnabled) return 0f;
        return _cycle.Phase switch
        {
            SparringPhase.Warning => ArmSwingDegrees * Progress(),
            SparringPhase.Active => Mathf.Lerp(ArmSwingDegrees, -ArmSwingDegrees,
                1f - (float)(_cycle.PhaseTicksLeft - 1) / Math.Max(1, _cycle.Swing.ActiveTicks)),
            _ => 0f,
        };
    }
}
