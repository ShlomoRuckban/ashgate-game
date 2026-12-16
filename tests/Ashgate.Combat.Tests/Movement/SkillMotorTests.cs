using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Attacks;
using Ashgate.Combat.Tests.Skills;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Movement;

/// <summary>Skills in the motor: starts, costs, cancels, same-tick priority, drops, self effects and air skills.</summary>
public class SkillMotorTests
{
    private const string LungeId = "warrior.lunge";
    private const string RiseId = "warrior.rise";
    private const string BulwarkId = "warrior.bulwark";
    private const string AirCutId = "warrior.air_cut";
    private const string VanishId = "warrior.vanish";
    private const string UltId = "warrior.ult";
    private const string PopId = "warrior.pop";

    private static readonly Vector2 Back = new(0, -1);
    private static readonly Vector2 Away = new(0, 1);
    private static readonly HitReaction Swing = new(8, 0.6f, 8);

    private static SkillData S(SkillData data) => data.Sanitized(out _);

    private static SkillData AirCut => S(Plain(AirCutId, 4, 3, 13, 20, 10, Hit(4, 6, 10)) with { StartsOn = SkillStart.Air });

    private static SkillData Vanish => S(Plain(VanishId, 4, 4, 12, 120, 10, Hit(4, 7, 5)) with { InvulnerableWindow = new(2, 10) });

    // Not sanitized, so it lists itself as a cancel target and only the motor's own rule stops a re-tap.
    private static SkillData Ult => Plain(UltId, 4, 3, 13, 0, 0, Hit(4, 6, 30)) with { Role = SkillRole.Ultimate, CancelInto = [UltId] };

    /// <summary>A short <c>S+L</c> skill with no chain window: free 8 ticks after it starts.</summary>
    private static SkillData Pop => S(Plain(PopId, 2, 2, 4, 120, 10, Hit(2, 3, 5)) with { Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("S+L") });

    /// <summary>Rise (S+L, cancels into Lunge), Bulwark (S+R, guard and super armor 4-23), Lunge (cancels into Rise), the air cut, Vanish, the ultimate.</summary>
    private static IReadOnlyList<SkillData> DefaultSkills => [S(Rise), S(Bulwark), S(Lunge), AirCut, Vanish, Ult];

    private sealed class Rig
    {
        public Rig(IReadOnlyList<SkillData>? skills = null, int maxMp = 100, GuardTuning? guard = null,
            AttackCancels basic = AttackCancels.Dodge | AttackCancels.Skill | AttackCancels.Guard, bool wrathFull = false, DodgeTuning? dodge = null,
            ReactionTuning? reactions = null, Func<bool>? wrath = null)
        {
            WrathFull = wrathFull;
            Data = skills ?? DefaultSkills;
            foreach (var d in Data)
            {
                Resolved[d.Id] = d.Resolve(1);
                Learned.Add(d.Id);
            }
            User = new SkillUser(new MpTuning { MaxMp = maxMp, RegenPerSecond = 0 });
            var c = AttackSim.Chain();
            AttackData With(AttackData a) => a with { CancelledBy = basic };
            var chains = c with { Left = c.Left.Select(With).ToArray(), Right = c.Right.Select(With).ToArray() };
            Sim = new AttackSim(chains, dodge, guard: guard, reactions: reactions, skills: buffer => new BufferedSkillActions(buffer,
                new SkillInput(Data, id => Learned.Contains(id) && Resolved.TryGetValue(id, out var s) ? s : null, new SkillInputTuning()),
                User, slot => Slots.GetValueOrDefault(slot), wrathFull: wrath ?? (() => WrathFull)));
        }

        public IReadOnlyList<SkillData> Data { get; }

        public Dictionary<string, ResolvedSkill> Resolved { get; } = [];

        public HashSet<string> Learned { get; } = [];

        public Dictionary<int, string> Slots { get; } = new() { [1] = LungeId, [2] = RiseId, [3] = AirCutId, [4] = BulwarkId, [5] = VanishId, [6] = UltId };

        public bool WrathFull { get; set; }

        public SkillUser User { get; }

        public AttackSim Sim { get; }

        public CharacterMotor Motor => Sim.Motor;
    }

    [Fact]
    public void A_key_starts_its_skill_from_free_and_pays_its_mp_and_starts_its_cooldown_on_its_first_tick()
    {
        var r = new Rig();
        var e = r.Sim.Key(1);

        Assert.True(e.HasFlag(MotorEvents.SkillStarted));
        Assert.True(e.HasFlag(MotorEvents.AttackStarted));
        Assert.False(e.HasFlag(MotorEvents.LauncherStarted));
        Assert.Equal(LungeId, r.Motor.Chain.Skill!.Id);
        Assert.Equal(0, r.Motor.Chain.Tick);
        Assert.Equal(MotorState.Attacking, r.Motor.State);
        Assert.Equal(80, r.User.Mp.Current);
        Assert.Equal(300, r.User.Cooldowns.TicksLeft(LungeId));
    }

