using System;
using System.Collections.Generic;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Telegraphs;
using Ashgate.Telegraphs;
using Godot;

namespace Ashgate.Hits;

/// <summary>
/// A shot in flight: the engine-free <see cref="ProjectileFlight"/> moves it one step along its locked aim every
/// physics tick, at <see cref="Hitbox.PhysicsPriority"/> (after the bodies moved), from the tick after it is fired.
/// It opens one activation of its attack with itself as the guard source (<see cref="GuardSource.Projectile"/>), so a
/// guard must face back along its travel. Each tick it claims every hurtbox the stretch it flew touches, skipping
/// its caster and the caster's team, and it ends on a wall (the "world" layer, at its muzzle height), at its range, or
/// on the first resolved hit of its own with any outcome but a dodge's invulnerability, which it passes through.
/// Ending (or leaving the tree) closes its activation and its line zone (when the zone still shows this shot's run), and frees it.
/// </summary>
public partial class ProjectileNode : Node3D
{
    // Above 1 so the environment's glow picks it up, like the zones.
    private static readonly Color BoltColour = new(2.2f, 0.92f, 0.26f);

    /// <summary>What stops it ("world").</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint WallMask { get; set; } = 1;

    private HitPipeline? _pipeline;
    private PhysicsRayQueryParameters3D? _wallQuery;
    private long _activation = -1;
    private long _firedTick = -1;
    private long _claimTick = -1;
    private readonly List<ulong> _claimed = [];
    private TelegraphZoneNode? _zone;
    private TelegraphRun? _zoneRun;
    private bool _listening;

    public ProjectileFlight? Flight { get; private set; }

    public string? AttackId { get; private set; }

    public ulong AttackerId { get; private set; }

    public Team Team { get; private set; }

    /// <summary>Hit claims submitted since it was fired.</summary>
    public int ClaimsSubmitted { get; private set; }

    /// <summary>Its own resolved hits, in order (invulnerable ones too).</summary>
    public List<HitEvent> Hits { get; } = [];

    /// <summary>Raised once, when it ends (before it is freed).</summary>
    public event Action<ProjectileNode>? Ended;

    /// <summary>
    /// Adds a shot of <paramref name="attack"/> under <paramref name="parent"/> and fires it from
    /// <paramref name="aim"/> (the caster's locked pose), on a floor at <paramref name="floorY"/>. <paramref name="zone"/>
    /// shows its line; the shot ends that zone run when it stops. Returns null (with an error) if it can't hit.
    /// </summary>
    public static ProjectileNode? Fire(Node parent, EnemyAttack attack, Node3D caster, Team team, BodyPose aim, float floorY,
        TelegraphZoneNode? zone = null)
    {
        if (attack.Projectile is null)
        {
            GD.PushError($"[projectile] attack '{attack.Id}' has no projectile");
            return null;
        }
        var node = new ProjectileNode { Name = $"Projectile_{attack.Id}" };
        parent.AddChild(node);
        if (node.Start(attack, caster, team, aim, floorY, zone)) return node;
        node.QueueFree();
        return null;
    }

    private bool Start(EnemyAttack attack, Node3D caster, Team team, BodyPose aim, float floorY, TelegraphZoneNode? zone)
    {
        _pipeline = HitPipeline.Instance;
        if (_pipeline is null)
        {
            GD.PushError($"[projectile] {Name}: no HitPipeline autoload; it can't hit");
            return false;
        }
        var spec = attack.ProjectileHitSpec();
        if (!_pipeline.RegisterAttack(spec)) return false;
        var flight = new ProjectileFlight(attack.Projectile!, aim, floorY);
        foreach (var p in flight.Problems) GD.PushWarning($"[projectile] {Name}: {p}");
        Flight = flight;
        AttackId = spec.Id;
        AttackerId = caster.GetInstanceId();
        Team = team;
        _zone = zone;
        _zoneRun = zone?.Run;
        _firedTick = (long)Engine.GetPhysicsFrames();
        ProcessPhysicsPriority = Hitbox.PhysicsPriority;
        TopLevel = true;
        GlobalTransform = new Transform3D(new Basis(Vector3.Up, aim.Yaw), PointAt(flight.Travelled));
        ResetPhysicsInterpolation();
        AddChild(MakeBolt(flight.Spec.Radius));

        var id = _pipeline.NewActivationId();
        if (!_pipeline.BeginActivation(AttackerId, spec.Id, id, team, sourceId: GetInstanceId())) return false;
        _activation = id;
        _pipeline.HitResolved += OnHitResolved;
        _listening = true;
        return true;
    }

