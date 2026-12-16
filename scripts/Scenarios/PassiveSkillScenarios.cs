using System.Linq;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>The shipped Warrior passives the scenarios use.</summary>
internal static class PassiveBench
{
    public const string ToughnessId = "warrior.toughness";
    public const string ResolveId = "warrior.steady_resolve";
}

/// <summary>
/// The stat passive learned in the skill window (level 3 given in code, 2 points): its row lists its effect instead of MP,
/// cooldown and damage, and has no Select button. After Unlock, the player's max HP and current HP both rise by rank 1's
/// amount (from 30 HP down) and the HP bar shows the new maximum; a rank-up raises them again. A reset takes the bonus
/// away and the HP stays within the old maximum.
/// </summary>
public sealed class PassiveMaxHpInWindowScenario : Scenario
{
    private const int Damage = 30;

    private int _baseMax = -1;

    public override string Name => "passive_max_hp_in_window";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            SkillBench.Progress(ctx).Level.SetLevel(3, 0);
            _baseMax = player.Life.MaxHp;
            player.Life.TakeDamage(Damage, 0, null);
        }, "level 3 (2 points); the player 30 HP down")
        .Tap(2, InputActions.Skills)
        .Check(3, "the window lists the passive with its effect, not MP, cooldown or damage, and Unlock is enabled", ctx =>
        {
            var row = SkillWindowBench.Row(ctx, PassiveBench.ToughnessId);
            ctx.Log($"'{row.Info.Text}'");
            return SkillWindowBench.Window(ctx).IsOpen && row.Info.Text.Contains("passive: max HP +10") && !row.Info.Text.Contains("MP ")
                && !row.Info.Text.Contains("cooldown") && row.UnlockButton is { Visible: true, Disabled: false } && !row.SelectButton.Visible;
        })
        .Check(3, "the both-kinds passive is listed too, locked behind level 4", ctx =>
        {
            var row = SkillWindowBench.Row(ctx, PassiveBench.ResolveId);
            ctx.Log($"'{row.Info.Text}' tooltip '{row.UnlockButton.TooltipText}'");
            return row.Info.Text.Contains("passive: damage taken -2%, perfect-guard Wrath roll 0 to +50") && row.UnlockButton.Disabled
                && row.Info.Text.Contains("level 4");
        })
        .At(4, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, PassiveBench.ToughnessId).UnlockButton), "press Unlock on the stat passive")
        .Check(6, "max HP and HP rose by 10, and the HP bar shows the new maximum", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var hud = LifeBench.Hud(ctx);
            var row = SkillWindowBench.Row(ctx, PassiveBench.ToughnessId);
            ctx.Log($"HP {player.Life.Hp}/{player.Life.MaxHp} (base {_baseMax}), bar {hud.Shown}, '{row.Info.Text}'");
            return player.Life.MaxHp == _baseMax + 10 && player.Life.Hp == _baseMax - Damage + 10 && hud.Shown == (_baseMax - Damage + 10, _baseMax + 10)
                && row.Info.Text.Contains("Rank 1/5") && row.Info.Text.Contains("next rank: max HP +20") && !row.SelectButton.Visible;
        })
        .Screenshot(6, "passive_learned")
        .At(7, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, PassiveBench.ToughnessId).RankUpButton), "press Rank up")
        .Check(9, "at rank 2 they are 20 above the base", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            return player.Life.MaxHp == _baseMax + 20 && player.Life.Hp == _baseMax - Damage + 20 && LifeBench.Hud(ctx).Shown == (_baseMax - Damage + 20, _baseMax + 20);
        })
        .At(10, ctx => SkillWindowBench.Press(SkillWindowBench.Window(ctx).ResetButton), "press Reset")
        .Check(12, "the reset took the bonus away: max HP back at the base, HP within it", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            ctx.Log($"HP {player.Life.Hp}/{player.Life.MaxHp}, learned {SkillBench.Progress(ctx).Tree.IsLearned(PassiveBench.ToughnessId)}");
            return player.Life.MaxHp == _baseMax && player.Life.Hp == _baseMax - Damage + 20 && !SkillBench.Progress(ctx).Tree.IsLearned(PassiveBench.ToughnessId)
                && LifeBench.Hud(ctx).Shown == (_baseMax - Damage + 20, _baseMax);
        })
        .Tap(13, InputActions.Skills)
        .Check(14, "K closes the window", ctx => !SkillWindowBench.Window(ctx).IsOpen)
        .End(15);
}

