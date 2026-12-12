using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the dodge scenarios (default frame data: startup 3, invulnerable 12, recovery 9, 4 m).</summary>
internal static class DodgeSetup
{
    public static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);

    /// <summary>Puts the player at <paramref name="position"/> facing -Z, with the camera looking the same way.</summary>
    public static void Place(ScenarioContext ctx, Vector3 position)
    {
        Player(ctx).Teleport(position);
        PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
    }

    public static bool FramesAreDefault(ScenarioContext ctx) =>
        Player(ctx).Motor.Dodge is { StartupTicks: 3, InvulnerableTicks: 12, RecoveryTicks: 9, Distance: 4f };
}

/// <summary>
/// A forward dodge through a test hitbox that switches on while the player
/// stands in it. Started on time (the invulnerable window covers the
/// activation) it takes no damage; the same dodge started two ticks late is
/// still in startup when the hitbox switches on, takes the hit and is cancelled into a flinch.
/// </summary>
public sealed class DodgeIframesScenario : Scenario
{
    private const int ActiveTicks = 12;
    private const int OnTimeHit = 60;
    private const int LateHit = 160;
    private static readonly Vector3 Start = new(0, 0, 1);

    private Hitbox? _hitbox;
    private long _activationTick;
    private int _avoidedBefore;

    public override string Name => "dodge_iframes";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        // The box spans z = -0.9 to 1.6, so the player (z = 1, radius 0.35) starts inside it and leaves it during the dodge.
        s.At(0, ctx =>
            {
                _hitbox = new Hitbox { Name = "DodgeTestHitbox", Size = new Vector3(1.6f, 1.8f, 2.5f), Position = new Vector3(0, 0, 0.35f), StepsItself = true, ShowVolume = true };
                ctx.Scene.AddChild(_hitbox);
                DodgeSetup.Place(ctx, Start);
                DummySetup.MoveAside(ctx);
            }, "spawn the hitbox, place the player, move the dummy off the dodge path")
            .Check(20, "the player stands in place with the default frame data", ctx =>
                DodgeSetup.FramesAreDefault(ctx) && DodgeSetup.Player(ctx).Motor.State == MotorState.Grounded);

        // On time: dodge 3 ticks before the activation, so invulnerable tick 0 meets it.
        Dodge(s, OnTimeHit - 3, "on_time");
        s.Check(OnTimeHit - 3 + 1, "startup: committed, not invulnerable", ctx =>
                DodgeSetup.Player(ctx).Motor is { State: MotorState.Dodging, DodgePhase: DodgePhase.Startup, IsInvulnerable: false })
            .Check(OnTimeHit - 3 + 1, "overlay: STARTUP 1/3", ctx => Label(ctx) == "STARTUP 1/3")
            .Check(OnTimeHit, "still vulnerable on the last startup tick", ctx => !DodgeSetup.Player(ctx).IsInvulnerable)
            .Check(OnTimeHit + 1, "invulnerable on the tick the hitbox switched on, overlay shows it", ctx =>
                DodgeSetup.Player(ctx).IsInvulnerable && ctx.Get<DodgeOverlay>("DodgeOverlay").ShowingInvulnerable)
            .Check(OnTimeHit + 1, "the hitbox touched the player and the hit was avoided", ctx =>
                DodgeSetup.Player(ctx) is { HitsAvoided: 1, DamageTaken: 0, LastHitOutcome: HitOutcome.Invulnerable } p
                && p.LastHitTick == _activationTick)
            .Check(OnTimeHit + 1, "overlay: INVULNERABLE 1/12", ctx => Label(ctx) == "INVULNERABLE 1/12")
            .Check(OnTimeHit + 4, "overlay: INVULNERABLE 4/12", ctx => Label(ctx) == "INVULNERABLE 4/12")
            .Screenshot(OnTimeHit + 4, "on_time_inside_hitbox")
            .Check(OnTimeHit + 12, "last invulnerable tick", ctx => DodgeSetup.Player(ctx).IsInvulnerable)
            .Check(OnTimeHit + 13, "recovery: vulnerable again, overlay off", ctx =>
                DodgeSetup.Player(ctx).Motor is { DodgePhase: DodgePhase.Recovery, IsInvulnerable: false }
                && !ctx.Get<DodgeOverlay>("DodgeOverlay").ShowingInvulnerable)
            .Check(OnTimeHit + 13, "overlay: RECOVERY 1/9", ctx => Label(ctx) == "RECOVERY 1/9")
            .Check(OnTimeHit + 30, "on time: through the hitbox, 4 m forward, no damage", ctx =>
                DodgeSetup.Player(ctx) is var p && p.DamageTaken == 0 && p.HitsTaken == 0
                && Mathf.Abs(p.GlobalPosition.Z - (Start.Z - 4f)) < 0.01f && Mathf.Abs(p.GlobalPosition.X) < 0.01f
                && p.Motor.State == MotorState.Grounded && !_hitbox!.IsActive);

