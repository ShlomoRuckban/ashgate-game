using System;
using System.Collections.Generic;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// A test-room post that swings a frontal <see cref="Hitbox"/> (-Z) on a cycle,
/// with a red or orange floor marker over the hit area before each swing
/// (<see cref="SparringCycle"/>). Orange swings break guards. Its own clock is
/// its <see cref="TargetStateMachine"/> (one tick per physics tick, paused
/// while frozen); while <see cref="TargetState.Staggered"/> it doesn't swing.
/// A stand-in for enemies until M4.
/// </summary>
public partial class SparringPost : Node3D
{
    /// <summary>Runs the swing cycle. Off: no marker and no swings (scenarios that need a quiet room).</summary>
    [Export] public bool CycleEnabled { get; set; } = true;

    /// <summary>The data minimum lead time; raised to <see cref="SparringTuning.MinLeadTicksFloor"/> (0.4 s) if lower.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int MinLeadTicks { get; set; } = SparringTuning.MinLeadTicksFloor;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RestTicks { get; set; } = 60;

    /// <summary>Swing order, repeated: R = red, O = orange (guard-breaking).</summary>
    [Export] public string Pattern { get; set; } = "RO";

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RedLeadTicks { get; set; } = 36;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int OrangeLeadTicks { get; set; } = 48;

    [Export(PropertyHint.Range, "1,120,1,suffix:ticks")] public int ActiveTicks { get; set; } = 6;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RecoveryTicks { get; set; } = 30;

    [Export(PropertyHint.Range, "0,1000,1")] public int RedDamage { get; set; } = 10;

    [Export(PropertyHint.Range, "0,1000,1")] public int OrangeDamage { get; set; } = 20;

    /// <summary>One id = one set of attack data (M3.1a): changing a damage needs a new id.</summary>
    [Export] public string RedAttackId { get; set; } = "sparring_red";

    [Export] public string OrangeAttackId { get; set; } = "sparring_orange";

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int StaggerTicks { get; set; } = 90;

    /// <summary>The swing's hit box, also the marker's footprint.</summary>
    [Export] public Vector3 HitSize { get; set; } = new(1.6f, 1.8f, 1.4f);

    /// <summary>Bottom centre of the hit box; -Z is the post's front.</summary>
    [Export] public Vector3 HitOffset { get; set; } = new(0, 0, -1.0f);

    private static readonly Color RedColour = new(1f, 0.08f, 0.04f);
    private static readonly Color OrangeColour = new(1f, 0.32f, 0f);
    private const float ArmSwingDegrees = 70f;

    private TargetStateMachine _state = new(new TargetTuning());
    private SparringCycle _cycle = new(new SparringTuning());
    private Hitbox? _redHitbox;
    private Hitbox? _orangeHitbox;
    private MeshInstance3D? _redMarker;
    private MeshInstance3D? _orangeMarker;
    private Node3D? _arm;

    public TargetStateMachine State => _state;

    public SparringCycle Cycle => _cycle;

    public Hitbox? RedHitbox => _redHitbox;

    public Hitbox? OrangeHitbox => _orangeHitbox;

    public MeshInstance3D? RedMarker => _redMarker;

    public MeshInstance3D? OrangeMarker => _orangeMarker;

    /// <summary>Swings whose active frames started.</summary>
    public int SwingsStarted { get; private set; }

    /// <summary>Raised on the tick a swing's active frames start, after its hitbox was activated.</summary>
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

