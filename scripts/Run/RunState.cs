using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Run;
using Ashgate.World;
using Godot;

namespace Ashgate.Run;

/// <summary>
/// The dungeon run the game is in, if any: its <see cref="RunTracker"/>, the one owner of run counts (revives
/// included). Null outside a run, where revives are unlimited. "Run started" calls <see cref="Start"/> (a new run, so
/// every player's revives are back to the full count); leaving the dungeon calls <see cref="Leave"/>.
/// </summary>
public static class RunState
{
    /// <summary>The current run, or null outside a run.</summary>
    public static RunTracker? Current { get; private set; }

    /// <summary>Raised after <see cref="Start"/> with the new run.</summary>
    public static event Action<RunTracker>? Started;

    /// <summary>
    /// Starts a run on <paramref name="worldTick"/> for every run player now in <paramref name="tree"/> (one node per
    /// <c>PlayerId</c>, <see cref="Entities.RunPlayers"/>), keyed by its <c>PlayerId</c>, with the revives per run from the
    /// first player's life data. Replaces any run already going. Returns null when there is no player.
    /// </summary>
    public static RunTracker? Start(SceneTree tree, long worldTick)
    {
        var players = Entities.RunPlayers(tree).ToList();
        if (players.Count == 0)
        {
            GD.PushWarning("[run] no player in the scene; no run started");
            return null;
        }
        return Start(worldTick, players.Select(p => p.EntityId), players[0].Life.Tuning.RevivesPerRun);
    }

    /// <summary>Starts a run for <paramref name="playerIds"/> with <paramref name="revivesPerRun"/> each, replacing any run already going.</summary>
    public static RunTracker Start(long worldTick, IEnumerable<ulong> playerIds, int revivesPerRun)
    {
        var run = new RunTracker(worldTick, playerIds, revivesPerRun);
        Current = run;
        Started?.Invoke(run);
        return run;
    }

    /// <summary>Back outside a run (the test room).</summary>
    public static void Leave() => Current = null;
}