        // Late: the same dodge two ticks later is in startup when the hitbox switches on.
        s.At(100, ctx => { DodgeSetup.Place(ctx, Start); _avoidedBefore = DodgeSetup.Player(ctx).HitsAvoided; }, "back to the start");
        Dodge(s, LateHit - 1, "late");
        s.Check(LateHit, "late: still in startup as the hitbox switches on", ctx =>
                DodgeSetup.Player(ctx).Motor.DodgePhase == DodgePhase.Startup)
            .Check(LateHit + 1, "late: hit on the activation tick, the dodge cancelled into a flinch", ctx =>
                DodgeSetup.Player(ctx) is { HitsTaken: 1, DamageTaken: 10, LastHitOutcome: HitOutcome.Hit, Flinches: 1 } p
                && p.LastHitTick == _activationTick && p.Motor is { State: MotorState.Flinching, DodgePhase: DodgePhase.None })
            .Screenshot(LateHit + 1, "late_hit")
            .Check(LateHit + 30, "late: hit exactly once, nothing avoided, the dodge didn't carry on", ctx =>
                DodgeSetup.Player(ctx) is var p && p.HitsTaken == 1 && p.DamageTaken == 10 && p.HitsAvoided == _avoidedBefore
                && Mathf.Abs(p.GlobalPosition.Z - Start.Z) < 0.01f && p.Motor.State == MotorState.Grounded)
            .End(LateHit + 30);
    }

    private static string Label(ScenarioContext ctx) => ctx.Get<DodgeOverlay>("DodgeOverlay").ShownPhaseLabel;

    /// <summary>W and a one-tick Shift tap on <paramref name="frame"/>, and the hitbox switching on 3 or 1 ticks later.</summary>
    private void Dodge(ScenarioScript s, int frame, string label)
    {
        var activation = label == "on_time" ? OnTimeHit : LateHit;
        s.Press(frame, InputActions.MoveForward)
            .Tap(frame, InputActions.Dodge)
            .Release(frame + 2, InputActions.MoveForward)
            .At(activation, _ =>
            {
                _activationTick = (long)Engine.GetPhysicsFrames();
                _hitbox!.Activate(ActiveTicks);
            }, $"switch the hitbox on ({label})");
    }
}

/// <summary>
/// The test room's practice strip (2 x 8 m, fires 6 ticks every 2 s) teaches
/// timing: dodging into it lengthwise from outside, the dodge ends inside, so
/// pressing too early leaves the player standing in it when it fires (hit),
/// while a dodge whose invulnerable window covers the firing avoids it.
/// </summary>
public sealed class DodgeHazardTimingScenario : Scenario
{
    private const int Cycle = 120;
    private const int Restart = 100;
    private const int OnTimeFire = Restart + Cycle;
    private const int EarlyFire = Restart + 2 * Cycle;
    private static readonly Vector3 Start = new(TestRoomLayout.StripX, 0, 4.2f);

    private long _fireTick;

