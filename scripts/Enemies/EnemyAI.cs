using System;
using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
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
/// or straight at it where the scene has none, and turns at the kind's turn speed: toward the brain's facing, or toward
/// the path's next corner while the target is out of sight or that corner is far off the target's direction (not
/// behind it: backing off, it keeps facing the target). A resolved perfect guard against its attack staggers it.
/// Leaving the tree ends its attack and gives back its slot; entering under another slots owner (a reparent) joins
/// that owner's slots. The kind picks its tactics (<see cref="EnemyKindData.CreateTactics"/>). A projectile attack fires
/// a <see cref="ProjectileNode"/> (a sibling of the enemy, so it outlives it) on its line zone's first active tick; the
/// line, cut at the first wall in its way, stays up through the flight, so a new attack takes zone nodes that aren't
/// showing, and a reset or reparent ends only zones still in their lead (<see cref="CancelZonesInLead"/>).
/// A boss (<see cref="Enemy.Boss"/>) is stepped with <c>Boss.Step</c> instead, which plays its pattern and sets its
/// super armor, and a perfect guard against it goes to <c>Boss.PerfectGuarded</c>.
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

    /// <summary>While walking a path, it faces the next corner instead of the target once they are this far apart.</summary>
    [Export(PropertyHint.Range, "0,180,1,suffix:deg")] public float FaceCornerAngleDegrees { get; set; } = 60f;

    /// <summary>What a shot's drawn line stops at ("world", as the shot's own wall check).</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint ShotWallMask { get; set; } = 1;

    /// <summary>A line cut by a wall is never drawn shorter than this.</summary>
    private const float MinLineLength = 0.05f;

    private Enemy? _enemy;
    private Ashgate.Combat.Bosses.Boss? _boss;
    private EnemyBrain? _brain;
    private EnemyBrainTuning? _tuning;
    private IEnemyTactics? _tactics;
    private AttackSlots? _slots;
    private PendingShot? _pendingShot;
    private long _navIteration = -1;
    private bool _hasNavigation;
    private PhysicsRayQueryParameters3D? _sightQuery;
    private NavigationAgent3D? _agent;
    private Vector3 _pathTarget = new(float.NaN, 0f, float.NaN);
    private float _moveSpeed;
    private float _turnSpeed;
    private float _stopDistance;
    private readonly List<TelegraphZoneNode> _zones = [];
    private readonly List<BrainPlayer> _players = [];

    public EnemyBrain? Brain => _brain;

    /// <summary>The boss it drives, or null for a plain enemy.</summary>
    public Ashgate.Combat.Bosses.Boss? Boss => _boss;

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

    /// <summary>The kind's walk speed, in m/s.</summary>
    public float MoveSpeed => _moveSpeed;

    /// <summary>Raised on the tick an attack starts, after its zones were placed.</summary>
    public event Action<EnemyAttackStart>? AttackStarted;

    /// <summary>Its tactics (ranged kinds: <see cref="RangedTactics"/>).</summary>
    public IEnemyTactics? Tactics => _tactics;

    /// <summary>Shots fired, and the latest one (freed once it ends).</summary>
    public int ProjectilesFired { get; private set; }

    public ProjectileNode? LastProjectile { get; private set; }

    /// <summary>Raised on the tick a shot is fired (its line zone's first active tick).</summary>
    public event Action<ProjectileNode>? ProjectileFired;

    // A projectile attack's line zone, waiting for its first active tick to fire the shot.
    private sealed record PendingShot(EnemyAttack Attack, BodyPose Aim, TelegraphZoneNode Zone, TelegraphRun Run);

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
        _agent = _enemy.GetNodeOrNull<NavigationAgent3D>("NavigationAgent");
        // A boss's brain is its Boss's, which steps through its pattern (the enemy logs the boss's problems).
        if (_enemy.Boss is { } boss)
        {
            _boss = boss;
            _brain = boss.Brain;
            _tuning = boss.Brain.Tuning;
            _slots = EnemySlots.For(_enemy);
            return;
        }
        _tuning = kind.ToBrainTuning();
        _tactics = kind.CreateTactics(out var tacticsProblems);
        foreach (var p in tacticsProblems) GD.PushWarning($"[enemy-ai] {_enemy.Name}: {p}");
        BuildBrain();
        foreach (var p in _brain!.Problems) GD.PushWarning($"[enemy-ai] {_enemy.Name}: {p}");
    }

    private void BuildBrain()
    {
        _slots = EnemySlots.For(_enemy!);
        _brain = new EnemyBrain(_enemy!.GetInstanceId(), _tuning!, _slots, _tactics);
    }

    public override void _EnterTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved += OnHitResolved;
        // A reparent under another slots owner (a room's pack): the brain takes its slots from the new owner.
        // A boss takes no slot, so it keeps its brain.
        if (_brain is not null && _boss is null && _enemy is not null && !ReferenceEquals(EnemySlots.For(_enemy), _slots)) BuildBrain();
    }

    public override void _ExitTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= OnHitResolved;
        if (_brain is null) return;
        _brain.Reset();
        _brain.Leave();
        CancelZonesInLead();
        if (_enemy is not null) _enemy.WindupArmor = false;
    }

    // Godot calls Dispose when the node is freed; left to the GC, the query can still be waiting for its finalizer at exit.
    protected override void Dispose(bool disposing)
    {
        if (disposing) _sightQuery?.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>
    /// Ends every zone still in its lead, so it never hits, and the shot it would fire. Call after resetting the brain
    /// from outside. A line whose shot is in flight belongs to the shot and stays until the shot ends.
    /// </summary>
    public void CancelZonesInLead()
    {
        foreach (var zone in _zones) zone.CasterInterrupted();
        _pendingShot = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_enemy is null || _brain is null || !_enemy.IsInsideTree()) return;
        if (_brain.Phase == BrainPhase.Dead && !AnyZoneShown()) return;
        var state = _enemy.State;
        var frame = (long)Engine.GetPhysicsFrames();
        // The body sets its Frozen flag from the same hit-stop later this tick; read it now so brain, zones and body agree.
        var ticked = !_enemy.HitStop.Holds(frame);
        var pose = PoseOf(_enemy);
        GatherPlayers();
        var wasAttacking = _brain.Phase == BrainPhase.Attack;
        EnemyBrainOutput output;
        if (_boss is { } boss)
        {
            // The boss reads its tick from the body's freeze, which the body would only set later this tick.
            state.Frozen = !ticked;
            output = boss.Step(pose, _players);
        }
        else
        {
            output = _brain.Step(EnemyBrainInput.From(state, pose, _players) with { Ticked = ticked });
        }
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
        var heading = Walk(output.MoveTarget, (float)delta);
        Turn(FacingFor(output, heading), (float)delta);
    }

    private bool AnyZoneShown()
    {
        foreach (var zone in _zones)
            if (zone.IsShown) return true;
        return false;
    }

    /// <summary>
    /// The brain's facing, or the walk heading while following a path: always with the target out of sight, and in sight
    /// when the corner is more than <see cref="FaceCornerAngleDegrees"/> off the target's direction but not behind it
    /// (backing off from a target in sight, it keeps facing the target).
    /// </summary>
    private float FacingFor(in EnemyBrainOutput output, Vector3? heading)
    {
        if (!UsedPath || heading is not { } h) return output.Facing;
        var cornerYaw = MoveMath.YawOf(new System.Numerics.Vector2(h.X, h.Z));
        if (!TargetInSight()) return cornerYaw;
        var offBy = Mathf.Abs(Mathf.AngleDifference(cornerYaw, output.Facing));
        return offBy > Mathf.DegToRad(FaceCornerAngleDegrees) && offBy <= Mathf.Pi / 2f ? cornerYaw : output.Facing;
    }

    /// <summary>Whether it saw its target on its latest tick.</summary>
    public bool SeesTarget => _brain is not null && TargetInSight();

    private bool TargetInSight()
    {
        foreach (var p in _players)
            if (p.Id == _brain!.TargetId) return p.LineOfSight;
        return false;
    }

    private void StartAttack(EnemyAttackStart started)
    {
        var enemy = _enemy!;
        // The zones are drawn from the locked facing, so the body snaps to it (global: the room it stands in may be turned).
        enemy.GlobalRotation = enemy.GlobalRotation with { Y = started.CasterPose.Yaw };
        var spec = started.Attack.HitSpec();
        _pendingShot = null;
        var next = 0;
        for (var i = 0; i < started.Zones.Count; i++)
        {
            var zone = started.Zones[i];
            var node = FreeZone(ref next);
            node.Start(zone.Zone, spec, enemy, Team.Enemies, anchor: zone.Anchor);
            if (i == 0 && started.Attack.Projectile is { } shot && node.Run is { } run
                && TrimLineAtWall(node, run, zone.Zone, shot, spec, zone.Anchor) is { } line)
                _pendingShot = new PendingShot(started.Attack, started.CasterPose, node, line);
        }
        AttacksStarted++;
        AttackStarted?.Invoke(started);
    }

    /// <summary>
    /// Restarts a shot's line cut at the first wall in its way when the windup starts, so it isn't drawn through walls
    /// (the shot itself still checks walls as it flies). Returns the line's run, or null if the restart failed.
    /// </summary>
    private TelegraphRun? TrimLineAtWall(TelegraphZoneNode node, TelegraphRun run, TelegraphZone data, ProjectileSpec shot, AttackSpec spec, BodyPose anchor)
    {
        var placed = run.Zone;
        var forward = new BodyPose(placed.Origin, placed.Yaw).Forward;
        var from = new Vector3(placed.Origin.X, placed.FloorY + shot.MuzzleHeight, placed.Origin.Y);
        var to = from + new Vector3(forward.X, 0f, forward.Y) * data.Shape.Length;
        using var query = PhysicsRayQueryParameters3D.Create(from, to, ShotWallMask);
        var hit = _enemy!.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return run;
        var length = Mathf.Max(from.DistanceTo(hit["position"].AsVector3()), MinLineLength);
        var trimmed = data with { Shape = data.Shape with { Length = length } };
        return node.Start(trimmed, spec, _enemy, Team.Enemies, anchor: anchor, floorY: placed.FloorY) ? node.Run : null;
    }

    /// <summary>The next zone node from <paramref name="next"/> on that isn't showing anything (a shot's line stays up through its flight), or a new one.</summary>
    private TelegraphZoneNode FreeZone(ref int next)
    {
        while (next < _zones.Count)
        {
            var candidate = _zones[next++];
            if (!candidate.IsShown) return candidate;
        }
        var node = new TelegraphZoneNode { Name = $"Zone{_zones.Count}" };
        AddChild(node);
        node.Activated += () => OnZoneActivated(node);
        _zones.Add(node);
        next = _zones.Count;
        return node;
    }

    /// <summary>A projectile attack fires on its line zone's first active tick, so the shot never comes before the line showed its whole lead.</summary>
    private void OnZoneActivated(TelegraphZoneNode node)
    {
        if (_pendingShot is not { } shot || !ReferenceEquals(shot.Zone, node) || !ReferenceEquals(node.Run, shot.Run)) return;
        _pendingShot = null;
        var enemy = _enemy!;
        var parent = enemy.GetParent() ?? (Node)GetTree().CurrentScene;
        var projectile = ProjectileNode.Fire(parent, shot.Attack, enemy, Team.Enemies, shot.Aim, shot.Run.Zone.FloorY, node);
        if (projectile is null) return;
        ProjectilesFired++;
        LastProjectile = projectile;
        ProjectileFired?.Invoke(projectile);
    }

    private void Turn(float facing, float delta)
    {
        var phase = _brain!.Phase;
        if (phase is BrainPhase.Windup or BrainPhase.Attack or BrainPhase.Recover) return;
        var enemy = _enemy!;
        // The brain's facing is a world yaw, like the pose it is given.
        var yaw = enemy.GlobalRotation.Y;
        var diff = Mathf.AngleDifference(yaw, facing);
        var step = _turnSpeed * delta;
        enemy.GlobalRotation = enemy.GlobalRotation with { Y = Mathf.Abs(diff) <= step ? facing : yaw + Mathf.Sign(diff) * step };
    }

    /// <summary>A one-tick drive toward the move target, unless a knockback is still pushing the body. Returns the walk direction (null: not walking).</summary>
    private Vector3? Walk(System.Numerics.Vector2? moveTarget, float delta)
    {
        UsedPath = false;
        var enemy = _enemy!;
        if (moveTarget is not { } m || _moveSpeed <= 0f || enemy.State.DriveTicksLeft > 0) return null;
        var from = enemy.GlobalPosition;
        var goal = new Vector3(m.X, from.Y, m.Y);
        if (Flat(goal - from).Length() <= _stopDistance) return null;
        var next = NextWaypoint(from, goal);
        var to = Flat(next - from);
        var distance = to.Length();
        if (distance < 1e-4f) return null;
        var direction = to / distance;
        var speed = Mathf.Min(_moveSpeed, distance / Mathf.Max(delta, 1e-4f));
        var velocity = direction * speed;
        enemy.State.Drive(new System.Numerics.Vector3(velocity.X, 0f, velocity.Z), 1);
        return direction;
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

    /// <summary>Whether the agent's map has regions; asked of the server again only when the map changed.</summary>
    private bool HasNavigation(NavigationAgent3D agent)
    {
        var map = agent.GetNavigationMap();
        if (!map.IsValid) return false;
        var iteration = (long)NavigationServer3D.MapGetIterationId(map);
        if (iteration != _navIteration)
        {
            _navIteration = iteration;
            _hasNavigation = iteration > 0 && NavigationServer3D.MapGetRegions(map).Count > 0;
        }
        return _hasNavigation;
    }

    private void GatherPlayers()
    {
        _players.Clear();
        var enemy = _enemy!;
        var eye = enemy.GlobalPosition + Vector3.Up * EyeHeight;
        foreach (var player in PlayersThisTick(GetTree()))
        {
            var p = player.GlobalPosition;
            _players.Add(new BrainPlayer(player.GetInstanceId(), new System.Numerics.Vector2(p.X, p.Z), Living: PlayerController.IsLivingPlayer(player),
                LineOfSight: InSight(eye, p + Vector3.Up * TargetHeight)));
        }
        // The brain keeps the first of two equally near players: sort by id so that doesn't depend on group order.
        _players.Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

    private static long _playersFrame = -1;
    private static readonly List<Node3D> PlayerNodes = [];

    /// <summary>The players in the scene, gathered once per physics tick for every enemy.</summary>
    private static List<Node3D> PlayersThisTick(SceneTree tree)
    {
        var frame = (long)Engine.GetPhysicsFrames();
        if (frame == _playersFrame && PlayerNodes.TrueForAll(IsInstanceValid)) return PlayerNodes;
        _playersFrame = frame;
        PlayerNodes.Clear();
        foreach (var node in tree.GetNodesInGroup(PlayerController.Group))
            if (node is Node3D player && player.IsInsideTree()) PlayerNodes.Add(player);
        return PlayerNodes;
    }

    private bool InSight(Vector3 from, Vector3 to)
    {
        if (_sightQuery is null)
        {
            _sightQuery = PhysicsRayQueryParameters3D.Create(from, to, SightMask, [_enemy!.GetRid()]);
        }
        else
        {
            _sightQuery.From = from;
            _sightQuery.To = to;
            _sightQuery.CollisionMask = SightMask;
        }
        return _enemy!.GetWorld3D().DirectSpaceState.IntersectRay(_sightQuery).Count == 0;
    }

    /// <summary>Perfect guards come from the resolver's events: one against its attack staggers it (design.md).</summary>
    private void OnHitResolved(HitEvent hit)
    {
        if (_enemy is null || _enemy.IsDead || hit.AttackerId != _enemy.GetInstanceId() || hit.Outcome != HitOutcome.PerfectGuard) return;
        // A boss staggers for its boss stagger length and its break gauge drops by the perfect-guard chunk.
        if (_boss is { } boss) boss.PerfectGuarded();
        else _enemy.State.Stagger();
    }

    private static BodyPose PoseOf(Node3D body)
    {
        var p = body.GlobalPosition;
        return new BodyPose(new System.Numerics.Vector2(p.X, p.Z), body.GlobalRotation.Y);
    }

    private static Vector3 Flat(Vector3 v) => v with { Y = 0f };
}
