using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Feedback;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared helpers for the hit-stop and knockback scenarios.</summary>
internal static class HitStopSetup
{
    /// <summary>The north wall's inner face; a dummy against it stands at this plus its radius.</summary>
    public const float NorthWallFace = -5f;

    public const float DummyRadius = 0.35f;

    /// <summary>
    /// A scripted hitbox whose box sits on <paramref name="target"/> while the hitbox node, the
    /// attacker knockback pushes away from, stands at <paramref name="target"/> + <paramref name="from"/>.
    /// </summary>
    public static Hitbox Strike(ScenarioContext ctx, string attackId, Vector3 target, Vector3 from, int hitStop = 0,
        float knockback = 0f, int knockbackTicks = 8, Node? attacker = null, Team team = Team.Players)
    {
        var hitbox = new Hitbox
        {
            Name = attackId, AttackId = attackId, Damage = 5, Position = target + from, Offset = -from, StepsItself = true, ShowVolume = true,
            Attacker = attacker, Team = team, Size = new Vector3(1f, 1.8f, 1f),
            HitStopTicks = hitStop, KnockbackDistance = knockback, KnockbackTicks = knockbackTicks,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    public static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);
}

/// <summary>
/// L1 lands on the dummy: player and dummy hold their gameplay ticks for exactly the
/// attack's hit-stop ticks of world time (the global clock runs on, the camera shakes),
/// then both move on together. L1's hitbox stays on through the freeze. A click made
/// during the freeze starts L2 on L1's first chain-window tick of the player's clock.
/// The dummy is pushed straight back by L1's knockback distance in its knockback ticks.
/// </summary>
public sealed class HitStopFreezesBothScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 160;

    private readonly AttackWatch _w = new();
    private int _hitFrame = -1;
    private long _playerTick;
    private long _dummyTick;
    private Vector3 _playerAtHit;
    private Vector3 _dummyAtHit;
    private int _frozenObservations;
    private int _unfreezeFrame = -1;
    private bool _bothMovedByOne;
    private bool _movedWhileFrozen;
    private bool _hitboxOffWhileFrozen;
    private bool _shookWhileFrozen;
    private Vector3? _dummyAfterPush;
    private long _dummyTickAfterPush;
    private bool _timeScaleChanged;

