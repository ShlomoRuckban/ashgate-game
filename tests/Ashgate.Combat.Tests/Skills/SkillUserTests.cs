using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Skills;

public class SkillUserTests
{
    private static ResolvedSkill R(SkillData data, int rank = 1, params string[] modifiers) => data.Sanitized(out _).Resolve(rank, modifiers);

    // Ground only, 20 MP, 300-tick cooldown.
    private static ResolvedSkill Lunge1 => R(Lunge);

    private static ResolvedSkill AirCut => R(Plain("warrior.air_cut", 4, 3, 13, 60, 10, Hit(4, 6, 10)) with { StartsOn = SkillStart.Air });

    private static ResolvedSkill Spin => R(Plain("warrior.spin", 4, 3, 13, 60, 10, Hit(4, 6, 10)) with { StartsOn = SkillStart.Both });

    private static ResolvedSkill Ultimate => R(Plain("warrior.ultimate", 10, 10, 20, 0, 0, Hit(10, 19, 100)) with
    {
        Role = SkillRole.Ultimate, Section = SkillSection.BranchA, StartsOn = SkillStart.Both,
    });

    private static void Tick(SkillUser user, int ticks)
    {
        for (var i = 0; i < ticks; i++) user.Tick();
    }

    private static SkillUser NewUser(int maxMp = 100) => new(new MpTuning { MaxMp = maxMp });

    [Fact]
    public void A_ready_skill_can_fire()
    {
        var user = NewUser();
        Assert.Equal(SkillRefusal.None, user.CanFire(Lunge1, airborne: false, wrathFull: false));
        Assert.Equal(SkillRefusal.None, user.CanFire(AirCut, airborne: true, wrathFull: false));
        Assert.Equal(SkillRefusal.None, user.CanFire(Spin, airborne: false, wrathFull: false));
        Assert.Equal(SkillRefusal.None, user.CanFire(Spin, airborne: true, wrathFull: false));
    }

    [Fact]
    public void Refused_when_not_learned() =>
        Assert.Equal(SkillRefusal.NotLearned, NewUser().CanFire(null, airborne: false, wrathFull: true));

