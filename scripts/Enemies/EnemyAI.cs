using System;
using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;
using Ashgate.Hits;
using Ashgate.Telegraphs;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// Drives the engine-free <see cref="EnemyBrain"/> on its parent <see cref="Enemy"/>, from the enemy's
/// <see cref="Enemy.Kind"/> data. Each physics tick, before the enemy's body (<see cref="PhysicsPriority"/>), it steps
/// the brain with the enemy's state and every player in the scene, ends the windup's zones when the brain cancels it,
/// then steps the zones started earlier, so an interrupt on the last windup tick still stops the hit. A started attack
/// snaps the body to the locked facing and shows one <see cref="TelegraphZoneNode"/> per zone. It walks toward the
/// brain's move target along the scene's navigation mesh (<see cref="NavigationAgent3D"/> child "NavigationAgent"),
/// or straight at it where the scene has none, and turns at the kind's turn speed. A resolved perfect guard against
/// its attack staggers it. The brain gives back its attack slot when the enemy leaves the tree.
/// </summary>
public partial class EnemyAI : Node
{
    /// <summary>Before the bodies (0), so the brain sees last tick's hits and sets this tick's armor before hits resolve.</summary>
    public const int PhysicsPriority = -10;

    /// <summary>Line of sight is a ray from this high above the enemy's feet to <see cref="TargetHeight"/> above the player's.</summary>
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float EyeHeight { get; set; } = 1.4f;

    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float TargetHeight { get; set; } = 1.0f;

    /// <summary>What blocks line of sight ("world").</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint SightMask { get; set; } = 1;

    /// <summary>The path is asked again once the brain's move target moved this far from the last one asked.</summary>
    [Export(PropertyHint.Range, "0.05,5,0.05,suffix:m")] public float RepathDistance { get; set; } = 0.25f;

    private Enemy? _enemy;
    private EnemyBrain? _brain;
    private NavigationAgent3D? _agent;
    private Vector3 _pathTarget = new(float.NaN, 0f, float.NaN);
    private float _moveSpeed;
    private float _turnSpeed;
    private float _stopDistance;
    private readonly List<TelegraphZoneNode> _zones = [];
    private readonly List<BrainPlayer> _players = [];

    public EnemyBrain? Brain => _brain;

    public Enemy? Enemy => _enemy;

    /// <summary>The zone nodes it shows its attacks with (reused from attack to attack).</summary>
    public IReadOnlyList<TelegraphZoneNode> Zones => _zones;

    /// <summary>Attacks started (windups begun) and ones whose active ticks were reached.</summary>
    public int AttacksStarted { get; private set; }

    public int AttacksActivated { get; private set; }

    /// <summary>Windups the brain cancelled.</summary>
    public int WindupsCancelled { get; private set; }

    /// <summary>The brain's output on the latest tick.</summary>
    public EnemyBrainOutput LastOutput { get; private set; }

    /// <summary>Whether the latest walk followed a navigation path (false: straight at the move target, or standing).</summary>
    public bool UsedPath { get; private set; }

    /// <summary>Raised on the tick an attack starts, after its zones were placed.</summary>
    public event Action<EnemyAttackStart>? AttackStarted;

    public override void _Ready()
    {
        ProcessPhysicsPriority = PhysicsPriority;
        _enemy = GetParent() as Enemy;
        if (_enemy is null)
        {
            GD.PushError($"[enemy-ai] {Name}: the parent is not an Enemy; it does nothing");
            return;
        }
        var kind = _enemy.Kind;
        if (kind is null) GD.PushWarning($"[enemy-ai] {_enemy.Name}: no Kind data; it never attacks");
        kind ??= new EnemyKindData();
        _moveSpeed = Mathf.Max(kind.MoveSpeed, 0f);
        _turnSpeed = Mathf.DegToRad(Mathf.Max(kind.TurnSpeedDegrees, 0f));
        _stopDistance = Mathf.Max(kind.StopDistance, 0f);
        _brain = new EnemyBrain(_enemy.GetInstanceId(), kind.ToBrainTuning(), EnemySlots.For(_enemy));
        foreach (var p in _brain.Problems) GD.PushWarning($"[enemy-ai] {_enemy.Name}: {p}");
        _agent = _enemy.GetNodeOrNull<NavigationAgent3D>("NavigationAgent");
    }

