using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Sparring;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the scenarios of the player's reactions to enemy hits.</summary>
internal static class ReactionSetup
{
    /// <summary>In the open, away from the dummy, the post and the ledge.</summary>
    public static readonly Vector3 OpenSpot = new(2f, 0f, 1f);

    /// <summary>An enemy hitbox on <paramref name="target"/>, its attacker (the hitbox node itself) standing at <paramref name="target"/> + <paramref name="from"/>.</summary>
    public static Hitbox EnemyStrike(ScenarioContext ctx, string attackId, Vector3 target, Vector3 from, int hitStop, bool knocksDown = false)
    {
        var hitbox = new Hitbox
        {
            Name = attackId, AttackId = attackId, Damage = 5, Position = target + from, Offset = -from, StepsItself = true, ShowVolume = true,
            Team = Team.Enemies, Size = new Vector3(1f, 1.8f, 1f), HitStopTicks = hitStop, KnocksDown = knocksDown,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    /// <summary>Records the resolved hits of the given attackers on the player, stamped with the scenario frame that first sees them.</summary>
    internal sealed class HitLog
    {
        private readonly HashSet<ulong> _attackers = [];
        private ulong _player;
        private int _frame;

        public List<(int Frame, HitEvent Hit)> Hits { get; } = [];

        public void Start(ScenarioContext ctx, params Node[] attackers)
        {
            _player = DodgeSetup.Player(ctx).GetInstanceId();
            foreach (var a in attackers) _attackers.Add(a.GetInstanceId());
            HitPipeline.Instance!.HitResolved += OnHit;
        }

        public void Stop() => HitPipeline.Instance!.HitResolved -= OnHit;

        /// <summary>Call at the start of every frame's step.</summary>
        public void Seen(ScenarioContext ctx) => _frame = ctx.Frame + 1;

        private void OnHit(HitEvent hit)
        {
            if (hit.TargetId == _player && _attackers.Contains(hit.AttackerId)) Hits.Add((_frame, hit));
        }
    }
}

/// <summary>
/// A red sparring swing lands on the player in the startup of L1: on the frame the hit is seen
/// the attack is cancelled into a flinch (its hitbox off), the player is frozen for exactly the
/// swing's hit-stop without moving, then flinches for the flinch ticks of its own clock, and is pushed
/// straight away from the post by the swing's knockback distance (within a tolerance).
/// </summary>
public sealed class PlayerFlinchSparringSwingScenario : Scenario
{
    private const int LastFrame = 220;
    private const float Tolerance = 0.05f;

    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private int _tapFrame = -1;
    private int _hitFrame = -1;
    private int _freeFrame = -1;
    private int _endSeenFrame = -1;
    private Vector3 _atHit;
    private bool _attackingBeforeHit;
    private bool _cancelledAtHit;
    private bool _movedWhileFrozen;
    private float _pushed = float.NaN;
    private float _sideways = float.NaN;

    public override string Name => "player_flinch_sparring_swing";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                _log.Start(ctx, _post);
            }, "post in the open, the player in its hit area facing it");
        for (var f = 1; f <= LastFrame; f++) s.At(f, Watch, "click L1 late in the red warning, watch the hit");
        s.Check(LastFrame, "the post's red swing carries hit-stop and knockback", _ =>
                HitPipeline.Instance!.Attack(_post!.RedAttackId) is { Reaction: { HitStopTicks: > 0, HasKnockback: true, KnocksDown: false } })
            .Check(LastFrame, "the player was in L1 when the red swing hit", _ => _tapFrame > 0 && _attackingBeforeHit)
            .Check(LastFrame, "the hit cancelled the attack into a flinch, its hitbox off", ctx =>
                _cancelledAtHit && _log.Hits.Count == 1 && _log.Hits[0].Hit.Outcome == HitOutcome.Hit
                && DodgeSetup.Player(ctx) is { HitsTaken: 1, Flinches: 1, Knockdowns: 0 })
            .Check(LastFrame, "frozen for exactly the swing's hit-stop, without moving", ctx =>
            {
                ctx.Log($"hit seen on frame {_hitFrame}, clock free on frame {_freeFrame}");
                return _freeFrame - _hitFrame == _post!.RedHitStopTicks && !_movedWhileFrozen
                    && DodgeSetup.Player(ctx).LastReceivedFreezeTicks == _post.RedHitStopTicks;
            })
            .Check(LastFrame, "the flinch lasted its ticks after the freeze", ctx =>
            {
                ctx.Log($"flinch end seen on frame {_endSeenFrame}");
                return _endSeenFrame - _freeFrame == DodgeSetup.Player(ctx).Motor.Reactions.FlinchTicks + 1;
            })
            .Check(LastFrame, $"pushed straight away from the post by the knockback distance (within {Tolerance} m)", ctx =>
            {
                ctx.Log($"pushed {_pushed:0.000} m, sideways {_sideways:0.000} m");
                return Mathf.Abs(_pushed - _post!.RedKnockbackDistance) <= Tolerance && Mathf.Abs(_sideways) <= Tolerance;
            })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var post = _post!;
        var player = DodgeSetup.Player(ctx);
        if (_tapFrame < 0 && post.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 3 } c && c.Swing.Colour == WarningColour.Red)
        {
            _tapFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.AttackLeft, true);
            return;
        }
        if (_tapFrame > 0 && ctx.Frame == _tapFrame + 1) ctx.SendNextFrame(InputActions.AttackLeft, false);
        if (_hitFrame < 0)
        {
            if (_log.Hits.Count == 0)
            {
                if (_tapFrame > 0) _attackingBeforeHit = player.Motor.State == MotorState.Attacking;
                return;
            }
            _hitFrame = ctx.Frame;
            _atHit = player.GlobalPosition;
            _cancelledAtHit = player.Motor.State == MotorState.Flinching && !player.Motor.Chain.IsAttacking
                && player.HitboxOf(new ChainStep(AttackButton.Left, 1)) is { IsActive: false } && player.InHitStop;
            ctx.Screenshot("flinch");
            return;
        }
        if (_freeFrame < 0)
        {
            if (player.InHitStop)
            {
                _movedWhileFrozen |= !player.GlobalPosition.IsEqualApprox(_atHit);
                return;
            }
            _freeFrame = ctx.Frame;
        }
        if (_endSeenFrame < 0 && player.LastEvents.HasFlag(MotorEvents.ReactionEnded)) _endSeenFrame = ctx.Frame;
        if (ctx.Frame == _freeFrame + post.RedKnockbackTicks + 6)
        {
            // The post faces +Z with the player straight in front of it: away is +Z.
            var moved = player.GlobalPosition - _atHit;
            _pushed = moved.Z;
            _sideways = moved.X;
            post.CycleEnabled = false;
        }
    }
}

