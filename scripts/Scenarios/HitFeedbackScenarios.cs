using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Feedback;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the hit feedback scenarios: scripted hitboxes, an event log and the camera offset.</summary>
internal sealed class FeedbackRig
{
    public static readonly Vector3 PlayerSpot = new(0.5f, 0, -0.6f);

    public readonly List<(HitEvent Hit, long Tick)> Events = [];
    public readonly HashSet<ulong> Sparks = [];
    public readonly HashSet<ulong> Numbers = [];
    public DamageNumber? NewestNumber;
    public HitSpark? NewestSpark;

    public void Listen() => HitPipeline.Instance!.HitResolved += OnHit;

    public void Stop() => HitPipeline.Instance!.HitResolved -= OnHit;

    private void OnHit(HitEvent hit) => Events.Add((hit, (long)Engine.GetPhysicsFrames()));

    /// <summary>A scripted hitbox. Without an attacker it fights for <paramref name="team"/>: Players to hit the dummy, Enemies to hit the player.</summary>
    public static Hitbox Strike(ScenarioContext ctx, string name, string attackId, int damage, Vector3 at, Node? attacker = null,
        Team team = Team.Players)
    {
        var hitbox = new Hitbox
        {
            Name = name, AttackId = attackId, Damage = damage, Position = at, StepsItself = true, ShowVolume = true,
            Attacker = attacker, Team = team,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    public static TrainingDummy Dummy(ScenarioContext ctx) => ctx.Get<TrainingDummy>("TrainingDummy");

    public static HitFeedback Feedback() => HitFeedback.Instance ?? throw new ScenarioFailure("no HitFeedback autoload");

    public static Vector2 Offset(ScenarioContext ctx)
    {
        var cam = PlayerMovementScenario.Camera(ctx).Camera ?? throw new ScenarioFailure("the player camera has no Camera3D");
        return new Vector2(cam.HOffset, cam.VOffset);
    }

    /// <summary>Records every spark and damage number in the tree; call each frame.</summary>
    public void Collect(ScenarioContext ctx)
    {
        foreach (var n in ctx.Tree.GetNodesInGroup(HitSpark.Group).OfType<HitSpark>())
            if (Sparks.Add(n.GetInstanceId())) NewestSpark = n;
        foreach (var n in ctx.Tree.GetNodesInGroup(DamageNumber.Group).OfType<DamageNumber>())
            if (Numbers.Add(n.GetInstanceId())) NewestNumber = n;
    }

    public static void Place(ScenarioContext ctx)
    {
        PlayerMovementScenario.Player(ctx).Teleport(PlayerSpot);
        // Look from behind the player toward the dummy at (0, 0, -3).
        PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(10), Mathf.DegToRad(-12));
    }
}

/// <summary>
/// With shake turned on: a landed hit the player caused moves the camera
/// offset away from zero on the tick after the hit and for exactly the data's
/// shake ticks, then it is zero again. A hit by another attacker leaves it at
/// zero, and so does every tick without a recent player hit.
/// </summary>
public sealed class HitFeedbackShakeScenario : Scenario
{
    private const int PlayerHitFrame = 20;
    private const int OtherHitFrame = 60;
    private const int EndFrame = 100;

    private readonly FeedbackRig _rig = new();
    private Hitbox? _playerStrike;
    private Hitbox? _otherStrike;
    private int _duration;
    private float _strength;
    private bool _sawShake;
    private bool _sawShakeEnd;

