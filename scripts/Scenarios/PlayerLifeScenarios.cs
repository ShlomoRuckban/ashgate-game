using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Run;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Run;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the player HP, death and revive scenarios: the player's life events by frame and scripted enemy hits.</summary>
internal sealed class LifeBench
{
    /// <summary>A clear spot in the test room, away from the dummy, the post and the strip.</summary>
    public static readonly Vector3 TestRoomSpot = new(6, 0, 8);

    public List<int> DiedFrames { get; } = [];
    public List<int> OutFrames { get; } = [];
    public List<int> RevivedFrames { get; } = [];
    public List<(int Frame, int Amount)> Damage { get; } = [];

    public int Frame { get; private set; }

    public readonly AttackWatch Keys = new();

    public static PlayerController Player(ScenarioContext ctx) => DodgeSetup.Player(ctx);

    public static RevivePanel Panel(ScenarioContext ctx) => (RevivePanel)ctx.Tree.GetFirstNodeInGroup(RevivePanel.Group);

    public static HpHud Hud(ScenarioContext ctx) => (HpHud)ctx.Tree.GetFirstNodeInGroup(HpHud.Group);

    public static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    public static long Tick => (long)Engine.GetPhysicsFrames();

    public int LastDied => DiedFrames.Count > 0 ? DiedFrames[^1] : -1;

    public int FirstDied => DiedFrames.Count > 0 ? DiedFrames[0] : -1;

    public int FirstRevived => RevivedFrames.Count > 0 ? RevivedFrames[0] : -1;

    public int LastRevived => RevivedFrames.Count > 0 ? RevivedFrames[^1] : -1;

    /// <summary>Records the player's "damage taken", "died", "out" and "revived" events with the frame they came on.</summary>
    public void Listen(ScenarioContext ctx)
    {
        var player = Player(ctx);
        player.TookDamage += amount => Damage.Add((Frame, amount));
        player.Died += () => DiedFrames.Add(Frame);
        player.WentOut += () => OutFrames.Add(Frame);
        player.Revived += () => RevivedFrames.Add(Frame);
    }

    /// <summary>Call first on every watched frame: records the frame and sends due key releases.</summary>
    public void Observe(ScenarioContext ctx)
    {
        Frame = ctx.Frame;
        Keys.Observe(ctx);
    }