    [Fact]
    public void A_sequence_starts_its_skill_from_free()
    {
        var r = new Rig();
        var e = r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);

        Assert.True(e.HasFlag(MotorEvents.SkillStarted));
        Assert.Equal(RiseId, r.Motor.Chain.Skill!.Id);
        Assert.Equal(85, r.User.Mp.Current);
        Assert.Equal(240, r.User.Cooldowns.TicksLeft(RiseId));
        Assert.False(r.Sim.HasWaitingClick);
    }

    [Fact]
    public void A_skill_runs_its_frames_and_reports_its_live_hits()
    {
        var r = new Rig();
        r.Sim.Key(1);
        var start = r.Sim.Now;
        var live = new List<(long Tick, bool First, bool Second)> { (start, r.Motor.Chain.IsSkillHitLive(0), r.Motor.Chain.IsSkillHitLive(1)) };
        for (var i = 0; i < 40; i++)
        {
            r.Sim.Tick();
            live.Add((r.Sim.Now, r.Motor.Chain.IsSkillHitLive(0), r.Motor.Chain.IsSkillHitLive(1)));
        }

        Assert.Equal([start + 8, start + 9, start + 10], live.Where(l => l.First).Select(l => l.Tick));
        Assert.Equal([start + 12, start + 13], live.Where(l => l.Second).Select(l => l.Tick));
        Assert.Equal(MotorState.Attacking, r.Sim.At(start + 33).State);
        Assert.True(r.Sim.At(start + 34).Events.HasFlag(MotorEvents.AttackEnded));
        Assert.Null(r.Motor.Chain.Skill);
    }

    [Fact]
    public void A_skill_starts_in_a_basic_attacks_cancel_window_and_waits_for_it()
    {
        var r = new Rig();
        r.Sim.Tick(CommandKind.AttackLeft);
        var l1 = r.Sim.Now;
        r.Sim.IdleUntil(l1 + 1);
        r.Sim.Key(1);
        r.Sim.IdleUntil(l1 + 12);

        Assert.Equal([(l1 + 7, LungeId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void A_skill_does_not_cut_short_a_basic_attack_without_the_skill_cancel()
    {
        var r = new Rig(basic: AttackCancels.Dodge | AttackCancels.Guard);
        r.Sim.Tick(CommandKind.AttackLeft);
        var l1 = r.Sim.Now;
        r.Sim.IdleUntil(l1 + 1);
        r.Sim.Key(1);
        r.Sim.IdleUntil(l1 + 30);

        // L1 runs out (free on its tick 19); the key, 17 ticks old then, is still inside the 18-tick skill buffer.
        Assert.Equal([(l1 + 19, LungeId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void Short_of_mp_a_key_becomes_an_lmb_click_on_its_tick()
    {
        var r = new Rig(maxMp: 10);
        var e = r.Sim.Key(1);

        Assert.False(e.HasFlag(MotorEvents.SkillStarted));
        Assert.True(e.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(new ChainStep(AttackButton.Left, 1), r.Motor.Chain.Step);
        Assert.Equal(10, r.User.Mp.Current);
    }

    [Fact]
    public void Short_of_mp_a_sequence_falls_back_to_L1()
    {
        var r = new Rig(maxMp: 10);
        var e = r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);

        Assert.False(e.HasFlag(MotorEvents.SkillStarted));
        Assert.Equal(new ChainStep(AttackButton.Left, 1), r.Motor.Chain.Step);
        Assert.Equal(0, r.User.Cooldowns.TicksLeft(RiseId));
    }

    [Fact]
    public void On_cooldown_a_key_becomes_an_lmb_click()
    {
        var r = new Rig();
        r.Sim.Key(1);
        r.Sim.IdleUntil(r.Sim.Now + 60);
        Assert.True(r.User.Cooldowns.TicksLeft(LungeId) > 0);

        var e = r.Sim.Key(1);
        Assert.False(e.HasFlag(MotorEvents.SkillStarted));
        Assert.Equal(new ChainStep(AttackButton.Left, 1), r.Motor.Chain.Step);
        Assert.Single(r.Sim.SkillStarts(), s => s.Skill == LungeId);
    }

    [Fact]
    public void Super_armor_ends_when_the_chain_window_starts_L1_and_is_off_until_the_next_skill()
    {
        // Armor over the whole skill, chain window from tick 10; the test chain's L1 lets a skill cancel it from its tick 7.
        var armor = (Plain("warrior.armor", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 39) }).Sanitized(out _);
        armor = armor with { Frames = armor.Frames with { ChainWindow = new(10, 39) } };
        var r = new Rig([armor, S(Lunge)]);
        r.Slots[7] = armor.Id;
        var armored = new List<bool>();
        Assert.True(r.Sim.Key(7).HasFlag(MotorEvents.SkillStarted));
        var start = r.Sim.Now;
        armored.Add(r.Motor.HasSuperArmor);
        while (r.Sim.Now < start + 9)
        {
            r.Sim.Tick();
            armored.Add(r.Motor.HasSuperArmor);
        }
        r.Sim.Tick(CommandKind.AttackLeft);
        armored.Add(r.Motor.HasSuperArmor);
        while (r.Sim.Now < start + 16)
        {
            r.Sim.Tick();
            armored.Add(r.Motor.HasSuperArmor);
        }
        r.Sim.Key(1);

        Assert.Equal([(start + 10, new ChainStep(AttackButton.Left, 1))], r.Sim.Starts());
        Assert.Equal([(start, armor.Id), (start + 17, LungeId)], r.Sim.SkillStarts());
        Assert.All(armored.Take(10), Assert.True);
        Assert.All(armored.Skip(10), Assert.False);
    }

    [Fact]
    public void A_skill_starts_only_when_its_start_pays_and_its_key_waits_otherwise()
    {
        // Wrath reads full for the sequence check and the key read on the key's tick, then empty for the start itself.
        var calls = -1;
        var r = new Rig(wrath: () => calls < 0 || calls++ < 2);
        calls = 0;
        var e = r.Sim.Key(6);
        Assert.Equal(3, calls);
        Assert.False(e.HasFlag(MotorEvents.AttackStarted));
        Assert.NotEqual(MotorState.Attacking, r.Motor.State);

        // The key wasn't used up: with Wrath full again it fires on the next tick.
        calls = -1;
        Assert.True(r.Sim.Tick().HasFlag(MotorEvents.SkillStarted));
        Assert.Equal([(r.Sim.Now, UltId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void A_key_that_falls_back_with_S_held_is_a_plain_click_and_never_fires_the_S_LMB_skill()
    {
        var r = new Rig();
        r.User.Cooldowns.Start(LungeId, 300);
        var e = r.Sim.Key(1, Back);

        Assert.False(e.HasFlag(MotorEvents.SkillStarted));
        Assert.Equal(new ChainStep(AttackButton.Left, 1), r.Motor.Chain.Step);
        Assert.Equal(0, r.User.Cooldowns.TicksLeft(RiseId));
    }

    [Fact]
    public void A_fallback_click_waits_like_a_click_from_the_keys_tick()
    {
        var r = new Rig();
        r.User.Cooldowns.Start(LungeId, 300);
        r.Sim.Tick(CommandKind.AttackLeft);
        var l1 = r.Sim.Now;
        // L1's chain window opens on its tick 7: a key pressed on tick 1 is 6 ticks old then and starts L2.
        r.Sim.IdleUntil(l1);
        r.Sim.Key(1);
        r.Sim.IdleUntil(l1 + 10);
        Assert.Equal([(l1, new ChainStep(AttackButton.Left, 1)), (l1 + 7, new ChainStep(AttackButton.Left, 2))], r.Sim.Starts());
    }

    [Theory]
    [InlineData(9, true)] // the click is 8 ticks old when the guard-release lock ends
    [InlineData(10, true)] // 9 ticks old: the last tick of the click buffer
    [InlineData(11, false)] // 10 ticks old: gone
    public void A_fallback_click_waits_the_click_buffer_from_the_keys_tick(int releaseTicks, bool attacks)
    {
        var r = new Rig(guard: new GuardTuning { GuardReleaseTicks = releaseTicks });
        r.User.Cooldowns.Start(LungeId, 300);
        var release = ReleaseGuard(r.Sim);
        r.Sim.Key(1);
        r.Sim.IdleUntil(release + 30);

        Assert.Equal(attacks ? [(release + releaseTicks, new ChainStep(AttackButton.Left, 1))] : [], r.Sim.Starts());
        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void A_skill_cancels_into_a_listed_skill_on_its_cancel_windows_first_tick()
    {
        var r = new Rig();
        r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        r.Sim.IdleUntil(rise + 4);
        r.Sim.Key(1);
        r.Sim.IdleUntil(rise + 20);

        Assert.Equal([(rise, RiseId), (rise + 14, LungeId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void A_skill_does_not_cancel_into_a_skill_it_does_not_list()
    {
        var r = new Rig();
        r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        r.Sim.IdleUntil(rise + 15);
        r.Sim.Key(5);
        r.Sim.IdleUntil(rise + 40);

        // Inside Rise's cancel window but not in its CancelInto: Vanish waits until Rise has run out.
        Assert.Equal([(rise, RiseId), (rise + 34, VanishId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void A_skill_does_not_cancel_into_a_skill_on_cooldown()
    {
        var r = new Rig();
        r.Sim.Key(1);
        r.Sim.IdleUntil(r.Sim.Now + 40);
        r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        r.Sim.IdleUntil(rise + 14);
        r.Sim.Key(1);
        r.Sim.IdleUntil(rise + 40);

        Assert.Equal([RiseId], r.Sim.SkillStarts().Where(s => s.Tick >= rise).Select(s => s.Skill));
        // The key fell back to an LMB click, which Rise's chain window takes as L1.
        Assert.Equal([(rise + 15, new ChainStep(AttackButton.Left, 1))], r.Sim.Starts().Where(s => s.Tick >= rise));
    }

    [Fact]
    public void A_waiting_key_that_cannot_start_yet_does_not_hide_a_newer_keys_fallback_click()
    {
        var r = new Rig();
        r.Sim.Key(1);
        r.Sim.IdleUntil(r.Sim.Now + 40);
        r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        r.Sim.IdleUntil(rise + 10);
        // Vanish is ready but Rise doesn't cancel into it; Lunge is on cooldown.
        r.Sim.Key(5);
        r.Sim.IdleUntil(rise + 12);
        r.Sim.Key(1);
        r.Sim.IdleUntil(rise + 20);

        Assert.Equal([(rise + 14, new ChainStep(AttackButton.Left, 1))], r.Sim.Starts().Where(s => s.Tick >= rise));
    }

    [Fact]
    public void A_newer_keys_fallback_does_not_use_up_an_older_key_waiting_for_a_cancel_window()
    {
        var r = new Rig();
        r.Sim.Key(1);
        r.Sim.IdleUntil(r.Sim.Now + 40);
        r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        r.Sim.IdleUntil(rise + 10);
        // Vanish waits for Rise to end; Lunge's fallback click starts L1 in Rise's chain window, and Vanish still fires after.
        r.Sim.Key(5);
        r.Sim.IdleUntil(rise + 12);
        r.Sim.Key(1);
        r.Sim.IdleUntil(rise + 40);

        Assert.Equal([(rise + 14, new ChainStep(AttackButton.Left, 1))], r.Sim.Starts().Where(s => s.Tick >= rise));
        // Vanish once, on the first tick of the fallback L1's skill cancel window.
        var l1Cancel = r.Motor.Chain.Tuning.Left[0].CancelWindow.Start;
        Assert.Equal([(rise, RiseId), (rise + 14 + l1Cancel, VanishId)], r.Sim.SkillStarts().Where(s => s.Tick >= rise));
    }

    [Fact]
    public void A_skill_never_cancels_into_itself()
    {
        var r = new Rig(wrathFull: true);
        r.Sim.Key(6);
        var ult = r.Sim.Now;
        r.Sim.IdleUntil(ult + 7);
        Assert.True(r.Motor.Chain.InSkillCancelWindow);
        Assert.False(r.Motor.MayEnterSkill(UltId));
        r.Sim.Key(6);
        r.Sim.IdleUntil(ult + 30);

        Assert.Equal([(ult, UltId), (ult + 20, UltId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void A_skills_chain_window_leads_into_L1()
    {
        var r = new Rig();
        r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        // A click before the chain window waits for its first tick (tick 14), 9 ticks later.
        r.Sim.IdleUntil(rise + 4);
        r.Sim.Tick(CommandKind.AttackLeft);
        r.Sim.IdleUntil(rise + 20);

        Assert.Equal([(rise + 14, new ChainStep(AttackButton.Left, 1))], r.Sim.Starts());
    }

    [Fact]
    public void A_dodge_cancels_a_skill_as_its_data_allows()
    {
        var r = new Rig();
        r.Sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        r.Sim.IdleUntil(rise + 9);
        r.Sim.Tick(CommandKind.Dodge);
        r.Sim.IdleUntil(rise + 20);

        var dodge = r.Sim.Log.Single(l => l.Events.HasFlag(MotorEvents.DodgeStarted));
        Assert.Equal(rise + 14, dodge.Tick);
        Assert.True(dodge.Events.HasFlag(MotorEvents.AttackEnded));
    }

    [Fact]
    public void A_key_and_lmb_on_the_same_tick_start_the_skill_and_use_up_the_click()
    {
        var r = new Rig();
        var e = r.Sim.Key(1, default, CommandKind.AttackLeft);

        Assert.True(e.HasFlag(MotorEvents.SkillStarted));
        Assert.False(r.Sim.HasWaitingClick);
        r.Sim.IdleUntil(r.Sim.Now + 60);
        Assert.Empty(r.Sim.Starts());
    }

    [Fact]
    public void A_key_and_a_dodge_on_the_same_tick_dodge_and_the_key_is_dropped()
    {
        // A 5-tick dodge, so the key would still be inside its 18 ticks when the dodge ends.
        var r = new Rig(dodge: new DodgeTuning { StartupTicks = 1, InvulnerableTicks = 2, RecoveryTicks = 2 });
        var e = r.Sim.Key(1, default, CommandKind.Dodge);

        Assert.True(e.HasFlag(MotorEvents.DodgeStarted));
        r.Sim.IdleUntil(r.Sim.Now + 60);
        Assert.Empty(r.Sim.SkillStarts());
        Assert.Empty(r.Sim.Starts());
        Assert.Equal(100, r.User.Mp.Current);
    }

    [Fact]
    public void A_key_inside_the_guard_release_lock_waits_for_the_lock_to_end()
    {
        var r = new Rig(guard: new GuardTuning { GuardReleaseTicks = 8 });
        var release = ReleaseGuard(r.Sim);
        r.Sim.Key(1);
        r.Sim.IdleUntil(release + 20);

        Assert.Equal([(release + 8, LungeId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void A_key_pressed_while_guarding_is_dropped()
    {
        var r = new Rig(guard: new GuardTuning { GuardReleaseTicks = 0 });
        r.Sim.GuardHeld = true;
        r.Sim.Tick(CommandKind.Guard);
        r.Sim.Key(1);
        r.Sim.GuardHeld = false;
        r.Sim.IdleUntil(r.Sim.Now + 30);

        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void A_ground_skills_key_in_the_air_does_not_fire()
    {
        var r = new Rig();
        r.Sim.HoldJump = true;
        r.Sim.Tick(CommandKind.Jump);
        r.Sim.Key(1);
        while (r.Sim.Position.Y > 0f && r.Sim.Now < 500)
        {
            Assert.Empty(r.Sim.SkillStarts());
            r.Sim.Tick();
        }
        Assert.Equal(100, r.User.Mp.Current);
    }

    [Fact]
    public void A_skill_key_pressed_on_the_first_floored_tick_never_fires_and_a_fresh_one_after_the_get_up_does()
    {
        // A short knockdown, so the key would still be inside its 18 ticks after the get-up (the game also holds press ages while reacting).
        var r = new Rig(reactions: new ReactionTuning { KnockdownTicks = 4, GetUpTicks = 2, GetUpInvulnerableTicks = 0 });
        r.Motor.TakeHit(HitOutcome.Hit, Away, Swing with { KnocksDown = true }, AttackSim.Dt);
        r.Sim.Key(1);
        Assert.Equal(MotorState.KnockedDown, r.Motor.State);
        while (r.Motor.State != MotorState.Grounded && r.Sim.Now < 1000) r.Sim.Tick();
        r.Sim.IdleUntil(r.Sim.Now + 30);
        Assert.Empty(r.Sim.SkillStarts());

        Assert.True(r.Sim.Key(1).HasFlag(MotorEvents.SkillStarted));
    }

    [Fact]
    public void A_sequence_and_the_same_skills_key_on_one_tick_leave_no_stray_basic_attack()
    {
        var r = new Rig([Pop]);
        r.Slots[2] = PopId;
        var e = r.Sim.Key(2, Back, CommandKind.AttackLeft);
        Assert.True(e.HasFlag(MotorEvents.SkillStarted));
        var pop = r.Sim.Now;

        r.Sim.IdleUntil(pop + 8 + 30);

        Assert.Equal([(pop, PopId)], r.Sim.SkillStarts());
        Assert.Empty(r.Sim.Starts());
    }

    [Fact]
    public void The_guard_window_blocks_frontal_red_and_orange_hits_but_not_one_from_behind()
    {
        var r = new Rig();
        r.Sim.Key(4);
        var start = r.Sim.Now;
        r.Sim.IdleUntil(start + 5);
        Assert.True(r.Motor.InSkillGuard);
        Assert.False(r.Motor.IsGuarding);

        Assert.Equal(HitOutcome.Blocked, Resolve(r.Motor, new Vector2(0, -1.5f), "red"));
        Assert.Equal(HitOutcome.Blocked, Resolve(r.Motor, new Vector2(0, -1.5f), "orange"));
        Assert.Equal(HitOutcome.Hit, Resolve(r.Motor, new Vector2(0, 1.5f), "red"));
        Assert.Equal(HitOutcome.Hit, Resolve(r.Motor, new Vector2(0, 1.5f), "orange"));
    }

    [Fact]
    public void The_guard_window_without_perfect_guard_ticks_has_no_perfect_guard_and_ends_with_the_window()
    {
        var r = new Rig();
        r.Sim.Key(4);
        var start = r.Sim.Now;
        r.Sim.IdleUntil(start + 4);
        Assert.Equal(new GuardSnapshot(start, 0, r.Motor.Guard.ArcDegrees, HoldsGuardBreak: true), r.Motor.GuardFor(start + 4, start));
        Assert.Equal(HitOutcome.Blocked, Resolve(r.Motor, new Vector2(0, -1.5f), "red", skillStart: start, tick: start + 4));
        r.Sim.IdleUntil(start + 24);
        Assert.Null(r.Motor.GuardFor(start + 24, start));
        Assert.Equal(HitOutcome.Hit, Resolve(r.Motor, new Vector2(0, -1.5f), "red"));
    }

    [Fact]
    public void The_guard_window_gives_a_perfect_guard_counted_from_the_skills_start()
    {
        var bulwark = S(Bulwark with { PerfectGuardTicks = 8 });
        var r = new Rig([bulwark]);
        r.Sim.Key(4);
        var start = r.Sim.Now;
        r.Sim.IdleUntil(start + 5);
        Assert.Equal(new GuardSnapshot(start, 8, r.Motor.Guard.ArcDegrees, HoldsGuardBreak: true), r.Motor.GuardFor(-1, start));

        // The window counts from the skill's start, not from the guard window's first tick (4).
        Assert.Equal(HitOutcome.PerfectGuard, Resolve(r.Motor, new Vector2(0, -1.5f), "red", skillStart: start, tick: start + 5));
        Assert.Equal(HitOutcome.PerfectGuard, Resolve(r.Motor, new Vector2(0, -1.5f), "red", skillStart: start, tick: start + 7));
        Assert.Equal(HitOutcome.PerfectGuard, Resolve(r.Motor, new Vector2(0, -1.5f), "orange", skillStart: start, tick: start + 7));
        Assert.Equal(HitOutcome.Blocked, Resolve(r.Motor, new Vector2(0, -1.5f), "red", skillStart: start, tick: start + 8));
        Assert.Equal(HitOutcome.Hit, Resolve(r.Motor, new Vector2(0, 1.5f), "red", skillStart: start, tick: start + 5));
    }

    [Fact]
    public void A_perfect_guard_skill_started_soon_after_q_gets_no_perfect_window()
    {
        var r = new Rig([S(Bulwark with { PerfectGuardTicks = 8 })]);
        var t0 = r.Sim.Now;
        r.Sim.GuardHeld = true;
        r.Sim.Tick(CommandKind.Guard);
        r.Sim.IdleUntil(t0 + 8);
        r.Sim.GuardHeld = false;
        var released = r.Sim.Now;
        r.Sim.IdleUntil(t0 + 20);
        r.Sim.Key(4);
        r.Sim.IdleUntil(r.Sim.Now + 15);
        var start = Assert.Single(r.Sim.SkillStarts()).Tick;
        Assert.True(start - released < r.Motor.Guard.FreshPressTicks, $"skill started {start - released} ticks after Q's release");

        Assert.False(r.Motor.SkillPerfectGuard);
        Assert.Equal(0, r.Motor.GuardFor(-1, start)!.Value.PerfectGuardTicks);
        Assert.Equal(HitOutcome.Blocked, Resolve(r.Motor, new Vector2(0, -1.5f), "red", skillStart: start, tick: start + 2));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(0, true)]
    public void Starting_a_perfect_guard_skill_counts_as_a_q_press_for_the_next_fresh_press(int perfectTicks, bool fresh)
    {
        var r = new Rig([S(Bulwark with { PerfectGuardTicks = perfectTicks })]);
        r.Sim.Key(4);
        var start = Assert.Single(r.Sim.SkillStarts()).Tick;
        Assert.Equal(perfectTicks > 0, r.Motor.SkillPerfectGuard);
        r.Sim.IdleUntil(start + 9);
        r.Sim.GuardHeld = true;
        var e = r.Sim.Tick(CommandKind.Guard);

        Assert.Equal(fresh, e.HasFlag(MotorEvents.FreshGuardPress));
    }

    [Fact]
    public void The_guard_q_is_still_broken_by_an_orange_hit()
    {
        var r = new Rig();
        r.Sim.GuardHeld = true;
        r.Sim.Tick(CommandKind.Guard);
        r.Sim.Tick();
        Assert.True(r.Motor.IsGuarding);
        Assert.False(r.Motor.GuardFor(-1)!.Value.HoldsGuardBreak);

        Assert.Equal(HitOutcome.Blocked, Resolve(r.Motor, new Vector2(0, -1.5f), "red"));
        Assert.Equal(HitOutcome.GuardBroken, Resolve(r.Motor, new Vector2(0, -1.5f), "orange"));
    }

    [Fact]
    public void Super_armor_takes_a_landed_hit_without_flinch_or_knockback()
    {
        var r = new Rig();
        r.Sim.Key(4);
        var start = r.Sim.Now;
        r.Sim.IdleUntil(start + 6);
        Assert.True(r.Motor.HasSuperArmor);

        Assert.Equal(MotorEvents.None, r.Motor.TakeHit(HitOutcome.Hit, Away, Swing, AttackSim.Dt));
        Assert.Equal(0, r.Motor.KnockbackTicksLeft);
        r.Sim.Tick();
        Assert.Equal(MotorState.Attacking, r.Motor.State);
        Assert.Equal(BulwarkId, r.Motor.Chain.Skill!.Id);
        Assert.Equal(7, r.Motor.Chain.Tick);
    }

    [Theory]
    [InlineData(HitOutcome.Hit, true)]
    [InlineData(HitOutcome.Hit, false)]
    [InlineData(HitOutcome.GuardBroken, true)]
    [InlineData(HitOutcome.GuardBroken, false)]
    public void Super_armor_holds_knockdown_and_guard_breaking_hits_too(HitOutcome outcome, bool knocksDown)
    {
        var r = new Rig();
        r.Sim.Key(4);
        var start = r.Sim.Now;
        r.Sim.IdleUntil(start + 6);
        Assert.True(r.Motor.HasSuperArmor);

        Assert.Equal(MotorEvents.None, r.Motor.TakeHit(outcome, Away, Swing with { KnocksDown = knocksDown }, AttackSim.Dt));
        Assert.Equal(0, r.Motor.KnockbackTicksLeft);
        r.Sim.Tick();
        Assert.Equal(MotorState.Attacking, r.Motor.State);
        Assert.Equal(BulwarkId, r.Motor.Chain.Skill!.Id);
        Assert.Equal(7, r.Motor.Chain.Tick);
    }

    [Fact]
    public void The_super_armor_resistance_is_the_running_skills_only_inside_its_window()
    {
        var r = new Rig([S(Bulwark with { SuperArmorResistance = 45 })]);
        Assert.Null(r.Motor.SuperArmorResistance);
        r.Sim.Key(4);
        var start = r.Sim.Now;
        r.Sim.IdleUntil(start + 3);
        Assert.Null(r.Motor.SuperArmorResistance);
        r.Sim.IdleUntil(start + 4);
        Assert.Equal(45, r.Motor.SuperArmorResistance);
        r.Sim.IdleUntil(start + 23);
        Assert.Equal(45, r.Motor.SuperArmorResistance);
        r.Sim.IdleUntil(start + 24);
        Assert.Null(r.Motor.SuperArmorResistance);
    }

    [Fact]
    public void Outside_its_super_armor_window_a_skill_flinches()
    {
        var r = new Rig();
        r.Sim.Key(4);
        r.Sim.IdleUntil(r.Sim.Now + 24);
        Assert.False(r.Motor.HasSuperArmor);
        Assert.True(r.Motor.TakeHit(HitOutcome.Hit, Away, Swing, AttackSim.Dt).HasFlag(MotorEvents.Flinched));
    }

    [Fact]
    public void The_invulnerable_window_works_like_the_dodges()
    {
        var r = new Rig();
        r.Sim.Key(5);
        var start = r.Sim.Now;
        var invulnerable = new List<long>();
        for (var i = 0; i < 20; i++)
        {
            if (r.Motor.IsInvulnerable) invulnerable.Add(r.Sim.Now);
            r.Sim.Tick();
        }

        Assert.Equal(Enumerable.Range(2, 9).Select(t => start + t), invulnerable);
    }

    [Fact]
    public void An_air_skill_keeps_normal_gravity_and_starts_once_per_airtime()
    {
        var r = new Rig();
        var plain = new Rig();
        r.Sim.Position = new Vector3(0, 60, 0);
        plain.Sim.Position = new Vector3(0, 60, 0);
        r.Sim.Tick();
        plain.Sim.Tick();

        var e = r.Sim.Key(3);
        plain.Sim.Tick();
        Assert.True(e.HasFlag(MotorEvents.SkillStarted));
        var start = r.Sim.Now;
        for (var i = 0; i < 25; i++)
        {
            r.Sim.Tick();
            plain.Sim.Tick();
        }
        // The same fall, tick for tick, as with no skill.
        for (var t = start; t <= start + 20; t++) Assert.Equal(plain.Sim.At(t).VelocityY, r.Sim.At(t).VelocityY, 5);
        Assert.True(r.Sim.Position.Y > 0f);

        // Used in this airtime: refused (no fallback either) until a landing.
        Assert.False(r.Sim.Key(3).HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(SkillRefusal.AirUsed, r.User.CanFire(r.Resolved[AirCutId], true, false));
        while (r.Sim.Position.Y > 0f && r.Sim.Now < 2000) Assert.False(r.Sim.Tick().HasFlag(MotorEvents.AttackStarted));
        r.Sim.IdleUntil(r.Sim.Now + 30);
        Assert.Single(r.Sim.SkillStarts());

        r.Sim.HoldJump = true;
        r.Sim.Tick(CommandKind.Jump);
        Assert.True(r.Sim.Key(3).HasFlag(MotorEvents.SkillStarted));
    }

    [Fact]
    public void An_air_skill_keeps_the_jumps_momentum()
    {
        var r = new Rig();
        var plain = new Rig();
        foreach (var sim in new[] { r.Sim, plain.Sim })
        {
            for (var i = 0; i < 30; i++) sim.Tick(Away, 0f);
            sim.HoldJump = true;
            sim.Tick(Away, 0f, CommandKind.Jump);
            sim.Tick(Away, 0f);
        }
        var before = Horizontal(r.Motor);
        Assert.True(before > 5f, $"running jump speed {before}");
        Assert.Equal(before, Horizontal(plain.Motor), 5);

        Assert.True(r.Sim.Key(3).HasFlag(MotorEvents.SkillStarted));
        plain.Sim.Tick();
        for (var i = 0; i < 5; i++)
        {
            r.Sim.Tick();
            plain.Sim.Tick();
        }
        Assert.Equal(MotorState.Attacking, r.Motor.State);
        Assert.Equal(MotorState.Airborne, plain.Motor.State);
        var airBrake = r.Motor.Tuning.AirDeceleration * 6 / 60f;
        Assert.True(Horizontal(r.Motor) >= Horizontal(plain.Motor) - 1e-4f, $"skill {Horizontal(r.Motor)}, plain jump {Horizontal(plain.Motor)}");
        Assert.True(Horizontal(r.Motor) >= before - airBrake - 1e-4f, $"skill {Horizontal(r.Motor)}, before {before}");
    }

    private static float Horizontal(CharacterMotor motor) => new Vector2(motor.Velocity.X, motor.Velocity.Z).Length();

    [Fact]
    public void Without_skill_actions_keys_and_s_lmb_start_no_skill()
    {
        var sim = new AttackSim(AttackSim.Chain());
        sim.Key(1);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        Assert.Empty(sim.SkillStarts());
        Assert.Equal(0, sim.Motor.LauncherCooldownLeft);
        Assert.False(sim.Motor.CanLaunch);
    }

    [Fact]
    public void The_launchers_sequence_click_counts_for_18_ticks()
    {
        var at17 = LauncherSim(17);
        Assert.Equal([at17.Release + 18], at17.Sim.Launches());
        Assert.Empty(at17.Sim.Starts());

        var at18 = LauncherSim(18);
        Assert.Equal([at18.Release + 19], at18.Sim.Launches());

        // 19 ticks old once the lock ends: neither the launcher nor (past the 9-tick click buffer) L1.
        var at19 = LauncherSim(19);
        Assert.Empty(at19.Sim.Launches());
        Assert.Empty(at19.Sim.Starts());
    }

    /// <summary>S+LMB on the tick after the guard comes down; the guard-release lock ends when the click is <paramref name="age"/> ticks old.</summary>
    private static (AttackSim Sim, long Release) LauncherSim(int age)
    {
        var sim = new AttackSim(AttackSim.Chain(), guard: new GuardTuning { GuardReleaseTicks = age + 1 }, launcher: true);
        var release = ReleaseGuard(sim);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        sim.IdleUntil(release + 40);
        return (sim, release);
    }

    [Fact]
    public void The_launch_skill_reports_the_launcher_and_its_cooldown()
    {
        var sim = new AttackSim(AttackSim.Chain(), launcher: true);
        Assert.True(sim.Motor.CanLaunch);
        var e = sim.Tick(Back, 0f, CommandKind.AttackLeft);

        Assert.True(e.HasFlag(MotorEvents.LauncherStarted));
        Assert.True(e.HasFlag(MotorEvents.SkillStarted));
        Assert.Equal(TestLauncher.Id, sim.Motor.Chain.Skill!.Id);
        Assert.True(sim.Motor.Chain.IsLauncher);
        Assert.Equal(60, sim.Motor.LauncherCooldownLeft);
        Assert.Equal(60, sim.Skills!.User.Cooldowns.TicksLeft(TestLauncher.Id));
        Assert.False(sim.Motor.CanLaunch);
    }

    private static long ReleaseGuard(AttackSim sim)
    {
        sim.GuardHeld = true;
        sim.Tick(CommandKind.Guard);
        sim.Tick();
        sim.GuardHeld = false;
        Assert.True(sim.Tick().HasFlag(MotorEvents.GuardEnded));
        return sim.Now;
    }

    /// <summary>
    /// A hit from an enemy standing at <paramref name="attacker"/> on the player at the origin, against the motor's state now, first
    /// touching on world tick <paramref name="tick"/>; the running skill started on <paramref name="skillStart"/>.
    /// </summary>
    private static HitOutcome Resolve(CharacterMotor motor, Vector2 attacker, string attack, long skillStart = -1, long tick = 50)
    {
        const ulong enemy = 1, player = 100;
        var snapshot = new TargetSnapshot(motor.IsInvulnerable, false, Team.Players, Guard: motor.GuardFor(-1, skillStart));
        var resolver = new HitResolver(id => id == player ? snapshot : null,
            id => id == player ? new BodyPose(Vector2.Zero, motor.Yaw) : id == enemy ? new BodyPose(attacker, 0f) : null);
        resolver.RegisterAttack(new AttackSpec("red", 10));
        resolver.RegisterAttack(new AttackSpec("orange", 20, GuardBreak: true));
        Assert.True(resolver.BeginActivation(enemy, attack, 1, Team.Enemies));
        resolver.Submit(new HitClaim(enemy, player, attack, 1, tick, snapshot));
        return Assert.Single(resolver.Resolve()).Outcome;
    }
}
