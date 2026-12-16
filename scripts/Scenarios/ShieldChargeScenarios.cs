using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The shipped shield charge as the scenarios use it: learning it (from level 5), binding it, and a per-frame watch of the
/// dodge and the charge (start and end frames, where the body was, the player's hits by the charge).
/// </summary>
internal sealed class ChargeWatch
{
    public const string ChargeId = "warrior.shield_charge";
    public static readonly string HitId = SkillData.HitId(ChargeId, 1);

    public int DodgeFrame = -1;
    public int DodgeEndFrame = -1;
    public int ChargeFrame = -1;
    public int ChargeEndFrame = -1;
    public int DodgeTickAtCharge = -1;
    public Vector3 AtDodge;
    public Vector3 AtDodgeEnd;
    public Vector3 AtCharge;
    public Vector3 AtChargeEnd;
    public float YawAtCharge;
    public int MpAtCharge = -1;
    public int CooldownAtCharge = -1;
    public bool ArmorAtCharge;
    public bool Halted;
    public int HaltFrame = -1;
    // Least ground speed from the dodge's first invulnerable tick to the charge's last move tick.
    public float MinSpeedOnTheWay = float.PositiveInfinity;
    public int Flinches = -1;
    public readonly List<HitEvent> Hits = [];
    private int _lastDodgeTick = -1;
    private Vector3 _lastPosition;
    private ulong _player;

    public static SkillData Data => SkillCatalog.Current.Skills.SingleOrDefault(s => s.Id == ChargeId) ?? throw new ScenarioFailure($"no shipped skill '{ChargeId}'");

    /// <summary>Learns the charge at level 5 with exactly the points it needs; fails the setup otherwise.</summary>
    public static void Learn(ScenarioContext ctx)
    {
        var record = SkillBench.Progress(ctx);
        var unlock = record.Tree.Unlock(ChargeId, 5, record.Tree.PointsSpent + record.Tree.Data.PointsPerRank);
        if (unlock != SkillTreeResult.Done) throw new ScenarioFailure($"setup: unlocking the charge at level 5: {unlock}");
    }

    public static void Bind(ScenarioContext ctx, int slot)
    {
        if (SkillBench.Progress(ctx).Bar.Assign(slot, ChargeId) != SkillbarResult.Done) throw new ScenarioFailure($"setup: binding the charge to slot {slot}");
    }

    /// <summary>Starts recording the player's resolved hits with the charge's attack id.</summary>
    public void Listen(ScenarioContext ctx)
    {
        _player = DodgeSetup.Player(ctx).GetInstanceId();
        HitPipeline.Instance!.HitResolved += OnHit;
    }

    public void Stop() => HitPipeline.Instance!.HitResolved -= OnHit;

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _player && hit.AttackId == HitId) Hits.Add(hit);
    }

    /// <summary>Call on every watched frame.</summary>
    public void Watch(ScenarioContext ctx)
    {
        var player = DodgeSetup.Player(ctx);
        var motor = player.Motor;
        var dodging = motor.State == MotorState.Dodging;
        if (DodgeFrame < 0 && dodging)
        {
            DodgeFrame = ctx.Frame;
            AtDodge = player.GlobalPosition;
        }
        if (DodgeFrame >= 0 && DodgeEndFrame < 0 && !dodging)
        {
            DodgeEndFrame = ctx.Frame;
            AtDodgeEnd = player.GlobalPosition;
        }
        var charging = motor.State == MotorState.Attacking && motor.Chain.Skill?.Id == ChargeId;
        if (ChargeFrame < 0 && charging)
        {
            ChargeFrame = ctx.Frame;
            DodgeTickAtCharge = _lastDodgeTick;
            // The first frame already shows tick 0's move, so the charge starts where the body was a frame before.
            AtCharge = _lastPosition;
            YawAtCharge = motor.Yaw;
            MpAtCharge = SkillBench.Mp(ctx);
            CooldownAtCharge = SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(ChargeId);
            ArmorAtCharge = motor.HasSuperArmor;
            Flinches = player.Flinches;
        }
        if (charging)
        {
            AtChargeEnd = player.GlobalPosition;
            if (motor.SkillMovesHalted && HaltFrame < 0) HaltFrame = ctx.Frame;
            Halted |= motor.SkillMovesHalted;
        }
        if ((dodging && motor.DodgeTick >= 3) || (charging && motor.Chain.Tick <= 19))
            MinSpeedOnTheWay = Mathf.Min(MinSpeedOnTheWay, new Vector2(motor.Velocity.X, motor.Velocity.Z).Length());
        if (ChargeFrame >= 0 && ChargeEndFrame < 0 && !charging) ChargeEndFrame = ctx.Frame;
        _lastDodgeTick = dodging ? motor.DodgeTick : -1;
        _lastPosition = player.GlobalPosition;
    }

    /// <summary>Metres the body moved on the ground from the charge's first frame to its last.</summary>
    public float ChargeDistance => Flat(AtChargeEnd - AtCharge).Length();

    public static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);

    public string Text() =>
        $"dodge {DodgeFrame}-{DodgeEndFrame}, charge {ChargeFrame}-{ChargeEndFrame} (dodge tick {DodgeTickAtCharge}), charge {ChargeDistance:0.000} m, halted {Halted}, hits {Hits.Count}";
}

