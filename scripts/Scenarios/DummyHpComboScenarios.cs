using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Hits;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Scripted hitbox activations on the training dummy whose attacker is the
/// player: each hit lowers the dummy's HP by the damage and adds 1 to the
/// combo, until the dummy is at 0 HP. With no more hits the HP refills after
/// exactly its refill ticks on the dummy's clock, and the combo resets on the
/// exact timeout tick of the player's clock while the max combo stays. A hit
/// by another attacker lowers the HP but doesn't add; the next player hit
/// starts a new combo at 1. Every step waits for the hit event or the state
/// change it checks, never for a fixed frame.
/// </summary>
public sealed class DummyHpComboScenario : Scenario
{
    private const int ActiveTicks = 2;
    private const int GapTicks = 6;
    private const int PlayerHits = 4;
    private const int OtherDamage = 10;
    private const int LastFrame = 600;

    private enum Phase { Combo, Waiting, OtherHit, NewCombo, Hud, Done }

    private readonly List<HitEvent> _events = [];
    private Hitbox? _playerHitbox;
    private Hitbox? _otherHitbox;
    private HitPipeline? _pipeline;
    private Phase _phase = Phase.Combo;
    private int _damage;
    private int _seenEvents;
    private int _sinceEvent;
    private int _hpBefore;
    private long _zeroOwnTick = -1;
    private bool _refilled;
    private bool _reset;
    private int _lastCount = -1;
    private long _lastPlayerTick = -1;