    public override string Name => "hitstop_freezes_both";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                SparringSetup.Quiet(ctx);
                FeedbackRig.Feedback().ShakeEnabled = true;
                // Side view, so the screenshot shows the sword in the dummy; the camera doesn't change an attack with no direction held.
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(120), Mathf.DegToRad(-15));
            }, "player in front of the dummy, shake on")
            .Check(Begin - 1, "the shipped L1 has a hit-stop and a knockback", ctx =>
                AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0] is { HitStopTicks: > 0, KnockbackDistance: > 0f, KnockbackTicks: > 0 });
        AttackWatch.EveryFrame(s, _w, Begin, Last, Watch);
        s.Check(Last, "L1 hit the dummy", _ => _hitFrame > 0 && _w.Hits.Count >= 1 && _w.Hits[0].AttackId.EndsWith(".L1"))
            .Check(Last, "the hit event carries L1's hit-stop and knockback", ctx =>
                _w.Hits[0].Reaction == AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0].Reaction)
            .Check(Last, "player and dummy held their ticks for exactly the hit-stop ticks, then both moved on by one", ctx =>
            {
                var n = AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0].HitStopTicks;
                ctx.Log($"held for {_frozenObservations - 1} world ticks (data {n}), released on frame {_unfreezeFrame}");
                return _frozenObservations - 1 == n && _bothMovedByOne;
            })
            .Check(Last, "nobody moved during the freeze and L1's hitbox stayed on", _ => !_movedWhileFrozen && !_hitboxOffWhileFrozen)
            .Check(Last, "the camera shook during the freeze (shake runs on world ticks)", _ => _shookWhileFrozen)
            .Check(Last, "the global clock was never touched", _ => !_timeScaleChanged)
            .Check(Last, "the click made during the freeze started L2 on L1's first chain-window tick, the hit-stop later in world time", ctx =>
            {
                var l1 = AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                if (_w.Starts.Count < 2) ScenarioContext.Fail($"only {_w.Starts.Count} attacks started");
                var l2 = _w.Starts[1];
                ctx.Log($"L2 started on L1 tick {l2.PreviousTick + 1}, {l2.Frame - _w.Starts[0].Frame} frames after L1");
                return AttackWatch.Names([l2.Step]) == "L2" && l2.PreviousTick + 1 == l1.ChainWindow.Start
                    && l2.Frame - _w.Starts[0].Frame == l1.ChainWindow.Start + l1.HitStopTicks;
            })
            .Check(Last, "the dummy was pushed straight back by L1's knockback distance in its knockback ticks", ctx =>
            {
                var l1 = AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                if (_dummyAfterPush is null) ScenarioContext.Fail("the push never ended before L2 landed");
                var moved = HitStopSetup.Flat(_dummyAfterPush.Value - _dummyAtHit);
                ctx.Log($"pushed {moved} ({moved.Length():F3} m, data {l1.KnockbackDistance}) over {_dummyTickAfterPush - _dummyTick} dummy ticks");
                return Mathf.Abs(moved.Length() - l1.KnockbackDistance) < 0.02f && moved.Z < 0 && Mathf.Abs(moved.X) < 0.01f
                    && _dummyTickAfterPush - _dummyTick == l1.KnockbackTicks;
            })
            .At(Last, _ => FeedbackRig.Feedback().ShakeEnabled = false, "shake back off")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = AttackWatch.Player(ctx);
        var dummy = AttackWatch.Dummy(ctx);
        var playerTick = AttackWatch.Pi(ctx).Clock.Tick;
        if (Engine.TimeScale != 1.0) _timeScaleChanged = true;
        if (ctx.Frame == Begin)
        {
            _w.Tap(ctx, InputActions.AttackLeft);
            return;
        }
        if (_hitFrame < 0)
        {
            if (_w.Hits.Count == 0) return;
            _hitFrame = ctx.Frame;
            _playerTick = playerTick;
            _dummyTick = dummy.State.Tick;
            _playerAtHit = player.GlobalPosition;
            _dummyAtHit = dummy.GlobalPosition;
            _frozenObservations = 1;
            // Clicked during the freeze: buffered on the held tick.
            _w.Tap(ctx, InputActions.AttackLeft);
            ctx.Screenshot("hitstop_l1");
            return;
        }
        if (_unfreezeFrame < 0)
        {
            if (playerTick == _playerTick && dummy.State.Tick == _dummyTick)
            {
                _frozenObservations++;
                if (player.GlobalPosition != _playerAtHit || dummy.GlobalPosition != _dummyAtHit) _movedWhileFrozen = true;
                if (player.HitboxOf(new ChainStep(AttackButton.Left, 1)) is not { IsActive: true }) _hitboxOffWhileFrozen = true;
                if (FeedbackRig.Offset(ctx) != Vector2.Zero) _shookWhileFrozen = true;
                return;
            }
            _unfreezeFrame = ctx.Frame;
            _bothMovedByOne = playerTick == _playerTick + 1 && dummy.State.Tick == _dummyTick + 1;
        }
        if (_dummyAfterPush is null && _w.Hits.Count == 1 && dummy.State.DriveTicksLeft == 0)
        {
            _dummyAfterPush = dummy.GlobalPosition;
            _dummyTickAfterPush = dummy.State.Tick;
        }
    }
}

/// <summary>
/// A hit by the player's own attack lands while the player is in a dodge's invulnerable
/// window: the dummy freezes for the hit-stop, the dodging player doesn't, so the
/// invulnerable window still lasts exactly its ticks of world time.
/// </summary>
public sealed class HitStopSkipsDodgeScenario : Scenario
{
    private const int HitStop = 10;
    private const int DodgeAt = 20;
    private const int Last = 90;

    private Hitbox? _strike;
    private int _invulnerableObservations;
    private bool _playerHeld;
    private long _lastPlayerTick = long.MinValue;
    private bool _dodgeSeen;
    private int _dummyHeldObservations;
    private long _dummyTickAtHit = -1;

