using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Per-frame record of the shield charge's run: its first and last frames, the ground covered on each run frame, whether
/// super armor or an MP drop showed up in it, the recovery after it, and the player's resolved run blasts.
/// </summary>
internal sealed class RunWatch
{
    public static readonly string BlastId = SkillData.HitId(ChargeWatch.ChargeId, 2);

    public int StartFrame = -1;
    public int EndFrame = -1;
    public int FreeFrame = -1;
    public Vector3 AtStart;
    public Vector3 AtEnd;
    public float MinStep = float.MaxValue;
    public float MaxStep;
    public float MaxSideways;
    public bool Armor;
    public bool MpDropped;
    public bool StillInRecovery = true;
    public readonly List<(int Frame, HitEvent Hit)> Blasts = [];
    private Vector3 _last;
    private int _lastMp = -1;
    private ulong _player;
    private int _frame;

    public void Listen(ScenarioContext ctx)
    {
        _player = DodgeSetup.Player(ctx).GetInstanceId();
        HitPipeline.Instance!.HitResolved += OnHit;
    }

    public void Stop() => HitPipeline.Instance!.HitResolved -= OnHit;

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _player && hit.AttackId == BlastId) Blasts.Add((_frame, hit));
    }

    /// <summary>The blasts that hit <paramref name="target"/>.</summary>
    public List<(int Frame, HitEvent Hit)> On(Node target) => Blasts.Where(b => b.Hit.TargetId == target.GetInstanceId()).ToList();

    /// <summary>Call on every watched frame.</summary>
    public void Watch(ScenarioContext ctx)
    {
        // Hits resolve during the step after this one.
        _frame = ctx.Frame + 1;
        var player = DodgeSetup.Player(ctx);
        var motor = player.Motor;
        var p = player.GlobalPosition;
        var mp = SkillBench.Mp(ctx);
        var running = motor.IsRunning;
        if (StartFrame < 0 && running)
        {
            StartFrame = ctx.Frame;
            AtStart = p;
        }
        else if (running && EndFrame < 0)
        {
            var step = ChargeWatch.Flat(p - _last);
            MinStep = Mathf.Min(MinStep, step.Length());
            MaxStep = Mathf.Max(MaxStep, step.Length());
            var forward = ChargeWatch.Flat(-player.GlobalBasis.Z).Normalized();
            MaxSideways = Mathf.Max(MaxSideways, (step - forward * step.Dot(forward)).Length());
        }
        if (running)
        {
            Armor |= motor.HasSuperArmor;
            MpDropped |= _lastMp >= 0 && mp < _lastMp;
            AtEnd = p;
        }
        if (StartFrame >= 0 && EndFrame < 0 && !running) EndFrame = ctx.Frame;
        if (EndFrame >= 0 && FreeFrame < 0)
        {
            var inCharge = motor.State == MotorState.Attacking && motor.Chain.Skill?.Id == ChargeWatch.ChargeId;
            if (!inCharge) FreeFrame = ctx.Frame;
            else if (ChargeWatch.Flat(p - _last).Length() > 0.01f) StillInRecovery = false;
        }
        _last = p;
        _lastMp = mp;
    }

    public string Text() =>
        $"run {StartFrame}-{EndFrame}, free {FreeFrame}, {ChargeWatch.Flat(AtEnd - AtStart).Length():0.00} m, step {MinStep:0.000}-{MaxStep:0.000} m, "
        + $"sideways {MaxSideways:0.000} m, armor {Armor}, MP dropped {MpDropped}, still in the recovery {StillInRecovery}, blasts {Blasts.Count}";
}

/// <summary>
/// W and Shift held past the charge's distance: the run follows on the charge's next tick at its 15 m/s straight on, with no super
/// armor and no MP spent; releasing Shift after that long a run frees the Warrior at once (the charge's recovery is behind it).
/// </summary>
public sealed class ShieldChargeRunHeldScenario : Scenario
{
    private const int Press = 10;
    private const int RunFor = 30;
    private const int Last = 140;
    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private int _releaseFrame = -1;