    public override string Name => "hit_feedback_shake";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            FeedbackRig.Place(ctx);
            var dummy = FeedbackRig.Dummy(ctx).GlobalPosition;
            _playerStrike = FeedbackRig.Strike(ctx, "PlayerStrike", "feedback_player_strike", 17, dummy, PlayerMovementScenario.Player(ctx));
            _otherStrike = FeedbackRig.Strike(ctx, "OtherStrike", "feedback_other_strike", 11, dummy);
            var feedback = FeedbackRig.Feedback();
            if (feedback.ShakeEnabled) ScenarioContext.Fail("shake should be off in scenarios until a scenario turns it on");
            feedback.ShakeEnabled = true;
            _duration = feedback.Shake.Tuning.DurationTicks;
            _strength = feedback.Shake.Tuning.StrengthFor("feedback_player_strike");
            if (_duration < 1 || _strength <= 0f) ScenarioContext.Fail($"shake data is off: {_duration} ticks, {_strength} m");
            var t = feedback.Shake.Tuning;
            if (!(t.StrengthFor("warrior.L3") > t.StrengthFor("warrior.L2") && t.StrengthFor("warrior.L2") > t.StrengthFor("warrior.L1")
                  && t.StrengthFor("warrior.R2") > t.StrengthFor("warrior.R1") && t.PerAttack.Count == 5))
                ScenarioContext.Fail("the Warrior attacks' shake entries didn't load from the data, or the finishers aren't the strongest");
            _rig.Listen();
        }, "turn shake on, spawn a player-owned and a foreign hitbox on the dummy");

        for (var f = 1; f < EndFrame; f++) s.At(f, Watch, "camera offset matches the latest player hit");

        s.At(PlayerHitFrame, _ => _playerStrike!.Activate(6), "player-owned hit")
            .Screenshot(PlayerHitFrame + 2, "shake_spark_number")
            .At(OtherHitFrame, _ => _otherStrike!.Activate(6), "foreign hit")
            .Check(EndFrame, "one player hit and one foreign hit, both landed", _ =>
                _rig.Events.Count == 2
                && _rig.Events[0].Hit is { Outcome: HitOutcome.Hit, AttackId: "feedback_player_strike" }
                && _rig.Events[1].Hit is { Outcome: HitOutcome.Hit, AttackId: "feedback_other_strike" })
            .Check(EndFrame, "the camera shook after the player hit and was back at zero after the shake ticks", _ => _sawShake && _sawShakeEnd)
            .At(EndFrame, _ => { _rig.Stop(); FeedbackRig.Feedback().ShakeEnabled = false; }, "stop listening, shake back off")
            .End(EndFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var now = (long)Engine.GetPhysicsFrames();
        var offset = FeedbackRig.Offset(ctx).Length();
        var playerHit = _rig.Events.LastOrDefault(e => e.Hit.AttackId == "feedback_player_strike");
        var since = playerHit.Hit.AttackId is null ? long.MaxValue : now - playerHit.Tick;
        var shouldShake = since >= 1 && since <= _duration;
        if (shouldShake && offset <= 0f)
            ScenarioContext.Fail($"no camera offset {since} tick(s) after the player hit (shake lasts {_duration})");
        if (!shouldShake && offset != 0f)
            ScenarioContext.Fail($"camera offset {offset} with no player hit in the last {_duration} ticks ({since} since)");
        if (offset > _strength + 1e-4f) ScenarioContext.Fail($"camera offset {offset} is above the attack's strength {_strength}");
        if (since == 1) _sawShake = true;
        if (since == _duration + 1) _sawShakeEnd = true;
    }
}

/// <summary>With shake left at its scenario default (off), a player hit still lands and the camera offset stays zero.</summary>
public sealed class HitFeedbackShakeOffScenario : Scenario
{
    private const int HitFrame = 20;
    private const int EndFrame = 50;

    private readonly FeedbackRig _rig = new();
    private Hitbox? _strike;