/// <summary>
/// Q held in front of the post: the red swing is blocked, and the block causes no hit-stop,
/// no flinch and no knockback. The player is pushed only by the guard's pushback distance and keeps guarding.
/// </summary>
public sealed class PlayerBlockedSwingNoReactionScenario : Scenario
{
    private const int LastFrame = 200;
    private const float Tolerance = 0.03f;

    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private int _blockFrame = -1;
    private Vector3 _atBlock;
    private bool _frozen;
    private bool _reacted;
    private float _pushed = float.NaN;

    public override string Name => "player_blocked_swing_no_reaction";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                PostHitLog.GuardCamera(ctx);
                _post = SparringSetup.Post(ctx);
                _log.Start(ctx, _post);
            }, "post in the open, the player in front facing it, the camera behind it")
            .Press(1, InputActions.Guard)
            .Check(2, "the guard is up", ctx => DodgeSetup.Player(ctx).Motor.IsGuarding);
        for (var f = 2; f <= LastFrame; f++) s.At(f, Watch, "watch the block");
        s.Check(LastFrame, "the red swing was blocked", _ => _blockFrame > 0 && _log.Hits[0].Hit.Outcome == HitOutcome.Blocked)
            .Check(LastFrame, "no hit-stop, flinch or knockdown from the block, still guarding", ctx =>
                !_frozen && !_reacted && DodgeSetup.Player(ctx) is { Flinches: 0, Knockdowns: 0, HitsTaken: 0, Motor.IsGuarding: true })
            .Check(LastFrame, $"pushed by the guard's pushback distance, not the swing's knockback (within {Tolerance} m)", ctx =>
            {
                ctx.Log($"pushed {_pushed:0.000} m");
                return Mathf.Abs(_pushed - DodgeSetup.Player(ctx).Motor.Guard.PushbackDistance) <= Tolerance
                    && Mathf.Abs(_pushed - _post!.RedKnockbackDistance) > Tolerance;
            })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        if (_blockFrame < 0)
        {
            if (_log.Hits.Count == 0) return;
            _blockFrame = ctx.Frame;
            _atBlock = player.GlobalPosition;
        }
        _frozen |= player.InHitStop;
        _reacted |= player.Motor.IsReacting || player.Motor.KnockbackTicksLeft > 0;
        if (ctx.Frame == _blockFrame + player.Motor.Guard.PushbackTicks + 6)
        {
            _pushed = (player.GlobalPosition - _atBlock).Z;
            _post!.CycleEnabled = false;
        }
    }
}

