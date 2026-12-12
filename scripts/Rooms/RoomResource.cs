using System.Linq;
using Ashgate.Combat.Rooms;
using Godot;

namespace Ashgate.Rooms;

/// <summary>
/// A room's data as a text resource (<c>config/rooms/*.tres</c>): its waves and its <see cref="RoomTuning"/> numbers.
/// <see cref="ToRoomData"/> and <see cref="ToTuning"/> turn it into engine-free data, which the room sanitizes.
/// No waves: a corridor that never seals.
/// </summary>
public partial class RoomResource : Resource
{
    /// <summary>Run in order; each starts once every enemy of the one before is dead.</summary>
    [Export] public RoomWaveResource[] Waves { get; set; } = [];

    /// <summary>Whether clearing the room opens its exit gate (off when the exit leads nowhere, as in a dungeon's final room).</summary>
    [Export] public bool ExitOpensOnClear { get; set; } = true;

    private static readonly RoomTuning Defaults = new();

    [ExportGroup("Gates")]
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int GateCloseTicks { get; set; } = Defaults.GateCloseTicks;
    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int GateOpenTicks { get; set; } = Defaults.GateOpenTicks;

    /// <summary>How far beyond its slab a body stops a closing gate (it rises until the doorway is clear).</summary>
    [Export(PropertyHint.Range, "0,2,0.01,suffix:m")] public float GateApproachMargin { get; set; } = Defaults.GateApproachMargin;

    [ExportGroup("Enemies put back")]
    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int StuckTicks { get; set; } = Defaults.StuckTicks;
    [Export(PropertyHint.Range, "0.01,10,0.01,suffix:m")] public float StuckDistance { get; set; } = Defaults.StuckDistance;
    [Export(PropertyHint.Range, "1,3600,1,suffix:ticks")] public int OutOfBoundsTicks { get; set; } = Defaults.OutOfBoundsTicks;

    /// <summary>How far a spawning (or put back) enemy is kept from every player.</summary>
    [Export(PropertyHint.Range, "0,10,0.05,suffix:m")] public float SpawnClearance { get; set; } = Defaults.SpawnClearance;

    /// <summary>The spacing of the rings of spots tried around a spawn point that must be pushed, and the farthest ring.</summary>
    [Export(PropertyHint.Range, "0.05,2,0.05,suffix:m")] public float SpawnRingStep { get; set; } = Defaults.SpawnRingStep;
    [Export(PropertyHint.Range, "0.05,10,0.05,suffix:m")] public float SpawnMaxPush { get; set; } = Defaults.SpawnMaxPush;

    public RoomData ToRoomData() => new()
    {
        ExitOpensOnClear = ExitOpensOnClear,
        Waves = (Waves ?? []).Select(w => w is null
            ? null!
            : new WaveData
            {
                DelayTicks = w.DelayTicks,
                Spawns = (w.Spawns ?? []).Select(s => s is null ? null! : new WaveSpawn(s.Kind ?? "", s.SpawnPoint ?? "")).ToList(),
            }).ToList(),
    };

    public RoomTuning ToTuning() => new()
    {
        GateCloseTicks = GateCloseTicks,
        GateOpenTicks = GateOpenTicks,
        GateApproachMargin = GateApproachMargin,
        StuckTicks = StuckTicks,
        StuckDistance = StuckDistance,
        OutOfBoundsTicks = OutOfBoundsTicks,
        SpawnClearance = SpawnClearance,
        SpawnRingStep = SpawnRingStep,
        SpawnMaxPush = SpawnMaxPush,
    };
}
