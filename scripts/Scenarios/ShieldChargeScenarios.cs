using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;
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
    // Where the body was on the dodge's last frame.
    public Vector3 AtDodgeLast;
    public Vector3 AtCharge;
    public Vector3 AtChargeEnd;
    public float YawAtCharge;
    public int MpAtCharge = -1;
    public int CooldownAtCharge = -1;
    public bool ArmorAtCharge;
    public bool Halted;
    public int HaltFrame = -1;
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
        if (dodging) AtDodgeLast = player.GlobalPosition;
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
        if (ChargeFrame >= 0 && ChargeEndFrame < 0 && !charging) ChargeEndFrame = ctx.Frame;
        _lastDodgeTick = dodging ? motor.DodgeTick : -1;
        _lastPosition = player.GlobalPosition;
    }

    /// <summary>Five frames into a charge from a long dodge, lets W and Shift go, so the charge runs alone with no run after it.</summary>
    public static void LetGoDuringCharge(ScenarioContext ctx, ChargeWatch w)
    {
        if (w.ChargeFrame < 0 || ctx.Frame != w.ChargeFrame + 5) return;
        ctx.SendNextFrame(InputActions.MoveForward, false);
        ctx.SendNextFrame(InputActions.Dodge, false);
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
/// Learned, W and Shift held: the forward dodge (its normal 4 m) turns into the charge on its tick 17 (the 18-tick threshold),
/// from its recovery along the dodge; the charge pays 15 MP, starts its 360-tick cooldown, has super armor from its first tick and covers its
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
                ChargeWatch.LetGoDuringCharge(ctx, _w);
                if (ctx.Frame == _w.ChargeFrame + 10) ctx.Screenshot("shield_charge");
            }, "watch; let W and Shift go during the charge, so no run follows");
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
            .Check(Last, "the dodge covered its normal 4 m before the charge started from its recovery", ctx =>
            {
                var dodged = ChargeWatch.Flat(_w.AtCharge - _w.AtDodge).Length();
                ctx.Log($"dodge {dodged:0.000} m before the charge");
                return Mathf.Abs(dodged - 4f) <= 0.05f;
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
        // A skillbar key pressed in the air may still fire on landing (it waits its 18 ticks in the buffer); only the air counts here.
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
/// The charge from a held W+Shift (a long dodge) across the sparring post's zone: the red swing lands on the charging player
/// inside the super armor for 7 of its 10, with no flinch, knockback or received freeze, and the charge runs its full 5 m.
/// </summary>
public sealed class ShieldChargeLongPressSuperArmorScenario : Scenario
{
    private const int Last = 200;
    // 2.5 m west of the key version's start: the 4 m dodge comes first, and the swing lands 8 ticks (2 m) into the charge.
    private static readonly Vector3 From = new(-8f, 0f, 0.9f);

    private readonly ChargeWatch _w = new();
    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private int _pressFrame = -1;
    private bool _released;
    private int _hpBefore = -1;
    private bool _frozen;

    public override string Name => "shield_charge_long_press_super_armor";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeWatch.Learn(ctx);
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                DodgeSetup.Player(ctx).Teleport(From, -Mathf.Pi / 2);
                PlayerMovementScenario.Camera(ctx).SetLook(-Mathf.Pi / 2, Mathf.DegToRad(-15));
                _log.Start(ctx, _post);
                _hpBefore = DodgeSetup.Player(ctx).Life.Hp;
            }, "the post's zone ahead on the right line, the charge learned, no key bound");
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "hold W+Shift in the red warning so the swing lands mid-charge; watch");
        s.Check(Last, "the long dodge became the charge on its tick 17, and the red swing landed on it inside its super armor for 7 of 10", ctx =>
            {
                var hits = string.Join(", ", _log.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} {h.Hit.Damage} armored {h.Hit.SuperArmored} @{h.Frame}"));
                ctx.Log($"W+Shift {_pressFrame}, {_w.Text()}; post hits: {hits}");
                return _w.DodgeFrame > 0 && _w.ChargeFrame == _w.DodgeFrame + 17 && _log.Hits.Count == 1
                    && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit, Damage: 7, SuperArmored: true }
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
        // The red swing lands 27 ticks after this; the dodge starts 2 ticks after the press and the charge 17 after that, so 8 ticks in.
        if (_pressFrame < 0 && _post!.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 27 } c && c.Swing.Colour == WarningColour.Red)
        {
            _pressFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveForward, true);
            ctx.SendNextFrame(InputActions.Dodge, true);
        }
        // Let go during the charge, so no run follows it.
        if (!_released && _w.ChargeFrame > 0 && ctx.Frame == _w.ChargeFrame + 5)
        {
            _released = true;
            ctx.SendNextFrame(InputActions.MoveForward, false);
            ctx.SendNextFrame(InputActions.Dodge, false);
        }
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
                ChargeWatch.LetGoDuringCharge(ctx, _w);
                if (ctx.Frame == _w.ChargeFrame) _gruntAtCharge = _grunt!.GlobalPosition;
                if (_w.ChargeFrame > 0) _gruntMaxX = Mathf.Max(_gruntMaxX, _grunt!.GlobalPosition.X);
                if (_w.Hits.Count == 1 && ctx.Frame == _w.ChargeFrame + 8) ctx.Screenshot("shield_charge_grunt_aside");
            }, "watch; let W and Shift go during the charge, so no run follows");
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

/// <summary>
/// Per-frame record of what reached the player while a halted charge runs out: flinches, knockdowns, a received freeze,
/// and whether the super armor held on every charge frame.
/// </summary>
internal sealed class HaltedChargeArmor
{
    private int _flinches = -1;
    private int _knockdowns = -1;
    public bool Reacted;
    public bool ArmorOnEveryChargeFrame = true;
    public int ArmorFrames;

