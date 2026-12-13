using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Enemies;

/// <summary>
/// One enemy driven the way the game glue is meant to: each world tick the brain decides first, cancelled zones end,
/// then the zones started on an earlier tick step, new ones start, the tail sets the body's super armor, the body walks
/// toward the move target, and its state machine steps. The brain must come before the zones: an interrupt from the
/// previous tick's hit has to end a zone before its lead runs out on this tick.
/// </summary>
internal sealed class EnemySim
{
    public const float WalkPerTick = 4f / 60f;

    public EnemySim(ulong id, EnemyBrainTuning tuning, AttackSlots slots, Vector2 position, EnemyTuning? body = null, IEnemyTactics? tactics = null)
    {
        Life = new EnemyLife(body ?? new EnemyTuning { SpawnInTicks = 0 });
        Brain = new EnemyBrain(id, tuning, slots, tactics);
        Position = position;
    }

    public EnemyLife Life { get; }

    public EnemyBrain Brain { get; }

    public Vector2 Position { get; set; }

    public float Yaw { get; set; }

    public List<TelegraphRun> Runs { get; } = [];

    /// <summary>World ticks on which one of its zones opened an activation (it could hit).</summary>
    public List<long> ActivationTicks { get; } = [];

    public int AttacksStarted { get; private set; }

    public EnemyBrainOutput Last { get; private set; }

    public BodyPose Pose => new(Position, Yaw);

    public EnemyBrainOutput Step(long worldTick, IReadOnlyList<BrainPlayer> players)
    {
        var input = EnemyBrainInput.From(Life.State, Pose, players);
        var output = Brain.Step(input);
        if (output.CancelZones)
            foreach (var run in Runs) run.CancelLead();
        foreach (var run in Runs)
        {
            run.Step(worldTick, input.Ticked);
            if (run.ActivationDue) ActivationTicks.Add(worldTick);
        }
        if (output.Started is { } start)
        {
            AttacksStarted++;
            foreach (var zone in start.Zones) Runs.Add(new TelegraphRun(zone.Zone, start.CasterPose, zone.Anchor));
        }
        Life.State.Unflinchable = output.Uninterruptible;
        Life.State.HoldsPoise = output.Uninterruptible;
        Yaw = output.Facing;
        if (input.Ticked && output.MoveTarget is { } target)
        {
            var to = target - Position;
            Position = to.Length() <= WalkPerTick ? target : Position + Vector2.Normalize(to) * WalkPerTick;
        }
        Life.State.Step();
        Last = output;
        return output;
    }

    /// <summary>A landed basic hit from the player.</summary>
    public EnemyHitResult Hit(long tick, int damage = 5, AttackKind kind = AttackKind.Basic, int? poiseDamage = null) =>
        Life.ApplyHit(new HitEvent(1, Brain.Id, "player_hit", damage, HitOutcome.Hit, tick, new HitReaction(0, 0.5f, 8), true, kind,
            new Vector2(0f, 1f), poiseDamage ?? damage));
}
