using System;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Telegraphs;

/// <summary>
/// Draws one red or orange telegraph zone (<see cref="TelegraphZone"/>) on the floor and, on its active
/// ticks, submits a hit claim for every hurtbox its shape contains (<see cref="PlacedZone.Contains"/>),
/// so what is drawn is what hits. The engine-free <see cref="TelegraphRun"/> owns the timing.
///
/// <see cref="Start"/> begins a zone on the lead's first tick and locks it where it is placed (the node is
/// top level, so it never follows its caster). The owner then calls <see cref="Step"/> once per physics tick,
/// before <see cref="Hitbox.PhysicsPriority"/>, saying whether its own clock advanced; with
/// <see cref="StepsItself"/> the zone steps itself as if its caster always ticked. The activation opens on
/// the first active tick with the caster's locked pose as its guard source, claims are submitted at
/// <see cref="Hitbox.PhysicsPriority"/> (after bodies moved), and the activation ends when the zone ends,
/// is cancelled or leaves the tree.
/// </summary>
public partial class TelegraphZoneNode : Node3D
{
    /// <summary>Steps once per physics tick by itself (zones with no caster clock).</summary>
    [Export] public bool StepsItself { get; set; }

    /// <summary>Red zones: the edge width in metres (thin).</summary>
    [Export(PropertyHint.Range, "0,1,0.01,suffix:m")] public float RedEdge { get; set; } = 0.05f;

    /// <summary>Orange zones: the edge width in metres (thick).</summary>
    [Export(PropertyHint.Range, "0,1,0.01,suffix:m")] public float OrangeEdge { get; set; } = 0.14f;

    /// <summary>Orange zones: the distance between stripes, in metres.</summary>
    [Export(PropertyHint.Range, "0.05,2,0.01,suffix:m")] public float StripePeriod { get; set; } = 0.35f;

    /// <summary>How far above its floor the zone is drawn, so it doesn't flicker into the floor.</summary>
    public const float Lift = 0.03f;

    private static readonly Color RedColour = new(1f, 0.08f, 0.04f);
    private static readonly Color OrangeColour = new(1f, 0.32f, 0f);

    private HitPipeline? _pipeline;
    private MeshInstance3D? _mesh;
    private ShaderMaterial? _material;
    private ulong _attackerId;
    private long _openActivation = -1;
    private long _startTick = -1;
    private bool _claimPending;

    /// <summary>The zone under way (or the last one, once it is done), or null before the first start.</summary>
    public TelegraphRun? Run { get; private set; }

    /// <summary>The attack id its hits use.</summary>
    public string? AttackId { get; private set; }

    public Team Team { get; private set; }

    /// <summary>The zone is up: in its lead or active ticks.</summary>
    public bool IsShown => Run is { Phase: not TelegraphPhase.Done };

    /// <summary>The zone hits on this tick (set by the latest step).</summary>
    public bool IsLive { get; private set; }

    public WarningColour Colour => Run?.Data.Colour ?? WarningColour.Red;

    /// <summary>The fill the material draws now: 0 to 1, 1 from the first active tick.</summary>
    public float DrawnFill => _material?.GetShaderParameter("fill").AsSingle() ?? 0f;

    /// <summary>The open activation, or -1.</summary>
    public long ActivationId => _openActivation;

    /// <summary>Hit claims submitted since this node was made.</summary>
    public int ClaimsSubmitted { get; private set; }

    /// <summary>Raised on the zone's first active tick, after its activation opened.</summary>
    public event Action? Activated;

    public override void _Ready()
    {
        ProcessPhysicsPriority = Hitbox.PhysicsPriority;
        TopLevel = true;
        EnsureMesh();
        UpdateVisual();
    }

    public override void _ExitTree() => Cancel();

