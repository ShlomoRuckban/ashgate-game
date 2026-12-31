using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Combat.Run;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Hits;

/// <summary>
/// The dungeon server's HP, damage carry, deaths and revives of a run's players (plan M8.6e), engine-free: one <see cref="PlayerLife"/>
/// per roster player and the run's <see cref="RunTracker"/> counting the revives per run, as solo's are. The client never decides
/// these; its revive panel asks (<see cref="Revive"/>). The damage carry stays here and is never sent.
/// </summary>
public sealed class PlayerLives
{
    private readonly PlayerLifeTuning _tuning;
    private readonly Action<string> _log;
    private readonly Dictionary<long, PlayerLife> _lives = [];

    public PlayerLives(PlayerLifeTuning tuning, Action<string> log)
    {
        _tuning = tuning.Sanitized(out _);
        _log = log;
    }

    /// <summary>The run's tracker (null before <see cref="Start"/>).</summary>
    public RunTracker? Run { get; private set; }

    /// <summary>The run starts on <paramref name="tick"/> for its roster: every player starts living at full HP with every revive.</summary>
    public void Start(long tick, IEnumerable<long> roster)
    {
        var ids = roster.Distinct().ToList();
        Run = new RunTracker(tick, ids.Select(id => (ulong)id), _tuning.RevivesPerRun);
        _lives.Clear();
        foreach (var id in ids)
            _lives[id] = new PlayerLife((ulong)id, _tuning) { Warn = line => _log($"player {id}: {line}") };
    }

    public PlayerLife? Of(long playerId) => _lives.GetValueOrDefault(playerId);

    /// <summary>
    /// The player's state for the resolver, before the held hit's own-tick parts (<see cref="PlayerAtHit.StateFor"/>): its HP, its
    /// revive invulnerability, dead when not living, and its damage carry; null for a player the run doesn't hold.
    /// </summary>
    public TargetSnapshot? SnapshotOf(long playerId) => Of(playerId) is not { } life ? null
        : new TargetSnapshot(life.IsInvulnerable, false, Team.Players, life.IsLiving ? TargetPosture.Upright : TargetPosture.Dead,
            HpLeft: life.Hp, DamageCarry: life.DamageCarry);

    /// <summary>A resolved hit on the player on <paramref name="tick"/>: its damage, and the carry it leaves. None for a player the run doesn't hold.</summary>
    public LifeEvents Damage(long playerId, in HitEvent hit, long tick)
    {
        if (Of(playerId) is not { } life) return LifeEvents.None;
        if (hit.DamageCarry is { } carry) life.KeepDamageCarry(carry);
        return life.TakeDamage(hit.Outcome.Lands() ? hit.Damage : 0, tick, Run);
    }

    /// <summary>The revive panel asked on <paramref name="tick"/>: null when the player revived (full HP, the revive window), else why not.</summary>
    public ReviveRefusal? Revive(long playerId, long tick)
    {
        if (Run is null || Of(playerId) is not { } life) return ReviveRefusal.NotInRun;
        if (Run.Outcome != RunOutcome.Running) return ReviveRefusal.RunOver;
        if (life.State == LifeState.Out) return ReviveRefusal.Out;
        if (life.State != LifeState.Dead) return ReviveRefusal.NotDead;
        return life.Revive(tick, Run) == LifeEvents.Revived ? null : ReviveRefusal.NotDead;
    }

    /// <summary>
    /// The life the dungeon holds for the player (<see cref="DungeonPlayers.SetLife"/>, a reconnect's start pose): dead with the
    /// revives left after the one on offer, out with none, living with its revives still to use.
    /// </summary>
    public DungeonLife? HeldLife(long playerId)
    {
        if (Of(playerId) is not { } life) return null;
        var left = life.RevivesLeft(Run);
        return life.State switch
        {
            LifeState.Living => new DungeonLife(StartLife.Living, left),
            LifeState.Dead => new DungeonLife(StartLife.Dead, left),
            _ => new DungeonLife(StartLife.Out, left is null ? null : 0),
        };
    }

    /// <summary>The player's HP and life for the clients (the party frame, the revive panel), or null.</summary>
    public PlayerVitals? VitalsOf(long playerId) => Of(playerId) is not { } life || HeldLife(playerId) is not { } held ? null
        : new PlayerVitals(playerId, life.Hp, life.MaxHp, held.State, held.RevivesLeft);
}
