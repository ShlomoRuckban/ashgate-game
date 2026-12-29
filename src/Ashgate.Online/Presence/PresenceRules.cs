using Ashgate.Combat.Movement;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Presence;

/// <summary>A report judged against the speed caps: the pose kept, and the speed and cap when it was clamped.</summary>
public readonly record struct CapCheck(PresencePose Pose, bool Clamped, float Speed, float Cap, bool Vertical, float SlackUsed);

/// <summary>The engine-free rules of town presence: what a motor's state looks like, and the speed caps a report is held to.</summary>
public static class PresenceRules
{
    /// <summary>Below this horizontal speed a player on the ground is idle (m/s).</summary>
    public const float MovingSpeed = 0.1f;

    public const int TicksPerSecond = 60;

    /// <summary>The pose state a motor in <paramref name="state"/> shows, moving at <paramref name="horizontalSpeed"/>.</summary>
    public static PoseState StateOf(MotorState state, float horizontalSpeed) => state switch
    {
        MotorState.Grounded => horizontalSpeed >= MovingSpeed ? PoseState.Moving : PoseState.Idle,
        MotorState.Airborne => PoseState.Airborne,
        MotorState.Landing => PoseState.Landing,
        MotorState.Dodging => PoseState.Dodging,
        _ => PoseState.Other,
    };

    public static PoseFlags FlagsOf(bool holstered) => holstered ? PoseFlags.Holstered : PoseFlags.None;

    /// <summary>
    /// Judges a move from <paramref name="from"/> to <paramref name="to"/> over <paramref name="ticks"/> ticks (0: no move at all): each axis
    /// group (horizontal, vertical) may cover its cap times the slack for that time, plus up to <paramref name="slack"/> metres
    /// (the player's unspent slack distance; <see cref="CapCheck.SlackUsed"/> is what the move took of it). The horizontal
    /// cap is the larger of the two states' caps, so the tick a dodge starts or ends isn't held to the slower one. A move
    /// over a cap is cut back along its own direction to the cap; the facing, state and flags are kept. With
    /// <paramref name="dodgeCarried"/> (a dodge carried off a ledge, into the air and the landing) the horizontal cap is at least the dodge's.
    /// </summary>
    public static CapCheck Check(PresencePose from, PresencePose to, int ticks, PresenceTuning t, float slack, bool dodgeCarried = false)
    {
        var seconds = Math.Max(ticks, 0) / (float)TicksPerSecond;
        // The speed a log line shows, over at least one tick.
        var shownSeconds = Math.Max(ticks, 1) / (float)TicksPerSecond;
        var cap = Math.Max(Math.Max(t.HorizontalCap(from.State), t.HorizontalCap(to.State)), dodgeCarried ? t.DodgeSpeedCap : 0) * t.SpeedSlack;
        // No slack without time: a report that claims no ticks may not move at all.
        var slackDistance = ticks > 0 ? Math.Max(slack, 0) : 0;
        var allowed = cap * seconds + slackDistance;
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var horizontal = MathF.Sqrt(dx * dx + dz * dz);
        var verticalCap = t.VerticalSpeedCap * t.SpeedSlack;
        var allowedUp = verticalCap * seconds + slackDistance;
        var dy = to.Y - from.Y;
        var slackUsed = Math.Clamp(Math.Max(horizontal - cap * seconds, MathF.Abs(dy) - verticalCap * seconds), 0, slackDistance);

        var kept = to;
        var clamped = false;
        var vertical = false;
        float speed = 0, capShown = 0;
        if (horizontal > allowed)
        {
            var scale = allowed / horizontal;
            kept = kept with { X = from.X + dx * scale, Z = from.Z + dz * scale };
            clamped = true;
            speed = horizontal / shownSeconds;
            capShown = cap;
        }
        if (MathF.Abs(dy) > allowedUp)
        {
            kept = kept with { Y = from.Y + MathF.CopySign(allowedUp, dy) };
            if (!clamped)
            {
                speed = MathF.Abs(dy) / shownSeconds;
                capShown = verticalCap;
                vertical = true;
            }
            clamped = true;
        }
        return new CapCheck(kept, clamped, speed, capShown, vertical, slackUsed);
    }
}