    /// <summary>Call on every frame after <see cref="ChargeWatch.Watch"/>.</summary>
    public void Watch(ScenarioContext ctx, ChargeWatch w)
    {
        var player = DodgeSetup.Player(ctx);
        if (ctx.Frame == w.ChargeFrame)
        {
            _flinches = player.Flinches;
            _knockdowns = player.Knockdowns;
        }
        if (w.ChargeFrame < 0 || (w.ChargeEndFrame > 0 && ctx.Frame > w.ChargeEndFrame + 1)) return;
        if (w.ChargeEndFrame < 0)
        {
            ArmorOnEveryChargeFrame &= player.Motor.HasSuperArmor;
            if (player.Motor.HasSuperArmor) ArmorFrames++;
        }
        Reacted |= player.Flinches != _flinches || player.Knockdowns != _knockdowns || (player.InHitStop && !player.Motor.HasSuperArmor);
    }

    public string Text(PlayerController player) =>
        $"reacted {Reacted}, armor on every charge frame {ArmorOnEveryChargeFrame} ({ArmorFrames} frames), flinches {player.Flinches}, knockdowns {player.Knockdowns}";
}

/// <summary>
/// In the enemy arena, the charge from a key into a grunt in the unflinchable end of its swing's windup: the hit doesn't
/// move it, so the charge halts at its body and skips to its recovery; the grunt's swing lands in that recovery on the
/// super armor the halt kept, with no reaction from the charge's start up to the frame after it ends.
/// </summary>
public sealed class ShieldChargeIntoGruntWindupScenario : Scenario
{
    private const int Slot = 4;
    private const int Last = 300;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 6f);

    private readonly ChargeWatch _w = new();
    private readonly GruntBench _b = new();
    private readonly HaltedChargeArmor _armor = new();
    private Enemy? _grunt;
    private int _keyFrame = -1;
    private int _keyElapsed = -1;
    private string _atHit = "no hit";
    private bool _hitInTail;

    public override string Name => "shield_charge_into_grunt_windup";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _b.Start(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = GruntBench.Spawn(ctx, PlayerAt + new Vector3(0f, 0f, -3f), "Grunt");
                _grunt.HitReceived += OnGruntHit;
            }, "player facing -Z, a grunt 3 m ahead on the line that walks in and swings, the charge on key 4");
        _b.EveryFrame(s, 1, Last, Watch);
        s.Check(Last, "setup: the charge hit the grunt once inside its windup's unflinchable end, and halted at its body", ctx =>
            {
                ctx.Log($"key {_keyFrame} at windup tick {_keyElapsed}; {_w.Text()}; at the hit: {_atHit}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1 && _hitInTail && _w.Halted && _w.ChargeDistance < 3f;
            })
            .Check(Last, "the grunt's swing landed on the halted charge's recovery, on its super armor", ctx =>
            {
                ctx.Log($"halt {_w.HaltFrame}, charge end {_w.ChargeEndFrame}; swing hits: {string.Join(", ", _b.PlayerHits.Select(h => $"{h.Hit.Outcome} {h.Hit.Damage} armored {h.Hit.SuperArmored} @{h.Frame}"))}");
                return _b.PlayerHits.Count >= 1 && _b.PlayerHits[0].Hit is { Outcome: HitOutcome.Hit, SuperArmored: true }
                    && _b.PlayerHits[0].Frame >= _w.HaltFrame && _b.PlayerHits[0].Frame < _w.ChargeEndFrame;
            })
            .Check(Last, "no flinch, knockdown or received freeze from the charge's start up to the frame after it ends", ctx =>
            {
                ctx.Log(_armor.Text(DodgeSetup.Player(ctx)));
                return _w.ChargeEndFrame > 0 && !_armor.Reacted && _armor.ArmorOnEveryChargeFrame;
            })
            .At(Last, _ =>
            {
                _w.Stop();
                _b.Stop();
                _grunt!.HitReceived -= OnGruntHit;
            }, "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _w.Watch(ctx);
        _armor.Watch(ctx, _w);
        var brain = GruntBench.Brain(_grunt!);
        var tailStart = GruntBench.Swing(_grunt!).WindupTicks - brain.Tuning.UninterruptibleTailTicks + 1;
        // The key reaches gameplay two ticks later and the charge's hit lands on its first tick: inside the tail.
        if (_keyFrame < 0 && brain.Phase == BrainPhase.Windup && brain.WindupElapsed == tailStart - 1 && _grunt!.SpawnGraceTicksLeft == 0)
        {
            _keyFrame = ctx.Frame;
            _keyElapsed = brain.WindupElapsed;
            ctx.SendNextFrame(InputActions.Skill(Slot), true);
        }
        if (_keyFrame > 0 && ctx.Frame == _keyFrame + 1) ctx.SendNextFrame(InputActions.Skill(Slot), false);
    }

    private void OnGruntHit(HitEvent hit)
    {
        if (hit.AttackId != ChargeWatch.HitId || _atHit != "no hit") return;
        var brain = GruntBench.Brain(_grunt!);
        _hitInTail = brain.Phase == BrainPhase.Windup && brain.InUninterruptibleTail && _grunt!.State.Unflinchable;
        _atHit = $"phase {brain.Phase}, windup tick {brain.WindupElapsed}, tail {brain.InUninterruptibleTail}, unflinchable {_grunt!.State.Unflinchable}, pushed {_grunt.State.LastHitPushed}";
    }
}

/// <summary>
/// In the enemy arena, the charge from a key into a grunt still in its spawn grace (its AI off): the hit doesn't move it,
/// so the charge halts at its body; an enemy strike in the halted charge's recovery lands on the super armor the halt kept,
/// with no reaction from the charge's start up to the frame after it ends.
/// </summary>
public sealed class ShieldChargeIntoGruntSpawnGraceScenario : Scenario
{
    private const int Slot = 4;
    private const int Last = 200;
    private const string StrikeId = "scenario_strike_in_recovery";
    private static readonly Vector3 PlayerAt = new(5f, 0f, 6f);
    private static readonly Vector3 StrikeFrom = new(0f, 0f, -1f);

