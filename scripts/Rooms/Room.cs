using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;
using Ashgate.Enemies;
using Ashgate.World;
using Godot;

namespace Ashgate.Rooms;

/// <summary>
/// A combat room in the game, driving the engine-free <see cref="RoomFlow"/> from its <see cref="Data"/>.
/// Every physics tick: each player on the entry trigger ("EntryTrigger") calls the seal; the entry gate closes, and
/// once it has closed the room seals if a player is inside its bounds ("Bounds"), else it reopens. Waves spawn their
/// enemies, with spawn-in, at the room's spawn points ("SpawnPoints", one child per id), pushed clear of players, under
/// "Enemies"; their deaths advance the waves, and the last one opens both gates. A living enemy that is stuck or outside
/// the bounds is put back at its spawn point (same node, same id). The room's enemies share its attack slots.
/// </summary>
public partial class Room : Node3D, IAttackSlotsOwner
{
    [Export] public RoomResource? Data { get; set; }

    /// <summary>A networked dungeon's room on the client (<see cref="Dungeon.DungeonRun.Online"/>): it never seals and spawns nothing; its gates stay as placed.</summary>
    public bool Quiet { get; set; }

    /// <summary>The boss check ran for this room's bosses (as it loaded); never for a quiet room.</summary>
    public bool BossesPrepared { get; private set; }

    /// <summary>The spot probe's size for an enemy with no "Collision" capsule.</summary>
    private const float FallbackProbeRadius = 0.4f;
    private const float FallbackProbeHeight = 1.7f;

    /// <summary>"world", "player", "enemies" and "spawning_enemies": a spawn or put-back spot touches none of them.</summary>
    private const uint SpotBlockers = 1u | (1u << 1) | (1u << 4) | (1u << 5);

    private RoomFlow _flow = new(new RoomData());
    private RoomTuning _tuning = new();
    private readonly List<RoomEvent> _events = [];
    private readonly List<RoomEvent> _history = [];
    private readonly Dictionary<int, Tracked> _enemies = [];
    private readonly List<int> _lost = [];
    private readonly List<Tracked> _leaving = [];
    private readonly List<Tracked> _watched = [];
    private readonly List<Enemy> _putBack = [];
    private int _loads;
    private readonly List<System.Numerics.Vector2> _playerSpots = [];
    private readonly List<string> _problems = [];
    private readonly Dictionary<Rid, bool> _mapHasRegions = [];
    private readonly Dictionary<Rid, long> _mapIteration = [];
    private Area3D? _trigger;
    private Area3D? _bounds;
    private Node3D? _spawnPoints;
    private Node3D? _enemyParent;
    private bool _handling;

    private sealed class Tracked(int id, string spawnPointId, Enemy node, RoomTuning tuning)
    {
        public int Id { get; } = id;
        public string SpawnPointId { get; } = spawnPointId;
        public Enemy Node { get; } = node;
        public StuckWatch Stuck { get; } = new(tuning);
        public OutOfBoundsWatch Bounds { get; } = new(tuning);
        public bool Reported { get; set; }
        public Action<Enemy, long>? OnDied { get; set; }
        public Action? OnLeaving { get; set; }
    }

    public AttackSlots Slots { get; private set; } = new();

    public RoomFlow Flow => _flow;

    public RoomTuning Tuning => _tuning;

    public RoomGate? EntryGate { get; private set; }

    public RoomGate? ExitGate { get; private set; }

    /// <summary>Every event the flow raised since the data was loaded, in order.</summary>
    public IReadOnlyList<RoomEvent> History => _history;

    /// <summary>Problems found sanitizing the data (each also pushed as a warning).</summary>
    public IReadOnlyList<string> Problems => _problems;

    /// <summary>Times a living enemy was put back at its spawn point (stuck or out of bounds) since the data was loaded.</summary>
    public int Resets { get; private set; }

    /// <summary>Raised after a living enemy was put back at its spawn point.</summary>
    public event Action<Enemy>? EnemyReset;

