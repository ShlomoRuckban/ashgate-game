using System.Numerics;
using Ashgate.Combat.Input;

namespace Ashgate.Combat.Tests.Input;

public class CommandTranslatorTests
{
    [Theory]
    [InlineData(0f, 0f, Direction.None)]
    [InlineData(0f, 1f, Direction.Forward)]
    [InlineData(0f, -1f, Direction.Back)]
    [InlineData(-1f, 0f, Direction.Left)]
    [InlineData(1f, 0f, Direction.Right)]
    [InlineData(0.2f, 0.1f, Direction.None)]
    [InlineData(0.9f, 0.4f, Direction.Right)]
    [InlineData(-0.4f, -0.9f, Direction.Back)]
    public void Direction_is_the_dominant_axis(float x, float y, Direction expected)
    {
        Assert.Equal(expected, Directions.FromMove(new Vector2(x, y)));
    }

    [Fact]
    public void Exact_diagonal_reads_as_forward_or_back()
    {
        var d = MathF.Sqrt(0.5f);
        Assert.Equal(Direction.Back, Directions.FromMove(new Vector2(d, -d)));
        Assert.Equal(Direction.Forward, Directions.FromMove(new Vector2(-d, d)));
    }

    [Fact]
    public void Presses_become_commands_with_tick_and_direction()
    {
        var raw = new RawInput(new Vector2(0, -1), HeldButtons.AttackLeft, HeldButtons.AttackLeft);

        var frame = CommandTranslator.Translate(42, raw);

        var cmd = Assert.Single(frame.Presses);
        Assert.Equal(new InputCommand(42, CommandKind.AttackLeft, Direction.Back), cmd);
        Assert.Equal(42, frame.Tick);
        Assert.Equal(Direction.Back, frame.Direction);
        Assert.True(frame.IsHeld(HeldButtons.AttackLeft));
    }

    [Fact]
    public void Dodge_without_direction_is_a_backstep_command()
    {
        var frame = CommandTranslator.Translate(1, new RawInput(Vector2.Zero, HeldButtons.Dodge, HeldButtons.Dodge));

        Assert.Equal(new InputCommand(1, CommandKind.Dodge, Direction.None), Assert.Single(frame.Presses));
    }

    [Fact]
    public void Dodge_takes_the_held_direction()
    {
        var frame = CommandTranslator.Translate(1, new RawInput(new Vector2(-1, 0), HeldButtons.Dodge, HeldButtons.Dodge));

        Assert.Equal(Direction.Left, Assert.Single(frame.Presses).Direction);
    }

    [Fact]
    public void Same_tick_presses_come_out_in_a_fixed_order()
    {
        var all = HeldButtons.AttackRight | HeldButtons.AttackLeft | HeldButtons.DownAttack
            | HeldButtons.Guard | HeldButtons.Dodge | HeldButtons.Jump | HeldButtons.Holster | HeldButtons.PickUp;
        var raw = new RawInput(Vector2.Zero, all, HeldButtons.None, RawInput.SkillBit(9) | RawInput.SkillBit(1));

        var frame = CommandTranslator.Translate(5, raw);

        Assert.Equal(
            [CommandKind.Jump, CommandKind.Dodge, CommandKind.Guard, CommandKind.DownAttack, CommandKind.Holster,
             CommandKind.AttackLeft, CommandKind.AttackRight, CommandKind.Skill, CommandKind.Skill, CommandKind.PickUp],
            frame.Presses.Select(c => c.Kind));
        Assert.Equal([1, 9], frame.Presses.Where(c => c.Kind == CommandKind.Skill).Select(c => c.Slot));
    }

    [Fact]
    public void R_becomes_a_pick_up_command_on_its_tick()
    {
        var frame = CommandTranslator.Translate(4, new RawInput(Vector2.Zero, HeldButtons.PickUp, HeldButtons.PickUp));

        var press = Assert.Single(frame.Presses);
        Assert.Equal((CommandKind.PickUp, 4L), (press.Kind, press.Tick));
    }

    [Fact]
    public void A_pick_up_press_is_never_buffered_and_is_no_sequence_link()
    {
        var buffer = new InputBuffer(18);
        var pickUp = new InputCommand(7, CommandKind.PickUp, Direction.Back);

        buffer.Add(pickUp);

        Assert.Equal(0, buffer.Count);
        Assert.False(buffer.TryConsume(7, CommandKind.PickUp, out _));
        Assert.False(InputBuffer.IsBuffered(pickUp));
        Assert.False(InputBuffer.IsChainLink(pickUp));
    }