    private readonly ChargeWatch _w = new();
    private readonly HaltedChargeArmor _armor = new();
    private readonly ReactionSetup.HitLog _log = new();
    private Enemy? _grunt;
    private Hitbox? _strike;
    private int _keyFrame = -1;
    private int _graceAtKey = -1;
    private int _strikeFrame = -1;
    private string _atHit = "no hit";
    private bool _hitInGrace;

    public override string Name => "shield_charge_into_grunt_spawn_grace";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = GruntBench.Spawn(ctx, PlayerAt + new Vector3(0f, 0f, -1.5f), "Grunt");
                GruntBench.AI(_grunt).ProcessMode = Node.ProcessModeEnum.Disabled;
                _grunt.HitReceived += OnGruntHit;
                _strike = ReactionSetup.EnemyStrike(ctx, StrikeId, PlayerAt, StrikeFrom, hitStop: 6);
                _log.Start(ctx, _strike);
            }, "player facing -Z, a spawning grunt 1.5 m ahead on the line with its AI off, the charge on key 4");
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "fire the charge in the grunt's spawn grace; strike the player in the recovery; watch");
        s.Check(Last, "setup: the charge hit the grunt once in its spawn grace, and halted at its body", ctx =>
            {
                ctx.Log($"key {_keyFrame} with grace {_graceAtKey}; {_w.Text()}; at the hit: {_atHit}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1 && _hitInGrace && _w.Halted && _w.ChargeDistance < 3f;
            })
            .Check(Last, "the strike landed on the halted charge's recovery, on its super armor", ctx =>
            {
                ctx.Log($"halt {_w.HaltFrame}, strike {_strikeFrame}, charge end {_w.ChargeEndFrame}; hits: {string.Join(", ", _log.Hits.Select(h => $"{h.Hit.Outcome} {h.Hit.Damage} armored {h.Hit.SuperArmored} @{h.Frame}"))}");
                return _log.Hits.Count == 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit, SuperArmored: true }
                    && _log.Hits[0].Frame > _w.HaltFrame && _log.Hits[0].Frame < _w.ChargeEndFrame;
            })
            .Check(Last, "no flinch, knockdown or received freeze from the charge's start up to the frame after it ends", ctx =>
            {
                ctx.Log(_armor.Text(DodgeSetup.Player(ctx)));
                return _w.ChargeEndFrame > 0 && !_armor.Reacted && _armor.ArmorOnEveryChargeFrame;
            })
            .At(Last, _ =>
            {
                _w.Stop();
                _log.Stop();
                _grunt!.HitReceived -= OnGruntHit;
            }, "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        _w.Watch(ctx);
        _armor.Watch(ctx, _w);
        var g = _grunt!;
        if (_keyFrame < 0 && !g.IsSpawning && g.SpawnGraceTicksLeft > 0 && g.SpawnGraceTicksLeft <= 12)
        {
            _keyFrame = ctx.Frame;
            _graceAtKey = g.SpawnGraceTicksLeft;
            ctx.SendNextFrame(InputActions.Skill(Slot), true);
        }
        if (_keyFrame > 0 && ctx.Frame == _keyFrame + 1) ctx.SendNextFrame(InputActions.Skill(Slot), false);
        // Three ticks into the recovery the halt skipped to.
        if (_strikeFrame < 0 && _w.HaltFrame > 0 && ctx.Frame == _w.HaltFrame + 3)
        {
            _strikeFrame = ctx.Frame;
            var at = DodgeSetup.Player(ctx).GlobalPosition;
            _strike!.Position = at + StrikeFrom;
            _strike.Activate(1);
        }
    }

    private void OnGruntHit(HitEvent hit)
    {
        if (hit.AttackId != ChargeWatch.HitId || _atHit != "no hit") return;
        _hitInGrace = _grunt!.SpawnGraceTicksLeft > 0 && _grunt.State.Unflinchable;
        _atHit = $"grace {_grunt.SpawnGraceTicksLeft}, unflinchable {_grunt.State.Unflinchable}, pushed {_grunt.State.LastHitPushed}";
    }
}

/// <summary>
/// In the enemy arena, the charge from a key into an armored grunt (AI off, windup armor on) that is still sliding from
/// an older push: the charge's own hit doesn't move it, so the charge halts at its body though the old slide still runs.
/// </summary>
public sealed class ShieldChargeStopsAtSlidingArmoredGruntScenario : Scenario
{
    private const int Slot = 4;
    // The grunt spawns in for about 46 ticks, then has 20 ticks of spawn grace.
    private const int Key = 80;
    private const int Last = 140;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 6f);

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private string _atHit = "no hit";
    private bool _absorbedWhileSliding;

    public override string Name => "shield_charge_stops_at_sliding_armored_grunt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = GruntBench.Spawn(ctx, PlayerAt + new Vector3(0f, 0f, -2f), "Grunt");
                GruntBench.AI(_grunt).ProcessMode = Node.ProcessModeEnum.Disabled;
                _grunt.HitReceived += OnGruntHit;
            }, "player facing -Z, a grunt 2 m ahead on the line with its AI off, the charge on key 4")
            .At(Key - 2, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
                g.WindupArmor = true;
                // A slow slide toward the player, still running when the charge hits.
                g.State.Drive(new System.Numerics.Vector3(0f, 0f, 0.05f), 60);
            }, "armor the grunt and start an old slow slide on it")
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++) s.At(f, _w.Watch, "watch");
        s.Check(Last, "setup: the charge hit the grunt once, absorbed while its old slide still ran", ctx =>
            {
                ctx.Log($"{_w.Text()}; at the hit: {_atHit}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1 && _absorbedWhileSliding;
            })
            .Check(Last, "the charge halted at the grunt's body, well short of its 5 m", ctx =>
            {
                var gap = ChargeWatch.Flat(_grunt!.GlobalPosition - _w.AtChargeEnd).Length();
                ctx.Log($"gap to the grunt at the end {gap:0.00} m");
                return _w.Halted && _w.ChargeDistance < 2f && gap < 1.5f;
            })
            .At(Last, _ =>
            {
                _w.Stop();
                _grunt!.HitReceived -= OnGruntHit;
            }, "stop listening")
            .End(Last);
    }

    private void OnGruntHit(HitEvent hit)
    {
        if (hit.AttackId != ChargeWatch.HitId || _atHit != "no hit") return;
        var state = _grunt!.State;
        _absorbedWhileSliding = state.DriveTicksLeft > 0 && !state.LastHitPushed;
        _atHit = $"drive ticks left {state.DriveTicksLeft}, pushed {state.LastHitPushed}, unflinchable {state.Unflinchable}, state {state.State}";
    }
}