    public override string Name => "hit_feedback_shake_off";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            FeedbackRig.Place(ctx);
            _strike = FeedbackRig.Strike(ctx, "PlayerStrike", "feedback_player_strike", 17, FeedbackRig.Dummy(ctx).GlobalPosition,
                PlayerMovementScenario.Player(ctx));
            _rig.Listen();
        }, "spawn a player-owned hitbox on the dummy, leave shake at its default")
            .Check(0, "shake is off by default in scenarios", _ => !FeedbackRig.Feedback().ShakeEnabled);

        for (var f = 1; f < EndFrame; f++)
            s.At(f, ctx =>
            {
                var offset = FeedbackRig.Offset(ctx);
                if (offset != Vector2.Zero) ScenarioContext.Fail($"camera offset {offset} while shake is off");
            }, "camera offset stays zero");

        s.At(HitFrame, _ => _strike!.Activate(6), "player-owned hit")
            .Check(EndFrame, "the player hit landed", _ =>
                _rig.Events.Count == 1 && _rig.Events[0].Hit is { Outcome: HitOutcome.Hit, AttackId: "feedback_player_strike" })
            .Check(EndFrame, "the shake never ran", _ => !FeedbackRig.Feedback().Shake.Active)
            .At(EndFrame, _ => _rig.Stop(), "stop listening")
            .At(EndFrame + 1, ctx =>
            {
                var player = PlayerMovementScenario.Player(ctx);
                var parent = player.GetParent();
                parent.RemoveChild(player);
                if (PlayerController.Local is not null) ScenarioContext.Fail("Local still set after the player left the tree");
                parent.AddChild(player);
                if (PlayerController.Local != player) ScenarioContext.Fail("Local not restored when the player re-entered the tree");
            }, "the local player leaves and re-enters the tree")
            .End(EndFrame + 1);
    }
}

/// <summary>
/// Each landed hit on the dummy shows exactly one spark on it and one damage
/// number over it with the event's damage, clear of the HP label; a second
/// number while the first still shows starts one step higher. A landed hit on
/// the local player shows a spark but no number; an avoided hit (god mode)
/// shows neither. Every effect frees itself afterwards.
/// </summary>
public sealed class HitFeedbackSparksNumbersScenario : Scenario
{
    private const int FirstHit = 20;
    private const int SecondHit = 40;
    private const int PlayerHit = 100;
    private const int AvoidedHit = 140;
    private const int EndFrame = 220;

    /// <summary>Half a line of the HP label's text plus half a line of the number's, so the two don't overlap.</summary>
    private const float LabelClearance = 0.3f;

    private readonly FeedbackRig _rig = new();
    private readonly HashSet<long> _checked = [];
    private readonly List<DamageNumber> _dummyNumbers = [];
    private bool _stackedClear;
    private Hitbox? _light;
    private Hitbox? _heavy;
    private Hitbox? _onPlayer;