    /// <summary>Raised for every flow event, after the room acted on it.</summary>
    public event Action<RoomEvent>? FlowEvent;

    /// <summary>
    /// Raised once when one of the room's enemies dies, with the world tick, before the room counts the death (so before a
    /// clear it causes).
    /// </summary>
    public event Action<Enemy, long>? EnemyKilled;

    /// <summary>The room's enemy nodes still alive (not dead, still in the tree), with their room ids.</summary>
    public IEnumerable<(int Id, Enemy Enemy)> LiveEnemies =>
        _enemies.Values.Where(t => !t.Reported && IsInstanceValid(t.Node) && t.Node.IsInsideTree() && !t.Node.IsQueuedForDeletion() && !t.Node.IsDead)
            .Select(t => (t.Id, t.Node));

    /// <summary>Every enemy the room spawned that is still a valid node, dead or alive, with its id.</summary>
    public IEnumerable<(int Id, Enemy Enemy)> SpawnedEnemies =>
        _enemies.Values.Where(t => IsInstanceValid(t.Node)).Select(t => (t.Id, t.Node));

    public override void _Ready()
    {
        EntryGate = GetNodeOrNull<RoomGate>("EntryGate");
        ExitGate = GetNodeOrNull<RoomGate>("ExitGate");
        _trigger = GetNodeOrNull<Area3D>("EntryTrigger");
        _bounds = GetNodeOrNull<Area3D>("Bounds");
        _spawnPoints = GetNodeOrNull<Node3D>("SpawnPoints");
        _enemyParent = GetNodeOrNull<Node3D>("Enemies");
        if (_enemyParent is null)
        {
            _enemyParent = new Node3D { Name = "Enemies" };
            AddChild(_enemyParent);
        }
        if (EntryGate is null || ExitGate is null || _trigger is null || _bounds is null)
            GD.PushError($"[room] {Name}: needs EntryGate, ExitGate, EntryTrigger and Bounds children");
        if (EntryGate is not null) EntryGate.Closed += OnEntryGateClosed;
        Load(Data);
    }

    /// <summary>
    /// Loads <paramref name="data"/> (null: a corridor) and starts the room over: the enemies it spawned are removed
    /// (without counting as deaths), its slots, resets and pending events are dropped, the flow is Open, and the gates
    /// are set to its state at once.
    /// </summary>
    public void Load(RoomResource? data)
    {
        ForgetEnemies();
        Data = data;
        _problems.Clear();
        _tuning = (data?.ToTuning() ?? new RoomTuning()).Sanitized(out var tuningProblems);
        var spawnIds = SpawnPointIds();
        var roomData = (data?.ToRoomData() ?? new RoomData()).Sanitized(EnemyCatalog.Kinds, spawnIds, out var dataProblems);
        _problems.AddRange(tuningProblems);
        _problems.AddRange(dataProblems);
        _problems.AddRange(_tuning.SlotTimeoutProblems(SlotTimeouts(roomData)));
        foreach (var p in _problems) GD.PushWarning($"[room] {Name}: {p}");
        _flow = new RoomFlow(roomData);
        _history.Clear();
        foreach (var gate in Gates())
        {
            gate.CloseTicks = _tuning.GateCloseTicks;
            gate.OpenTicks = _tuning.GateOpenTicks;
            gate.ApproachMargin = _tuning.GateApproachMargin;
        }
        EntryGate?.SetAt(closed: !_flow.EntryGateOpen);
        ExitGate?.SetAt(closed: !_flow.ExitGateOpen);
        // A boss's avoidability check can take a few hundred ms: run it as the room loads, not when the boss spawns.
        // Deferred, so the players (whose numbers it uses) are ready.
        var bosses = roomData.Waves.SelectMany(w => w.Spawns).Select(s => s.Kind).Distinct().Where(IsBossKind).ToList();
        if (bosses.Count > 0) Callable.From(() => PrepareBosses(bosses)).CallDeferred();
    }

    /// <summary>Whether the catalog kind's scene is a boss.</summary>
    private static bool IsBossKind(string kind) => KindInfoOf(kind).IsBoss;

