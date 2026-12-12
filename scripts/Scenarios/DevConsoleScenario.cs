#if DEBUG
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Commands;
using Ashgate.Combat.Input;
using Ashgate.Controls;
using Ashgate.Dev;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The dev console opens on its key, blocks gameplay input while open, and
/// runs every cheat command through its registry. Debug builds only, like the console.
/// </summary>
public sealed class DevConsoleScenario : Scenario
{
    public override string Name => "dev_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private DevCheatTestPlayer? _player;
    private float _yaw;

    public override void Build(ScenarioScript s) => s
        .Check(0, "the console exists and starts closed", ctx => Console(ctx) is { IsOpen: false })
        .Check(0, "no cheat tag while every cheat is at its default", ctx => !Console(ctx).CheatTag.Visible)
        .Check(0, "the toggle action is in the InputMap", _ => InputMap.HasAction(DevConsole.ToggleAction))

        // Closed: D moves the character.
        .Press(2, InputActions.MoveRight)
        .Check(3, "with the console closed, D moves right", ctx => Pi(ctx) is { Active: true, Frame.Move.X: > 0.99f })
        .Release(4, InputActions.MoveRight)

        .Tap(6, DevConsole.ToggleAction)
        .Check(7, "the toggle key opens the console", ctx => Console(ctx).IsOpen)
        .Check(7, "its text field has keyboard focus", ctx => Console(ctx).InputField.HasFocus())
        .Check(7, "opening the console turns PlayerInput off", ctx => !Pi(ctx).ReadsKeys)
        .Check(7, "the console shows the cursor", _ => DisplayServer.GetName() == "headless" || Input.MouseMode == Input.MouseModeEnum.Visible)
        .At(7, ctx => _yaw = Cam(ctx).Yaw, "record the camera yaw")
        .MouseMotion(8, new Vector2(200, 0))
        .Check(8, "with the console open, the mouse doesn't turn the camera", ctx => Cam(ctx).LookBlocked && Cam(ctx).Yaw == _yaw)

        // Open: typing must not drive the character.
        .Press(8, InputActions.MoveRight)
        .Check(9, "with the console open, D gives no move", ctx => Pi(ctx) is { Active: false } pi && pi.Frame.Move == System.Numerics.Vector2.Zero)
        .Tap(10, InputActions.Jump)
        .Check(11, "with the console open, Space gives no jump", ctx =>
            Pi(ctx).Frame is { Presses.Count: 0 } f && !f.IsHeld(HeldButtons.Jump) && Pi(ctx).Buffer.Chain(Pi(ctx).Tick).Count == 0)
        .Release(12, InputActions.MoveRight)

        // A command typed into the field and submitted with Enter.
        .At(14, ctx =>
        {
            var field = Console(ctx).InputField;
            field.Text = "timescale 0.5";
            field.EmitSignal(LineEdit.SignalName.TextSubmitted, field.Text);
        }, "submit 'timescale 0.5' in the text field")
        .Check(14, "time scale is 0.5", _ => Mathf.IsEqualApprox(Engine.TimeScale, 0.5))
        // True slow motion: fewer ticks per second, each still 1/60 s of game time, so tick-counted rules slow down too.
        // Checked within one frame: the harness needs one tick per rendered frame, so no frame may pass in slow motion.
        .Check(14, "the corner tag shows the time scale", ctx => Console(ctx).CheatTag is { Visible: true, Text: "CHEATS: time x0.5" })
        .Check(14, "half speed halves the tick rate", _ => Engine.PhysicsTicksPerSecond == 30)
        .Check(14, "each tick still covers 1/60 s of game time", _ =>
            Mathf.IsEqualApprox(Engine.TimeScale / Engine.PhysicsTicksPerSecond, 1.0 / 60))
        .Check(14, "a PlayerInput created in slow motion still gets 0.3 s = 18-tick windows", ctx =>
        {
            var probe = new PlayerInput();
            ctx.Scene.AddChild(probe);
            var window = probe.Buffer.WindowTicks;
            ctx.Scene.RemoveChild(probe);
            probe.QueueFree();
            return window == 18;
        })
        .Check(14, "the console echoed the line and its result", ctx =>
            Console(ctx).Output.TakeLast(2).SequenceEqual(["> timescale 0.5", "Time scale set to 0.5."]))
        .Check(14, "the field is cleared and keeps focus", ctx => Console(ctx).InputField is { Text: "" } f && f.HasFocus())
        .Check(14, "out-of-range time scale is refused", ctx => Fails(ctx, "timescale 0") && Fails(ctx, "timescale 5"))
        .Check(14, "timescale 1 restores scale and tick rate", ctx =>
            Ok(ctx, "timescale 1") && Engine.TimeScale == 1.0 && Engine.PhysicsTicksPerSecond == 60)
        .Check(14, "the corner tag goes away at time scale 1", ctx => !Console(ctx).CheatTag.Visible)