    public override string Name => "shield_charge_run_held";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
            }, "player in the open lane, the charge learned")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                if (_r.StartFrame >= 0 && ctx.Frame == _r.StartFrame + 10) ctx.Screenshot("shield_charge_run");
                if (_releaseFrame >= 0 || _r.StartFrame < 0 || ctx.Frame != _r.StartFrame + RunFor) return;
                _releaseFrame = ctx.Frame;
                ctx.SendNextFrame(InputActions.Dodge, false);
            }, "watch; let Shift go 30 frames into the run");
        s.Check(Last, "the run followed the charge's 20 move ticks on the next tick", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}");
                return _w.ChargeFrame > 0 && _r.StartFrame == _w.ChargeFrame + 20 && !_w.Halted;
            })
            .Check(Last, "in the run the body kept the charge's 15 m/s (0.25 m a frame) straight along -Z, with no super armor and no MP spent", _ =>
                _r.MinStep > 0.24f && _r.MaxStep < 0.26f && _r.MaxSideways < 0.01f && _r.AtEnd.Z < _r.AtStart.Z - 7f && !_r.Armor && !_r.MpDropped)
            .Check(Last, "releasing Shift ended the run when gameplay saw it, and the Warrior was free on that frame (the run had covered the recovery)", ctx =>
            {
                ctx.Log($"Shift let go on frame {_releaseFrame}");
                return _r.EndFrame == _releaseFrame + 2 && _r.FreeFrame == _r.EndFrame;
            })
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, W and Shift held past the charge into the run, past three grunts standing still (AI off): one on the line
/// ahead is pushed aside by each blast while it stays in the arc and loses the blast's 1 HP each time; one ahead 1.5 m off the
/// line is pushed too (to its own side); one 1.6 m beside the line, which the Warrior has passed when the run starts, isn't.
/// </summary>
public sealed class ShieldChargeRunBlastsScenario : Scenario
{
    // The grunts spawn in for about 46 ticks, then have 20 ticks of spawn grace.
    private const int Press = 80;
    private const int RunFor = 36;
    private const int Last = 220;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 10f);
    // The 4 m dodge and the 5 m charge end at z 1, where the run starts.
    private static readonly Vector3 OnLineAt = new(5f, 0f, -3.9f);
    private static readonly Vector3 OffLineAt = new(3.5f, 0f, -7f);
    private static readonly Vector3 BehindAt = new(6.6f, 0f, 2f);

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private readonly Dictionary<string, Enemy> _grunts = [];
    private readonly Dictionary<string, int> _hpAtPress = [];
    private readonly Dictionary<string, float> _offLine = [];
    private readonly List<HitEvent> _anyOnBehind = [];
    private ulong _player;
    private bool _released;
    private int _blastStarts;
    private int _cueMissed;
    private int _lastBlastFrame = -1;
    private int _cueLingered;
    private bool _cueAfterRun = true;
    private readonly List<int> _onLineInBox = [];
    private readonly List<string> _boxLog = [];

    public override string Name => "shield_charge_run_blasts";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                _w.Listen(ctx);
                _r.Listen(ctx);
                foreach (var (name, at) in new[] { ("OnLine", OnLineAt), ("OffLine", OffLineAt), ("Behind", BehindAt) })
                {
                    var grunt = GruntBench.Spawn(ctx, at, name);
                    GruntBench.AI(grunt).ProcessMode = Node.ProcessModeEnum.Disabled;
                    _grunts[name] = grunt;
                }
                _player = DodgeSetup.Player(ctx).GetInstanceId();
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "player in the lane; grunts on the line ahead, off the line ahead and beside the run's start, AI off")
            .Check(Press - 1, "the grunts are past their spawn grace and stand where they were put", ctx =>
            {
                foreach (var (name, g) in _grunts)
                {
                    ctx.Log($"{name} at {g.GlobalPosition}, spawning {g.IsSpawning}, grace {g.SpawnGraceTicksLeft}, HP {g.Health.Hp}");
                    _hpAtPress[name] = g.Health.Hp;
                    _offLine[name] = 0f;
                }
                return _grunts.Values.All(g => !g.IsSpawning && g.SpawnGraceTicksLeft == 0)
                    && _grunts.All(p => ChargeWatch.Flat(p.Value.GlobalPosition - Home(p.Key)).Length() < 0.05f);
            })
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = Press; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                foreach (var (name, g) in _grunts)
                    _offLine[name] = Mathf.Max(_offLine[name], ChargeWatch.Flat(g.GlobalPosition - Home(name)).Length());
                if (_r.On(_grunts["OnLine"]).Count == 1 && ctx.Frame == _r.On(_grunts["OnLine"])[0].Frame + 2) ctx.Screenshot("shield_charge_run_blast");
                var player = DodgeSetup.Player(ctx);
                if (player.Motor.RunBlastStartsNow)
                {
                    _blastStarts++;
                    _lastBlastFrame = ctx.Frame;
                    if (!player.RunBlastCueShown) _cueMissed++;
                    if (InBlastBox(player, _grunts["OnLine"])) _onLineInBox.Add(ctx.Frame);
                }
                if (_lastBlastFrame > 0 && ctx.Frame == _lastBlastFrame + 4 && player.RunBlastCueShown) _cueLingered++;
                if (_r.EndFrame > 0 && ctx.Frame == _r.EndFrame + 10) _cueAfterRun = player.RunBlastCueShown;
                if (_released || _r.StartFrame < 0 || ctx.Frame != _r.StartFrame + RunFor) return;
                _released = true;
                ctx.SendNextFrame(InputActions.MoveForward, false);
                ctx.SendNextFrame(InputActions.Dodge, false);
            }, "watch; let W and Shift go 36 frames into the run");
        s.Check(Last, "the charge ran its 5 m and the run followed; no charge hit landed on any grunt", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}");
                return _w.ChargeFrame > 0 && _r.StartFrame == _w.ChargeFrame + 20 && _w.Hits.Count == 0 && _r.EndFrame > _r.StartFrame;
            })
            .Check(Last, "every blast that started with the grunt on the line inside its box landed on it", ctx =>
            {
                var landed = _r.On(_grunts["OnLine"]).Select(b => b.Frame).ToHashSet();
                ctx.Log($"its place in the box at each blast start: {string.Join(", ", _boxLog)}; starts with it inside: {string.Join(", ", _onLineInBox)}; its blasts resolved on {string.Join(", ", landed)}");
                return _onLineInBox.Count >= 1 && _onLineInBox.All(landed.Contains);
            })
            .Check(Last, "the grunt on the line took two or more blasts, 8 or more frames apart, each 1 HP and a push aside to +X", ctx =>
            {
                var g = _grunts["OnLine"];
                var blasts = _r.On(g);
                ctx.Log($"on the line: {Blasts(blasts)}; HP {_hpAtPress["OnLine"]} -> {g.Health.Hp}; moved {_offLine["OnLine"]:0.00} m, now {g.GlobalPosition}");
                return blasts.Count >= 2 && blasts.All(b => b.Hit is { Outcome: HitOutcome.Hit, Damage: 1 } && b.Hit.Push.X > 0.99f)
                    && blasts.Zip(blasts.Skip(1)).All(p => p.Second.Frame - p.First.Frame >= 8)
                    && g.Health.Hp == _hpAtPress["OnLine"] - blasts.Count && g.GlobalPosition.X - OnLineAt.X >= 3f;
            })
            .Check(Last, "the grunt 1.5 m off the line, inside the arc, took a blast that pushed it further off, to -X", ctx =>
            {
                var g = _grunts["OffLine"];
                var blasts = _r.On(g);
                ctx.Log($"off the line: {Blasts(blasts)}; HP {_hpAtPress["OffLine"]} -> {g.Health.Hp}; now {g.GlobalPosition}");
                return blasts.Count >= 1 && blasts.All(b => b.Hit is { Outcome: HitOutcome.Hit, Damage: 1 } && b.Hit.Push.X < -0.99f)
                    && OffLineAt.X - g.GlobalPosition.X >= 1.5f;
            })
            .Check(Last, "the grunt beside the run's start, behind the Warrior through the run, took no hit and never moved", ctx =>
            {
                ctx.Log($"behind: hits {_anyOnBehind.Count}, moved {_offLine["Behind"]:0.000} m");
                return _anyOnBehind.Count == 0 && _offLine["Behind"] < 0.05f;
            })
            .Check(Last, "the placeholder blast cue showed on every blast's frame, was gone 4 frames after each, and 10 frames after the run", ctx =>
            {
                ctx.Log($"blasts started {_blastStarts}, cue missing on {_cueMissed}, still showing 4 frames after {_cueLingered}, cue 10 frames after the run {_cueAfterRun}");
                return _blastStarts >= 4 && _cueMissed == 0 && _cueLingered == 0 && !_cueAfterRun;
            })
            .Check(Last, "each blast that landed added one to the player's combo", ctx =>
            {
                var combo = ctx.Get<ComboTracker>("ComboTracker");
                ctx.Log($"blasts landed {_r.Blasts.Count(b => b.Hit.Outcome == HitOutcome.Hit)}, combo {combo.Count}, max {combo.Max}");
                return _r.Blasts.Count(b => b.Hit.Outcome == HitOutcome.Hit) is var landed && landed >= 3 && combo.Max == landed;
            })
            .At(Last, _ =>
            {
                _w.Stop();
                _r.Stop();
                HitPipeline.Instance!.HitResolved -= OnHit;
            }, "stop listening")
            .End(Last);
    }

    private static Vector3 Home(string name) => name switch
    {
        "OnLine" => OnLineAt,
        "OffLine" => OffLineAt,
        _ => BehindAt,
    };

    // Kept in from the box's sides by more than a run tick's 0.25 m, so the blast's query a tick later sees it inside too.
    private const float BoxMargin = 0.3f;

    /// <summary>Whether the grunt's centre stands inside the run blast's box (by <see cref="BoxMargin"/>), flat.</summary>
    private bool InBlastBox(PlayerController player, Enemy grunt)
    {
        var box = player.SkillHitboxOf(RunWatch.BlastId) ?? throw new ScenarioFailure("the player has no run blast hitbox");
        var local = box.ToLocal(grunt.GlobalPosition) - (box.Offset + new Vector3(0f, box.Size.Y / 2f, 0f));
        _boxLog.Add($"({local.X:0.00}, {local.Z:0.00})");
        return Mathf.Abs(local.X) <= box.Size.X / 2f - BoxMargin && Mathf.Abs(local.Z) <= box.Size.Z / 2f - BoxMargin;
    }

    private static string Blasts(List<(int Frame, HitEvent Hit)> blasts) =>
        string.Join(", ", blasts.Select(b => $"{b.Hit.Outcome} {b.Hit.Damage} push {b.Hit.Push} @{b.Frame}"));

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _player && _grunts.TryGetValue("Behind", out var behind) && hit.TargetId == behind.GetInstanceId()) _anyOnBehind.Add(hit);
    }
}

/// <summary>
/// The charge from key 4, the key held, across the sparring post's zone: the red swing lands from the side on the run (no
/// super armor), for its full damage, and ends the run with its own reaction (a flinch).
/// </summary>
public sealed class ShieldChargeRunEndedBySideSwingScenario : ShieldChargeRunSideSwingBase
{
    public override string Name => "shield_charge_run_ended_by_side_swing";

    // The charge starts 2 ticks after the key is sent and the run 20 after that: the swing lands 6 ticks into the run.
    protected override int SendBeforeLanding => 28;

    // Where the charge's 5 m and 6 run ticks reach the swing's landing spot.
    protected override Vector3 From => new(-8.5f, 0f, 0.9f);

    protected override bool LongDodge => false;
}

/// <summary>
/// The same from a long W+Shift (the dodge, then the charge, then the run, W and Shift held): the red swing lands from the side
/// on the run, unarmored, and ends it with its flinch.
/// </summary>
public sealed class ShieldChargeRunFromLongDodgeEndedBySideSwingScenario : ShieldChargeRunSideSwingBase
{
    public override string Name => "shield_charge_run_from_long_dodge_ended_by_side_swing";

    // The dodge starts 2 ticks after W and Shift are sent, the charge 17 later, the run 20 after that: 6 into the run.
    protected override int SendBeforeLanding => 45;

    // 4 m further west: the dodge's 4 m come before the charge.
    protected override Vector3 From => new(-12.5f, 0f, 0.9f);

