using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Tests.Attacks;
using Ashgate.Combat.Timing;

namespace Ashgate.Combat.Tests.Timing;

public class HitStopTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    public void A_hit_stop_holds_the_clock_for_exactly_its_ticks(int ticks)
    {
        const long hitTick = 100;
        var clock = new GameplayClock(start: 50);
        clock.HitStop.Start(hitTick, ticks);

        for (var world = hitTick + 1; world <= hitTick + ticks; world++)
        {
            Assert.True(clock.HitStop.Holds(world));
            Assert.False(clock.Advance(world));
        }
        Assert.Equal(50, clock.Tick);
        Assert.False(clock.HitStop.Holds(hitTick + ticks + 1));
        Assert.True(clock.Advance(hitTick + ticks + 1));
        Assert.Equal(51, clock.Tick);
    }

    [Fact]
    public void Ticks_left_count_down_to_zero()
    {
        var stop = new HitStop();
        Assert.Equal(0, stop.TicksLeftAfter(10));
        stop.Start(10, 4);
        Assert.Equal(4, stop.TicksLeftAfter(10));
        Assert.Equal(1, stop.TicksLeftAfter(13));
        Assert.Equal(0, stop.TicksLeftAfter(14));
    }

    [Fact]
    public void Overlapping_hit_stops_take_the_max_never_the_sum()
    {
        var stop = new HitStop();
        stop.Start(10, 8);
        // A second hit 2 ticks later with a shorter stop doesn't extend it.
        stop.Start(12, 4);
        Assert.Equal(18, stop.Until);
        // Two hits on the same tick (a multi-target swing) freeze once.
        stop.Start(10, 8);
        Assert.Equal(18, stop.Until);
        // A longer remaining stop wins, counted from its own hit, not added on top.
        stop.Start(14, 10);
        Assert.Equal(24, stop.Until);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void No_ticks_means_no_hit_stop(int ticks)
    {
        var stop = new HitStop();
        stop.Start(10, ticks);
        Assert.False(stop.Holds(11));
        Assert.False(stop.Holds(10));
    }

    [Fact]
    public void Clear_ends_a_running_hit_stop()
    {
        var clock = new GameplayClock();
        clock.HitStop.Start(10, 20);
        clock.HitStop.Clear();
        Assert.True(clock.Advance(11));
    }

    /// <summary>
    /// A hitbox counts its owner's ticks: switched on for 3 ticks, live on the first,
    /// then the owner is hit-stopped for 10 world ticks. It stays on through the freeze
    /// and is live for exactly its 2 remaining ticks afterwards.
    /// </summary>
    [Fact]
    public void The_attackers_hitbox_stays_active_for_its_remaining_ticks_after_the_freeze()
    {
        var clock = new GameplayClock();
        var hitbox = new HitboxLifetime();
        const int freeze = 10;
        long world = 1000;
        var liveWorldTicks = new List<long>();

        hitbox.Activate(3, activationId: 1);
        for (var i = 0; i < 30; i++)
        {
            world++;
            if (!clock.Advance(world)) continue;
            if (hitbox.Step()) liveWorldTicks.Add(world);
            // The first live tick lands a hit; the owner freezes from the next world tick.
            if (liveWorldTicks.Count == 1 && liveWorldTicks[0] == world) clock.HitStop.Start(world, freeze);
            if (liveWorldTicks.Count == 1) Assert.True(hitbox.IsActive);
        }

        Assert.Equal(3, liveWorldTicks.Count);
        Assert.Equal(liveWorldTicks[0] + freeze + 1, liveWorldTicks[1]);
        Assert.Equal(liveWorldTicks[1] + 1, liveWorldTicks[2]);
        Assert.False(hitbox.IsActive);
    }

    /// <summary>
    /// L1 lands on its first active tick and freezes the attacker for longer than the attack
    /// buffer. A click made during the freeze is stamped with the held gameplay tick, doesn't
    /// age, and starts L2 on L1's first chain-window tick of gameplay time, exactly the
    /// freeze later in world time than without the hit-stop.
    /// </summary>
    [Theory]
    [InlineData(4)]
    [InlineData(20)]
    public void A_press_buffered_during_hit_stop_still_chains_on_time(int freeze)
    {
        var withStop = ChainRun(freeze);
        var without = ChainRun(0);

        Assert.Equal(2, withStop.Starts.Count);
        Assert.Equal(0, withStop.Starts[0].ChainTick);
        var l1 = withStop.Tuning.Left[0];
        Assert.Equal(l1.ChainWindow.Start, withStop.L1TickWhenL2Started);
        Assert.Equal(without.L1TickWhenL2Started, withStop.L1TickWhenL2Started);
        Assert.Equal(without.Starts[1].World + freeze, withStop.Starts[1].World);
    }

    private sealed record Run(AttackChainTuning Tuning, List<(long World, int ChainTick)> Starts, int L1TickWhenL2Started);

    private static Run ChainRun(int freeze)
    {
        var tuning = AttackSim.Chain();
        var clock = new GameplayClock(start: 100);
        var buffer = new InputBuffer(60);
        var motor = new CharacterMotor(new MovementTuning(), 0f, new DodgeTuning { BufferTicks = 9 }, tuning);
        var actions = new BufferedMotorActions(buffer, motor.Tuning.JumpBufferTicks, motor.Dodge.BufferTicks);
        var attacks = new BufferedAttackActions(buffer, tuning.BufferTicks);
        var starts = new List<(long, int)>();
        var lastL1Tick = -1;
        var l1TickWhenL2Started = -1;
        var clicked = false;
        long world = 5000;

        void Press(CommandKind kind) => buffer.Add(new InputCommand(clock.Tick, kind, Direction.None));

        for (var i = 0; i < 120; i++)
        {
            world++;
            if (i == 3) Press(CommandKind.AttackLeft);
            if (!clock.Advance(world))
            {
                // Mid-freeze click, stamped with the held tick (as PlayerInput stamps it).
                if (!clicked && clock.HitStop.TicksLeftAfter(world) <= freeze / 2)
                {
                    Press(CommandKind.AttackLeft);
                    clicked = true;
                }
                continue;
            }
            actions.Now = clock.Tick;
            attacks.Now = clock.Tick;
            var events = motor.Step(new MotorInput(default, 0f, false), true, actions, AttackSim.Dt, attacks);
            var chain = motor.Chain;
            if (events.HasFlag(MotorEvents.AttackStarted))
            {
                starts.Add((world, chain.Tick));
                if (chain.Step == new ChainStep(AttackButton.Left, 2)) l1TickWhenL2Started = lastL1Tick + 1;
            }
            if (chain.Step == new ChainStep(AttackButton.Left, 1))
            {
                lastL1Tick = chain.Tick;
                if (chain.Phase == AttackPhase.Active && chain.Tick == chain.Attack!.StartupTicks)
                {
                    clock.HitStop.Start(world, freeze);
                    // Without a freeze, click on this tick's gameplay time instead.
                    if (freeze == 0 && !clicked)
                    {
                        Press(CommandKind.AttackLeft);
                        clicked = true;
                    }
                }
            }
        }
        return new Run(tuning, starts, l1TickWhenL2Started);
    }
}