    /// <summary>
    /// Begins a zone on this tick, the first of its lead: <paramref name="data"/> is sanitized, the zone is
    /// placed from <paramref name="anchor"/> (default: the caster's pose) on a floor at <paramref name="floorY"/>
    /// (default: the caster's height), and the caster's pose is locked as its guard source. The attack is
    /// registered through <see cref="TelegraphZone.HitSpec"/>, so the colour alone decides the guard break.
    /// Cancels a zone still under way. Returns false (and draws nothing) if the attack can't be registered.
    /// </summary>
    public bool Start(TelegraphZone data, AttackSpec spec, Node3D caster, Team team, BodyPose? anchor = null, float? floorY = null)
    {
        Cancel();
        _pipeline = HitPipeline.Instance;
        if (_pipeline is null)
        {
            GD.PushError($"[zones] {Name}: no HitPipeline autoload; this zone can't hit");
            return false;
        }
        var floor = floorY ?? caster.GlobalPosition.Y;
        var run = new TelegraphRun(data, PoseOf(caster), anchor, floor);
        foreach (var p in run.Problems) GD.PushWarning($"[zones] {Name}: {p}");
        var hitSpec = run.Data.HitSpec(spec, out var specProblems);
        foreach (var p in specProblems) GD.PushWarning($"[zones] {Name}: {p}");
        if (!_pipeline.RegisterAttack(hitSpec)) return false;

        Run = run;
        AttackId = hitSpec.Id;
        Team = team;
        _attackerId = caster.GetInstanceId();
        _startTick = (long)Engine.GetPhysicsFrames();
        TopLevel = true;
        var zone = run.Zone;
        GlobalTransform = new Transform3D(new Basis(Vector3.Up, zone.Yaw), new Vector3(zone.Origin.X, zone.FloorY + Lift, zone.Origin.Y));
        EnsureMesh();
        ApplyShape(run.Data);
        UpdateVisual();
        return true;
    }

    /// <summary>
    /// One physics tick of the zone. <paramref name="casterTicked"/> is false while the caster's clock is paused
    /// (hit-stop), which holds the lead and the fill; the active ticks count every physics tick.
    /// </summary>
    public void Step(bool casterTicked = true)
    {
        if (Run is not { Phase: not TelegraphPhase.Done } run) return;
        var tick = (long)Engine.GetPhysicsFrames();
        // The creating tick is already the lead's first tick.
        if (tick == _startTick) return;
        if (run.Step(tick, casterTicked))
        {
            if (run.Hits) OpenActivation();
            Activated?.Invoke();
        }
        IsLive = run.Hits && _openActivation >= 0;
        _claimPending = IsLive;
        if (run.Phase == TelegraphPhase.Done) EndActivation();
        UpdateVisual();
    }

    /// <summary>Ends the zone now: it disappears and its activation closes.</summary>
    public void Cancel()
    {
        Run?.End();
        IsLive = false;
        _claimPending = false;
        EndActivation();
        UpdateVisual();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (StepsItself) Step();
        if (!_claimPending) return;
        _claimPending = false;
        Claim();
    }

    private void Claim()
    {
        if (Run is not { } run || _pipeline is null || AttackId is null) return;
        var tick = (long)Engine.GetPhysicsFrames();
        foreach (var hurtbox in Hurtbox.All)
        {
            if (hurtbox.Target is not { } target || hurtbox.TargetId == _attackerId) continue;
            if (!hurtbox.TryFootprint(out var feet, out var feetY, out var radius)) continue;
            if (!run.Zone.Contains(feet, feetY, radius)) continue;
            _pipeline.Submit(new HitClaim(_attackerId, hurtbox.TargetId, AttackId, _openActivation, tick, target.HitState));
            ClaimsSubmitted++;
        }
    }

    private void OpenActivation()
    {
        if (_pipeline is null || AttackId is null || Run is null) return;
        var id = _pipeline.NewActivationId();
        if (_pipeline.BeginActivation(_attackerId, AttackId, id, Team, Run.CasterPose)) _openActivation = id;
    }

    private void EndActivation()
    {
        if (_openActivation < 0) return;
        (HitPipeline.Instance ?? _pipeline)?.EndActivation(_attackerId, _openActivation);
        _openActivation = -1;
    }

    private static BodyPose PoseOf(Node3D body)
    {
        var p = body.GlobalPosition;
        return new BodyPose(new System.Numerics.Vector2(p.X, p.Z), body.GlobalRotation.Y);
    }

    private void EnsureMesh()
    {
        if (_mesh is not null) return;
        _material = new ShaderMaterial { Shader = ZoneShader };
        _mesh = new MeshInstance3D
        {
            Name = "Mesh",
            Mesh = new PlaneMesh { Size = Vector2.One },
            MaterialOverride = _material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        };
        AddChild(_mesh);
    }

