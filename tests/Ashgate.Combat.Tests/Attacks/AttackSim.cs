using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Attacks;

/// <summary>
/// A motor fed by a real <see cref="InputBuffer"/> through <see cref="BufferedMotorActions"/>
/// and <see cref="BufferedAttackActions"/>, on a flat floor at y = 0. Every tick is logged.
/// </summary>
internal sealed class AttackSim
{
    public const float Dt = 1f / 60f;

    private readonly BufferedMotorActions _actions;
    private readonly BufferedAttackActions _attacks;
    private bool _onFloor;

    private readonly BufferedLaunchActions? _launches;
    private readonly BufferedDownAttackActions? _downAttacks;

    /// <param name="launcher">
    /// Also fires the launch skill (<c>S+L</c> on the ground, <see cref="TestLauncher"/> from <paramref name="launcherFrames"/>, by default
    /// <c>Attack("Launcher")</c>, on <paramref name="launcherCooldown"/>) and the slam's sequence in the air; off by default, so S+LMB is a plain click.
    /// </param>
    /// <param name="downAttack">Also takes F presses for the down attack; off by default.</param>
    /// <param name="skills">Builds the skill actions on the sim's buffer instead of the launcher's (needs <paramref name="launcher"/> off).</param>
    public AttackSim(AttackChainTuning chains, DodgeTuning? dodge = null, MovementTuning? movement = null, GuardTuning? guard = null, bool launcher = false,
        bool downAttack = false, ReactionTuning? reactions = null, Func<InputBuffer, BufferedSkillActions>? skills = null, AttackData? launcherFrames = null,
        int launcherCooldown = 60, ResolvedSkill? launcherSkill = null)
    {
        Chains = chains;
        Motor = new CharacterMotor(movement ?? new MovementTuning(), 0f, dodge ?? new DodgeTuning { BufferTicks = 9 }, chains, guard, reactions);
        _actions = new BufferedMotorActions(Buffer, Motor.Tuning.JumpBufferTicks, Motor.Dodge.BufferTicks);
        if (launcher)
        {
            _launches = new BufferedLaunchActions(Buffer, chains.BufferTicks);
            Skills = TestLauncher.Actions(Buffer, launcherSkill?.Data ?? TestLauncher.Data(launcherFrames ?? Attack("Launcher"), launcherCooldown), out var problems,
                resolved: launcherSkill);
            Assert.Empty(problems);
        }
        else if (skills is not null)
        {
            _launches = new BufferedLaunchActions(Buffer, chains.BufferTicks);
            Skills = skills(Buffer);
        }
        _attacks = new BufferedAttackActions(Buffer, chains.BufferTicks, Skills?.Input.Tuning.BufferTicks ?? 0);
        if (downAttack) _downAttacks = new BufferedDownAttackActions(Buffer, chains.BufferTicks);
        for (var i = 0; i < 3; i++) Tick();
        Log.Clear();
    }

    public AttackChainTuning Chains { get; }

    /// <summary>The skill actions the motor gets, or null.</summary>
    public BufferedSkillActions? Skills { get; }

    // Wider than any window under test, so only the per-action windows decide.
    public InputBuffer Buffer { get; } = new(60);

    public CharacterMotor Motor { get; }

    public Vector3 Position;

    /// <summary>The floor ends at this Z (it exists for Z at or above it), or null for an endless floor.</summary>
    public float? FloorEndsAtZ;

    public long Now { get; private set; } = 100;

    public List<Record> Log { get; } = [];

    public readonly record struct Record(long Tick, MotorEvents Events, MotorState State, ChainStep? Step, int AttackTick, AttackPhase Phase, bool Launcher = false,
        int? AirStep = null, bool Slam = false, float Height = 0f, string? Skill = null, float VelocityY = 0f);

    /// <summary>The ticks on which a skill started, with its id.</summary>
    public List<(long Tick, string Skill)> SkillStarts() =>
        Log.Where(r => r.Events.HasFlag(MotorEvents.SkillStarted)).Select(r => (r.Tick, r.Skill!)).ToList();

    public MotorEvents Tick(params CommandKind[] presses) => Tick(default, 0f, presses);

    /// <summary>Guard (Q) held on the following ticks; a <see cref="CommandKind.Guard"/> press is the press itself.</summary>
    public bool GuardHeld;

    public MotorEvents Tick(Vector2 move, float cameraYaw, params CommandKind[] presses) => Tick(move, cameraYaw, 0, presses);

    /// <summary>A skillbar key for <paramref name="slot"/> pressed on the next tick, with any other presses (clicks before the key, as the translator orders them).</summary>
    public MotorEvents Key(int slot, Vector2 move = default, params CommandKind[] presses) => Tick(move, 0f, slot, [.. presses, CommandKind.Skill]);

    /// <summary><see cref="Key"/> with the camera at <paramref name="cameraYaw"/> on that tick.</summary>
    public MotorEvents Key(int slot, Vector2 move, float cameraYaw) => Tick(move, cameraYaw, slot, [CommandKind.Skill]);