    public void EveryFrame(ScenarioScript s, int from, int to, Action<ScenarioContext> each, string label = "watch")
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                Observe(ctx);
                each(ctx);
            }, label);
    }

    /// <summary>A scripted enemy-team hitbox, off. Make it a frame or more before <see cref="HitNow"/>.</summary>
    public static Hitbox Strike(ScenarioContext ctx, string attackId, int damage, int hitStop = 0)
    {
        var hitbox = new Hitbox
        {
            Name = attackId, AttackId = attackId, Damage = damage, Team = Team.Enemies, HitStopTicks = hitStop,
            Size = new Vector3(0.8f, 1.8f, 0.8f), StepsItself = true,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    /// <summary>Puts <paramref name="hitbox"/> on the player, live this tick only (call from an At step): it resolves on this frame.</summary>
    public static void HitNow(Hitbox hitbox, PlayerController player)
    {
        hitbox.GlobalPosition = player.GlobalPosition;
        hitbox.Activate(1);
    }

    /// <summary>Presses the revive button as a click would.</summary>
    public static void PressRevive(ScenarioContext ctx) => Panel(ctx).ReviveButton.EmitSignal(BaseButton.SignalName.Pressed);
}

/// <summary>
/// Kills and revives the player again and again with scripted enemy hits of the player's max HP, each one once the revive's
/// invulnerability is over, and records what the revive panel offered after each death.
/// </summary>
internal sealed class DeathLoop(LifeBench bench, int deaths)
{
    private Hitbox? _strike;
    private int _hitFrame = -1;

    /// <summary>
    /// Per death: the frame; whether the panel opened on the next frame and its button was still disabled (a press doing
    /// nothing) just before the delay ran out; whether it offered a revive after the delay; its detail line.
    /// </summary>
    public List<(int Frame, bool OpenAndWaiting, bool Offered, string Detail)> Seen { get; } = [];

    public bool Done => bench.DiedFrames.Count >= deaths;

    public void Setup(ScenarioContext ctx, string attackId)
    {
        DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
        _strike = LifeBench.Strike(ctx, attackId, LifeBench.Player(ctx).Life.MaxHp);
        bench.Listen(ctx);
    }

    public void Drive(ScenarioContext ctx)
    {
        var player = LifeBench.Player(ctx);
        var panel = LifeBench.Panel(ctx);
        var died = bench.LastDied;
        if (died >= 0 && bench.RevivedFrames.Count < bench.DiedFrames.Count)
        {
            if (ctx.Frame == died + 1) Seen.Add((died, panel.IsOpen, false, panel.DetailLabel.Text));
            // The panel's own tick has run delay - 1 times by now: the button must still be disabled, and a press does nothing.
            if (ctx.Frame == died + panel.ButtonDelayFrames)
            {
                var waiting = panel.IsOpen && panel.ReviveButton.Disabled && !panel.OffersRevive;
                LifeBench.PressRevive(ctx);
                Seen[^1] = Seen[^1] with { OpenAndWaiting = Seen[^1].OpenAndWaiting && waiting && !player.IsLiving };
            }
            if (ctx.Frame == died + panel.ButtonDelayFrames + 2)
            {
                var last = Seen[^1];
                Seen[^1] = last with { Offered = panel.OffersRevive };
                if (panel.OffersRevive) LifeBench.PressRevive(ctx);
            }
            return;
        }
        if (Done || !player.IsLiving || player.IsInvulnerable || ctx.Frame <= _hitFrame + 1) return;
        LifeBench.HitNow(_strike!, player);
        _hitFrame = ctx.Frame;
    }
}

/// <summary>
/// A grunt's swings, whose damage the scenario asserts adds up to the player's max HP (set to three swings), take the player
/// to 0 HP. The player falls on the last hit's tick (dead posture, lying), the HP bar shows 0, the revive panel opens and the
/// grunt stops attacking and targeting them. Keys tapped while dead never reach gameplay. Reviving restores full HP; the
/// player is invulnerable for exactly the revive window and can act again (a dodge), and no press made while dead or on the
/// panel fires after the revive.
/// </summary>
public sealed class PlayerDeathEnemyHitsScenario : Scenario
{
    private const int Last = 720;
    private readonly GruntBench _g = new();
    private readonly LifeBench _b = new();
    private Enemy? _grunt;
    private int _maxHp;
    private int _attacksAtDeath = -1;
    private int _attacksAtRevive = -1;
    private int _lastTargetedFrame = -1;
    private bool _hitWhileDead;
    private bool _deadOnDeathFrame;
    private bool _readsKeysWhileDead;
    private string _atDeath = "";
    private string _afterRevive = "";
    private int _invulnerableFrames;
    private bool _invulnerableGap;
    private int _dodgeTapAt = -1;
    private int _dodgedAt = -1;
    private long _diedTick = -1;
    private readonly List<string> _firedAfterRevive = [];

    public override string Name => "player_death_enemy_hits";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _g.Start(ctx, GruntBench.PlayerSpot);
                _b.Listen(ctx);
            }, "player in the open, listening for life events")
            .At(1, ctx => _grunt = GruntBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -3), "Grunt"), "a grunt 3 m north")
            .At(2, ctx =>
            {
                var player = LifeBench.Player(ctx);
                _maxHp = 3 * GruntBench.Swing(_grunt!).Damage;
                player.UseLifeTuning(player.Life.Tuning with { MaxHp = _maxHp });
                if (player.Life.Hp != _maxHp) ScenarioContext.Fail($"setup: HP {player.Life.Hp}, wanted {_maxHp}");
            }, "max HP = three grunt swings");
        _b.EveryFrame(s, 3, Last, Watch, "watch the fight");
        s.Check(Last, "three landed grunt hits whose damage adds up to the player's max HP took the player to 0", ctx =>
            {
                var landed = _g.PlayerHits.Where(h => h.Hit.Outcome == HitOutcome.Hit && (_b.FirstDied < 0 || h.Frame <= _b.FirstDied)).ToList();
                ctx.Log($"hits {_g.HitsText()}, damage events {string.Join(", ", _b.Damage)}, max HP {_maxHp}, died {string.Join(",", _b.DiedFrames)}");
                return landed.Count == 3 && landed.Sum(h => h.Hit.Damage) == _maxHp && _b.Damage.Take(3).Sum(d => d.Amount) == _maxHp && _b.FirstDied > 0;
            })
            .Check(Last, "the player died on the frame of the last hit, on its world tick, and was dead (lying, posture dead) then", ctx =>
            {
                var third = _g.PlayerHits.Where(h => h.Hit.Outcome == HitOutcome.Hit).Skip(2).FirstOrDefault();
                ctx.Log($"third hit frame {third.Frame} tick {third.Hit.Tick}, died frame {_b.FirstDied}, died tick {_diedTick}; at death: {_atDeath}");
                return _b.FirstDied == third.Frame && _diedTick == third.Hit.Tick && _deadOnDeathFrame;
            })
            .Check(Last, "while dead the grunt started no attack, dropped the player as its target once its swing ended, and landed nothing", ctx =>
            {
                // The brain re-picks its target when it next decides, after the swing that killed (its active and recovery ticks).
                var swing = GruntBench.Swing(_grunt!);
                var dropBy = _b.FirstDied + swing.ActiveSpanTicks + swing.RecoveryTicks + swing.Reaction.HitStopTicks + 2;
                ctx.Log($"attacks at death {_attacksAtDeath}, at revive {_attacksAtRevive}, last targeted on frame {_lastTargetedFrame} (died {_b.FirstDied}, limit {dropBy}), hit {_hitWhileDead}");
                return _attacksAtDeath >= 0 && _attacksAtRevive == _attacksAtDeath && _lastTargetedFrame <= dropBy && !_hitWhileDead;
            })
            .Check(Last, "no gameplay input was read while dead", _ => !_readsKeysWhileDead)
            .Check(Last, "the revive restored full HP and the player was invulnerable for exactly the revive window", ctx =>
            {
                ctx.Log($"after revive: {_afterRevive}; invulnerable frames {_invulnerableFrames} (window {LifeBench.Player(ctx).Life.Tuning.ReviveInvulnerableTicks}), gap {_invulnerableGap}");
                return _b.FirstRevived > 0 && _afterRevive.StartsWith($"HP {_maxHp}/{_maxHp}")
                    && _invulnerableFrames == LifeBench.Player(ctx).Life.Tuning.ReviveInvulnerableTicks && !_invulnerableGap;
            })
            .Check(Last, "nothing pressed while dead or on the panel fired after the revive", ctx =>
            {
                ctx.Log($"fired: {string.Join(", ", _firedAfterRevive)}");
                return _firedAfterRevive.Count == 0;
            })
            .Check(Last, "the player can act again: a dodge tapped after the window fires", ctx =>
            {
                ctx.Log($"dodge tapped {_dodgeTapAt}, started {_dodgedAt}");
                return _dodgeTapAt > 0 && _dodgedAt > _dodgeTapAt && _dodgedAt - _dodgeTapAt <= AttackWatch.InputLatency + 20;
            })
            .At(Last, _ => _g.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _g.Observe(ctx);
        var player = LifeBench.Player(ctx);
        var ai = GruntBench.AI(_grunt!);
        var died = _b.FirstDied;
        var revived = _b.FirstRevived;
        if (died < 0) return;
        var dead = revived < 0;

        if (ctx.Frame == died + 1)
        {
            var hud = LifeBench.Hud(ctx).Shown;
            var panel = LifeBench.Panel(ctx);
            _deadOnDeathFrame = player.Motor.State == MotorState.Dead && player.HitState.Posture == TargetPosture.Dead && hud == (0, _maxHp) && panel.IsOpen;
            _atDeath = $"state {player.Motor.State}, posture {player.HitState.Posture}, HUD {hud}, panel open {panel.IsOpen}";
            _attacksAtDeath = ai.AttacksStarted;
            _diedTick = player.Life.DiedTick;
            ctx.Screenshot("dead");
        }
        if (dead && ctx.Frame > died + 1)
        {
            if (ai.Brain?.TargetId == player.GetInstanceId()) _lastTargetedFrame = ctx.Frame;
            _hitWhileDead |= _g.PlayerHits.Any(h => h.Frame > died && h.Hit.Outcome == HitOutcome.Hit);
            _readsKeysWhileDead |= LifeBench.Pi(ctx).ReadsKeys;
            if (ctx.Frame == died + 5) _b.Keys.Tap(ctx, InputActions.AttackLeft);
            if (ctx.Frame == died + 9) _b.Keys.Tap(ctx, InputActions.Dodge);
            if (ctx.Frame == died + 13) _b.Keys.Tap(ctx, InputActions.Jump);
            if (ctx.Frame == died + 17) _b.Keys.Tap(ctx, InputActions.DownAttack);
            if (ctx.Frame == died + 20) ctx.Screenshot("revive_panel");
            if (ctx.Frame == died + 120)
            {
                _attacksAtRevive = ai.AttacksStarted;
                if (!LifeBench.Panel(ctx).OffersRevive) ScenarioContext.Fail("the revive panel offers no revive 120 frames after a death outside a run");
                LifeBench.PressRevive(ctx);
            }
            return;
        }
        if (revived < 0) return;
        var since = ctx.Frame - revived;
        if (since == 1) _afterRevive = $"HP {player.Life.Hp}/{player.Life.MaxHp}, state {player.Motor.State}, panel open {LifeBench.Panel(ctx).IsOpen}";
        var window = player.Life.Tuning.ReviveInvulnerableTicks;
        // Up to the frame before the dodge tapped below can start its own invulnerable ticks.
        if (since >= 1 && since <= window + 3)
        {
            if (player.IsInvulnerable)
            {
                _invulnerableFrames++;
                if (_invulnerableFrames != since) _invulnerableGap = true;
            }
        }
        if (since >= 1 && _dodgeTapAt < 0)
        {
            var e = player.LastEvents;
            if (e.HasFlag(MotorEvents.AttackStarted)) _firedAfterRevive.Add($"attack@{ctx.Frame}");
            if (e.HasFlag(MotorEvents.DodgeStarted)) _firedAfterRevive.Add($"dodge@{ctx.Frame}");
            if (e.HasFlag(MotorEvents.Jumped)) _firedAfterRevive.Add($"jump@{ctx.Frame}");
        }
        if (since == window + 2)
        {
            _dodgeTapAt = ctx.Frame;
            _b.Keys.Tap(ctx, InputActions.Dodge);
        }
        if (_dodgeTapAt > 0 && _dodgedAt < 0 && player.LastEvents.HasFlag(MotorEvents.DodgeStarted)) _dodgedAt = ctx.Frame;
    }
}