    protected override bool LongDodge => true;
}

/// <summary>The side swing ending the run, started from a skillbar key or a long W+Shift.</summary>
public abstract class ShieldChargeRunSideSwingBase : Scenario
{
    private const int Slot = 4;
    // Before the next (orange) swing lands.
    private const int Last = 220;

    /// <summary>Ticks before the red swing lands at which the keys are sent, so it lands 6 ticks into the run.</summary>
    protected abstract int SendBeforeLanding { get; }

    /// <summary>Start, facing +X across the post's zone.</summary>
    protected abstract Vector3 From { get; }

    /// <summary>W and Shift held (a long dodge) instead of key 4.</summary>
    protected abstract bool LongDodge { get; }

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private int _keyFrame = -1;
    private bool _runningBeforeHit;
    private bool _runningOnHit = true;
    private int _hpBefore = -1;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeWatch.Learn(ctx);
                if (!LongDodge) ChargeWatch.Bind(ctx, Slot);
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                // West of the post's zone, facing +X across it, the camera too; the post stands to the run's left.
                DodgeSetup.Player(ctx).Teleport(From, -Mathf.Pi / 2);
                PlayerMovementScenario.Camera(ctx).SetLook(-Mathf.Pi / 2, Mathf.DegToRad(-15));
                _log.Start(ctx, _post);
                _hpBefore = DodgeSetup.Player(ctx).Life.Hp;
            }, "the post's zone ahead on the run's line, the charge learned (on key 4 for the key variant)");
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "hold the keys from before the red swing so it lands on the run; watch");
        s.Check(Last, "the red swing landed from the side while the player ran, unarmored, for its full 10", ctx =>
            {
                var hits = string.Join(", ", _log.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} {h.Hit.Damage} armored {h.Hit.SuperArmored} away {h.Hit.Away} @{h.Frame}"));
                ctx.Log($"keys sent {_keyFrame}, {_w.Text()}; {_r.Text()}; post hits: {hits}; running before the hit {_runningBeforeHit}");
                if (_log.Hits.Count == 0) return false;
                var (frame, hit) = _log.Hits[0];
                // Side on: the run goes +X and the push off the post goes across it (along Z), not along it.
                return _r.StartFrame > 0 && frame > _r.StartFrame && _runningBeforeHit && hit is { Outcome: HitOutcome.Hit, Damage: 10, SuperArmored: false }
                    && Mathf.Abs(hit.Away.X) < 0.5f && (_w.DodgeFrame > 0) == LongDodge;
            })
            .Check(Last, "the hit ended the run on its frame with the swing's reaction: one flinch, HP down by 10", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"flinches {player.Flinches}, knockdowns {player.Knockdowns}, running on the hit {_runningOnHit}, run ended {_r.EndFrame}, HP {_hpBefore} -> {player.Life.Hp}");
                return player is { Flinches: 1, Knockdowns: 0 } && !_runningOnHit && _r.EndFrame == _log.Hits[0].Frame && player.Life.Hp == _hpBefore - 10;
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .Release(Last, InputActions.Skill(Slot))
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }

    // Ticks until the coming swing lands, or -1: in its warning, the warning's ticks left; in the rest before it, the rest's plus its lead.
    private static int TicksToLanding(SparringCycle c) => c.Phase switch
    {
        SparringPhase.Warning => c.PhaseTicksLeft,
        SparringPhase.Rest => c.PhaseTicksLeft + c.Swing.LeadTicks,
        _ => -1,
    };

    private void Watch(ScenarioContext ctx)
    {
        var hitsBefore = _log.Hits.Count;
        _log.Seen(ctx);
        _w.Watch(ctx);
        _r.Watch(ctx);
        var motor = DodgeSetup.Player(ctx).Motor;
        if (hitsBefore == 0 && _log.Hits.Count == 0) _runningBeforeHit = motor.IsRunning;
        if (_log.Hits.Count > 0 && ctx.Frame == _log.Hits[0].Frame) _runningOnHit = motor.IsRunning;
        if (_keyFrame < 0 && _post!.Cycle is { } c && c.Swing.Colour == WarningColour.Red && TicksToLanding(c) == SendBeforeLanding)
        {
            _keyFrame = ctx.Frame;
            if (LongDodge)
            {
                ctx.SendNextFrame(InputActions.MoveForward, true);
                ctx.SendNextFrame(InputActions.Dodge, true);
            }
            else
            {
                ctx.SendNextFrame(InputActions.Skill(Slot), true);
            }
        }
        if (_log.Hits.Count > 0 && ctx.Frame == _log.Hits[0].Frame) ctx.Screenshot("shield_charge_run_side_swing");
    }
}

/// <summary>
/// In the enemy arena, the charge from key 4, the key held into the run: a ranged enemy's bolt fired from 1 m behind the running
/// player along the run catches up and lands unarmored, ending the run with its own reaction (a flinch and its push, along the run).
/// </summary>
public sealed class ShieldChargeRunEndedByShotFromBehindScenario : ShieldChargeRunShotFromBehindBase
{
    public override string Name => "shield_charge_run_ended_by_shot_from_behind";
}

/// <summary>The same from a long W+Shift (the dodge, the charge, then the run, W and Shift held).</summary>
public sealed class ShieldChargeRunFromLongDodgeEndedByShotFromBehindScenario : ShieldChargeRunShotFromBehindBase
{
    public override string Name => "shield_charge_run_from_long_dodge_ended_by_shot_from_behind";
    protected override bool LongDodge => true;
}

/// <summary>The bolt from behind ending the run, started from a skillbar key or a long W+Shift.</summary>
public abstract class ShieldChargeRunShotFromBehindBase : Scenario
{
    /// <summary>W and Shift held (a long dodge) instead of key 4.</summary>
    protected virtual bool LongDodge => false;

    private const int Slot = 4;
    private const int Key = 80;
    private const int FireAtRunTick = 4;
    private const int Last = 200;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 10f);
    private static readonly Vector3 ArcherAt = new(9f, 0f, 11f);

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private readonly ReactionSetup.HitLog _log = new();
    private Enemy? _archer;
    private int _fireFrame = -1;
    private bool _runningOnHit = true;
    private int _hpBefore = -1;

    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
                ChargeWatch.Learn(ctx);
                if (!LongDodge) ChargeWatch.Bind(ctx, Slot);
                if (SceneCache.Load(RangedBench.RangedScene)?.Instantiate() is not Enemy archer) throw new ScenarioFailure($"{RangedBench.RangedScene} is not an Enemy scene");
                archer.Name = "Archer";
                ctx.Scene.AddChild(archer);
                archer.Teleport(ArcherAt);
                RangedBench.AI(archer).ProcessMode = Node.ProcessModeEnum.Disabled;
                _archer = archer;
                _log.Start(ctx, archer);
            }, "player in the lane facing -Z, an archer behind and aside with its AI off, the charge learned (on key 4 for the key variant)")
            .Check(Key - 1, "the archer has spawned", _ => !_archer!.IsSpawning);
        if (LongDodge) s.Press(Key, InputActions.MoveForward).Press(Key, InputActions.Dodge);
        else s.Press(Key, InputActions.Skill(Slot));
        for (var f = Key; f <= Last; f++) s.At(f, Watch, "watch; fire the archer's bolt from 1 m behind the player 4 ticks into the run");
        s.Check(Last, "the bolt landed from behind while the player ran, unarmored, for its full damage", ctx =>
            {
                var hits = string.Join(", ", _log.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} {h.Hit.Damage} armored {h.Hit.SuperArmored} push {h.Hit.Push} @{h.Frame}"));
                ctx.Log($"fired {_fireFrame}, {_w.Text()}; {_r.Text()}; bolt hits: {hits}");
                if (_log.Hits.Count != 1) return false;
                var hit = _log.Hits[0].Hit;
                // From behind: its push goes along the run (-Z).
                return _fireFrame > _r.StartFrame && hit is { AttackId: RangedBench.BoltId, Outcome: HitOutcome.Hit, SuperArmored: false } && hit.Damage > 0 && hit.Push.Y < -0.9f
                    && (_w.DodgeFrame > 0) == LongDodge;
            })
            .Check(Last, "the bolt ended the run on its frame with its reaction: one flinch and HP down by its damage", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"flinches {player.Flinches}, knockdowns {player.Knockdowns}, running on the hit {_runningOnHit}, run ended {_r.EndFrame}, HP {_hpBefore} -> {player.Life.Hp}");
                return player is { Flinches: 1, Knockdowns: 0 } && !_runningOnHit && _r.EndFrame == _log.Hits[0].Frame
                    && player.Life.Hp == _hpBefore - _log.Hits[0].Hit.Damage;
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .Release(Last, InputActions.Skill(Slot))
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        _w.Watch(ctx);
        _r.Watch(ctx);
        var player = DodgeSetup.Player(ctx);
        if (_log.Hits.Count > 0 && ctx.Frame == _log.Hits[0].Frame) _runningOnHit = player.Motor.IsRunning;
        if (_fireFrame >= 0 || player.Motor.RunTick != FireAtRunTick) return;
        var attack = GD.Load<EnemyKindData>("res://config/enemies/ranged.tres").ToBrainTuning().Attacks[0];
        var at = player.GlobalPosition;
        // Yaw 0 flies -Z, along the run.
        var aim = new BodyPose(new System.Numerics.Vector2(at.X, at.Z + 1f), 0f);
        if (ProjectileNode.Fire(ctx.Scene, attack, _archer!, Team.Enemies, aim, 0f) is null) ScenarioContext.Fail("the bolt didn't fire");
        _fireFrame = ctx.Frame;
        _hpBefore = player.Life.Hp;
    }
}

