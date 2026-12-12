namespace Ashgate.Combat.Damage;

/// <summary>
/// Decides hit claims (ADR 0004). Claims are collected with <see cref="Submit"/>
/// and decided together by <see cref="Resolve"/>, ordered by world tick, then
/// attacker id, then target id, so the result doesn't depend on which hitbox
/// happened to report first. The target's state comes from the resolver's own
/// view (<c>targetState</c>), never from the claim. In solo this runs on the
/// client; in M8 the dungeon server runs the same code.
/// </summary>
public sealed class HitResolver
{
    private readonly Func<ulong, TargetSnapshot?> _targetState;
    private readonly Dictionary<string, AttackSpec> _attacks = new(StringComparer.Ordinal);
    private readonly Dictionary<(ulong Attacker, long Activation), HitActivation> _activations = [];
    private readonly List<HitClaim> _pending = [];
    private readonly List<HitEvent> _events = [];
    private readonly List<ClaimProblem> _problems = [];

    /// <param name="targetState">The target's current state by id, or null when it no longer exists.</param>
    public HitResolver(Func<ulong, TargetSnapshot?> targetState)
    {
        _targetState = targetState;
    }

    /// <summary>Claims waiting for the next <see cref="Resolve"/>.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>Activations still tracked (each one remembers which targets it touched).</summary>
    public int OpenActivations => _activations.Count;

    /// <summary>Problems found by the latest <see cref="Resolve"/>.</summary>
    public IReadOnlyList<ClaimProblem> Problems => _problems;

    /// <summary>
    /// Adds an attack. Registering the same spec again is fine; returns false
    /// (and keeps the existing spec) when the id already has a different one.
    /// </summary>
    public bool RegisterAttack(AttackSpec spec)
    {
        if (_attacks.TryGetValue(spec.Id, out var existing)) return existing == spec;
        _attacks[spec.Id] = spec;
        return true;
    }

    public AttackSpec? Attack(string id) => _attacks.GetValueOrDefault(id);

    public void Submit(in HitClaim claim) => _pending.Add(claim);

    /// <summary>
    /// Decides every pending claim and returns the hit events, in claim order.
    /// The list is reused: it is valid until the next call.
    /// </summary>
    public IReadOnlyList<HitEvent> Resolve()
    {
        _events.Clear();
        _problems.Clear();
        _pending.Sort(static (a, b) =>
        {
            var c = a.Tick.CompareTo(b.Tick);
            if (c == 0) c = a.AttackerId.CompareTo(b.AttackerId);
            if (c == 0) c = a.TargetId.CompareTo(b.TargetId);
            if (c == 0) c = a.ActivationId.CompareTo(b.ActivationId);
            return c;
        });

        foreach (var claim in _pending)
        {
            if (!_attacks.TryGetValue(claim.AttackId, out var attack))
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.UnknownAttack, null));
                continue;
            }
            if (_targetState(claim.TargetId) is not { } state)
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.UnknownTarget, null));
                continue;
            }
            if (state != claim.SeenState) _problems.Add(new ClaimProblem(claim, ClaimProblemKind.StateMismatch, state));

            var key = (claim.AttackerId, claim.ActivationId);
            if (!_activations.TryGetValue(key, out var activation))
            {
                activation = new HitActivation();
                _activations[key] = activation;
            }
            if (activation.Touch(claim.TargetId, state.Invulnerable, state.GodMode) is not { } outcome) continue;

            var damage = outcome == HitOutcome.Hit ? attack.Damage : 0;
            _events.Add(new HitEvent(claim.AttackerId, claim.TargetId, claim.AttackId, damage, outcome, claim.Tick));
        }
        _pending.Clear();
        return _events;
    }

    /// <summary>
    /// Forgets an activation once its hitbox is off, so the tracking doesn't
    /// grow over a long session. Call it after the activation's last claims
    /// were resolved; a later claim for it would start a fresh activation.
    /// </summary>
    public void EndActivation(ulong attackerId, long activationId) => _activations.Remove((attackerId, activationId));
}
