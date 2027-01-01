using System;
using System.Collections.Generic;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Diagnostics;
using Ashgate.World;
using Godot;

namespace Ashgate.Hits;

/// <summary>
/// Autoload that runs the engine-free <see cref="HitResolver"/> (ADR 0004).
/// <see cref="Hitbox"/>es submit claims at physics priority
/// <see cref="Hitbox.PhysicsPriority"/>; once per physics tick, after them,
/// this resolves the claims, applies each hit event to its target and raises
/// <see cref="HitResolved"/>. Presentation reacts only to those events.
/// On a networked dungeon's client the server decides hits (ADR 0004, "Online"), so while that dungeon's scene is in the tree it
/// holds the pipeline quiet (<see cref="HoldQuiet"/>): no activation opens, so no claim is made or resolved.
/// </summary>
public partial class HitPipeline : Node
{
    /// <summary>After every hitbox's query in the same physics tick.</summary>
    public const int PhysicsPriority = 200;

    public static HitPipeline? Instance { get; private set; }

    private readonly HitResolver _resolver = new(StateOf, PoseOf, DamagePercentOf);
    private readonly List<(ulong Attacker, long Activation)> _ended = [];
    private long _nextActivationId = 1;
    private readonly LogThrottle _problemLog = new(ProblemLogIntervalTicks);

    /// <summary>At most one claim-problem line per this many physics ticks; the rest are counted.</summary>
    public const int ProblemLogIntervalTicks = 60;

    /// <summary>Claim problems since start (logged or not).</summary>
    public int ProblemCount { get; private set; }

    /// <summary>Claims dropped because the target was on the attacker's team, since start.</summary>
    public int SameTeamCount { get; private set; }

    /// <summary>Claims dropped because the attack can't hit the target's posture (<see cref="ClaimProblemKind.PassedOver"/>), since start.</summary>
    public int PassedOverCount { get; private set; }

    /// <summary>Every resolved hit, after the target has applied it.</summary>
    public event Action<HitEvent>? HitResolved;

    /// <summary>Activations the resolver still tracks; should drop back once hitboxes go off.</summary>
    public int OpenActivations => _resolver.OpenActivations;

    /// <summary>Activations opened since start, ended or not.</summary>
    public int ActivationsBegun { get; private set; }

    /// <summary>Activations asked for while quiet (none opened), since start.</summary>
    public int QuietRefusals { get; private set; }

    private Node? _quietBy;

    /// <summary>Whether the scene holding the pipeline quiet (<see cref="HoldQuiet"/>) is in the tree: no activation opens.</summary>
    public bool Quiet => _quietBy is { } by && IsInstanceValid(by) && by.IsInsideTree();

    /// <summary>
    /// <paramref name="owner"/> (a networked dungeon's scene on its client) holds the pipeline quiet for as long as it is in the tree;
    /// the latest holder replaces any earlier one.
    /// </summary>
    public void HoldQuiet(Node owner) => _quietBy = owner;

    /// <summary>Claims submitted this tick and not yet resolved (resolved at <see cref="PhysicsPriority"/>).</summary>
    public int PendingClaims => _resolver.PendingCount;