        // No player: take the room's player out of the group for these checks.
        .At(15, ctx => RealPlayer(ctx).RemoveFromGroup(IDevCheatTarget.PlayerGroup), "hide the room's player from the console")
        .Check(15, "teleport without a player says so", ctx => Result(ctx, "teleport 1 0 1") is { Ok: false, Message: "No player in this scene." })
        .Check(15, "god without a player says so", ctx => Result(ctx, "god") is { Ok: false, Message: "No player in this scene." })
        .Check(15, "spawn_dummy without a player needs a position", ctx => Fails(ctx, "spawn_dummy"))
        .Check(15, "spawn_dummy at a position", ctx =>
            Ok(ctx, "spawn_dummy 1 0 -1") && Dummies(ctx).Any(d => d.GlobalPosition.IsEqualApprox(new Vector3(1, 0, -1))))
        .Check(15, "unknown commands and bad arguments are errors", ctx =>
            Fails(ctx, "fly") && Fails(ctx, "teleport 1 2") && Fails(ctx, "teleport a b c"))

        // With a player.
        .At(16, ctx =>
        {
            _player = new DevCheatTestPlayer { Name = "TestPlayer" };
            ctx.Scene.AddChild(_player);
            _player.AddToGroup(IDevCheatTarget.PlayerGroup);
        }, "add a stand-in player")
        .Check(16, "teleport moves the player", ctx =>
            Ok(ctx, "teleport 2 0.5 -1") && _player!.Teleports == 1 && _player.GlobalPosition.IsEqualApprox(new Vector3(2, 0.5f, -1)))
        .Check(16, "the corner tag shows god mode", ctx => Ok(ctx, "god on") && Console(ctx).CheatTag.Text == "CHEATS: god mode" && Ok(ctx, "god off") && !Console(ctx).CheatTag.Visible)
        .Check(16, "god flips god mode, god off turns it off", ctx =>
            Ok(ctx, "god") && _player!.GodMode && Ok(ctx, "god") && !_player.GodMode
            && Ok(ctx, "god on") && _player.GodMode && Ok(ctx, "god off") && !_player.GodMode)
        .Check(16, "spawn_dummy puts a dummy 3 m in front of the player", ctx =>
            Ok(ctx, "spawn_dummy") && Dummies(ctx).Count(d => d.GlobalPosition.IsEqualApprox(new Vector3(2, 0.5f, -4))) == 1)

        // The real player (PlayerController) back in the group, the stand-in out.
        .At(16, ctx =>
        {
            _player!.RemoveFromGroup(IDevCheatTarget.PlayerGroup);
            RealPlayer(ctx).AddToGroup(IDevCheatTarget.PlayerGroup);
        }, "swap the stand-in for the room's player")
        .Check(16, "the room's player is the console's target", ctx =>
            ctx.Tree.GetFirstNodeInGroup(IDevCheatTarget.PlayerGroup) == RealPlayer(ctx) && RealPlayer(ctx) is IDevCheatTarget)
        .Check(16, "teleport moves the room's player, at rest", ctx =>
            Ok(ctx, "teleport 1 0 2") && RealPlayer(ctx).GlobalPosition.IsEqualApprox(new Vector3(1, 0, 2))
            && RealPlayer(ctx).Velocity == Vector3.Zero && RealPlayer(ctx).Motor.Velocity == System.Numerics.Vector3.Zero)
        .Check(16, "god mode reaches the room's player", ctx =>
            Ok(ctx, "god on") && RealPlayer(ctx).GodMode && Ok(ctx, "god off") && !RealPlayer(ctx).GodMode)
        .Check(16, "spawn_dummy lands 3 m ahead of where the player faces, at its feet", ctx =>
        {
            var p = RealPlayer(ctx);
            var yaw = p.Motor.Yaw; // the body started turning toward +X while D was held
            var want = p.GlobalPosition + new Vector3(-Mathf.Sin(yaw), 0, -Mathf.Cos(yaw)) * DevCheats.DummyDistance;
            ctx.Log($"player yaw {yaw:F3}, dummy expected at {want}");
            return yaw < -0.1f && Ok(ctx, "spawn_dummy")
                && Dummies(ctx).Count(d => d.GlobalPosition.IsEqualApprox(want)) == 1;
        })
        .Check(16, "spawn_dummy spawns the dummy body on the enemies layer", ctx =>
            Dummies(ctx) is { Count: 3 } d && d.All(n => n is TrainingDummy { CollisionLayer: TrainingDummy.EnemiesLayer }))