    public override string Name => "dummy_hp_combo";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, new Vector3(-1.5f, 0, 3));
            var dummy = Dummy(ctx);
            // Four hits empty the default HP; the first three lower it by the full damage.
            _damage = dummy.MaxHp / PlayerHits + 1;
            _playerHitbox = Strike(ctx, "PlayerStrike", "scenario_player_strike", _damage);
            _playerHitbox.Attacker = DodgeSetup.Player(ctx);
            _otherHitbox = Strike(ctx, "OtherStrike", "scenario_other_strike", OtherDamage);
            // No attacker node, so its team comes from the export; Players, or the resolver drops it on the dummy.
            _otherHitbox.Team = Team.Players;
            _pipeline = HitPipeline.Instance;
            _pipeline!.HitResolved += OnHit;
            _hpBefore = dummy.Health.Hp;
        }, "two hitboxes on the dummy (one the player's), the player out of reach, listen for hit events");

        s.Check(1, "the dummy starts at full HP with no combo", ctx =>
            Dummy(ctx) is var d && d.Health.Hp == d.MaxHp && d.Health.MaxHp == d.MaxHp && Tracker(ctx) is { Count: 0, Max: 0 });

        for (var f = 2; f < LastFrame; f++) s.At(f, Drive, "drive the next step once the previous one is observed");

        // Screenshots are for the PR only; their frames match the default data.
        s.Screenshot(20, "combo_2")
            .Screenshot(60, "hp_zero_combo_4")
            .Screenshot(135, "hp_refilled")
            .Screenshot(200, "new_combo_max_4")
            .Check(LastFrame, "every step was reached", _ => _phase == Phase.Done)
            .At(LastFrame, _ => Unsubscribe(), "stop listening")
            .End(LastFrame);
    }

    private void Drive(ScenarioContext ctx)
    {
        var dummy = Dummy(ctx);
        var tracker = Tracker(ctx);
        var newEvent = _events.Count > _seenEvents ? _events[_seenEvents] : (HitEvent?)null;
        if (_events.Count > _seenEvents + 1) ScenarioContext.Fail($"{_events.Count - _seenEvents} hit events in one tick; expected one");
        if (newEvent is { } hit)
        {
            _seenEvents++;
            _sinceEvent = 0;
            OnEvent(ctx, dummy, tracker, hit);
        }
        else _sinceEvent++;

        switch (_phase)
        {
            case Phase.Combo:
            case Phase.NewCombo:
                if (Ready(_playerHitbox!)) _playerHitbox!.Activate(ActiveTicks);
                break;
            case Phase.OtherHit:
                if (Ready(_otherHitbox!)) _otherHitbox!.Activate(ActiveTicks);
                break;
            case Phase.Waiting:
                Watch(dummy, tracker);
                if (_refilled && _reset) _phase = Phase.OtherHit;
                break;
            case Phase.Hud:
                // The HUD and the label update on the rendered frame; give them one.
                if (_sinceEvent < 2) break;
                var hud = ctx.Get<ComboHud>("ComboHud");
                if (hud.ShownText != ComboHud.Text(1, PlayerHits))
                    ScenarioContext.Fail($"the HUD shows '{hud.ShownText}'; expected '{ComboHud.Text(1, PlayerHits)}'");
                var label = dummy.GetNode<Label3D>("HpLabel");
                if (label.Text != TrainingDummy.HpText(dummy.Health) || dummy.Health.Hp == dummy.MaxHp)
                    ScenarioContext.Fail($"the label over the dummy shows '{label.Text}' at {dummy.Health.Hp} HP");
                _phase = Phase.Done;
                break;
        }
        _hpBefore = dummy.Health.Hp;
        _lastCount = tracker.Count;
        _lastPlayerTick = tracker.PlayerTick;
    }

    private void OnEvent(ScenarioContext ctx, TrainingDummy dummy, ComboTracker tracker, HitEvent hit)
    {
        var playerId = DodgeSetup.Player(ctx).GetInstanceId();
        if (hit.Outcome != HitOutcome.Hit || hit.TargetId != dummy.GetInstanceId())
            ScenarioContext.Fail($"unexpected event {hit}");
        var expectedHp = System.Math.Max(0, _hpBefore - hit.Damage);
        if (dummy.Health.Hp != expectedHp)
            ScenarioContext.Fail($"HP {dummy.Health.Hp} after a {hit.Damage} hit from {_hpBefore}; expected {expectedHp}");
        switch (_phase)
        {
            case Phase.Combo:
                // The event reports the HP the hit took (IHittable.LastHitHpLost): the last one takes only what is left.
                var expected = System.Math.Min(_damage, _hpBefore);
                if (hit.AttackerId != playerId || hit.Damage != expected) ScenarioContext.Fail($"expected a player hit for {expected}, got {hit}");
                if (tracker.Count != _seenEvents || tracker.Max != _seenEvents)
                    ScenarioContext.Fail($"after player hit {_seenEvents} the combo is {tracker.Count} (max {tracker.Max})");
                if (_seenEvents < PlayerHits && dummy.Health.Hp == 0) ScenarioContext.Fail($"HP reached 0 after only {_seenEvents} hits");
                if (_seenEvents == PlayerHits)
                {
                    if (dummy.Health.Hp != 0) ScenarioContext.Fail($"HP {dummy.Health.Hp} after {PlayerHits} hits; expected 0");
                    _zeroOwnTick = dummy.LastHitOwnTick;
                    _phase = Phase.Waiting;
                }
                break;
            case Phase.OtherHit:
                if (hit.AttackerId == playerId || hit.Damage != OtherDamage) ScenarioContext.Fail($"expected the other attacker's hit, got {hit}");
                if (tracker.Count != 0 || tracker.Max != PlayerHits)
                    ScenarioContext.Fail($"another attacker's hit changed the combo to {tracker.Count} (max {tracker.Max})");
                _phase = Phase.NewCombo;
                break;
            case Phase.NewCombo:
                if (hit.AttackerId != playerId) ScenarioContext.Fail($"expected a player hit, got {hit}");
                if (tracker.Count != 1 || tracker.Max != PlayerHits)
                    ScenarioContext.Fail($"a player hit after the reset gave combo {tracker.Count} (max {tracker.Max}); expected 1 (max {PlayerHits})");
                _phase = Phase.Hud;
                break;
            default:
                ScenarioContext.Fail($"unexpected hit event in phase {_phase}: {hit}");
                break;
        }
    }

    private void Watch(TrainingDummy dummy, ComboTracker tracker)
    {
        if (!_refilled)
        {
            var own = dummy.State.Tick - _zeroOwnTick;
            if (dummy.Health.Hp == dummy.MaxHp)
            {
                if (own != dummy.HpRefillTicks)
                    ScenarioContext.Fail($"HP refilled {own} dummy ticks after reaching 0; expected {dummy.HpRefillTicks}");
                _refilled = true;
            }
            else if (dummy.Health.Hp != 0) ScenarioContext.Fail($"HP {dummy.Health.Hp} while waiting for the refill");
        }
        if (!_reset)
        {
            var since = tracker.PlayerTick - tracker.Counter.LastHitTick;
            if (tracker.Count == 0)
            {
                if (since != tracker.TimeoutTicks || _lastCount != PlayerHits || _lastPlayerTick != tracker.PlayerTick - 1)
                    ScenarioContext.Fail($"the combo reset {since} player ticks after the last hit (it was {_lastCount} one tick before); expected {tracker.TimeoutTicks}");
                if (tracker.Max != PlayerHits) ScenarioContext.Fail($"max combo {tracker.Max} after the reset; expected {PlayerHits}");
                _reset = true;
            }
            else if (tracker.Count != PlayerHits) ScenarioContext.Fail($"combo {tracker.Count} while waiting for the reset");
        }
    }

    private bool Ready(Hitbox hitbox) => !hitbox.IsActive && _sinceEvent >= GapTicks;

    private void OnHit(HitEvent hit) => _events.Add(hit);

    private void Unsubscribe()
    {
        if (_pipeline is not null) _pipeline.HitResolved -= OnHit;
        _pipeline = null;
    }

    private static Hitbox Strike(ScenarioContext ctx, string name, string attackId, int damage)
    {
        var hitbox = new Hitbox
        {
            Name = name, AttackId = attackId, Damage = damage,
            Position = Dummy(ctx).GlobalPosition, StepsItself = true, ShowVolume = true,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    private static TrainingDummy Dummy(ScenarioContext ctx) => ctx.Get<TrainingDummy>("TrainingDummy");

    private static ComboTracker Tracker(ScenarioContext ctx) => ctx.Get<ComboTracker>("ComboTracker");
}