/// <summary>An open lane in the test room, x 3, running -Z from z 6: clear of the dummy, the post, the ledge and the archway.</summary>
internal static class ChargeLane
{
    public static readonly Vector3 Start = new(3f, 0f, 6f);

    public static void Place(ScenarioContext ctx)
    {
        DummySetup.MoveAside(ctx);
        DodgeSetup.Place(ctx, Start);
    }
}

/// <summary>Unlearned, W and Shift held long: a normal forward dodge of its full length (4 m, 24 ticks), no charge, no MP.</summary>
public sealed class ShieldChargeUnlearnedDodgesScenario : Scenario
{
    private const int Press = 10;
    private const int Last = 80;
    private readonly ChargeWatch _w = new();
    private int _mp = -1;

    public override string Name => "shield_charge_unlearned_dodges";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                _mp = SkillBench.Mp(ctx);
            }, "player in the open lane, the charge not learned")
            .Check(1, "the charge is in the tree but not learned, and the dodge frames are the defaults", ctx =>
                !SkillBench.Progress(ctx).Tree.IsLearned(ChargeWatch.ChargeId) && DodgeSetup.FramesAreDefault(ctx))
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++) s.At(f, _w.Watch, "watch");
        s.Check(Last, "a plain forward dodge ran its full 24 ticks and covered its 4 m; no charge, no MP spent", ctx =>
            {
                var moved = ChargeWatch.Flat(_w.AtDodgeEnd - _w.AtDodge);
                ctx.Log($"{_w.Text()}, dodge moved {moved}, MP {_mp} -> {SkillBench.Mp(ctx)}");
                return _w.DodgeFrame > 0 && _w.DodgeEndFrame - _w.DodgeFrame == 24 && _w.ChargeFrame < 0
                    && Mathf.Abs(moved.Length() - 4f) < 0.1f && moved.Z < -3.9f && SkillBench.Mp(ctx) == _mp
                    && SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(ChargeWatch.ChargeId) == 0;
            })
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// Learned, W and Shift held: the forward dodge turns into the charge on its tick 17 (the 18-tick threshold), going on
/// along the dodge without stopping in between; the charge pays 15 MP, starts its 360-tick cooldown, has super armor from its first tick and covers its
/// 5 m (within 0.1 m).
/// </summary>
public sealed class ShieldChargeFromLongDodgeScenario : Scenario
{
    private const int Press = 10;
    private const int Last = 100;
    private readonly ChargeWatch _w = new();
    private int _mp = -1;

