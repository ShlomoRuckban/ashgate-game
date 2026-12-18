using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Controls;
using Ashgate.Feedback;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The dummy brought down to 3 HP, then hit by the player through 0 and on into its refill: L1 first, then a scripted
/// hitbox the player owns, kept on the dummy and fired every few ticks until two hits after the refill. Subclasses check
/// what that run showed.
/// </summary>
public abstract class DummyRefillScenario : Scenario
{
    protected const int HpLeft = 3;
    private const int StrikeDamage = 10;
    private const int FirstStrike = 40;
    private const int Gap = 8;
    private const int HitsAfterRefill = 2;
    protected const int Last = 900;

    private readonly LaunchWatch _w = new();
    private readonly FeedbackRig _rig = new();
    private readonly HashSet<ulong> _seenNumbers = [];
    private Hitbox? _strike;
    private int _lastStrikeFrame = -1;
    private bool _emptied;
    private int _hitsAtRefill = -1;

    /// <summary>The damage of every number shown over the dummy, in order.</summary>
    protected readonly List<int> Numbers = [];

    /// <summary>The player's landed hits on the dummy, as the pipeline reported them.</summary>
    protected List<HitEvent> PlayerHits(ScenarioContext ctx) =>
        _rig.Events.Select(e => e.Hit)
            .Where(h => h.AttackerId == LaunchWatch.Player(ctx).GetInstanceId() && h.TargetId == LaunchWatch.Dummy(ctx).GetInstanceId()
                && h.Outcome.Lands())
            .ToList();

    protected bool Refilled => _hitsAtRefill >= 0;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                var dummy = LaunchWatch.Dummy(ctx);
                dummy.Health.TakeDamage(dummy.Health.Hp - HpLeft, 0);
                _strike = FeedbackRig.Strike(ctx, "RefillStrike", "scenario_refill_strike", StrikeDamage, dummy.GlobalPosition,
                    attacker: LaunchWatch.Player(ctx));
                _rig.Listen();
            }, $"the player 1 m in front of the dummy, the dummy at {HpLeft} HP, a {StrikeDamage}-damage hitbox the player owns")
            .Tap(2, InputActions.AttackLeft);
        for (var f = 1; f < Last; f++) s.At(f, Watch, "fire the hitbox through the refill, collect the numbers");
        AddChecks(s);
        s.Check(Last, "the run reached its point: the first hit emptied the dummy, later ones landed on it empty, it refilled and took two more", ctx =>
            {
                var hits = PlayerHits(ctx);
                ctx.Log($"hits {string.Join(",", hits.Select(h => h.Damage))}; numbers {string.Join(",", Numbers)}; refilled after {_hitsAtRefill} hits; " +
                        $"combo max {Combo(ctx).Max}; dummy took {LaunchWatch.Dummy(ctx).DamageTaken}, player dealt {LaunchWatch.Player(ctx).DamageDealt}");
                return hits.Count >= 4 && hits[0].Damage == HpLeft && hits.Count(h => h.Damage == 0) >= 2 && Refilled
                    && hits.Count == _hitsAtRefill + HitsAfterRefill;
            })
            .At(Last, _ => _rig.Stop(), "stop listening")
            .End(Last);
    }

    protected abstract void AddChecks(ScenarioScript s);

    protected static ComboTracker Combo(ScenarioContext ctx) => ctx.Get<ComboTracker>("ComboTracker");

    private void Watch(ScenarioContext ctx)
    {
        var dummy = LaunchWatch.Dummy(ctx);
        foreach (var n in ctx.Tree.GetNodesInGroup(DamageNumber.Group).OfType<DamageNumber>())
            if (n.TargetId == dummy.GetInstanceId() && _seenNumbers.Add(n.GetInstanceId())) Numbers.Add(n.Damage);
        var hits = PlayerHits(ctx).Count;
        if (dummy.Health.Hp == 0) _emptied = true;
        if (_emptied && !Refilled && dummy.Health.Hp == dummy.Health.MaxHp) _hitsAtRefill = hits;
        if (Refilled && hits >= _hitsAtRefill + HitsAfterRefill) return;
        if (ctx.Frame < FirstStrike || _strike!.IsActive || ctx.Frame - _lastStrikeFrame < Gap) return;
        _strike.GlobalPosition = dummy.GlobalPosition;
        _strike.Activate(2);
        _lastStrikeFrame = ctx.Frame;
    }
}

/// <summary>
/// <c>dummy_refill_shows_no_zero_numbers</c>: the hit that empties the dummy shows a number with the HP it had left (3);
/// hits on the empty dummy show no number, while the combo count keeps rising with every landed hit.
/// </summary>
public sealed class DummyRefillShowsNoZeroNumbersScenario : DummyRefillScenario
{
    public override string Name => "dummy_refill_shows_no_zero_numbers";

    protected override void AddChecks(ScenarioScript s) => s
        .Check(Last, "the first number shows the 3 HP left, no number shows 0, and every hit that took HP got one", ctx =>
        {
            var hits = PlayerHits(ctx);
            return Numbers.Count > 0 && Numbers[0] == HpLeft && !Numbers.Contains(0) && Numbers.Count == hits.Count(h => h.Damage > 0);
        })
        .Check(Last, "the combo counted every landed hit, the empty ones included", ctx => Combo(ctx).Max == PlayerHits(ctx).Count);
}

/// <summary>
/// <c>dummy_damage_taken_matches_dealt</c>: through 0 and the refill, the dummy's damage taken equals the player's damage dealt
/// (both the HP the hits took).
/// </summary>
public sealed class DummyDamageTakenMatchesDealtScenario : DummyRefillScenario
{
    public override string Name => "dummy_damage_taken_matches_dealt";

    protected override void AddChecks(ScenarioScript s) => s
        .Check(Last, "the dummy's damage taken equals the player's damage dealt and the HP the hits took", ctx =>
            LaunchWatch.Dummy(ctx).DamageTaken == LaunchWatch.Player(ctx).DamageDealt
            && LaunchWatch.Player(ctx).DamageDealt == PlayerHits(ctx).Sum(h => h.Damage));
}