    [Fact]
    public void Refused_on_cooldown_until_it_runs_out()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Lunge1, false, false, out _));
        Tick(user, 299);
        Assert.Equal(SkillRefusal.Cooldown, user.CanFire(Lunge1, false, false));
        user.Tick();
        Assert.Equal(SkillRefusal.None, user.CanFire(Lunge1, false, false));
    }

    [Fact]
    public void Refused_when_mp_is_short()
    {
        var user = NewUser(maxMp: 19);
        Assert.Equal(SkillRefusal.ShortMp, user.CanFire(Lunge1, false, false));
        Assert.Equal(SkillRefusal.None, NewUser(maxMp: 20).CanFire(Lunge1, false, false));
    }

    [Fact]
    public void An_ultimate_needs_a_full_wrath_gauge_and_no_mp()
    {
        var user = NewUser();
        user.Mp.TrySpend(100);
        Assert.Equal(SkillRefusal.WrathNotFull, user.CanFire(Ultimate, false, wrathFull: false));
        Assert.Equal(SkillRefusal.None, user.CanFire(Ultimate, false, wrathFull: true));
    }

    [Fact]
    public void An_ultimates_press_without_a_full_gauge_is_used_up_so_a_later_fill_cant_fire_it()
    {
        var user = NewUser();
        Assert.True(user.UsesUpPress(Ultimate, airborne: false, wrathFull: false));
        Assert.False(user.UsesUpPress(Ultimate, airborne: false, wrathFull: true));
    }

    [Fact]
    public void Refused_in_the_wrong_place()
    {
        var user = NewUser();
        Assert.Equal(SkillRefusal.WrongPlace, user.CanFire(Lunge1, airborne: true, wrathFull: false));
        Assert.Equal(SkillRefusal.WrongPlace, user.CanFire(AirCut, airborne: false, wrathFull: false));
    }

    [Fact]
    public void An_air_skill_used_once_in_an_airtime_is_refused_until_a_landing()
    {
        var user = NewUser();
        Assert.True(user.TryStart(AirCut, airborne: true, false, out _));
        Assert.True(user.UsedThisAirtime(AirCut.Id));
        Tick(user, AirCut.CooldownTicks + 100);
        Assert.Equal(SkillRefusal.AirUsed, user.CanFire(AirCut, true, false));
        Assert.Equal(SkillRefusal.None, user.CanFire(Spin, true, false));
        user.Land();
        Assert.False(user.UsedThisAirtime(AirCut.Id));
        Assert.Equal(SkillRefusal.None, user.CanFire(AirCut, true, false));
    }

    [Fact]
    public void A_skill_started_on_the_ground_leaves_its_airtime_use()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Spin, airborne: false, false, out _));
        Tick(user, Spin.CooldownTicks);
        Assert.False(user.UsedThisAirtime(Spin.Id));
        Assert.Equal(SkillRefusal.None, user.CanFire(Spin, true, false));
    }

    [Fact]
    public void An_ultimate_is_used_up_for_the_airtime_too()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Ultimate, airborne: true, wrathFull: true, out _));
        Assert.Equal(SkillRefusal.AirUsed, user.CanFire(Ultimate, true, wrathFull: true));
    }

    [Fact]
    public void Cooldown_comes_before_short_mp_and_the_place()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Lunge1, false, false, out _));
        user.Mp.TrySpend(user.Mp.Current);
        Assert.Equal(SkillRefusal.Cooldown, user.CanFire(Lunge1, airborne: true, wrathFull: false));
    }

    [Fact]
    public void Short_mp_comes_before_the_place()
    {
        var user = NewUser(maxMp: 5);
        Assert.Equal(SkillRefusal.ShortMp, user.CanFire(Lunge1, airborne: true, wrathFull: false));
        Assert.Equal(SkillRefusal.ShortMp, user.CanFire(AirCut, airborne: false, wrathFull: false));
    }

    [Fact]
    public void Wrath_comes_after_the_cooldown_and_before_the_place()
    {
        var ultimate = R(Plain("warrior.ultimate", 10, 10, 20, 0, 0, Hit(10, 19, 100)) with
        {
            Role = SkillRole.Ultimate, Section = SkillSection.BranchA, StartsOn = SkillStart.Ground,
        });
        var user = NewUser();
        Assert.Equal(SkillRefusal.WrathNotFull, user.CanFire(ultimate, airborne: true, wrathFull: false));
        user.Cooldowns.Start(ultimate.Id, 10);
        Assert.Equal(SkillRefusal.Cooldown, user.CanFire(ultimate, airborne: true, wrathFull: false));
    }

    [Fact]
    public void The_place_comes_before_the_airtime_use()
    {
        var user = NewUser();
        Assert.True(user.TryStart(AirCut, airborne: true, false, out _));
        Tick(user, AirCut.CooldownTicks);
        Assert.Equal(SkillRefusal.WrongPlace, user.CanFire(AirCut, airborne: false, wrathFull: false));
    }

    [Fact]
    public void Starting_pays_the_mp_and_starts_the_cooldown_together()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Lunge1, false, false, out var refusal));
        Assert.Equal(SkillRefusal.None, refusal);
        Assert.Equal(80, user.Mp.Current);
        Assert.Equal(300, user.Cooldowns.TicksLeft(Lunge1.Id));
    }

    [Fact]
    public void A_refused_start_pays_nothing_and_starts_no_cooldown()
    {
        var user = NewUser(maxMp: 19);
        Assert.False(user.TryStart(Lunge1, false, false, out var refusal));
        Assert.Equal(SkillRefusal.ShortMp, refusal);
        Assert.Equal(19, user.Mp.Current);
        Assert.True(user.Cooldowns.IsReady(Lunge1.Id));

        var air = NewUser();
        Assert.False(air.TryStart(Lunge1, airborne: true, false, out refusal));
        Assert.Equal(SkillRefusal.WrongPlace, refusal);
        Assert.Equal(100, air.Mp.Current);
        Assert.True(air.Cooldowns.IsReady(Lunge1.Id));
    }

    [Fact]
    public void An_ultimate_starts_without_paying_mp_or_a_cooldown()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Ultimate, false, wrathFull: true, out _));
        Assert.Equal(100, user.Mp.Current);
        Assert.True(user.Cooldowns.IsReady(Ultimate.Id));
    }

    [Fact]
    public void The_resolved_rank_and_picks_set_the_cost_and_cooldown()
    {
        var user = NewUser();
        var lunge5 = R(Lunge, 5, "pull", "cheap");
        Assert.True(user.TryStart(lunge5, false, false, out _));
        Assert.Equal(100 - lunge5.MpCost, user.Mp.Current);
        Assert.Equal(15, lunge5.MpCost);
        Assert.Equal(lunge5.CooldownTicks, user.Cooldowns.TicksLeft(Lunge.Id));
        Assert.Equal(270, lunge5.CooldownTicks);
    }

    [Fact]
    public void A_rank_up_keeps_the_running_cooldown()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Lunge1, false, false, out _));
        Tick(user, 100);
        var lunge3 = R(Lunge, 3);
        Assert.Equal(SkillRefusal.Cooldown, user.CanFire(lunge3, false, false));
        Assert.Equal(200, user.Cooldowns.TicksLeft(lunge3.Id));
    }

    [Fact]
    public void Regen_runs_on_the_users_tick()
    {
        var user = NewUser();
        user.TryStart(Lunge1, false, false, out _);
        Tick(user, 12 * 20);
        Assert.Equal(100, user.Mp.Current);
    }

    [Theory]
    [InlineData(SkillRefusal.None, false)]
    [InlineData(SkillRefusal.NotLearned, false)]
    [InlineData(SkillRefusal.Cooldown, true)]
    [InlineData(SkillRefusal.ShortMp, true)]
    [InlineData(SkillRefusal.WrathNotFull, false)]
    [InlineData(SkillRefusal.WrongPlace, false)]
    [InlineData(SkillRefusal.AirUsed, false)]
    public void Only_cooldown_and_short_mp_dim_the_slot(SkillRefusal refusal, bool dims) =>
        Assert.Equal(dims, refusal.DimsSlot());

    [Fact]
    public void A_ground_skill_on_cooldown_uses_up_its_press_on_the_ground()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Lunge1, false, false, out _));
        Assert.True(user.UsesUpPress(Lunge1, airborne: false, wrathFull: false));
    }

    [Fact]
    public void A_ground_skill_short_of_mp_uses_up_its_press_on_the_ground() =>
        Assert.True(NewUser(maxMp: 5).UsesUpPress(Lunge1, airborne: false, wrathFull: false));

    [Fact]
    public void A_ground_skill_on_cooldown_pressed_in_the_air_does_nothing()
    {
        var user = NewUser();
        Assert.True(user.TryStart(Lunge1, false, false, out _));
        Assert.Equal(SkillRefusal.Cooldown, user.CanFire(Lunge1, airborne: true, wrathFull: false));
        Assert.True(user.CanFire(Lunge1, true, false).DimsSlot());
        Assert.False(user.UsesUpPress(Lunge1, airborne: true, wrathFull: false));
        Assert.False(NewUser(maxMp: 5).UsesUpPress(Lunge1, airborne: true, wrathFull: false));
    }

    [Fact]
    public void An_air_skill_used_this_airtime_and_on_cooldown_does_nothing()
    {
        var user = NewUser();
        Assert.True(user.TryStart(AirCut, airborne: true, false, out _));
        Assert.Equal(SkillRefusal.Cooldown, user.CanFire(AirCut, true, false));
        Assert.False(user.UsesUpPress(AirCut, airborne: true, wrathFull: false));
        user.Land();
        Assert.True(user.UsesUpPress(AirCut, airborne: true, wrathFull: false));
    }

    [Fact]
    public void No_press_is_used_up_when_the_skill_can_fire_or_for_other_refusals()
    {
        var user = NewUser();
        Assert.False(user.UsesUpPress(Lunge1, false, false));
        Assert.False(user.UsesUpPress(null, false, false));
        Assert.False(user.UsesUpPress(Lunge1, true, false));
    }

    [Fact]
    public void Bad_mp_tuning_is_sanitized()
    {
        var user = new SkillUser(new MpTuning { MaxMp = 0 });
        Assert.Equal(100, user.Mp.Max);
        Assert.Single(user.Mp.Problems);
    }
}
