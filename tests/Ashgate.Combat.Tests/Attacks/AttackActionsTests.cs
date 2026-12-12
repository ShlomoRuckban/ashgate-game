using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;

namespace Ashgate.Combat.Tests.Attacks;

public class AttackActionsTests
{
    private static InputCommand Cmd(long tick, CommandKind kind) => new(tick, kind, Direction.None);

    [Fact]
    public void TryPeekNewest_returns_the_newest_live_match_without_consuming_it()
    {
        var buffer = new InputBuffer(18);
        buffer.Add(Cmd(100, CommandKind.AttackLeft));
        buffer.Add(Cmd(103, CommandKind.AttackRight));
        buffer.Add(Cmd(104, CommandKind.Jump));

        Assert.True(buffer.TryPeekNewest(105, AttackButtons.IsAttackClick, out var got));
        Assert.Equal(103, got.Tick);
        Assert.True(buffer.TryPeekNewest(105, AttackButtons.IsAttackClick, out got));
        Assert.Equal(103, got.Tick);

        Assert.True(buffer.TryConsume(105, CommandKind.AttackRight, out _));
        Assert.True(buffer.TryPeekNewest(105, AttackButtons.IsAttackClick, out got));
        Assert.Equal(100, got.Tick);
        Assert.False(buffer.TryPeekNewest(100 + 19, AttackButtons.IsAttackClick, out _));
    }

    [Fact]
    public void A_click_waits_for_the_attack_buffer_and_not_longer()
    {
        var buffer = new InputBuffer(60);
        buffer.Add(Cmd(100, CommandKind.AttackLeft));
        var actions = new BufferedAttackActions(buffer, 9) { Now = 109 };
        Assert.True(actions.TryPeekAttack(out _));
        actions.Now = 110;
        Assert.False(actions.TryPeekAttack(out _));
    }

    [Fact]
    public void Expired_click_is_consumed()
    {
        var buffer = new InputBuffer(60);
        buffer.Add(Cmd(100, CommandKind.AttackLeft));
        buffer.Add(Cmd(105, CommandKind.AttackRight));
        buffer.Add(Cmd(105, CommandKind.Dodge));
        var actions = new BufferedAttackActions(buffer, 9) { Now = 110 };

        actions.ExpireAttacks();

        Assert.False(buffer.TryConsume(110, CommandKind.AttackLeft, out _));
        Assert.True(buffer.TryPeekNewest(110, c => c.Kind == CommandKind.AttackRight, out _));
        Assert.True(buffer.TryConsume(110, CommandKind.Dodge, out _));
    }

    [Fact]
    public void DropAttacks_also_uses_up_clicks_older_than_the_attack_buffer()
    {
        var buffer = new InputBuffer(60);
        buffer.Add(Cmd(100, CommandKind.AttackLeft));
        var actions = new BufferedAttackActions(buffer, 9) { Now = 115 };

        actions.DropAttacks();

        Assert.False(buffer.TryConsume(115, CommandKind.AttackLeft, out _));
    }

    [Fact]
    public void DropAttacks_uses_up_every_waiting_click_and_nothing_else()
    {
        var buffer = new InputBuffer(60);
        buffer.Add(Cmd(100, CommandKind.AttackLeft));
        buffer.Add(Cmd(101, CommandKind.Dodge));
        buffer.Add(Cmd(102, CommandKind.AttackRight));
        buffer.Add(Cmd(103, CommandKind.Jump));
        buffer.Add(Cmd(104, CommandKind.AttackLeft));
        var actions = new BufferedAttackActions(buffer, 9) { Now = 105 };

        actions.DropAttacks();

        Assert.False(actions.TryPeekAttack(out _));
        Assert.True(buffer.TryConsume(105, CommandKind.Dodge, out _));
        Assert.True(buffer.TryConsume(105, CommandKind.Jump, out _));
    }
}