    private void ApplyShape(TelegraphZone data)
    {
        var s = data.Shape;
        var orange = data.Colour == WarningColour.Orange;
        // The plane covers the footprint around the zone's origin; the shader cuts the shape out of it.
        var extent = s.Kind == ZoneShapeKind.Rectangle ? Mathf.Max(s.Width / 2f, s.Length) : s.Radius;
        ((PlaneMesh)_mesh!.Mesh).Size = Vector2.One * (2f * Mathf.Max(extent, 0.01f));
        var m = _material!;
        m.SetShaderParameter("kind", (int)s.Kind);
        m.SetShaderParameter("radius", s.Radius);
        m.SetShaderParameter("inner_radius", s.InnerRadius);
        m.SetShaderParameter("width", s.Width);
        m.SetShaderParameter("rect_length", s.Length);
        m.SetShaderParameter("angle_degrees", s.AngleDegrees);
        m.SetShaderParameter("colour", orange ? OrangeColour : RedColour);
        m.SetShaderParameter("edge", orange ? OrangeEdge : RedEdge);
        m.SetShaderParameter("stripe_period", orange ? StripePeriod : 0f);
    }

    private void UpdateVisual()
    {
        if (_mesh is null) return;
        var shown = IsShown;
        _mesh.Visible = shown;
        if (shown) _material!.SetShaderParameter("fill", Run!.Fill);
    }

    // Unlit, with an HDR colour so the environment's glow picks it up. Red: solid fill, thin edge. Orange:
    // diagonal stripes, thick edge, so the two differ by more than colour. The footprint is the same as
    // PlacedZone's (local x = right, y = forward), and the brighter part grows from the origin (a ring:
    // from its hole) to the far edge as the fill goes from 0 to 1.
    private static readonly Shader ZoneShader = new()
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;

            uniform int kind = 0;
            uniform float radius = 1.0;
            uniform float inner_radius = 0.0;
            uniform float width = 1.0;
            uniform float rect_length = 1.0;
            uniform float angle_degrees = 90.0;
            uniform vec3 colour : source_color = vec3(1.0, 0.1, 0.05);
            uniform float edge = 0.05;
            uniform float stripe_period = 0.0;
            uniform float energy = 2.0;
            uniform float fill = 0.0;

            varying vec2 local;

            void vertex() {
                local = vec2(VERTEX.x, -VERTEX.z);
            }

            float segment_distance(vec2 p, vec2 e) {
                float t = clamp(dot(p, e) / max(dot(e, e), 1e-8), 0.0, 1.0);
                return length(p - e * t);
            }

            void fragment() {
                vec2 p = local;
                float len = length(p);
                bool inside;
                float depth;
                float reach;
                if (kind == 1) {
                    inside = len >= inner_radius && len <= radius;
                    depth = min(len - inner_radius, radius - len);
                    reach = (len - inner_radius) / max(radius - inner_radius, 1e-4);
                } else if (kind == 2) {
                    inside = abs(p.x) <= width * 0.5 && p.y >= 0.0 && p.y <= rect_length;
                    depth = min(width * 0.5 - abs(p.x), min(p.y, rect_length - p.y));
                    reach = p.y / max(rect_length, 1e-4);
                } else if (kind == 3) {
                    float half_angle = radians(angle_degrees) * 0.5;
                    float off = abs(atan(p.x, p.y));
                    inside = len <= radius && (angle_degrees >= 360.0 || off <= half_angle);
                    depth = radius - len;
                    if (angle_degrees < 360.0) {
                        vec2 e = vec2(sin(half_angle), cos(half_angle)) * radius;
                        depth = min(depth, min(segment_distance(p, e), segment_distance(p, vec2(-e.x, e.y))));
                    }
                    reach = len / max(radius, 1e-4);
                } else {
                    inside = len <= radius;
                    depth = radius - len;
                    reach = len / max(radius, 1e-4);
                }
                if (!inside) {
                    discard;
                }
                float border = step(depth, edge);
                float body = mix(0.12, 0.42, step(reach, fill));
                if (stripe_period > 0.0) {
                    body *= 1.6 * step(0.5, fract((p.x + p.y) / stripe_period));
                }
                ALBEDO = colour * energy;
                ALPHA = clamp(max(border * 0.9, body), 0.0, 1.0);
            }
            """,
    };
}