/// <summary>A grunt on the charge's line with its AI off, and a wall flush against its right side (the side an enemy on the line is knocked to).</summary>
internal static class PinnedGruntSetup
{
    public static readonly Vector3 PlayerAt = new(5f, 0f, 6f);
    public const float GruntRadius = 0.35f;
    public const float PlayerRadius = 0.35f;

    public static Enemy Spawn(ScenarioContext ctx, float gap, bool wall, Action<Enemy>? configure = null)
    {
        var grunt = GruntBench.Spawn(ctx, PlayerAt + new Vector3(0f, 0f, -gap), "Grunt", configure);
        GruntBench.AI(grunt).ProcessMode = Node.ProcessModeEnum.Disabled;
        if (!wall) return grunt;
        var size = new Vector3(0.5f, 3f, 3f);
        var body = new StaticBody3D { Name = "PinWall", Position = new Vector3(PlayerAt.X + GruntRadius + size.X / 2f, size.Y / 2f, PlayerAt.Z - gap), CollisionLayer = 1 };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        body.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size } });
        ctx.Scene.AddChild(body);
        return grunt;
    }

    public static float Distance(ScenarioContext ctx, Enemy grunt) => ChargeWatch.Flat(grunt.GlobalPosition - DodgeSetup.Player(ctx).GlobalPosition).Length();
}