/// <summary>
/// Death clears the input buffer: a dodge pressed during a hit's freeze fires on the first free tick (the control), but the
/// same press followed by a killing hit during the freeze never fires, neither while dead nor after the revive.
/// </summary>
public sealed class PlayerDeathClearsBufferScenario : Scenario
{
    private const int HitStop = 12;
    private const int ControlHit = 10;
    private const int DeathHit = 120;
    private const int Last = 260;
    private readonly LifeBench _b = new();
    private Hitbox? _freeze;
    private Hitbox? _kill;
    private int _controlDodgeAt = -1;
    private int _dodgesAfterDeath;
    private bool _bufferEmptyAfterDeath;
    private bool _bufferHeldPress;

    public override string Name => "player_death_clears_buffer";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _freeze = LifeBench.Strike(ctx, "scenario_freeze_hit", 1, HitStop);
            _kill = LifeBench.Strike(ctx, "scenario_kill_hit", 100_000);
        }, "player in the clear, a freezing hit and a killing hit ready");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            var player = LifeBench.Player(ctx);
            // Control: a dodge pressed in the freeze fires once the freeze and the flinch are over.
            if (ctx.Frame == ControlHit) LifeBench.HitNow(_freeze!, player);
            if (ctx.Frame == ControlHit + 2) _b.Keys.Tap(ctx, InputActions.Dodge);
            if (_controlDodgeAt < 0 && ctx.Frame < DeathHit && player.LastEvents.HasFlag(MotorEvents.DodgeStarted)) _controlDodgeAt = ctx.Frame;
            // The same press, then a killing hit while it waits in the buffer.
            if (ctx.Frame == DeathHit) LifeBench.HitNow(_freeze!, player);
            if (ctx.Frame == DeathHit + 2) _b.Keys.Tap(ctx, InputActions.Dodge);
            if (ctx.Frame == DeathHit + 6)
            {
                _bufferHeldPress = LifeBench.Pi(ctx).Buffer.Count > 0 && player.InHitStop;
                LifeBench.HitNow(_kill!, player);
            }
            if (ctx.Frame == DeathHit + 7) _bufferEmptyAfterDeath = LifeBench.Pi(ctx).Buffer.Count == 0 && _b.LastDied == DeathHit + 6;
            if (ctx.Frame == DeathHit + 50) LifeBench.PressRevive(ctx);
            if (ctx.Frame > DeathHit + 6 && player.LastEvents.HasFlag(MotorEvents.DodgeStarted)) _dodgesAfterDeath++;
        });
        s.Check(Last, "control: the dodge pressed in the freeze fired after it", ctx =>
            {
                ctx.Log($"control dodge at {_controlDodgeAt}");
                return _controlDodgeAt > ControlHit + 2;
            })
            .Check(Last, "the dodge waited in the buffer during the second freeze", _ => _bufferHeldPress)
            .Check(Last, "the killing hit cleared the buffer on its tick", _ => _bufferEmptyAfterDeath)
            .Check(Last, "the revive happened and the dodge never fired", ctx =>
            {
                ctx.Log($"died {string.Join(",", _b.DiedFrames)}, revived {string.Join(",", _b.RevivedFrames)}, dodges after death {_dodgesAfterDeath}");
                return _b.RevivedFrames.Count == 1 && _dodgesAfterDeath == 0;
            })
            .End(Last);
    }
}

/// <summary>
/// In a run (started by the scenario hook, standing in for the dungeon's "run started"), each of the first three deaths
/// offers a revive with the count left, the one on offer included (3, 2, 1); the fourth raises "out" once, offers no revive button, and fails the solo run.
/// </summary>
public sealed class PlayerRunFourthDeathOutScenario : Scenario
{
    private const int Last = 900;
    private readonly LifeBench _b = new();
    private DeathLoop? _loop;
    private RunTracker? _run;
    private string _outState = "";

