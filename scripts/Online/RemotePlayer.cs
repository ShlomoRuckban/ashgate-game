using Ashgate.Characters;
using Ashgate.Online.Protocol;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// Another player in town as this client shows it: the character model and its name above it, posed from the server's
/// snapshots (<see cref="TownPresenceClient"/>). Presentation only: no body, no input, no hitboxes and no outcome code.
/// The looks are placeholders: holstered the sword and shield sit on the back as the local player's do, a dodge crouches
/// and leans the model forward, and a landing squashes it.
/// </summary>
public partial class RemotePlayer : Node3D
{
    public const string CharacterScene = "res://scenes/kit/Character.tscn";

    /// <summary>Placeholder dodge pose: the model leans forward this far and is squashed to this height.</summary>
    public const float DodgeLeanDegrees = -30f;
    public const float DodgeHeight = 0.7f;
    public const float LandingHeight = 0.88f;

    private Node3D? _visual;
    private HolsterPose? _holster;

    public long PlayerId { get; private set; }

    public string CharacterName { get; private set; } = "";

    /// <summary>The name above the model.</summary>
    public Label3D NameLabel { get; } = new()
    {
        Name = "Name",
        Position = new Vector3(0, 2.25f, 0),
        PixelSize = 0.005f,
        Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
        OutlineSize = 8,
        NoDepthTest = false,
    };

    /// <summary>The pose shown on the latest physics tick (null before the first snapshot that names this player).</summary>
    public PresencePose? ShownPose { get; private set; }

    /// <summary>The placeholder dodge pose is showing.</summary>
    public bool ShowsDodgePose { get; private set; }

    public static string NodeName(long playerId) => $"Remote{playerId}";

    public static RemotePlayer Create(long playerId, string name)
    {
        var node = new RemotePlayer { Name = NodeName(playerId), PlayerId = playerId, CharacterName = name, Visible = false };
        node.NameLabel.Text = name;
        if (SceneCache.Load(CharacterScene)?.Instantiate() is Node3D model)
        {
            model.Name = "Character";
            node.AddChild(model);
            node._visual = model;
            node._holster = new HolsterPose(model.GetNodeOrNull<Node3D>("WeaponSocket"), model.GetNodeOrNull<Node3D>("ShieldSocket"));
        }
        else GD.PushWarning($"[world] {CharacterScene} can't be loaded; {name} shows only as a name");
        node.AddChild(node.NameLabel);
        return node;
    }

    /// <summary>Puts the model where <paramref name="pose"/> says, with its look; it stays hidden until the first one.</summary>
    public void Show(PresencePose pose)
    {
        var first = ShownPose is null;
        ShownPose = pose;
        Position = new Vector3(pose.X, pose.Y, pose.Z);
        Rotation = new Vector3(0, pose.Yaw, 0);
        // Physics interpolation is on: without this the first frame would draw it sliding in from the origin.
        if (first) ResetPhysicsInterpolation();
        Visible = true;
        _holster?.Apply((pose.Flags & PoseFlags.Holstered) != 0);
        ShowsDodgePose = pose.State == PoseState.Dodging;
        if (_visual is null) return;
        var height = pose.State switch
        {
            PoseState.Dodging => DodgeHeight,
            PoseState.Landing => LandingHeight,
            _ => 1f,
        };
        _visual.Scale = new Vector3(1f, height, 1f);
        _visual.Rotation = new Vector3(ShowsDodgePose ? Mathf.DegToRad(DodgeLeanDegrees) : 0f, 0, 0);
    }
}
