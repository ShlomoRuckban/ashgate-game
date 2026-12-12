#if DEBUG
using System.Globalization;
using Ashgate.Combat.Commands;
using Godot;

namespace Ashgate.Dev;

/// <summary>The dev console's cheat commands. Compiled out of release exports.</summary>
public static class DevCheats
{
    public const float MinTimeScale = 0.1f;
    public const float MaxTimeScale = 4f;
    public const string DummyScene = "res://scenes/kit/TrainingDummy.tscn";

    /// <summary>How far in front of the player <c>spawn_dummy</c> puts a dummy, in metres.</summary>
    public const float DummyDistance = 3f;

    private const string NoPlayer = "No player in this scene.";

    public static void Register(CommandRegistry registry, DevConsole console)
    {
        var tree = console.GetTree();

        registry.Register(new ConsoleCommand("teleport", "<x> <y> <z>", "Moves the player to a world position.", args =>
        {
            args.ExpectCount(3);
            var position = ToGodot(args.Vector3(0));
            switch (Player(tree))
            {
                case null:
                    return CommandResult.Error(NoPlayer);
                case IDevCheatTarget target:
                    target.TeleportTo(position);
                    break;
                case Node3D body:
                    body.GlobalPosition = position;
                    if (body is CharacterBody3D character) character.Velocity = Vector3.Zero;
                    break;
                default:
                    return CommandResult.Error("The player is not a 3D node.");
            }
            return CommandResult.Success($"Teleported to {Format(position)}.");
        }));

        registry.Register(new ConsoleCommand("god", "[on|off]", "Player takes no damage. No argument flips it.", args =>
        {
            args.ExpectAtMost(1);
            switch (Player(tree))
            {
                case null:
                    return CommandResult.Error(NoPlayer);
                case IDevCheatTarget target:
                    target.GodMode = args.Toggle(0, target.GodMode);
                    return CommandResult.Success(target.GodMode ? "God mode on." : "God mode off.");
                default:
                    return CommandResult.Error("This player has no god mode yet.");
            }
        }));

        registry.Register(new ConsoleCommand("timescale", "[scale]",
            $"Slows down or speeds up the whole game, physics tick rate included ({Format(MinTimeScale)} to {Format(MaxTimeScale)}, 1 is normal). No argument shows it.", args =>
        {
            args.ExpectAtMost(1);
            if (args.Count == 0) return CommandResult.Success($"Time scale is {Format((float)Engine.TimeScale)}.");
            var scale = args.Float(0);
            if (scale < MinTimeScale || scale > MaxTimeScale)
                throw new CommandArgException($"Time scale must be from {Format(MinTimeScale)} to {Format(MaxTimeScale)}.");
            return CommandResult.Success($"Time scale set to {Format(SetTimeScale(scale))}.");
        }));

        registry.Register(new ConsoleCommand("spawn_dummy", "[x y z]",
            $"Spawns a training dummy at a position, or {Format(DummyDistance)} m in front of the player.", args =>
        {
            args.ExpectCount(0, 3);
            if (tree.CurrentScene is not { } scene) return CommandResult.Error("No scene is loaded.");
            Vector3 position;
            if (args.Count == 3)
            {
                position = ToGodot(args.Vector3(0));
            }
            else if (Player(tree) is Node3D player)
            {
                var forward = -player.GlobalBasis.Z with { Y = 0 };
                position = player.GlobalPosition + (forward.IsZeroApprox() ? Vector3.Forward : forward.Normalized()) * DummyDistance;
            }
            else
            {
                return CommandResult.Error($"{NoPlayer} Give a position: spawn_dummy <x> <y> <z>.");
            }

            if (GD.Load<PackedScene>(DummyScene)?.Instantiate() is not Node3D dummy)
                return CommandResult.Error($"Could not load {DummyScene}.");
            dummy.Name = "DevDummy";
            scene.AddChild(dummy, forceReadableName: true);
            dummy.GlobalPosition = position;
            return CommandResult.Success($"Spawned a training dummy at {Format(position)}.");
        }));

        registry.Register(new ConsoleCommand("hitboxes", "[on|off]", "Shows collision shapes. No argument flips it.", args =>
        {
            args.ExpectAtMost(1);
            console.Hitboxes.Enabled = args.Toggle(0, console.Hitboxes.Enabled);
            return CommandResult.Success(console.Hitboxes.Enabled
                ? $"Hitboxes shown ({console.Hitboxes.Count} shapes)."
                : "Hitboxes hidden.");
        }));
    }

    /// <summary>
    /// True slow or fast motion: the tick rate scales with the time scale, so
    /// every tick is still 1/base s of game time and tick-counted rules (input
    /// buffer, frame data) scale too. Returns the scale actually applied
    /// (rounded to a whole tick rate).
    /// </summary>
    public static float SetTimeScale(float scale)
    {
        var baseRate = GameTime.BaseTicksPerSecond;
        var ticks = Mathf.Max(1, Mathf.RoundToInt(baseRate * scale));
        Engine.PhysicsTicksPerSecond = ticks;
        Engine.TimeScale = (double)ticks / baseRate;
        return (float)Engine.TimeScale;
    }

    private static Node? Player(SceneTree tree) => tree.GetFirstNodeInGroup(IDevCheatTarget.PlayerGroup);

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static string Format(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Format(Vector3 v) => $"({Format(v.X)}, {Format(v.Y)}, {Format(v.Z)})";
}
#endif