/// <summary>
/// The charge from key 4, the key held, along a 12 m platform 0.75 m high built in the open lane: the run reaches the platform's
/// end and stops there with the key still held, stays on the platform, and is free on the next frame (the run had covered the recovery).
/// </summary>
public sealed class ShieldChargeRunStopsAtLedgeScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 20;
    private const int Last = 120;
    private const float Top = 0.75f;
    // The platform spans z -7 to 5 along x 3; the run goes -Z, so its end at z -7 is the edge.
    private const float EdgeZ = -7f;
    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private bool _dropped;
    private bool _keyHeldAtEnd;

    public override string Name => "shield_charge_run_stops_at_ledge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DummySetup.MoveAside(ctx);
                var platform = new StaticBody3D { Name = "RunPlatform" };
                platform.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(2f, Top, 12f) }, Position = new Vector3(0f, Top / 2f, 0f) });
                ctx.Scene.AddChild(platform);
                platform.GlobalPosition = new Vector3(3f, 0f, -1f);
                DodgeSetup.Player(ctx).Teleport(new Vector3(3f, Top + 0.05f, 4.5f), 0f);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
            }, "a 12 m platform in the open lane, the player on it facing its far end, the charge on key 4")
            .Check(Key - 1, "standing on the platform", ctx => DodgeSetup.Player(ctx).StandsOnFloor && Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.Y - Top) < 0.05f)
            .Press(Key, InputActions.Skill(Slot));
        for (var f = Key; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                if (DodgeSetup.Player(ctx).GlobalPosition.Y < Top - 0.1f) _dropped = true;
                if (_r.EndFrame == ctx.Frame) _keyHeldAtEnd = Input.IsActionPressed(InputActions.Skill(Slot));
            }, "watch, the key held throughout");
        s.Check(Last, "the run followed the charge and ended at the platform's end with the key still held", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}; run end at {_r.AtEnd}, key held at the end {_keyHeldAtEnd}");
                return _w.ChargeFrame > 0 && _r.StartFrame == _w.ChargeFrame + 20 && _r.EndFrame > _r.StartFrame && _keyHeldAtEnd
                    && _r.AtEnd.Z >= EdgeZ && _r.AtEnd.Z < EdgeZ + 0.5f;
            })
            .Check(Last, "it never dropped off, and was free on the frame after the run ended (as a release there), still on the platform", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"dropped {_dropped}, recovery frames {_r.FreeFrame - _r.EndFrame}, now {player.GlobalPosition}, state {player.Motor.State}");
                return !_dropped && _r.FreeFrame - _r.EndFrame == 1 && player.Motor.State == MotorState.Grounded
                    && Mathf.Abs(player.GlobalPosition.Y - Top) < 0.05f;
            })
            .Release(Last, InputActions.Skill(Slot))
            .End(Last);
    }
}

/// <summary>
/// The charge from key 4, the key held, along the 12 m platform of <see cref="ShieldChargeRunStopsAtLedgeScenario"/>, no direction
/// held: Q pressed so the guard goes up about 1 m before the edge, after the run's frame 8. The guard keeps at most run speed out
/// of the run and brakes, so the Warrior never leaves the platform (at the run's 15 m/s it would brake over about 1.75 m).
/// </summary>
public sealed class ShieldChargeRunGuardNearLedgeScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 20;
    private const int Last = 150;
    private const float Top = 0.75f;
    private const float EdgeZ = -7f;
    // Two frames from sending Q to the guard at 0.25 m a frame.
    private const float SendAt = EdgeZ + 1f + 0.5f;
    private readonly RunWatch _r = new();
    private bool _sent;
    private int _guardFrame = -1;
    private int _guardRunTick = -1;
    private float _guardToEdge = -1f;
    private bool _dropped;

    public override string Name => "shield_charge_run_guard_near_ledge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DummySetup.MoveAside(ctx);
                var platform = new StaticBody3D { Name = "RunPlatform" };
                platform.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(2f, Top, 12f) }, Position = new Vector3(0f, Top / 2f, 0f) });
                ctx.Scene.AddChild(platform);
                platform.GlobalPosition = new Vector3(3f, 0f, -1f);
                DodgeSetup.Player(ctx).Teleport(new Vector3(3f, Top + 0.05f, 4.5f), 0f);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
            }, "a 12 m platform in the open lane, the player on it facing its far end, the charge on key 4")
            .Check(Key - 1, "standing on the platform", ctx => DodgeSetup.Player(ctx).StandsOnFloor && Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.Y - Top) < 0.05f)
            .Press(Key, InputActions.Skill(Slot));
        for (var f = Key; f <= Last; f++)
            s.At(f, ctx =>
            {
                _r.Watch(ctx);
                var player = DodgeSetup.Player(ctx);
                var motor = player.Motor;
                var p = player.GlobalPosition;
                if (p.Y < Top - 0.1f) _dropped = true;
                if (!_sent && motor.IsRunning && motor.RunTick >= 6 && p.Z <= SendAt)
                {
                    ctx.SendNextFrame(InputActions.Guard, true);
                    _sent = true;
                }
                if (_guardFrame < 0 && motor.IsGuarding)
                {
                    _guardFrame = ctx.Frame;
                    _guardRunTick = ctx.Frame - _r.StartFrame;
                    _guardToEdge = p.Z - EdgeZ;
                }
            }, "watch, the key held; Q sent to reach gameplay about 1 m before the edge");
        s.Check(Last, "the guard went up out of the run after its frame 8, about 1 m before the edge", ctx =>
            {
                ctx.Log($"{_r.Text()}; guard on {_guardFrame}, the run's frame {_guardRunTick}, {_guardToEdge:0.00} m before the edge");
                return _guardFrame > 0 && _r.EndFrame == _guardFrame && _guardRunTick >= 8 && _guardToEdge is > 0.7f and < 1.3f;
            })
            .Check(Last, "the Warrior never left the platform", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"dropped {_dropped}, now {player.GlobalPosition}, guarding {player.Motor.IsGuarding}");
                return !_dropped && player.GlobalPosition.Z >= EdgeZ && Mathf.Abs(player.GlobalPosition.Y - Top) < 0.05f;
            })
            .Release(Last, InputActions.Guard)
            .Release(Last, InputActions.Skill(Slot))
            .End(Last);
    }
}

/// <summary>
/// W and Shift held into the run, then Shift let go and LMB clicked on the same frame: L1 starts on the frame gameplay sees
/// them, the run having covered the charge's recovery.
/// </summary>
public sealed class ShieldChargeRunReleaseAndClickSameFrameScenario : Scenario
{
    private const int Press = 10;
    private const int Last = 120;
    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private int _sendFrame = -1;
    private int _l1Frame = -1;

