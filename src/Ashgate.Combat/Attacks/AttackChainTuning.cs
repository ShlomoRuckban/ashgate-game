using System.Numerics;
using Ashgate.Combat.Input;

namespace Ashgate.Combat.Attacks;

/// <summary>The two basic attack buttons: LMB (basic attack) and RMB (sub-attack).</summary>
public enum AttackButton
{
    Left,
    Right,
}

public static class AttackButtons
{
    /// <summary>The button a command presses, or null when it is not a basic attack click.</summary>
    public static AttackButton? Of(CommandKind kind) => kind switch
    {
        CommandKind.AttackLeft => AttackButton.Left,
        CommandKind.AttackRight => AttackButton.Right,
        _ => null,
    };

    public static bool IsAttackClick(InputCommand command) => Of(command.Kind) is not null;

    public static AttackButton Other(this AttackButton button) =>
        button == AttackButton.Left ? AttackButton.Right : AttackButton.Left;
}

/// <summary>
/// One step of a chain: which button's chain and the step number (1 = the first attack).
/// </summary>
public readonly record struct ChainStep(AttackButton Button, int Step);

/// <summary>
/// The basic attack chains of one character: the LMB chain, the RMB chain and
/// how long a click waits for the chain window. The last attack of a chain is
/// its finisher. <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record AttackChainTuning
{
    /// <summary>Ticks a click is kept for the next chain step or for the character to be free.</summary>
    public int BufferTicks { get; init; } = 9;

    public IReadOnlyList<AttackData> Left { get; init; } = DefaultLeft;

    public IReadOnlyList<AttackData> Right { get; init; } = DefaultRight;

    /// <summary>
    /// The launcher (<c>S+LMB</c> on the ground), a stand-in for the basic-set launch skill.
    /// A click in its chain window starts step 1 of that button's chain.
    /// </summary>
    public AttackData Launcher { get; init; } = DefaultLauncher;

    /// <summary>Ticks of the character's gameplay clock from one launcher start until the next may start.</summary>
    public int LauncherCooldownTicks { get; init; } = 120;

    /// <summary>The down attack (F on the ground): a short low strike that hits only downed targets.</summary>
    public AttackData DownAttack { get; init; } = DefaultDownAttack;

    /// <summary>
    /// The aerial chain (LMB in the air), step 1 first. It runs once per airtime: after it ends,
    /// the next aerial attack needs a landing first, so an airtime holds at most this many.
    /// </summary>
    public IReadOnlyList<AttackData> Air { get; init; } = DefaultAir;

    /// <summary>
    /// Share of gravity while falling during an aerial attack (rising keeps full gravity, so a
    /// jump never goes higher).
    /// </summary>
    public float AirAttackGravityFactor { get; init; } = 0.25f;

    /// <summary>Fastest fall during an aerial attack, m/s.</summary>
    public float AirAttackMaxFallSpeed { get; init; } = 1.5f;

    /// <summary>
    /// The air slam (<c>S+LMB</c> in the air): startup hangs in place, the active ticks drop at
    /// <see cref="SlamFallSpeed"/> until the landing or an enemy underfoot, at most that many ticks; recovery starts on the landing tick, or in the air once the active ticks run out.
    /// </summary>
    public AttackData Slam { get; init; } = DefaultSlam;

    /// <summary>Least height of the feet above the floor below for <c>S+LMB</c> in the air to slam, metres.</summary>
    public float SlamMinHeight { get; init; } = 0.5f;

    /// <summary>Downward speed of the slam's drop, m/s.</summary>
    public float SlamFallSpeed { get; init; } = 18f;

    /// <summary>Highest <see cref="SlamMinHeight"/> sanitizing allows, metres.</summary>
    public const float MaxSlamMinHeight = 5f;

    /// <summary>Fastest <see cref="SlamFallSpeed"/> sanitizing allows, m/s.</summary>
    public const float MaxSlamFallSpeed = 60f;

    /// <summary>Highest <see cref="AirAttackMaxFallSpeed"/> sanitizing allows, m/s (the editor's range).</summary>
    public const float MaxAirAttackMaxFallSpeed = 30f;

    public IReadOnlyList<AttackData> ChainOf(AttackButton button) => button == AttackButton.Left ? Left : Right;

    public AttackData this[ChainStep step] => ChainOf(step.Button)[step.Step - 1];

    public bool IsFinisher(ChainStep step) => step.Step >= ChainOf(step.Button).Count;

    /// <summary>
    /// The step a click of <paramref name="click"/> starts during <paramref name="current"/>'s
    /// chain window, or null when it starts none. The same button goes to the next
    /// step; the other button goes to the same next step number in its own chain, or
    /// to that chain's finisher if it is shorter, and never to step 1. After a finisher
    /// nothing follows.
    /// </summary>
    public ChainStep? Next(ChainStep current, AttackButton click)
    {
        if (IsFinisher(current)) return null;
        var next = current.Step + 1;
        if (click == current.Button) return new ChainStep(click, next);
        var count = ChainOf(click).Count;
        // A one-attack chain has nothing but step 1, which a switch never starts.
        return count < 2 ? null : new ChainStep(click, Math.Min(next, count));
    }

    /// <summary>
    /// A copy where every invalid value is back at its default, with one line per fix.
    /// <paramref name="inputWindowTicks"/> is the input buffer's own window
    /// (<see cref="InputBuffer.WindowTicks"/>): a click is gone from it after that
    /// long, so a longer <see cref="BufferTicks"/> is cut down to it.
    /// </summary>
    public AttackChainTuning Sanitized(out List<string> problems, int? inputWindowTicks = null)
    {
        var found = new List<string>();
        var buffer = BufferTicks;
        if (buffer < 0)
        {
            found.Add($"{nameof(BufferTicks)} {buffer} must be 0 or more; using {new AttackChainTuning().BufferTicks}");
            buffer = new AttackChainTuning().BufferTicks;
        }
        if (inputWindowTicks is { } window && buffer > window)
        {
            found.Add($"{nameof(BufferTicks)} {buffer} is longer than the input buffer window {window}; using {window}");
            buffer = window;
        }

        IReadOnlyList<AttackData> Chain(IReadOnlyList<AttackData>? chain, IReadOnlyList<AttackData> fallback, string name)
        {
            if (chain is null || chain.Count == 0)
            {
                found.Add($"{name} chain is empty; using the default chain");
                chain = fallback;
            }
            var result = new AttackData[chain.Count];
            for (var i = 0; i < chain.Count; i++)
            {
                result[i] = (chain[i] ?? new AttackData { Id = $"{name}{i + 1}" }).Sanitized(out var p);
                found.AddRange(p.Select(line => $"{name} chain: {line}"));
            }
            return result;
        }

        if (Launcher is null) found.Add("Launcher is missing; using the default launcher");
        var launcher = (Launcher ?? DefaultLauncher).Sanitized(out var launcherProblems);
        found.AddRange(launcherProblems.Select(line => $"launcher: {line}"));
        var cooldown = LauncherCooldownTicks;
        if (cooldown < 0)
        {
            found.Add($"{nameof(LauncherCooldownTicks)} {cooldown} must be 0 or more; using {new AttackChainTuning().LauncherCooldownTicks}");
            cooldown = new AttackChainTuning().LauncherCooldownTicks;
        }

        if (DownAttack is null) found.Add("DownAttack is missing; using the default down attack");
        var downAttack = (DownAttack ?? DefaultDownAttack).Sanitized(out var downProblems);
        found.AddRange(downProblems.Select(line => $"down attack: {line}"));
        if (downAttack.CancelledBy.HasFlag(AttackCancels.DownAttack))
        {
            var cancels = downAttack.CancelledBy & ~AttackCancels.DownAttack;
            found.Add($"down attack: {nameof(AttackData.CancelledBy)} must not include {nameof(AttackCancels.DownAttack)} (F would cancel into F); using {cancels}");
            downAttack = downAttack with { CancelledBy = cancels };
        }

        if (Slam is null) found.Add("Slam is missing; using the default slam");
        var slam = (Slam ?? DefaultSlam).Sanitized(out var slamProblems);
        found.AddRange(slamProblems.Select(line => $"slam: {line}"));
        if (slam.CancelledBy.HasFlag(AttackCancels.Slam))
        {
            var cancels = slam.CancelledBy & ~AttackCancels.Slam;
            found.Add($"slam: {nameof(AttackData.CancelledBy)} must not include {nameof(AttackCancels.Slam)} (the slam would cancel into itself); using {cancels}");
            slam = slam with { CancelledBy = cancels };
        }

        var defaults = new AttackChainTuning();
        float Range(float value, float min, float max, bool minExclusive, float fallback, string name)
        {
            if (float.IsFinite(value) && (minExclusive ? value > min : value >= min) && value <= max) return value;
            found.Add($"{name} {value} must be {(minExclusive ? "above" : "at least")} {min} and at most {max}; using {fallback}");
            return fallback;
        }

        var tuning = new AttackChainTuning
        {
            BufferTicks = buffer,
            Left = Chain(Left, DefaultLeft, "L"),
            Right = Chain(Right, DefaultRight, "R"),
            Launcher = launcher,
            LauncherCooldownTicks = cooldown,
            DownAttack = downAttack,
            Air = Chain(Air, DefaultAir, "A"),
            AirAttackGravityFactor = Range(AirAttackGravityFactor, 0f, 1f, false, defaults.AirAttackGravityFactor, nameof(AirAttackGravityFactor)),
            AirAttackMaxFallSpeed = Range(AirAttackMaxFallSpeed, 0f, MaxAirAttackMaxFallSpeed, true, defaults.AirAttackMaxFallSpeed, nameof(AirAttackMaxFallSpeed)),
            Slam = slam,
            SlamMinHeight = Range(SlamMinHeight, 0f, MaxSlamMinHeight, false, defaults.SlamMinHeight, nameof(SlamMinHeight)),
            SlamFallSpeed = Range(SlamFallSpeed, 0f, MaxSlamFallSpeed, true, defaults.SlamFallSpeed, nameof(SlamFallSpeed)),
        };
        problems = found;
        return tuning;
    }

    // Placeholder numbers until M3.2c ships the Warrior's data file; also the fallback for missing data.
    // Finishers can't be dodge-cancelled early in their recovery, and mixing buttons stays below the plain LMB chain.
    private const AttackCancels BasicCancels = AttackCancels.Dodge | AttackCancels.Launcher | AttackCancels.Guard | AttackCancels.DownAttack;

    private static readonly AttackData[] DefaultLeft =
    [
        new()
        {
            Id = "L1", StartupTicks = 6, ActiveTicks = 3, RecoveryTicks = 15, ChainWindow = new(9, 23), CancelledBy = BasicCancels, CancelWindow = new(9, 23), Damage = 10, LungeDistance = 0.5f,
            HitStopTicks = 4, KnockbackDistance = 0.25f, KnockbackTicks = 6,
        },
        new()
        {
            Id = "L2", StartupTicks = 6, ActiveTicks = 3, RecoveryTicks = 15, ChainWindow = new(9, 23), CancelledBy = BasicCancels, CancelWindow = new(9, 23), Damage = 12, LungeDistance = 0.5f,
            HitStopTicks = 4, KnockbackDistance = 0.25f, KnockbackTicks = 6,
        },
        new()
        {
            Id = "L3", StartupTicks = 9, ActiveTicks = 4, RecoveryTicks = 21, ChainWindow = TickWindow.None, CancelledBy = BasicCancels, CancelWindow = new(22, 33), Damage = 18,
            LungeDistance = 1f, HitboxSize = new Vector3(2.2f, 1.2f, 1.6f), HitStopTicks = 8, KnockbackDistance = 0.8f, KnockbackTicks = 10,
        },
    ];

    private static readonly AttackData[] DefaultRight =
    [
        new()
        {
            Id = "R1", StartupTicks = 9, ActiveTicks = 4, RecoveryTicks = 17, ChainWindow = new(13, 29), CancelledBy = BasicCancels, CancelWindow = new(13, 29), Damage = 10, LungeDistance = 0.6f,
            HitStopTicks = 6, KnockbackDistance = 0.4f, KnockbackTicks = 8,
        },
        new()
        {
            Id = "R2", StartupTicks = 10, ActiveTicks = 5, RecoveryTicks = 23, ChainWindow = TickWindow.None, CancelledBy = BasicCancels, CancelWindow = new(26, 37), Damage = 17,
            LungeDistance = 0.8f, HitboxSize = new Vector3(2f, 1.4f, 1.8f), HitStopTicks = 8, KnockbackDistance = 0.8f, KnockbackTicks = 10,
        },
    ];

    // An upward slash; L1's reach, taller. Its chain window lets the juggle go on with L1 while the target rises.
    private static readonly AttackData DefaultLauncher = new()
    {
        Id = "Launcher", StartupTicks = 8, ActiveTicks = 4, RecoveryTicks = 22, ChainWindow = new(14, 33),
        CancelledBy = AttackCancels.Dodge, CancelWindow = new(14, 33), Damage = 14,
        HitboxOffset = new Vector3(0f, 1.1f, -0.825f), HitboxSize = new Vector3(1.6f, 1.4f, 1.05f), LungeDistance = 0.2f,
        HitStopTicks = 6,
    };

    // A low stab at the ground in front; no knockback, since a downed target doesn't slide.
    private static readonly AttackData DefaultDownAttack = new()
    {
        Id = "DownAttack", StartupTicks = 6, ActiveTicks = 3, RecoveryTicks = 14, ChainWindow = TickWindow.None,
        CancelledBy = AttackCancels.Dodge, CancelWindow = new(9, 22), Damage = 12,
        HitboxOffset = new Vector3(0f, 0.35f, -0.85f), HitboxSize = new Vector3(1.6f, 0.7f, 1.1f), LungeDistance = 0.2f,
        HitStopTicks = 5,
    };

    private static readonly AttackData[] DefaultAir =
    [
        new()
        {
            Id = "A1", StartupTicks = 5, ActiveTicks = 3, RecoveryTicks = 12, ChainWindow = new(8, 19), CancelledBy = AttackCancels.Slam, CancelWindow = new(8, 19), Damage = 9,
            HitboxOffset = new Vector3(0f, 0.9f, -0.8f), HitboxSize = new Vector3(1.6f, 1.6f, 1.1f), LungeDistance = 0.1f, HitStopTicks = 4, KnockbackDistance = 0.25f, KnockbackTicks = 6,
        },
        new()
        {
            Id = "A2", StartupTicks = 6, ActiveTicks = 3, RecoveryTicks = 16, ChainWindow = TickWindow.None, CancelledBy = AttackCancels.Slam, CancelWindow = new(9, 24), Damage = 11,
            HitboxOffset = new Vector3(0f, 0.9f, -0.8f), HitboxSize = new Vector3(1.6f, 1.6f, 1.1f), LungeDistance = 0.1f, HitStopTicks = 5, KnockbackDistance = 0.4f, KnockbackTicks = 8,
        },
    ];

    // The hitbox reaches below the feet, so it meets what is under the drop; nothing cancels its landing recovery.
    private static readonly AttackData DefaultSlam = new()
    {
        Id = "Slam", StartupTicks = 4, ActiveTicks = 60, RecoveryTicks = 18, ChainWindow = TickWindow.None,
        CancelledBy = AttackCancels.None, CancelWindow = TickWindow.None, Damage = 16,
        HitboxOffset = new Vector3(0f, 0.4f, -0.35f), HitboxSize = new Vector3(1.6f, 1.6f, 1.5f), LungeDistance = 0f,
        HitStopTicks = 6, KnockbackDistance = 0.5f, KnockbackTicks = 8,
    };
}
