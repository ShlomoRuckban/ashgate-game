using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The LMB chain, each click one tick after the previous attack's chain window
/// opens, gives L1, L2 and L3 on exactly those ticks and one hit per step on
/// the dummy, with the damage from the attack data; then the same for the RMB
/// chain (R1, R2). Screenshots each step in its active ticks.
/// </summary>
public sealed class AttackChainScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 360;
    private const int PauseBetweenChains = 20;

    private readonly AttackWatch _w = new();
    private readonly List<int> _hitsAtStart = [];
    private readonly HashSet<ChainStep> _shot = [];
    private int _rmbFrame = -1;

    public override string Name => "attack_chain";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy")
            // Side views for the screenshots (sword side, then shield side); with no direction held the camera doesn't change the attack's facing.
            .At(1, ctx => SideView(ctx, 1), "look from the right side")
            .Check(Begin - 1, "the player stands still, with the shipped Warrior data", ctx =>
                AttackWatch.Player(ctx) is { Motor.State: MotorState.Grounded, AttackDataProblems.Count: 0 });
        AttackWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "five attacks: L1 L2 L3, then R1 R2", _ => Steps() == "L1 L2 L3 R1 R2")
            .Check(Last, "each step started one tick after the previous step's chain window opened", ctx =>
            {
                var tuning = AttackWatch.Player(ctx).Motor.Chain.Tuning;
                foreach (var start in _w.Starts.Where(st => st.Step.Step > 1))
                {
                    var previous = tuning[start.Previous!.Value];
                    if (start.PreviousTick + 1 != previous.ChainWindow.Start + 1)
                        ScenarioContext.Fail($"{PlayerController.StepName(start.Step)} started on tick {start.PreviousTick + 1} of {previous.Id}, window opens on {previous.ChainWindow.Start}");
                }
                return _w.Starts.Count(st => st.Step.Step == 1 && st.Previous is null) == 2;
            })
            .Check(Last, "one hit per step, each before the next step started", _ =>
                _hitsAtStart.SequenceEqual([0, 1, 2, 3, 4]) && _w.Hits.Count == 5)
            .Check(Last, "the hits carry the step's attack id and the attack data's damage", ctx =>
            {
                var player = AttackWatch.Player(ctx);
                var tuning = player.Motor.Chain.Tuning;
                var expected = _w.Starts.Select(st => (player.AttackId(st.Step), tuning[st.Step].Damage)).ToList();
                var got = _w.Hits.Select(h => (h.AttackId, h.Damage)).ToList();
                ctx.Log($"hits: {string.Join(", ", got)}");
                return got.SequenceEqual(expected) && _w.Hits.All(h => h.Outcome == HitOutcome.Hit);
            })
            .Check(Last, "the player counted the same hits, the dummy took them, the player took none", ctx =>
                AttackWatch.Player(ctx) is { HitsDealt: 5, HitsTaken: 0 } p && p.DamageDealt == _w.Hits.Sum(h => h.Damage)
                && AttackWatch.Dummy(ctx).HitsTaken == 5)
            .End(Last);
    }

    /// <summary>Looks at the player from its right (<paramref name="side"/> 1) or left (-1), slightly from the front.</summary>
    private static void SideView(ScenarioContext ctx, int side) =>
        PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(120 * side), Mathf.DegToRad(-15));

    private string Steps() => AttackWatch.Names(_w.Starts.Select(st => st.Step));

    private void Drive(ScenarioContext ctx)
    {
        var chain = AttackWatch.Player(ctx).Motor.Chain;
        if (_w.Starts.Count > _hitsAtStart.Count) _hitsAtStart.Add(_w.Hits.Count);
        if (ctx.Frame == Begin)
        {
            _w.Tap(ctx, InputActions.AttackLeft);
            return;
        }
        if (chain is { Step: { } step, Attack: { } attack })
        {
            if (chain.Phase == AttackPhase.Active && chain.Tick == attack.StartupTicks && _shot.Add(step))
                ctx.ScreenshotNextFrame($"{PlayerController.StepName(step)}_active");
            var want = step.Button == AttackButton.Left ? _rmbFrame < 0 : _rmbFrame >= 0;
            if (want && !chain.Tuning.IsFinisher(step) && chain.Tick == attack.ChainWindow.Start + 1 - AttackWatch.InputLatency)
                _w.Tap(ctx, step.Button == AttackButton.Left ? InputActions.AttackLeft : InputActions.AttackRight);
            return;
        }
        if (_rmbFrame < 0 && _w.Starts.Count >= 3)
        {
            // Back to the start: the LMB chain's lunges brought the player up to the dummy.
            DodgeSetup.Place(ctx, AttackWatch.Start);
            SideView(ctx, -1);
            _rmbFrame = ctx.Frame + PauseBetweenChains;
            return;
        }
        if (ctx.Frame == _rmbFrame) _w.Tap(ctx, InputActions.AttackRight);
    }
}

