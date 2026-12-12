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

    /// <summary>Uses up every waiting LMB and RMB click.</summary>
    void DropAttacks();
}

/// <summary>
/// Takes attack clicks from an <see cref="InputBuffer"/>: a click waits at most
/// <see cref="AttackChainTuning.BufferTicks"/>. Set <see cref="Now"/> to the
/// current tick before each <see cref="Movement.CharacterMotor.Step"/>.
/// </summary>
public sealed class BufferedAttackActions(InputBuffer buffer, int bufferTicks) : IAttackActions
{
    public long Now { get; set; }

    public bool TryPeekAttack(out InputCommand press)
    {
        var now = Now;
        return buffer.TryPeekNewest(now, c => IsWaiting(c, now), out press);
    }

    public void DropAttacks()
    {
        var now = Now;
        while (buffer.TryConsume(now, c => IsWaiting(c, now), out _)) { }
    }

    private bool IsWaiting(InputCommand c, long now) => AttackButtons.IsAttackClick(c) && now - c.Tick <= bufferTicks;
}
