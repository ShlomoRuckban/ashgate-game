using System;
using Godot;

namespace Ashgate.Rooms;

public enum GateState
{
    Open,
    Closing,
    Closed,
    Opening,
}

/// <summary>
/// A placeholder gate: a solid slab on "world" that blocks players, enemies and dead bodies. Open, it is raised by its
/// own height into the wall above the doorway; it closes by coming down. While closing, a player or enemy body
/// (<see cref="BlockerMask"/>) in its doorway (where the closed slab will be, or within <see cref="ApproachMargin"/> of it)
/// makes it rise again at its opening speed until the doorway is clear, then it comes down again: nobody ends up inside
/// it, and nobody is pinned under its edge. The room sets its speeds (<see cref="CloseTicks"/>, <see cref="OpenTicks"/>) from its data.
/// It looks see-through (its material) and the camera sweeps through it (<see cref="Characters.ThirdPersonCamera.AddSeeThrough"/>),
/// so a camera behind a closed gate still shows the player; it still blocks sight rays and shots, as walls do.
/// </summary>
public partial class RoomGate : AnimatableBody3D
{
    /// <summary>After the bodies (0) and before hitboxes (100): it looks at where bodies are after this tick's moves.</summary>
    public const int PhysicsPriority = 50;

    /// <summary>"player", "enemies" and "spawning_enemies": the bodies a closing gate waits for.</summary>
    public const uint BlockerMask = (1u << 1) | (1u << 4) | (1u << 5);

    /// <summary>The slab's size: the doorway's width and height, and thinner than the wall it sits in.</summary>
    [Export] public Vector3 Size { get; set; } = new(3.2f, 4f, 0.3f);

    /// <summary>The doorway query is this much narrower and lower than the slab, so the door frame's neighbours don't count.</summary>
    private const float QueryInset = 0.02f;

    private Vector3 _closedPosition;
    private float _progress;
    private PhysicsShapeQueryParameters3D? _query;
    private BoxShape3D? _queryShape;
    private BoxShape3D? _bodyShape;
    private bool _ready;
    private float _approachMargin = new Ashgate.Combat.Rooms.RoomTuning().GateApproachMargin;

    /// <summary>How far beyond the slab, on both sides, the doorway a closing gate keeps clear reaches (the room sets it from its data).</summary>
    public float ApproachMargin
    {
        get => _approachMargin;
        set
        {
            _approachMargin = Mathf.Max(value, 0f);
            if (_queryShape is not null) _queryShape.Size = QuerySize();
        }
    }

    public int CloseTicks { get; set; } = 30;

    public int OpenTicks { get; set; } = 30;

    public GateState State { get; private set; } = GateState.Open;

    /// <summary>How far down it is: 0 open, 1 closed.</summary>
    public float Progress => _progress;

    /// <summary>Closing ticks it rose (or stayed open) because a body was in its doorway.</summary>
    public int TicksYielded { get; private set; }

    /// <summary>Raised on the physics tick it finishes closing.</summary>
    public event Action<RoomGate>? Closed;

    /// <summary>Raised on the physics tick it finishes opening.</summary>
    public event Action<RoomGate>? Opened;

    public override void _Ready()
    {
        SyncToPhysics = false;
        ProcessPhysicsPriority = PhysicsPriority;
        CollisionLayer = 1;
        CollisionMask = 0;
        _closedPosition = Position;
        _queryShape = new BoxShape3D { Size = QuerySize() };
        var shape = GetNodeOrNull<CollisionShape3D>("Collision");
        if (shape is null)
        {
            shape = new CollisionShape3D { Name = "Collision" };
            AddChild(shape);
        }
        _bodyShape = new BoxShape3D { Size = Size };
        shape.Shape = _bodyShape;
        shape.Position = new Vector3(0f, Size.Y / 2f, 0f);
        var mesh = GetNodeOrNull<MeshInstance3D>("Mesh");
        if (mesh is not null && mesh.Mesh is BoxMesh shared)
        {
            // Its own copy: gates instanced from one scene share the mesh resource, and may differ in size.
            var box = (BoxMesh)shared.Duplicate();
            box.Size = Size;
            mesh.Mesh = box;
            mesh.Position = shape.Position;
        }
        _ready = true;
        Place();
        ResetPhysicsInterpolation();
    }

