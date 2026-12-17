using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Attacks;

namespace Ashgate.Combat.Tests.Movement;

/// <summary>
/// The movement skill (the shield charge) in the motor: from a key it goes along the camera's forward, from a long dodge
/// along the dodge from its recovery (the dodge itself unchanged), and a halt (a target that doesn't move) stops it and skips to its recovery.
/// </summary>
public class MovementSkillMotorTests
{
    private const string ChargeId = "warrior.charge";
    private const int Slot = 3;
    private const float Quarter = MathF.PI / 2f;

    private static readonly Vector2 W = new(0, 1);
    private static readonly Vector2 A = new(-1, 0);

    /// <summary>28 ticks, 5 m along the facing over ticks 0-19 with super armor, no turning or run input; cooldown 30.</summary>
    private static SkillData Charge(SkillRole role = SkillRole.Movement, TickWindow? superArmor = null, bool keepsArmor = true) => new SkillData
    {
        Id = ChargeId, Role = role, StartsOn = SkillStart.Ground, MpCost = 10, CooldownTicks = 30,
        Frames = new AttackData
        {
            StartupTicks = 2, ActiveTicks = 18, RecoveryTicks = 8, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None,
            CancelledBy = AttackCancels.None, LungeDistance = 0f, MoveSpeedFactor = 0f, TurnSpeedFactor = 0f, Damage = 0,
        },
        Moves = [new SkillMove { Ticks = new(0, 19), Distance = 5f }],
        SuperArmorWindow = superArmor ?? new(0, 19),
        KeepsSuperArmorWhenHalted = keepsArmor,
    }.Sanitized(out _);

    private sealed class Rig
    {
        public Rig(SkillRole role = SkillRole.Movement, TickWindow? superArmor = null, bool keepsArmor = true, bool learned = true)
        {
            var data = Charge(role, superArmor, keepsArmor);
            var resolved = data.Resolve(1);
            User = new SkillUser(new MpTuning { MaxMp = 100, RegenPerSecond = 0 });
            Sim = new AttackSim(AttackSim.Chain(), skills: buffer => new BufferedSkillActions(buffer,
                new SkillInput([data], id => id == ChargeId ? resolved : null, new SkillInputTuning()),
                User, slot => slot == Slot ? ChargeId : null, movementSkillId: learned ? ChargeId : null));
        }

        public SkillUser User { get; }

        public AttackSim Sim { get; }

        public CharacterMotor Motor => Sim.Motor;

        public Vector2 Ground => new(Motor.Velocity.X, Motor.Velocity.Z);
    }

    private static Vector2 Forward(float yaw) => MoveMath.ToWorld(new Vector2(0, 1), yaw);

    private static void AssertAlong(Vector2 expected, Vector2 velocity)
    {
        Assert.True(velocity.Length() > 1f, $"moving: {velocity}");
        Assert.True(Vector2.Dot(Vector2.Normalize(velocity), expected) > 0.9999f, $"{velocity} goes along {expected}");
    }

    [Fact]
    public void A_key_fired_movement_skill_with_no_direction_goes_along_the_camera_forward()
    {
        var r = new Rig();
        Assert.Equal(0f, r.Motor.Yaw);

        r.Sim.Key(Slot, Vector2.Zero, Quarter);

        Assert.Equal([(r.Sim.Now, ChargeId)], r.Sim.SkillStarts());
        Assert.Equal(MoveMath.WrapAngle(Quarter), r.Motor.Yaw, 4);
        AssertAlong(Forward(Quarter), r.Ground);
        for (var i = 0; i < 10; i++) r.Sim.Tick(Vector2.Zero, 0f);
        // Turning the camera away during the charge doesn't steer it.
        AssertAlong(Forward(Quarter), r.Ground);
    }

    [Fact]
    public void The_same_skill_as_a_normal_skill_keeps_the_facing_with_no_direction()
    {
        var r = new Rig(SkillRole.Normal);

        r.Sim.Key(Slot, Vector2.Zero, Quarter);

        Assert.Equal([(r.Sim.Now, ChargeId)], r.Sim.SkillStarts());
        Assert.Equal(0f, r.Motor.Yaw);
        AssertAlong(Forward(0f), r.Ground);
    }

    [Fact]
    public void A_key_fired_movement_skill_with_A_held_goes_along_the_camera_forward_not_left()
    {
        var r = new Rig();

        r.Sim.Key(Slot, A, Quarter);
        for (var i = 0; i < 10; i++) r.Sim.Tick(A, Quarter);

        Assert.Equal([(r.Sim.Now - 10, ChargeId)], r.Sim.SkillStarts());
        AssertAlong(Forward(Quarter), r.Ground);
    }

    [Fact]
    public void From_a_long_dodge_the_movement_skill_goes_along_the_dodge_though_the_camera_turned()
    {
        var r = new Rig();
        r.Sim.HoldDodge = true;
        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = r.Sim.Now;
        while (r.Sim.Now < dodge + 17) r.Sim.Tick(W, Quarter);

        Assert.Equal([(dodge + 17, ChargeId)], r.Sim.SkillStarts());
        Assert.Equal(0f, r.Motor.Yaw, 4);
        AssertAlong(Forward(0f), r.Ground);
    }