    public override void _EnterTree()
    {
        Instance = this;
        ProcessPhysicsPriority = PhysicsPriority;
    }

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
    }

    /// <summary>A world-unique id for a new hitbox activation.</summary>
    public long NewActivationId() => _nextActivationId++;

    /// <summary>
    /// Adds an attack's data. An id already used with different data is a
    /// setup error in every build: it is logged as an error and returns false.
    /// </summary>
    public bool RegisterAttack(AttackSpec spec)
    {
        if (_resolver.RegisterAttack(spec)) return true;
        GD.PushError($"[hits] attack '{spec.Id}' is already registered as {_resolver.Attack(spec.Id)}; refusing {spec}");
        return false;
    }

    /// <summary>The registered data of attack <paramref name="id"/>, or null.</summary>
    public AttackSpec? Attack(string id) => _resolver.Attack(id);

    /// <summary>
    /// Opens an activation in the resolver (the local simulation is the authority in solo).
    /// <paramref name="fixedSource"/> is the pose its guard arc and push measure from instead of the
    /// attacker's live pose: a telegraph zone passes its caster's pose locked when the warning started.
    /// <paramref name="sourceId"/> is the projectile a <see cref="GuardSource.Projectile"/> attack measures from.
    /// <paramref name="use"/> is a skill hit's numbers for this use (<see cref="HitResolver.BeginActivation"/>).
    /// </summary>
    public bool BeginActivation(ulong attackerId, string attackId, long activationId, Team team, BodyPose? fixedSource = null, ulong? sourceId = null,
        AttackSpec? use = null)
    {
        if (Quiet)
        {
            QuietRefusals++;
            return false;
        }
        if (_resolver.BeginActivation(attackerId, attackId, activationId, team, sourceId, fixedSource, use))
        {
            ActivationsBegun++;
            return true;
        }
        GD.PushError($"[hits] can't open activation {activationId} of attack '{attackId}' for attacker {attackerId}");
        return false;
    }

    public void Submit(in HitClaim claim) => _resolver.Submit(claim);

    /// <summary>Forgets an activation after this tick's claims are resolved.</summary>
    public void EndActivation(ulong attackerId, long activationId) => _ended.Add((attackerId, activationId));

    public override void _PhysicsProcess(double delta)
    {
        if (_resolver.PendingCount > 0)
        {
            var events = _resolver.Resolve();
            foreach (var p in _resolver.Problems) Report(p);
            foreach (var resolved in events)
            {
                var hit = resolved;
                if (Target(hit.TargetId) is { } target)
                {
                    target.ApplyHit(hit);
                    // A boss's phase floor or the dummy's HP left stopped it: the hit still lands, but numbers and counts get the HP it took.
                    if (hit.Outcome.Lands() && target.LastHitHpLost is { } lost && lost < hit.Damage) hit = hit with { Damage = Math.Max(lost, 0) };
                    if (hit.Outcome.Lands() && target.LastHitFoundNoHp) hit = hit with { TargetHadNoHp = true };
                }
                HitResolved?.Invoke(hit);
            }
        }
        foreach (var (attacker, activation) in _ended) _resolver.EndActivation(attacker, activation);
        _ended.Clear();
    }

    private static IHittable? Target(ulong id) => Entities.Find(id) as IHittable;

    private static TargetSnapshot? StateOf(ulong id) => Target(id)?.HitState;

    private static int DamagePercentOf(ulong id) => Entities.Find(id) is IDamageDealer dealer ? dealer.DamagePercent : 0;

    /// <summary>Where an attacker or target stands and faces, from the scene (the local simulation is the authority in solo).</summary>
    private static BodyPose? PoseOf(ulong id)
    {
        if (Entities.Find(id) is not Node3D { } body || !body.IsInsideTree()) return null;
        var p = body.GlobalPosition;
        return new BodyPose(new System.Numerics.Vector2(p.X, p.Z), body.GlobalRotation.Y);
    }

    private void Report(ClaimProblem p)
    {
        ProblemCount++;
        // A swing over a teammate is routine, not a bad claim: counted, not logged.
        if (p.Kind == ClaimProblemKind.SameTeam)
        {
            SameTeamCount++;
            return;
        }
        // So is a swing over a target lying down.
        if (p.Kind == ClaimProblemKind.PassedOver)
        {
            PassedOverCount++;
            return;
        }
        if (!_problemLog.ShouldLog(WorldClock.Tick, out var skipped)) return;
        // Expected online (latency, stale claims), so logged, not raised as an error.
        var c = p.Claim;
        GD.Print($"[hits] claim {p.Kind}: attack '{c.AttackId}' activation {c.ActivationId} attacker {c.AttackerId} target {c.TargetId} " +
                 $"tick {c.Tick} seen {c.SeenState} actual {p.ActualState?.ToString() ?? "none"} ({skipped} more not logged since the last line)");
    }
}
