using System;
using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Enemies;
using Ashgate.Rooms;
using Ashgate.World;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// The shared drops on one scene's floor (M6 plan, assumption 9), over the engine-free <see cref="GroundLoot"/>. When any enemy in
/// the scene dies, its kind's table is rolled (<see cref="LootSession.RollDrops"/>: the run's generator in a dungeon run, the
/// session's outside one) and the drops are scattered, with a generator split off that one (one draw per death), inside the enemy's room (the room that spawned
/// it, else the area its death point lies in), moved in from the walls and from the blocked footprints by the drop's size, then
/// settled onto the floor below with a downward ray, so a kill in the air drops to the floor. Every physics tick it gathers each
/// living, not floored player's R press of that tick into one claim (<see cref="GroundLoot.Claim"/>), puts what each claim took
/// into that player's inventory, and shows the local player's outcome on the <see cref="LootHud"/>. Drops stay until picked up
/// or the scene changes. Areas: the rooms' "Bounds" boxes, the <see cref="LootArea"/> nodes (corridors and door gaps) and, only
/// in a scene with no inner walls, the floor rectangle set here; blocked footprints are the box shapes of the bodies in
/// <see cref="BlockedGroup"/> (pillars, ledges). A death outside every area drops everything on the death point, with a pick-up
/// square of the pick-up range around it.
/// </summary>
public partial class GroundDrops : Node3D
{
    public const string BlockedGroup = "loot_blocked";

    /// <summary>The world layer: what drops settle on.</summary>
    private const uint FloorMask = 1u;

    private const float SettleRayUp = 0.5f;
    private const float SettleRayDown = 100f;

    [Export] public GroundLootData? Data { get; set; }

    /// <summary>Whether the scene has one floor-wide rectangle (only a scene with no inner walls: the test room).</summary>
    [Export] public bool HasFloorArea { get; set; }

    /// <summary>The floor rectangle's corners in world X and Z (used when <see cref="HasFloorArea"/> is on).</summary>
    [Export] public Vector2 FloorMin { get; set; } = new(-15, -15);

    [Export] public Vector2 FloorMax { get; set; } = new(15, 15);

    /// <summary>The ground drops of the current scene, if it has any.</summary>
    public static GroundDrops? Current { get; private set; }

    /// <summary>
    /// Set on a networked dungeon's client (<see cref="Online.WorldEntry"/>), where the server decides loot: no death rolls drops
    /// here and no pick-up press makes a claim.
    /// </summary>
    public bool Quiet { get; set; }

    private ItemSession? _session;
    private GroundLoot? _floor;
    private GroundLootTuning _tuning = new();
    private DropLook _look = new();
    private GroundAreas? _areas;
    private readonly List<GroundBounds> _blocked = [];
    private readonly Dictionary<Room, GroundBounds> _roomBounds = [];
    private readonly Dictionary<long, GroundDropView> _views = [];
    private readonly List<GroundClaim> _claims = [];
    private readonly HashSet<long> _claimIds = [];
    private readonly List<string> _problems = [];
    private readonly HashSet<long> _present = [];
    // The scene's players, kept by the tree's node signals so a tick reads no group (which would build an array every tick).
    private readonly List<PlayerController> _players = [];
    private readonly List<long> _gone = [];
    private Mesh? _itemMesh;
    private Material[] _itemMaterials = [];
    private Mesh[] _beamMeshes = [];
    private Material[] _beamMaterials = [];

    /// <summary>Problems found reading <see cref="Data"/> (each also pushed as a warning).</summary>
    public IReadOnlyList<string> Problems => _problems;

    /// <summary>The engine-free floor, on the current loot session (a new session, from a scenario's item list, starts an empty floor).</summary>
    public GroundLoot Floor => EnsureFloor();

    public DropLook Look => _look;

    public LootHud Hud { get; } = new() { Name = "LootHud" };

    /// <summary>The latest tick's claim outcomes, in the order they settled, and that tick (-1 before any).</summary>
    public IReadOnlyList<ClaimOutcome> LastClaims { get; private set; } = [];

    public long LastClaimTick { get; private set; } = -1;

    /// <summary>Raised after a tick's claims settled, with their outcomes.</summary>
    public event Action<IReadOnlyList<ClaimOutcome>>? Claimed;

    /// <summary>Raised after one death's drops landed and settled, with the drops.</summary>
    public event Action<Enemy, IReadOnlyList<GroundDrop>>? Landed;

    /// <summary>The view of drop <paramref name="dropId"/>, or null when it isn't on the floor.</summary>
    public GroundDropView? ViewOf(long dropId) => _views.GetValueOrDefault(dropId);

    public override void _EnterTree()
    {
        Current = this;
        Enemy.AnyDied += OnEnemyDied;
        var tree = GetTree();
        tree.NodeAdded += OnNodeAdded;
        tree.NodeRemoved += OnNodeRemoved;
    }