/// <summary>
/// In the enemy arena, the charge from a key at a grunt 3 m ahead on its line with a wall flush on its right: the charge's hit
/// pushes it into the wall, where it can't move, so the charge stops passing through it and halts at its body, never inside it.
/// </summary>
public sealed class ShieldChargePinnedGruntAtWallScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 80;
    private const int Last = 140;

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private Vector3 _gruntAtKey;
    private float _gruntMoved;
    private float _closest = float.PositiveInfinity;
    private float _atHalt = -1f;

    public override string Name => "shield_charge_pinned_grunt_at_wall";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = PinnedGruntSetup.Spawn(ctx, 3f, wall: true);
            }, "player facing -Z, a grunt 3 m ahead on the line with its AI off and a wall on its right, the charge on key 4")
            .At(Key - 1, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
                _gruntAtKey = g.GlobalPosition;
            }, "the grunt is past its spawn grace")
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (ctx.Frame < Key) return;
                _gruntMoved = Mathf.Max(_gruntMoved, ChargeWatch.Flat(_grunt!.GlobalPosition - _gruntAtKey).Length());
                _closest = Mathf.Min(_closest, PinnedGruntSetup.Distance(ctx, _grunt));
                if (ctx.Frame == _w.HaltFrame) _atHalt = PinnedGruntSetup.Distance(ctx, _grunt);
            }, "watch");
        s.Check(Last, "setup: the charge hit the grunt once and the wall kept it from moving", ctx =>
            {
                ctx.Log($"{_w.Text()}; grunt moved {_gruntMoved:0.000} m; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} push {h.Push}"))}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1 && _w.Hits[0].Push.X > 0.99f && _gruntMoved < 0.1f;
            })
            .Check(Last, "the charge halted within 1.2 m of the grunt's front, never closer than the bodies allow", ctx =>
            {
                ctx.Log($"halt frame {_w.HaltFrame}, distance at the halt {_atHalt:0.000} m, closest {_closest:0.000} m");
                return _w.Halted && _atHalt > 0f && _atHalt - PinnedGruntSetup.GruntRadius <= 1.2f
                    && _closest >= PinnedGruntSetup.GruntRadius + PinnedGruntSetup.PlayerRadius - 0.05f;
            })
            .At(Last, _ => _w.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from a key at a grunt 4.9 m ahead on its line with a wall flush on its right: wherever the
/// charge ends next to the pinned grunt, the player isn't popped out of it (at most 0.05 m a frame from the charge's end to 10 frames later).
/// </summary>
public sealed class ShieldChargeEndsBesidePinnedGruntScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 80;
    private const int Last = 150;

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private Vector3 _last;
    private float _maxStep;
    private float _atEnd = -1f;

    public override string Name => "shield_charge_ends_beside_pinned_grunt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = PinnedGruntSetup.Spawn(ctx, 4.9f, wall: true);
            }, "player facing -Z, a grunt 4.9 m ahead on the line with its AI off and a wall on its right, the charge on key 4")
            .At(Key - 1, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
            }, "the grunt is past its spawn grace")
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                var p = DodgeSetup.Player(ctx).GlobalPosition;
                if (_w.ChargeEndFrame > 0 && ctx.Frame == _w.ChargeEndFrame) _atEnd = PinnedGruntSetup.Distance(ctx, _grunt!);
                // The end frame is the first one free of the charge, where the pass-through ends.
                if (_w.ChargeEndFrame > 0 && ctx.Frame >= _w.ChargeEndFrame && ctx.Frame <= _w.ChargeEndFrame + 10)
                    _maxStep = Mathf.Max(_maxStep, ChargeWatch.Flat(p - _last).Length());
                _last = p;
            }, "watch");
        s.Check(Last, "setup: the charge hit the grunt and ended", ctx =>
            {
                ctx.Log($"{_w.Text()}; distance to the grunt at the end {_atEnd:0.000} m");
                return _w.ChargeFrame > 0 && _w.ChargeEndFrame > 0 && _w.Hits.Count == 1 && _w.ChargeEndFrame + 10 < Last;
            })
            .Check(Last, "from the charge's end to 10 frames later the player moves at most 0.05 m a frame", ctx =>
            {
                ctx.Log($"largest step after the end {_maxStep:0.000} m");
                return _maxStep <= 0.05f;
            })
            .At(Last, _ => _w.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from a key at a downed grunt 2 m ahead on its line (AI off, launched and landed): attacks
/// pass over a downed target, so the charge lands no hit and isn't halted; the grunt's body (still upright for collisions)
/// stops it at the bodies' touching distance, and the charge runs out its 28 ticks there. Today's behaviour, pinned.
/// </summary>
public sealed class ShieldChargeIntoDownedGruntScenario : Scenario
{
    private const int Slot = 4;
    private const int Launch = 80;
    private const int Last = 220;

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private int _keyFrame = -1;
    private string _atKey = "";
    private string _atEnd = "";
    private float _distanceAtEnd = -1f;

    public override string Name => "shield_charge_into_downed_grunt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = PinnedGruntSetup.Spawn(ctx, 2f, wall: false);
            }, "player facing -Z, a grunt 2 m ahead on the line with its AI off, the charge on key 4")
            .At(Launch, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
                g.State.Launch();
            }, "launch the grunt so it lands downed");
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                var g = _grunt!;
                if (_keyFrame < 0 && ctx.Frame > Launch && g.State.State == Ashgate.Combat.Targets.TargetState.Downed)
                {
                    _keyFrame = ctx.Frame;
                    _atKey = $"grunt {g.State.State} for {g.State.StateTicksLeft} more ticks, {PinnedGruntSetup.Distance(ctx, g):0.00} m away";
                    ctx.SendNextFrame(InputActions.Skill(Slot), true);
                }
                if (_keyFrame > 0 && ctx.Frame == _keyFrame + 1) ctx.SendNextFrame(InputActions.Skill(Slot), false);
                if (_w.ChargeEndFrame > 0 && ctx.Frame == _w.ChargeEndFrame)
                {
                    _distanceAtEnd = PinnedGruntSetup.Distance(ctx, g);
                    _atEnd = $"grunt {g.State.State}, {_distanceAtEnd:0.00} m away";
                }
            }, "fire the charge once the grunt lies downed; watch");
        s.Check(Last, "setup: the grunt lay downed when the charge was fired, and stayed down through it", ctx =>
            {
                ctx.Log($"key {_keyFrame}: {_atKey}; at the end: {_atEnd}; {_w.Text()}; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} {h.Damage}"))}");
                return _keyFrame > 0 && _w.ChargeFrame > 0 && _w.ChargeEndFrame > 0 && _atEnd.StartsWith("grunt Downed");
            })
            .Check(Last, "no hit and no halt: the grunt's body stopped the charge at touching distance, and it ran its 28 ticks", _ =>
                _w.Hits.Count == 0 && !_w.Halted && _w.ChargeDistance < 1.5f && _w.ChargeEndFrame - _w.ChargeFrame == 28
                && Mathf.Abs(_distanceAtEnd - (PinnedGruntSetup.GruntRadius + PinnedGruntSetup.PlayerRadius)) < 0.05f)
            .At(Last, _ => _w.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from a key at a grunt <see cref="Gap"/> m ahead on its line (centre to centre) with a wall
/// flush on its right: the hit pushes it into the wall, so the charge halts at it and never passes it.
/// </summary>
public abstract class ShieldChargePointBlankPinnedGruntScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 80;
    private const int Last = 140;

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private float _minAhead = float.PositiveInfinity;

    protected abstract float Gap { get; }

    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = PinnedGruntSetup.Spawn(ctx, Gap, wall: true);
            }, $"player facing -Z, a grunt {Gap} m ahead on the line with its AI off and a wall on its right, the charge on key 4")
            .At(Key - 1, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
            }, "the grunt is past its spawn grace")
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (ctx.Frame >= Key) _minAhead = Mathf.Min(_minAhead, DodgeSetup.Player(ctx).GlobalPosition.Z - _grunt!.GlobalPosition.Z);
            }, "watch");
        s.Check(Last, "setup: the charge hit the grunt once", ctx =>
            {
                ctx.Log($"{_w.Text()}; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} push {h.Push}"))}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1;
            })
            .Check(Last, "the charge halted, and the player stayed in front of the grunt (its Z greater) throughout", ctx =>
            {
                ctx.Log($"least player Z minus grunt Z {_minAhead:0.000} m, halted on frame {_w.HaltFrame}");
                return _w.Halted && _minAhead > 0f;
            })
            .At(Last, _ => _w.Stop(), "stop listening")
            .End(Last);
    }
}

public sealed class ShieldChargePointBlankPinnedGruntScenario10 : ShieldChargePointBlankPinnedGruntScenario
{
    public override string Name => "shield_charge_point_blank_pinned_grunt_10";
    protected override float Gap => 1.0f;
}

public sealed class ShieldChargePointBlankPinnedGruntScenario12 : ShieldChargePointBlankPinnedGruntScenario
{
    public override string Name => "shield_charge_point_blank_pinned_grunt_12";
    protected override float Gap => 1.2f;
}

public sealed class ShieldChargePointBlankPinnedGruntScenario14 : ShieldChargePointBlankPinnedGruntScenario
{
    public override string Name => "shield_charge_point_blank_pinned_grunt_14";
    protected override float Gap => 1.4f;
}

/// <summary>
/// In the enemy arena, W and Shift held at a grunt 3.5 m ahead with a wall flush on its right: the dodge stops at its body,
/// the charge follows from there, and its hit pushes the grunt into the wall, so the charge halts and never passes it.
/// </summary>
public sealed class ShieldChargeFromDodgeIntoPinnedGruntScenario : Scenario
{
    private const int Press = 80;
    private const int Last = 150;

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private float _minAhead = float.PositiveInfinity;

