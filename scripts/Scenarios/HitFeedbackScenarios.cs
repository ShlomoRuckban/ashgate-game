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

    public static Hitbox Strike(ScenarioContext ctx, string name, string attackId, int damage, Vector3 at, Node? attacker = null)
    {
        var hitbox = new Hitbox
        {
            Name = name, AttackId = attackId, Damage = damage, Position = at, StepsItself = true, ShowVolume = true,
            Attacker = attacker,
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
            .End(EndFrame);
    }
}

/// <summary>
/// Each landed hit shows exactly one spark at the target and one damage
/// number over it with the event's damage; an avoided hit (god mode) shows
/// neither. Every effect frees itself afterwards.
/// </summary>
public sealed class HitFeedbackSparksNumbersScenario : Scenario
{
    private const int FirstHit = 20;
    private const int SecondHit = 60;
    private const int AvoidedHit = 100;
    private const int EndFrame = 180;

    private readonly FeedbackRig _rig = new();
    private readonly HashSet<long> _checked = [];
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
            _onPlayer = FeedbackRig.Strike(ctx, "PlayerStrike", "feedback_on_player", 9, FeedbackRig.PlayerSpot);
            _rig.Listen();
        }, "spawn two hitboxes on the dummy and one on the player");

        for (var f = 1; f < EndFrame; f++) s.At(f, Watch, "one spark and one number per landed hit");

        s.At(FirstHit, _ => _light!.Activate(6), "17-damage hit on the dummy")
            .Screenshot(FirstHit + 3, "spark_number")
            .At(SecondHit, _ => _heavy!.Activate(6), "23-damage hit on the dummy")
            .At(AvoidedHit, ctx => { PlayerMovementScenario.Player(ctx).GodMode = true; _onPlayer!.Activate(6); }, "hit on the player in god mode")
            .Check(EndFrame, "two landed hits and one avoided, each checked the tick after it", _ =>
                _rig.Events.Count == 3 && _rig.Events[2].Hit.Outcome == HitOutcome.GodMode && _checked.Count == 3)
            .Check(EndFrame, "two sparks and two numbers in total", _ => _rig.Sparks.Count == 2 && _rig.Numbers.Count == 2)
            .Check(EndFrame, "every spark and number freed itself", ctx =>
                ctx.Tree.GetNodesInGroup(HitSpark.Group).Count == 0 && ctx.Tree.GetNodesInGroup(DamageNumber.Group).Count == 0)
            .At(EndFrame, ctx => { _rig.Stop(); PlayerMovementScenario.Player(ctx).GodMode = false; }, "stop listening, god mode off")
            .End(EndFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _rig.Collect(ctx);
        var now = (long)Engine.GetPhysicsFrames();
        var landed = 0;
        foreach (var (hit, tick) in _rig.Events)
        {
            if (hit.Outcome == HitOutcome.Hit) landed++;
            if (now != tick + 1 || !_checked.Add(tick)) continue;
            if (_rig.Sparks.Count != landed || _rig.Numbers.Count != landed)
                ScenarioContext.Fail($"after {hit.Outcome} hit '{hit.AttackId}': {_rig.Sparks.Count} spark(s) and {_rig.Numbers.Count} number(s), expected {landed} each");
            if (hit.Outcome != HitOutcome.Hit) continue;
            var dummy = FeedbackRig.Dummy(ctx).GlobalPosition;
            var number = _rig.NewestNumber!;
            if (number.Damage != hit.Damage || number.Text != hit.Damage.ToString(System.Globalization.CultureInfo.InvariantCulture))
                ScenarioContext.Fail($"number shows '{number.Text}' ({number.Damage}), the event dealt {hit.Damage}");
            var numberPos = number.GlobalPosition;
            if (Flat(numberPos - dummy) > 0.5f || numberPos.Y < 2.1f)
                ScenarioContext.Fail($"number at {numberPos} is not over the dummy at {dummy}");
            var sparkPos = _rig.NewestSpark!.GlobalPosition;
            if (Flat(sparkPos - dummy) > 0.6f || sparkPos.Y is < 0.5f or > 2.1f)
                ScenarioContext.Fail($"spark at {sparkPos} is not on the dummy at {dummy}");
        }
    }

    private static float Flat(Vector3 v) => new Vector2(v.X, v.Z).Length();
}
