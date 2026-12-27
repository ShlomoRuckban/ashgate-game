using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using static Ashgate.Online.Tests.Requests.RequestWorld;

namespace Ashgate.Online.Tests.Requests;

/// <summary>
/// Stored skill rows a load kept as stored, on the server and in the client's skill window (M8.2e2b2): the state message
/// carries each row's held points, the client offers what the server allows, and the server learns a row as stored once
/// a level change or a rank lets it fit.
/// </summary>
public class KeptSkillRowTests
{
    /// <summary>A world whose player is at <paramref name="level"/> with <paramref name="stored"/> restored as a server load does.</summary>
    private static RequestWorld Loaded(int level, params LearnedSkill[] stored)
    {
        var w = new RequestWorld();
        Assert.True(w.Player.SetLevel(level, 0));
        w.Player.Tree.Restore(null, stored, level);
        return w;
    }

    private static SkillTree ClientTree(SkillStateMessage sent, out IReadOnlyList<string> lines)
    {
        var tree = new SkillTree(TreeData, Skills);
        lines = OwnState.ApplySkills(sent, new LevelProgress(new LevelTuning()), tree, new Skillbar(tree));
        return tree;
    }

    [Fact]
    public void The_state_message_carries_each_kept_rows_held_points_and_the_rest_summed()
    {
        // Level 11 earns 10. Rise 1, Bulwark 5 and Stomp 1 cost 5; Lunge 5 lacks Rise at rank 2 and holds 5; an unknown id holds 2.
        var w = Loaded(11, new("warrior.rise", 1), new("warrior.bulwark", 5), new("warrior.stomp", 1), new("warrior.lunge", 5), new("warrior.gone", 2));
        var sent = PlayerStateMessages.Skills(w.Player);

        Assert.Equal(5, sent.PointsSpent);
        Assert.Equal([new HeldPoints("warrior.lunge", 5)], sent.Held);
        Assert.Equal(2, sent.HeldOther);
        Assert.Equal(w.Player.Tree.ReservedPoints, sent.HeldTotal);
    }

    [Fact]
    public void The_client_shows_the_points_the_server_allows_and_offers_the_same_unlocks_and_rank_ups()
    {
        var w = Loaded(11, new("warrior.rise", 1), new("warrior.bulwark", 5), new("warrior.stomp", 1), new("warrior.lunge", 5), new("warrior.gone", 2));
        var server = w.Player.Tree;
        var earned = w.Player.Level.SkillPointsEarned;
        var client = ClientTree(PlayerStateMessages.Skills(w.Player), out var lines);

        Assert.Empty(lines);
        Assert.Equal(0, server.AvailablePoints(earned));
        Assert.Equal(server.AvailablePoints(earned), client.AvailablePoints(earned));
        foreach (var id in TreeData.Entries.Select(e => e.SkillId))
        {
            Assert.Equal(server.CanUnlock(id, 11, earned), client.CanUnlock(id, 11, earned));
            Assert.Equal(server.CanRankUp(id, 11, earned), client.CanRankUp(id, 11, earned));
        }
        // Rise is Lunge's prerequisite, so it may use Lunge's held points; Stomp may not.
        Assert.Equal(SkillTreeResult.Done, client.CanRankUp("warrior.rise", 11, earned));
        Assert.Equal(SkillTreeResult.NotEnoughPoints, client.CanRankUp("warrior.stomp", 11, earned));
    }

    [Fact]
    public void Without_the_held_points_the_client_would_offer_more_than_the_server_allows()
    {
        var w = Loaded(11, new("warrior.rise", 1), new("warrior.bulwark", 5), new("warrior.stomp", 1), new("warrior.lunge", 5));
        var sent = PlayerStateMessages.Skills(w.Player) with { Held = [], HeldOther = 0 };
        var client = ClientTree(sent, out _);
        Assert.Equal(5, client.AvailablePoints(w.Player.Level.SkillPointsEarned));
    }

    [Fact]
    public void A_level_change_learns_a_row_kept_for_its_level_as_stored()
    {
        // Stomp needs level 5: kept at level 4 (3 points earned) with its stored rank 2.
        var w = Loaded(4, new LearnedSkill("warrior.stomp", 2));
        Assert.False(w.Player.Tree.IsLearned("warrior.stomp"));
        var revision = w.Player.Revision;

        Assert.True(w.Player.SetLevel(5, 0));

        Assert.Equal(2, w.Player.Tree.Find("warrior.stomp")?.Rank);
        Assert.Equal(0, w.Player.Tree.ReservedPoints);
        Assert.True(w.Player.Revision > revision);
        Assert.Empty(PlayerStateMessages.Skills(w.Player).Held);
    }

    [Fact]
    public void EXP_that_reaches_the_level_learns_the_kept_row_too()
    {
        var w = Loaded(4, new LearnedSkill("warrior.stomp", 2));
        Assert.Equal(1, w.Player.AddExp(w.Player.Level.ExpToNext));
        Assert.Equal(2, w.Player.Tree.Find("warrior.stomp")?.Rank);
    }

    [Fact]
    public void Ranking_up_the_prerequisite_by_request_learns_the_kept_row_as_stored()
    {
        // Level 11 earns 10; Lunge 3 waits for Rise at rank 2.
        var w = Loaded(11, new("warrior.rise", 1), new("warrior.lunge", 3));
        Assert.True(w.Send(new RankUpRequest("warrior.rise")).Done);

        Assert.Equal(3, w.Player.Tree.Find("warrior.lunge")?.Rank);
        Assert.Equal(1 + 3, w.Player.Tree.PointsSpent);
        Assert.Empty(PlayerStateMessages.Skills(w.Player).Held);
    }

    [Fact]
    public void A_prerequisites_rank_up_that_needs_the_kept_rows_points_drops_that_row()
    {
        // Level 6 earns 5, every one held by Lunge 5, which waits for Rise at rank 2.
        var w = Loaded(6, new("warrior.rise", 1), new("warrior.lunge", 5));
        Assert.True(w.Send(new RankUpRequest("warrior.rise")).Done);

        Assert.False(w.Player.Tree.IsLearned("warrior.lunge"));
        Assert.Equal(0, w.Player.Tree.ReservedPoints);
        Assert.Equal(4, w.Player.Tree.AvailablePoints(w.Player.Level.SkillPointsEarned));
    }
}