    public override string Name => "player_run_fourth_death_out";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        _loop = new DeathLoop(_b, 4);
        s.At(0, ctx =>
        {
            _loop.Setup(ctx, "scenario_run_kill");
            _run = RunState.Start(ctx.Tree, LifeBench.Tick);
        }, "start a run, a killing hit ready");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            _loop.Drive(ctx);
            if (_loop.Done && ctx.Frame == _b.LastDied + 40)
            {
                var player = LifeBench.Player(ctx);
                var panel = LifeBench.Panel(ctx);
                _outState = $"life {player.Life.State}, panel open {panel.IsOpen}, button shown {panel.ReviveButton.Visible}, detail '{panel.DetailLabel.Text}', " +
                            $"revive refused {!player.Revive()}, run {_run?.Outcome}";
                ctx.Screenshot("out");
            }
        });
        s.Check(Last, "four deaths happened", _ => _loop.Done && _b.DiedFrames.Count == 4)
            .Check(Last, "the first three deaths offered a revive counting the one on offer: 3, 2 and 1 left", ctx =>
            {
                ctx.Log(string.Join("; ", _loop.Seen));
                var first = _loop.Seen.Take(3).ToList();
                return first.Count == 3 && first.All(x => x.OpenAndWaiting && x.Offered)
                    && first.Select(x => x.Detail).SequenceEqual(new[] { "Revives left: 3", "Revives left: 2", "Revives left: 1" })
                    && _b.RevivedFrames.Count == 3;
            })
            .Check(Last, "the fourth death raised out once and offered no revive", ctx =>
            {
                ctx.Log($"out frames {string.Join(",", _b.OutFrames)}, fourth death {_b.LastDied}; 40 frames later: {_outState}");
                var fourth = _loop.Seen.Count == 4 ? _loop.Seen[3] : default;
                return _b.OutFrames.Count == 1 && _b.OutFrames[0] == _b.LastDied && !fourth.Offered && fourth.Detail == RevivePanel.DetailText(false, null)
                    && _outState == $"life {LifeState.Out}, panel open True, button shown False, detail '{RevivePanel.DetailText(false, null)}', revive refused True, run {RunOutcome.Failed}";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }
}

/// <summary>Outside a run (the test room) dying and reviving five times always offers a revive, with no count.</summary>
public sealed class PlayerTestRoomFiveRevivesScenario : Scenario
{
    private const int Last = 1000;
    private readonly LifeBench _b = new();
    private DeathLoop? _loop;

    public override string Name => "player_test_room_five_revives";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        _loop = new DeathLoop(_b, 5);
        s.At(0, ctx =>
        {
            RunState.Leave();
            _loop.Setup(ctx, "scenario_test_room_kill");
        }, "no run, a killing hit ready");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            _loop.Drive(ctx);
            if (_loop.Done && ctx.Frame == _b.LastDied + LifeBench.Panel(ctx).ButtonDelayFrames + 10 && _b.RevivedFrames.Count < 5)
                ScenarioContext.Fail("the fifth death wasn't revived");
        });
        s.Check(Last, "five deaths, each offered a revive with no count, and five revives", ctx =>
            {
                ctx.Log(string.Join("; ", _loop.Seen));
                return _loop.Seen.Count == 5 && _loop.Seen.All(x => x.OpenAndWaiting && x.Offered && x.Detail == RevivePanel.DetailText(true, null))
                    && _b.RevivedFrames.Count == 5 && _b.OutFrames.Count == 0 && RunState.Current is null;
            })
            .Check(Last, "the player is living at full HP", ctx => LifeBench.Player(ctx).Life is { IsLiving: true } life && life.Hp == life.MaxHp)
            .End(Last);
    }
}

/// <summary>
/// A dead player lying on a room's entry trigger doesn't seal it, however long they lie there; once revived there, the
/// room starts sealing (the control).
/// </summary>
public sealed class RoomDeadPlayerNoSealScenario : Scenario
{
    private const int KillAt = 5;
    private const int PlaceAt = 10;
    private const int ReviveAt = 160;
    private const int Last = 200;
    private readonly RoomBench _r = new();
    private Hitbox? _kill;
    private bool _onTriggerDead;
    private bool _sealedWhileDead;

    public override string Name => "room_dead_player_no_seal";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _r.Start(ctx, RoomBench.InCorridor, godMode: false);
            _kill = LifeBench.Strike(ctx, "scenario_room_kill", 100_000);
        }, "player in the entry corridor, a killing hit ready");
        _r.EveryFrame(s, 1, Last, ctx =>
        {
            var player = RoomBench.Player(ctx);
            var room = RoomBench.Room(ctx);
            if (ctx.Frame == KillAt) LifeBench.HitNow(_kill!, player);
            if (ctx.Frame == PlaceAt) RoomBench.Place(ctx, RoomBench.OnTrigger);
            if (ctx.Frame == PlaceAt + 5)
                _onTriggerDead = !player.IsLiving && player.Motor.State == MotorState.Dead && room.ToLocal(player.GlobalPosition).DistanceTo(RoomBench.OnTrigger) < 0.3f;
            if (ctx.Frame > PlaceAt && ctx.Frame <= ReviveAt) _sealedWhileDead |= room.Flow.Phase != RoomPhase.Open;
            if (ctx.Frame == ReviveAt) player.Revive();
        });
        s.Check(Last, "the dead player lay on the trigger", _ => _onTriggerDead)
            .Check(Last, "the room never sealed while they were dead", ctx =>
            {
                ctx.Log($"events {_r.EventsText()}");
                return !_sealedWhileDead && _r.Events.All(e => e.Frame >= ReviveAt);
            })
            .Check(Last, "once revived on the trigger the room started sealing", ctx => _r.FirstFrame(RoomEventKind.SealStarted) is var f && f >= ReviveAt && f <= ReviveAt + 5)
            .End(Last);
    }
}

/// <summary>
/// A grunt spawned beside a dead player never targets them, starts no attack and lands nothing; once the player is revived
/// it targets them (the control).
/// </summary>
public sealed class GruntIgnoresDeadPlayerScenario : Scenario
{
    private const int KillAt = 5;
    private const int SpawnAt = 10;
    private const int ReviveAt = 300;
    private const int Last = 400;
    private readonly GruntBench _g = new();
    private Hitbox? _kill;
    private Enemy? _grunt;
    private bool _targetedWhileDead;
    private int _attacksWhileDead;
    private int _targetedAfterRevive = -1;