    public override string Name => "shield_charge_run_release_and_click_same_frame";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
            }, "player in the open lane, the charge learned")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                var motor = DodgeSetup.Player(ctx).Motor;
                if (_l1Frame < 0 && _sendFrame > 0 && motor.State == MotorState.Attacking && !motor.Chain.IsSkill
                    && motor.Chain.Step == new ChainStep(AttackButton.Left, 1))
                {
                    _l1Frame = ctx.Frame;
                    ctx.SendNextFrame(InputActions.AttackLeft, false);
                }
                if (_sendFrame >= 0 || _r.StartFrame < 0 || ctx.Frame != _r.StartFrame + 10) return;
                _sendFrame = ctx.Frame;
                ctx.SendNextFrame(InputActions.Dodge, false);
                ctx.SendNextFrame(InputActions.AttackLeft, true);
            }, "watch; 10 frames into the run let Shift go and click on the same frame");
        s.Check(Last, "the run ended and L1 started on the frame gameplay saw the release and the click", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}; sent {_sendFrame}, L1 on {_l1Frame}");
                return _r.StartFrame > 0 && _sendFrame > 0 && _l1Frame == _sendFrame + 2 && _r.EndFrame == _sendFrame + 2;
            })
            .Release(Last, InputActions.MoveForward)
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from key 4 with the key held: one frame after a run blast, a grunt (AI off) steps into the
/// run's path touching the Warrior's front. The body in the way blocks the run but doesn't end it; the next blast pushes the
/// grunt aside and the run goes on.
/// </summary>
public sealed class ShieldChargeRunGruntStepsInAfterBlastScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 80;
    private const int StepInAtRunTick = 9;
    private const int ReleaseAtRunTick = 30;
    private const int Last = 200;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 10f);
    private static readonly Vector3 Parked = new(-8f, 0f, 8f);

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private Enemy? _grunt;
    private Vector3 _last;
    private int _stepInFrame = -1;
    private Vector3 _stepInAt;
    private float _minStepAfter = float.MaxValue;
    private bool _runningAfterStall;
    private bool _released;

    public override string Name => "shield_charge_run_grunt_steps_in_after_blast";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _r.Listen(ctx);
                _grunt = GruntBench.Spawn(ctx, Parked, "StepsIn");
                GruntBench.AI(_grunt).ProcessMode = Node.ProcessModeEnum.Disabled;
            }, "player in the lane facing -Z, a grunt with its AI off parked out of the way, the charge on key 4")
            .Check(Key - 1, "the grunt has spawned", _ => !_grunt!.IsSpawning && _grunt.SpawnGraceTicksLeft == 0)
            .Press(Key, InputActions.Skill(Slot));
        for (var f = Key; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                var player = DodgeSetup.Player(ctx);
                var p = player.GlobalPosition;
                if (_stepInFrame > 0 && _r.EndFrame < 0 && ctx.Frame > _stepInFrame) _minStepAfter = Mathf.Min(_minStepAfter, ChargeWatch.Flat(p - _last).Length());
                // Past the 6 ticks a wall would need, before the next blast.
                if (_stepInFrame > 0 && ctx.Frame == _stepInFrame + 7) _runningAfterStall = player.Motor.IsRunning;
                if (_stepInFrame < 0 && player.Motor.RunTick == StepInAtRunTick)
                {
                    // Touching the Warrior's front, on the line.
                    _stepInAt = p + new Vector3(0f, 0f, -0.8f);
                    _grunt!.Teleport(_stepInAt);
                    _stepInFrame = ctx.Frame;
                }
                if (!_released && player.Motor.RunTick == ReleaseAtRunTick)
                {
                    _released = true;
                    ctx.SendNextFrame(InputActions.Skill(Slot), false);
                }
                _last = p;
            }, "watch; put the grunt in the path one tick after a blast; let the key go 30 ticks into the run");
        s.Check(Last, "the grunt blocked the run, the run went on past 6 blocked ticks, and the next blast pushed the grunt aside", ctx =>
            {
                var blasts = _r.On(_grunt!);
                ctx.Log($"{_w.Text()}; {_r.Text()}; stepped in on {_stepInFrame} at {_stepInAt}; slowest step after {_minStepAfter:0.000} m; running 7 frames later {_runningAfterStall}; "
                    + $"blasts on the grunt {string.Join(", ", blasts.Select(b => $"{b.Hit.Outcome} @{b.Frame}"))}; grunt now {_grunt!.GlobalPosition}");
                return _stepInFrame > 0 && _minStepAfter < 0.05f && _runningAfterStall && blasts.Count >= 1 && blasts[0].Frame > _stepInFrame
                    && Mathf.Abs(_grunt.GlobalPosition.X - _stepInAt.X) >= 1f;
            })
            .Check(Last, "the run lasted until the key was let go", _ => _released && _r.EndFrame > 0 && _r.StartFrame >= 0 && _r.EndFrame - _r.StartFrame >= ReleaseAtRunTick)
            .At(Last, _ =>
            {
                _w.Stop();
                _r.Stop();
            }, "stop listening")
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena's north-east corner, the charge from key 4 with the key and W held, straight at the north wall, a grunt
/// (AI on) in the corner beside the wall's end of the run, pinned against the east wall inside the blast box: pressing into the
/// wall ends the run soon after it stops making ground, so the blasts stop and the grunt gets out of its flinch.
/// </summary>
public sealed class ShieldChargeRunWallNoLockScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 60;
    private const int Last = 220;
    // The walls' inner faces are at 12 m; the charge's 5 m and 3 m of run reach the north wall.
    private static readonly Vector3 PlayerAt = new(10f, 0f, -3.65f);
    // Beside the run's end at the wall and a little ahead of it, against the east wall: inside the blast box there.
    private static readonly Vector3 GruntAt = new(11.5f, 0f, -11.5f);

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private Enemy? _grunt;
    private Vector3 _last;
    private int _wallFrame = -1;
    private bool _keyHeldAtEnd;
    private int _outOfFlinchFrame = -1;

    public override string Name => "shield_charge_run_wall_no_lock";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _r.Listen(ctx);
                _grunt = GruntBench.Spawn(ctx, GruntAt, "Cornered");
                // Off until the run starts, so the grunt waits in the corner; then on, so it fights back when it can.
                GruntBench.AI(_grunt).ProcessMode = Node.ProcessModeEnum.Disabled;
            }, "player facing the north wall 8 m off it, a grunt in the north-east corner with its AI off, the charge on key 4")
            .Check(Key - 1, "the grunt has spawned in the corner", _ => !_grunt!.IsSpawning && ChargeWatch.Flat(_grunt.GlobalPosition - GruntAt).Length() < 0.05f)
            .Press(Key, InputActions.Skill(Slot))
            .Press(Key, InputActions.MoveForward);
        for (var f = Key; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                var p = DodgeSetup.Player(ctx).GlobalPosition;
                // The first run frame that covered under half the run's 0.25 m: the body met the wall.
                if (_wallFrame < 0 && _r.StartFrame >= 0 && ctx.Frame > _r.StartFrame && _r.EndFrame < 0 && ChargeWatch.Flat(p - _last).Length() < 0.125f)
                    _wallFrame = ctx.Frame;
                if (_r.EndFrame == ctx.Frame)
                    _keyHeldAtEnd = Input.IsActionPressed(InputActions.Skill(Slot)) && Input.IsActionPressed(InputActions.MoveForward);
                if (ctx.Frame == _r.StartFrame) GruntBench.AI(_grunt!).ProcessMode = Node.ProcessModeEnum.Inherit;
                if (_wallFrame >= 0 && _outOfFlinchFrame < 0 && _grunt!.State.State != TargetState.Flinch) _outOfFlinchFrame = ctx.Frame;
                _last = p;
            }, "watch, the key and W held throughout");
        s.Check(Last, "the run met the north wall, then ended into the recovery within 30 frames with the key and W still held", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}; at the wall on frame {_wallFrame}, key and W held at the end {_keyHeldAtEnd}, run end {_r.AtEnd}");
                return _r.StartFrame > 0 && _wallFrame > _r.StartFrame && _r.AtEnd.Z < -11f && _r.EndFrame > _wallFrame && _r.EndFrame - _wallFrame <= 30
                    && _keyHeldAtEnd && _r.FreeFrame > _r.EndFrame;
            })
            .Check(Last, "the grunt in the corner was blasted, then was out of its flinch within 60 frames of the wall and no blast came after the run", ctx =>
            {
                var blasts = _r.On(_grunt!);
                ctx.Log($"blasts on the grunt at {string.Join(", ", blasts.Select(b => b.Frame))}; out of flinch on frame {_outOfFlinchFrame}; grunt now {_grunt!.GlobalPosition}, {_grunt.State.State}, HP {_grunt.Health.Hp}");
                return blasts.Count >= 1 && _outOfFlinchFrame > 0 && _outOfFlinchFrame - _wallFrame <= 60 && blasts.All(b => b.Frame <= _r.EndFrame + 1);
            })
            .At(Last, _ => _r.Stop(), "stop listening")
            .Release(Last, InputActions.Skill(Slot))
            .Release(Last, InputActions.MoveForward)
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from key 4 with the key held, at a heavy (AI off) standing on the line past the charge's 5 m:
/// the run's blast hits it without moving it, and the run ends into the recovery as the Warrior runs into its body, well before
/// the wall rule would.
/// </summary>
public sealed class ShieldChargeRunStopsAtHeavyScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 60;
    private const int Last = 160;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 10f);
    private static readonly Vector3 HeavyAt = new(5f, 0f, -2f);

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private Enemy? _heavy;
    private Vector3 _last;
    private int _stoppedFrame = -1;
    private float _heavyMoved;
    private bool _keyHeldAtEnd;

    public override string Name => "shield_charge_run_stops_at_heavy";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                _w.Listen(ctx);
                _r.Listen(ctx);
                if (SceneCache.Load(HeavyBench.HeavyScene)?.Instantiate() is not Enemy heavy) throw new ScenarioFailure($"{HeavyBench.HeavyScene} is not an Enemy scene");
                heavy.Name = "Heavy";
                ctx.Scene.AddChild(heavy);
                heavy.Teleport(HeavyAt);
                GruntBench.AI(heavy).ProcessMode = Node.ProcessModeEnum.Disabled;
                _heavy = heavy;
            }, "player in the lane, a heavy with its AI off 12 m ahead on the line, the charge on key 4")
            .Check(Key - 1, "the heavy has spawned where it was put", ctx => !_heavy!.IsSpawning && ChargeWatch.Flat(_heavy.GlobalPosition - HeavyAt).Length() < 0.05f)
            .Press(Key, InputActions.Skill(Slot));
        for (var f = Key; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                var p = DodgeSetup.Player(ctx).GlobalPosition;
                if (_stoppedFrame < 0 && _r.StartFrame >= 0 && ctx.Frame > _r.StartFrame && ChargeWatch.Flat(p - _last).Length() < 0.125f) _stoppedFrame = ctx.Frame;
                if (_r.EndFrame == ctx.Frame) _keyHeldAtEnd = Input.IsActionPressed(InputActions.Skill(Slot));
                _heavyMoved = Mathf.Max(_heavyMoved, ChargeWatch.Flat(_heavy!.GlobalPosition - HeavyAt).Length());
                _last = p;
            }, "watch, the key held throughout");
        s.Check(Last, "the run's blast hit the heavy without moving it; no charge hit reached it", ctx =>
            {
                var blasts = _r.On(_heavy!);
                ctx.Log($"{_w.Text()}; {_r.Text()}; blasts on the heavy {string.Join(", ", blasts.Select(b => $"{b.Hit.Outcome} @{b.Frame}"))}; heavy moved {_heavyMoved:0.000} m");
                return _r.StartFrame > 0 && blasts.Count >= 1 && _w.Hits.Count == 0 && _heavyMoved < 0.05f;
            })
            .Check(Last, "the run ended at the heavy's body within 2 frames of stopping, with the key held, into the whole recovery", ctx =>
            {
                var gap = ChargeWatch.Flat(HeavyAt - _r.AtEnd).Length();
                ctx.Log($"stopped on frame {_stoppedFrame}, run ended {_r.EndFrame}, free {_r.FreeFrame}, gap to the heavy {gap:0.00} m, key held at the end {_keyHeldAtEnd}");
                // In the recovery the body only slides off the heavy it pressed into (enemy contact), so stillness isn't checked here.
                return _r.EndFrame > _r.StartFrame && _r.EndFrame - _stoppedFrame is >= 0 and <= 2 && gap < 1.5f && _keyHeldAtEnd
                    && _r.FreeFrame - _r.EndFrame >= 8;
            })
            .At(Last, _ =>
            {
                _w.Stop();
                _r.Stop();
            }, "stop listening")
            .Release(Last, InputActions.Skill(Slot))
            .End(Last);
    }
}