    public override void _ExitTree()
    {
        if (_listening && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= OnHitResolved;
        _listening = false;
        Finish(ProjectileEnd.Removed);
    }

    // Godot calls Dispose when the node is freed; left to the GC, the query can still be waiting for its finalizer at exit.
    protected override void Dispose(bool disposing)
    {
        if (disposing) _wallQuery?.Dispose();
        base.Dispose(disposing);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Flight is not { Done: false } flight || _pipeline is null) return;
        var tick = (long)Engine.GetPhysicsFrames();
        // The firing tick shows it at the muzzle; it moves from the next tick.
        if (tick <= _firedTick) return;
        var from = flight.Travelled;
        flight.Step();
        var wall = HitWall(from, flight);
        GlobalPosition = PointAt(flight.Travelled);
        Claim(flight, tick);
        if (wall) Finish(ProjectileEnd.Wall);
        else if (flight.AtRange) Finish(ProjectileEnd.Range);
    }

    /// <summary>Whether a wall cuts this tick's stretch; if so the flight stops at it.</summary>
    private bool HitWall(float from, ProjectileFlight flight)
    {
        if (flight.Travelled - from <= 1e-5f) return false;
        var a = PointAt(from);
        var b = PointAt(flight.Travelled);
        if (_wallQuery is null) _wallQuery = PhysicsRayQueryParameters3D.Create(a, b, WallMask);
        else
        {
            _wallQuery.From = a;
            _wallQuery.To = b;
            _wallQuery.CollisionMask = WallMask;
        }
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(_wallQuery);
        if (hit.Count == 0) return false;
        flight.StopAt(from + a.DistanceTo(hit["position"].AsVector3()));
        return true;
    }

    private void Claim(ProjectileFlight flight, long tick)
    {
        _claimed.Clear();
        _claimTick = tick;
        foreach (var hurtbox in Hurtbox.All)
        {
            if (hurtbox.Target is not { } target || hurtbox.TargetId == AttackerId) continue;
            // A hurtbox switched off (a dead enemy's) can't be touched, as for hitboxes and zones.
            if ((hurtbox.CollisionLayer & HitLayers.Hurtboxes) == 0) continue;
            var state = target.HitState;
            if (state.Team == Team) continue;
            if (!hurtbox.TryFootprint(out var feet, out var feetY, out var radius)) continue;
            if (!flight.Touches(feet, feetY, radius)) continue;
            _pipeline!.Submit(new HitClaim(AttackerId, hurtbox.TargetId, AttackId!, _activation, tick, state));
            _claimed.Add(hurtbox.TargetId);
            ClaimsSubmitted++;
        }
    }

    // Its own claims are told apart by attacker, attack, tick and target: one shot claims a target at most once per tick.
    private void OnHitResolved(HitEvent hit)
    {
        if (hit.AttackerId != AttackerId || hit.AttackId != AttackId || hit.Tick != _claimTick || !_claimed.Contains(hit.TargetId)) return;
        Hits.Add(hit);
        if (ProjectileFlight.EndsOn(hit.Outcome)) Finish(ProjectileEnd.Target);
    }

    private void Finish(ProjectileEnd reason)
    {
        if (Flight is not { Done: false } flight) return;
        flight.End(reason);
        if (_activation >= 0) (HitPipeline.Instance ?? _pipeline)?.EndActivation(AttackerId, _activation);
        _activation = -1;
        if (_zone is not null && IsInstanceValid(_zone) && _zoneRun is not null && ReferenceEquals(_zone.Run, _zoneRun)) _zone.Cancel();
        _zone = null;
        Visible = false;
        Ended?.Invoke(this);
        if (IsInsideTree()) QueueFree();
    }

    private Vector3 PointAt(float travelled)
    {
        var f = Flight!;
        var p = f.Origin + f.Forward * travelled;
        return new Vector3(p.X, f.FloorY + f.Spec.MuzzleHeight, p.Y);
    }

    private static MeshInstance3D MakeBolt(float radius) => new()
    {
        Name = "Bolt",
        // A capsule lying along -Z, the way it flies.
        Mesh = new CapsuleMesh { Radius = Mathf.Clamp(radius * 0.3f, 0.04f, 0.2f), Height = 0.6f, RadialSegments = 8, Rings = 2 },
        Rotation = new Vector3(Mathf.Pi / 2f, 0f, 0f),
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        MaterialOverride = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = BoltColour,
        },
    };
}