/// <summary>Holding LMB gives one attack and one hit; letting go starts nothing.</summary>
public sealed class AttackHoldScenario : Scenario
{
    private const int Begin = 20;
    private const int ReleaseAt = 200;
    private const int Last = 240;

    private readonly AttackWatch _w = new();

    public override string Name => "attack_hold_lmb";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy")
            .Press(Begin, InputActions.AttackLeft)
            .Release(ReleaseAt, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, Begin, Last, _ => { });
        s.Check(ReleaseAt, "held for 180 ticks: one attack, one hit, the player is free again", ctx =>
                _w.Starts.Count == 1 && _w.Hits.Count == 1 && !AttackWatch.Player(ctx).Motor.Chain.IsAttacking)
            .Check(Last, "letting go starts nothing", _ => _w.Starts.Count == 1 && _w.Hits.Count == 1)
            .End(Last);
    }
}

/// <summary>
/// Shift tapped 2 ticks after an attack starts dodges on the cancel window's
/// first tick when that is within the dodge buffer (otherwise it is dropped),
/// never before the window; Shift tapped inside the window dodges on that tick.
/// </summary>
public sealed class AttackDodgeCancelScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 300;
    private const int PressTick = 2;
    private const int InsideOffset = 3;

    private readonly AttackWatch _w = new();
    private bool _dodgeSeenOnPressTick;
    private int _secondFrame = -1;
    private int _secondStart = -1;

    public override string Name => "attack_dodge_cancel";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy");
        AttackWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "two attacks started, both L1", _ => AttackWatch.Names(_w.Starts.Select(st => st.Step)) == "L1 L1")
            .Check(Last, "the early Shift reached gameplay on attack tick 2", _ => _dodgeSeenOnPressTick)
            .Check(Last, "early Shift: dodged on the cancel window's first tick if within the dodge buffer, else dropped", ctx =>
            {
                var p = AttackWatch.Player(ctx);
                var cancel = L1(ctx).CancelWindow.Start;
                var inBuffer = cancel - PressTick <= p.Motor.Dodge.BufferTicks;
                var first = _w.Dodges.Where(d => d.Frame < _secondStart || _secondStart < 0).ToList();
                ctx.Log($"cancel window opens on tick {cancel}, dodge buffer {p.Motor.Dodge.BufferTicks}; dodges out of the first attack: "
                        + string.Join(", ", first.Select(d => $"tick {d.AttackTick + 1}")));
                return inBuffer
                    ? first.Count == 1 && first[0].Attack == new ChainStep(AttackButton.Left, 1) && first[0].AttackTick + 1 == cancel
                    : first.All(d => d.Attack is null);
            })
            .Check(Last, "Shift inside the cancel window dodged on that tick", ctx =>
                _w.Dodges.Count(d => d.Frame > _secondStart && _secondStart >= 0) == 1
                && _w.Dodges.Last().AttackTick + 1 == L1(ctx).CancelWindow.Start + InsideOffset)
            .Check(Last, "no dodge ever cut an attack before its cancel window", ctx =>
                _w.Dodges.Where(d => d.Attack is not null).All(d => d.AttackTick + 1 >= L1(ctx).CancelWindow.Start))
            .End(Last);
    }

    private static AttackData L1(ScenarioContext ctx) => AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0];

    private void Drive(ScenarioContext ctx)
    {
        var p = AttackWatch.Player(ctx);
        var chain = p.Motor.Chain;
        if (ctx.Frame == Begin) _w.Tap(ctx, InputActions.AttackLeft);

        // First attack: Shift lands on its tick 2.
        if (_w.Starts.Count == 1 && _w.Starts[0].Frame == ctx.Frame && chain.Tick == PressTick - AttackWatch.InputLatency)
            _w.Tap(ctx, InputActions.Dodge);
        if (_w.Starts.Count == 1 && chain.Tick == PressTick && AttackWatch.Pi(ctx).Frame.Presses.Any(c => c.Kind == CommandKind.Dodge))
            _dodgeSeenOnPressTick = true;

        // Then back to the start once settled, and a second attack with Shift inside its cancel window.
        if (_secondFrame < 0 && _w.Starts.Count == 1 && p.Motor.State == MotorState.Grounded && ctx.Frame > _w.Starts[0].Frame + 60)
        {
            DodgeSetup.Place(ctx, AttackWatch.Start);
            _secondFrame = ctx.Frame + 20;
        }
        if (ctx.Frame == _secondFrame) _w.Tap(ctx, InputActions.AttackLeft);
        if (_w.Starts.Count == 2)
        {
            if (_secondStart < 0) _secondStart = _w.Starts[1].Frame;
            if (chain.Step is not null && chain.Tick == L1(ctx).CancelWindow.Start + InsideOffset - AttackWatch.InputLatency)
                _w.Tap(ctx, InputActions.Dodge);
        }
    }
}

