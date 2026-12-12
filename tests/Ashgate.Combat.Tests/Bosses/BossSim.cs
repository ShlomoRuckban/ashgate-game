using System.Numerics;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Combat.Timing;

namespace Ashgate.Combat.Tests.Bosses;

/// <summary>
/// One boss driven the way the game glue is meant to, on a flat floor at y = 0: each world tick its hit-stop sets
/// the body's freeze, the boss steps (gauge, brain, super armor), cancelled zones end, the zones started earlier step,
/// new ones start, the body walks toward the move target, its state machine steps and its 1-D height moves.
/// </summary>
internal sealed class BossSim
{
    public const float WalkPerTick = 4f / 60f;
    private const float Dt = TargetStateMachine.DefaultTickSeconds;

    public BossSim(BossTuning tuning, Vector2? position = null)
    {
        Boss = new Boss(1, tuning, new AttackSlots());
        Position = position ?? Vector2.Zero;
        Body.SyncAfterMove(Vector3.Zero, true, 0f);
    }

    public Boss Boss { get; }

    public TargetStateMachine Body => Boss.Life.State;

    public HitStop HitStop { get; } = new();

    public long Tick { get; private set; }

    public Vector2 Position { get; set; }

    public float Yaw { get; set; }

    public float Height { get; private set; }

    public List<(TelegraphRun Run, string AttackId)> Runs { get; } = [];

    /// <summary>Each attack started: the world tick, the attack and the phase it started in.</summary>
    public List<(long Tick, string AttackId, int Phase)> Starts { get; } = [];

    /// <summary>World ticks on which one of its zones opened an activation, with the attack.</summary>
    public List<(long Tick, string AttackId)> Activations { get; } = [];

    public EnemyBrainOutput Last { get; private set; }

    public BrainPlayer[] Players { get; set; } = [new BrainPlayer(100, new Vector2(0f, 1f))];

    public EnemyBrainOutput Step()
    {
        Tick++;
        Body.Frozen = HitStop.Holds(Tick);
        var ticked = !Body.Frozen;
        var output = Boss.Step(new BodyPose(Position, Yaw), Players);
        if (output.CancelZones)
            foreach (var (run, _) in Runs) run.CancelLead();
        foreach (var (run, id) in Runs)
        {
            run.Step(Tick, ticked);
            if (run.ActivationDue) Activations.Add((Tick, id));
        }
        if (output.Started is { } start)
        {
            Starts.Add((Tick, start.Attack.Id, Boss.PhaseIndex));
            foreach (var zone in start.Zones) Runs.Add((new TelegraphRun(zone.Zone, start.CasterPose, zone.Anchor), start.Attack.Id));
        }
        Yaw = output.Facing;
        if (ticked && output.MoveTarget is { } target)
        {
            var to = target - Position;
            Position = to.Length() <= WalkPerTick ? target : Position + Vector2.Normalize(to) * WalkPerTick;
        }
        Body.Step(Dt);
        var v = Body.Velocity;
        Height += v.Y * Dt;
        var onFloor = Height <= 0f && v.Y <= 0f;
        if (onFloor) Height = 0f;
        Body.SyncAfterMove(onFloor ? v with { Y = 0f } : v, onFloor, Height);
        Last = output;
        return output;
    }

    public void Run(int ticks)
    {
        for (var i = 0; i < ticks; i++) Step();
    }

    /// <summary>Steps until <paramref name="done"/> holds, failing instead of spinning forever.</summary>
    public void StepUntil(Func<bool> done, int limit = 2000)
    {
        for (var i = 0; i < limit && !done(); i++) Step();
        if (!done()) throw new InvalidOperationException($"condition never held; brain in {Boss.Brain.Phase}, body {Body.State}");
    }

    /// <summary>A landed player hit on the current tick, with its hit-stop started the way the enemy glue does.</summary>
    public EnemyHitResult Hit(int damage = 10, AttackKind kind = AttackKind.Basic, int? breakDamage = null, int hitStop = 6, HitOutcome outcome = HitOutcome.Hit)
    {
        var hit = new HitEvent(7, Boss.Id, "player_hit", damage, outcome, Tick, new HitReaction(hitStop, 0.5f, 8), true, kind,
            new Vector2(0f, 1f), damage, breakDamage);
        var result = Boss.ApplyHit(hit);
        if (hit.Outcome == HitOutcome.Hit && Body.TakesHitStop && !Boss.Life.IsDead) HitStop.StartReceived(hit.Tick, hit.Reaction.HitStopTicks);
        return result;
    }
}