    public override string Name => "shield_charge_from_dodge_into_pinned_grunt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                _w.Listen(ctx);
                _grunt = PinnedGruntSetup.Spawn(ctx, 3.5f, wall: true);
            }, "player facing -Z, a grunt 3.5 m ahead on the line with its AI off and a wall on its right, the charge learned")
            .At(Press - 1, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
            }, "the grunt is past its spawn grace")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (ctx.Frame >= Press) _minAhead = Mathf.Min(_minAhead, DodgeSetup.Player(ctx).GlobalPosition.Z - _grunt!.GlobalPosition.Z);
            }, "watch");
        s.Check(Last, "setup: the dodge turned into the charge, which hit the grunt once", ctx =>
            {
                ctx.Log($"{_w.Text()}; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} push {h.Push}"))}");
                return _w.ChargeFrame > 0 && _w.Hits.Count == 1;
            })
            .Check(Last, "the charge halted, and the player never passed the grunt (its Z stayed greater)", ctx =>
            {
                ctx.Log($"least player Z minus grunt Z {_minAhead:0.000} m, halted on frame {_w.HaltFrame}");
                return _w.Halted && _minAhead > 0f;
            })
            .At(Last, _ => _w.Stop(), "stop listening")
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// The charge learned and ready, W and Shift pressed together and Shift let go one tick short of the long press: a plain
/// forward dodge of its normal 4 m (within 0.05 m), no charge and no MP spent.
/// </summary>
public sealed class DodgeLengthConstantWithChargeLearnedScenario : Scenario
{
    private const int Press = 50;
    private const int Let = 67;
    private const int Last = 110;
    private readonly ChargeWatch _w = new();
    private int _mp = -1;

    public override string Name => "dodge_length_constant_with_charge_learned";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
                _mp = SkillBench.Mp(ctx);
            }, "player in the open lane, the charge learned and ready")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge)
            .Release(Let, InputActions.Dodge);
        for (var f = 1; f <= Last; f++) s.At(f, _w.Watch, "watch");
        s.Check(Last, "a plain forward dodge of 4 m (within 0.05 m) on its last frame; no charge, no MP spent", ctx =>
            {
                var moved = ChargeWatch.Flat(_w.AtDodgeLast - _w.AtDodge);
                ctx.Log($"{_w.Text()}, dodge moved {moved.Length():0.000} m ({moved}), MP {_mp} -> {SkillBench.Mp(ctx)}");
                return _w.DodgeFrame > 0 && _w.DodgeEndFrame > 0 && _w.ChargeFrame < 0 && Mathf.Abs(moved.Length() - 4f) <= 0.05f
                    && SkillBench.Mp(ctx) == _mp;
            })
            .Release(Last, InputActions.MoveForward)
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from a key at a grunt 1 m ahead on its line with a second grunt 1.2 m to its right (both AIs
/// off): the hit knocks the first into the second, which blocks it, but another body is not a wall, so the charge keeps passing
/// through and runs its full 5 m.
/// </summary>
public sealed class ShieldChargeGruntPushedIntoGruntScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 80;
    private const int Last = 140;

    private readonly ChargeWatch _w = new();
    private Enemy? _first;
    private Enemy? _second;

    public override string Name => "shield_charge_grunt_pushed_into_grunt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _first = PinnedGruntSetup.Spawn(ctx, 1f, wall: false);
                _second = GruntBench.Spawn(ctx, PinnedGruntSetup.PlayerAt + new Vector3(1.2f, 0f, -1f), "SecondGrunt");
                GruntBench.AI(_second).ProcessMode = Node.ProcessModeEnum.Disabled;
            }, "player facing -Z, a grunt 1 m ahead on the line and a second 1.2 m to its right, AIs off, the charge on key 4")
            .At(Key - 1, ctx =>
            {
                foreach (var g in new[] { _first!, _second! })
                    if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: {g.Name} is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
            }, "both grunts are past their spawn grace")
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++) s.At(f, ctx => _w.Watch(ctx), "watch");
        s.Check(Last, "setup: the charge hit only the first grunt, pushed it to the right, and ended", ctx =>
            {
                ctx.Log($"{_w.Text()}; hits {string.Join(", ", _w.Hits.Select(h => $"{h.TargetId} {h.Outcome} push {h.Push}"))}");
                return _w.ChargeFrame > 0 && _w.ChargeEndFrame > 0 && _w.Hits.Count == 1
                    && _w.Hits[0].TargetId == _first!.GetInstanceId() && _w.Hits[0].Push.X > 0.5f;
            })
            .Check(Last, "the charge wasn't halted and ran its full 5 m (within 0.1 m)", ctx =>
            {
                ctx.Log($"halted {_w.Halted} at frame {_w.HaltFrame}, charge distance {_w.ChargeDistance:0.000} m");
                return !_w.Halted && Mathf.Abs(_w.ChargeDistance - 5f) <= 0.1f;
            })
            .At(Last, _ => _w.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from a key at a 1 HP grunt 1 m ahead on its line with a wall flush on its right: the hit kills
/// it, and a corpse pins nothing, so the charge runs its full 5 m past it and W then walks on from the first tick.
/// </summary>
public sealed class ShieldChargeKillsPinnedGruntScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 80;
    private const int Last = 150;

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;
    private float _zAfterEnd;
    private float _walked = -1f;

    public override string Name => "shield_charge_kills_pinned_grunt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = PinnedGruntSetup.Spawn(ctx, 1f, wall: true, g => GruntBench.WithKind(g, k => k.MaxHp = 1));
            }, "player facing -Z, a 1 HP grunt 1 m ahead on the line with its AI off and a wall on its right, the charge on key 4")
            .At(Key - 1, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
                if (g.Health.MaxHp != 1) throw new ScenarioFailure($"setup: the grunt has {g.Health.MaxHp} max HP, not 1");
            }, "the grunt is past its spawn grace with 1 HP")
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                if (_w.ChargeEndFrame <= 0) return;
                var z = DodgeSetup.Player(ctx).GlobalPosition.Z;
                // W is pressed on the charge's end frame: the first tick after it must already move the player forward (-Z).
                if (ctx.Frame == _w.ChargeEndFrame) { _zAfterEnd = z; ctx.SendNextFrame(InputActions.MoveForward, true); }
                if (ctx.Frame == _w.ChargeEndFrame + 3) _walked = _zAfterEnd - z;
            }, "watch, then hold W after the charge");
        s.Check(Last, "setup: the charge hit the grunt once and killed it", ctx =>
            {
                ctx.Log($"{_w.Text()}; grunt dead {_grunt!.IsDead}; hits {string.Join(", ", _w.Hits.Select(h => $"{h.Outcome} push {h.Push}"))}");
                return _w.ChargeFrame > 0 && _w.ChargeEndFrame > 0 && _w.Hits.Count == 1 && _grunt.IsDead;
            })
            .Check(Last, "the charge wasn't halted, ran its full 5 m (within 0.1 m) and ended past the corpse", ctx =>
            {
                var corpseZ = GodotObject.IsInstanceValid(_grunt) ? _grunt!.GlobalPosition.Z : float.NaN;
                ctx.Log($"halted {_w.Halted} at frame {_w.HaltFrame}, charge distance {_w.ChargeDistance:0.000} m, player Z at the end {_w.AtChargeEnd.Z:0.000}, corpse Z {corpseZ:0.000}");
                return !_w.Halted && Mathf.Abs(_w.ChargeDistance - 5f) <= 0.1f && _w.AtChargeEnd.Z < corpseZ;
            })
            .Check(Last, "with W held after the charge, the player starts moving forward at once (more than 0.01 m within 3 frames; blocked, it moves 0)", ctx =>
            {
                ctx.Log($"walked {_walked:0.000} m forward in the first ticks after the charge");
                return _walked > 0.01f;
            })
            .At(Last, ctx => { _w.Stop(); ctx.SendNextFrame(InputActions.MoveForward, false); }, "stop listening, release W")
            .End(Last);
    }
}