/// <summary>Mashing LMB for 60 ticks, then stopping: at most one attack starts from the last click on.</summary>
public sealed class AttackMashScenario : Scenario
{
    private const int Begin = 20;
    private const int MashTicks = 60;
    private const int Last = 260;

    private readonly AttackWatch _w = new();
    private int _lastClickFrame = -1;

    public override string Name => "attack_mash_stop";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy");
        for (var f = Begin; f < Begin + MashTicks; f += 2) s.Tap(f, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            if (AttackWatch.Pi(ctx).Frame.Presses.Any(c => c.Kind == CommandKind.AttackLeft)) _lastClickFrame = ctx.Frame;
        });
        s.Check(Last, "the mash chained attacks, and at most one started from the last click on", ctx =>
            {
                var after = _w.Starts.Count(st => st.Frame >= _lastClickFrame);
                ctx.Log($"{_w.Starts.Count} attacks ({AttackWatch.Names(_w.Starts.Select(st => st.Step))}), last click on frame {_lastClickFrame}, {after} from then on");
                return _w.Starts.Count >= 3 && _lastClickFrame >= Begin + MashTicks - 3 && after <= 1;
            })
            .Check(Last, "the player is free again", ctx => !AttackWatch.Player(ctx).Motor.Chain.IsAttacking)
            .End(Last);
    }
}

/// <summary>
/// The player's hitbox lives on the player's gameplay clock: paused on the
/// first active tick, it stays on with the swing frozen; resumed, it stays live
/// for exactly the remaining active ticks. Hit-stop relies on this.
/// </summary>
public sealed class AttackHitboxClockScenario : Scenario
{
    private const int Begin = 20;
    private const int PauseTicks = 20;
    private const int Last = 160;

    private readonly AttackWatch _w = new();
    private int _pausedFrame = -1;
    private int _offTick = -1;
    private bool _frozenOk = true;

