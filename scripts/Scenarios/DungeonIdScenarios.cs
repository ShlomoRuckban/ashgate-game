#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Online;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Ana (the game) and the bot Bo, a party with 10 stones each, reach one dungeon process; the town hands it ranges of 6 item ids
/// and the dungeon asks for the next once half of the last is left. The dungeon sends Ana back to town. Bo splits 4 single stones
/// off in the dungeon: the dungeon asks for its next range with ids still left, and the town's range file then holds both ranges
/// and only Bo as held. Then Ana in town and Bo in the dungeon each split 4 more at once. Every split goes through; no id is
/// issued twice; each of Bo's 8 new ids lies in one of the dungeon's ranges and none of Ana's 4 does. Once Bo is sent back too
/// and the instance ends, the range file holds no instance.
/// </summary>
public sealed class DungeonIdsSideBySideScenario : DungeonPartyScenario
{
    private const int Splits = 4;
    private readonly string _fileName = $"ids_{System.Guid.NewGuid():N}.json";
    private readonly Dictionary<uint, RequestResultMessage> _anaAnswers = [], _boAnswers = [];
    private readonly List<uint> _anaSent = [], _boSent = [];
    private readonly HashSet<long> _boStart = [], _anaStart = [];
    private (long First, long End)[] _ranges = [];

    public override string Name => "dungeon_ids_side_by_side";

    protected override string AnaExtra => $"{TownWindowBench.Stone}:10";
    protected override string BoExtra => $"{TownWindowBench.Stone}:10";
    protected override string ExtraConfig => $$""", "dungeon_id_range_size": 6, "dungeon_id_refill_percent": 50, "id_range_file": "{{_fileName}}" """;

    private string FilePath => ProjectSettings.GlobalizePath($"user://scenario_servers/{_fileName}");

    private static long StoneStack(ItemStateMessage? items) =>
        items?.Bag.Where(b => b.Item.DefinitionId == TownWindowBench.Stone).OrderByDescending(b => b.Item.Count).Select(b => b.Item.Id).FirstOrDefault() ?? 0;

    private static HashSet<long> StoneIds(ItemStateMessage? items) =>
        [.. items?.Bag.Where(b => b.Item.DefinitionId == TownWindowBench.Stone).Select(b => b.Item.Id) ?? []];

    private static void SendSplits(ClientConnection c, List<uint> sent, string who)
    {
        var stack = StoneStack(c.OwnItems);
        if (stack == 0) throw new ScenarioFailure($"{who} holds no stones");
        for (var i = 0; i < Splits; i++)
            sent.Add(c.SendRequest(new SplitRequest(stack, 1)) ?? throw new ScenarioFailure($"{who}'s split wasn't sent"));
    }

    private static bool AllDone(List<uint> sent, Dictionary<uint, RequestResultMessage> answers, string who) =>
        sent.All(answers.ContainsKey)
        && (sent.All(q => answers[q].Refusal == RequestRefusal.None)
            ? true
            : throw new ScenarioFailure($"{who}'s splits: {string.Join(", ", sent.Select(q => answers[q].Refusal))}"));

    private bool InRanges(long id) => _ranges.Any(r => id >= r.First && id < r.End);