/// <summary>
/// A long W+Shift with the charge learned but refused (on cooldown, or short of MP) stays a normal dodge and counts as a spent
/// press on the threshold tick, so the skillbar shows its "not ready" cue; unlearned, a long W+Shift counts nothing.
/// </summary>
public abstract class ShieldChargeLongPressCueScenario : Scenario
{
    protected const int Press = 10;
    // Long enough for the threshold of the last dodge in every variant; the lane may end at a wall, which doesn't matter here.
    private const int Last = 170;

    private readonly List<int> _dodgeStarts = [];
    private readonly List<int> _spentAt = [];
    private bool _wasDodging;
    private int _lastSpent;
    private int _chargesSeen;
    private bool _wasCharging;
    private int _cueFrame = -1;
    private string _cueText = "";
    private readonly List<int> _flashing = [];

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    /// <summary>The skillbar slot the charge is bound to, 0 for none (usual: a long W+Shift needs no slot).</summary>
    protected virtual int Slot => 0;

    protected abstract bool Learned { get; }
    protected abstract int MpAtStart { get; }
    /// <summary>Charges a long press fires before the refused one (the first long press fires it, starting its cooldown).</summary>
    protected abstract int ChargesBefore { get; }
    protected virtual void Presses(ScenarioScript s) => s.Press(Press, InputActions.MoveForward).Press(Press, InputActions.Dodge);

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                if (Learned) ChargeWatch.Learn(ctx);
                if (Slot > 0) ChargeWatch.Bind(ctx, Slot);
                if (MpAtStart >= 0) SkillBench.Progress(ctx).User.Mp.Set(MpAtStart);
                _lastSpent = DodgeSetup.Player(ctx).SpentSkillPresses;
            }, $"player in the open lane, the charge {(Learned ? "learned" : "not learned")}, MP {(MpAtStart >= 0 ? MpAtStart.ToString() : "full")}");
        Presses(s);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                var motor = player.Motor;
                var dodging = motor.State == MotorState.Dodging;
                if (dodging && !_wasDodging) _dodgeStarts.Add(ctx.Frame);
                _wasDodging = dodging;
                var charging = motor.State == MotorState.Attacking && motor.Chain.Skill?.Id == ChargeWatch.ChargeId;
                if (charging && !_wasCharging) _chargesSeen++;
                _wasCharging = charging;
                var spent = player.SpentSkillPresses;
                for (var i = _lastSpent; i < spent; i++) _spentAt.Add(ctx.Frame);
                _lastSpent = spent;
                var hud = SkillbarBench.Hud(ctx);
                if (_cueFrame < 0 && hud.NotReadyShown)
                {
                    _cueFrame = ctx.Frame;
                    _cueText = hud.NotReadyLine;
                    for (var slot = 1; slot <= Skillbar.SlotCount; slot++)
                        if (hud.IsFlashing(slot)) _flashing.Add(slot);
                }
            }, "watch dodges, charges, spent presses and the cue");
        s.Check(Last, "setup: the expected dodges ran", ctx =>
            {
                ctx.Log($"dodges at {string.Join(", ", _dodgeStarts)}; charges {_chargesSeen}; spent presses at {string.Join(", ", _spentAt)}; cue first shown {_cueFrame} as '{_cueText}', flashing slots [{string.Join(", ", _flashing)}]");
                return _dodgeStarts.Count == ChargesBefore + 1 && _chargesSeen == ChargesBefore;
            });
        Expect(s, Last);
        s.Release(Last, InputActions.MoveForward).Release(Last, InputActions.Dodge).End(Last);
    }

    protected virtual void Expect(ScenarioScript s, int last) => s
        .Check(last, "the refused long press counted one spent press, exactly on the threshold tick (the last dodge's tick 17)", _ =>
            _spentAt.Count == 1 && _spentAt[0] == _dodgeStarts[^1] + 17)
        .Check(last, "the not-ready cue showed on that same frame (the HUD draws after the tick)", _ => _spentAt.Count == 1 && _cueFrame == _spentAt[0])
        .Check(last, $"the cue names the skill ('{SkillbarHud.NotReadyText}: Shield Charge') and flashes only its slot ({(Slot > 0 ? Slot.ToString() : "none")})", _ =>
            _cueText == $"{SkillbarHud.NotReadyText}: Shield Charge" && _flashing.SequenceEqual(Slot > 0 ? [Slot] : []));

    protected bool NothingSpent => _spentAt.Count == 0 && _cueFrame < 0;
}

