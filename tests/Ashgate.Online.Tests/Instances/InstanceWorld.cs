using Ashgate.BackendClient;
using Ashgate.Online.Instances;

namespace Ashgate.Online.Tests.Instances;

/// <summary>A deterministic secret source: each fill is a seeded sequence, distinct from every earlier one.</summary>
internal sealed class SeededSecrets(int seed = 5) : ISecretSource
{
    private readonly Random _rng = new(seed);

    public int Fills { get; private set; }

    public void Fill(Span<byte> bytes)
    {
        Fills++;
        _rng.NextBytes(bytes);
    }
}

internal static class InstanceWorld
{
    public static RosterMember Member(AccountRole role = AccountRole.Player, bool muted = false) => new(Guid.NewGuid(), role, muted);

    public static RosterMember[] Roster(int size) => [.. Enumerable.Range(0, size).Select(_ => Member())];

    public static InstanceManager Manager(InstanceLimits? limits = null, List<string>? log = null) =>
        new(limits, new SeededSecrets(), log is null ? null : log.Add);

    public static DungeonInstance Start(this InstanceManager m, long partyId, int size = 1, long tick = 0)
    {
        var result = m.TryStart(partyId, Roster(size), tick);
        Assert.True(result.Ok, $"start refused: {result.Refusal}");
        return result.Instance!;
    }
}
