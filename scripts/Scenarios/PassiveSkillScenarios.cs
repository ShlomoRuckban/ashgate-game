using System;
using System.Linq;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Run;
using Ashgate.Testing;
using Godot;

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
            player.ApplyLevelGains();
            _baseMax = player.Life.MaxHp;
            player.Life.TakeDamage(Damage, 0, null);
        }, "level 3 (2 points) and its max HP; the player 30 HP down")
        .Tap(2, InputActions.Skills)
        .Check(3, "the window lists the passive with its effect, not MP, cooldown or damage, and Unlock is enabled", ctx =>
        {
            var row = SkillWindowBench.Row(ctx, PassiveBench.ToughnessId);
            ctx.Log($"'{row.Info.Text}'");
            return SkillWindowBench.Window(ctx).IsOpen && row.Info.Text.Contains("passive: max HP +10") && !row.Info.Text.Contains("MP ")
                && !row.Info.Text.Contains("cooldown") && row.UnlockButton is { Visible: true, Disabled: false } && !row.SelectButton.Visible;
        })
        .Check(3, "the both-kinds passive is listed too, locked behind level 10, when Wrath unlocks", ctx =>
        {
            var row = SkillWindowBench.Row(ctx, PassiveBench.ResolveId);
            ctx.Log($"'{row.Info.Text}' tooltip '{row.UnlockButton.TooltipText}'");
            return row.Info.Text.Contains("passive: damage taken -2%, Wrath roll max +0.5%") && row.UnlockButton.Disabled
                && row.Info.Text.Contains("level 10");
        })
        .At(4, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, PassiveBench.ToughnessId).UnlockButton), "press Unlock on the stat passive")
        .Check(6, "max HP and HP rose by 10, and the HP bar shows the new maximum", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var hud = LifeBench.Hud(ctx);
            var row = SkillWindowBench.Row(ctx, PassiveBench.ToughnessId);
            ctx.Log($"HP {player.Life.Hp}/{player.Life.MaxHp} (base {_baseMax}), bar {hud.Shown}, '{row.Info.Text}'");
            return player.Life.MaxHp == _baseMax + 10 && player.Life.Hp == _baseMax - Damage + 10 && hud.Shown == (_baseMax - Damage + 10, _baseMax + 10)
                && row.Info.Text.Contains("Rank 1/5") && row.Info.Text.Contains("at rank 2: max HP +20") && !row.SelectButton.Visible;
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
                // The first resisted hit of this life starts from a carry of 0: the share is floored.
                return hit.Outcome == HitOutcome.Hit && hit.Damage == raw * 90 / 100 && hit.Damage < raw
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

/// <summary>
/// The both-kinds passive at rank 1 (2% resistance) against the grunt's 12-damage swing. Rounded alone, every hit would still
/// deal 12; the leftover fraction carries from hit to hit, so 10 landed hits take at most 118 HP instead of 120, and the HP
/// drops by exactly what the hits dealt.
/// </summary>
public sealed class SteadyResolveRank1GruntScenario : Scenario
{
    private const int Hits = 10;
    private const int Last = 1600;
    private readonly GruntBench _g = new();
    private Enemy? _grunt;
    private int _hpBefore = -1;
    private int _hpAtTenth = -1;

    public override string Name => "steady_resolve_rank1_grunt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _g.Start(ctx, GruntBench.PlayerSpot);
                var player = GruntBench.Player(ctx);
                var p = player.SkillProgress ?? throw new ScenarioFailure("the player has no skill progress");
                p.Level.SetLevel(10, 0);
                player.UseLifeTuning(player.Life.Tuning with { MaxHp = 400 });
                if (p.Tree.Unlock(PassiveBench.ResolveId, 10, p.Level.SkillPointsEarned) != SkillTreeResult.Done) throw new ScenarioFailure("unlock the passive");
                player.SyncPassives();
                _hpBefore = player.Life.Hp;
            }, "level 10; the both-kinds passive at rank 1; 400 HP plus the level's so ten grunt hits can't kill")
            .Check(1, "the player is at full HP (400 plus the level's) with 2% resistance in its hit state", ctx =>
            {
                var player = GruntBench.Player(ctx);
                ctx.Log($"HP {player.Life.Hp}/{player.Life.MaxHp}, resistance {player.HitState.DamageResistance}");
                return _hpBefore == 400 + player.SkillProgress!.Level.MaxHpBonus && player.Life.Hp == _hpBefore && player.HitState.DamageResistance == 2;
            })
            .At(1, ctx => _grunt = GruntBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -3), "Grunt"), "a grunt 3 m north");
        _g.EveryFrame(s, 2, Last, ctx =>
        {
            if (_hpAtTenth < 0 && Landed().Count >= Hits) _hpAtTenth = GruntBench.Player(ctx).Life.Hp;
        }, "watch the grunt's hits");
        s.Check(Last, "ten 12-damage grunt hits landed and took at most 118 HP, exactly the HP lost", ctx =>
            {
                var raw = GruntBench.Swing(_grunt!).Damage;
                var first = Landed().Take(Hits).Select(h => h.Hit.Damage).ToList();
                ctx.Log($"raw {raw}, dealt {string.Join(" ", first)} = {first.Sum()}; HP {_hpBefore} -> {_hpAtTenth}; hits {_g.HitsText()}");
                return raw == 12 && first.Count == Hits && first.Sum() <= 118 && _hpBefore - _hpAtTenth == first.Sum();
            })
            .At(Last, _ => _g.Stop(), "stop listening")
            .End(Last);
    }

    private System.Collections.Generic.List<(int Frame, HitEvent Hit)> Landed() => _g.PlayerHits.Where(h => h.Hit.Outcome == HitOutcome.Hit).ToList();
}