    public override void _EnterTree() => Characters.ThirdPersonCamera.AddSeeThrough(GetRid());

    public override void _ExitTree() => Characters.ThirdPersonCamera.RemoveSeeThrough(GetRid());

    // Godot calls Dispose when the node is freed; left to the GC, a shape can still be waiting for its finalizer at exit
    // and is reported as a leaked RID.
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _query?.Dispose();
            _queryShape?.Dispose();
            _bodyShape?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Starts closing (nothing if closed or closing).</summary>
    public void Close()
    {
        if (State is GateState.Closed or GateState.Closing) return;
        State = GateState.Closing;
    }

    /// <summary>Starts opening (nothing if open or opening).</summary>
    public void Open()
    {
        if (State is GateState.Open or GateState.Opening) return;
        State = GateState.Opening;
    }

    /// <summary>Puts it fully open or closed at once, with no event (a room's starting state).</summary>
    public void SetAt(bool closed)
    {
        State = closed ? GateState.Closed : GateState.Open;
        _progress = closed ? 1f : 0f;
        if (!_ready) return;
        Place();
        ResetPhysicsInterpolation();
    }

    public override void _PhysicsProcess(double delta)
    {
        switch (State)
        {
            case GateState.Closing:
            {
                if (DoorwayOccupied())
                {
                    TicksYielded++;
                    _progress = Mathf.Max(_progress - 1f / Mathf.Max(OpenTicks, 1), 0f);
                    Place();
                    return;
                }
                _progress = Mathf.Min(_progress + 1f / Mathf.Max(CloseTicks, 1), 1f);
                Place();
                if (_progress < 1f) return;
                State = GateState.Closed;
                Closed?.Invoke(this);
                return;
            }
            case GateState.Opening:
                _progress = Mathf.Max(_progress - 1f / Mathf.Max(OpenTicks, 1), 0f);
                Place();
                if (_progress > 0f) return;
                State = GateState.Open;
                Opened?.Invoke(this);
                return;
        }
    }

    /// <summary>The slab's base, in the parent's frame, at <paramref name="progress"/>.</summary>
    private Vector3 PositionAt(float progress) => _closedPosition + Vector3.Up * (Size.Y * (1f - progress));

    private void Place() => Position = PositionAt(_progress);

    private Vector3 QuerySize() => new(Size.X - 2f * QueryInset, Size.Y - 2f * QueryInset, Size.Z + 2f * _approachMargin);

    /// <summary>Whether a player or enemy body is in the doorway: where the closed slab will be, or within <see cref="ApproachMargin"/> of it.</summary>
    private bool DoorwayOccupied()
    {
        if (!IsInsideTree()) return false;
        _query ??= new PhysicsShapeQueryParameters3D
        {
            Shape = _queryShape, CollisionMask = BlockerMask, CollideWithAreas = false, CollideWithBodies = true, Exclude = [GetRid()],
        };
        var parent = GetParentNode3D();
        var local = new Transform3D(Basis, PositionAt(1f) + Basis * new Vector3(0f, Size.Y / 2f, 0f));
        _query.Transform = parent is null ? local : parent.GlobalTransform * local;
        return GetWorld3D().DirectSpaceState.IntersectShape(_query, 1).Count > 0;
    }

    /// <summary>The slab's box in world space as it stands now (for checks that a body is never inside it).</summary>
    public Transform3D SlabTransform => GlobalTransform * new Transform3D(Basis.Identity, new Vector3(0f, Size.Y / 2f, 0f));
}