    private MotorEvents Tick(Vector2 move, float cameraYaw, int slot, CommandKind[] presses)
    {
        Now++;
        foreach (var p in presses) Buffer.Add(new InputCommand(Now, p, Directions.FromMove(move), p == CommandKind.Skill ? slot : 0, cameraYaw));
        _actions.Now = Now;
        _attacks.Now = Now;
        if (_launches is not null) _launches.Now = Now;
        if (_downAttacks is not null) _downAttacks.Now = Now;
        if (Skills is not null) Skills.Now = Now;
        var floorDistance = _onFloor ? 0f : OverFloor ? Position.Y : float.PositiveInfinity;
        var input = new MotorInput(move, cameraYaw, presses.Contains(CommandKind.Jump) || HoldJump, GuardHeld, presses.Contains(CommandKind.Guard), floorDistance, OnEnemy || EnemyPush != Vector2.Zero, EnemyPush,
            HoldAttack, HoldDodge, HoldSlots);
        var events = Motor.Step(input, _onFloor, _actions, Dt, _attacks, _launches, _downAttacks, Skills);
        Position += Motor.Velocity * Dt;
        if (PushAfterMove != Vector2.Zero) Motor.SyncVelocity(Motor.Velocity + new Vector3(PushAfterMove.X, 0f, PushAfterMove.Y));
        var overFloor = OverFloor;
        if (overFloor && Position.Y <= 0 && Motor.Velocity.Y <= 0)
        {
            Position.Y = 0;
            _onFloor = true;
            Motor.SyncVelocity(Motor.Velocity with { Y = 0 });
        }
        else
        {
            _onFloor = false;
        }
        var chain = Motor.Chain;
        Log.Add(new Record(Now, events, Motor.State, chain.Step, chain.Tick, chain.Phase, chain.IsLauncher, chain.AirStep, chain.IsSlam, Position.Y, chain.Skill?.Id,
            Motor.Velocity.Y));
        return events;
    }

    private bool OverFloor => FloorEndsAtZ is not { } edge || Position.Z >= edge;

    /// <summary>Jump stays held on every tick (a full-height jump), not only on the press.</summary>
    public bool HoldJump;

    /// <summary>LMB reads held on every tick while set (a click is pressed but not held unless this is set).</summary>
    public bool HoldAttack;

    /// <summary>Shift (Dodge) reads held on every tick while set.</summary>
    public bool HoldDodge;

    /// <summary>The skillbar keys read held on every tick (<see cref="RawInput.SkillBit"/> bits).</summary>
    public int HoldSlots;

    /// <summary>Reported to the motor as resting on an enemy (never floor) on every tick.</summary>
    public bool OnEnemy;

    /// <summary>Reported to the motor as the push off an enemy it rests on (also sets <see cref="OnEnemy"/> when not zero).</summary>
    public Vector2 EnemyPush;

    /// <summary>Horizontal speed the body adds after each move (like the push off an enemy), handed back with <see cref="CharacterMotor.SyncVelocity"/>.</summary>
    public Vector2 PushAfterMove;

    /// <summary>The ticks on which an aerial attack started, with its step.</summary>
    public List<(long Tick, int Step)> AirStarts() =>
        Log.Where(r => r.Events.HasFlag(MotorEvents.AttackStarted) && r.AirStep is not null).Select(r => (r.Tick, r.AirStep!.Value)).ToList();

    /// <summary>The ticks on which the slam started.</summary>
    public List<long> Slams() => Log.Where(r => r.Events.HasFlag(MotorEvents.SlamStarted)).Select(r => r.Tick).ToList();

    /// <summary>Ticks with no input until <see cref="Now"/> is <paramref name="tick"/>.</summary>
    public void IdleUntil(long tick)
    {
        while (Now < tick) Tick();
    }

    public Record At(long tick) => Log.Single(r => r.Tick == tick);

    /// <summary>The ticks on which an attack started, with the step it started.</summary>
    public List<(long Tick, ChainStep Step)> Starts() =>
        Log.Where(r => r.Events.HasFlag(MotorEvents.AttackStarted) && r.Step is not null).Select(r => (r.Tick, r.Step!.Value)).ToList();

    /// <summary>The ticks on which the launcher started.</summary>
    public List<long> Launches() => Log.Where(r => r.Events.HasFlag(MotorEvents.LauncherStarted)).Select(r => r.Tick).ToList();

    /// <summary>The ticks on which the down attack started.</summary>
    public List<long> DownAttacks() => Log.Where(r => r.Events.HasFlag(MotorEvents.DownAttackStarted)).Select(r => r.Tick).ToList();

    /// <summary>Clicks of either button still waiting (not consumed, within the attack buffer).</summary>
    public bool HasWaitingClick => _attacks.TryPeekAttack(out _);

    /// <summary>A plain test chain: startup ticks 0-3, active 4-6, recovery 7-18, free on 19.</summary>
    public static AttackData Attack(string id, TickWindow? chain = null, TickWindow? cancel = null) => new()
    {
        Id = id,
        StartupTicks = 4,
        ActiveTicks = 3,
        RecoveryTicks = 12,
        ChainWindow = chain ?? new TickWindow(7, 18),
        CancelWindow = cancel ?? new TickWindow(7, 18),
        LungeDistance = 0f,
    };

    public static AttackChainTuning Chain(int left = 3, int right = 2, TickWindow? chain = null, TickWindow? cancel = null) => new()
    {
        BufferTicks = 9,
        Left = Enumerable.Range(1, left).Select(i => Attack($"L{i}", chain, cancel)).ToArray(),
        Right = Enumerable.Range(1, right).Select(i => Attack($"R{i}", chain, cancel)).ToArray(),
    };
}