    public override string Name => "grunt_ignores_dead_player";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _g.Start(ctx, GruntBench.PlayerSpot);
            _kill = LifeBench.Strike(ctx, "scenario_arena_kill", 100_000);
        }, "player in the open, a killing hit ready")
            .At(KillAt, ctx => LifeBench.HitNow(_kill!, GruntBench.Player(ctx)), "kill the player")
            .Check(KillAt + 1, "the player is dead", ctx => !GruntBench.Player(ctx).IsLiving)
            .At(SpawnAt, ctx => _grunt = GruntBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(1.5f, 0, 0), "Grunt"), "a grunt 1.5 m beside the dead player");
        _g.EveryFrame(s, SpawnAt + 1, Last, ctx =>
        {
            var player = GruntBench.Player(ctx);
            var ai = GruntBench.AI(_grunt!);
            if (ctx.Frame < ReviveAt)
            {
                _targetedWhileDead |= ai.Brain?.TargetId == player.GetInstanceId();
                _attacksWhileDead = ai.AttacksStarted;
            }
            if (ctx.Frame == ReviveAt) player.Revive();
            if (ctx.Frame > ReviveAt && _targetedAfterRevive < 0 && ai.Brain?.TargetId == player.GetInstanceId()) _targetedAfterRevive = ctx.Frame;
        });
        s.Check(Last, "while the player was dead the grunt never targeted them, attacked or hit", ctx =>
            {
                ctx.Log($"targeted {_targetedWhileDead}, attacks {_attacksWhileDead}, hits {_g.HitsText()}");
                return !_targetedWhileDead && _attacksWhileDead == 0 && _g.PlayerHits.All(h => h.Frame > ReviveAt);
            })
            .Check(Last, "once revived the grunt targets the player", ctx =>
            {
                ctx.Log($"targeted from frame {_targetedAfterRevive}");
                return _targetedAfterRevive > ReviveAt && _targetedAfterRevive <= ReviveAt + 30;
            })
            .At(Last, _ => _g.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Dead with the revive panel open, the Esc menu opens over it and closes again: the revive panel is still open and on
/// top, the cursor stays shown, the mouse isn't recaptured, and no gameplay input passes (keys, a click) until the
/// player revives. After the revive input and the mouse capture come back.
/// </summary>
public sealed class DeadOpenCloseMenuScenario : Scenario
{
    private const int KillAt = 5;
    private const int ReviveAt = 80;
    private const int Last = 110;
    private readonly LifeBench _b = new();
    private Hitbox? _kill;

    public override string Name => "dead_open_close_menu";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _kill = LifeBench.Strike(ctx, "scenario_menu_kill", 100_000);
        }, "player in the clear, a killing hit ready")
        .Check(1, "in play the camera wants the mouse captured", ctx => Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured)
        .At(KillAt, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "kill the player")
        .Check(KillAt + 1, "dead: the revive panel is open on top, the cursor is shown, no gameplay input", ctx =>
            LifeBench.Panel(ctx) is { IsOpen: true, IsTop: true } && UiInputGate.UiWantsCursor
            && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Visible && !LifeBench.Pi(ctx).ReadsKeys)

        .Tap(10, InputActions.SystemMenu)
        .Check(11, "Esc opens the menu over the revive panel", ctx => SystemMenuScenario.Menu(ctx) is { IsOpen: true, IsTop: true } && LifeBench.Panel(ctx).IsOpen)
        .Screenshot(11, "menu_over_revive_panel")
        .Tap(14, InputActions.SystemMenu)
        .Check(15, "Esc closes the menu; the revive panel is still open and on top", ctx =>
            !SystemMenuScenario.Menu(ctx).IsOpen && LifeBench.Panel(ctx) is { IsOpen: true, IsTop: true })
        .Check(16, "the cursor is still shown and the mouse not recaptured", ctx =>
            UiInputGate.UiWantsCursor && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Visible && Cam(ctx).LookBlocked)

        .Press(18, InputActions.MoveRight)
        .Check(19, "D gives no move", ctx => LifeBench.Pi(ctx) is { Active: false } pi && pi.Frame.Move == System.Numerics.Vector2.Zero)
        .Release(20, InputActions.MoveRight)
        .Tap(22, InputActions.AttackLeft)
        .Tap(24, InputActions.Dodge)
        .Check(26, "no press reached the buffer", ctx => LifeBench.Pi(ctx).Buffer.Count == 0)
        .Check(ReviveAt - 1, "still dead with the panel open", ctx => !LifeBench.Player(ctx).IsLiving && LifeBench.Panel(ctx).IsOpen)

        .At(ReviveAt, LifeBench.PressRevive, "press Revive")
        .Check(ReviveAt, "revived: the panel closed and gameplay input is back", ctx =>
            LifeBench.Player(ctx).IsLiving && !LifeBench.Panel(ctx).IsOpen && LifeBench.Pi(ctx).ReadsKeys && !UiInputGate.UiWantsCursor)
        .Check(ReviveAt + 2, "the camera wants the mouse captured again", ctx => Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured && !Cam(ctx).LookBlocked)
        .Check(ReviveAt + 2, "nothing pressed while dead started", ctx =>
            LifeBench.Player(ctx).Motor is { State: MotorState.Grounded } motor && !motor.Chain.IsAttacking)
        .Press(ReviveAt + 4, InputActions.MoveRight)
        .Check(ReviveAt + 5, "D moves again", ctx => LifeBench.Pi(ctx).Frame.Move != System.Numerics.Vector2.Zero)
        .Release(ReviveAt + 6, InputActions.MoveRight)
        .End(Last);

    private static ThirdPersonCamera Cam(ScenarioContext ctx) => ctx.Get<ThirdPersonCamera>("PlayerCamera");
}

/// <summary>
/// HP and combo glue in the test room: the HP bar follows landed hits, a death ends the current combo and keeps the max,
/// and entering a boss room (the hook, until the dungeon calls it) refills a living player's HP.
/// </summary>
public sealed class PlayerHpHudComboScenario : Scenario
{
    private const int Last = 120;
    private readonly LifeBench _b = new();
    private Hitbox? _small;
    private Hitbox? _kill;
    private Hitbox? _onDummy;