    public override string Name => "shield_charge_from_long_dodge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
                _mp = SkillBench.Mp(ctx);
            }, "player in the open lane, the charge learned")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (ctx.Frame == _w.ChargeFrame + 10) ctx.Screenshot("shield_charge");
            }, "watch");
        s.Check(Last, "the dodge became the charge on its tick 17, facing along the dodge (-Z)", ctx =>
            {
                ctx.Log(_w.Text());
                return _w.DodgeFrame > 0 && _w.ChargeFrame == _w.DodgeFrame + 17 && _w.DodgeTickAtCharge == 16
                    && Mathf.Abs(Mathf.AngleDifference(_w.YawAtCharge, 0f)) < 0.01f;
            })
            .Check(Last, "it paid 15 MP, started its 360-tick cooldown and had super armor on its first tick", ctx =>
            {
                ctx.Log($"MP {_mp} -> {_w.MpAtCharge}, cooldown {_w.CooldownAtCharge}, armor {_w.ArmorAtCharge}");
                return _w.MpAtCharge == _mp - 15 && _w.CooldownAtCharge == 360 && _w.ArmorAtCharge;
            })
            .Check(Last, "it covered its 5 m straight along -Z and ran its 28 ticks", ctx =>
            {
                var moved = _w.AtChargeEnd - _w.AtCharge;
                ctx.Log($"moved {moved}");
                return Mathf.Abs(_w.ChargeDistance - 5f) < 0.1f && Mathf.Abs(moved.X) < 0.02f && moved.Z < 0f && !_w.Halted
                    && _w.ChargeEndFrame - _w.ChargeFrame == 28;
            })
            .Check(Last, "the body never stopped between the dodge and the charge (ground speed above 10 m/s throughout)", ctx =>
            {
                ctx.Log($"least ground speed {_w.MinSpeedOnTheWay:0.00} m/s");
                return _w.MinSpeedOnTheWay > 10f;
            })
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// Learned: a tap of W and Shift is a normal dodge; then, with the charge on cooldown, W and Shift held long is a normal
/// dodge too; then, in the air (a jump), W and Shift held and the charge's key start nothing while airborne.
/// </summary>
public sealed class ShieldChargeTapCooldownAirScenario : Scenario
{
    private const int Slot = 4;
    private const int Tap = 10;
    private const int Held = 60;
    private const int JumpAt = 120;
    private const int Last = 190;

    private readonly List<(int Frame, string Skill)> _skills = [];
    private int _dodges;
    private int _dodgeEnds;
    private int _mp = -1;
    private bool _airborneAtKey;
    private bool _airDodge;
    private int _landFrame = -1;
    private int _mpAtLanding = -1;
    private int _mpLastFrame = -1;