    [Fact]
    public void An_R_between_the_steps_of_a_sequence_does_not_break_it()
    {
        // L, then R, then S+L: the chain reads L, S+L, so a two-step sequence ending in S+L still sees its first step.
        var buffer = new InputBuffer(18);
        buffer.AddRange(CommandTranslator.Translate(5, new RawInput(Vector2.Zero, HeldButtons.AttackLeft, HeldButtons.None)).Presses);
        buffer.AddRange(CommandTranslator.Translate(6, new RawInput(new Vector2(0, -1), HeldButtons.PickUp, HeldButtons.None)).Presses);
        buffer.AddRange(CommandTranslator.Translate(7, new RawInput(new Vector2(0, -1), HeldButtons.AttackLeft, HeldButtons.None)).Presses);

        var chain = buffer.Chain(7);

        Assert.Equal([CommandKind.AttackLeft, CommandKind.AttackLeft], chain.Select(c => c.Kind));
        Assert.True(InputSequence.Parse("L S+L").MatchesEndOf(chain));
    }

    [Fact]
    public void R_on_the_same_tick_as_a_sequence_click_does_not_break_the_sequence()
    {
        var raw = new RawInput(new Vector2(0, -1), HeldButtons.AttackLeft | HeldButtons.PickUp, HeldButtons.None);
        var buffer = new InputBuffer(18);

        buffer.AddRange(CommandTranslator.Translate(7, raw).Presses);

        Assert.Equal([CommandKind.AttackLeft], buffer.Chain(7).Select(c => c.Kind));
        Assert.True(InputSequence.Parse("S+L").MatchesEndOf(buffer.Chain(7)));
    }

    [Fact]
    public void Holster_on_the_same_tick_as_a_sequence_click_does_not_break_the_sequence()
    {
        var raw = new RawInput(new Vector2(0, -1), HeldButtons.AttackLeft | HeldButtons.Holster, HeldButtons.None);
        var buffer = new InputBuffer(18);

        buffer.AddRange(CommandTranslator.Translate(7, raw).Presses);

        Assert.True(InputSequence.Parse("S+L").MatchesEndOf(buffer.Chain(7)));
    }

    [Fact]
    public void A_tap_shorter_than_a_tick_still_makes_a_command()
    {
        // Pressed and released within one tick: just pressed, not held.
        var frame = CommandTranslator.Translate(3, new RawInput(Vector2.Zero, HeldButtons.Jump, HeldButtons.None));

        Assert.Equal(CommandKind.Jump, Assert.Single(frame.Presses).Kind);
        Assert.False(frame.IsHeld(HeldButtons.Jump));
    }

    [Fact]
    public void Held_buttons_without_a_press_make_no_command()
    {
        var frame = CommandTranslator.Translate(3, new RawInput(Vector2.Zero, HeldButtons.None, HeldButtons.Guard));

        Assert.Empty(frame.Presses);
        Assert.True(frame.IsHeld(HeldButtons.Guard));
    }

    [Fact]
    public void Move_longer_than_one_is_normalized()
    {
        var frame = CommandTranslator.Translate(0, new RawInput(new Vector2(1, 1), HeldButtons.None, HeldButtons.None));

        Assert.Equal(1f, frame.Move.Length(), 4);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void Skill_slots_are_one_to_nine(int slot)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RawInput.SkillBit(slot));
    }

    [Fact]
    public void Camera_yaw_is_stamped_on_the_frame_and_every_press()
    {
        var raw = new RawInput(new Vector2(0, 1), HeldButtons.Dodge, HeldButtons.Dodge, RawInput.SkillBit(2), CameraYaw: 1.25f);

        var frame = CommandTranslator.Translate(7, raw);

        Assert.Equal(1.25f, frame.CameraYaw);
        Assert.Equal(2, frame.Presses.Count);
        Assert.All(frame.Presses, c => Assert.Equal(1.25f, c.CameraYaw));
    }

    [Fact]
    public void Held_skill_keys_reach_the_frame_without_making_presses()
    {
        var raw = new RawInput(Vector2.Zero, HeldButtons.None, HeldButtons.None, SkillSlotsHeld: RawInput.SkillBit(4) | RawInput.SkillBit(9));

        var frame = CommandTranslator.Translate(3, raw);

        Assert.Equal(RawInput.SkillBit(4) | RawInput.SkillBit(9), frame.HeldSkillSlots);
        Assert.Empty(frame.Presses);
    }
}