/// <summary>
/// The charge from key 4, the key held, with W held too: letting the key go while W stays held keeps the run going; letting W
/// go as well ends it, and the Warrior is free on that frame.
/// </summary>
public sealed class ShieldChargeRunFromKeyScenario : Scenario
{
    private const int Slot = 4;
    private const int Key = 10;
    private const int KeyUpAt = 10;
    private const int WUpAt = 30;
    private const int Last = 140;
    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private int _keyUpFrame = -1;
    private int _wUpFrame = -1;
    private int _runningFrames;

    public override string Name => "shield_charge_run_from_key";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
            }, "player in the open lane, the camera looking -Z, the charge on key 4")
            .Press(Key, InputActions.Skill(Slot))
            .Press(Key, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                if (_keyUpFrame > 0 && _wUpFrame < 0 && ctx.Frame > _keyUpFrame + 2 && DodgeSetup.Player(ctx).Motor.IsRunning) _runningFrames++;
                if (_r.StartFrame < 0) return;
                if (ctx.Frame == _r.StartFrame + KeyUpAt)
                {
                    _keyUpFrame = ctx.Frame;
                    ctx.SendNextFrame(InputActions.Skill(Slot), false);
                }
                if (ctx.Frame == _r.StartFrame + WUpAt)
                {
                    _wUpFrame = ctx.Frame;
                    ctx.SendNextFrame(InputActions.MoveForward, false);
                }
            }, "watch; let the key go 10 frames into the run, W 30 frames in");
        s.Check(Last, "the key started the charge (no dodge) and the run followed its 20 move ticks", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}");
                return _w.ChargeFrame > 0 && _w.DodgeFrame < 0 && _r.StartFrame == _w.ChargeFrame + 20;
            })
            .Check(Last, "with the key let go and W held, the run went on at 0.25 m a frame on every frame until W was let go", ctx =>
            {
                ctx.Log($"key up {_keyUpFrame}, W up {_wUpFrame}, running frames between {_runningFrames}");
                return _runningFrames == _wUpFrame - (_keyUpFrame + 2) && _r.MinStep > 0.24f && _r.MaxStep < 0.26f && !_r.Armor;
            })
            .Check(Last, "letting W go as well ended the run when gameplay saw it, and the Warrior was free on that frame", _ =>
                _r.EndFrame == _wUpFrame + 2 && _r.FreeFrame == _r.EndFrame)
            .End(Last);
    }
}

/// <summary>
/// W and Shift held through the charge into the run, with an LMB tap gameplay sees on the charge's frame 15: holding never skips
/// the charge's 8 recovery ticks, so nothing starts before frame 28, where the recovery would have ended. A second tap on frame
/// 22 waits and starts L1 on frame 28.
/// </summary>
public sealed class ShieldChargeHoldKeepsRecoveryScenario : ShieldChargeHoldKeepsRecoveryBase
{
    public override string Name => "shield_charge_hold_keeps_recovery";

    protected override bool Guard => false;
}

/// <summary>The same with Q pressed and held from the charge's frame 15: the guard goes up on frame 28, not on the run's first.</summary>
public sealed class ShieldChargeHoldKeepsRecoveryGuardScenario : ShieldChargeHoldKeepsRecoveryBase
{
    public override string Name => "shield_charge_hold_keeps_recovery_guard";

    protected override bool Guard => true;
}

/// <summary>An exit pressed during a held charge waits until the charge's recovery would have ended.</summary>
public abstract class ShieldChargeHoldKeepsRecoveryBase : Scenario
{
    private const int Press = 10;
    private const int Last = 100;
    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private int _exitFrame = -1;
    private bool _runningBefore;