    public override string Name => "shield_charge_tap_cooldown_air";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _mp = SkillBench.Mp(ctx);
            }, "player in the open lane, the charge learned and on key 4")
            .Press(Tap, InputActions.MoveForward)
            .Tap(Tap, InputActions.Dodge)
            .Release(Tap + 30, InputActions.MoveForward)
            .At(Held - 1, ctx => SkillBench.Progress(ctx).User.Cooldowns.Start(ChargeWatch.ChargeId, 600), "put the charge on cooldown")
            .At(Held - 1, ctx => ChargeLane.Place(ctx), "back to the lane's start")
            .Press(Held, InputActions.MoveForward)
            .Press(Held, InputActions.Dodge)
            .Release(Held + 40, InputActions.MoveForward)
            .Release(Held + 40, InputActions.Dodge)
            .At(JumpAt - 1, ctx =>
            {
                ChargeLane.Place(ctx);
                SkillBench.Progress(ctx).User.Cooldowns.Start(ChargeWatch.ChargeId, 0);
            }, "back to the lane's start, the cooldown over")
            .Tap(JumpAt, InputActions.Jump)
            .At(JumpAt + 8, ctx =>
            {
                _airborneAtKey = !DodgeSetup.Player(ctx).StandsOnFloor;
                ctx.SendNextFrame(InputActions.MoveForward, true);
                ctx.SendNextFrame(InputActions.Dodge, true);
                ctx.SendNextFrame(InputActions.Skill(Slot), true);
            }, "in the air: W, Shift and key 4")
            .At(JumpAt + 10, ctx => ctx.SendNextFrame(InputActions.Skill(Slot), false), "let key 4 go");
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                var events = player.LastEvents;
                if (ctx.Frame > JumpAt + 8 && _landFrame < 0 && player.StandsOnFloor)
                {
                    // MP on the last airborne frame: a key waiting from the air may fire on the landing tick itself.
                    _landFrame = ctx.Frame;
                    _mpAtLanding = _mpLastFrame;
                }
                _mpLastFrame = SkillBench.Mp(ctx);
                if ((events & MotorEvents.SkillStarted) != 0) _skills.Add((ctx.Frame, player.Motor.Chain.Skill?.Id ?? "?"));
                if ((events & MotorEvents.DodgeStarted) != 0)
                {
                    _dodges++;
                    _airDodge |= ctx.Frame > JumpAt && _landFrame < 0;
                }
                if ((events & MotorEvents.DodgeEnded) != 0) _dodgeEnds++;
            }, "count dodges and skills");
        // A skillbar key pressed in the air may still fire on landing (it waits its 18 ticks, M5.2b); only the air counts here.
        s.Check(Last, "two full dodges (the tap and the long press on cooldown) with no skill; in the air no dodge and no skill", ctx =>
            {
                ctx.Log($"dodges {_dodges}, ended {_dodgeEnds}, air dodge {_airDodge}, airborne at the key {_airborneAtKey}, landed {_landFrame}, skills {string.Join(", ", _skills)}, MP {_mp} -> {_mpAtLanding} at landing");
                return _dodges == 2 && _dodgeEnds == 2 && !_airDodge && _airborneAtKey && _landFrame > JumpAt + 8
                    && _skills.All(k => k.Frame >= _landFrame) && _mpAtLanding == _mp;
            })
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// The charge from key 4 with no direction held and the camera turned a quarter left of the body: it goes along the
/// camera's forward (-X), 5 m, facing it.
/// </summary>
public sealed class ShieldChargeKeyCameraForwardScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 10;
    private const int Last = 60;
    private readonly ChargeWatch _w = new();

    public override string Name => "shield_charge_key_camera_forward";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi / 2, Mathf.DegToRad(-15));
            }, "player facing -Z, the camera looking -X, the charge on key 4")
            .Check(Key - 1, "the body still faces -Z", ctx => Mathf.Abs(DodgeSetup.Player(ctx).Motor.Yaw) < 0.01f)
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++) s.At(f, _w.Watch, "watch");
        s.Check(Last, "the charge started from the key, facing the camera's forward, and covered its 5 m along -X", ctx =>
            {
                var moved = _w.AtChargeEnd - _w.AtCharge;
                ctx.Log($"{_w.Text()}, yaw {_w.YawAtCharge:0.000}, moved {moved}");
                return _w.ChargeFrame > 0 && _w.DodgeFrame < 0 && Mathf.Abs(Mathf.AngleDifference(_w.YawAtCharge, Mathf.Pi / 2)) < 0.01f
                    && Mathf.Abs(_w.ChargeDistance - 5f) < 0.1f && moved.X < -4.9f && Mathf.Abs(moved.Z) < 0.02f;
            })
            .End(Last);
    }
}

/// <summary>The charge from a key on the test-room ledge, 1 m from its edge and facing out: it stops at the edge and stays on the ledge.</summary>
public sealed class ShieldChargeStopsAtLedgeScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 20;
    private const int Last = 70;
    private readonly ChargeWatch _w = new();
    private bool _leftLedge;

    public override string Name => "shield_charge_stops_at_ledge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                // Facing +X (yaw -90 degrees), the camera too: the ledge spans x -15 to -13, so its edge is 1 m ahead.
                DodgeSetup.Player(ctx).Teleport(new Vector3(TestRoomLayout.LedgeEdgeX - 1f, TestRoomLayout.LedgeTop + 0.05f, 0), -Mathf.Pi / 2);
                PlayerMovementScenario.Camera(ctx).SetLook(-Mathf.Pi / 2, Mathf.DegToRad(-15));
            }, "stand on the ledge 1 m from the edge, facing out, the charge on key 4")
            .Check(Key - 1, "standing on the ledge", ctx => DodgeSetup.Player(ctx).StandsOnFloor)
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (f > Key && DodgeSetup.Player(ctx).GlobalPosition.Y < TestRoomLayout.LedgeTop - 0.1f) _leftLedge = true;
            }, "watch");
        s.Check(Last, "the charge started and ran out on the ledge: it never went past the edge or dropped off", ctx =>
            {
                var p = DodgeSetup.Player(ctx).GlobalPosition;
                ctx.Log($"{_w.Text()}, end {_w.AtChargeEnd}, now {p}");
                return _w.ChargeFrame > 0 && _w.ChargeEndFrame > 0 && !_leftLedge && _w.AtChargeEnd.X <= TestRoomLayout.LedgeEdgeX
                    && _w.AtChargeEnd.X > TestRoomLayout.LedgeEdgeX - 0.5f && Mathf.Abs(p.Y - TestRoomLayout.LedgeTop) < 0.05f;
            })
            .End(Last);
    }
}

