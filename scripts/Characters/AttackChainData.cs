using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Attacks;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// A character's basic chains as a text resource (the Warrior's is
/// <c>config/warrior_attacks.tres</c>): the LMB chain, the RMB chain and the
/// attack buffer. Mirrors <see cref="AttackChainTuning"/>, which holds the
/// rules; <see cref="AttackChainTuning.Sanitized"/> fixes bad values.
/// </summary>
public partial class AttackChainData : Resource
{
    /// <summary>Ticks a click waits for the next chain step (<c>AttackBufferTicks</c>).</summary>
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int BufferTicks { get; set; } = new AttackChainTuning().BufferTicks;

    /// <summary>LMB chain, step 1 first; the last one is the finisher.</summary>
    [Export] public AttackFrameData[] Left { get; set; } = [];

    /// <summary>RMB chain, step 1 first; the last one is the finisher.</summary>
    [Export] public AttackFrameData[] Right { get; set; } = [];

    /// <summary>The chains as engine-free data. A missing entry becomes a default attack, with a line in <paramref name="problems"/>.</summary>
    public AttackChainTuning ToTuning(List<string> problems) => new()
    {
        BufferTicks = BufferTicks,
        Left = Chain(Left, "L", problems),
        Right = Chain(Right, "R", problems),
    };

    private static AttackData[] Chain(AttackFrameData?[]? chain, string name, List<string> problems) =>
        (chain ?? []).Select((frame, i) =>
        {
            if (frame is not null) return frame.ToData();
            problems.Add($"{name} chain entry {i + 1} is missing; using a default attack");
            return new AttackData { Id = $"{name}{i + 1}" };
        }).ToArray();
}