    [Fact]
    public void A_halt_stops_the_movement_and_skips_to_the_recovery_and_the_next_use_moves_again()
    {
        var r = new Rig();
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        var start = r.Sim.Now;
        for (var i = 0; i < 5; i++) r.Sim.Tick(Vector2.Zero, 0f);
        AssertAlong(Forward(0f), r.Ground);

        r.Motor.HaltSkillMoves();

        Assert.True(r.Motor.SkillMovesHalted);
        Assert.Equal(Vector2.Zero, r.Ground);
        var z = r.Sim.Position.Z;
        // The next tick is the first of its 8 recovery ticks: no movement, and the super armor it was halted in holds.
        for (var i = 0; i < 8; i++)
        {
            r.Sim.Tick(W, 0f);
            Assert.Equal(AttackPhase.Recovery, r.Motor.Chain.Phase);
            Assert.True(r.Motor.HasSuperArmor);
            Assert.Equal(30, r.Motor.SuperArmorResistance);
            Assert.Equal(MotorEvents.None, r.Motor.TakeHit(HitOutcome.Hit, new Vector2(0, -1), new HitReaction(6, 0.5f, 8), 1f / 60f));
            Assert.Equal(MotorState.Attacking, r.Motor.State);
            Assert.Equal(Vector2.Zero, r.Ground);
            Assert.Equal(ChargeId, r.Motor.Chain.Skill?.Id);
        }
        Assert.Equal(z, r.Sim.Position.Z);

        r.Sim.Tick(Vector2.Zero, 0f);
        Assert.Equal(start + 14, r.Sim.Now);
        Assert.Null(r.Motor.Chain.Skill);
        Assert.False(r.Motor.SkillMovesHalted);
        Assert.False(r.Motor.HasSuperArmor);
        // Once the cooldown is over, the next use moves again.
        while (r.Sim.Now < start + 30) r.Sim.Tick(Vector2.Zero, 0f);
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        Assert.Equal(2, r.Sim.SkillStarts().Count);
        AssertAlong(Forward(0f), r.Ground);
    }

    [Fact]
    public void A_halt_of_a_skill_without_the_keep_flag_drops_its_super_armor()
    {
        var r = new Rig(keepsArmor: false);
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        for (var i = 0; i < 5; i++) r.Sim.Tick(Vector2.Zero, 0f);
        Assert.True(r.Motor.HasSuperArmor);

        r.Motor.HaltSkillMoves();

        r.Sim.Tick(Vector2.Zero, 0f);
        Assert.Equal(AttackPhase.Recovery, r.Motor.Chain.Phase);
        Assert.False(r.Motor.HasSuperArmor);
    }

    [Fact]
    public void A_halt_after_the_super_armor_window_keeps_no_super_armor()
    {
        var r = new Rig(superArmor: new TickWindow(0, 3));
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        for (var i = 0; i < 5; i++) r.Sim.Tick(Vector2.Zero, 0f);
        Assert.False(r.Motor.HasSuperArmor);

        r.Motor.HaltSkillMoves();

        Assert.True(r.Motor.SkillMovesHalted);
        r.Sim.Tick(Vector2.Zero, 0f);
        Assert.Equal(AttackPhase.Recovery, r.Motor.Chain.Phase);
        Assert.False(r.Motor.HasSuperArmor);
    }