/// <summary>
/// A scripted <c>KnocksDown</c> hit floors the player (drawn lying down). A dodge tapped while floored never fires.
/// A second activation during the get-up passes over: no hit event, no damage. Once the get-up and its invulnerable
/// window are over, a <c>KnocksDown</c> hit inside the knockdown-loop guard lands but only flinches.
/// </summary>
public sealed class PlayerKnockdownGetUpScenario : Scenario
{
    private const int FirstHit = 10;
    private const int LastFrame = 200;

    private readonly ReactionSetup.HitLog _log = new();
    private Hitbox? _strike;
    private int _flooredFrame = -1;
    private bool _flooredOk;
    private bool _dodgeTapped;
    private bool _dodged;
    private int _getUpHitFrame = -1;
    private (int Hits, int Damage, int PassedOver) _beforeGetUpHit;
    private bool _passedOverDuringGetUp;
    private int _guardHitFrame = -1;
    private bool _guardHitOk;

    public override string Name => "player_knockdown_get_up";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
                SparringSetup.Quiet(ctx);
                _strike = ReactionSetup.EnemyStrike(ctx, "scenario_knockdown_strike", ReactionSetup.OpenSpot, new Vector3(0, 0, -1f), hitStop: 6, knocksDown: true);
                _log.Start(ctx, _strike);
            }, "player in the open with a knocks-down enemy hitbox on them")
            .Check(1, "the strike's attack data has the KnocksDown flag", _ =>
                HitPipeline.Instance!.Attack("scenario_knockdown_strike") is { Reaction.KnocksDown: true })
            .At(FirstHit, _ => _strike!.Activate(1), "the knocks-down hit");
        for (var f = FirstHit + 1; f <= LastFrame; f++) s.At(f, Watch, "follow the knockdown, the get-up and the loop guard");
        s.Check(LastFrame, "the hit floored the player, drawn lying down, passed over by attacks", _ => _flooredOk)
            .Check(LastFrame, "the dodge tapped while floored never fired", _ => _dodgeTapped && !_dodged)
            .Check(LastFrame, "the activation during the get-up passed over: no event, no damage", ctx =>
                _getUpHitFrame > 0 && _passedOverDuringGetUp)
            .Check(LastFrame, "inside the loop guard the knocks-down hit landed and only flinched", ctx =>
                _guardHitFrame > 0 && _guardHitOk && DodgeSetup.Player(ctx) is { Knockdowns: 1, Flinches: 1, HitsTaken: 2 })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var motor = player.Motor;
        _dodged |= player.LastEvents.HasFlag(MotorEvents.DodgeStarted);
        if (_flooredFrame < 0)
        {
            if (_log.Hits.Count == 0) return;
            _flooredFrame = ctx.Frame;
            var tilt = Mathf.RadToDeg(player.GetNode<Node3D>("Character").Rotation.X);
            _flooredOk = _log.Hits.Count == 1 && _log.Hits[0].Hit.Outcome == HitOutcome.Hit && motor.State == MotorState.KnockedDown
                && player.Knockdowns == 1 && player.HitState.Posture == TargetPosture.Floored
                && Mathf.IsEqualApprox(tilt, player.KnockdownTiltDegrees, 0.5f);
            return;
        }
        if (!_dodgeTapped && motor.State == MotorState.KnockedDown && motor.ReactionTick == 10)
        {
            _dodgeTapped = true;
            ctx.Screenshot("knocked_down");
            ctx.SendNextFrame(InputActions.Dodge, true);
        }
        else if (_dodgeTapped && motor.State == MotorState.KnockedDown && motor.ReactionTick == 11)
        {
            ctx.SendNextFrame(InputActions.Dodge, false);
        }
        if (motor.State == MotorState.GettingUp && motor.ReactionTick == motor.Reactions.GetUpTicks / 2) ctx.Screenshot("getting_up");
        if (_getUpHitFrame < 0 && motor.State == MotorState.GettingUp && motor.ReactionTick == 2)
        {
            _getUpHitFrame = ctx.Frame;
            _beforeGetUpHit = (player.HitsTaken, player.DamageTaken, HitPipeline.Instance!.PassedOverCount);
            _strike!.Activate(3);
            return;
        }
        if (_getUpHitFrame > 0 && ctx.Frame == _getUpHitFrame + 5)
        {
            _passedOverDuringGetUp = player.HitsTaken == _beforeGetUpHit.Hits && player.DamageTaken == _beforeGetUpHit.Damage
                && _log.Hits.Count == 1 && HitPipeline.Instance!.PassedOverCount > _beforeGetUpHit.PassedOver
                && player.HitState.Posture == TargetPosture.GettingUp;
        }
        if (_getUpHitFrame > 0 && _guardHitFrame < 0 && motor.State == MotorState.Grounded && !motor.IsInvulnerable)
        {
            if (motor.KnockdownGuardTicksLeft <= 0) ScenarioContext.Fail("the loop guard ran out before the player was vulnerable again");
            _guardHitFrame = ctx.Frame;
            _strike!.Activate(1);
            return;
        }
        if (_guardHitFrame > 0 && ctx.Frame == _guardHitFrame + 2)
        {
            _guardHitOk = _log.Hits.Count == 2 && _log.Hits[1].Hit is { Outcome: HitOutcome.Hit, Reaction.KnocksDown: true, Damage: > 0 }
                && motor.State == MotorState.Flinching;
        }
    }
}