/// <summary>
/// The charge from key 4 across the sparring post's zone: the red swing lands on the charging player inside the super
/// armor for 7 of its 10 (30% resistance), with no flinch, knockback or received freeze, and the charge runs its full 5 m.
/// </summary>
public sealed class ShieldChargeSuperArmorScenario : Scenario
{
    private const int Slot = 4;
    // Before the post's orange swing, which comes after the charge.
    private const int Last = 200;
    private static readonly Vector3 From = new(-5.5f, 0f, 0.9f);

    private readonly ChargeWatch _w = new();
    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private int _keyFrame = -1;
    private int _hpBefore = -1;
    private bool _frozen;

    public override string Name => "shield_charge_super_armor";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                // West of the post's zone, facing +X across it, the camera too.
                DodgeSetup.Player(ctx).Teleport(From, -Mathf.Pi / 2);
                PlayerMovementScenario.Camera(ctx).SetLook(-Mathf.Pi / 2, Mathf.DegToRad(-15));
                _log.Start(ctx, _post);
                _hpBefore = DodgeSetup.Player(ctx).Life.Hp;
            }, "the post's zone ahead on the right line, the charge on key 4");
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "fire the charge in the red warning so the swing lands mid-charge; watch");
        s.Check(Last, "the charge started, and the red swing landed on it inside its super armor for 7 of 10", ctx =>
            {
                var hits = string.Join(", ", _log.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} {h.Hit.Damage} armored {h.Hit.SuperArmored} @{h.Frame}"));
                ctx.Log($"key {_keyFrame}, {_w.Text()}; post hits: {hits}");
                return _w.ChargeFrame > 0 && _log.Hits.Count == 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit, Damage: 7, SuperArmored: true }
                    && _log.Hits[0].Frame > _w.ChargeFrame && _log.Hits[0].Frame <= _w.ChargeFrame + 20;
            })
            .Check(Last, "no flinch, knockdown or received freeze; HP down by 7; the charge ran its full 5 m", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"flinches {player.Flinches}, knockdowns {player.Knockdowns}, frozen {_frozen}, HP {_hpBefore} -> {player.Life.Hp}");
                return player is { Flinches: 0, Knockdowns: 0 } && !_frozen && player.Life.Hp == _hpBefore - 7
                    && Mathf.Abs(_w.ChargeDistance - 5f) < 0.1f && !_w.Halted;
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        _w.Watch(ctx);
        var player = DodgeSetup.Player(ctx);
        if (_w.ChargeFrame > 0 && _w.ChargeEndFrame < 0) _frozen |= player.InHitStop;
        // The red swing lands 16 ticks after this; the charge, started 2 ticks after the key, is then 14 ticks (3.5 m) in.
        if (_keyFrame < 0 && _post!.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 16 } c && c.Swing.Colour == WarningColour.Red)
        {
            _keyFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.Skill(Slot), true);
        }
        if (_keyFrame > 0 && ctx.Frame == _keyFrame + 1) ctx.SendNextFrame(InputActions.Skill(Slot), false);
        if (_log.Hits.Count == 1 && ctx.Frame == _log.Hits[0].Frame) ctx.Screenshot("shield_charge_super_armor");
    }
}