    [Fact]
    public void A_long_dodge_stands_still_in_its_recovery_then_the_movement_skill_starts_on_the_threshold()
    {
        var r = new Rig();
        r.Sim.HoldDodge = true;
        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = r.Sim.Now;
        while (r.Sim.Now < dodge + 3) r.Sim.Tick(W, 0f);
        while (r.Sim.Now < dodge + 14)
        {
            r.Sim.Tick(W, 0f);
            Assert.True(r.Ground.Length() > 1f, $"tick {r.Sim.Now - dodge} of the dodge: {r.Ground}");
        }
        // The dodge's recovery (ticks 15 and 16) stands still until the threshold, as without the skill.
        while (r.Sim.Now < dodge + 16)
        {
            r.Sim.Tick(W, 0f);
            Assert.Equal(Vector2.Zero, r.Ground);
        }
        r.Sim.Tick(W, 0f);
        Assert.Equal([(dodge + 17, ChargeId)], r.Sim.SkillStarts());
        Assert.Equal(15f, r.Ground.Length(), 3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    public void A_forward_dodge_with_the_skill_learned_and_ready_moves_exactly_as_without_it(int heldTicks)
    {
        List<Vector3> Path(bool learned)
        {
            var r = new Rig(learned: learned);
            var path = new List<Vector3>();
            r.Sim.HoldDodge = true;
            r.Sim.Tick(W, 0f, CommandKind.Dodge);
            var dodge = r.Sim.Now;
            while (r.Sim.Now < dodge + 30)
            {
                r.Sim.HoldDodge = r.Sim.Now < dodge + heldTicks;
                r.Sim.Tick(W, 0f);
                path.Add(r.Sim.Position);
            }
            Assert.Empty(r.Sim.SkillStarts());
            return path;
        }

        Assert.Equal(Path(learned: false), Path(learned: true));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(16)]
    public void A_long_dodge_released_before_the_threshold_covers_exactly_the_dodge_distance(int heldTicks)
    {
        var r = new Rig();
        r.Sim.HoldDodge = true;
        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = r.Sim.Now;
        var from = r.Sim.Position;
        while (r.Motor.State == MotorState.Dodging && r.Sim.Now < dodge + 40)
        {
            r.Sim.HoldDodge = r.Sim.Now < dodge + heldTicks;
            r.Sim.Tick(W, 0f);
        }

        Assert.Empty(r.Sim.SkillStarts());
        Assert.NotEqual(MotorState.Dodging, r.Motor.State);
        // The tick the dodge ended already walks with W held: measure up to the tick before.
        var walked = new Vector2(r.Motor.Velocity.X, r.Motor.Velocity.Z).Length() / 60f;
        Assert.Equal(new DodgeTuning().Distance, Vector3.Distance(from, r.Sim.Position) - walked, 3);
    }

    [Fact]
    public void A_movement_skill_fired_from_a_run_carries_no_momentum()
    {
        var r = new Rig();
        for (var i = 0; i < 30; i++) r.Sim.Tick(A, 0f);
        Assert.True(r.Ground.Length() > 1f);

        r.Sim.Key(Slot, Vector2.Zero, 0f);

        // 5 m over 20 ticks is 15 m/s, straight along the facing.
        Assert.Equal(15f, r.Ground.Length(), 3);
        AssertAlong(Forward(0f), r.Ground);
    }

    [Fact]
    public void A_long_dodge_with_the_movement_skill_on_cooldown_stops_for_its_recovery_as_before()
    {
        var r = new Rig();
        r.User.Cooldowns.Start(ChargeId, 100);
        r.Sim.HoldDodge = true;
        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = r.Sim.Now;
        while (r.Sim.Now < dodge + 15) r.Sim.Tick(W, 0f);

        Assert.Equal(DodgePhase.Recovery, r.Motor.DodgePhase);
        Assert.Equal(Vector2.Zero, r.Ground);
        Assert.Empty(r.Sim.SkillStarts());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_long_dodge_refused_for_cooldown_or_mp_counts_one_spent_press_on_the_threshold_and_the_dodge_goes_on(bool cooldown)
    {
        var r = new Rig();
        if (cooldown) r.User.Cooldowns.Start(ChargeId, 100);
        else r.User.Mp.Set(0);
        r.Sim.HoldDodge = true;
        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = r.Sim.Now;
        var spent = new List<(long Tick, int Count)>();
        while (r.Sim.Now < dodge + 30)
        {
            r.Sim.Tick(W, 0f);
            spent.Add((r.Sim.Now, r.Sim.Skills!.SpentPresses));
        }
        Assert.Equal(dodge + 17, spent.First(x => x.Count > 0).Tick);
        Assert.Equal(1, spent[^1].Count);
        Assert.Equal(ChargeId, r.Sim.Skills!.LastSpentSkillId);
        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void Unlearned_a_long_dodge_counts_no_spent_press()
    {
        var r = new Rig(learned: false);
        r.User.Mp.Set(0);
        r.Sim.HoldDodge = true;
        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = r.Sim.Now;
        while (r.Sim.Now < dodge + 30) r.Sim.Tick(W, 0f);
        Assert.Equal(0, r.Sim.Skills!.SpentPresses);
    }

    [Fact]
    public void Holstered_a_long_dodge_stays_a_dodge_with_no_spent_press_and_the_weapons_stowed()
    {
        var r = new Rig();
        r.Sim.Tick(CommandKind.Holster);
        Assert.True(r.Motor.Holstered);
        var mp = r.User.Mp.Current;
        r.Sim.HoldDodge = true;
        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = r.Sim.Now;
        while (r.Sim.Now < dodge + 30) r.Sim.Tick(W, 0f);
        Assert.Empty(r.Sim.SkillStarts());
        Assert.True(r.Motor.Holstered);
        Assert.Equal(mp, r.User.Mp.Current);
        Assert.Equal(0, r.Sim.Skills!.SpentPresses);
    }

    [Fact]
    public void A_halt_outside_a_skill_does_nothing()
    {
        var r = new Rig();
        r.Sim.Tick(W, 0f);
        r.Sim.Tick(W, 0f, CommandKind.AttackLeft);
        Assert.Equal(MotorState.Attacking, r.Motor.State);
        var before = r.Motor.Velocity;

        r.Motor.HaltSkillMoves();

        Assert.False(r.Motor.SkillMovesHalted);
        Assert.Equal(before, r.Motor.Velocity);
    }
}