/// <summary>
/// A hitbox's poise damage is attack data: set, the registered spec and a landed hit's event carry it;
/// left at its default, the spec has none and the hit takes poise equal to its damage.
/// </summary>
public sealed class HitboxPoiseDamageScenario : Scenario
{
    private readonly List<HitEvent> _hits = [];
    private Hitbox? _set;
    private Hitbox? _unset;

    public override string Name => "hitbox_poise_damage";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            SparringSetup.Quiet(ctx);
            var dummy = DummySetup.Dummy(ctx).GlobalPosition;
            // Set before it enters the tree: the hitbox registers its spec in _Ready.
            _set = new Hitbox
            {
                Name = "scenario_poise_set", AttackId = "scenario_poise_set", Damage = 5, PoiseDamage = 3, Position = dummy, StepsItself = true,
                Team = Team.Players, Size = new Vector3(1f, 1.8f, 1f),
            };
            ctx.Scene.AddChild(_set);
            _unset = HitStopSetup.Strike(ctx, "scenario_poise_unset", dummy, new Vector3(0, 0, 1f));
            HitPipeline.Instance!.HitResolved += OnHit;
        }, "two hitboxes of the player's team on the dummy, one with poise damage 3")
        .Check(1, "the specs: 3 when set, none (the damage) when not", _ =>
            HitPipeline.Instance!.Attack("scenario_poise_set") is { PoiseDamage: 3, PoiseDamageDealt: 3 }
            && HitPipeline.Instance.Attack("scenario_poise_unset") is { PoiseDamage: null, PoiseDamageDealt: 5 })
        .At(10, _ => _set!.Activate(1), "the set one hits")
        .At(80, _ => _unset!.Activate(1), "the unset one hits")
        .Check(150, "the events carry 3 and the damage", _ =>
            _hits.Count == 2 && _hits[0] is { AttackId: "scenario_poise_set", PoiseDamage: 3 } && _hits[1] is { AttackId: "scenario_poise_unset", PoiseDamage: 5 })
        .At(150, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
        .End(150);

    private void OnHit(HitEvent hit)
    {
        if (hit.Outcome == HitOutcome.Hit && hit.AttackId.StartsWith("scenario_poise")) _hits.Add(hit);
    }
}