    public override void _EnterTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved += OnHitResolved;
    }

    public override void _ExitTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= OnHitResolved;
        _brain?.Leave();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_enemy is null || _brain is null || !_enemy.IsInsideTree()) return;
        var state = _enemy.State;
        var frame = (long)Engine.GetPhysicsFrames();
        // The body sets its Frozen flag from the same hit-stop later this tick; read it now so brain, zones and body agree.
        var ticked = !_enemy.HitStop.Holds(frame);
        var pose = PoseOf(_enemy);
        GatherPlayers();
        var wasAttacking = _brain.Phase == BrainPhase.Attack;
        var output = _brain.Step(EnemyBrainInput.From(state, pose, _players) with { Ticked = ticked });
        LastOutput = output;
        if (!wasAttacking && _brain.Phase == BrainPhase.Attack) AttacksActivated++;

        if (output.CancelZones)
        {
            WindupsCancelled++;
            foreach (var zone in _zones) zone.CasterInterrupted();
        }
        foreach (var zone in _zones) zone.Step(ticked);
        if (output.Started is { } started) StartAttack(started);
        _enemy.WindupArmor = output.Uninterruptible;

        if (!ticked || state.State != TargetState.Standing || _enemy.IsDead) return;
        Turn(output, (float)delta);
        Walk(output.MoveTarget, (float)delta);
    }

    private void StartAttack(EnemyAttackStart started)
    {
        var enemy = _enemy!;
        // The zones are drawn from the locked facing, so the body snaps to it.
        enemy.Rotation = enemy.Rotation with { Y = started.CasterPose.Yaw };
        while (_zones.Count < started.Zones.Count)
        {
            var node = new TelegraphZoneNode { Name = $"Zone{_zones.Count}" };
            AddChild(node);
            _zones.Add(node);
        }
        var spec = started.Attack.HitSpec();
        for (var i = 0; i < started.Zones.Count; i++)
        {
            var zone = started.Zones[i];
            _zones[i].Start(zone.Zone, spec, enemy, Team.Enemies, anchor: zone.Anchor);
        }
        AttacksStarted++;
        AttackStarted?.Invoke(started);
    }

    private void Turn(in EnemyBrainOutput output, float delta)
    {
        var phase = _brain!.Phase;
        if (phase is BrainPhase.Windup or BrainPhase.Attack or BrainPhase.Recover) return;
        var enemy = _enemy!;
        var yaw = enemy.Rotation.Y;
        var diff = Mathf.AngleDifference(yaw, output.Facing);
        var step = _turnSpeed * delta;
        enemy.Rotation = enemy.Rotation with { Y = Mathf.Abs(diff) <= step ? output.Facing : yaw + Mathf.Sign(diff) * step };
    }

    /// <summary>A one-tick drive toward the move target, unless a knockback is still pushing the body.</summary>
    private void Walk(System.Numerics.Vector2? moveTarget, float delta)
    {
        UsedPath = false;
        var enemy = _enemy!;
        if (moveTarget is not { } m || _moveSpeed <= 0f || enemy.State.DriveTicksLeft > 0) return;
        var from = enemy.GlobalPosition;
        var goal = new Vector3(m.X, from.Y, m.Y);
        if (Flat(goal - from).Length() <= _stopDistance) return;
        var next = NextWaypoint(from, goal);
        var to = Flat(next - from);
        var distance = to.Length();
        if (distance < 1e-4f) return;
        var speed = Mathf.Min(_moveSpeed, distance / Mathf.Max(delta, 1e-4f));
        var velocity = to / distance * speed;
        enemy.State.Drive(new System.Numerics.Vector3(velocity.X, 0f, velocity.Z), 1);
    }

    /// <summary>The next corner of the navigation path to <paramref name="goal"/>, or the goal itself where the scene has no navigation mesh.</summary>
    private Vector3 NextWaypoint(Vector3 from, Vector3 goal)
    {
        if (_agent is null || !HasNavigation(_agent)) return goal;
        if (float.IsNaN(_pathTarget.X) || _pathTarget.DistanceTo(goal) > RepathDistance)
        {
            _pathTarget = goal;
            _agent.TargetPosition = goal;
        }
        var next = _agent.GetNextPathPosition();
        if (Flat(next - from).Length() < 1e-3f) return goal;
        UsedPath = true;
        return next;
    }

    private static bool HasNavigation(NavigationAgent3D agent)
    {
        var map = agent.GetNavigationMap();
        return map.IsValid && NavigationServer3D.MapGetIterationId(map) > 0 && NavigationServer3D.MapGetRegions(map).Count > 0;
    }

    private void GatherPlayers()
    {
        _players.Clear();
        var enemy = _enemy!;
        var eye = enemy.GlobalPosition + Vector3.Up * EyeHeight;
        foreach (var node in GetTree().GetNodesInGroup(PlayerController.Group))
        {
            if (node is not Node3D player) continue;
            var p = player.GlobalPosition;
            // Every player is living until player death exists (M4.6a).
            _players.Add(new BrainPlayer(player.GetInstanceId(), new System.Numerics.Vector2(p.X, p.Z), Living: true, LineOfSight: InSight(eye, p + Vector3.Up * TargetHeight)));
        }
    }

    private bool InSight(Vector3 from, Vector3 to)
    {
        var query = PhysicsRayQueryParameters3D.Create(from, to, SightMask, [_enemy!.GetRid()]);
        return _enemy.GetWorld3D().DirectSpaceState.IntersectRay(query).Count == 0;
    }

    /// <summary>Perfect guards come from the resolver's events: one against its attack staggers it (design.md).</summary>
    private void OnHitResolved(HitEvent hit)
    {
        if (_enemy is null || _enemy.IsDead || hit.AttackerId != _enemy.GetInstanceId() || hit.Outcome != HitOutcome.PerfectGuard) return;
        _enemy.State.Stagger();
    }

    private static BodyPose PoseOf(Node3D body)
    {
        var p = body.GlobalPosition;
        return new BodyPose(new System.Numerics.Vector2(p.X, p.Z), body.GlobalRotation.Y);
    }

    private static Vector3 Flat(Vector3 v) => v with { Y = 0f };
}
