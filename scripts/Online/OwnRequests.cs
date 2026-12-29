using System;
using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Skills;
using Ashgate.World;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The local player's item and skill requests, the one way the inventory and skill windows change anything. In the online
/// world (<see cref="WorldEntry.Online"/>: the town or a networked dungeon) a request goes to the server the player is on, and
/// its answer comes once the server's new item and skill state is in and applied to the session holders (<see cref="LootSession"/>,
/// <see cref="SkillSession"/>); nothing local changes before. While the player travels between them (<see cref="Pause"/>) a
/// request isn't sent at all, and the online world never falls back to the local handler. Offline (the debug test room and its
/// dungeon) the same request goes through a local <see cref="RequestHandler"/> on the player's own holders and is answered at once. Either way the window shows the answer;
/// the player takes the state up (<see cref="PlayerController.SyncItems"/>) only when it changed.
/// </summary>
public static class OwnRequests
{
    private const string Tag = "[requests]";

    /// <summary>What the town (or the local handler) answered, with the player's skill state just before and just after it.</summary>
    public sealed record Answer(PlayerRequest Request, RequestResultMessage Result, SkillStateMessage SkillsBefore, SkillStateMessage SkillsAfter)
    {
        public bool Done => Result.Refusal == RequestRefusal.None;

        public RequestRefusal Refusal => Result.Refusal;

        /// <summary>The stored rows kept as stored that the request let go, brought back or replaced.</summary>
        public IReadOnlyList<KeptRowChange> KeptRows => OwnState.KeptRowChanges(SkillsBefore, SkillsAfter, Request);
    }

    /// <summary>
    /// The facts the local handler takes from the game offline, which in the online world are the server's own:
    /// whether a run is going and whether the floor is about to be cleared.
    /// </summary>
    public readonly record struct LocalFacts(bool RunActive, bool FloorClosing = false);

    private sealed record Waiting(PlayerRequest Request, SkillStateMessage Before, Action<Answer> Answered);

    private static ClientConnection? _connection;
    private static ItemStateMessage? _items;
    private static SkillStateMessage? _skills;
    private static readonly Dictionary<uint, Waiting> Out = [];
    private static readonly List<RequestResultMessage> Results = [];

    // Offline: the handler and the one ServerPlayer built on the local player's holders (rebuilt when any of them is replaced).
    private static readonly RequestHandler LocalHandler = new(new RequestLimits { MaxPerSecond = RequestLimits.MaxMaxPerSecond });
    private static ServerPlayer? _local;

    private static bool _paused;

    /// <summary>True between <see cref="Begin"/> and <see cref="End"/>: requests go to the server (none go anywhere while paused).</summary>
    public static bool Online => _connection is not null || _paused;

    /// <summary>The waiting reward chests the town last said the player has (online only; their contents never reach a client).</summary>
    public static int ChestCount => _items?.ChestCount ?? 0;

    /// <summary>Stored items a load kept aside past the data's slot counts, as the town last said (online only).</summary>
    public static int KeptAside => _items?.KeptAside ?? 0;

    /// <summary>Requests sent to the town that have no answer yet.</summary>
    public static int Pending => Out.Count;

    /// <summary>Server states applied to the session holders since <see cref="Begin"/> (the join's own state not counted).</summary>
    public static int StatesApplied { get; private set; }

    /// <summary>
    /// The town was entered on <paramref name="connection"/> with <paramref name="items"/> and <paramref name="skills"/> already
    /// in the session holders: requests go to it from now on, and its later states are applied as they come.
    /// </summary>
    public static void Begin(ClientConnection connection, ItemStateMessage items, SkillStateMessage skills)
    {
        End();
        _connection = connection;
        _items = items;
        _skills = skills;
        connection.MessageReceived += OnMessage;
    }

    /// <summary>
    /// The player leaves its server for another (a dungeon handoff or the way back): requests not answered yet are dropped, and
    /// none is sent until <see cref="Begin"/> on the next server, so neither the old server's late answers nor the new one's first
    /// state are taken for the old player.
    /// </summary>
    public static void Pause()
    {
        End();
        _paused = true;
    }

    /// <summary>Back out of the online world: requests not answered yet are dropped.</summary>
    public static void End()
    {
        _paused = false;
        if (_connection is { } old && GodotObject.IsInstanceValid(old)) old.MessageReceived -= OnMessage;
        _connection = null;
        _items = null;
        _skills = null;
        Out.Clear();
        Results.Clear();
        StatesApplied = 0;
        _local = null;
    }