        _redHitbox = AddHitbox("RedHitbox", RedAttackId, RedDamage, guardBreak: false);
        _orangeHitbox = AddHitbox("OrangeHitbox", OrangeAttackId, OrangeDamage, guardBreak: true);
        _redMarker = AddMarker("RedMarker", RedColour, edge: 0.05f, stripePeriod: 0f);
        _orangeMarker = AddMarker("OrangeMarker", OrangeColour, edge: 0.14f, stripePeriod: 0.35f);
        _arm = GetNodeOrNull<Node3D>("Arm");
    }

    /// <summary>
    /// Staggers the post for its stagger ticks: the swing being warned or
    /// swung (or else the next one) is skipped. Perfect guard (M3.5b) will call
    /// this; until then only scenarios do. A stagger while staggered only restarts it.
    /// </summary>
    public void Stagger()
    {
        var wasStaggered = _state.State == TargetState.Staggered;
        _state.Stagger();
        if (_state.State != TargetState.Staggered || wasStaggered) return;
        _cycle.SkipSwing();
        _redHitbox?.Cancel();
        _orangeHitbox?.Cancel();
        UpdateVisuals();
    }

    public override void _PhysicsProcess(double delta)
    {
        var before = _state.Tick;
        _state.Step();
        if (_state.Tick == before) return;

        if (CycleEnabled && _state.State != TargetState.Staggered && _cycle.Step())
        {
            var swing = _cycle.Swing;
            HitboxFor(swing)?.Activate(swing.ActiveTicks);
            SwingsStarted++;
            SwingStarted?.Invoke(swing);
        }
        // Before Hitbox.PhysicsPriority, so a swing activated this tick queries this tick.
        _redHitbox?.Step();
        _orangeHitbox?.Step();
        UpdateVisuals();
    }

    public Hitbox? HitboxFor(SparringSwing swing) => swing.Colour == WarningColour.Orange ? _orangeHitbox : _redHitbox;

    /// <summary>The marker currently up, or null.</summary>
    public MeshInstance3D? ShownMarker =>
        _redMarker is { Visible: true } ? _redMarker : _orangeMarker is { Visible: true } ? _orangeMarker : null;

    private List<SparringSwing> ParsePattern()
    {
        var swings = new List<SparringSwing>();
        foreach (var c in Pattern ?? "")
        {
            switch (char.ToUpperInvariant(c))
            {
                case 'R': swings.Add(new SparringSwing(WarningColour.Red, RedLeadTicks, ActiveTicks, RecoveryTicks)); break;
                case 'O': swings.Add(new SparringSwing(WarningColour.Orange, OrangeLeadTicks, ActiveTicks, RecoveryTicks)); break;
                case ' ' or ',': break;
                default: GD.PushWarning($"[sparring] {Name}: unknown swing '{c}' in pattern '{Pattern}' (use R or O); skipped"); break;
            }
        }
        return swings;
    }

    private Hitbox AddHitbox(string name, string attackId, int damage, bool guardBreak)
    {
        var hitbox = new Hitbox
        {
            Name = name, AttackId = attackId, Damage = damage, GuardBreak = guardBreak,
            Size = HitSize, Offset = HitOffset, Attacker = this,
        };
        AddChild(hitbox);
        return hitbox;
    }

    private MeshInstance3D AddMarker(string name, Color colour, float edge, float stripePeriod)
    {
        var size = new Vector2(HitSize.X, HitSize.Z);
        var material = new ShaderMaterial { Shader = MarkerShader };
        material.SetShaderParameter("colour", colour);
        material.SetShaderParameter("size", size);
        material.SetShaderParameter("edge", edge);
        material.SetShaderParameter("stripe_period", stripePeriod);
        var marker = new MeshInstance3D
        {
            Name = name,
            Mesh = new PlaneMesh { Size = size },
            Position = new Vector3(HitOffset.X, 0.03f, HitOffset.Z),
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        };
        AddChild(marker);
        return marker;
    }

    private void UpdateVisuals()
    {
        var shown = CycleEnabled && _state.State != TargetState.Staggered && _cycle.MarkerShown;
        var orange = _cycle.Swing.Colour == WarningColour.Orange;
        var marker = orange ? _orangeMarker : _redMarker;
        if (_redMarker is not null) _redMarker.Visible = shown && !orange;
        if (_orangeMarker is not null) _orangeMarker.Visible = shown && orange;
        if (shown && marker?.MaterialOverride is ShaderMaterial m) m.SetShaderParameter("progress", Progress());
        if (_arm is not null) _arm.Rotation = new Vector3(0, Mathf.DegToRad(ArmAngle()), 0);
    }

    /// <summary>0 when the marker comes up, 1 from the first active tick.</summary>
    private float Progress()
    {
        if (_cycle.Phase != SparringPhase.Warning) return 1f;
        var lead = Math.Max(1, _cycle.Swing.LeadTicks);
        return 1f - (float)_cycle.PhaseTicksLeft / lead;
    }

    /// <summary>Placeholder motion: winds up over the warning, sweeps across during the active ticks.</summary>
    private float ArmAngle()
    {
        if (!CycleEnabled || _state.State == TargetState.Staggered) return 0f;
        return _cycle.Phase switch
        {
            SparringPhase.Warning => ArmSwingDegrees * Progress(),
            SparringPhase.Active => Mathf.Lerp(ArmSwingDegrees, -ArmSwingDegrees,
                1f - (float)(_cycle.PhaseTicksLeft - 1) / Math.Max(1, _cycle.Swing.ActiveTicks)),
            _ => 0f,
        };
    }

    // Unlit, with an HDR colour so the environment's glow picks it up. Red: solid fill, thin edge.
    // Orange: diagonal stripes, thick edge, so the two differ by more than colour.
    private static readonly Shader MarkerShader = new()
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;

            uniform vec3 colour : source_color = vec3(1.0, 0.1, 0.05);
            uniform vec2 size = vec2(1.0, 1.0);
            uniform float edge = 0.05;
            uniform float stripe_period = 0.0;
            uniform float energy = 2.0;
            uniform float progress = 0.0;

            void fragment() {
                vec2 metres = min(UV, 1.0 - UV) * size;
                float border = step(min(metres.x, metres.y), edge);
                float fill = 0.18 + 0.27 * progress;
                if (stripe_period > 0.0) {
                    float along = (UV.x * size.x + UV.y * size.y) / stripe_period;
                    fill *= 1.6 * step(0.5, fract(along));
                }
                ALBEDO = colour * energy;
                ALPHA = clamp(max(border * (0.7 + 0.3 * progress), fill), 0.0, 1.0);
            }
            """,
    };
}