/// <summary>The first long W+Shift fires the charge; after it ends, a second one (W still held) is refused for the cooldown.</summary>
public sealed class ShieldChargeLongPressNotReadyCueScenario : ShieldChargeLongPressCueScenario
{
    private const int Again = 80;

    public override string Name => "shield_charge_long_press_not_ready_cue";
    protected override bool Learned => true;
    protected override int MpAtStart => -1;
    protected override int ChargesBefore => 1;

    protected override void Presses(ScenarioScript s) => s
        .Press(Press, InputActions.MoveForward).Press(Press, InputActions.Dodge)
        .Release(Again - 10, InputActions.Dodge)
        .Press(Again, InputActions.Dodge);
}

/// <summary>MP 0 with the charge's cooldown ready: the long W+Shift is refused for MP.</summary>
public sealed class ShieldChargeLongPressShortMpCueScenario : ShieldChargeLongPressCueScenario
{
    public override string Name => "shield_charge_long_press_short_mp_cue";
    protected override bool Learned => true;
    protected override int MpAtStart => 0;
    protected override int ChargesBefore => 0;
}

/// <summary>MP 0 with the charge on skillbar key 4: the cue names it and its slot flashes.</summary>
public sealed class ShieldChargeLongPressSlottedCueScenario : ShieldChargeLongPressCueScenario
{
    public override string Name => "shield_charge_long_press_slotted_cue";
    protected override bool Learned => true;
    protected override int MpAtStart => 0;
    protected override int ChargesBefore => 0;
    protected override int Slot => 4;
}

/// <summary>Control: unlearned, a long W+Shift is a plain dodge and counts no spent press.</summary>
public sealed class ShieldChargeLongPressUnlearnedNoCueScenario : ShieldChargeLongPressCueScenario
{
    public override string Name => "shield_charge_long_press_unlearned_no_cue";
    protected override bool Learned => false;
    protected override int MpAtStart => -1;
    protected override int ChargesBefore => 0;

    protected override void Expect(ScenarioScript s, int last) =>
        s.Check(last, "no spent press and no cue", _ => NothingSpent);
}

/// <summary>
/// Holstered with the charge learned and ready, W and Shift held 30 frames: a plain dodge, the weapons stay stowed and no MP
/// is spent; the charge fires holstered only from its key.
/// </summary>
public sealed class ShieldChargeHolsteredLongDodgeScenario : Scenario
{
    private const int Holster = 5;
    private const int Press = 15;
    private const int Last = 60;

    private readonly ChargeWatch _w = new();
    private int _mp = -1;
    private bool _drawn;

    public override string Name => "shield_charge_holstered_long_dodge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
            }, "player in the open lane, the charge learned")
            .Tap(Holster, InputActions.Holster)
            .At(Press - 1, ctx =>
            {
                if (!DodgeSetup.Player(ctx).Motor.Holstered) throw new ScenarioFailure("setup: the player didn't holster");
                _mp = SkillBench.Mp(ctx);
            }, "holstered, MP noted")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = Press; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _drawn |= !DodgeSetup.Player(ctx).Motor.Holstered;
            }, "watch");
        s.Check(Last, "setup: the dodge ran", ctx =>
            {
                ctx.Log($"{_w.Text()}; drawn at some frame {_drawn}; MP {_mp} -> {SkillBench.Mp(ctx)}");
                return _w.DodgeFrame > 0 && _w.DodgeEndFrame > 0;
            })
            .Check(Last, "no charge, still holstered throughout, MP not spent", ctx =>
                _w.ChargeFrame < 0 && !_drawn && SkillBench.Mp(ctx) >= _mp)
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// The charge from a key at a grunt 1 m ahead (AI off), and the scenario ends while the grunt is still being pushed aside,
/// so the scene is freed mid pass-through: the teardown logs no engine error (the runner fails on any).
/// </summary>
public sealed class ShieldChargeEndsMidPassThroughScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 80;
    private const int Last = Key + 4;

    private readonly ChargeWatch _w = new();
    private Enemy? _grunt;

    public override string Name => "shield_charge_ends_mid_pass_through";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PinnedGruntSetup.PlayerAt);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _grunt = PinnedGruntSetup.Spawn(ctx, 1f, wall: false);
            }, "player facing -Z, a grunt 1 m ahead on the line with its AI off, the charge on key 4")
            .At(Key - 1, ctx =>
            {
                var g = _grunt!;
                if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: the grunt is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
            }, "the grunt is past its spawn grace")
            .Tap(Key, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++) s.At(f, ctx => _w.Watch(ctx), "watch");
        s.Check(Last, "setup: on the last frame the charge runs, has hit the grunt once, and the grunt is still being pushed", ctx =>
            {
                ctx.Log($"{_w.Text()}; grunt drive ticks left {_grunt!.State.DriveTicksLeft}, pushed {_grunt.State.LastHitPushed}");
                return _w.ChargeFrame > 0 && _w.ChargeEndFrame < 0 && _w.Hits.Count == 1 && _grunt.State.DriveTicksLeft > 0 && _grunt.State.LastHitPushed;
            })
            .At(Last, _ => _w.Stop(), "stop listening; the scene is freed right after")
            .End(Last);
    }
}
