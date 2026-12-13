using Ashgate.Combat.Input;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Skills;

public class SkillInputTests
{
    private const string RiseId = "warrior.rise";
    private const string BulwarkId = "warrior.bulwark";
    private const string SideSwingId = "warrior.side_swing";
    private const string LungeId = "warrior.lunge";
    private const string AirCutId = "warrior.air_cut";

    private static SkillData S(SkillData data) => data.Sanitized(out _);

    private static SkillData SideSwing => S(Plain(SideSwingId, 6, 4, 20, 240, 15, Hit(6, 9, 20)) with
    {
        Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("A+L"), LongPress = true,
    });

    private static SkillData AirCut => S(Plain(AirCutId, 4, 3, 13, 60, 10, Hit(4, 6, 10)) with { StartsOn = SkillStart.Air });

    /// <summary>Rise (S+L, ground, 15 MP), Bulwark (S+R, 15 MP), the side swing (A or D + long L), Lunge and the air cut (no sequence).</summary>
    private static IReadOnlyList<SkillData> Skills => [S(Rise), S(Bulwark), SideSwing, S(Lunge), AirCut];

    private static SkillTreeData TreeData => new()
    {
        Entries =
        [
            new() { SkillId = RiseId }, new() { SkillId = BulwarkId }, new() { SkillId = SideSwingId },
            new() { SkillId = LungeId }, new() { SkillId = AirCutId },
        ],
    };

    [Fact]
    public void Reading_keys_allocates_nothing()
    {
        // The motor reads keys on every free tick: an older key that fires behind a newer one on an empty slot, and clicks.
        var rig = new Rig();
        Func<int, string?> slots = slot => rig.Slots.GetValueOrDefault(slot);
        rig.Press(4, CommandKind.AttackLeft);
        rig.Key(5, 1);
        rig.Press(6, CommandKind.AttackRight);
        rig.Key(7, 9);
        Assert.Equal(SkillPressOutcome.Fire, rig.Input.ReadKey(rig.Buffer, 8, slots, rig.User, false, false).Outcome);

        Assert.Equal(0, Allocations.PerRun(() => rig.Input.ReadKey(rig.Buffer, 8, slots, rig.User, false, false)));
        // With the motor's cached check, refusing the firing key so the loop reads past it.
        Func<ResolvedSkill, bool> refuse = _ => false;
        Assert.Equal(SkillPressOutcome.None, rig.Input.ReadKey(rig.Buffer, 8, slots, rig.User, false, false, refuse).Outcome);
        Assert.Equal(0, Allocations.PerRun(() => rig.Input.ReadKey(rig.Buffer, 8, slots, rig.User, false, false, refuse)));
    }

    [Fact]
    public void A_key_that_would_fire_but_may_not_start_yet_does_not_hide_a_newer_keys_fallback()
    {
        var rig = new Rig();
        Func<int, string?> slots = slot => rig.Slots.GetValueOrDefault(slot);
        rig.StartCooldown(LungeId);
        rig.Key(5, 2);
        rig.Key(7, 1);

        var waiting = rig.Input.ReadKey(rig.Buffer, 8, slots, rig.User, false, false, s => s.Id != RiseId);
        Assert.Equal(SkillPressOutcome.FallBack, waiting.Outcome);
        Assert.Equal(LungeId, waiting.SkillId);
        Assert.Equal(7, waiting.FallbackClick.Tick);

        var free = rig.Input.ReadKey(rig.Buffer, 8, slots, rig.User, false, false, _ => true);
        Assert.Equal(SkillPressOutcome.Fire, free.Outcome);
        Assert.Equal(RiseId, free.SkillId);
    }

    [Fact]
    public void A_fallback_uses_up_older_keys_that_would_not_fire_and_keeps_one_that_would()
    {
        var rig = new Rig();
        Func<int, string?> slots = slot => rig.Slots.GetValueOrDefault(slot);
        rig.StartCooldown(LungeId);
        rig.Key(4, 9);
        rig.Key(5, 2);
        rig.Key(7, 1);
        var fallBack = rig.Input.ReadKey(rig.Buffer, 8, slots, rig.User, false, false, s => s.Id != RiseId);
        Assert.Equal(SkillPressOutcome.FallBack, fallBack.Outcome);

        SkillInput.UseKey(rig.Buffer, fallBack, c => rig.Input.WouldFire(c, 8, slots, rig.User, false, false));

        Assert.False(rig.Buffer.TryPeekNewest(8, c => c.Kind == CommandKind.Skill && c.Slot is 9 or 1, out _));
        var after = rig.ReadKey(9);
        Assert.Equal(SkillPressOutcome.Fire, after.Outcome);
        Assert.Equal(RiseId, after.SkillId);
        Assert.Equal(5, after.Press.Tick);
    }