    public override string Name => "attack_hitbox_clock";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy")
            .Tap(Begin, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "the clock was paused on the first active tick", _ => _pausedFrame > 0)
            .Check(Last, "while paused the hitbox stayed on and the attack tick held", _ => _frozenOk)
            .Check(Last, "after the pause the hitbox stayed on until its last active tick", ctx =>
            {
                var l1 = AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                ctx.Log($"switched off on attack tick {_offTick}; L1 is active on ticks {l1.StartupTicks}-{l1.StartupTicks + l1.ActiveTicks - 1}");
                return _offTick == l1.StartupTicks + l1.ActiveTicks - 1;
            })
            .Check(Last, "one hit, and the hitbox is off", ctx =>
                _w.Hits.Count == 1 && AttackWatch.Player(ctx).HitboxOf(new ChainStep(AttackButton.Left, 1)) is { IsActive: false, IsLive: false })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var p = AttackWatch.Player(ctx);
        var chain = p.Motor.Chain;
        var box = p.HitboxOf(new ChainStep(AttackButton.Left, 1))!;
        if (_pausedFrame < 0)
        {
            if (chain is { Phase: AttackPhase.Active, Attack: { } a } && chain.Tick == a.StartupTicks)
            {
                if (!box.IsLive) ScenarioContext.Fail("the hitbox is not live on the first active tick");
                AttackWatch.Pi(ctx).Clock.Paused = true;
                _pausedFrame = ctx.Frame;
            }
            return;
        }
        var startup = chain.Tuning.Left[0].StartupTicks;
        if (ctx.Frame <= _pausedFrame + PauseTicks)
        {
            // Frame _pausedFrame + 1 is the first tick the pause holds.
            if (ctx.Frame > _pausedFrame && (!box.IsActive || chain.Tick != startup)) _frozenOk = false;
            if (ctx.Frame == _pausedFrame + PauseTicks) AttackWatch.Pi(ctx).Clock.Paused = false;
            return;
        }
        // A hitbox ends its activation on its last live tick, so IsActive goes false on that tick.
        if (_offTick < 0 && !box.IsActive) _offTick = chain.Tick;
    }
}

/// <summary>
/// Data check on the shipped Warrior chains (<c>config/warrior_attacks.tres</c>):
/// loaded without problems, the attack buffer fits in the input buffer,
/// finishers stay punishable, and mixing LMB and RMB never beats the plain LMB
/// chain (alternating over 5 s of perfect timing deals no more). Each step's
/// hitbox registers the data's damage.
/// </summary>
public sealed class WarriorAttackDataScenario : Scenario
{
    private const int FiveSeconds = 300;

    public override string Name => "warrior_attack_data";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(1, "the Warrior data loaded without problems: LMB 3 steps, RMB 2", ctx =>
        {
            var p = AttackWatch.Player(ctx);
            foreach (var line in p.AttackDataProblems) ctx.Log(line);
            return p.Attacks is not null && p.AttackDataProblems.Count == 0
                && p.Motor.Chain.Tuning is { Left.Count: 3, Right.Count: 2 } t
                && t.Left.Select(a => a.Id).SequenceEqual(["L1", "L2", "L3"]) && t.Right.Select(a => a.Id).SequenceEqual(["R1", "R2"]);
        })
        .Check(1, "the attack buffer is not cut by the input buffer's window", ctx =>
        {
            var p = AttackWatch.Player(ctx);
            var window = AttackWatch.Pi(ctx).Buffer.WindowTicks;
            ctx.Log($"input buffer window {window} ticks, attack buffer {p.Motor.Chain.Tuning.BufferTicks}, file {p.Attacks!.BufferTicks}");
            return window >= p.Attacks.BufferTicks && p.Motor.Chain.Tuning.BufferTicks == p.Attacks.BufferTicks;
        })
        .Check(1, "finishers punishable, mixed paths below plain LMB, alternating over 5 s no stronger", ctx =>
        {
            var t = AttackWatch.Player(ctx).Motor.Chain.Tuning;
            var plain = AttackChainBalance.Plain(t, AttackButton.Left);
            ctx.Log($"over 5 s: plain {AttackChainBalance.Name(plain)} {AttackChainBalance.DamageOver(t, plain, FiveSeconds)}"
                    + string.Concat(new[] { AttackButton.Left, AttackButton.Right }.Select(b => AttackChainBalance.Alternating(t, b))
                        .Select(path => $", alternating {AttackChainBalance.Name(path)} {AttackChainBalance.DamageOver(t, path, FiveSeconds)}")));
            var problems = AttackChainBalance.Problems(t, FiveSeconds);
            foreach (var line in problems) ctx.Log(line);
            return problems.Count == 0;
        })
        .Check(1, "every hitbox reaches back to the player's front (capsule radius 0.35 m), so it hits at point blank", ctx =>
        {
            var t = AttackWatch.Player(ctx).Motor.Chain.Tuning;
            foreach (var a in t.Left.Concat(t.Right))
                if (-a.HitboxOffset.Z - a.HitboxSize.Z / 2 > 0.35f)
                    ScenarioContext.Fail($"{a.Id} hitbox starts {-a.HitboxOffset.Z - a.HitboxSize.Z / 2:F2} m ahead");
            return true;
        })
        .Check(1, "each step's hitbox carries its attack id, the data's damage and box, and the player as attacker", ctx =>
        {
            var p = AttackWatch.Player(ctx);
            var t = p.Motor.Chain.Tuning;
            foreach (var button in new[] { AttackButton.Left, AttackButton.Right })
                for (var i = 1; i <= t.ChainOf(button).Count; i++)
                {
                    var step = new ChainStep(button, i);
                    var data = t[step];
                    if (p.HitboxOf(step) is not { } box || box.AttackId != p.AttackId(step) || box.Damage != data.Damage
                        || box.Attacker != p || !box.Size.IsEqualApprox(new Godot.Vector3(data.HitboxSize.X, data.HitboxSize.Y, data.HitboxSize.Z))
                        || !(box.Offset + new Godot.Vector3(0, box.Size.Y / 2, 0)).IsEqualApprox(new Godot.Vector3(data.HitboxOffset.X, data.HitboxOffset.Y, data.HitboxOffset.Z)))
                        ScenarioContext.Fail($"hitbox of {PlayerController.StepName(step)} doesn't match its data");
                }
            return true;
        })
        .End(1);
}