    public override string Name => "player_hp_hud_combo";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _small = LifeBench.Strike(ctx, "scenario_small_hit", 30);
            _kill = LifeBench.Strike(ctx, "scenario_hud_kill", 100_000);
            _onDummy = new Hitbox
            {
                Name = "PlayerStrike", AttackId = "scenario_hud_player_strike", Damage = 1, StepsItself = true,
                Size = new Vector3(0.8f, 1.8f, 0.8f), Attacker = LifeBench.Player(ctx),
            };
            ctx.Scene.AddChild(_onDummy);
        }, "player in the clear, scripted hits ready")
        .Check(2, "the HP bar shows full HP", ctx => LifeBench.Hud(ctx).Shown == (LifeBench.Player(ctx).Life.MaxHp, LifeBench.Player(ctx).Life.MaxHp) && LifeBench.Hud(ctx).FillRatio > 0.999f)
        .At(5, ctx => LifeBench.HitNow(_small!, LifeBench.Player(ctx)), "a 30-damage hit")
        .Check(6, "the hit took 30 HP and raised damage taken (30)", ctx =>
            LifeBench.Player(ctx).Life.Hp == LifeBench.Player(ctx).Life.MaxHp - 30 && _b.Damage.Count == 1 && _b.Damage[0].Amount == 30)
        .Check(7, "the HP bar follows", ctx =>
            LifeBench.Hud(ctx) is var hud && hud.Shown == (LifeBench.Player(ctx).Life.MaxHp - 30, LifeBench.Player(ctx).Life.MaxHp)
            && Mathf.Abs(hud.FillRatio - (LifeBench.Player(ctx).Life.MaxHp - 30f) / LifeBench.Player(ctx).Life.MaxHp) < 0.01f
            && hud.ShownText == HpHud.Text(LifeBench.Player(ctx).Life.MaxHp - 30, LifeBench.Player(ctx).Life.MaxHp))
        .Screenshot(7, "hp_bar")
        .At(8, ctx => LifeBench.Player(ctx).EnterBossRoom(), "enter a boss room (hook)")
        .Check(9, "entering a boss room refilled the HP", ctx => LifeBench.Player(ctx).Life.Hp == LifeBench.Player(ctx).Life.MaxHp)

        .At(10, ctx => { _onDummy!.GlobalPosition = ctx.Get<TrainingDummy>("TrainingDummy").GlobalPosition; _onDummy.Activate(1); }, "player hit 1 on the dummy")
        .At(14, ctx => _onDummy!.Activate(1), "player hit 2")
        .At(18, ctx => _onDummy!.Activate(1), "player hit 3")
        .Check(20, "the combo is at 3", ctx => Tracker(ctx) is { Count: 3, Max: 3 })
        .At(22, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "a killing hit")
        .Check(23, "the killing blow took only the HP left, and the player died", ctx =>
            _b.Damage.Count == 2 && _b.Damage[1].Amount == LifeBench.Player(ctx).Life.MaxHp && _b.DiedFrames.Count == 1 && LifeBench.Player(ctx).Life.Hp == 0)
        .Check(23, "death ended the combo and kept the max", ctx => Tracker(ctx) is { Count: 0, Max: 3 })
        .Check(24, "the HP bar shows 0", ctx => LifeBench.Hud(ctx).Shown == (0, LifeBench.Player(ctx).Life.MaxHp) && LifeBench.Hud(ctx).FillRatio < 0.001f)
        .At(25, ctx =>
        {
            if (LifeBench.Player(ctx).EnterBossRoom()) ScenarioContext.Fail("entering a boss room brought a dead player back");
        }, "a boss room doesn't refill a dead player")
        .At(70, LifeBench.PressRevive, "revive")
        .Check(71, "revived at full HP", ctx => LifeBench.Player(ctx).Life is { IsLiving: true } life && life.Hp == life.MaxHp)
        .Check(72, "the HP bar shows full HP again", ctx => LifeBench.Hud(ctx).Shown == (LifeBench.Player(ctx).Life.MaxHp, LifeBench.Player(ctx).Life.MaxHp))
        .End(Last);

    private static ComboTracker Tracker(ScenarioContext ctx) => ctx.Get<ComboTracker>("ComboTracker");
}

/// <summary>
/// Dying with the Esc menu open: the revive panel opens under the menu, which keeps the keys and its focus. The menu key
/// then closes the menu, and the revive panel is still open with the cursor shown and no gameplay input.
/// </summary>
public sealed class MenuOpenThenDieScenario : Scenario
{
    private const int KillAt = 8;
    private const int ReviveAt = 50;
    private readonly LifeBench _b = new();
    private Hitbox? _kill;

    public override string Name => "menu_open_then_die";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _kill = LifeBench.Strike(ctx, "scenario_menu_first_kill", 100_000);
        }, "player in the clear, a killing hit ready")
        .Tap(5, InputActions.SystemMenu)
        .Check(6, "the menu is open on top with focus", ctx => GateWatch.Menu(ctx) is { IsOpen: true, IsTop: true } m && m.ResumeButton.HasFocus())
        .At(KillAt, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "kill the player under the menu")
        .Check(KillAt + 1, "dead: the revive panel opened under the menu, which keeps the top and its focus", ctx =>
            _b.DiedFrames.Count == 1 && LifeBench.Panel(ctx) is { IsOpen: true, IsTop: false }
            && GateWatch.Menu(ctx) is { IsOpen: true, IsTop: true } m && m.ResumeButton.HasFocus() && GateWatch.Held(ctx, 2))
        .Screenshot(KillAt + 1, "menu_over_revive_panel_after_death")
        .Tap(12, InputActions.SystemMenu)
        .Check(13, "the menu key closed the menu; the revive panel is still open and holds the gate", ctx =>
            !GateWatch.Menu(ctx).IsOpen && LifeBench.Panel(ctx).IsOpen && GateWatch.Held(ctx, 1))
        .Tap(15, InputActions.AttackLeft)
        .Tap(17, InputActions.Dodge)
        .Press(19, InputActions.MoveRight)
        .Check(20, "still dead and no gameplay input passes", ctx => !LifeBench.Player(ctx).IsLiving && GateWatch.NoGameplayInput(ctx))
        .Release(21, InputActions.MoveRight)
        .Check(ReviveAt, "the revive panel offers a revive", ctx => LifeBench.Panel(ctx).OffersRevive)
        .At(ReviveAt, LifeBench.PressRevive, "press Revive")
        .Check(ReviveAt + 2, "revived: the gate is released", ctx => LifeBench.Player(ctx).IsLiving && GateWatch.Released(ctx))
        .End(ReviveAt + 3);
}

