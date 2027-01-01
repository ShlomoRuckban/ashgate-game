using Ashgate.Online.Protocol;

namespace Ashgate.Online.Motion;

/// <summary>
/// A move judged against the caps: whether it broke the speed cap or the teleport distance, the distance it covered on the
/// axis group that broke (else the horizontal one), what that group allowed, and the slack distance it used.
/// </summary>
public readonly record struct MoveCheck(bool Broken, bool Teleport, float Distance, float Allowed, float SlackUsed);

public static class MotionRules
{
    public const int TicksPerSecond = 60;

    /// <summary>
    /// Judges a move from <paramref name="from"/> to <paramref name="to"/> over <paramref name="ticks"/> own ticks: horizontally at most
    /// <paramref name="horizontalCap"/> and vertically at most the upward or the downward cap, each times the slack, for that time, plus up to
    /// <paramref name="slack"/> metres (none without time); never further than the teleport distance on either axis group
    /// (<paramref name="teleportDistance"/> when given, else the tuning's).
    /// </summary>
    public static MoveCheck CheckMove(PresencePose from, PresencePose to, int ticks, float horizontalCap, MotionTuning t, float slack,
        float? teleportDistance = null)
    {
        var seconds = Math.Max(ticks, 0) / (float)TicksPerSecond;
        var slackDistance = ticks > 0 ? Math.Max(slack, 0) : 0;
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var horizontal = MathF.Sqrt(dx * dx + dz * dz);
        var dy = to.Y - from.Y;
        var vertical = MathF.Abs(dy);
        var capH = horizontalCap * t.SpeedSlack * seconds;
        var capV = (dy > 0 ? t.UpwardSpeedCap : t.VerticalSpeedCap) * t.SpeedSlack * seconds;
        var slackUsed = Math.Clamp(Math.Max(horizontal - capH, vertical - capV), 0, slackDistance);
        var limit = teleportDistance ?? t.TeleportDistance;
        var teleport = horizontal > limit || vertical > limit;
        if (horizontal > capH + slackDistance) return new MoveCheck(true, teleport, horizontal, capH + slackDistance, slackUsed);
        if (vertical > capV + slackDistance) return new MoveCheck(true, teleport, vertical, capV + slackDistance, slackUsed);
        return new MoveCheck(false, teleport, horizontal, capH + slackDistance, slackUsed);
    }
}
