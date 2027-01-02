using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Online.Motion;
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
/// In a networked dungeon it sends the dungeon's player report instead of the town's (<see cref="ReportBuilder"/>: own and view
/// ticks from its estimate of the server's tick, kept by pings, the motor state, the last input frames and the starts), and a forced
/// state from the server moves the player to its pose at once, ending every action (<see cref="PlayerController.Teleport"/>).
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
    private ReportBuilder? _dungeon;
    // The attack and skill frame data by id, as the dungeon server's lookup has it; built at the first forced state.
    private Dictionary<string, ActionTiming>? _actions;

    public SnapshotTimeline Timeline { get; private set; } = new(new PresenceTuning().InterpolationDelayTicks);

    /// <summary>The other players shown.</summary>
    public Node3D Others { get; } = new() { Name = "OtherPlayers" };

    public PresenceTuning Tuning => _tuning;

    public long ReportsSent { get; private set; }

    public long SnapshotsTaken { get; private set; }

    /// <summary>The dungeon's report state; null in town.</summary>
    public ReportBuilder? Dungeon => _dungeon;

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
        if (GetParent() is DungeonRun { Online: true } && _connection.Welcome is { } welcome)
        {
            _dungeon = new ReportBuilder(DungeonMotionData.Load(Tag), _connection.StartPose?.ForcedId ?? 0);
            _dungeon.Clock.Welcome(welcome.ServerTick, _connection.WelcomeLocalTick);
        }
    }

    public override void _ExitTree()
    {
        if (_connection is not null) _connection.MessageReceived -= OnMessage;
        _connection = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        Timeline.Advance(_dungeon?.ViewFloor(Timeline.NewestTick));
        foreach (var (node, track) in _remotes.Values)
            if (track.Sample(Timeline.RenderTick) is { } pose) node.Show(pose);
        SendReport();
    }

    private long? _lastResyncLine;
    private ulong? _lastTickUs;

    private void SendReport()
    {
        if (_connection is null || PlayerController.Local is not { } player || !player.IsNodeReady()) return;
        if (GetParent()?.GetNodeOrNull<PlayerInput>("PlayerInput") is not { } input) return;
        var motor = player.Motor;
        var p = player.GlobalPosition;
        var speed = new Vector2(motor.Velocity.X, motor.Velocity.Z).Length();
        var pose = new PresencePose(p.X, p.Y, p.Z, Mathf.Wrap(motor.Yaw, -Mathf.Pi, Mathf.Pi), PresenceRules.StateOf(motor.State, speed),
            PresenceRules.FlagsOf(motor.Holstered));
        if (_dungeon is null)
        {
            if (_connection.SendPoseReport(_join, pose, ReportedInput.From(input.Frame))) ReportsSent++;
            return;
        }
        var local = _connection.LocalTick;
        // Real time, not ticks: after a long frame the engine runs the missed ticks back to back, and a resync among them would overshoot.
        var now = Time.GetTicksUsec();
        var gap = _lastTickUs is { } lastUs ? now - lastUs : 0;
        _lastTickUs = now;
        var tickUs = 1_000_000UL / (ulong)System.Math.Max(Engine.PhysicsTicksPerSecond, 1);
        var steady = gap >= tickUs / 2 && gap <= (ulong)(_dungeon.OwnTickTolerance + 1) * tickUs;
        if (_connection.Joins == _join && _dungeon.ResyncDue(local, Timeline.NewestTick, steady))
        {
            _connection.SendPing();
            // At most a line a second: a client that can't keep real time resyncs about once a round trip.
            if (_lastResyncLine is not { } line || local - line >= 60)
            {
                GD.Print($"{Tag} own tick {_dungeon.Clock.OwnTick} behind the newest snapshot's {Timeline.NewestTick}: resync ping ({_dungeon.Resyncs} in all)");
                _lastResyncLine = local;
            }
        }
        else if (_connection.Joins == _join && _dungeon.PingDue(local)) _connection.SendPing();
        var timed = motor.State is MotorState.Dodging or MotorState.Attacking;
        if (!_dungeon.ReportDue(timed)) return;
        if (!_dungeon.Started)
            GD.Print($"{Tag} dungeon reports start after {_dungeon.Pongs} pongs{(_dungeon.SyncTimedOut ? " (no samples agreed in time: the lowest estimate's taken)" : "")}");
        var kind = ReportKinds.KindOf(motor.State, motor.Holstered, motor.IsRunning, motor.IsHovering);
        var report = _dungeon.Next(local, timed, Timeline.NewestTick is null ? null : Timeline.RenderTick,
            _tuning.InterpolationDelayTicks, pose, kind, motor.IsGuarding ? MotionFlags.Guarding : MotionFlags.None, ReportedInput.From(input.Frame), Starts(player));
        if (_connection.SendPlayerReport(_join, report)) ReportsSent++;
    }

    // The actions the player's last step started, as a report names them.
    private static List<(StartKind, string)> Starts(PlayerController player)
    {
        var started = new List<(StartKind, string)>();
        var events = player.LastEvents;
        var chain = player.Motor.Chain;
        if ((events & MotorEvents.DodgeStarted) != 0) started.Add((StartKind.Dodge, ""));
        if ((events & MotorEvents.SkillStarted) != 0 && chain.Skill is { } skill) started.Add((StartKind.Skill, skill.Data.Id));
        else if ((events & MotorEvents.AttackStarted) != 0 && chain.Attack is { } attack) started.Add((StartKind.Attack, attack.Id));
        return started;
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
            case Pong pong when _dungeon is not null && _connection is not null:
                _dungeon.Pong(pong.PingSentTick, pong.ReplyTick, _connection.LocalTick);
                break;
            case ForcedStateMessage forced when _dungeon is not null:
                if (!_dungeon.Apply(forced) || PlayerController.Local is not { } player) break;
                var at = new Vector3(forced.Pose.X, forced.Pose.Y, forced.Pose.Z);
                player.Teleport(at, forced.Pose.Yaw);
                // A press buffered before the move would start an action the server refuses (a dodge from a mashed press).
                player.DropBufferedPresses();
                // As would a start inside the spacing the server carries past the move.
                var (dodge, movement, attacks) = player.ReportData();
                _actions ??= DungeonActions.Build(attacks, movement);
                var hold = _dungeon.CarriedHold(dodge, id => _actions.TryGetValue(id, out var timing) ? timing : null);
                player.HoldStarts(hold.DodgeTicks, hold.ActionTicks);
                GD.Print($"{Tag} forced state {forced.Id} from the server: moved to {at}, actions from own tick {forced.CancelFromTick} taken back; "
                    + $"dodges held {hold.DodgeTicks} ticks, attacks and skills {hold.ActionTicks}");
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