/// <summary>
/// The stat passive learned in the middle of the tick a sparring post's 10-damage hit lands on a 5-HP player (after the
/// player's own step, before the hit pipeline resolves). The hit is resolved against the 5 HP the player had: it deals 5
/// and kills, the same as without the learn. The learn shows from the next tick (max HP 10 higher, HP still 0), never as a lethal
/// hit survived on HP the passive added after the hit read it.
/// </summary>
public sealed class PassiveLearnOnHitTickScenario : Scenario
{
    private const int Last = 400;
    // Between the hitboxes' claims (100) and the pipeline resolving them (200).
    private const int ProbePriority = 150;

    private int _baseMax = -1;
    private long _learnTick = -1;
    private long _hitTick = -1;
    private HitEvent _hit;
    private string _after = "";
    private Action<HitEvent>? _listener;

    public override string Name => "passive_learn_on_hit_tick";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            SkillBench.Progress(ctx).Level.SetLevel(3, 0);
            player.UseLifeTuning(player.Life.Tuning with { MaxHp = 5 });
            _baseMax = player.Life.MaxHp;
            player.Life.TakeDamage(player.Life.Hp - 5, 0, null);
            if (player.Life.Hp != 5) throw new ScenarioFailure($"setup: HP {player.Life.Hp}, wanted 5");
            SparringSetup.Quiet(ctx);
        }, "level 3; max HP 5 plus the level's, at 5 HP; the post quiet")
        .At(1, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var id = player.GetInstanceId();
            _listener = hit =>
            {
                if (hit.TargetId != id || _hitTick >= 0) return;
                _hitTick = (long)Engine.GetPhysicsFrames();
                _hit = hit;
                _after = $"HP {player.Life.Hp}/{player.Life.MaxHp} {player.Life.State}";
            };
            HitPipeline.Instance!.HitResolved += _listener;
            var p = SkillBench.Progress(ctx);
            var probe = new MidTickProbe { Name = "LearnProbe", ProcessPhysicsPriority = ProbePriority };
            probe.Step = () =>
            {
                if (HitPipeline.Instance!.PendingClaims == 0) return false;
                if (p.Tree.Unlock(PassiveBench.ToughnessId, 3, p.Level.SkillPointsEarned) != SkillTreeResult.Done) ScenarioContext.Fail("unlock the stat passive");
                _learnTick = (long)Engine.GetPhysicsFrames();
                return true;
            };
            ctx.Scene.AddChild(probe);
            SparringSetup.Face(ctx);
            SparringSetup.Post(ctx).CycleEnabled = true;
        }, "in front of the post, its cycle on; learn the stat passive on the tick its hit resolves")
        .Check(Last, "the passive was learned on the tick the hit resolved; the hit dealt the 5 HP the player had and killed", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            ctx.Log($"learned tick {_learnTick}, hit tick {_hitTick}: {_hit.AttackId} {_hit.Outcome} {_hit.Damage}; right after: {_after}; " +
                    $"now HP {player.Life.Hp}/{player.Life.MaxHp} {player.Life.State}");
            return _learnTick > 0 && _hitTick == _learnTick && _hit.Outcome == HitOutcome.Hit && _hit.Damage == 5
                && _after == $"HP 0/{_baseMax} {LifeState.Dead}";
        })
        .Check(Last, "the next tick took the passive up: max HP 10 higher, the dead player still at 0", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            return player.Life.MaxHp == _baseMax + 10 && player.Life.Hp == 0 && !player.Life.IsLiving;
        })
        .At(Last, _ =>
        {
            if (_listener is not null && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= _listener;
        }, "stop listening")
        .End(Last);
}