/// <summary>
/// A pack stand-in: three enemy hitboxes take turns hitting the player every 4 ticks, each with
/// 10 ticks of hit-stop. In no window of the freeze budget's length is the player frozen for more
/// than the budget, and the pack does use the budget up (assumption: proves the cap is what holds it).
/// </summary>
public sealed class PlayerFreezeBudgetPackScenario : Scenario
{
    private const int HitStop = 10;
    private const int Every = 4;
    private const int Begin = 10;
    private const int LastFrame = 300;

    private readonly List<Hitbox> _pack = [];
    private readonly List<bool> _frozen = [];

    public override string Name => "player_freeze_budget_pack";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            SparringSetup.Quiet(ctx);
            // The pack's 70 hits would kill the shipped HP; this measures freezes, so the player gets the most HP allowed.
            var player = DodgeSetup.Player(ctx);
            player.UseLifeTuning(player.Life.Tuning with { MaxHp = PlayerLifeTuning.MaxMaxHp });
            Vector3[] from = [new(0, 0, -1f), new(1f, 0, 0), new(-1f, 0, 0)];
            for (var i = 0; i < from.Length; i++)
                _pack.Add(ReactionSetup.EnemyStrike(ctx, $"scenario_pack_strike_{i}", ReactionSetup.OpenSpot, from[i], HitStop));
        }, "player in the open with the most HP allowed, three enemy hitboxes with hit-stop on them");
        for (var f = Begin; f <= LastFrame - 10; f += Every)
        {
            var index = (f - Begin) / Every % 3;
            s.At(f, _ => _pack[index].Activate(1), $"pack hitbox {index} strikes");
        }
        for (var f = Begin; f <= LastFrame; f++) s.At(f, ctx => _frozen.Add(DodgeSetup.Player(ctx).InHitStop), "note whether the player is frozen");
        s.Check(LastFrame, "the player is still alive", ctx => DodgeSetup.Player(ctx).IsLiving);
        s.Check(LastFrame, "the pack's hits landed", ctx => DodgeSetup.Player(ctx).HitsTaken >= 50)
            .Check(LastFrame, "never frozen more than the budget in any window, and the budget was used up", ctx =>
            {
                var budget = AttackWatch.Pi(ctx).Clock.HitStop.Budget;
                var most = 0;
                for (var start = 0; start + budget.WindowTicks <= _frozen.Count; start++)
                    most = Mathf.Max(most, _frozen.Skip(start).Take(budget.WindowTicks).Count(x => x));
                ctx.Log($"most frozen frames in a {budget.WindowTicks}-frame window: {most} (budget {budget.FrozenTicks})");
                return most == budget.FrozenTicks;
            })
            .End(LastFrame);
    }
}