    public override string Name => "hitstop_skips_dodge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, new Vector3(2f, 0f, -1f));
                SparringSetup.Quiet(ctx);
                var dummy = DummySetup.Dummy(ctx);
                // The player's own attack (a stand-in for a projectile still flying while they dodge).
                _strike = HitStopSetup.Strike(ctx, "scenario_owned_strike", dummy.GlobalPosition, new Vector3(0, 0, 1f), hitStop: HitStop,
                    attacker: DodgeSetup.Player(ctx));
            }, "player in the open, a hitbox of the player's on the dummy")
            .Check(DodgeAt - 1, "standing with the default dodge", ctx =>
                DodgeSetup.FramesAreDefault(ctx) && DodgeSetup.Player(ctx).Motor.State == MotorState.Grounded)
            .Tap(DodgeAt, InputActions.Dodge);

        for (var f = DodgeAt; f <= Last; f++)
            s.At(f, Watch, "watch the dodge and the dummy");

        s.Check(Last, "the hit landed on the dummy during the dodge, and the player's hit-stop was skipped", ctx =>
                DummySetup.Dummy(ctx).HitsTaken == 1 && DodgeSetup.Player(ctx).HitStopsSkippedWhileDodging == 1)
            .Check(Last, "the dummy held its tick for the hit-stop", _ => _dummyHeldObservations == HitStop)
            .Check(Last, "the player's clock never held during the dodge", _ => _dodgeSeen && !_playerHeld)
            .Check(Last, "the invulnerable window lasted exactly its ticks of world time", ctx =>
            {
                ctx.Log($"invulnerable on {_invulnerableObservations} frames");
                return _invulnerableObservations == DodgeSetup.Player(ctx).Motor.Dodge.InvulnerableTicks;
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = DodgeSetup.Player(ctx);
        var dummy = DummySetup.Dummy(ctx);
        var tick = AttackWatch.Pi(ctx).Clock.Tick;
        if (player.Motor.State == MotorState.Dodging)
        {
            _dodgeSeen = true;
            if (tick == _lastPlayerTick) _playerHeld = true;
        }
        _lastPlayerTick = tick;
        if (player.Motor.IsInvulnerable)
        {
            // First invulnerable tick seen: the strike lands on the next tick, still inside the window.
            if (_invulnerableObservations++ == 0) _strike!.Activate(1);
        }
        if (dummy.HitsTaken == 1)
        {
            if (_dummyTickAtHit < 0) _dummyTickAtHit = dummy.State.Tick;
            else if (dummy.State.Tick == _dummyTickAtHit) _dummyHeldObservations++;
        }
    }
}

/// <summary>
/// Knockback stops at walls. Pushed head-on into the north wall, the dummy stops at it.
/// Pushed into it at 45°, it never goes through and slides along it, keeping the part of
/// the push along the wall (the choice recorded in progress.md).
/// </summary>
public sealed class KnockbackWallsScenario : Scenario
{
    private const float Distance = 1.5f;
    private const int Ticks = 10;
    private const int HeadOn = 10;
    private const int Angled = 60;
    private const int Last = 110;
    private static readonly Vector3 NearWall = new(0f, 0f, -4.2f);

    private Hitbox? _headOn;
    private Hitbox? _angled;
    private float _minZ = float.MaxValue;
    private Vector3 _headOnEnd;