    public override string Name => "dodge_hazard_timing";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => DodgeSetup.Place(ctx, Start), "place the player just south of the strip")
            .Check(Restart, "the strip is 2 x 8 m along the east wall and fires every 2 s", ctx =>
                Hazard(ctx) is { Size: var size, CycleTicks: Cycle, ActiveTicks: 6 } h && size.IsEqualApprox(new Vector3(2, 1.8f, 8))
                && h.GlobalPosition.IsEqualApprox(new Vector3(TestRoomLayout.StripX, 0, -0.5f)))
            .At(Restart, ctx => Hazard(ctx).RestartCycle(), "restart the strip's cycle: it fires now and every 120 ticks")
            .Check(Restart + 10, "standing outside the strip: it fired and touched nothing", ctx =>
                DodgeSetup.Player(ctx) is { HitsTaken: 0, HitsAvoided: 0 });

        // On time: the 4th of 12 invulnerable ticks when it fires, already inside the strip.
        Dodge(s, OnTimeFire - 6);
        s.At(OnTimeFire, _ => _fireTick = (long)Engine.GetPhysicsFrames(), "note the firing tick")
            .Check(OnTimeFire + 1, "on time: inside the strip, invulnerable, avoided", ctx =>
                DodgeSetup.Player(ctx) is { HitsAvoided: 1, HitsTaken: 0, LastHitOutcome: HitOutcome.Invulnerable } p
                && p.LastHitTick == _fireTick && Inside(p))
            .Screenshot(OnTimeFire + 9, "strip_on_time")
            .Check(OnTimeFire + 30, "on time: no damage", ctx => DodgeSetup.Player(ctx).DamageTaken == 0);

        // 20 ticks earlier than that: the dodge is over and the player stands in the strip when it fires.
        s.At(EarlyFire - 60, ctx => DodgeSetup.Place(ctx, Start), "back to the start");
        Dodge(s, EarlyFire - 26);
        s.At(EarlyFire, _ => _fireTick = (long)Engine.GetPhysicsFrames(), "note the firing tick")
            .Check(EarlyFire, "early: the dodge is over, standing inside the strip", ctx =>
                DodgeSetup.Player(ctx) is { Motor.State: MotorState.Grounded } p && Inside(p))
            .Check(EarlyFire + 1, "early: hit when it fires", ctx =>
                DodgeSetup.Player(ctx) is { HitsTaken: 1, DamageTaken: 10, HitsAvoided: 1, LastHitOutcome: HitOutcome.Hit } p
                && p.LastHitTick == _fireTick)
            .Screenshot(EarlyFire + 2, "strip_early_hit")
            .End(EarlyFire + 10);
    }

    private static PracticeHazard Hazard(ScenarioContext ctx) => ctx.Get<PracticeHazard>("DodgeHazard");

    /// <summary>The capsule (radius 0.35) is fully within the strip (1 m either side of its centre line, z -4.5 to 3.5).</summary>
    private static bool Inside(PlayerController p) =>
        Mathf.Abs(p.GlobalPosition.X - TestRoomLayout.StripX) < 0.65f && p.GlobalPosition.Z is > -4.15f and < 3.15f;

    private static void Dodge(ScenarioScript s, int frame) => s
        .Press(frame, InputActions.MoveForward)
        .Tap(frame, InputActions.Dodge)
        .Release(frame + 2, InputActions.MoveForward);
}

/// <summary>God mode and invulnerability go through the same rule: in god mode a hit standing still does nothing; off, it lands.</summary>
public sealed class DodgeGodModeScenario : Scenario
{
    private Hitbox? _hitbox;

    public override string Name => "dodge_god_mode";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _hitbox = new Hitbox { Name = "DodgeTestHitbox", Position = new Vector3(0, 0, 1), StepsItself = true, ShowVolume = true };
            ctx.Scene.AddChild(_hitbox);
            DodgeSetup.Place(ctx, new Vector3(0, 0, 1));
        }, "spawn the hitbox on the player")
        .At(20, ctx => { DodgeSetup.Player(ctx).GodMode = true; _hitbox!.Activate(6); }, "god mode on, hitbox on")
        .Check(30, "god mode: no damage, outcome GodMode", ctx =>
            DodgeSetup.Player(ctx) is { DamageTaken: 0, HitsAvoided: 1, LastHitOutcome: HitOutcome.GodMode })
        .At(40, ctx => { DodgeSetup.Player(ctx).GodMode = false; _hitbox!.Activate(6); }, "god mode off, hitbox on")
        .Check(50, "god mode off: the hit lands once", ctx =>
            DodgeSetup.Player(ctx) is { DamageTaken: 10, HitsTaken: 1, LastHitOutcome: HitOutcome.Hit })
        .End(50);
}

/// <summary>
/// Shift alone backsteps, Shift + direction dodges that way (diagonals too),
/// a direction pressed within the lenience after Shift still counts and one
/// pressed later does not; the dodge doesn't turn the body and ignores Jump.
/// </summary>
public sealed class DodgeDirectionsScenario : Scenario
{
    private Vector3 _from;
    private bool _leftFloor;