/// <summary>
/// The same pack, with a dodge tapped right after its first hit: hits during the flinch don't
/// restart it, so the buffered dodge fires on the first free tick, within 40 frames of the tap.
/// </summary>
public sealed class PlayerPackDodgeOutScenario : Scenario
{
    private const int HitStop = 10;
    private const int Every = 4;
    private const int Begin = 10;
    private const int MaxWait = 40;
    private const int LastFrame = 120;

    private readonly List<Hitbox> _pack = [];
    private int _tapFrame = -1;
    private int _dodgeFrame = -1;

    public override string Name => "player_pack_dodge_out";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            SparringSetup.Quiet(ctx);
            Vector3[] from = [new(0, 0, -1f), new(1f, 0, 0), new(-1f, 0, 0)];
            for (var i = 0; i < from.Length; i++)
                _pack.Add(ReactionSetup.EnemyStrike(ctx, $"scenario_pack_strike_{i}", ReactionSetup.OpenSpot, from[i], HitStop));
        }, "player in the open, three enemy hitboxes with hit-stop on them");
        for (var f = Begin; f <= LastFrame - 10; f += Every)
        {
            var index = (f - Begin) / Every % 3;
            s.At(f, _ => _pack[index].Activate(1), $"pack hitbox {index} strikes");
        }
        for (var f = Begin + 1; f <= LastFrame; f++)
            s.At(f, ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                if (_tapFrame < 0 && player.HitsTaken > 0)
                {
                    _tapFrame = ctx.Frame;
                    ctx.SendNextFrame(InputActions.Dodge, true);
                }
                else if (_tapFrame > 0 && ctx.Frame == _tapFrame + 1)
                {
                    ctx.SendNextFrame(InputActions.Dodge, false);
                }
                if (_dodgeFrame < 0 && player.LastEvents.HasFlag(MotorEvents.DodgeStarted)) _dodgeFrame = ctx.Frame;
            }, "tap a dodge after the first hit, watch for it");
        s.Check(LastFrame, $"the dodge fired within {MaxWait} frames of the tap", ctx =>
            {
                ctx.Log($"tapped on frame {_tapFrame}, dodge seen on frame {_dodgeFrame}");
                return _tapFrame > 0 && _dodgeFrame > _tapFrame && _dodgeFrame - _tapFrame <= MaxWait;
            })
            .End(LastFrame);
    }
}

/// <summary>
/// The post's orange swing lands on a free player (the red one before it is skipped): its knockback
/// (1.0 m over 10 ticks) is longer than the flinch, so the flinch lasts the knockback's ticks and the
/// player is pushed the whole distance straight away from the post (within a tolerance).
/// </summary>
public sealed class PlayerOrangeSwingFullPushScenario : Scenario
{
    private const int LastFrame = 260;
    private const float Tolerance = 0.05f;

    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private int _hitFrame = -1;
    private int _freeFrame = -1;
    private int _endSeenFrame = -1;
    private Vector3 _atHit;
    private float _pushed = float.NaN;
    private float _sideways = float.NaN;