    /// <summary>Q held instead of LMB taps.</summary>
    protected abstract bool Guard { get; }

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
            }, "player in the open lane, the charge learned")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                var c = _w.ChargeFrame;
                if (c < 0) return;
                var motor = DodgeSetup.Player(ctx).Motor;
                var exited = Guard ? motor.IsGuarding
                    : motor.State == MotorState.Attacking && !motor.Chain.IsSkill && motor.Chain.Step == new ChainStep(AttackButton.Left, 1);
                if (_exitFrame < 0 && exited) _exitFrame = ctx.Frame;
                if (ctx.Frame == c + 27) _runningBefore = motor.IsRunning;
                // A key sent on frame N is seen by gameplay on frame N + 2.
                if (ctx.Frame == c + 13) ctx.SendNextFrame(Guard ? InputActions.Guard : InputActions.AttackLeft, true);
                if (Guard) return;
                if (ctx.Frame == c + 14 || ctx.Frame == c + 21) ctx.SendNextFrame(InputActions.AttackLeft, false);
                if (ctx.Frame == c + 20) ctx.SendNextFrame(InputActions.AttackLeft, true);
            }, Guard ? "watch; Q pressed for the charge's frame 15 and held" : "watch; LMB tapped for the charge's frames 15 and 22");
        s.Check(Last, "the run followed the charge and was still going on frame 27", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}; running on frame 27 {_runningBefore}");
                return _w.ChargeFrame > 0 && _r.StartFrame == _w.ChargeFrame + 20 && _runningBefore;
            })
            .Check(Last, Guard ? "the guard went up on the charge's frame 28" : "L1 started on the charge's frame 28, from the second tap", ctx =>
            {
                ctx.Log($"exit on {_exitFrame}, the charge's frame {_exitFrame - _w.ChargeFrame}, run ended {_r.EndFrame}");
                return _exitFrame == _w.ChargeFrame + 28 && _r.EndFrame == _exitFrame;
            })
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .Release(Last, InputActions.Guard)
            .End(Last);
    }
}

/// <summary>
/// W and Shift held into the run, then Shift let go and pressed again 5 frames later: the dodge starts on the frame gameplay sees
/// the press: letting go after a run that long left no recovery to wait through.
/// </summary>
public sealed class ShieldChargeRunShiftRepressDodgesScenario : Scenario
{
    private const int Press = 10;
    private const int Last = 100;
    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private int _releaseSent = -1;
    private int _dodgeFrame = -1;

    public override string Name => "shield_charge_run_shift_repress_dodges";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
            }, "player in the open lane, the charge learned")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                if (_releaseSent > 0 && _dodgeFrame < 0 && DodgeSetup.Player(ctx).Motor.State == MotorState.Dodging) _dodgeFrame = ctx.Frame;
                if (_r.StartFrame < 0) return;
                if (ctx.Frame == _r.StartFrame + 10)
                {
                    _releaseSent = ctx.Frame;
                    ctx.SendNextFrame(InputActions.Dodge, false);
                }
                if (_releaseSent > 0 && ctx.Frame == _releaseSent + 5) ctx.SendNextFrame(InputActions.Dodge, true);
            }, "watch; 10 frames into the run let Shift go, and press it again 5 frames later");
        s.Check(Last, "the release ended the run when gameplay saw it, and the dodge started 5 frames later", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}; release sent {_releaseSent}, dodge on {_dodgeFrame}");
                return _r.StartFrame > 0 && _r.EndFrame == _releaseSent + 2 && _dodgeFrame == _r.EndFrame + 5;
            })
            .Release(Last, InputActions.MoveForward)
            .Release(Last, InputActions.Dodge)
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, W and Shift held into the run past two grunts (AI off) 1.5 m off the run's line on either side, one of
/// them behind a thin wall built along the line: the open one takes a blast, the walled one, inside the blast's box but out of
/// the Warrior's sight, none.
/// </summary>
public sealed class ShieldChargeRunBlastNeedsSightScenario : Scenario
{
    private const int Press = 80;
    private const int RunFor = 36;
    private const int Last = 200;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 10f);
    private static readonly Vector3 OpenAt = new(3.5f, 0f, -4f);
    private static readonly Vector3 WalledAt = new(6.6f, 0f, -4f);
    // A 0.1 m thick, 2.5 m high wall along the run's line at x 5.75, from z 0.5 to -9.
    private static readonly Vector3 WallAt = new(5.75f, 0f, -4.25f);
    private static readonly Vector3 WallSize = new(0.1f, 2.5f, 9.5f);

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private Enemy? _open;
    private Enemy? _walled;
    private bool _released;

    public override string Name => "shield_charge_run_blast_needs_sight";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                ChargeWatch.Learn(ctx);
                _r.Listen(ctx);
                var wall = new StaticBody3D { Name = "SightWall" };
                wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = WallSize }, Position = new Vector3(0f, WallSize.Y / 2f, 0f) });
                ctx.Scene.AddChild(wall);
                wall.GlobalPosition = WallAt;
                _open = GruntBench.Spawn(ctx, OpenAt, "Open");
                _walled = GruntBench.Spawn(ctx, WalledAt, "Walled");
                GruntBench.AI(_open).ProcessMode = Node.ProcessModeEnum.Disabled;
                GruntBench.AI(_walled).ProcessMode = Node.ProcessModeEnum.Disabled;
            }, "player in the lane, a wall along the run's line, a grunt on each side of the line (one behind the wall), AI off")
            .Check(Press - 1, "the grunts are past their spawn grace and stand where they were put", ctx =>
            {
                ctx.Log($"open at {_open!.GlobalPosition}, walled at {_walled!.GlobalPosition}");
                return !_open.IsSpawning && _open.SpawnGraceTicksLeft == 0 && !_walled.IsSpawning && _walled.SpawnGraceTicksLeft == 0
                    && ChargeWatch.Flat(_open.GlobalPosition - OpenAt).Length() < 0.05f && ChargeWatch.Flat(_walled.GlobalPosition - WalledAt).Length() < 0.05f;
            })
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = Press; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                if (_released || _r.StartFrame < 0 || ctx.Frame != _r.StartFrame + RunFor) return;
                _released = true;
                ctx.SendNextFrame(InputActions.MoveForward, false);
                ctx.SendNextFrame(InputActions.Dodge, false);
            }, "watch; let W and Shift go 36 frames into the run");
        s.Check(Last, "the run followed the charge and passed both grunts", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}; run end at {_r.AtEnd}");
                return _w.ChargeFrame > 0 && _r.StartFrame == _w.ChargeFrame + 20 && _r.AtEnd.Z < OpenAt.Z - 1f;
            })
            .Check(Last, "the open grunt took a blast; the one behind the wall took none and never moved", ctx =>
            {
                ctx.Log($"open: {_r.On(_open!).Count} blasts, now {_open!.GlobalPosition}; walled: {_r.On(_walled!).Count} blasts, now {_walled!.GlobalPosition}");
                return _r.On(_open!).Count >= 1 && _r.On(_walled!).Count == 0 && ChargeWatch.Flat(_walled!.GlobalPosition - WalledAt).Length() < 0.05f;
            })
            .At(Last, _ => _r.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// W and Shift held into the run, Shift let go on the run's frame 12 and LMB clicked 4 frames later: the run had covered the
/// charge's recovery, so the Warrior is free on the release frame and L1 starts on the click's frame.
/// </summary>
public sealed class ShieldChargeRunLateReleaseClickScenario : Scenario
{
    private const int Press = 10;
    private const int Last = 100;
    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private int _l1Frame = -1;

    public override string Name => "shield_charge_run_late_release_click";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                ChargeLane.Place(ctx);
                ChargeWatch.Learn(ctx);
            }, "player in the open lane, the charge learned")
            .Press(Press, InputActions.MoveForward)
            .Press(Press, InputActions.Dodge);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                var r = _r.StartFrame;
                if (r < 0) return;
                var motor = DodgeSetup.Player(ctx).Motor;
                if (_l1Frame < 0 && motor.State == MotorState.Attacking && !motor.Chain.IsSkill && motor.Chain.Step == new ChainStep(AttackButton.Left, 1))
                    _l1Frame = ctx.Frame;
                // A key sent on frame N is seen by gameplay on frame N + 2.
                if (ctx.Frame == r + 10) ctx.SendNextFrame(InputActions.Dodge, false);
                if (ctx.Frame == r + 14) ctx.SendNextFrame(InputActions.AttackLeft, true);
                if (ctx.Frame == r + 15) ctx.SendNextFrame(InputActions.AttackLeft, false);
            }, "watch; Shift let go for the run's frame 12, LMB clicked for its frame 16");
        s.Check(Last, "the run ended on its frame 12 and the Warrior was free on that frame", ctx =>
            {
                ctx.Log($"{_w.Text()}; {_r.Text()}");
                return _r.StartFrame > 0 && _r.EndFrame == _r.StartFrame + 12 && _r.FreeFrame == _r.EndFrame;
            })
            .Check(Last, "L1 started on the click's frame, the run's frame 16", ctx =>
            {
                ctx.Log($"L1 on {_l1Frame}, the run's frame {_l1Frame - _r.StartFrame}");
                return _l1Frame == _r.StartFrame + 16;
            })
            .Release(Last, InputActions.MoveForward)
            .End(Last);
    }
}