    private void PrepareBosses(List<string> kinds)
    {
        // A quiet room never spawns its boss. Quiet is set by the dungeon's _Ready, after this room's, but before deferred calls run.
        if (!IsInsideTree() || Quiet) return;
        foreach (var kind in kinds)
            if (EnemyCatalog.Scenes.TryGetValue(kind, out var path)) Enemy.PrepareBoss(path, GetTree());
        BossesPrepared = true;
    }

    /// <summary>Unhooks and removes every enemy the room spawned and drops everything kept about them.</summary>
    private void ForgetEnemies()
    {
        foreach (var t in _enemies.Values)
        {
            if (!IsInstanceValid(t.Node)) continue;
            if (t.OnDied is not null) t.Node.Died -= t.OnDied;
            if (t.OnLeaving is not null) t.Node.TreeExiting -= t.OnLeaving;
            if (!t.Node.IsQueuedForDeletion()) t.Node.QueueFree();
        }
        _loads++;
        _enemies.Clear();
        _lost.Clear();
        _leaving.Clear();
        _events.Clear();
        Slots = new AttackSlots();
        Resets = 0;
    }

    /// <summary>
    /// What a catalog kind's scene says about it, read once per kind: its slot timeout (null: it takes no slots, or its
    /// scene has no data) and whether it is a boss.
    /// </summary>
    private readonly record struct KindInfo(int? SlotTimeout, bool IsBoss);

    private static readonly Dictionary<string, KindInfo> KindInfoByKind = [];

    /// <summary>The slot timeout of each kind the waves spawn that takes slots, read from its scene's data.</summary>
    public static Dictionary<string, int> SlotTimeouts(RoomData data)
    {
        var timeouts = new Dictionary<string, int>();
        foreach (var kind in data.Waves.SelectMany(w => w.Spawns).Select(s => s.Kind).Distinct())
            if (KindInfoOf(kind).SlotTimeout is { } timeout) timeouts[kind] = timeout;
        return timeouts;
    }

    private static KindInfo KindInfoOf(string kind)
    {
        if (KindInfoByKind.TryGetValue(kind, out var known)) return known;
        int? timeout = null;
        var isBoss = false;
        if (EnemyCatalog.Scenes.TryGetValue(kind, out var path) && SceneCache.Load(path)?.Instantiate() is { } node)
        {
            if (node is Enemy { Kind: { } kindData })
            {
                isBoss = kindData is BossKindData;
                var brain = kindData.ToBrainTuning().Sanitized(out _);
                if (brain.SlotClass != SlotClass.None) timeout = brain.SlotTimeoutTicks;
            }
            node.Free();
        }
        return KindInfoByKind[kind] = new KindInfo(timeout, isBoss);
    }

    /// <summary>The names of the children of "SpawnPoints": the ids wave data may name.</summary>
    public HashSet<string> SpawnPointIds()
    {
        var ids = new HashSet<string>();
        var parent = _spawnPoints ?? GetNodeOrNull<Node3D>("SpawnPoints");
        if (parent is null) return ids;
        foreach (var child in parent.GetChildren())
            if (child is Node3D) ids.Add(child.Name);
        return ids;
    }

    /// <summary>The spawn point's authored spot (before any push clear of players).</summary>
    public Vector3? SpawnPointPosition(string id) => _spawnPoints?.GetNodeOrNull<Node3D>(id)?.GlobalPosition;

    /// <summary>Whether <paramref name="position"/> lies inside the room's bounds box.</summary>
    public bool Contains(Vector3 position)
    {
        if (_bounds?.GetNodeOrNull<CollisionShape3D>("Shape") is not { Shape: BoxShape3D box } shape) return false;
        var local = shape.GlobalTransform.AffineInverse() * position;
        var half = box.Size / 2f;
        return Mathf.Abs(local.X) <= half.X && Mathf.Abs(local.Y) <= half.Y && Mathf.Abs(local.Z) <= half.Z;
    }

