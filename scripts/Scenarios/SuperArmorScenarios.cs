using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// A test skill on key 4 with super armor over its whole length (30% resistance) runs through the sparring post's red swing
/// and a test orange hit that also knocks down, from behind: each lands with its damage reduced by 30% (10 to 7, 20 to 14),
/// the HP drops by exactly that, and the player never flinches, is floored, freezes or moves; the skill runs on.
/// </summary>
public sealed class SuperArmorThroughRedAndOrangeScenario : Scenario
{
    private const string ArmorId = "warrior.test_armor";
    private const int Slot = 4;
    private const int Resistance = 30;
    private const int OrangeDamage = 20;
    private const int OrangeAfterRed = 12;
    private const int Last = 200;

    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private Hitbox? _orange;
    private int _hpBefore = -1;
    private int _keyFrame = -1;
    private int _skillFrame = -1;
    private int _redFrame = -1;
    private int _orangeFrame = -1;
    private int _skillEndFrame = -1;
    private Vector3 _atSkillStart;
    private bool _moved;
    private bool _frozen;
    private bool _leftSkill;

    public override string Name => "super_armor_through_red_and_orange";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                var catalog = SkillCatalog.Current;
                var record = SkillSession.Replace(player.PlayerId, catalog.SkillsOf(SkillSession.DefaultClass).Append(ArmorSkill()).ToList(),
                    SkillbarBench.TreeWith(ArmorId));
                if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
                var unlock = record.Tree.Unlock(ArmorId, int.MaxValue, record.Tree.PointsSpent + record.Tree.Data.PointsPerRank);
                if (unlock != SkillTreeResult.Done) throw new ScenarioFailure($"unlock: {unlock}");
                player.ReloadSkills();
                if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
                if (record.Bar.Assign(Slot, ArmorId) != SkillbarResult.Done) throw new ScenarioFailure($"binding the test skill to slot {Slot}");

                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                // Behind the player (the post is in front), with its attacker 1 m back.
                var from = new Vector3(0, 0, 1f);
                _orange = new Hitbox
                {
                    Name = "ScenarioOrangeStrike", AttackId = "scenario_orange_armor_strike", Damage = OrangeDamage, GuardBreak = true, KnocksDown = true,
                    HitStopTicks = 10, KnockbackDistance = 1f, KnockbackTicks = 10, Position = SparringSetup.InFront + from, Offset = -from,
                    StepsItself = true, ShowVolume = true, Team = Team.Enemies, Size = new Vector3(1f, 1.8f, 1f),
                };
                ctx.Scene.AddChild(_orange);
                _log.Start(ctx, _post, _orange);
                _hpBefore = player.Life.Hp;
            }, "test skill with super armor on key 4; the post in front of the player and an orange strike behind them");
        s.Check(1, "the test skill is learned and on key 4, and the strike is orange and knocks down", ctx =>
            SkillBench.Progress(ctx).Tree.IsLearned(ArmorId) && SkillBench.Progress(ctx).Bar.SkillAt(Slot) == ArmorId
            && HitPipeline.Instance!.Attack("scenario_orange_armor_strike") is { GuardBreak: true, Reaction.KnocksDown: true });
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "fire the skill late in the red warning, then the orange strike; watch the player");
        s.Check(Last, "the skill started before the red swing landed, both hits landed inside its super armor, and it ran its 90 ticks", ctx =>
            {
                ctx.Log($"key {_keyFrame}, skill {_skillFrame}-{_skillEndFrame}, red {_redFrame}, orange {_orangeFrame}, moved {_moved}, frozen {_frozen}, reacted {_leftSkill}");
                return _skillFrame > 0 && _redFrame > _skillFrame && _orangeFrame > _redFrame && _skillEndFrame > _orangeFrame
                    && _skillEndFrame - _skillFrame == 90;
            })
            .Check(Last, "the red swing dealt 7 of its 10 and the orange strike 14 of its 20, both on the super armor", _ =>
                _log.Hits.Count == 2
                && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit, Damage: 7, SuperArmored: true } red && red.AttackId == _post!.RedAttackId && _post.RedDamage == 10
                && _log.Hits[1].Hit is { Outcome: HitOutcome.Hit, Damage: 14, SuperArmored: true, Reaction.KnocksDown: false })
            .Check(Last, "the HP dropped by exactly the reduced damage", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"HP {_hpBefore} -> {player.Life.Hp}, taken {player.DamageTaken}");
                return player.Life.Hp == _hpBefore - 21 && player.DamageTaken == 21;
            })
            .Check(Last, "the player never flinched, was floored, froze or moved, and the skill ran to its end", ctx =>
                DodgeSetup.Player(ctx) is { Flinches: 0, Knockdowns: 0, HitsTaken: 2, LastReceivedFreezeTicks: 0 } && !_frozen && !_moved && !_leftSkill)
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    /// <summary>A ground skill on a key: no hits, no lunge, 90 ticks, super armor on every tick.</summary>
    private static SkillData ArmorSkill()
    {
        var armor = new SkillData
        {
            Id = ArmorId, Role = SkillRole.Normal, MpCost = 10, CooldownTicks = 600,
            Frames = new AttackData
            {
                StartupTicks = 4, ActiveTicks = 2, RecoveryTicks = 84, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None,
                CancelledBy = AttackCancels.None, LungeDistance = 0f,
            },
            SuperArmorWindow = new(0, 89), SuperArmorResistance = Resistance,
        }.Sanitized(out var problems);
        return problems.Count == 0 ? armor : throw new ScenarioFailure($"test skill: {string.Join(" | ", problems)}");
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var post = _post!;
        if (_keyFrame < 0 && post.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 8 } c && c.Swing.Colour == WarningColour.Red)
        {
            _keyFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.Skill(Slot), true);
            return;
        }
        if (_keyFrame > 0 && ctx.Frame == _keyFrame + 1) ctx.SendNextFrame(InputActions.Skill(Slot), false);
        var inSkill = player.Motor.State == MotorState.Attacking && player.Motor.Chain.Skill?.Id == ArmorId;
        if (_skillFrame < 0)
        {
            if (!inSkill) return;
            _skillFrame = ctx.Frame;
            _atSkillStart = player.GlobalPosition;
        }
        if (_skillEndFrame < 0 && !inSkill) _skillEndFrame = ctx.Frame;
        if (_skillEndFrame > 0) return;
        _moved |= !player.GlobalPosition.IsEqualApprox(_atSkillStart);
        _frozen |= player.InHitStop;
        if (player.Motor.IsReacting) _leftSkill = true;
        if (_redFrame < 0 && _log.Hits.Count >= 1)
        {
            _redFrame = ctx.Frame;
            ctx.Screenshot("armored_red");
        }
        if (_redFrame > 0 && _orangeFrame < 0 && ctx.Frame == _redFrame + OrangeAfterRed) _orange!.Activate(2);
        if (_orangeFrame < 0 && _log.Hits.Count >= 2)
        {
            _orangeFrame = ctx.Frame;
            ctx.Screenshot("armored_orange");
        }
        post.CycleEnabled = _orangeFrame < 0;
    }
}