/// <summary>
/// Pressed against the dummy (centres 0.70 m apart once the dummy has a body),
/// LMB still hits it exactly once: the hitbox reaches back to the player's front.
/// Before the dummy has a body the player walks through it, so the scenario
/// then puts the player at the contact distance itself.
/// </summary>
public sealed class LmbPointBlankScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 240;
    private const float Contact = 0.70f;
    private const int StallFrames = 5;
    private const int SettleFrames = 15;

    private readonly AttackWatch _w = new();
    private float _closest = float.MaxValue;
    private int _stalled;
    private int _releasedFrame = -1;
    private int _clickFrame = -1;
    private float _clickDistance;

    public override string Name => "lmb_point_blank_hits";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy")
            .Press(Begin, InputActions.MoveForward);
        AttackWatch.EveryFrame(s, _w, Begin + 1, Last, Drive);
        s.Check(Last, "LMB was pressed with the player at the contact distance", ctx =>
            {
                ctx.Log($"clicked on frame {_clickFrame} at {_clickDistance:F3} m from the dummy's centre");
                return _clickFrame > 0 && Mathf.Abs(_clickDistance - Contact) < 0.03f;
            })
            .Check(Last, "exactly one hit event on the dummy", _ => _w.Starts.Count == 1 && _w.Hits.Count == 1)
            .End(Last);
    }

    private static float Distance(ScenarioContext ctx)
    {
        var p = AttackWatch.Player(ctx).GlobalPosition;
        var d = AttackWatch.Dummy(ctx).GlobalPosition;
        return new Vector2(p.X - d.X, p.Z - d.Z).Length();
    }

    private void Drive(ScenarioContext ctx)
    {
        var d = Distance(ctx);
        if (_releasedFrame < 0)
        {
            // Blocked when the distance stops shrinking; without a dummy body, stop at the contact distance.
            _stalled = d < _closest - 0.001f ? 0 : _stalled + 1;
            _closest = Mathf.Min(_closest, d);
            if (_stalled >= StallFrames || d <= Contact)
            {
                ctx.SendNextFrame(InputActions.MoveForward, false);
                _releasedFrame = ctx.Frame;
            }
            return;
        }
        if (ctx.Frame == _releasedFrame + SettleFrames && Mathf.Abs(d - Contact) > 0.01f)
        {
            // Walked through: no dummy body yet. Stand where the body would stop the player.
            ctx.Log($"not blocked ({d:F3} m); placing the player at {Contact} m");
            var dummy = AttackWatch.Dummy(ctx).GlobalPosition;
            AttackWatch.Player(ctx).Teleport(new Vector3(dummy.X, 0, dummy.Z + Contact));
        }
        if (ctx.Frame == _releasedFrame + 2 * SettleFrames)
        {
            _clickDistance = d;
            _clickFrame = ctx.Frame;
            _w.Tap(ctx, InputActions.AttackLeft);
        }
    }
}