    public override void _ExitTree()
    {
        Enemy.AnyDied -= OnEnemyDied;
        var tree = GetTree();
        tree.NodeAdded -= OnNodeAdded;
        tree.NodeRemoved -= OnNodeRemoved;
        _players.Clear();
        if (Current == this) Current = null;
    }

    private void OnNodeAdded(Node node)
    {
        if (node is PlayerController player && !_players.Contains(player)) _players.Add(player);
    }

    private void OnNodeRemoved(Node node)
    {
        if (node is PlayerController player) _players.Remove(player);
    }

    public override void _Ready()
    {
        if (Data is null) _problems.Add("no ground loot data; using the defaults");
        _tuning = (Data?.ToTuning() ?? new GroundLootTuning()).Sanitized(out var tuningProblems);
        _problems.AddRange(tuningProblems);
        _look = (Data?.ToLook() ?? new DropLook()).Sanitized(out var lookProblems);
        _problems.AddRange(lookProblems);
        foreach (var p in _problems) GD.PushWarning($"[loot] {Name}: {p}");
        // Players that entered the tree before this node did (the node signals only report later ones).
        foreach (var player in Descendants<PlayerController>(GetTree().Root))
            if (!_players.Contains(player)) _players.Add(player);
        Hud.CueTicks = _look.CueTicks;
        AddChild(Hud);
        BuildLooks();
    }

    public override void _PhysicsProcess(double delta)
    {
        Hud.Step();
        if (Quiet) return;
        var pressed = false;
        foreach (var player in _players)
            if (IsInstanceValid(player) && player.PickUpPressed)
            {
                pressed = true;
                break;
            }
        if (!pressed) return;
        var floor = EnsureFloor();
        _claims.Clear();
        _claimIds.Clear();
        PlayerController? local = null;
        foreach (var player in _players)
        {
            if (!IsInstanceValid(player) || !player.IsInsideTree() || !player.PickUpPressed || !player.CanPickUp) continue;
            if (player.Items is not { } items) continue;
            // Two nodes sharing one id share one inventory: only the first claims (Entities warns about the shared id).
            if (!_claimIds.Add(player.PlayerId)) continue;
            _claims.Add(new GroundClaim(player.PlayerId, items.Inventory, ToNumerics(player.GlobalPosition)));
            if (player == PlayerController.Local) local = player;
        }
        if (_claims.Count == 0) return;
        var tick = WorldClock.Tick;
        var outcomes = floor.Claim(tick, _claims);
        LastClaims = outcomes;
        LastClaimTick = tick;
        SyncViews();
        if (local is not null)
            foreach (var outcome in outcomes)
                if (outcome.PlayerId == local.PlayerId) Cue(outcome);
        Claimed?.Invoke(outcomes);
    }

    /// <summary>
    /// <paramref name="player"/> throws <paramref name="count"/> of the item in inventory slot <paramref name="slot"/> to the floor at
    /// their feet (<see cref="GroundLoot.DropFromInventory(long, Inventory, int, int, System.Numerics.Vector3, GroundBounds, long, out GroundDrop?)"/>),
    /// in the area they stand in, settled like a kill drop. Refused with <see cref="ItemRefusal.NoGroundHere"/> outside every area.
    /// </summary>
    public ItemRefusal Throw(PlayerController player, int slot, int count, out GroundDrop? drop)
    {
        drop = null;
        var floor = EnsureFloor();
        if (player.Items is not { } items) throw new ArgumentException($"player {player.Name} (id {player.PlayerId}) holds no items", nameof(player));
        var feet = player.GlobalPosition;
        if (Areas().AreaAt(feet.X, feet.Z, out _) is not { } area) return ItemRefusal.NoGroundHere;
        var refusal = floor.DropFromInventory(player.PlayerId, items.Inventory, slot, count, ToNumerics(feet), area, WorldClock.Tick, out drop);
        if (refusal != ItemRefusal.None || drop is null) return refusal;
        drop = SettleAndShow(drop);
        return ItemRefusal.None;
    }

    /// <summary>Where a drop request of <paramref name="player"/> lands now: this floor, the player's feet and the floor area there (null on none).</summary>
    public Online.Requests.DropSpot SpotFor(PlayerController player)
    {
        var feet = player.GlobalPosition;
        GroundBounds? area = Areas().AreaAt(feet.X, feet.Z, out _) is { } found ? found : null;
        return new Online.Requests.DropSpot(EnsureFloor(), ToNumerics(feet), area);
    }

    /// <summary>Settles a drop a request laid on this floor (as <see cref="Throw"/> does) and shows it; returns the settled drop.</summary>
    public GroundDrop Show(GroundDrop drop) => SettleAndShow(drop);

