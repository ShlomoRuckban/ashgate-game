#if DEBUG
using System.Linq;
using Ashgate.Characters;
using Ashgate.Dev;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// <c>spawn_dummy</c> facing a wall 1.5 m away puts the dummy in front of the
/// wall, not inside or behind it. A dummy spawned outside the room (no floor)
/// falls and is put back at its spawn point once below the kill plane.
/// Debug builds only, like the console.
/// </summary>
public sealed class SpawnDummyFacingWallScenario : Scenario
{
    private const float NorthWallFace = TestRoomLayout.NorthWallFace;
    private const float PlayerZ = NorthWallFace + 1.5f;
    private const float DummyRadius = 0.35f;
    private const int Spawn = 2;
    private const int Outside = 42;
    private const int Last = 160;

    private TrainingDummy? _inFront;
    private TrainingDummy? _outside;
    private float _minOutsideY = float.MaxValue;

    public override string Name => "spawn_dummy_facing_wall";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => DodgeSetup.Place(ctx, new Vector3(0f, 0f, PlayerZ)), "player 1.5 m from the north wall, facing it")
            .Check(Spawn, "spawn_dummy is pulled in front of the wall (3 m ahead would be behind it)", ctx =>
            {
                var result = Console(ctx).Submit("spawn_dummy");
                ctx.Log($"'spawn_dummy' -> {result.Message}");
                _inFront = Newest(ctx);
                var z = _inFront?.GlobalPosition.Z ?? float.NaN;
                return result.Ok && result.Message.Contains("pulled in front of a wall")
                    && z > NorthWallFace + DummyRadius - 0.01f && z < PlayerZ - DummySetup.ContactDistance + 0.01f;
            })
            .Check(Outside - 1, "it stands on the room's floor in front of the wall", _ =>
                _inFront is { } d && d.IsOnFloor() && Mathf.Abs(d.GlobalPosition.Y) < 0.01f
                && d.GlobalPosition.Z > NorthWallFace + DummyRadius - 0.01f && d.Respawns == 0)
            .Check(Outside, "spawn_dummy behind the wall, where there is no floor", ctx =>
            {
                var ok = Console(ctx).Submit("spawn_dummy 0 0 -18").Ok;
                _outside = Newest(ctx);
                return ok && _outside != _inFront && _outside!.SpawnPoint.IsEqualApprox(new Vector3(0, 0, -18));
            });

        for (var f = Outside + 1; f <= Last; f++)
            s.At(f, _ => _minOutsideY = Mathf.Min(_minOutsideY, _outside!.GlobalPosition.Y), "watch the falling dummy");

        s.Check(Last, "it fell below the kill plane, was put back at its spawn point and never fell far past the plane", ctx =>
            {
                ctx.Log($"respawns {_outside!.Respawns}, lowest y {_minOutsideY}");
                return _outside.Respawns >= 1 && _minOutsideY > _outside.KillPlaneY - 1f;
            })
            .End(Last);
    }

    private static DevConsole Console(ScenarioContext ctx) =>
        ctx.Tree.Root.GetNodeOrNull<DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");

    private static TrainingDummy? Newest(ScenarioContext ctx) =>
        ctx.Scene.GetChildren().OfType<TrainingDummy>().LastOrDefault(n => n.Name.ToString().StartsWith("DevDummy"));
}
#endif