    public override string Name => "player_orange_swing_full_push";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                _post.Cycle.SkipSwing();
                _log.Start(ctx, _post);
            }, "post in the open with its red swing skipped, the player in its hit area");
        for (var f = 1; f <= LastFrame; f++) s.At(f, Watch, "watch the orange swing land");
        s.Check(LastFrame, "the orange swing landed once on the free player", _ =>
                _log.Hits.Count == 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit } h && h.AttackId == _post!.OrangeAttackId)
            .Check(LastFrame, "the flinch lasted the knockback's ticks, longer than the flinch ticks", ctx =>
            {
                ctx.Log($"clock free on frame {_freeFrame}, flinch end seen on frame {_endSeenFrame}");
                var motor = DodgeSetup.Player(ctx).Motor;
                return _post!.OrangeKnockbackTicks > motor.Reactions.FlinchTicks && _endSeenFrame - _freeFrame == _post.OrangeKnockbackTicks + 1;
            })
            .Check(LastFrame, $"pushed straight away from the post by the whole knockback distance (within {Tolerance} m)", ctx =>
            {
                ctx.Log($"pushed {_pushed:0.000} m, sideways {_sideways:0.000} m");
                return Mathf.Abs(_pushed - _post!.OrangeKnockbackDistance) <= Tolerance && Mathf.Abs(_sideways) <= Tolerance;
            })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        if (_hitFrame < 0)
        {
            if (_log.Hits.Count == 0) return;
            _hitFrame = ctx.Frame;
            _atHit = player.GlobalPosition;
            return;
        }
        if (_freeFrame < 0)
        {
            if (player.InHitStop) return;
            _freeFrame = ctx.Frame;
        }
        if (_endSeenFrame < 0 && player.LastEvents.HasFlag(MotorEvents.ReactionEnded)) _endSeenFrame = ctx.Frame;
        if (ctx.Frame == _freeFrame + _post!.OrangeKnockbackTicks + 6)
        {
            // The post faces +Z with the player straight in front of it: away is +Z.
            var moved = player.GlobalPosition - _atHit;
            _pushed = moved.Z;
            _sideways = moved.X;
            _post.CycleEnabled = false;
        }
    }
}

/// <summary>
/// Only the dodge's invulnerable ticks protect: a <c>KnocksDown</c> enemy hit landing on the dodge's
/// tick 16 (recovery) cancels the dodge and floors the player.
/// </summary>
public sealed class PlayerKnockdownInDodgeRecoveryScenario : Scenario
{
    private const int DodgeFrame = 10;
    private const int LastFrame = 80;
    private const int HitDodgeTick = 16;
    private static readonly Vector3 StrikeFrom = new(0, 0, -1f);

    private readonly ReactionSetup.HitLog _log = new();
    private Hitbox? _strike;
    private int _strikeFrame = -1;
    private bool _flooredAfterHit;

    public override string Name => "player_knockdown_in_dodge_recovery";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
                SparringSetup.Quiet(ctx);
                _strike = ReactionSetup.EnemyStrike(ctx, "scenario_dodge_recovery_knockdown", ReactionSetup.OpenSpot + new Vector3(0, 0, 6f), StrikeFrom,
                    hitStop: 6, knocksDown: true);
                _log.Start(ctx, _strike);
            }, "player in the open, a knocks-down enemy hitbox off to the side")
            .Check(DodgeFrame - 1, "standing with the default dodge", ctx =>
                DodgeSetup.FramesAreDefault(ctx) && DodgeSetup.Player(ctx).Motor.State == MotorState.Grounded)
            .Tap(DodgeFrame, InputActions.Dodge);
        for (var f = DodgeFrame + 1; f <= LastFrame; f++) s.At(f, Watch, "strike on the dodge's tick 16, watch the knockdown");
        s.Check(LastFrame, "the knocks-down hit landed on dodge tick 16, in recovery", ctx =>
                _strikeFrame > 0 && _log.Hits.Count == 1 && _log.Hits[0] is { Frame: var seen, Hit.Outcome: HitOutcome.Hit } && seen == _strikeFrame + 1
                && DodgeSetup.Player(ctx).Motor.Dodge.PhaseAt(HitDodgeTick) == DodgePhase.Recovery)
            .Check(LastFrame, "the dodge was cancelled and the player floored", ctx =>
                _flooredAfterHit && DodgeSetup.Player(ctx) is { Knockdowns: 1, Flinches: 0 })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var motor = player.Motor;
        if (_strikeFrame < 0)
        {
            if (motor.State != MotorState.Dodging || motor.DodgeTick != HitDodgeTick - 1) return;
            // The motor steps to tick 16 before the strike checks for bodies on this frame.
            _strike!.Position = HitStopSetup.Flat(player.GlobalPosition) + StrikeFrom;
            _strike.Activate(1);
            _strikeFrame = ctx.Frame;
            return;
        }
        if (ctx.Frame == _strikeFrame + 1)
            _flooredAfterHit = _log.Hits.Count == 1 && motor is { State: MotorState.KnockedDown, DodgeTick: -1 };
    }
}

