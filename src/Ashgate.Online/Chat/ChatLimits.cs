using Ashgate.Combat.Players;

namespace Ashgate.Online.Chat;

/// <summary>Chat limits (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record ChatLimits
{
    public const int DefaultMaxMessageChars = 200;
    /// <summary>The wire carries at most this many characters (<see cref="Protocol.ChatWire.MaxTextBytes"/>).</summary>
    public const int MaxMaxMessageChars = 500;
    /// <summary>5 lines per 10 s (estimate).</summary>
    public const int DefaultMaxPerWindow = 5;
    public const int MaxMaxPerWindow = 100;
    public const int DefaultRateWindowTicks = 10 * MpTuning.TicksPerSecond;
    public const int MaxRateWindowTicks = 10 * 60 * MpTuning.TicksPerSecond;
    /// <summary>10 commands per 10 s (estimate), counted apart from chat lines.</summary>
    public const int DefaultMaxCommandsPerWindow = 10;
    public const int MaxMaxCommandsPerWindow = 100;
    public const int DefaultCommandWindowTicks = 10 * MpTuning.TicksPerSecond;
    /// <summary>Enough for the marks real scripts stack on one character (estimate).</summary>
    public const int DefaultMaxCombiningMarks = 4;
    public const int MaxMaxCombiningMarks = 16;
    /// <summary>Metres (estimate).</summary>
    public const float DefaultNearbyRange = 30f;
    public const float MaxNearbyRange = 1000f;

    /// <summary>Characters (Unicode scalar values) a line may hold after its outer whitespace is trimmed.</summary>
    public int MaxMessageChars { get; init; } = DefaultMaxMessageChars;

    /// <summary>Chat lines (refused ones included, commands not) one player may send within <see cref="RateWindowTicks"/>.</summary>
    public int MaxPerWindow { get; init; } = DefaultMaxPerWindow;

    public int RateWindowTicks { get; init; } = DefaultRateWindowTicks;

    /// <summary><c>/</c> commands (refused ones included) one player may send within <see cref="CommandWindowTicks"/>.</summary>
    public int MaxCommandsPerWindow { get; init; } = DefaultMaxCommandsPerWindow;

    public int CommandWindowTicks { get; init; } = DefaultCommandWindowTicks;

    /// <summary>Combining marks in a row (on one character) a line may hold; more are refused.</summary>
    public int MaxCombiningMarks { get; init; } = DefaultMaxCombiningMarks;

    /// <summary>In town, a nearby line reaches the players at most this far from the sender, the edge included.</summary>
    public float NearbyRange { get; init; } = DefaultNearbyRange;

    public ChatLimits Sanitized() => new()
    {
        MaxMessageChars = Clamp(MaxMessageChars, DefaultMaxMessageChars, MaxMaxMessageChars),
        MaxPerWindow = Clamp(MaxPerWindow, DefaultMaxPerWindow, MaxMaxPerWindow),
        RateWindowTicks = Clamp(RateWindowTicks, DefaultRateWindowTicks, MaxRateWindowTicks),
        MaxCommandsPerWindow = Clamp(MaxCommandsPerWindow, DefaultMaxCommandsPerWindow, MaxMaxCommandsPerWindow),
        CommandWindowTicks = Clamp(CommandWindowTicks, DefaultCommandWindowTicks, MaxRateWindowTicks),
        MaxCombiningMarks = Clamp(MaxCombiningMarks, DefaultMaxCombiningMarks, MaxMaxCombiningMarks),
        NearbyRange = float.IsFinite(NearbyRange) && NearbyRange > 0f ? Math.Min(NearbyRange, MaxNearbyRange) : DefaultNearbyRange,
    };

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