    public override string Name => "dodge_directions";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        // Backstep: no direction, 4 m back (+Z), facing kept, Jump during the dodge ignored.
        Case(s, 0, new Vector3(0, 0, -1));
        s.Tap(20, InputActions.Dodge)
            .Tap(26, InputActions.Jump);
        for (var f = 21; f <= 50; f++)
            s.At(f, ctx => _leftFloor |= !DodgeSetup.Player(ctx).IsOnFloor(), "track floor contact");
        s.Check(21, "a backstep started", ctx => DodgeSetup.Player(ctx).Motor is { State: MotorState.Dodging, DodgeIsBackstep: true })
            .Screenshot(30, "backstep")
            .Check(50, "backstep: 4 m back, still facing forward, never jumped", ctx =>
                Moved(ctx, new Vector3(0, 0, 4)) && Facing(ctx) && !_leftFloor);

        // Shift + D: 4 m right, facing kept.
        Case(s, 60, new Vector3(-2, 0, 1));
        s.Press(80, InputActions.MoveRight).Tap(80, InputActions.Dodge).Release(81, InputActions.MoveRight)
            .Check(110, "Shift + D: 4 m right, still facing forward", ctx => Moved(ctx, new Vector3(4, 0, 0)) && Facing(ctx));

        // Shift one tick before D: the lenience turns the backstep into a right dodge.
        Case(s, 120, new Vector3(-2, 0, 1));
        s.Tap(140, InputActions.Dodge).Press(141, InputActions.MoveRight).Release(143, InputActions.MoveRight)
            .Check(170, "D one tick after Shift: 4 m right", ctx => Moved(ctx, new Vector3(4, 0, 0)));

        // D five ticks after Shift (lenience 3): stays a backstep.
        Case(s, 180, new Vector3(0, 0, -1));
        s.Tap(200, InputActions.Dodge).Press(205, InputActions.MoveRight).Release(215, InputActions.MoveRight)
            .Check(230, "D five ticks after Shift: still a 4 m backstep", ctx =>
                DodgeSetup.Player(ctx).Motor.DodgeIsBackstep && Moved(ctx, new Vector3(0, 0, 4)));

        // W + D: diagonal.
        Case(s, 240, new Vector3(-2, 0, 2));
        s.Press(260, InputActions.MoveForward).Press(260, InputActions.MoveRight).Tap(260, InputActions.Dodge)
            .Release(261, InputActions.MoveForward).Release(261, InputActions.MoveRight)
            .Check(290, "W + D: 4 m diagonally", ctx => Moved(ctx, new Vector3(1, 0, -1).Normalized() * 4f))
            .End(290);
    }

    private void Case(ScenarioScript s, int frame, Vector3 start) => s
        .At(frame, ctx => { DodgeSetup.Place(ctx, start); _from = start; }, "place the player")
        .Check(frame + 15, "settled", ctx => DodgeSetup.Player(ctx).Motor.State == MotorState.Grounded);

    private bool Moved(ScenarioContext ctx, Vector3 offset) =>
        (DodgeSetup.Player(ctx).GlobalPosition - (_from + offset)).Length() < 0.01f;

    private static bool Facing(ScenarioContext ctx) => Mathf.Abs(MoveMath.WrapAngle(DodgeSetup.Player(ctx).Rotation.Y)) < 0.001f;
}

/// <summary>While the Esc menu is open (it disables <see cref="PlayerInput"/>), Shift does nothing and isn't buffered; once closed it dodges.</summary>
public sealed class DodgeSystemMenuScenario : Scenario
{
    private Vector3 _start;

    public override string Name => "dodge_system_menu";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => { DodgeSetup.Place(ctx, new Vector3(0, 0, 1)); _start = new Vector3(0, 0, 1); }, "place the player")
        .Tap(10, InputActions.SystemMenu)
        .Check(11, "the menu is open", ctx => SystemMenuScenario.Menu(ctx).IsOpen)
        .Press(15, InputActions.MoveRight)
        .Tap(15, InputActions.Dodge)
        .Check(16, "Shift + D with the menu open: no dodge", ctx => DodgeSetup.Player(ctx).Motor.State == MotorState.Grounded)
        .Release(20, InputActions.MoveRight)
        .Tap(22, InputActions.SystemMenu)
        .Check(23, "the menu is closed", ctx => !SystemMenuScenario.Menu(ctx).IsOpen)
        .Check(30, "nothing was buffered and the player never moved", ctx =>
            DodgeSetup.Player(ctx) is { Motor.State: MotorState.Grounded } p && (p.GlobalPosition - _start).Length() < 0.001f)
        .Tap(32, InputActions.Dodge)
        .Check(33, "with the menu closed Shift dodges", ctx => DodgeSetup.Player(ctx).Motor.State == MotorState.Dodging)
        .End(40);
}