#if DEBUG
/// <summary>
/// Dying with the dev console open: the revive panel opens under the console, which keeps the keys and its field's focus.
/// Esc then closes the console, and the menu doesn't open. Debug builds only, like the console.
/// </summary>
public sealed class ConsoleOpenThenDieScenario : Scenario
{
    private const int KillAt = 6;
    private readonly LifeBench _b = new();
    private Hitbox? _kill;

    public override string Name => "console_open_then_die";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _kill = LifeBench.Strike(ctx, "scenario_console_kill", 100_000);
        }, "player in the clear, a killing hit ready")
        .Tap(3, Dev.DevConsole.ToggleAction)
        .Check(4, "the console is open with focus", ctx => Console(ctx) is { IsOpen: true, IsTop: true } c && c.InputField.HasFocus())
        .At(KillAt, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "kill the player under the console")
        .Check(KillAt + 1, "dead: the revive panel opened under the console, which keeps the top and its focus", ctx =>
            _b.DiedFrames.Count == 1 && LifeBench.Panel(ctx) is { IsOpen: true, IsTop: false }
            && Console(ctx) is { IsOpen: true, IsTop: true } c && c.InputField.HasFocus() && GateWatch.Held(ctx, 2))
        .At(9, _ => SystemMenuScenario.Escape(true), "press the real Esc key")
        .At(10, _ => SystemMenuScenario.Escape(false), "release Esc")
        .Check(11, "Esc closed the console and didn't open the menu; the revive panel is still open", ctx =>
            !Console(ctx).IsOpen && !GateWatch.Menu(ctx).IsOpen && LifeBench.Panel(ctx).IsOpen && GateWatch.Held(ctx, 1))
        .Check(14, "the menu still isn't open", ctx => !GateWatch.Menu(ctx).IsOpen && LifeBench.Panel(ctx).IsOpen)
        .At(45, LifeBench.PressRevive, "press Revive")
        .Check(47, "revived: the gate is released", ctx => LifeBench.Player(ctx).IsLiving && GateWatch.Released(ctx))
        .End(48);

    private static Dev.DevConsole Console(ScenarioContext ctx) => ctx.Tree.Root.GetNode<Dev.DevConsole>("DevTools/DevConsole");
}
#endif

/// <summary>
/// The revive invulnerability: the body blinks while it runs, and an attack ends it at once (a hit right after lands).
/// It counts world ticks: a 40-tick freeze started on the revive doesn't stretch it past the window.
/// </summary>
public sealed class ReviveInvulnEndsOnAttackScenario : Scenario
{
    private const int FirstKill = 5;
    private const int FirstRevive = 45;
    private const int AttackAt = 60;
    private const int SecondKill = 100;
    private const int SecondRevive = 150;
    private const int Freeze = 40;
    private const int Last = 300;
    private readonly LifeBench _b = new();
    private Hitbox? _kill;
    private Hitbox? _small;
    private readonly HashSet<bool> _bodyShownSeen = [];
    private bool _cueAllWindow = true;
    private int _invulnerableFrames;
    private bool _gap;
    private bool _frozeInWindow;

    public override string Name => "revive_invuln_ends_on_attack";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
                _b.Listen(ctx);
                _kill = LifeBench.Strike(ctx, "scenario_invuln_kill", 100_000);
                _small = LifeBench.Strike(ctx, "scenario_invuln_small", 30);
            }, "player in the clear, scripted hits ready")
            .At(FirstKill, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "kill")
            .At(FirstRevive, ctx =>
            {
                if (!LifeBench.Player(ctx).Revive()) ScenarioContext.Fail("the revive was refused");
            }, "revive");
        for (var f = FirstRevive + 1; f < AttackAt; f++)
            s.At(f, ctx =>
            {
                var player = LifeBench.Player(ctx);
                var seeThrough = BodySeeThrough(player);
                if (seeThrough && !_bodyShownSeen.Contains(true)) ctx.Screenshot("revive_blink");
                _bodyShownSeen.Add(seeThrough);
                if (!player.IsInvulnerable || !player.ReviveCueRunning) _cueAllWindow = false;
            }, "watch the cue");
        s.Check(AttackAt - 1, "invulnerable with the cue running, the body blinking", ctx =>
            {
                ctx.Log($"cue all window {_cueAllWindow}, body see-through values seen {string.Join(",", _bodyShownSeen)}");
                return _cueAllWindow && _bodyShownSeen.Count == 2;
            })
            .Tap(AttackAt, InputActions.AttackLeft)
            .Check(AttackAt + 1, "the attack started and ended the invulnerability and its cue", ctx =>
                LifeBench.Player(ctx) is var p && p.Motor.Chain.IsAttacking && !p.IsInvulnerable && !p.Life.IsInvulnerable
                && !p.ReviveCueRunning && !BodySeeThrough(p))
            .At(AttackAt + 2, ctx => LifeBench.HitNow(_small!, LifeBench.Player(ctx)), "a 30-damage hit inside the old window")
            .Check(AttackAt + 3, "the hit landed", ctx => LifeBench.Player(ctx).Life is var life && life.Hp == life.MaxHp - 30)

            .At(SecondKill, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "kill again")
            .At(SecondRevive, ctx =>
            {
                var player = LifeBench.Player(ctx);
                if (!player.Revive()) ScenarioContext.Fail("the second revive was refused");
                LifeBench.Pi(ctx).Clock.HitStop.Start(LifeBench.Tick, Freeze);
            }, "revive and freeze the player's clock");
        for (var f = SecondRevive + 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var player = LifeBench.Player(ctx);
                var since = ctx.Frame - SecondRevive;
                if (ctx.Frame == SecondRevive + Freeze / 2) _frozeInWindow = player.InHitStop;
                if (!player.IsInvulnerable) return;
                _invulnerableFrames++;
                if (_invulnerableFrames != since) _gap = true;
            }, "count invulnerable frames");
        s.Check(Last, "the window lasted exactly its world ticks through the freeze", ctx =>
            {
                var window = LifeBench.Player(ctx).Life.Tuning.ReviveInvulnerableTicks;
                ctx.Log($"invulnerable frames {_invulnerableFrames} (window {window}), gap {_gap}, frozen mid-window {_frozeInWindow}");
                return _frozeInWindow && _invulnerableFrames == window && !_gap;
            })
            .End(Last);
    }

    /// <summary>Any mesh of the player's body is drawn see-through.</summary>
    private static bool BodySeeThrough(PlayerController player)
    {
        var meshes = player.GetNode("Character").FindChildren("*", nameof(GeometryInstance3D), true, false);
        if (meshes.Count == 0) throw new ScenarioFailure("the player's body has no meshes");
        return meshes.OfType<GeometryInstance3D>().Any(m => m.Transparency > 0f);
    }
}

