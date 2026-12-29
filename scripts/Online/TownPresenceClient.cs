using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Controls;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The client's side of presence, a child of the town scene while the player is in town (<see cref="TownScene"/>) and of the
/// networked dungeon's scene (<see cref="WorldEntry.EnterDungeon"/>). Each physics tick, after the player moved, it reports the
/// player's pose and input frame to the server the scene was entered on (none once the connection joined another, during a hop); it spawns a
/// <see cref="RemotePlayer"/> for each player the server shows, poses it from the snapshots on a
/// <see cref="SnapshotTimeline"/> (the data's interpolation delay behind the newest snapshot), and frees it when the server
/// hides it. Nothing here decides an outcome.
/// </summary>
public partial class TownPresenceClient : Node
{
    public const string NodeName = "Presence";

    /// <summary>After the player's own step (0) and the hit pipeline's (200), so a report carries the pose of its tick.</summary>
    public const int PhysicsPriority = 250;

    private const string Tag = "[world]";

    private readonly Dictionary<long, (RemotePlayer Node, RemoteTrack Track)> _remotes = [];
    private ClientConnection? _connection;
    private PresenceTuning _tuning = new();
    private int _join;

    public SnapshotTimeline Timeline { get; private set; } = new(new PresenceTuning().InterpolationDelayTicks);

    /// <summary>The other players shown.</summary>
    public Node3D Others { get; } = new() { Name = "OtherPlayers" };

    public PresenceTuning Tuning => _tuning;

    public long ReportsSent { get; private set; }

    public long SnapshotsTaken { get; private set; }

    /// <summary>The node of the shown player <paramref name="playerId"/>, or null.</summary>
    public RemotePlayer? Remote(long playerId) => _remotes.TryGetValue(playerId, out var r) ? r.Node : null;

    public IReadOnlyCollection<long> ShownIds => _remotes.Keys;

    public override void _Ready()
    {
        ProcessPhysicsPriority = PhysicsPriority;
        _tuning = TownPresenceData.Load(Tag);
        Timeline = new SnapshotTimeline(_tuning.InterpolationDelayTicks, _tuning.TimelineEase);
        // Under a plain node, so the others' positions are world positions.
        AddChild(Others);
        _connection = WorldEntry.Connection(GetTree());
        if (_connection is null) return;
        // The scene is entered once its join was answered: its reports go to that server only.
        _join = _connection.Joins;
        _connection.MessageReceived += OnMessage;
    }

    public override void _ExitTree()
    {
        if (_connection is not null) _connection.MessageReceived -= OnMessage;
        _connection = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        Timeline.Advance();
        foreach (var (node, track) in _remotes.Values)
            if (track.Sample(Timeline.RenderTick) is { } pose) node.Show(pose);
        SendReport();
    }

    private void SendReport()
    {
        if (_connection is null || PlayerController.Local is not { } player || !player.IsNodeReady()) return;
        if (GetParent()?.GetNodeOrNull<PlayerInput>("PlayerInput") is not { } input) return;
        var motor = player.Motor;
        var p = player.GlobalPosition;
        var speed = new Vector2(motor.Velocity.X, motor.Velocity.Z).Length();
        var pose = new PresencePose(p.X, p.Y, p.Z, Mathf.Wrap(motor.Yaw, -Mathf.Pi, Mathf.Pi), PresenceRules.StateOf(motor.State, speed),
            PresenceRules.FlagsOf(motor.Holstered));
        if (_connection.SendPoseReport(_join, pose, ReportedInput.From(input.Frame))) ReportsSent++;
    }

    private void OnMessage(IMessage message)
    {
        switch (message)
        {
            case PlayerShownMessage shown when shown.PlayerId != WorldEntry.PlayerId && !_remotes.ContainsKey(shown.PlayerId):
                var node = RemotePlayer.Create(shown.PlayerId, shown.Name);
                _remotes[shown.PlayerId] = (node, new RemoteTrack());
                Others.AddChild(node);
                GD.Print($"{Tag} {shown.Name} (player {shown.PlayerId}) is shown");
                break;
            case PlayerHiddenMessage hidden when _remotes.Remove(hidden.PlayerId, out var gone):
                // Out of the tree at once, so a show of the same player right after gets the node's name.
                Others.RemoveChild(gone.Node);
                gone.Node.QueueFree();
                GD.Print($"{Tag} {gone.Node.CharacterName} (player {hidden.PlayerId}) is no longer shown");
                break;
            case TownSnapshotMessage snapshot:
                if (!Timeline.Arrive(snapshot.ServerTick)) break;
                SnapshotsTaken++;
                foreach (var entry in snapshot.Players)
                    if (_remotes.TryGetValue(entry.PlayerId, out var remote)) remote.Track.Add(snapshot.ServerTick, entry.Pose);
                break;
        }
    }
}