    public override string Name => "hit_feedback_sparks_numbers";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            FeedbackRig.Place(ctx);
            var dummy = FeedbackRig.Dummy(ctx).GlobalPosition;
            _light = FeedbackRig.Strike(ctx, "LightStrike", "feedback_light", 17, dummy);
            _heavy = FeedbackRig.Strike(ctx, "HeavyStrike", "feedback_heavy", 23, dummy);
            _onPlayer = FeedbackRig.Strike(ctx, "PlayerStrike", "feedback_on_player", 9, FeedbackRig.PlayerSpot, team: Team.Enemies);
            _rig.Listen();
        }, "spawn two hitboxes on the dummy and one on the player")
            .Check(0, "the scene's player is the local player", ctx => PlayerController.Local == PlayerMovementScenario.Player(ctx));

        for (var f = 1; f < EndFrame; f++) s.At(f, Watch, "sparks and numbers match the hits so far");

        s.At(FirstHit, _ => _light!.Activate(6), "17-damage hit on the dummy")
            .Screenshot(FirstHit + 3, "spark_number")
            .At(SecondHit, _ => _heavy!.Activate(6), "23-damage hit on the dummy while the first number shows")
            .Screenshot(SecondHit + 3, "stacked_numbers")
            .At(PlayerHit, _ => _onPlayer!.Activate(6), "landed hit on the player")
            .At(AvoidedHit, ctx => { PlayerMovementScenario.Player(ctx).GodMode = true; _onPlayer!.Activate(6); }, "hit on the player in god mode")
            .Check(EndFrame, "three landed hits and one avoided, each checked the tick after it", _ =>
                _rig.Events.Count == 4 && _rig.Events[2].Hit.Outcome == HitOutcome.Hit && _rig.Events[3].Hit.Outcome == HitOutcome.GodMode
                && _checked.Count == 4)
            .Check(EndFrame, "three sparks, and numbers only for the two dummy hits", _ => _rig.Sparks.Count == 3 && _rig.Numbers.Count == 2)
            .Check(EndFrame, "the second number started a step above where the first one was", _ =>
                _dummyNumbers.Count == 2 && _dummyNumbers[0].StackIndex == 0 && _dummyNumbers[1].StackIndex == 1 && _stackedClear)
            .Check(EndFrame, "every spark and number freed itself", ctx =>
                ctx.Tree.GetNodesInGroup(HitSpark.Group).Count == 0 && ctx.Tree.GetNodesInGroup(DamageNumber.Group).Count == 0)
            .At(EndFrame, ctx => { _rig.Stop(); PlayerMovementScenario.Player(ctx).GodMode = false; }, "stop listening, god mode off")
            .End(EndFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _rig.Collect(ctx);
        var now = (long)Engine.GetPhysicsFrames();
        var dummyNode = FeedbackRig.Dummy(ctx);
        var dummyId = dummyNode.GetInstanceId();
        var landed = 0;
        var numbered = 0;
        foreach (var (hit, tick) in _rig.Events)
        {
            if (hit.Outcome == HitOutcome.Hit) landed++;
            if (hit.Outcome == HitOutcome.Hit && hit.TargetId == dummyId) numbered++;
            if (now != tick + 1 || !_checked.Add(tick)) continue;
            if (_rig.Sparks.Count != landed || _rig.Numbers.Count != numbered)
                ScenarioContext.Fail($"after {hit.Outcome} hit '{hit.AttackId}': {_rig.Sparks.Count} spark(s) and {_rig.Numbers.Count} number(s), expected {landed} and {numbered}");
            if (hit.Outcome != HitOutcome.Hit || hit.TargetId != dummyId) continue;
            var dummy = dummyNode.GlobalPosition;
            var number = _rig.NewestNumber!;
            if (_dummyNumbers.Count == 1)
            {
                // The first number rose one more tick since the second one spawned; allow for that.
                var gap = number.Start.Y - _dummyNumbers[0].GlobalPosition.Y;
                var step = FeedbackRig.Feedback().NumberStep;
                if (gap < step - 0.05f) ScenarioContext.Fail($"second number starts {gap} m above the first, expected about {step}");
                _stackedClear = true;
            }
            _dummyNumbers.Add(number);
            if (number.Damage != hit.Damage || number.Text != hit.Damage.ToString(System.Globalization.CultureInfo.InvariantCulture))
                ScenarioContext.Fail($"number shows '{number.Text}' ({number.Damage}), the event dealt {hit.Damage}");
            var hpLabel = dummyNode.GetNodeOrNull<Label3D>("HpLabel") ?? throw new ScenarioFailure("the dummy has no HpLabel (setup)");
            if (Flat(number.Start - dummy) > 0.5f || number.Start.Y < hpLabel.GlobalPosition.Y + LabelClearance)
                ScenarioContext.Fail($"number started at {number.Start}, not over the dummy at {dummy} clear of its HP label at {hpLabel.GlobalPosition.Y}");
            var sparkPos = _rig.NewestSpark!.GlobalPosition;
            if (Flat(sparkPos - dummy) > 0.6f || sparkPos.Y is < 0.5f or > 2.1f)
                ScenarioContext.Fail($"spark at {sparkPos} is not on the dummy at {dummy}");
        }
    }

    private static float Flat(Vector3 v) => new Vector2(v.X, v.Z).Length();
}