/// <summary>
/// The both-kinds passive at rank 5 (10% damage resistance, a wider Wrath roll) learned through code. The launcher fired from
/// key 5 on the dummy deals its use snapshot's damage, the same as without the passive (it has no damage part). Then on the
/// sparring post, the first swing that lands deals its damage less 10%, and the HP drops by exactly that.
/// </summary>
public sealed class PassiveResistanceSparringScenario : Scenario
{
    private const int Slot = 5;
    private const int ToPost = 60;
    private const int Last = 420;

    private readonly LaunchWatch _w = new();
    private readonly ReactionSetup.HitLog _log = new();
    private int _snapshotDamage = -1;
    private int _hpBefore = -1;
    private int _hitFrame = -1;
    private int _hpAfterHit = -1;

    public override string Name => "passive_resistance_sparring";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                var p = SkillBench.Progress(ctx);
                p.Level.SetLevel(20, 0);
                var earned = p.Level.SkillPointsEarned;
                if (p.Tree.Unlock(PassiveBench.ResolveId, 20, earned) != SkillTreeResult.Done) throw new ScenarioFailure("unlock the passive");
                for (var r = 2; r <= 5; r++)
                    if (p.Tree.RankUp(PassiveBench.ResolveId, 20, earned) != SkillTreeResult.Done) throw new ScenarioFailure($"rank {r}");
                if (p.Bar.Assign(Slot, player.LaunchSkillId) != SkillbarResult.Done) throw new ScenarioFailure("bind the launcher to slot 5");
                if (!p.Tree.TryResolve(player.LaunchSkillId, out var use)) throw new ScenarioFailure("resolve the launcher");
                _snapshotDamage = use.TotalDamage;
                SparringSetup.Quiet(ctx);
                _w.Setup(ctx);
            }, "level 20; the both-kinds passive at rank 5; the launcher on key 5; player 1 m in front of the dummy; the post quiet")
        .Check(1, "the passives give 10% resistance and +250 on the Wrath roll's high end, and the player's hit state carries the resistance", ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                ctx.Log($"passives {player.Passives}, hit state resistance {player.HitState.DamageResistance}");
                return player.Passives == new PassiveEffects { DamageResistancePercent = 10, WrathRollMaxAdd = 250 } && player.HitState.DamageResistance == 10;
            })
        .Check(1, "the launcher's snapshot has its data's rank 1 damage", ctx =>
            _snapshotDamage == SkillBench.Progress(ctx).Find(LaunchWatch.Player(ctx).LaunchSkillId)!.Resolve(1).TotalDamage)
        .Tap(2, InputActions.Skill(Slot))
        .Check(ToPost - 1, "the launcher's hit on the dummy dealt the snapshot's damage", ctx =>
            {
                var hits = _w.Hits.Where(h => h.Hit.AttackId.StartsWith(LaunchWatch.Player(ctx).LaunchSkillId)).ToList();
                ctx.Log($"hits {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Damage}"))}, snapshot {_snapshotDamage}");
                return hits.Count == 1 && hits[0].Hit.Damage == _snapshotDamage;
            })
        .At(ToPost, ctx =>
            {
                SparringSetup.Face(ctx);
                var post = SparringSetup.Post(ctx);
                post.CycleEnabled = true;
                _log.Start(ctx, post);
                _hpBefore = LaunchWatch.Player(ctx).Life.Hp;
            }, "the player in front of the post, its cycle on");
        for (var f = ToPost + 1; f <= Last; f++) s.At(f, Watch, "wait for the post's first landed swing");
        s.Check(Last, "a swing landed and dealt its damage less 10%; the HP dropped by exactly that", ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                if (_log.Hits.Count == 0) return false;
                var hit = _log.Hits[0].Hit;
                var raw = HitPipeline.Instance!.Attack(hit.AttackId)!.Damage;
                ctx.Log($"{hit.AttackId} {hit.Outcome} raw {raw} dealt {hit.Damage} on frame {_hitFrame}; HP {_hpBefore} -> {_hpAfterHit} (now {player.Life.Hp})");
                return hit.Outcome == HitOutcome.Hit && hit.Damage == DamageBonus.Resisted(raw, 10) && hit.Damage < raw
                    && _hpAfterHit == _hpBefore - hit.Damage;
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        if (_hitFrame >= 0 || _log.Hits.Count == 0) return;
        _hitFrame = ctx.Frame;
        _hpAfterHit = LaunchWatch.Player(ctx).Life.Hp;
        SparringSetup.Post(ctx).CycleEnabled = false;
        ctx.Screenshot("resisted_hit");
    }
}
