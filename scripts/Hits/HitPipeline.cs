using System;
using System.Collections.Generic;
using Ashgate.Combat.Damage;
using Godot;

namespace Ashgate.Hits;

/// <summary>
/// Autoload that runs the engine-free <see cref="HitResolver"/> (ADR 0004).
/// <see cref="Hitbox"/>es submit claims at physics priority
/// <see cref="Hitbox.PhysicsPriority"/>; once per physics tick, after them,
/// this resolves the claims, applies each hit event to its target and raises
/// <see cref="HitResolved"/>. Presentation reacts only to those events.
/// </summary>
public partial class HitPipeline : Node
{
    /// <summary>After every hitbox's query in the same physics tick.</summary>
    public const int PhysicsPriority = 200;

    public static HitPipeline? Instance { get; private set; }

    private readonly HitResolver _resolver = new(StateOf);
    private readonly List<(ulong Attacker, long Activation)> _ended = [];
    private long _nextActivationId = 1;

    /// <summary>Every resolved hit, after the target has applied it.</summary>
    public event Action<HitEvent>? HitResolved;

    /// <summary>Activations the resolver still tracks; should drop back once hitboxes go off.</summary>
    public int OpenActivations => _resolver.OpenActivations;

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

    /// <summary>Adds an attack's data; an id already used with different data is a setup error.</summary>
    public void RegisterAttack(AttackSpec spec)
    {
        if (!_resolver.RegisterAttack(spec))
            GD.PushError($"[hits] attack '{spec.Id}' is already registered as {_resolver.Attack(spec.Id)}; ignoring {spec}");
    }

    public void Submit(in HitClaim claim) => _resolver.Submit(claim);

    /// <summary>Forgets an activation after this tick's claims are resolved.</summary>
    public void EndActivation(ulong attackerId, long activationId) => _ended.Add((attackerId, activationId));

    public override void _PhysicsProcess(double delta)
    {
        if (_resolver.PendingCount > 0)
        {
            var events = _resolver.Resolve();
            foreach (var p in _resolver.Problems) Log(p);
            foreach (var hit in events)
            {
                if (Target(hit.TargetId) is { } target) target.ApplyHit(hit);
                HitResolved?.Invoke(hit);
            }
        }
        foreach (var (attacker, activation) in _ended) _resolver.EndActivation(attacker, activation);
        _ended.Clear();
    }

    private static IHittable? Target(ulong id) =>
        GodotObject.IsInstanceIdValid(id) ? GodotObject.InstanceFromId(id) as IHittable : null;

    private static TargetSnapshot? StateOf(ulong id) => Target(id)?.HitState;

    private static void Log(ClaimProblem p)
    {
        // A mismatch is expected online (latency), so it is logged, not raised as an error.
        var c = p.Claim;
        GD.Print($"[hits] claim {p.Kind}: attack '{c.AttackId}' activation {c.ActivationId} attacker {c.AttackerId} target {c.TargetId} " +
                 $"tick {c.Tick} seen {c.SeenState} actual {p.ActualState?.ToString() ?? "none"}");
    }
}