    private (long First, long End)[] ParseRanges(string reply)
    {
        var parts = reply[3..].Split(' ');
        if (parts.Length != 3 || parts[1] != "1") throw new ScenarioFailure($"unexpected id_ranges reply '{reply}'");
        var fields = parts[2].Split(':');
        if (fields.Length != 3 || fields[0] != $"{InstanceId}") throw new ScenarioFailure($"unexpected id_ranges entry '{parts[2]}'");
        return [.. fields[1].Split(',').Select(r => r.Split('+')).Select(p => (long.Parse(p[0]), long.Parse(p[0]) + long.Parse(p[1])))];
    }

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        WaitRoutine(s, 17, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.WaitUntil(18, "Ana's game joined the town again on its own", BackInTown, NetSeconds)
            .WaitUntil(18, "her items came", ctx => Connection(ctx).OwnItems is not null, NetSeconds)
            .At(19, ctx =>
            {
                Connection(ctx).MessageReceived += m =>
                {
                    if (m is RequestResultMessage r) _anaAnswers[r.Sequence] = r;
                };
                _bo.Connection!.MessageReceived += m =>
                {
                    if (m is RequestResultMessage r) _boAnswers[r.Sequence] = r;
                };
                _anaStart.UnionWith(StoneIds(Connection(ctx).OwnItems));
                _boStart.UnionWith(StoneIds(_bo.Connection.OwnItems));
            }, "watch both connections' request answers and note their stone ids")
            .Check(19, "each holds one stack of 10 stones", ctx => _anaStart.Count == 1 && _boStart.Count == 1)
            .At(20, _ => SendSplits(_bo.Connection!, _boSent, "Bo"), $"Bo splits {Splits} single stones off in the dungeon")
            .WaitUntil(20, "the dungeon took all of them", _ => AllDone(_boSent, _boAnswers, "Bo"), NetSeconds)
            .WaitUntil(21, "the town handed the dungeon its next range while ids were still left", _ =>
                Server!.Lines.Any(l => l.Contains($"instance {InstanceId} (", StringComparison.Ordinal) && l.Contains("is handed item ids", StringComparison.Ordinal)
                    && System.Text.RegularExpressions.Regex.IsMatch(l, @"\(([1-9]\d*) left in its last range\)")), NetSeconds);
        WaitRoutine(s, 22, () => "id_ranges", r =>
        {
            var parts = r[3..].Split(' ');
            if (parts.Length != 3 || !parts[2].EndsWith(":1", StringComparison.Ordinal)) return false;
            _ranges = ParseRanges(r);
            return _ranges.Length == 2;
        }, "the town's range file holds the dungeon's two ranges of 6 and only Bo as held");
        s.Check(22, "the file on disk says the same", ctx =>
            {
                var file = new IdRangeFile(FilePath);
                return file.TryLoad(out _) && file.Inherited is [{ Ranges.Count: 2, Held: [var held] } entry] && entry.InstanceId == InstanceId && held == _bo.Character
                    && entry.Ranges.All(r => r.Count == 6);
            })
            .At(23, ctx =>
            {
                SendSplits(Connection(ctx), _anaSent, "Ana");
                SendSplits(_bo.Connection!, _boSent, "Bo");
            }, $"Ana in town and Bo in the dungeon each split {Splits} more at once")
            .WaitUntil(23, "both servers took every split", _ => AllDone(_anaSent, _anaAnswers, "Ana") && AllDone(_boSent, _boAnswers, "Bo"), NetSeconds)
            .WaitUntil(24, "both states show the new stacks", ctx =>
                StoneIds(Connection(ctx).OwnItems).Count == 1 + Splits && StoneIds(_bo.Connection!.OwnItems).Count == 1 + 2 * Splits, NetSeconds)
            .Check(25, "no id is issued twice, Bo's new ids lie in the dungeon's ranges and none of Ana's does", ctx =>
            {
                var ana = StoneIds(Connection(ctx).OwnItems).Except(_anaStart).ToList();
                var bo = StoneIds(_bo.Connection!.OwnItems).Except(_boStart).ToList();
                ctx.Log($"ranges [{string.Join(", ", _ranges.Select(r => $"{r.First}..{r.End - 1}"))}]; Ana's new ids [{string.Join(", ", ana)}]; Bo's [{string.Join(", ", bo)}]");
                return ana.Count == Splits && bo.Count == 2 * Splits && !ana.Intersect(bo).Any()
                    && bo.All(InRanges) && !ana.Any(InRanges);
            });
        WaitRoutine(s, 26, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        s.WaitUntil(26, "the dungeon said goodbye to Bo: returned to town", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds);
        WaitInstanceEnded(s, 27);
        WaitRoutine(s, 28, () => "id_ranges", r => r == "ok " + r[3..].Split(' ')[0] + " 0", "the town's range file holds no instance");
        s.Check(28, "nor does the file on disk", ctx =>
            {
                var file = new IdRangeFile(FilePath);
                return file.TryLoad(out _) && file.Inherited.Count == 0;
            })
            .At(29, _ =>
            {
                _bo.Connection?.QueueFree();
                System.IO.File.Delete(FilePath);
            }, "close Bo and delete the range file")
            .End(30);
    }
}
#endif