        // Hitboxes: every collision shape in the room gets an overlay, also ones added later.
        .Check(17, "hitboxes on draws every collision shape", ctx =>
        {
            var shapes = Shapes(ctx).Count;
            return shapes > 0 && Ok(ctx, "hitboxes on") && Console(ctx).Hitboxes.Count == shapes
                && Shapes(ctx).All(sh => sh.HasNode(HitboxOverlay.OverlayName));
        })
        .At(17, ctx =>
        {
            var body = new StaticBody3D { Name = "LateBody" };
            body.AddChild(new CollisionShape3D { Shape = new SphereShape3D() });
            ctx.Scene.AddChild(body);
        }, "add a collision shape while hitboxes are on")
        .Screenshot(18, "console_and_hitboxes")
        .Check(18, "the late shape is drawn too", ctx =>
            ctx.Get<Node>("LateBody").GetChild(0).HasNode(HitboxOverlay.OverlayName) && Console(ctx).Hitboxes.Count == Shapes(ctx).Count)
        .Check(17, "the corner tag shows hitboxes", ctx => Console(ctx).CheatTag is { Visible: true, Text: "CHEATS: hitboxes" })
        .Check(19, "hitboxes off removes them", ctx => Ok(ctx, "hitboxes off") && Console(ctx).Hitboxes.Count == 0)
        .Check(19, "and the corner tag", ctx => !Console(ctx).CheatTag.Visible)
        .Check(20, "no overlay nodes are left", ctx => Shapes(ctx).All(sh => !sh.HasNode(HitboxOverlay.OverlayName)))

        // Closing gives the keys back to the character.
        .Tap(22, DevConsole.ToggleAction)
        .Check(23, "the toggle key closes the console", ctx => !Console(ctx).IsOpen && !Console(ctx).InputField.HasFocus())
        .Check(23, "closing the console turns PlayerInput on again", ctx => Pi(ctx).ReadsKeys)
        .MouseMotion(24, new Vector2(200, 0))
        .Check(24, "with the console closed, the mouse turns the camera again", ctx => !Cam(ctx).LookBlocked && Cam(ctx).Yaw != _yaw)
        .Press(24, InputActions.MoveRight)
        .Check(25, "with the console closed again, D moves right", ctx => Pi(ctx) is { Active: true, Frame.Move.X: > 0.99f })
        .Release(26, InputActions.MoveRight)
        .Check(45, "every spawned dummy stands on the floor; the one spawned 0.5 m up has fallen", ctx =>
            Dummies(ctx).All(n => n is TrainingDummy t && t.IsOnFloor() && Mathf.Abs(t.GlobalPosition.Y) < 0.01f))
        .End(45);

    private static DevConsole Console(ScenarioContext ctx) =>
        ctx.Tree.Root.GetNodeOrNull<DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    private static PlayerController RealPlayer(ScenarioContext ctx) => ctx.Get<PlayerController>("Player");

    private static ThirdPersonCamera Cam(ScenarioContext ctx) => ctx.Get<ThirdPersonCamera>("PlayerCamera");

    private static CommandResult Result(ScenarioContext ctx, string line)
    {
        var result = Console(ctx).Submit(line);
        ctx.Log($"'{line}' -> {(result.Ok ? "ok" : "error")}: {result.Message}");
        return result;
    }

    private static bool Ok(ScenarioContext ctx, string line) => Result(ctx, line).Ok;

    private static bool Fails(ScenarioContext ctx, string line) => !Result(ctx, line).Ok;

    private static System.Collections.Generic.List<Node3D> Dummies(ScenarioContext ctx) =>
        ctx.Scene.GetChildren().OfType<Node3D>().Where(n => n.Name.ToString().StartsWith("DevDummy")).ToList();

    private static System.Collections.Generic.List<CollisionShape3D> Shapes(ScenarioContext ctx) =>
        ctx.Scene.FindChildren("*", nameof(CollisionShape3D), true, false).OfType<CollisionShape3D>().ToList();
}
#endif