    public override string Name => "knockback_walls";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        var contactZ = HitStopSetup.NorthWallFace + HitStopSetup.DummyRadius;
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, new Vector3(-2f, 0f, 3f));
                SparringSetup.Quiet(ctx);
                DummySetup.Dummy(ctx).Teleport(NearWall);
                _headOn = HitStopSetup.Strike(ctx, "scenario_push_head_on", NearWall, new Vector3(0, 0, 1f), knockback: Distance, knockbackTicks: Ticks);
                _angled = HitStopSetup.Strike(ctx, "scenario_push_angled", NearWall, new Vector3(-1f, 0, 1f), knockback: Distance, knockbackTicks: Ticks);
            }, "dummy 0.8 m from the north wall, two pushes ready")
            .Check(HeadOn - 1, "the dummy rests on the floor near the wall", ctx =>
                DummySetup.Dummy(ctx) is var d && d.State.OnFloor && d.GlobalPosition.DistanceTo(NearWall) < 0.01f)
            .At(HeadOn, _ => _headOn!.Activate(1), "push it straight into the wall");
        for (var f = HeadOn; f <= Last; f++)
            s.At(f, ctx => _minZ = Mathf.Min(_minZ, DummySetup.Dummy(ctx).GlobalPosition.Z), "watch the dummy");
        s.Check(HeadOn + Ticks + 5, "head-on: the push ended against the wall, short of its distance", ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                _headOnEnd = d.GlobalPosition;
                ctx.Log($"head-on: ended at {_headOnEnd}, closest z {_minZ}");
                return d.HitsTaken == 1 && d.State.DriveTicksLeft == 0 && Mathf.Abs(_headOnEnd.Z - contactZ) < 0.03f
                    && Mathf.Abs(_headOnEnd.X) < 0.01f && _minZ > contactZ - 0.02f;
            })
            .Screenshot(HeadOn + Ticks + 5, "knockback_head_on")
            .At(Angled - 5, ctx => DummySetup.Dummy(ctx).Teleport(NearWall), "back 0.8 m from the wall")
            .At(Angled, _ => _angled!.Activate(1), "push it into the wall at 45°")
            .Check(Angled + Ticks + 5, "at 45°: never through the wall, it slid along it by the push's along-wall part", ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                var end = d.GlobalPosition;
                var along = Distance * Mathf.Cos(Mathf.Pi / 4);
                ctx.Log($"angled: ended at {end}, closest z {_minZ}, expected x {along:F3}");
                return d.HitsTaken == 2 && d.State.DriveTicksLeft == 0 && _minZ > contactZ - 0.02f
                    && Mathf.Abs(end.Z - contactZ) < 0.03f && Mathf.Abs(end.X - along) < 0.05f && d.State.OnFloor;
            })
            .Screenshot(Angled + Ticks + 5, "knockback_angled")
            .Check(Last, "it stays put against the wall afterwards", ctx => DummySetup.Dummy(ctx).Velocity == Vector3.Zero && _minZ > contactZ - 0.02f)
            .End(Last);
    }
}

/// <summary>
/// The player stands against the north wall and another attacker's hit knocks the dummy
/// into them: the dummy stops at the player, and the player stays inside the room.
/// </summary>
public sealed class KnockbackHitIntoPinnedPlayerScenario : Scenario
{
    private const int HitAt = 10;
    private const int Last = 50;
    private static readonly Vector3 Pinned = new(0f, 0f, HitStopSetup.NorthWallFace + 0.35f);
    private static readonly Vector3 DummyStart = new(0f, 0f, -3.6f);

    private Hitbox? _push;
    private float _minGap = float.MaxValue;
    private float _minPlayerZ = float.MaxValue;

    public override string Name => "knockback_hit_into_pinned_player";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, Pinned);
                SparringSetup.Quiet(ctx);
                DummySetup.Dummy(ctx).Teleport(DummyStart);
                _push = HitStopSetup.Strike(ctx, "scenario_push_into_player", DummyStart, new Vector3(0, 0, 1f), hitStop: 4, knockback: 1.5f, knockbackTicks: 10);
            }, "player against the north wall, the dummy 1.05 m in front of them")
            .Check(HitAt - 1, "setup: the player is against the wall and the dummy on the floor", ctx =>
                Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.Z - Pinned.Z) < 0.02f && DummySetup.Dummy(ctx).State.OnFloor)
            .At(HitAt, _ => _push!.Activate(1), "knock the dummy north into the player");
        for (var f = HitAt; f <= Last; f++)
            s.At(f, ctx =>
            {
                var p = DodgeSetup.Player(ctx).GlobalPosition;
                var d = DummySetup.Dummy(ctx).GlobalPosition;
                _minGap = Mathf.Min(_minGap, HitStopSetup.Flat(p - d).Length());
                _minPlayerZ = Mathf.Min(_minPlayerZ, p.Z);
            }, "watch both");
        s.Check(Last, "the dummy was hit, never got closer than contact, and the player stayed inside", ctx =>
            {
                ctx.Log($"closest centres {_minGap:F3} m, player's lowest z {_minPlayerZ:F3}");
                return DummySetup.Dummy(ctx).HitsTaken == 1 && _minGap > DummySetup.ContactDistance - 0.01f
                    && _minPlayerZ > HitStopSetup.NorthWallFace + 0.34f && Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.X) < 0.01f;
            })
            .Check(Last, "the dummy stopped at the player, short of the push's distance", ctx =>
                DummySetup.Dummy(ctx).GlobalPosition.Z > Pinned.Z + DummySetup.ContactDistance - 0.03f)
            .End(Last);
    }
}