    /// <summary>The drops lying in <paramref name="room"/> (their pick-up room is that room's).</summary>
    public int DropsIn(Room room)
    {
        var bounds = RoomBounds(room);
        var drops = EnsureFloor().Drops;
        var count = 0;
        // By index: the read-only view's enumerator is boxed, and this runs every tick while the results banner waits.
        for (var i = 0; i < drops.Count; i++)
            if (drops[i].Room == bounds) count++;
        return count;
    }

    /// <summary><paramref name="room"/>'s floor rectangle: its "Bounds" box in world X and Z, worked out once, so it is the same value on every call.</summary>
    public GroundBounds RoomBounds(Room room)
    {
        if (_roomBounds.TryGetValue(room, out var known)) return known;
        GroundBounds bounds;
        if (room.GetNodeOrNull<CollisionShape3D>("Bounds/Shape") is { Shape: BoxShape3D box } shape) bounds = Footprint(shape.GlobalTransform, box.Size);
        else
        {
            GD.PushWarning($"[loot] {Name}: room {room.Name} has no Bounds box; its drops land on its centre");
            bounds = Point(room.GlobalPosition, 0f);
        }
        return _roomBounds[room] = bounds;
    }

    /// <summary>The scene's floor areas, read once.</summary>
    public GroundAreas Areas()
    {
        if (_areas is not null) return _areas;
        var rooms = new List<GroundBounds>();
        var others = new List<GroundBounds>();
        var root = GetParent() ?? this;
        foreach (var room in Descendants<Room>(root)) rooms.Add(RoomBounds(room));
        foreach (var node in GetTree().GetNodesInGroup(LootArea.Group))
            if (node is LootArea area && root.IsAncestorOf(area)) others.Add(area.Bounds);
        GroundBounds? floor = HasFloorArea
            ? new GroundBounds(Mathf.Min(FloorMin.X, FloorMax.X), Mathf.Min(FloorMin.Y, FloorMax.Y), Mathf.Max(FloorMin.X, FloorMax.X), Mathf.Max(FloorMin.Y, FloorMax.Y))
            : null;
        _blocked.Clear();
        foreach (var node in GetTree().GetNodesInGroup(BlockedGroup))
        {
            if (node is not Node3D body || !root.IsAncestorOf(body)) continue;
            foreach (var shape in Descendants<CollisionShape3D>(body))
                if (shape.Shape is BoxShape3D box) _blocked.Add(Footprint(shape.GlobalTransform, box.Size).Inset(-_look.DropRadius));
        }
        return _areas = new GroundAreas(rooms, others, floor);
    }

    /// <summary>The blocked footprints (moved out by the drop's size) the scatter keeps drops out of.</summary>
    public IReadOnlyList<GroundBounds> Blocked
    {
        get
        {
            Areas();
            return _blocked;
        }
    }

    private void OnEnemyDied(Enemy enemy, long tick)
    {
        if (Quiet || !IsInsideTree() || !IsInstanceValid(enemy) || !enemy.IsInsideTree() || enemy.GetTree() != GetTree()) return;
        var floor = EnsureFloor();
        var rolled = LootSession.RollDrops(enemy.Kind);
        // The scatter redraws places depending on what already lies there, so it gets its own generator: each death costs the
        // roll stream one draw, and picking drops up never changes what later kills roll.
        var scatter = LootSession.Current.GroundLoot.Split();
        if (rolled.Count == 0) return;
        var death = enemy.GlobalPosition;
        var room = PickupRoomFor(enemy, death, out var area);
        var landed = floor.Scatter(scatter, rolled, ToNumerics(death), area, tick, Blocked, room);
        var settled = new List<GroundDrop>(landed.Count);
        foreach (var drop in landed) settled.Add(SettleAndShow(drop));
        Landed?.Invoke(enemy, settled);
    }

    /// <summary>The pick-up room of a death at <paramref name="death"/>, and the scatter area inside it (moved in by the drop's size).</summary>
    private GroundBounds PickupRoomFor(Enemy enemy, Vector3 death, out GroundBounds area)
    {
        var room = AncestorRoom(enemy) is { } spawner ? RoomBounds(spawner) : Areas().AreaAt(death.X, death.Z, out _);
        if (room is { } found)
        {
            area = found.Inset(_look.DropRadius);
            return found;
        }
        // Outside every area: everything lands on the death point, reachable from the pick-up range around it.
        area = Point(death, 0f);
        return Point(death, _tuning.PickupRange);
    }

    private static Room? AncestorRoom(Node node)
    {
        for (var n = node.GetParent(); n is not null; n = n.GetParent())
            if (n is Room room) return room;
        return null;
    }