    /// <summary>
    /// Sends <paramref name="request"/> for <paramref name="player"/> (the local player); <paramref name="answered"/> gets the
    /// answer once the state it changed is shown, at once offline. Online, false when the request couldn't be sent (no joined
    /// connection), and <paramref name="answered"/> is never called.
    /// </summary>
    public static bool Send(PlayerController player, PlayerRequest request, LocalFacts facts, Action<Answer> answered)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(answered);
        if (_connection is { } connection)
        {
            if (_skills is not { } before || connection.SendRequest(request) is not { } sequence) return false;
            Out[sequence] = new Waiting(request, before, answered);
            return true;
        }
        if (_paused || WorldEntry.Online) return false;
        answered(HandleLocally(player, request, facts));
        return true;
    }

    private static Answer HandleLocally(PlayerController player, PlayerRequest request, LocalFacts facts)
    {
        var server = LocalPlayer(player);
        var before = PlayerStateMessages.Skills(server);
        var floor = GroundDrops.Current;
        var context = new RequestContext(WorldClock.Tick)
        {
            RunActive = facts.RunActive, FloorClosing = facts.FloorClosing, Drop = floor?.SpotFor(player),
        };
        var result = LocalHandler.Handle(server, request, context);
        if (result.Dropped is { } drop) floor?.Show(drop);
        if (result.Changed) TakeUp(player);
        return new Answer(request, result.ToMessage(0), before, PlayerStateMessages.Skills(server));
    }

    private static ServerPlayer LocalPlayer(PlayerController player)
    {
        var items = player.Items ?? throw new InvalidOperationException($"player {player.PlayerId} holds no items");
        var progress = player.SkillProgress ?? throw new InvalidOperationException($"player {player.PlayerId} has no skills yet");
        var rng = LootSession.Current.EnhancementOf(player.PlayerId);
        if (_local is { } held && ReferenceEquals(held.Items, items) && ReferenceEquals(held.Level, progress.Level) && ReferenceEquals(held.Tree, progress.Tree)
            && ReferenceEquals(held.Bar, progress.Bar) && ReferenceEquals(held.Enhancement, rng)) return held;
        return _local = new ServerPlayer(items, progress.Level, progress.Tree, progress.Bar, rng);
    }

    // What items and skills add to the player (max MP, skill numbers, runes, passives, the Wrath unlock) follows a change at once.
    private static void TakeUp(PlayerController? player)
    {
        if (player is null) return;
        player.SyncPassives();
        player.SyncItems();
        player.SyncWrath();
    }

    private static void OnMessage(IMessage message)
    {
        switch (message)
        {
            case RequestResultMessage result:
                Results.Add(result);
                break;
            case ItemStateMessage items when _items is null || items.Revision > _items.Revision:
                ApplyItems(items);
                break;
            case SkillStateMessage skills when _skills is null || skills.Revision > _skills.Revision:
                ApplySkills(skills);
                break;
            default:
                return;
        }
        AnswerShown();
    }

    private static void ApplyItems(ItemStateMessage items)
    {
        var playerId = WorldEntry.PlayerId;
        if (playerId < 1) return;
        void Log(string line) => GD.Print($"{Tag} {line}");
        if (LootSession.UseServerItems(playerId, OwnState.ToStored(items), OwnState.NextIdAbove(items), Log, out var problem) is null)
        {
            // As at Enter world: the session is empty now, and a town showing no items would mislead.
            GD.PushWarning($"{Tag} the server's items (revision {items.Revision}) can't be shown: {problem}");
            if (PlayerController.Local?.GetTree() is { } tree)
                Callable.From(() => WorldEntry.Leave(tree, ItemsNotShownText, logout: false)).CallDeferred();
            End();
            return;
        }
        _items = items;
        StatesApplied++;
        TakeUp(PlayerController.Local);
    }

    /// <summary>Why the town was left when the server's items couldn't be shown. Placeholder text (PROVENANCE.md).</summary>
    public const string ItemsNotShownText = "The server's items couldn't be shown, so you left the town. Try again.";

    private static void ApplySkills(SkillStateMessage skills)
    {
        var playerId = WorldEntry.PlayerId;
        if (playerId < 1) return;
        var record = SkillSession.For(playerId);
        foreach (var line in OwnState.ApplySkills(skills, record.Level, record.Tree, record.Bar)) GD.PushWarning($"{Tag} {line}");
        _skills = skills;
        StatesApplied++;
        TakeUp(PlayerController.Local);
    }

    // A result is answered once the state of its revision is shown (a refused one, or a done one that changed nothing, at once).
    private static void AnswerShown()
    {
        if (_items is not { } items || _skills is not { } skills) return;
        for (var i = 0; i < Results.Count; i++)
        {
            var result = Results[i];
            if (result.Revision > items.Revision || result.Revision > skills.Revision) continue;
            Results.RemoveAt(i--);
            if (!Out.Remove(result.Sequence, out var waiting))
            {
                GD.Print($"{Tag} result {result.Sequence} ({result.RequestKind}) answers no request sent from here; ignored");
                continue;
            }
            waiting.Answered(new Answer(waiting.Request, result, waiting.Before, skills));
        }
    }
}
