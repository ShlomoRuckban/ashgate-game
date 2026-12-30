using Ashgate.Combat.Commands;
using Ashgate.Online.Instances;
using Ashgate.Online.Sessions;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The Moderator tools on a dungeon's players: the town finds them by name, tells their dungeon of mutes and asks it to drop a kicked one.</summary>
public partial class TownDungeonsTests
{
    private static readonly CommandCaller Moderator = new("Mod", CommandRole.Moderator);
    private static readonly Guid ModeratorAccount = Guid.NewGuid();

    private static TownModeration ModerationOf(World w)
    {
        var moderation = new TownModeration(w.Town.Joins) { Dungeons = w.Dungeons };
        w.Dungeons.AccountMuted = moderation.IsAccountMuted;
        return moderation;
    }

    [Fact]
    public void A_dungeon_player_is_found_by_name_and_its_dungeon_is_told_of_each_mute_change_the_timed_ones_end_too()
    {
        using var w = new World();
        var moderation = ModerationOf(w);
        w.InDungeon();
        Assert.Equal(w.Heroes[0], w.Dungeons.FindHeld("hero0")?.CharacterId);
        Assert.Equal(w.Accounts[0].AccountId, w.Dungeons.FindHeld("HERO0")?.AccountId);
        Assert.Null(w.Dungeons.FindHeld("Nobody"));

        Assert.True(moderation.Mute(Moderator, ModeratorAccount, "Hero0", null, w.Town.Tick).Ok);
        w.Take();
        Assert.Equal([new MuteChanged(w.Heroes[0], true)], LinkMessages(w));

        w.LinkSends.Clear();
        Assert.True(moderation.Unmute(Moderator, ModeratorAccount, "hero0", w.Town.Tick).Ok);
        w.Take();
        Assert.Equal([new MuteChanged(w.Heroes[0], false)], LinkMessages(w));

        w.LinkSends.Clear();
        Assert.True(moderation.Mute(Moderator, ModeratorAccount, "Hero0", 1, w.Town.Tick).Ok);
        moderation.Update(w.Town.Tick + 60 * OnlineLimits.TicksPerSecond - 1);
        w.Take();
        Assert.Equal([new MuteChanged(w.Heroes[0], true)], LinkMessages(w));
        moderation.Update(w.Town.Tick + 60 * OnlineLimits.TicksPerSecond);
        w.Take();
        Assert.Equal([new MuteChanged(w.Heroes[0], true), new MuteChanged(w.Heroes[0], false)], LinkMessages(w));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_launchs_roster_carries_the_mute_and_a_mute_set_while_the_process_starts_follows_its_roster()
    {
        using var muted = new World();
        var moderation = ModerationOf(muted);
        Assert.True(moderation.Mute(Moderator, ModeratorAccount, "Hero0", null, muted.Town.Tick).Ok);
        muted.Launch();
        muted.Ready();
        var roster = Assert.Single(LinkMessages(muted).OfType<RosterMessage>());
        Assert.True(Assert.Single(roster.Members).Muted);
        Assert.DoesNotContain(LinkMessages(muted), m => m is MuteChanged);

        using var later = new World();
        var after = ModerationOf(later);
        later.Launch();
        Assert.True(after.Mute(Moderator, ModeratorAccount, "Hero0", null, later.Town.Tick).Ok);
        later.Ready();
        var messages = LinkMessages(later);
        var rosterAt = messages.FindIndex(m => m is RosterMessage);
        Assert.False(((RosterMessage)messages[rosterAt]).Members.Single().Muted);
        Assert.True(messages.IndexOf(new MuteChanged(later.Heroes[0], true)) > rosterAt);
    }

    [Fact]
    public void A_kick_of_a_dungeon_player_asks_its_dungeon_to_save_and_drop_it_as_kicked()
    {
        using var w = new World();
        var moderation = ModerationOf(w);
        w.InDungeon();

        var answer = moderation.Kick(Moderator, ModeratorAccount, "Hero0", "afk", w.Town.Tick);

        Assert.True(answer.Ok, answer.Message);
        w.Take();
        Assert.Equal([new DropPlayer(w.Heroes[0], DropReason.Kicked)], LinkMessages(w));
        Assert.Empty(w.Kicks);
    }

    [Fact]
    public void A_kick_whose_dungeon_has_no_link_is_refused_and_sends_nothing()
    {
        using var w = new World();
        var moderation = ModerationOf(w);
        w.InDungeon();
        w.Dungeons.LinkClosed(Link);

        var answer = moderation.Kick(Moderator, ModeratorAccount, "Hero0", "", w.Town.Tick);

        Assert.False(answer.Ok);
        w.Take();
        Assert.DoesNotContain(w.LinkSends, s => s.Message is DropPlayer);
    }
}