/// <summary>
/// A guard key held through the death and the revive doesn't raise the guard when input comes back, so it doesn't end the
/// revive window; a fresh press does. Closing the Esc menu with Q held doesn't raise the guard either, until Q is pressed again.
/// </summary>
public sealed class ReviveHeldGuardKeepsInvulnScenario : Scenario
{
    private const int KillAt = 8;
    private const int ReviveAt = 50;
    private readonly LifeBench _b = new();
    private Hitbox? _kill;

    public override string Name => "revive_held_guard_keeps_invuln";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _kill = LifeBench.Strike(ctx, "scenario_guard_kill", 100_000);
        }, "player in the clear, a killing hit ready")
        .Press(3, InputActions.Guard)
        .Check(6, "Q held raises the guard", ctx => LifeBench.Player(ctx).Motor.IsGuarding)
        .At(KillAt, ctx =>
        {
            // From just behind, outside the guard's frontal arc (the hitbox is the attacker).
            var player = LifeBench.Player(ctx);
            _kill!.GlobalPosition = player.GlobalPosition + player.GlobalBasis.Z * 0.35f;
            _kill.Activate(1);
        }, "kill the guarding player from behind")
        .Check(KillAt + 1, "dead", ctx => !LifeBench.Player(ctx).IsLiving && _b.DiedFrames.Count == 1)
        .At(ReviveAt, LifeBench.PressRevive, "press Revive with Q still held")
        .Check(ReviveAt + 2, "revived with Q held: invulnerable, the cue running, no guard", ctx =>
            LifeBench.Player(ctx) is { IsLiving: true, IsInvulnerable: true, ReviveCueRunning: true } p && !p.Motor.IsGuarding && Input.IsActionPressed(InputActions.Guard))
        .Release(ReviveAt + 5, InputActions.Guard)
        .Check(ReviveAt + 7, "still invulnerable after letting go", ctx => LifeBench.Player(ctx) is { IsInvulnerable: true, ReviveCueRunning: true })
        .Press(ReviveAt + 10, InputActions.Guard)
        .Check(ReviveAt + 11, "a fresh Q raises the guard and ends the window", ctx =>
            LifeBench.Player(ctx) is { IsInvulnerable: false, ReviveCueRunning: false } p && p.Motor.IsGuarding)
        .Release(ReviveAt + 12, InputActions.Guard)

        .Press(80, InputActions.Guard)
        .Check(82, "guarding again", ctx => LifeBench.Player(ctx).Motor.IsGuarding)
        .Tap(84, InputActions.SystemMenu)
        .Check(85, "the menu is open", ctx => GateWatch.Menu(ctx).IsOpen)
        .Tap(90, InputActions.SystemMenu)
        .Check(91, "the menu is closed", ctx => !GateWatch.Menu(ctx).IsOpen)
        .Check(93, "Q still held after the menu raises no guard", ctx => !LifeBench.Player(ctx).Motor.IsGuarding && Input.IsActionPressed(InputActions.Guard))
        .Check(100, "still no guard", ctx => !LifeBench.Player(ctx).Motor.IsGuarding)
        .Release(102, InputActions.Guard)
        .Press(105, InputActions.Guard)
        .Check(106, "a fresh Q raises it", ctx => LifeBench.Player(ctx).Motor.IsGuarding)
        .Release(107, InputActions.Guard)
        .End(108);
}

/// <summary>
/// A revive panel closed while the player is still dead (a missed event, or anything else) opens again on the next physics
/// frame, and that close doesn't ask the camera to take the mouse back; the close on revive does.
/// </summary>
public sealed class RevivePanelReopensWhileDeadScenario : Scenario
{
    private readonly LifeBench _b = new();
    private Hitbox? _kill;

    public override string Name => "revive_panel_reopens_while_dead";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            _kill = LifeBench.Strike(ctx, "scenario_reopen_kill", 100_000);
        }, "player in the clear, a killing hit ready")
        .At(5, ctx => LifeBench.HitNow(_kill!, LifeBench.Player(ctx)), "kill")
        .Check(6, "dead with the panel open", ctx => !LifeBench.Player(ctx).IsLiving && LifeBench.Panel(ctx).IsOpen)
        .At(9, ctx => GateWatch.Cam(ctx).ReleaseForFocusLoss(), "the window loses focus while dead")
        .At(10, ctx => LifeBench.Panel(ctx).Close(), "close the panel while dead")
        .Check(10, "the panel is closed and didn't ask the camera to take the mouse back", ctx =>
            !LifeBench.Panel(ctx).IsOpen && !GateWatch.Cam(ctx).CaptureWanted)
        .Check(12, "the panel opened again, its button waiting on the delay", ctx =>
            LifeBench.Panel(ctx) is { IsOpen: true } panel && panel.ReviveButton.Disabled && UiInputGate.IsHeld)
        .Check(50, "and it offers the revive after the delay", ctx => LifeBench.Panel(ctx).OffersRevive)
        .At(50, LifeBench.PressRevive, "press Revive")
        .Check(52, "revived, the panel closed and the camera wants the mouse again", ctx =>
            LifeBench.Player(ctx).IsLiving && !LifeBench.Panel(ctx).IsOpen && GateWatch.Cam(ctx).CaptureWanted)
        .End(53);
}