/// <summary>
/// In the enemy arena, the charge from key 4 held at a grunt (A) knocked down 6 m ahead on the line, with a second grunt (B)
/// 1.5 m off the line just past it and a wall on B's far side, AI off. Blasts can't move the downed A, so pressing into its body
/// ends the run like a wall: within <see cref="SkillData.RunStallTicks"/> + 1 frames of stopping, and B, pinned against the wall,
/// takes at most 2 blasts.
/// </summary>
public sealed class ShieldChargeRunIntoDownedGruntScenario : ShieldChargeRunIntoDownedGruntBase
{
    public override string Name => "shield_charge_run_into_downed_grunt";
}

/// <summary>
/// <see cref="ShieldChargeRunIntoDownedGruntScenario"/> with the charge's stall count at 10 ticks, longer than its 8-tick blast
/// interval, so a blast reaches the downed body inside every stall count: the run still ends within the stall ticks + 1 frames of stopping.
/// </summary>
public sealed class ShieldChargeRunIntoDownedGruntLongStallScenario : ShieldChargeRunIntoDownedGruntBase
{
    public override string Name => "shield_charge_run_into_downed_grunt_long_stall";
    protected override int? StallTicks => 10;
}

public abstract class ShieldChargeRunIntoDownedGruntBase : Scenario
{
    private const int Slot = 4;
    private const int Launch = 80;
    private const int Last = 240;
    private static readonly Vector3 PlayerAt = new(5f, 0f, 10f);
    private static readonly Vector3 DownedAt = new(5f, 0f, 4f);
    private static readonly Vector3 PinnedAt = new(6.5f, 0f, 3f);

    private readonly ChargeWatch _w = new();
    private readonly RunWatch _r = new();
    private Enemy? _downed;
    private Enemy? _pinned;
    private int _keyFrame = -1;
    private int _stoppedFrame = -1;
    private string _downedAtStop = "";
    private Vector3 _last;
    private bool _keyHeldAtEnd;

    /// <summary>The charge's stall ticks for this run; null: the shipped ones.</summary>
    protected virtual int? StallTicks => null;

    private int Stall => StallTicks ?? ChargeWatch.Data.RunStallTicks;

    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerAt);
                if (StallTicks is { } stall)
                {
                    var player = DodgeSetup.Player(ctx);
                    var charge = (ChargeWatch.Data with { RunStallTicks = stall }).Sanitized(out var problems);
                    if (problems.Count > 0 || charge.RunStallTicks != stall) throw new ScenarioFailure($"setup: the charge with {stall} stall ticks: {string.Join(" | ", problems)}");
                    var skills = SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass).Select(k => k.Id == ChargeWatch.ChargeId ? charge : k).ToList();
                    var record = SkillSession.Replace(player.PlayerId, skills);
                    if (record.Problems.Any()) throw new ScenarioFailure($"setup: test record: {string.Join(" | ", record.Problems)}");
                    player.ReloadSkills();
                    if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"setup: reload: {string.Join(" | ", player.SkillDataProblems)}");
                }
                ChargeWatch.Learn(ctx);
                ChargeWatch.Bind(ctx, Slot);
                var used = SkillBench.Progress(ctx).Find(ChargeWatch.ChargeId)?.RunStallTicks;
                if (used != Stall) throw new ScenarioFailure($"setup: the player's charge stalls after {used} ticks");
                _r.Listen(ctx);
                _downed = GruntBench.Spawn(ctx, DownedAt, "Downed");
                _pinned = GruntBench.Spawn(ctx, PinnedAt, "Pinned");
                GruntBench.AI(_downed).ProcessMode = Node.ProcessModeEnum.Disabled;
                GruntBench.AI(_pinned).ProcessMode = Node.ProcessModeEnum.Disabled;
                var size = new Vector3(0.5f, 3f, 6f);
                var wall = new StaticBody3D { Name = "PinWall", CollisionLayer = 1 };
                wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = new Vector3(0f, size.Y / 2f, 0f) });
                ctx.Scene.AddChild(wall);
                wall.GlobalPosition = new Vector3(PinnedAt.X + PinnedGruntSetup.GruntRadius + size.X / 2f, 0f, PinnedAt.Z);
            }, "player facing -Z; grunt A 6 m ahead on the line, grunt B 1.5 m off it with a wall on its far side, AI off; the charge on key 4")
            .At(Launch, ctx =>
            {
                foreach (var g in new[] { _downed!, _pinned! })
                    if (g.IsSpawning || g.SpawnGraceTicksLeft > 0) throw new ScenarioFailure($"setup: {g.Name} is still spawning or in its grace ({g.SpawnGraceTicksLeft})");
                _downed!.State.Launch();
            }, "launch A so it lands downed");
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                _w.Watch(ctx);
                _r.Watch(ctx);
                var player = DodgeSetup.Player(ctx);
                if (_keyFrame < 0 && ctx.Frame > Launch && _downed!.State.State == Ashgate.Combat.Targets.TargetState.Downed)
                {
                    _keyFrame = ctx.Frame;
                    ctx.SendNextFrame(InputActions.Skill(Slot), true);
                }
                if (_stoppedFrame < 0 && player.Motor.IsRunning && _r.StartFrame >= 0 && ctx.Frame > _r.StartFrame
                    && ChargeWatch.Flat(player.GlobalPosition - _last).Length() < 0.05f)
                {
                    _stoppedFrame = ctx.Frame;
                    _downedAtStop = $"A {_downed!.State.State}, {PinnedGruntSetup.Distance(ctx, _downed):0.00} m away";
                }
                _last = player.GlobalPosition;
                if (_r.EndFrame == ctx.Frame) _keyHeldAtEnd = Input.IsActionPressed(InputActions.Skill(Slot));
            }, "hold key 4 once A lies downed; watch");
        s.Check(Last, "setup: the run started and stopped at A's body while A was still down", ctx =>
            {
                ctx.Log($"key {_keyFrame}; stopped {_stoppedFrame}: {_downedAtStop}; {_w.Text()}; {_r.Text()}");
                return _keyFrame > 0 && _r.StartFrame > 0 && _stoppedFrame > 0 && !_downedAtStop.StartsWith("A Standing");
            })
            .Check(Last, "the run ended within RunStallTicks + 1 frames of stopping, with the key still held", ctx =>
            {
                var limit = Stall + 1;
                ctx.Log($"stopped {_stoppedFrame}, run ended {_r.EndFrame} ({_r.EndFrame - _stoppedFrame} frames, limit {limit}), key held at the end {_keyHeldAtEnd}");
                return _r.EndFrame > _stoppedFrame && _r.EndFrame - _stoppedFrame <= limit && _keyHeldAtEnd;
            })
            .Check(Last, "B, pinned against the wall, took at most 2 blasts", ctx =>
            {
                ctx.Log($"B blasts {_r.On(_pinned!).Count}, A blasts {_r.On(_downed!).Count}");
                return _r.On(_pinned!).Count <= 2;
            })
            .At(Last, _ => _r.Stop(), "stop listening")
            .Release(Last, InputActions.Skill(Slot))
            .End(Last);
    }
}