/// <summary>
/// The combo timeout counts the player's gameplay tick. Combo 3, then the player is hit
/// four times by an enemy attack with hit-stop and deals no hits: the combo's ticks left
/// hold during each hit-stop, and it resets exactly the timeout plus the summed hit-stop
/// after the last hit that added.
/// </summary>
public sealed class ComboTimeoutHitStopScenario : Scenario
{
    private const int HitStop = 10;
    private static readonly int[] OwnHits = [10, 20, 30];
    private static readonly int[] EnemyHits = [40, 60, 80, 100];
    private const int Last = 260;
    private static readonly Vector3 PlayerSpot = new(2f, 0f, 1f);

    private Hitbox? _own;
    private Hitbox? _enemy;
    private int _comboThreeFrame = -1;
    private int _resetFrame = -1;
    private long _lastTicksLeft = -1;
    private int _heldObservations;

    public override string Name => "combo_timeout_with_hit_stop";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, PlayerSpot);
                SparringSetup.Quiet(ctx);
                var player = DodgeSetup.Player(ctx);
                _own = HitStopSetup.Strike(ctx, "scenario_combo_strike", DummySetup.Dummy(ctx).GlobalPosition, new Vector3(0, 0, 1f), attacker: player);
                _enemy = HitStopSetup.Strike(ctx, "scenario_enemy_strike", PlayerSpot, new Vector3(0, 0, 1f), hitStop: HitStop, team: Team.Enemies);
            }, "player in the open; a hitbox of the player's on the dummy and an enemy hitbox with hit-stop on the player");
        foreach (var f in OwnHits) s.At(f, _ => _own!.Activate(1), "the player hits the dummy");
        foreach (var f in EnemyHits) s.At(f, _ => _enemy!.Activate(1), "an enemy hits the player");
        for (var f = OwnHits[0]; f <= Last; f++) s.At(f, Watch, "watch the combo");

        s.Check(EnemyHits[0] - 1, "combo 3 from the player's hits", ctx => Tracker(ctx).Count == 3)
            .Check(Last, "the player took 4 hits and dealt no more", ctx =>
                DodgeSetup.Player(ctx) is { HitsTaken: 4, HitsDealt: 3 })
            .Check(Last, "the ticks left held for every hit-stop tick", ctx =>
            {
                ctx.Log($"held on {_heldObservations} frames");
                return _heldObservations == EnemyHits.Length * HitStop;
            })
            .Check(Last, "the combo reset exactly the timeout plus the summed hit-stop after combo 3, and max stayed 3", ctx =>
            {
                var t = Tracker(ctx);
                ctx.Log($"combo 3 on frame {_comboThreeFrame}, reset on frame {_resetFrame}, timeout {t.TimeoutTicks}");
                return _resetFrame - _comboThreeFrame == t.TimeoutTicks + EnemyHits.Length * HitStop && t.Count == 0 && t.Max == 3;
            })
            .End(Last);
    }

    private static ComboTracker Tracker(ScenarioContext ctx) => ctx.Get<ComboTracker>("ComboTracker");

    private void Watch(ScenarioContext ctx)
    {
        var t = Tracker(ctx);
        if (_comboThreeFrame < 0)
        {
            if (t.Count == 3) _comboThreeFrame = ctx.Frame;
            else return;
        }
        if (_resetFrame >= 0) return;
        if (t.Count == 0)
        {
            _resetFrame = ctx.Frame;
            return;
        }
        var left = t.Counter.TicksLeft(t.PlayerTick);
        if (left == _lastTicksLeft) _heldObservations++;
        _lastTicksLeft = left;
    }
}
