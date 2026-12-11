using System.Numerics;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Movement;

public class MoveMathTests
{
    private const float Eps = 1e-5f;

    private static void Near(Vector2 expected, Vector2 actual)
    {
        Assert.InRange(actual.X, expected.X - Eps, expected.X + Eps);
        Assert.InRange(actual.Y, expected.Y - Eps, expected.Y + Eps);
    }

    [Fact]
    public void At_yaw_zero_forward_is_minus_z_and_right_is_plus_x()
    {
        Near(new Vector2(0, -1), MoveMath.ToWorld(new Vector2(0, 1), 0));
        Near(new Vector2(1, 0), MoveMath.ToWorld(new Vector2(1, 0), 0));
    }

    [Fact]
    public void A_camera_turned_left_a_quarter_makes_forward_minus_x()
    {
        Near(new Vector2(-1, 0), MoveMath.ToWorld(new Vector2(0, 1), MathF.PI / 2));
        Near(new Vector2(0, -1), MoveMath.ToWorld(new Vector2(1, 0), MathF.PI / 2));
    }

    [Theory]
    [InlineData(0f, -1f, 0f)]
    [InlineData(1f, 0f, -MathF.PI / 2)]
    [InlineData(-1f, 0f, MathF.PI / 2)]
    [InlineData(0f, 1f, MathF.PI)]
    public void Yaw_of_a_world_direction(float x, float z, float yaw)
    {
        Assert.Equal(yaw, MoveMath.YawOf(new Vector2(x, z)), 5);
    }

    [Fact]
    public void Yaw_of_inverts_to_world()
    {
        foreach (var yaw in new[] { -3f, -1f, 0.3f, 2.5f })
            Assert.Equal(yaw, MoveMath.YawOf(MoveMath.ToWorld(new Vector2(0, 1), yaw)), 4);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(MathF.PI, MathF.PI)]
    [InlineData(-MathF.PI, MathF.PI)]
    [InlineData(3 * MathF.PI / 2, -MathF.PI / 2)]
    [InlineData(-5 * MathF.PI / 2, -MathF.PI / 2)]
    public void Wrap_angle_lands_in_minus_pi_to_pi(float angle, float expected)
    {
        Assert.Equal(expected, MoveMath.WrapAngle(angle), 4);
    }

    [Fact]
    public void Turn_toward_takes_the_short_way_round()
    {
        // From 170° to -170°: 20° through 180°, not 340° back through 0.
        var from = 170f * MathF.PI / 180;
        var to = -170f * MathF.PI / 180;
        var step = 5f * MathF.PI / 180;
        Assert.Equal(175f * MathF.PI / 180, MoveMath.TurnToward(from, to, step), 4);
        Assert.Equal(to, MoveMath.TurnToward(from, to, 1f), 5);
    }

    [Fact]
    public void Move_toward_caps_the_step_and_lands_exactly()
    {
        Near(new Vector2(1, 0), MoveMath.MoveToward(Vector2.Zero, new Vector2(5, 0), 1));
        Near(new Vector2(5, 0), MoveMath.MoveToward(new Vector2(4.5f, 0), new Vector2(5, 0), 1));
    }

    [Fact]
    public void Jump_speed_reaches_the_height()
    {
        var v = MoveMath.JumpSpeed(28, 1.3f);
        Assert.Equal(1.3f, v * v / (2 * 28), 4);
    }
}