#if DEBUG
/// <summary>
/// The console's level-down resets the skills and syncs the passives in the same call, as <c>learn</c> and <c>forget</c>
/// do: right after <c>level 1</c> the stat passive's bonus and the level's are both gone from max HP.
/// </summary>
public sealed class LevelDownSyncsPassivesScenario : Scenario
{
    private string _before = "";
    private string _after = "";

    public override string Name => "level_down_syncs_passives";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            Submit(ctx, "level 5");
            Submit(ctx, $"learn {PassiveBench.ToughnessId} 3");
            _before = State(ctx);
        }, "level 5; the stat passive learned to rank 3 from the console")
        .Check(1, "set up: max HP is the data's + level 5's 40 + the passive's 30", ctx =>
        {
            ctx.Log(_before);
            return _before == $"max {LaunchWatch.Player(ctx).Life.Tuning.MaxHp + 70}, passive max HP 30";
        })
        .At(2, ctx =>
        {
            Submit(ctx, "level 1");
            _after = State(ctx);
        }, "level 1 (resets the skills), read in the same call")
        .Check(2, "right after the command both bonuses are gone", ctx =>
        {
            ctx.Log(_after);
            return _after == $"max {LaunchWatch.Player(ctx).Life.Tuning.MaxHp}, passive max HP 0";
        })
        .End(3);

    private static string State(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        return $"max {player.Life.MaxHp}, passive max HP {player.Passives.MaxHp}";
    }

    private static void Submit(ScenarioContext ctx, string line)
    {
        var result = LevelConsoleScenario.Console(ctx).Submit(line);
        ctx.Log($"'{line}' -> {(result.Ok ? "ok" : "error")}: {result.Message}");
        if (!result.Ok) throw new ScenarioFailure($"'{line}' failed: {result.Message}");
    }
}
#endif

/// <summary>
/// Today's rule, pinned: during a run, a max HP passive's rise also raises the current HP, so points spent mid-run heal.
/// At level 10 and 20 HP in a run, learning the stat passive to rank 5 in code leaves 70 HP; the max (and the HP bar's) is
/// the data's plus the level's bonus plus the passive's 50.
/// </summary>
public sealed class PassiveRankUpInRunHealScenario : Scenario
{
    private int _baseMax = -1;

    public override string Name => "passive_rank_up_in_run_heal";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            RunState.Start(ctx.Tree, LifeBench.Tick);
            SkillBench.Progress(ctx).Level.SetLevel(10, 0);
            player.ApplyLevelGains();
            _baseMax = player.Life.MaxHp;
            player.Life.TakeDamage(player.Life.Hp - 20, 0, null);
        }, "a run started; level 10 and its max HP; the player at 20 HP")
        .Check(1, "level 10's bonus (90 from the level data) is in the max", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            return SkillBench.Progress(ctx).Level.MaxHpBonus == 90 && _baseMax == player.Life.Tuning.MaxHp + 90;
        })
        .Check(1, "in a run at 20 HP", ctx => RunState.Current is not null && LaunchWatch.Player(ctx).Life.Hp == 20)
        .At(2, ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var earned = p.Level.SkillPointsEarned;
            if (p.Tree.Unlock(PassiveBench.ToughnessId, 10, earned) != SkillTreeResult.Done) throw new ScenarioFailure("unlock the stat passive");
            for (var r = 2; r <= 5; r++)
                if (p.Tree.RankUp(PassiveBench.ToughnessId, 10, earned) != SkillTreeResult.Done) throw new ScenarioFailure($"rank {r}");
        }, "learn the stat passive to rank 5 in code")
        .Check(3, "HP 70 and max HP 50 above the base", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            ctx.Log($"HP {player.Life.Hp}/{player.Life.MaxHp} (base {_baseMax})");
            return player.Life.Hp == 70 && player.Life.MaxHp == _baseMax + 50;
        })
        .Check(4, "the HP bar shows the summed max: data, level and passive", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            ctx.Log($"bar {LifeBench.Hud(ctx).Shown}");
            return LifeBench.Hud(ctx).Shown == (70, player.Life.Tuning.MaxHp + 90 + 50);
        })
        .Screenshot(4, "level_and_passive_max")
        .At(5, _ => RunState.Leave(), "leave the run")
        .End(5);
}
