using System.Collections.Generic;
using System.Linq;

namespace Ashgate.Combat.Run;

/// <summary>What a dungeon run's flow reports.</summary>
public enum RunEventKind
{
    /// <summary>A living player passed the dungeon's start.</summary>
    Started,

    /// <summary>A boss room sealed with the player inside, the first time in this run.</summary>
    EnteredBossRoom,

    /// <summary>The final room was cleared.</summary>
    Ended,

    /// <summary>Every player in the run is out. Final: the run can't be cleared after it.</summary>
    Failed,
}

/// <summary>A run event on world tick <see cref="Tick"/>; <see cref="RoomIndex"/> is the room it is about (-1 for the start).</summary>
public readonly record struct RunEvent(RunEventKind Kind, long Tick, int RoomIndex = -1);

/// <summary>A dungeon's rooms for its run: how many, in order, and which of them are boss rooms (by index).</summary>
public sealed record DungeonRunData
{
    public int RoomCount { get; init; }

    public IReadOnlyList<int> BossRooms { get; init; } = [];

    /// <summary>A copy with boss room indexes outside the rooms, or listed twice, dropped and reported. No rooms is reported too.</summary>
    public DungeonRunData Sanitized(out List<string> problems)
    {
        problems = [];
        var count = RoomCount;
        if (count < 1)
        {
            problems.Add($"a dungeon needs at least one room (got {RoomCount}); the run can't end");
            count = 0;
        }
        var bosses = new List<int>();
        foreach (var index in BossRooms ?? [])
        {
            if (index < 0 || index >= count) problems.Add($"boss room {index} is not one of the {count} rooms; ignored");
            else if (bosses.Contains(index)) problems.Add($"boss room {index} is listed twice");
            else bosses.Add(index);
        }
        return this with { RoomCount = count, BossRooms = bosses };
    }
}

/// <summary>
/// A dungeon run, engine-free: it starts once, when a living player passes the dungeon's start, and ends once, when the
/// final room (the last index) is cleared, or when it fails (<see cref="RunFailed"/>). While it runs, the first seal of each
/// boss room reports that the player entered it. Room events before the start or after the end are ignored, so a failure
/// is final. Events go into the list the caller passes.
/// </summary>
public sealed class DungeonRunFlow
{
    private readonly bool[] _boss;
    private readonly bool[] _bossEntered;
    private readonly bool[] _cleared;

    public DungeonRunFlow(DungeonRunData data)
    {
        Data = data.Sanitized(out _);
        _boss = new bool[Data.RoomCount];
        foreach (var index in Data.BossRooms) _boss[index] = true;
        _bossEntered = new bool[Data.RoomCount];
        _cleared = new bool[Data.RoomCount];
    }

    public DungeonRunData Data { get; }

    public bool Started { get; private set; }

    /// <summary>True once the run is over, cleared or failed.</summary>
    public bool Ended { get; private set; }

    /// <summary>True when the run ended by failing (every player out), not by the final clear.</summary>
    public bool Failed { get; private set; }

    public bool Running => Started && !Ended;

    /// <summary>The world tick the run started on (-1 before).</summary>
    public long StartTick { get; private set; } = -1;

    /// <summary>The world tick the run ended on (-1 before).</summary>
    public long EndTick { get; private set; } = -1;

    public int RoomsCleared => _cleared.Count(c => c);

    public bool IsBossRoom(int room) => room >= 0 && room < _boss.Length && _boss[room];

    public bool IsCleared(int room) => room >= 0 && room < _cleared.Length && _cleared[room];

    /// <summary>A player passed the dungeon's start. Starts the run the first time a living player does.</summary>
    public void PlayerPassedStart(bool playerLiving, long tick, List<RunEvent> events)
    {
        if (!playerLiving || Started) return;
        Started = true;
        StartTick = tick;
        events.Add(new RunEvent(RunEventKind.Started, tick));
    }

    /// <summary>A room sealed (its entry gate closed with a living player inside).</summary>
    public void RoomSealed(int room, long tick, List<RunEvent> events)
    {
        if (!Running || !IsBossRoom(room) || _bossEntered[room]) return;
        _bossEntered[room] = true;
        events.Add(new RunEvent(RunEventKind.EnteredBossRoom, tick, room));
    }

    /// <summary>A room was cleared (its last wave died). Clearing the final room ends the run.</summary>
    public void RoomCleared(int room, long tick, List<RunEvent> events)
    {
        if (!Running || room < 0 || room >= _cleared.Length || _cleared[room]) return;
        _cleared[room] = true;
        if (room != _cleared.Length - 1) return;
        Ended = true;
        EndTick = tick;
        events.Add(new RunEvent(RunEventKind.Ended, tick, room));
    }

    /// <summary>
    /// Every player in the run is out (the run's tracker says so). Ends a running run as failed on <paramref name="tick"/>,
    /// once. Report it only after the failure's tick is over, so a final clear on that same tick (which wins the tie) has
    /// already ended the run as cleared.
    /// </summary>
    public void RunFailed(long tick, List<RunEvent> events)
    {
        if (!Running) return;
        Ended = true;
        Failed = true;
        EndTick = tick;
        events.Add(new RunEvent(RunEventKind.Failed, tick));
    }
}