/// <summary>
/// In the enemy arena, W and Shift held at a grunt standing in the lane 0.3 m off its line: the charge pushes it aside
/// (off the line, to the side it stood on) with one hit and runs its full 5 m past it, not stopped by its body.
/// </summary>
public sealed class ShieldChargePushesGruntAsideScenario : Scenario
{
    private const int Press = 50;
    private const int Last = 140;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 6f);
    private static readonly Vector3 GruntAt = new(5.3f, 0f, -2f);

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private Vector3 _gruntAtCharge;
    private float _gruntMaxX;

    public override string Name => "shield_charge_pushes_grunt_aside";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                _w.Listen(ctx);
                _grunt = GruntBench.Spawn(ctx, GruntAt, "Grunt");
            }, "player in the lane, a grunt 8 m ahead and 0.3 m right of the line")
            .Check(Press - 1, "the grunt has spawned and still stands in the lane", ctx =>
            {
                var g = _grunt!;
                ctx.Log($"grunt at {g.GlobalPosition}, spawning {g.IsSpawning}");
                return !g.IsSpawning && Mathf.Abs(g.GlobalPosition.X - GruntAt.X) < 0.5f && Mathf.Abs(g.GlobalPosition.Z - GruntAt.Z) < 1.5f;
            })
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (ctx.Frame == _w.ChargeFrame) _gruntAtCharge = _grunt!.GlobalPosition;
                if (_w.ChargeFrame > 0) _gruntMaxX = Mathf.Max(_gruntMaxX, _grunt!.GlobalPosition.X);
                if (_w.Hits.Count == 1 && ctx.Frame == _w.ChargeFrame + 8) ctx.Screenshot("shield_charge_grunt_aside");
            }, "watch");
        s.Check(Last, "one charge hit landed on the grunt and pushed it aside, to the right of the line (+X), by at least 1.5 m", ctx =>
            {
                ctx.Log($"{_w.Text()}; grunt at the charge {_gruntAtCharge}, farthest x {_gruntMaxX:0.00}; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} {h.Damage} push {h.Push}"))}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1 && _w.Hits[0].Outcome == HitOutcome.Hit && _w.Hits[0].TargetId == _grunt!.GetInstanceId()
                    && _w.Hits[0].Push.X > 0.99f && _gruntMaxX - PlayerAt.X > 1.5f;
            })
            .Check(Last, "the charge ran its full 5 m along -Z past the grunt, never stopped by its body", ctx =>
                Mathf.Abs(_w.ChargeDistance - 5f) < 0.1f && !_w.Halted && _w.AtChargeEnd.Z < _gruntAtCharge.Z)
            .At(Last, _ => _w.Stop(), "stop listening")
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from a key at a grunt standing still on its line, <see cref="Gap"/> m ahead (centre to
/// centre, its AI off, past its spawn grace): one hit pushes it off the line and the charge runs its full 5 m, never halted.
/// </summary>
public abstract class ShieldChargePointBlankGruntScenario : Scenario
{
    private const int Slot = 4;
    // The grunt spawns in for about 46 ticks, then has 20 ticks of spawn grace.
    private const int Key = 80;
    private const int Last = 140;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 6f);

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private float _gruntOffLine;

    protected abstract float Gap { get; }

    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = GruntBench.Spawn(ctx, PlayerAt + new Vector3(0f, 0f, -Gap), "Grunt");
                GruntBench.AI(_grunt).ProcessMode = Node.ProcessModeEnum.Disabled;
            }, $"player in the lane, a grunt {Gap} m ahead on the line with its AI off, the charge on key 4")
            .Check(Key - 1, "the grunt is past its spawn grace and still stands on the line", ctx =>
            {
                var g = _grunt!;
                ctx.Log($"grunt at {g.GlobalPosition}, spawning {g.IsSpawning}, grace {g.SpawnGraceTicksLeft}");
                return !g.IsSpawning && g.SpawnGraceTicksLeft == 0 && Mathf.Abs(g.GlobalPosition.X - PlayerAt.X) < 0.05f
                    && Mathf.Abs(g.GlobalPosition.Z - (PlayerAt.Z - Gap)) < 0.05f;
            })
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (_w.ChargeFrame > 0) _gruntOffLine = Mathf.Max(_gruntOffLine, Mathf.Abs(_grunt!.GlobalPosition.X - PlayerAt.X));
            }, "watch");
        s.Check(Last, "one charge hit pushed the grunt at least 1.5 m off the line", ctx =>
            {
                ctx.Log($"{_w.Text()}; grunt off the line {_gruntOffLine:0.00} m; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} {h.Damage} push {h.Push}"))}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1 && _w.Hits[0].Outcome == HitOutcome.Hit && _w.Hits[0].TargetId == _grunt!.GetInstanceId()
                    && _gruntOffLine >= 1.5f;
            })
            .Check(Last, "the charge was never halted and covered its 5 m (within 0.1 m) in its 28 ticks", _ =>
                !_w.Halted && Mathf.Abs(_w.ChargeDistance - 5f) < 0.1f && _w.ChargeEndFrame - _w.ChargeFrame == 28)
            .At(Last, _ => _w.Stop(), "stop listening")
            .End(Last);
    }
}