    /// <summary>The room id of <paramref name="enemy"/>, or -1 if the room didn't spawn it.</summary>
    public int IdOf(Enemy enemy)
    {
        foreach (var t in _enemies.Values)
            if (t.Node == enemy) return t.Id;
        return -1;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Quiet) return;
        var tick = WorldClock.Tick;
        ReportLeft();
        foreach (var id in _lost) _flow.EnemyDied(id, tick, _events);
        _lost.Clear();
        if (_trigger is not null)
            foreach (var body in _trigger.GetOverlappingBodies())
                if (body is PlayerController player) _flow.PlayerOnEntryTrigger(player.IsLiving, tick, _events);
        _flow.Update(tick, _events);
        Handle();
        WatchEnemies();
    }

    private void OnEntryGateClosed(RoomGate gate)
    {
        _flow.EntryGateClosed(LivingPlayerInside(), WorldClock.Tick, _events);
        Handle();
    }

    private bool LivingPlayerInside()
    {
        foreach (var player in Players())
            if (PlayerController.IsLivingPlayer(player) && Contains(player.GlobalPosition)) return true;
        return false;
    }

    /// <summary>Acts on the flow's new events, in order. Events raised while acting (a death during a spawn) are handled in the same pass.</summary>
    private void Handle()
    {
        if (_handling) return;
        _handling = true;
        try
        {
            HandlePending();
        }
        finally
        {
            _handling = false;
        }
    }

    private void HandlePending()
    {
        for (var i = 0; i < _events.Count; i++)
        {
            var e = _events[i];
            _history.Add(e);
            switch (e.Kind)
            {
                case RoomEventKind.SealStarted:
                    EntryGate?.Close();
                    break;
                case RoomEventKind.SealCancelled:
                    EntryGate?.Open();
                    break;
                case RoomEventKind.WaveStarted:
                    foreach (var spawn in e.Spawns) Spawn(spawn);
                    break;
                case RoomEventKind.Cleared:
                    EntryGate?.Open();
                    if (_flow.ExitGateOpen) ExitGate?.Open();
                    break;
            }
            FlowEvent?.Invoke(e);
        }
        _events.Clear();
    }

    private void Spawn(RoomSpawn spawn)
    {
        if (!EnemyCatalog.Scenes.TryGetValue(spawn.Kind, out var path) || SceneCache.Load(path)?.Instantiate() is not Enemy enemy)
        {
            // Sanitizing keeps unknown kinds out, so this is a broken scene: count the enemy dead so the room goes on.
            GD.PushError($"[room] {Name}: kind '{spawn.Kind}' has no enemy scene; enemy {spawn.EnemyId} counted dead");
            _lost.Add(spawn.EnemyId);
            return;
        }
        var marker = _spawnPoints!.GetNode<Node3D>(spawn.SpawnPointId);
        var at = ClearSpot(marker.GlobalPosition, enemy);
        enemy.Name = $"{spawn.Kind}_{spawn.EnemyId}";
        // Placed before it is ready, so its own spawn point is the pushed spot.
        var yaw = marker.GlobalRotation.Y;
        enemy.Transform = _enemyParent!.GlobalTransform.AffineInverse() * new Transform3D(new Basis(Vector3.Up, yaw), at);
        var tracked = new Tracked(spawn.EnemyId, spawn.SpawnPointId, enemy, _tuning);
        _enemies[spawn.EnemyId] = tracked;
        tracked.OnDied = (_, worldTick) => OnEnemyDied(tracked, worldTick);
        tracked.OnLeaving = () => OnEnemyLeaving(tracked);
        enemy.Died += tracked.OnDied;
        enemy.TreeExiting += tracked.OnLeaving;
        _enemyParent.AddChild(enemy);
        // Moves it aside if it lands on another enemy's centre (two coincident bodies climb each other).
        enemy.Teleport(at);
    }

    private void OnEnemyDied(Tracked tracked, long worldTick)
    {
        if (tracked.Reported) return;
        tracked.Reported = true;
        EnemyKilled?.Invoke(tracked.Node, worldTick);
        _flow.EnemyDied(tracked.Id, worldTick, _events);
        // Deaths come from the hit pipeline, after this room's tick; the next wave (and its spawns) start now.
        if (IsInsideTree()) Handle();
    }

    /// <summary>
    /// A living enemy leaving the tree: freed without dying (a scene change, a stray free) it counts as dead on the room's
    /// next tick, so the room can't stall. One moved to another parent is back in the tree by then and is kept.
    /// </summary>
    private void OnEnemyLeaving(Tracked tracked)
    {
        if (tracked.Reported || tracked.Node.IsDead || _leaving.Contains(tracked)) return;
        _leaving.Add(tracked);
    }

    private void ReportLeft()
    {
        foreach (var t in _leaving)
        {
            if (t.Reported) continue;
            if (IsInstanceValid(t.Node) && t.Node.IsInsideTree() && !t.Node.IsQueuedForDeletion()) continue;
            t.Reported = true;
            _lost.Add(t.Id);
        }
        _leaving.Clear();
    }

    private void WatchEnemies()
    {
        _watched.Clear();
        _watched.AddRange(_enemies.Values);
        _putBack.Clear();
        foreach (var t in _watched)
        {
            if (t.Reported || !IsInstanceValid(t.Node) || !t.Node.IsInsideTree()) continue;
            var enemy = t.Node;
            if (enemy.IsDead || enemy.IsSpawning)
            {
                t.Stuck.Clear();
                t.Bounds.Clear();
                continue;
            }
            var p = enemy.GlobalPosition;
            var outside = t.Bounds.Step(Contains(p));
            var stuck = t.Stuck.Step(new System.Numerics.Vector2(p.X, p.Z), WantsToWalk(enemy));
            if ((outside || stuck) && PutBack(t)) _putBack.Add(enemy);
        }
        // Raised after the pass, from copies, so a handler may restart the room (Load) safely.
        var loads = _loads;
        foreach (var enemy in _putBack)
        {
            if (_loads != loads) break;
            if (IsInstanceValid(enemy)) EnemyReset?.Invoke(enemy);
        }
        _putBack.Clear();
    }

    private bool WantsToWalk(Enemy enemy)
    {
        if (enemy.GetNodeOrNull<EnemyAI>("AI") is not { Brain: { } brain } ai) return false;
        var p = enemy.GlobalPosition;
        var move = ai.LastOutput.MoveTarget;
        // A hold point may lie beyond a wall: the enemy can only get as near as the walkable floor.
        if (brain.WaitingForSlot && move is { } hold) move = Walkable(enemy, new Vector3(hold.X, p.Y, hold.Y));
        return !enemy.State.Frozen
            && StuckWatch.WantsToWalk(enemy.State.State, brain.Phase, move, new System.Numerics.Vector2(p.X, p.Z), _tuning.StuckDistance);
    }

    /// <summary><paramref name="point"/> snapped onto the enemy's navigation map, flat; unchanged when the map has no regions.</summary>
    private System.Numerics.Vector2 Walkable(Enemy enemy, Vector3 point)
    {
        var map = enemy.GetNodeOrNull<NavigationAgent3D>("NavigationAgent")?.GetNavigationMap() ?? GetWorld3D().NavigationMap;
        if (!map.IsValid || !MapHasRegions(map)) return new System.Numerics.Vector2(point.X, point.Z);
        var snapped = NavigationServer3D.MapGetClosestPoint(map, point);
        return new System.Numerics.Vector2(snapped.X, snapped.Z);
    }

    private bool MapHasRegions(Rid map)
    {
        var iteration = (long)NavigationServer3D.MapGetIterationId(map);
        if (_mapIteration.TryGetValue(map, out var seen) && seen == iteration) return _mapHasRegions[map];
        _mapIteration[map] = iteration;
        return _mapHasRegions[map] = iteration > 0 && NavigationServer3D.MapGetRegions(map).Count > 0;
    }

    /// <summary>
    /// Puts a living enemy back at its spawn point, pushed clear of players: its attack ends (zones too) and it re-picks
    /// its target. Returns whether it was moved.
    /// </summary>
    private bool PutBack(Tracked t)
    {
        var enemy = t.Node;
        if (enemy.GetNodeOrNull<EnemyAI>("AI") is { Brain: { } brain } ai)
        {
            brain.Reset();
            // A shot already fired keeps its line until it lands; only zones still in their lead end.
            ai.CancelZonesInLead();
        }
        enemy.WindupArmor = false;
        var at = ClearSpot(SpawnPointPosition(t.SpawnPointId) ?? enemy.SpawnPoint, enemy);
        if (!enemy.Reposition(at)) return false;
        t.Stuck.Clear();
        t.Bounds.Clear();
        Resets++;
        return true;
    }

    /// <summary>
    /// <paramref name="point"/>, pushed clear of every player onto a spot inside the bounds where <paramref name="enemy"/>'s
    /// body touches no wall, player or other enemy.
    /// </summary>
    private Vector3 ClearSpot(Vector3 point, Enemy enemy)
    {
        _playerSpots.Clear();
        foreach (var player in Players()) _playerSpots.Add(new System.Numerics.Vector2(player.GlobalPosition.X, player.GlobalPosition.Z));
        var y = point.Y;
        var probe = ProbeFor(enemy);
        // Freed here, not by the GC: a shape still waiting for its finalizer at exit is reported as a leaked RID.
        using var query = probe.Query;
        using var fallback = probe.OwnShape;
        var found = SpawnClearance.TryPlace(new System.Numerics.Vector2(point.X, point.Z), _playerSpots, _tuning.SpawnClearance,
            s => SpotFree(new Vector3(s.X, y, s.Y), query, probe.Offset), out var placed, _tuning.SpawnRingStep, _tuning.SpawnMaxPush);
        if (!found) GD.PushWarning($"[room] {Name}: no clear spot near {point}; spawning on the point");
        return new Vector3(placed.X, y, placed.Y);
    }

    /// <summary>
    /// A query for <paramref name="enemy"/>'s own body shape ("Collision"), and that shape's place relative to the enemy's origin.
    /// <c>OwnShape</c> is the fallback shape made here when the enemy has none (null otherwise); the caller disposes it and the query.
    /// </summary>
    private static (PhysicsShapeQueryParameters3D Query, Shape3D? OwnShape, Transform3D Offset) ProbeFor(Enemy enemy)
    {
        var collision = enemy.GetNodeOrNull<CollisionShape3D>("Collision");
        var shape = collision?.Shape;
        var own = shape is null ? new CapsuleShape3D { Radius = FallbackProbeRadius, Height = FallbackProbeHeight } : null;
        shape ??= own;
        var offset = collision?.Transform ?? new Transform3D(Basis.Identity, Vector3.Up * (FallbackProbeHeight / 2f));
        var query = new PhysicsShapeQueryParameters3D
        {
            Shape = shape,
            CollisionMask = SpotBlockers,
            CollideWithAreas = false,
            CollideWithBodies = true,
            Exclude = [enemy.GetRid()],
        };
        return (query, own, offset);
    }

    private bool SpotFree(Vector3 at, PhysicsShapeQueryParameters3D query, Transform3D offset)
    {
        if (!Contains(at + Vector3.Up * 0.5f)) return false;
        // Lifted a little so the floor under it doesn't count.
        query.Transform = new Transform3D(Basis.Identity, at + Vector3.Up * 0.05f) * offset;
        return GetWorld3D().DirectSpaceState.IntersectShape(query, 1).Count == 0;
    }

    private IEnumerable<Node3D> Players()
    {
        foreach (var node in GetTree().GetNodesInGroup(PlayerController.Group))
            if (node is Node3D player && player.IsInsideTree()) yield return player;
    }

    private IEnumerable<RoomGate> Gates()
    {
        if (EntryGate is not null) yield return EntryGate;
        if (ExitGate is not null) yield return ExitGate;
    }
}