    [Fact]
    public void Would_fire_is_true_only_for_a_live_key_whose_skill_can_fire()
    {
        var rig = new Rig();
        Func<int, string?> slots = slot => rig.Slots.GetValueOrDefault(slot);
        rig.StartCooldown(LungeId);
        var rise = new InputCommand(5, CommandKind.Skill, Direction.None, 2, 0.5f);

        Assert.True(rig.Input.WouldFire(rise, 23, slots, rig.User, false, false));
        Assert.False(rig.Input.WouldFire(rise, 24, slots, rig.User, false, false));
        Assert.False(rig.Input.WouldFire(rise, 6, slots, rig.User, airborne: true, false));
        Assert.False(rig.Input.WouldFire(new InputCommand(5, CommandKind.Skill, Direction.None, 1, 0.5f), 6, slots, rig.User, false, false));
        Assert.False(rig.Input.WouldFire(new InputCommand(5, CommandKind.Skill, Direction.None, 9, 0.5f), 6, slots, rig.User, false, false));
        Assert.False(rig.Input.WouldFire(new InputCommand(5, CommandKind.AttackLeft, Direction.None, 0, 0.5f), 6, slots, rig.User, false, false));
    }

    private sealed class Rig
    {
        public Rig(int maxMp = 100, int bufferWindow = 18, SkillInputTuning? tuning = null, bool learnAll = true)
        {
            Tree = new SkillTree(TreeData, Skills);
            Assert.Empty(Tree.Problems);
            if (learnAll)
            {
                Assert.Equal(SkillTreeResult.Done, Tree.Unlock(LungeId, 20, 19));
                Assert.Equal(SkillTreeResult.Done, Tree.Unlock(AirCutId, 20, 19));
            }
            User = new SkillUser(new MpTuning { MaxMp = maxMp });
            Buffer = new InputBuffer(bufferWindow);
            Input = new SkillInput(Skills, id => Tree.TryResolve(id, out var s) ? s : null, tuning ?? new SkillInputTuning());
            Assert.Empty(Input.Problems);
        }

        public SkillTree Tree { get; }

        public SkillUser User { get; }

        public InputBuffer Buffer { get; }

        public SkillInput Input { get; }

        public Dictionary<int, string> Slots { get; } = new() { [1] = LungeId, [2] = RiseId, [3] = SideSwingId, [4] = AirCutId };

        public void Press(long tick, CommandKind kind, Direction direction = Direction.None, int slot = 0) =>
            Buffer.Add(new InputCommand(tick, kind, direction, slot, 0.5f));

        public void Key(long tick, int slot, Direction direction = Direction.None) => Press(tick, CommandKind.Skill, direction, slot);

        public bool Sequence(long now, out SkillPress result, bool airborne = false) =>
            Input.TryFireSequence(Buffer, now, User, airborne, wrathFull: false, out result);

        public SkillPress ReadKey(long now, bool airborne = false) =>
            Input.ReadKey(Buffer, now, slot => Slots.GetValueOrDefault(slot), User, airborne, wrathFull: false);

        // A motor that can act now: it reads the key and uses up whatever it acts on.
        public bool KeyFire(long now, out SkillPress result, bool airborne = false)
        {
            result = ReadKey(now, airborne);
            SkillInput.UseKey(Buffer, result);
            return result.Outcome == SkillPressOutcome.Fire;
        }

        public void StartCooldown(string id)
        {
            Assert.True(Tree.TryResolve(id, out var skill));
            Assert.True(User.TryStart(skill, airborne: id == AirCutId, wrathFull: false, out _));
        }

        public bool HasLiveKey(long now) => Buffer.TryPeekNewest(now, c => c.Kind == CommandKind.Skill, out _);

        public bool HasLiveClick(long now) => Buffer.TryPeekNewest(now, c => c.Kind is CommandKind.AttackLeft or CommandKind.AttackRight, out _);
    }

    // Sequences

    [Fact]
    public void S_L_on_the_ground_fires_the_launch_skill_and_uses_up_its_presses()
    {
        var rig = new Rig();
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);