    /// <summary>Settles <paramref name="drop"/> on the floor below it and shows it; returns the settled drop.</summary>
    private GroundDrop SettleAndShow(GroundDrop drop)
    {
        var floor = EnsureFloor();
        var p = drop.Place;
        var from = new Vector3(p.X, p.Y + SettleRayUp, p.Z);
        using var query = PhysicsRayQueryParameters3D.Create(from, from + Vector3.Down * SettleRayDown, FloorMask);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0) floor.Settle(drop.Id, ((Vector3)hit["position"]).Y);
        else GD.PushWarning($"[loot] {Name}: no floor under drop {drop.Id} at {p}; it stays at the death height");
        var settled = floor.Drops[IndexOf(floor, drop.Id)];
        var view = new GroundDropView();
        var r = (int)settled.Item.Rarity;
        view.Build(settled, _look, _itemMesh!, _itemMaterials[r], _beamMeshes[r], _beamMaterials[r]);
        AddChild(view);
        view.GlobalPosition = new Vector3(settled.Place.X, settled.Place.Y, settled.Place.Z);
        _views[settled.Id] = view;
        return settled;
    }

    private static int IndexOf(GroundLoot floor, long dropId)
    {
        for (var i = 0; i < floor.Drops.Count; i++)
            if (floor.Drops[i].Id == dropId) return i;
        throw new InvalidOperationException($"drop {dropId} isn't on the floor");
    }

    /// <summary>Frees the views of drops no longer on the floor.</summary>
    private void SyncViews()
    {
        _present.Clear();
        foreach (var d in EnsureFloor().Drops) _present.Add(d.Id);
        _gone.Clear();
        foreach (var id in _views.Keys)
            if (!_present.Contains(id)) _gone.Add(id);
        foreach (var id in _gone)
        {
            if (IsInstanceValid(_views[id])) _views[id].QueueFree();
            _views.Remove(id);
        }
    }

    private void Cue(ClaimOutcome outcome)
    {
        switch (outcome.Result)
        {
            case ClaimResult.Took when outcome.From is { } from:
                var name = EnsureFloor().Catalog.TryGet(from.Item.DefinitionId, out var data) && data.Name.Length > 0 ? data.Name : from.Item.DefinitionId;
                Hud.Show(LootHud.PickedUpText(name, from.Item.Rarity.ToString(), outcome.Taken));
                break;
            case ClaimResult.Full:
                Hud.Show(LootHud.FullText);
                break;
        }
    }

    /// <summary>The floor on the current loot session; a new session (another item list) starts an empty one.</summary>
    private GroundLoot EnsureFloor()
    {
        var session = LootSession.Current;
        if (_floor is not null && ReferenceEquals(session, _session)) return _floor;
        foreach (var view in _views.Values)
            if (IsInstanceValid(view)) view.QueueFree();
        _views.Clear();
        _session = session;
        _floor = new GroundLoot(session.Catalog, session.Ids, _tuning);
        return _floor;
    }

    private void BuildLooks()
    {
        var count = DropLook.RarityCount;
        var size = _look.DropRadius * 1.2f;
        _itemMesh = new BoxMesh { Size = new Vector3(size, size, size) };
        _itemMaterials = new Material[count];
        _beamMeshes = new Mesh[count];
        _beamMaterials = new Material[count];
        for (var i = 0; i < count; i++)
        {
            var c = _look.BeamColor((Rarity)i);
            var color = new Color(c.R, c.G, c.B);
            _itemMaterials[i] = new StandardMaterial3D { AlbedoColor = color, EmissionEnabled = true, Emission = color, EmissionEnergyMultiplier = _look.ItemGlow };
            _beamMeshes[i] = new CylinderMesh { TopRadius = _look.BeamRadius, BottomRadius = _look.BeamRadius, Height = _look.BeamHeight((Rarity)i), RadialSegments = 8, Rings = 1 };
            _beamMaterials[i] = new StandardMaterial3D
            {
                AlbedoColor = new Color(c.R, c.G, c.B, _look.BeamAlpha),
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            };
        }
    }

    /// <summary>The X/Z rectangle a box of <paramref name="size"/> under <paramref name="transform"/> covers.</summary>
    public static GroundBounds Footprint(Transform3D transform, Vector3 size)
    {
        var half = size / 2f;
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f })
            {
                var corner = transform * new Vector3(sx * half.X, 0, sz * half.Z);
                minX = Mathf.Min(minX, corner.X);
                maxX = Mathf.Max(maxX, corner.X);
                minZ = Mathf.Min(minZ, corner.Z);
                maxZ = Mathf.Max(maxZ, corner.Z);
            }
        return new GroundBounds(minX, minZ, maxX, maxZ);
    }

    private static GroundBounds Point(Vector3 at, float half) => new(at.X - half, at.Z - half, at.X + half, at.Z + half);

    private static IEnumerable<T> Descendants<T>(Node root) where T : Node
    {
        foreach (var child in root.GetChildren())
        {
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }

    private static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);
}