public sealed class ShieldChargePointBlankGruntScenario15 : ShieldChargePointBlankGruntScenario
{
    public override string Name => "shield_charge_point_blank_grunt";
    protected override float Gap => 1.5f;
}

public sealed class ShieldChargePointBlankGruntScenario10 : ShieldChargePointBlankGruntScenario
{
    public override string Name => "shield_charge_point_blank_grunt_close";
    protected override float Gap => 1.0f;
}

/// <summary>
/// In the enemy arena, the charge from a key at a heavy standing on its line: the heavy's poise holds (it doesn't move),
/// so the charge stops at its body, well short of its 5 m, skips to its recovery (ending early), and the heavy stays where it stood.
/// </summary>
public sealed class ShieldChargeStopsAtHeavyScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 50;
    private const int Last = 110;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 6f);
    private static readonly Vector3 HeavyAt = new(5f, 0f, 3f);

    private readonly ChargeWatch _w = new();
    private Enemy? _heavy;
    private Vector3 _heavyAtCharge;
    private float _heavyMoved;

    public override string Name => "shield_charge_stops_at_heavy";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                if (SceneCache.Load(HeavyBench.HeavyScene)?.Instantiate() is not Enemy heavy) throw new ScenarioFailure($"{HeavyBench.HeavyScene} is not an Enemy scene");
                heavy.Name = "Heavy";
                ctx.Scene.AddChild(heavy);
                heavy.Teleport(HeavyAt);
                _heavy = heavy;
            }, "player in the lane, a heavy 3 m ahead on the line, the charge on key 4")
            .Check(Key - 1, "the heavy has spawned and still stands on the line", ctx =>
            {
                var h = _heavy!;
                ctx.Log($"heavy at {h.GlobalPosition}, spawning {h.IsSpawning}");
                return !h.IsSpawning && Mathf.Abs(h.GlobalPosition.X - HeavyAt.X) < 0.3f && h.GlobalPosition.Z < PlayerAt.Z - 1.5f;
            })
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (ctx.Frame == _w.ChargeFrame) _heavyAtCharge = _heavy!.GlobalPosition;
                if (_w.ChargeFrame > 0 && _w.ChargeEndFrame < 0) _heavyMoved = Mathf.Max(_heavyMoved, ChargeWatch.Flat(_heavy!.GlobalPosition - _heavyAtCharge).Length());
            }, "watch");
        s.Check(Last, "the charge hit the heavy once without moving it, and stopped at its body", ctx =>
            {
                var gap = ChargeWatch.Flat(_heavyAtCharge - _w.AtChargeEnd).Length();
                ctx.Log($"{_w.Text()}; heavy moved {_heavyMoved:0.000} m; gap to the heavy at the end {gap:0.00} m; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} {h.Damage}"))}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1 && _w.Hits[0].TargetId == _heavy!.GetInstanceId() && _heavyMoved < 0.05f
                    && _w.Halted && _w.ChargeDistance < 3f && gap < 1.5f;
            })
            .Check(Last, "the halted charge skipped to its 8-tick recovery and ended before its 28 ticks", ctx =>
            {
                ctx.Log($"charge frames {_w.ChargeFrame}-{_w.ChargeEndFrame}, halted on frame {_w.HaltFrame}");
                return _w.HaltFrame > 0 && _w.ChargeEndFrame - _w.HaltFrame == 9 && _w.ChargeEndFrame - _w.ChargeFrame < 28;
            })
            .At(Last, _ => _w.Stop(), "stop listening")
            .End(Last);
    }
}