/// <summary>
/// Presses made during a received hit's freeze don't age through the freeze or the flinch: a jump
/// pressed on the freeze's first frame jumps on the first free tick, and a dodge pressed on a second
/// hit's first frozen frame dodges on the first free tick.
/// </summary>
public sealed class PlayerPressesSurviveReactionScenario : Scenario
{
    private const int HitStop = 10;
    private const int JumpHit = 10;
    private const int DodgeHit = 150;
    private const int LastFrame = 220;

    private Hitbox? _strike;
    private int _jumpFreeFrame = -1;
    private bool _jumpedOnFreeTick;
    private int _dodgeFreeFrame = -1;
    private bool _dodgedOnFreeTick;
    private bool _actedEarly;

    public override string Name => "player_presses_survive_reaction";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
                SparringSetup.Quiet(ctx);
                _strike = ReactionSetup.EnemyStrike(ctx, "scenario_press_survive", ReactionSetup.OpenSpot, new Vector3(0, 0, -1f), hitStop: HitStop);
            }, "player in the open with an enemy hitbox on them");
        Strike(s, JumpHit, InputActions.Jump, "jump");
        Strike(s, DodgeHit, InputActions.Dodge, "dodge");
        for (var f = JumpHit + 1; f <= LastFrame; f++) s.At(f, Watch, "watch for the first free ticks");
        s.Check(LastFrame, "the jump pressed on the first frozen frame fired on the first free tick", ctx =>
            {
                ctx.Log($"free after the first hit on frame {_jumpFreeFrame}, after the second on frame {_dodgeFreeFrame}");
                return _jumpFreeFrame > 0 && _jumpedOnFreeTick;
            })
            .Check(LastFrame, "the dodge pressed on the first frozen frame fired on the first free tick", _ => _dodgeFreeFrame > 0 && _dodgedOnFreeTick)
            .Check(LastFrame, "nothing fired during a freeze or a flinch", _ => !_actedEarly)
            .End(LastFrame);
    }

    private void Strike(ScenarioScript s, int frame, string action, string label) => s
        .Check(frame, $"standing free on the strike's spot ({label})", ctx =>
            DodgeSetup.Player(ctx) is { Motor.State: MotorState.Grounded, Motor.IsReacting: false } p
            && HitStopSetup.Flat(p.GlobalPosition).DistanceTo(ReactionSetup.OpenSpot) < 0.05f)
        .At(frame, _ => _strike!.Activate(1), $"an enemy hit with hit-stop, no knockback ({label})")
        .Check(frame + 1, $"frozen and flinching on the press frame ({label})", ctx =>
            DodgeSetup.Player(ctx) is { InHitStop: true, Motor.State: MotorState.Flinching })
        .Tap(frame + 1, action);

    private void Watch(ScenarioContext ctx)
    {
        var player = DodgeSetup.Player(ctx);
        var events = player.LastEvents;
        if (player.Motor.IsReacting) _actedEarly |= (events & (MotorEvents.Jumped | MotorEvents.DodgeStarted)) != 0;
        if (!events.HasFlag(MotorEvents.ReactionEnded)) return;
        if (ctx.Frame < DodgeHit)
        {
            _jumpFreeFrame = ctx.Frame;
            _jumpedOnFreeTick = events.HasFlag(MotorEvents.Jumped);
        }
        else
        {
            _dodgeFreeFrame = ctx.Frame;
            _dodgedOnFreeTick = events.HasFlag(MotorEvents.DodgeStarted);
        }
    }
}