        Assert.True(rig.Sequence(10, out var result));
        Assert.Equal(SkillPressOutcome.Fire, result.Outcome);
        Assert.Equal(RiseId, result.SkillId);
        Assert.Equal(RiseId, result.Skill!.Id);
        Assert.Equal(10, result.Press.Tick);
        Assert.False(rig.HasLiveClick(10));
        Assert.False(rig.Sequence(11, out _));
    }

    [Fact]
    public void S_L_in_the_air_does_not_fire_and_leaves_the_click_for_the_slam()
    {
        var rig = new Rig();
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);

        Assert.False(rig.Sequence(10, out var result, airborne: true));
        Assert.Equal(SkillPressOutcome.None, result.Outcome);
        Assert.Equal(RiseId, result.SkillId);
        Assert.Equal(SkillRefusal.WrongPlace, result.Refusal);
        Assert.True(rig.HasLiveClick(10));
        Assert.False(rig.Buffer.NewestIsConsumed);
    }

    [Fact]
    public void S_R_fires_the_defensive_skill()
    {
        var rig = new Rig();
        rig.Press(10, CommandKind.AttackRight, Direction.Back);

        Assert.True(rig.Sequence(10, out var result));
        Assert.Equal(BulwarkId, result.SkillId);
    }

    [Fact]
    public void A_sequence_skill_on_cooldown_leaves_its_presses_for_the_basic_attack()
    {
        var rig = new Rig();
        rig.StartCooldown(RiseId);
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);

        Assert.False(rig.Sequence(10, out var result));
        Assert.Equal(SkillPressOutcome.FallBack, result.Outcome);
        Assert.Equal(SkillRefusal.Cooldown, result.Refusal);
        Assert.True(rig.HasLiveClick(10));
    }

    [Fact]
    public void A_sequence_skill_short_of_mp_leaves_its_presses_for_the_basic_attack()
    {
        var rig = new Rig(maxMp: 14);
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);

        Assert.False(rig.Sequence(10, out var result));
        Assert.Equal(SkillPressOutcome.FallBack, result.Outcome);
        Assert.Equal(SkillRefusal.ShortMp, result.Refusal);
        Assert.True(rig.HasLiveClick(10));
    }

    [Theory]
    [InlineData(18)]
    [InlineData(30)]
    public void A_last_click_18_ticks_old_still_fires_and_19_does_not(int bufferWindow)
    {
        var fresh = new Rig(bufferWindow: bufferWindow);
        fresh.Press(10, CommandKind.AttackLeft, Direction.Back);
        Assert.True(fresh.Sequence(28, out _));

        var stale = new Rig(bufferWindow: bufferWindow);
        stale.Press(10, CommandKind.AttackLeft, Direction.Back);
        Assert.False(stale.Sequence(29, out _));
        Assert.True(stale.Buffer.Chain(29).Count == (bufferWindow >= 19 ? 1 : 0));
    }

    [Fact]
    public void The_skill_buffer_is_data()
    {
        var rig = new Rig(bufferWindow: 30, tuning: new SkillInputTuning { BufferTicks = 10 });
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);
        Assert.False(rig.Sequence(21, out _));
        Assert.True(rig.Sequence(20, out _));
    }

    [Fact]
    public void A_click_that_already_fell_back_cannot_fire_a_sequence()
    {
        var rig = new Rig();
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);
        rig.Buffer.ConsumeAll(c => c.Kind == CommandKind.AttackLeft);

        Assert.False(rig.Sequence(10, out _));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(12)]
    public void A_key_pressed_with_or_after_the_last_click_does_not_break_the_sequence(long keyTick)
    {
        var rig = new Rig();
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);
        rig.Key(keyTick, 9, Direction.Back);

        Assert.True(rig.Sequence(12, out var result));
        Assert.Equal(RiseId, result.SkillId);
        Assert.True(rig.HasLiveKey(12));
    }

    // Skill keys

    [Fact]
    public void Reading_a_key_changes_nothing_so_a_key_pressed_while_busy_fires_on_the_first_tick_a_skill_may_start()
    {
        var rig = new Rig();
        rig.Press(5, CommandKind.AttackLeft);
        rig.Key(5, 1);
        for (var t = 5; t < 23; t++) Assert.Equal(SkillPressOutcome.Fire, rig.ReadKey(t).Outcome);
        Assert.True(rig.HasLiveKey(22));
        Assert.True(rig.HasLiveClick(14));

        Assert.True(rig.KeyFire(23, out var result));
        Assert.Equal(LungeId, result.SkillId);
        Assert.False(rig.HasLiveKey(23));
    }

    [Fact]
    public void A_key_reads_its_skill_from_the_skillbar()
    {
        var rig = new Rig();
        var bar = new Skillbar(rig.Tree);
        Assert.Equal(SkillbarResult.Done, bar.Assign(7, LungeId));
        rig.Key(5, 8);

        Assert.Equal(SkillPressOutcome.None, rig.Input.ReadKey(rig.Buffer, 5, bar.SkillAt, rig.User, false, false).Outcome);
        rig.Key(6, 7);
        var result = rig.Input.ReadKey(rig.Buffer, 6, bar.SkillAt, rig.User, false, false);
        Assert.Equal(SkillPressOutcome.Fire, result.Outcome);
        Assert.Equal(LungeId, result.SkillId);
    }

    [Fact]
    public void A_newer_key_that_does_nothing_does_not_hide_an_older_key_that_fires()
    {
        var rig = new Rig();
        rig.Key(5, 1);
        rig.Key(6, 9);

        var result = rig.ReadKey(6);

        Assert.Equal(SkillPressOutcome.Fire, result.Outcome);
        Assert.Equal(LungeId, result.SkillId);
        Assert.Equal(5, result.Press.Tick);
        SkillInput.UseKey(rig.Buffer, result);
        Assert.Equal(SkillPressOutcome.None, rig.ReadKey(6).Outcome);
    }

    [Fact]
    public void A_newer_key_that_does_nothing_does_not_hide_an_older_key_that_falls_back()
    {
        var rig = new Rig();
        Assert.True(rig.User.TryStart(rig.Tree.TryResolve(LungeId, out var lunge) ? lunge : null, false, false, out _));
        rig.Key(5, 1);
        rig.Key(6, 9);

        var result = rig.ReadKey(6);

        Assert.Equal(SkillPressOutcome.FallBack, result.Outcome);
        Assert.Equal(5, result.FallbackClick.Tick);
    }

    [Fact]
    public void A_waiting_key_that_fires_beats_a_newer_key_that_falls_back_and_the_fallback_waits_for_it()
    {
        var rig = new Rig();
        rig.StartCooldown(LungeId);
        rig.Key(5, 2);
        rig.Key(7, 1);

        var result = rig.ReadKey(8);

        Assert.Equal(SkillPressOutcome.Fire, result.Outcome);
        Assert.Equal(RiseId, result.SkillId);
        Assert.Equal(5, result.Press.Tick);
        Assert.True(rig.KeyFire(9, out _));
        var after = rig.ReadKey(9);
        Assert.Equal(SkillPressOutcome.FallBack, after.Outcome);
        Assert.Equal(7, after.FallbackClick.Tick);
    }

    [Fact]
    public void Of_several_keys_that_fall_back_the_newest_decides()
    {
        var rig = new Rig();
        rig.StartCooldown(LungeId);
        rig.StartCooldown(RiseId);
        rig.Key(5, 1);
        rig.Key(6, 9);
        rig.Key(7, 2);

        var result = rig.ReadKey(8);

        Assert.Equal(SkillPressOutcome.FallBack, result.Outcome);
        Assert.Equal(RiseId, result.SkillId);
        SkillInput.UseKey(rig.Buffer, result);
        Assert.False(rig.HasLiveKey(8));
    }

    [Fact]
    public void With_only_keys_that_do_nothing_the_newest_one_is_reported()
    {
        var rig = new Rig();
        rig.Key(5, 9);
        rig.Key(6, 8);

        var result = rig.ReadKey(6);

        Assert.Equal(SkillPressOutcome.None, result.Outcome);
        Assert.Equal(8, result.Press.Slot);
        Assert.Equal(6, result.Press.Tick);
    }

    [Fact]
    public void A_newer_ground_skill_key_in_the_air_does_not_hide_an_older_air_skill_key_and_still_fires_on_landing()
    {
        var rig = new Rig();
        rig.Key(5, 4);
        rig.Key(6, 1);

        Assert.True(rig.KeyFire(6, out var air, airborne: true));
        Assert.Equal(AirCutId, air.SkillId);
        Assert.True(rig.KeyFire(8, out var ground));
        Assert.Equal(LungeId, ground.SkillId);
    }

    [Fact]
    public void Dropping_keys_uses_up_every_key_press_and_leaves_the_clicks()
    {
        var rig = new Rig();
        rig.Key(5, 1);
        rig.Press(6, CommandKind.AttackLeft);
        rig.Key(7, 2);
        SkillInput.DropKeys(rig.Buffer);

        Assert.False(rig.HasLiveKey(7));
        Assert.Equal(SkillPressOutcome.None, rig.ReadKey(7).Outcome);
        Assert.True(rig.HasLiveClick(7));
    }

    [Fact]
    public void A_key_press_fires_its_slots_skill_and_uses_up_the_clicks_up_to_now()
    {
        var rig = new Rig();
        rig.Press(5, CommandKind.AttackLeft);
        rig.Key(5, 1);

        Assert.True(rig.KeyFire(5, out var result));
        Assert.Equal(SkillPressOutcome.Fire, result.Outcome);
        Assert.Equal(LungeId, result.SkillId);
        Assert.Equal(LungeId, result.Skill!.Id);
        Assert.False(rig.HasLiveKey(5));
        Assert.False(rig.HasLiveClick(5));
        Assert.False(rig.KeyFire(6, out _));
    }

    [Fact]
    public void The_newest_key_press_decides_and_firing_uses_up_older_ones()
    {
        var rig = new Rig();
        rig.Key(5, 1);
        rig.Key(7, 2);

        Assert.True(rig.KeyFire(8, out var result));
        Assert.Equal(RiseId, result.SkillId);
        Assert.False(rig.HasLiveKey(8));
    }

    [Fact]
    public void A_key_on_cooldown_falls_back_to_an_lmb_click_from_its_tick()
    {
        var rig = new Rig();
        rig.StartCooldown(LungeId);
        rig.Key(5, 1, Direction.Right);

        Assert.False(rig.KeyFire(8, out var result));
        Assert.Equal(SkillPressOutcome.FallBack, result.Outcome);
        Assert.Equal(SkillRefusal.Cooldown, result.Refusal);
        Assert.Equal(new InputCommand(5, CommandKind.AttackLeft, Direction.Right, 0, 0.5f), result.FallbackClick);
        Assert.False(rig.HasLiveKey(8));
    }

    [Fact]
    public void A_key_short_of_mp_falls_back_to_an_lmb_click()
    {
        var rig = new Rig(maxMp: 19);
        rig.Key(5, 1);

        Assert.False(rig.KeyFire(5, out var result));
        Assert.Equal(SkillPressOutcome.FallBack, result.Outcome);
        Assert.Equal(SkillRefusal.ShortMp, result.Refusal);
        Assert.Equal(CommandKind.AttackLeft, result.FallbackClick.Kind);
    }

    [Fact]
    public void A_key_for_an_empty_slot_does_nothing()
    {
        var rig = new Rig();
        rig.Key(5, 9);

        Assert.False(rig.KeyFire(5, out var result));
        Assert.Equal(SkillPressOutcome.None, result.Outcome);
        Assert.Null(result.SkillId);
        Assert.True(rig.HasLiveKey(5));
    }

    [Fact]
    public void A_key_for_a_skill_not_learned_does_nothing()
    {
        var rig = new Rig(learnAll: false);
        rig.Key(5, 1);

        Assert.False(rig.KeyFire(5, out var result));
        Assert.Equal(SkillPressOutcome.None, result.Outcome);
        Assert.Equal(SkillRefusal.NotLearned, result.Refusal);
        Assert.True(rig.HasLiveKey(5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_ground_skill_key_in_the_air_does_nothing_on_cooldown_or_not(bool onCooldown)
    {
        var rig = new Rig();
        if (onCooldown) rig.StartCooldown(LungeId);
        rig.Key(5, 1);

        Assert.False(rig.KeyFire(5, out var result, airborne: true));
        Assert.Equal(SkillPressOutcome.None, result.Outcome);
        Assert.True(rig.HasLiveKey(5));
    }

    [Fact]
    public void An_air_skill_key_fires_in_the_air()
    {
        var rig = new Rig();
        rig.Key(5, 4);
        Assert.True(rig.KeyFire(5, out var result, airborne: true));
        Assert.Equal(AirCutId, result.SkillId);
    }

    [Theory]
    [InlineData(Direction.Left, true)]
    [InlineData(Direction.Right, true)]
    [InlineData(Direction.None, false)]
    [InlineData(Direction.Forward, false)]
    [InlineData(Direction.Back, false)]
    public void The_side_swing_key_fires_toward_the_held_side_and_without_a_or_d_does_nothing(Direction held, bool fires)
    {
        var rig = new Rig();
        rig.Key(5, 3, held);

        Assert.Equal(fires, rig.KeyFire(5, out var result));
        Assert.Equal(fires ? SkillPressOutcome.Fire : SkillPressOutcome.None, result.Outcome);
        Assert.Equal(held, result.Press.Direction);
        Assert.Equal(!fires, rig.HasLiveKey(5));
    }

    [Fact]
    public void The_side_swing_key_with_no_side_does_nothing_also_on_cooldown()
    {
        var rig = new Rig();
        rig.StartCooldown(SideSwingId);
        rig.Key(5, 3);

        Assert.False(rig.KeyFire(5, out var result));
        Assert.Equal(SkillPressOutcome.None, result.Outcome);
        Assert.True(rig.HasLiveKey(5));
    }

    [Theory]
    [InlineData(Direction.None)]
    [InlineData(Direction.Back)]
    [InlineData(Direction.Left)]
    public void A_key_fired_long_press_with_a_forward_step_needs_no_held_direction(Direction held)
    {
        var charge = S(Plain("warrior.charge", 4, 6, 14, 300, 10, Hit(4, 9, 10)) with
        {
            Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("W+L"), LongPress = true,
        });
        var input = new SkillInput([charge], id => id == charge.Id ? charge.Resolve(1) : null, new SkillInputTuning());
        var buffer = new InputBuffer(18);
        buffer.Add(new InputCommand(5, CommandKind.Skill, held, 1));

        var result = input.ReadKey(buffer, 5, _ => charge.Id, new SkillUser(new MpTuning()), false, false);
        Assert.Equal(SkillPressOutcome.Fire, result.Outcome);
        Assert.Equal(charge.Id, result.SkillId);
    }

    [Theory]
    [InlineData(18)]
    [InlineData(30)]
    public void A_key_press_older_than_18_ticks_is_gone(int bufferWindow)
    {
        var fresh = new Rig(bufferWindow: bufferWindow);
        fresh.Key(10, 1);
        Assert.True(fresh.KeyFire(28, out _));

        var stale = new Rig(bufferWindow: bufferWindow);
        stale.Key(10, 1);
        Assert.False(stale.KeyFire(29, out var result));
        Assert.Null(result.SkillId);
        Assert.Equal(default, result.Press);
    }

    // Long presses

    [Theory]
    [InlineData(Direction.Left)]
    [InlineData(Direction.Right)]
    public void A_long_press_step_reports_its_candidate_on_the_press_and_does_not_fire_on_a_tap(Direction side)
    {
        var rig = new Rig();
        rig.Press(10, CommandKind.AttackLeft, side);

        Assert.False(rig.Sequence(10, out var result));
        Assert.Equal(SkillPressOutcome.None, result.Outcome);
        Assert.True(rig.HasLiveClick(10));

        Assert.True(rig.Input.TryFindLongPress(rig.Buffer.Chain(10), airborne: false, out var candidate));
        Assert.Equal(SideSwingId, candidate.SkillId);
        Assert.Equal(side, candidate.Press.Direction);
        Assert.Equal(10, candidate.Press.Tick);
        Assert.True(rig.HasLiveClick(10));
    }

    [Theory]
    [InlineData(Direction.None)]
    [InlineData(Direction.Forward)]
    [InlineData(Direction.Back)]
    public void A_press_without_a_or_d_has_no_long_press_candidate(Direction held)
    {
        var rig = new Rig();
        Assert.False(rig.Input.TryFindLongPress([new InputCommand(10, CommandKind.AttackLeft, held)], false, out _));
    }

    [Fact]
    public void No_long_press_candidate_for_an_rmb_press_in_the_air_or_when_not_learned()
    {
        var rig = new Rig();
        Assert.False(rig.Input.TryFindLongPress([new InputCommand(10, CommandKind.AttackRight, Direction.Left)], false, out _));
        Assert.False(rig.Input.TryFindLongPress([new InputCommand(10, CommandKind.AttackLeft, Direction.Left)], true, out _));

        var unlearned = new SkillInput(Skills, id => id == SideSwingId ? null : S(Rise).Resolve(1), new SkillInputTuning());
        Assert.False(unlearned.TryFindLongPress([new InputCommand(10, CommandKind.AttackLeft, Direction.Left)], false, out _));
    }

    [Theory]
    [InlineData(Direction.Left)]
    [InlineData(Direction.Right)]
    public void The_buffer_lookup_finds_the_candidate_only_for_the_click_its_chain_ends_with(Direction side)
    {
        var rig = new Rig();
        var click = new InputCommand(10, CommandKind.AttackLeft, side, 0, 0.5f);
        rig.Buffer.Add(click);

        Assert.True(rig.Input.TryFindLongPress(rig.Buffer, 10, click, airborne: false, out var candidate));
        Assert.Equal((SideSwingId, click), (candidate.SkillId, candidate.Press));
        Assert.False(rig.Input.TryFindLongPress(rig.Buffer, 10, click, airborne: true, out _));

        // A newer click ends the chain: the older one is no longer the press an action just started from.
        rig.Press(11, CommandKind.AttackLeft, side);
        Assert.False(rig.Input.TryFindLongPress(rig.Buffer, 11, click, airborne: false, out _));
    }

    [Fact]
    public void The_buffer_lookup_allocates_nothing_for_a_click_that_ends_no_long_press()
    {
        var rig = new Rig();
        var click = new InputCommand(10, CommandKind.AttackLeft, Direction.None);
        rig.Buffer.Add(click);
        Assert.False(rig.Input.TryFindLongPress(rig.Buffer, 10, click, false, out _));

        Assert.Equal(0, Allocations.PerRun(() => rig.Input.TryFindLongPress(rig.Buffer, 10, click, false, out _)));
    }

    [Fact]
    public void Matching_a_mirrored_long_press_allocates_nothing()
    {
        var rig = new Rig();
        IReadOnlyList<InputCommand> chain = [new InputCommand(10, CommandKind.AttackLeft, Direction.Right)];
        Assert.True(rig.Input.TryFindLongPress(chain, false, out _));

        Assert.Equal(0, Allocations.PerRun(() => rig.Input.TryFindLongPress(chain, false, out _)));
    }

    [Fact]
    public void The_threshold_check_fires_only_when_the_skill_can_and_never_falls_back()
    {
        var rig = new Rig();
        var candidate = new LongPressCandidate(SideSwingId, new InputCommand(10, CommandKind.AttackLeft, Direction.Left));

        var ready = rig.Input.ReadLongPress(candidate, rig.User, airborne: false, wrathFull: false);
        Assert.Equal(SkillPressOutcome.Fire, ready.Outcome);
        Assert.Equal(SideSwingId, ready.Skill!.Id);
        Assert.Equal(candidate.Press, ready.Press);

        rig.StartCooldown(SideSwingId);
        var cooling = rig.Input.ReadLongPress(candidate, rig.User, false, false);
        Assert.Equal((SkillPressOutcome.None, SkillRefusal.Cooldown), (cooling.Outcome, cooling.Refusal));

        var poor = new Rig(maxMp: 10);
        var shortMp = poor.Input.ReadLongPress(candidate, poor.User, false, false);
        Assert.Equal((SkillPressOutcome.None, SkillRefusal.ShortMp), (shortMp.Outcome, shortMp.Refusal));
    }

    [Fact]
    public void A_movement_skill_candidate_needs_it_learned_and_on_the_ground()
    {
        var rig = new Rig();
        var press = new InputCommand(10, CommandKind.Dodge, Direction.Forward);
        Assert.True(rig.Input.TryLongPressFor(LungeId, press, airborne: false, out var candidate));
        Assert.Equal((LungeId, press), (candidate.SkillId, candidate.Press));
        Assert.False(rig.Input.TryLongPressFor(LungeId, press, airborne: true, out _));

        var unlearned = new Rig(learnAll: false);
        Assert.False(unlearned.Input.TryLongPressFor(LungeId, press, false, out _));
    }

    [Theory]
    [InlineData(Direction.Left, Direction.Left)]
    [InlineData(Direction.Right, Direction.Right)]
    [InlineData(Direction.None, Direction.None)]
    [InlineData(Direction.Forward, Direction.None)]
    public void The_side_of_a_side_long_press_is_the_a_or_d_held(Direction held, Direction side)
    {
        Assert.Equal(side, SkillInput.SideOf(SideSwing, held));
        Assert.Equal(Direction.None, SkillInput.SideOf(S(Lunge), held));
    }

    // Same skill both ways

    [Fact]
    public void The_sequence_and_the_key_fire_the_same_resolved_skill_at_its_current_rank()
    {
        var rig = new Rig();
        rig.Press(10, CommandKind.AttackLeft, Direction.Back);
        Assert.True(rig.Sequence(10, out var bySequence));
        rig.Key(11, 2);
        Assert.True(rig.KeyFire(11, out var byKey));
        Assert.Same(bySequence.Skill, byKey.Skill);

        Assert.Equal(SkillTreeResult.Done, rig.Tree.RankUp(RiseId, 20, 19));
        rig.Press(20, CommandKind.AttackLeft, Direction.Back);
        Assert.True(rig.Sequence(20, out var rankedSequence));
        rig.Key(21, 2);
        Assert.True(rig.KeyFire(21, out var rankedKey));
        Assert.Equal(2, rankedSequence.Skill!.Rank);
        Assert.Same(rankedSequence.Skill, rankedKey.Skill);
    }

    // Refused data

    [Fact]
    public void Two_skills_with_the_same_sequence_are_refused_and_the_first_keeps_it()
    {
        var copy = S(Lunge) with { Id = "warrior.copy", Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("S+L") };
        var input = new SkillInput([S(Rise), copy], id => id == "warrior.copy" ? copy.Resolve(1) : S(Rise).Resolve(1), new SkillInputTuning());

        var problem = Assert.Single(input.Problems);
        Assert.Contains("warrior.copy", problem);
        var buffer = new InputBuffer(18);
        buffer.Add(new InputCommand(10, CommandKind.AttackLeft, Direction.Back));
        Assert.True(input.TryFireSequence(buffer, 10, new SkillUser(new MpTuning()), false, false, out var result));
        Assert.Equal(RiseId, result.SkillId);
    }

    [Fact]
    public void A_tap_sequence_on_the_other_side_of_a_long_press_step_is_refused()
    {
        var tap = S(Lunge) with { Id = "warrior.tap", Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("D+L") };
        var input = new SkillInput([SideSwing, tap], _ => null, new SkillInputTuning());
        Assert.Contains("warrior.tap", Assert.Single(input.Problems));

        var reversed = new SkillInput([tap, SideSwing], _ => null, new SkillInputTuning());
        Assert.Contains(SideSwingId, Assert.Single(reversed.Problems));
    }

    [Fact]
    public void The_same_skill_listed_twice_is_reported_once()
    {
        var input = new SkillInput([S(Rise), S(Rise), S(Lunge)], _ => null, new SkillInputTuning());
        Assert.Contains(RiseId, Assert.Single(input.Problems));
    }

    // Tuning

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(121)]
    public void A_bad_buffer_falls_back_to_18_with_one_line(int ticks)
    {
        var tuning = new SkillInputTuning { BufferTicks = ticks }.Sanitized(out var problems);
        Assert.Equal(18, tuning.BufferTicks);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(120)]
    public void Edge_buffers_are_kept(int ticks)
    {
        Assert.Equal(ticks, new SkillInputTuning { BufferTicks = ticks }.Sanitized(out var problems).BufferTicks);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(121)]
    public void A_bad_long_press_threshold_falls_back_to_18_with_one_line(int ticks)
    {
        var tuning = new SkillInputTuning { LongPressTicks = ticks }.Sanitized(out var problems);
        Assert.Equal(18, tuning.LongPressTicks);
        Assert.Equal(18, tuning.BufferTicks);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(120)]
    public void Edge_long_press_thresholds_are_kept(int ticks)
    {
        Assert.Equal(ticks, new SkillInputTuning { LongPressTicks = ticks }.Sanitized(out var problems).LongPressTicks);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_bad_buffer_and_threshold_give_two_lines()
    {
        var tuning = new SkillInputTuning { BufferTicks = 0, LongPressTicks = 0 }.Sanitized(out var problems);
        Assert.Equal((18, 18), (tuning.BufferTicks, tuning.LongPressTicks));
        Assert.Equal(2, problems.Count);
    }

    // The shipped L1's timing: a skill may cancel it on ticks 9 to 23. The default dodge lasts 24 ticks.
    private static readonly Ashgate.Combat.Attacks.AttackData CheckL1 = new()
    {
        Id = "L1", StartupTicks = 6, ActiveTicks = 3, RecoveryTicks = 15, CancelWindow = new(9, 23),
        CancelledBy = Ashgate.Combat.Attacks.AttackCancels.Dodge | Ashgate.Combat.Attacks.AttackCancels.Skill,
    };

    [Theory]
    [InlineData(18)]
    [InlineData(10)]
    [InlineData(24)]
    public void A_long_press_whose_threshold_tick_l1_and_the_dodge_allow_is_kept(int ticks)
    {
        var tuning = new SkillInputTuning { LongPressTicks = ticks }.Checked(CheckL1, new Ashgate.Combat.Movement.DodgeTuning(), out var problems);
        Assert.Equal(ticks, tuning.LongPressTicks);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(3)]
    [InlineData(25)]
    public void A_long_press_outside_l1s_skill_cancel_window_loads_as_the_default_with_one_line(int ticks)
    {
        var tuning = new SkillInputTuning { LongPressTicks = ticks, BufferTicks = 12 }.Checked(CheckL1, new Ashgate.Combat.Movement.DodgeTuning(), out var problems);
        Assert.Equal(18, tuning.LongPressTicks);
        Assert.Equal(12, tuning.BufferTicks);
        var line = Assert.Single(problems);
        Assert.Contains("L1", line);
    }

    [Fact]
    public void A_long_press_at_or_past_the_dodges_length_loads_as_the_default_with_one_line()
    {
        var shortDodge = new Ashgate.Combat.Movement.DodgeTuning { RecoveryTicks = 5 };
        Assert.Equal(20, shortDodge.TotalTicks);
        Assert.Equal(20, new SkillInputTuning { LongPressTicks = 20 }.Checked(CheckL1, shortDodge, out var fine).LongPressTicks);
        Assert.Empty(fine);

        var tuning = new SkillInputTuning { LongPressTicks = 21 }.Checked(CheckL1, shortDodge, out var problems);
        Assert.Equal(18, tuning.LongPressTicks);
        Assert.Contains("dodge", Assert.Single(problems));
    }

    [Fact]
    public void An_l1_no_skill_may_cancel_refuses_every_long_press()
    {
        var noSkill = CheckL1 with { CancelledBy = Ashgate.Combat.Attacks.AttackCancels.Dodge };
        new SkillInputTuning().Checked(noSkill, new Ashgate.Combat.Movement.DodgeTuning(), out var problems);
        Assert.Single(problems);
    }

    [Fact]
    public void When_the_default_fails_too_a_second_line_says_long_presses_cant_cut_l1_short()
    {
        var shortWindow = CheckL1 with { CancelWindow = new(9, 15) };
        var tuning = new SkillInputTuning { LongPressTicks = 20 }.Checked(shortWindow, new Ashgate.Combat.Movement.DodgeTuning(), out var problems);
        Assert.Equal(18, tuning.LongPressTicks);
        Assert.Equal(2, problems.Count);
        Assert.Contains("default", problems[1]);
        Assert.Contains("long presses can't cut L1 short", problems[1]);
        Assert.DoesNotContain("dodge", problems[1]);

        var tuning2 = new SkillInputTuning().Checked(shortWindow, new Ashgate.Combat.Movement.DodgeTuning(), out var defaultOnly);
        Assert.Equal(18, tuning2.LongPressTicks);
        var line = Assert.Single(defaultOnly);
        Assert.Contains("long presses can't cut L1 short", line);
        Assert.DoesNotContain("using", line);
    }

    [Fact]
    public void The_cant_cut_line_names_only_what_fails()
    {
        var shortDodge = new Ashgate.Combat.Movement.DodgeTuning { RecoveryTicks = 2 };
        Assert.Equal(17, shortDodge.TotalTicks);
        new SkillInputTuning().Checked(CheckL1, shortDodge, out var dodgeOnly);
        var line = Assert.Single(dodgeOnly);
        Assert.Contains("long presses can't cut the dodge short", line);
        Assert.DoesNotContain("L1", line);

        var both = CheckL1 with { CancelWindow = new(9, 15) };
        new SkillInputTuning().Checked(both, shortDodge, out var bothFail);
        Assert.Contains("long presses can't cut L1 or the dodge short", Assert.Single(bothFail));
    }

    [Fact]
    public void The_check_sanitizes_first()
    {
        var tuning = new SkillInputTuning { LongPressTicks = 0 }.Checked(CheckL1, new Ashgate.Combat.Movement.DodgeTuning(), out var problems);
        Assert.Equal(18, tuning.LongPressTicks);
        Assert.Single(problems);
    }

    [Fact]
    public void The_input_sanitizes_its_tuning()
    {
        var input = new SkillInput(Skills, _ => null, new SkillInputTuning { BufferTicks = 0 });
        Assert.Equal(18, input.Tuning.BufferTicks);
        Assert.Single(input.Problems);
    }
}
