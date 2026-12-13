using Ashgate.Combat.Input;

namespace Ashgate.Combat.Attacks;

/// <summary>
/// Where <see cref="Movement.CharacterMotor"/> gets basic attack clicks from.
/// The newest waiting click decides the next attack; starting it, or a dodge
/// starting, uses up every waiting click, so mashing stops when the player stops.
/// </summary>
public interface IAttackActions
{
    /// <summary>The newest LMB or RMB click still waiting, without using it up.</summary>
    bool TryPeekAttack(out InputCommand press);

    /// <summary>Uses up every LMB and RMB click not used yet, whatever its age.</summary>
    void DropAttacks();

    /// <summary>Uses up the clicks that waited longer than the attack buffer, so nothing reads them later. Called once per tick.</summary>
    void ExpireAttacks();

    /// <summary>
    /// A skillbar key press that fell back to a basic attack (cooldown or short MP): from now on it waits like an LMB click
    /// pressed on <paramref name="click"/>'s tick. It never takes part in a sequence.
    /// </summary>
    void AddFallbackClick(InputCommand click) { }
}

/// <summary>
/// Takes attack clicks from an <see cref="InputBuffer"/>: a click waits at most
/// <see cref="AttackChainTuning.BufferTicks"/>. Set <see cref="Now"/> to the character's
/// current gameplay tick before each <see cref="Movement.CharacterMotor.Step"/>.
/// A fallback click from a skillbar key waits in a slot of its own, outside the buffer, so the sequence matcher never reads it.
/// </summary>
/// <param name="keepTicks">
/// How long an unused click stays unconsumed in the buffer before <see cref="ExpireAttacks"/> uses it up; at least
/// <paramref name="bufferTicks"/>. Longer keeps a sequence's last click for the skill buffer (18 ticks) while it waits as a
/// basic attack for only <paramref name="bufferTicks"/>.
/// </param>
public sealed class BufferedAttackActions(InputBuffer buffer, int bufferTicks, int keepTicks = 0) : IAttackActions
{
    private readonly int _keepTicks = Math.Max(bufferTicks, keepTicks);
    private InputCommand? _fallback;

    public long Now { get; set; }

    public bool TryPeekAttack(out InputCommand press)
    {
        var now = Now;
        var found = buffer.TryPeekNewest(now, c => IsWaiting(c, now), out press);
        // The key that fell back is ordered after a click on its own tick, as the translator orders keys after clicks.
        if (_fallback is not { } f || now - f.Tick > bufferTicks || now < f.Tick || (found && press.Tick > f.Tick)) return found;
        press = f;
        return true;
    }

    public void DropAttacks()
    {
        buffer.ConsumeAll(AttackButtons.IsAttackClick);
        _fallback = null;
    }

    public void ExpireAttacks()
    {
        var now = Now;
        buffer.ConsumeAll(c => AttackButtons.IsAttackClick(c) && now - c.Tick > _keepTicks);
        if (_fallback is { } f && now - f.Tick > bufferTicks) _fallback = null;
    }

    public void AddFallbackClick(InputCommand click) => _fallback = click with { Kind = CommandKind.AttackLeft, Slot = 0 };

    private bool IsWaiting(InputCommand c, long now) => AttackButtons.IsAttackClick(c) && now - c.Tick <= bufferTicks;
}

/// <summary>Where <see cref="Movement.CharacterMotor"/> gets down attack (F) presses from.</summary>
public interface IDownAttackActions
{
    /// <summary>Uses up a waiting F press. The motor asks only when the down attack may start now.</summary>
    bool TryTakeDownAttack(out InputCommand press);

    /// <summary>Uses up every F press not used yet; called when a dodge starts and while guarding, so none fires after.</summary>
    void DropDownAttacks();
}

/// <summary>
/// Takes F presses from an <see cref="InputBuffer"/>: a press waits at most <c>bufferTicks</c>, like a click.
/// Set <see cref="Now"/> to the character's current gameplay tick before each motor step.
/// </summary>
public sealed class BufferedDownAttackActions(InputBuffer buffer, int bufferTicks) : IDownAttackActions
{
    public long Now { get; set; }

    public bool TryTakeDownAttack(out InputCommand press)
    {
        var now = Now;
        return buffer.TryConsume(now, c => c.Kind == CommandKind.DownAttack && now - c.Tick <= bufferTicks, out press);
    }

    public void DropDownAttacks() => buffer.ConsumeAll(c => c.Kind == CommandKind.DownAttack);
}

/// <summary>
/// Where <see cref="Movement.CharacterMotor"/> gets the <c>S+LMB</c> sequence for the air slam from. On the ground the
/// same sequence is the launch skill, which goes through the skill path (<see cref="Skills.BufferedSkillActions"/>).
/// </summary>
public interface ILaunchActions
{
    /// <summary>
    /// Fires the sequence if its last press is waiting and at most <paramref name="maxAge"/> ticks old,
    /// and returns that press. Firing uses up the presses it matched and every older attack click; a buffered
    /// dodge or jump stays. The motor asks only when the slam may start now.
    /// </summary>
    bool TryTakeLaunch(int maxAge, out InputCommand press);
}

/// <summary>
/// Fires <see cref="Sequence"/> (<c>S+LMB</c>) through the M2.1 <see cref="SequenceMatcher{TId}"/>
/// with the buffer's consume rules: its press must be unconsumed (one that already fell
/// back to a basic attack can't fire it) and at most <c>bufferTicks</c> old, like a click.
/// Set <see cref="Now"/> to the character's current gameplay tick before each motor step.
/// </summary>
public sealed class BufferedLaunchActions(InputBuffer buffer, int bufferTicks) : ILaunchActions
{
    /// <summary>The <c>S+LMB</c> sequence: the slam's in the air, and the launch skill's on the ground (its skill data, <c>config/skills/warrior_launcher.tres</c>).</summary>
    public const string Sequence = "S+L";

    private const string LauncherId = "launcher";

    private static readonly SequenceMatcher<string> Matcher =
        new([new KeyValuePair<string, InputSequence>(LauncherId, InputSequence.Parse(Sequence))]);

    public long Now { get; set; }

    public bool TryTakeLaunch(int maxAge, out InputCommand press)
    {
        press = default;
        var chain = buffer.Chain(Now);
        if (chain.Count == 0 || Now - chain[^1].Tick > Math.Min(bufferTicks, maxAge)) return false;
        var last = chain[^1];
        if (!Matcher.TryFire(buffer, Now, static _ => true, out _)) return false;
        press = last;
        return true;
    }
}
