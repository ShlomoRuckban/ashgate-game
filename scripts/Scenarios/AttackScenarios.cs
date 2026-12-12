using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Watches the player's attacks frame by frame, so the attack scenarios key off
/// observed phase changes instead of fixed frames, and taps keys in reaction.
/// A key tapped while observing chain tick T reaches gameplay on chain tick T + 2
/// (sent now, it is a press on the next frame, which the tick after that sees).
/// </summary>
internal sealed class AttackWatch
{
    /// <summary>Ticks from observing a state to the tick that sees a key tapped then.</summary>
    public const int InputLatency = 2;

    /// <summary>The player starts 1.5 m in front of the dummy (which stands at z = -3), facing it: within L1's reach once it lunges.</summary>
    public static readonly Vector3 Start = new(0, 0, -1.5f);

    /// <summary>Where the test room's dummy stands.</summary>
    public static readonly Vector3 DummyHome = new(0, 0, -3f);

    /// <summary>An attack that started: on which frame, which step, and the tick of the attack it replaced (-1 when the player was free).</summary>
    public readonly record struct Started(int Frame, ChainStep Step, ChainStep? Previous, int PreviousTick);

    /// <summary>A dodge that started, and the attack and attack tick it cut short (null and -1 when free).</summary>
    public readonly record struct Dodged(int Frame, ChainStep? Attack, int AttackTick);

    private readonly List<(int Frame, string Action)> _releases = [];
    private ChainStep? _step;
    private int _tick = -1;

    public List<Started> Starts { get; } = [];
    public List<Dodged> Dodges { get; } = [];
    public List<HitEvent> Hits { get; } = [];

    public static PlayerController Player(ScenarioContext ctx) => ctx.Get<PlayerController>("Player");
    public static TrainingDummy Dummy(ScenarioContext ctx) => ctx.Get<TrainingDummy>("TrainingDummy");
    public static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    /// <summary>Places the player at <see cref="Start"/> facing the dummy and records every hit the dummy takes from the player.</summary>
    public void Setup(ScenarioContext ctx)
    {
        DodgeSetup.Place(ctx, Start);
        var player = Player(ctx);
        Dummy(ctx).HitReceived += hit =>
        {
            if (hit.AttackerId == player.GetInstanceId()) Hits.Add(hit);
        };
    }

    /// <summary>Records this frame's attack and dodge starts and sends due key releases. Call once per frame, first.</summary>
    public void Observe(ScenarioContext ctx)
    {
        foreach (var (_, action) in _releases.Where(r => r.Frame == ctx.Frame).ToList()) ctx.SendNextFrame(action, false);
        _releases.RemoveAll(r => r.Frame <= ctx.Frame);

        var player = Player(ctx);
        var events = player.LastEvents;
        var chain = player.Motor.Chain;
        if (events.HasFlag(MotorEvents.DodgeStarted)) Dodges.Add(new Dodged(ctx.Frame, _step, _tick));
        // AttackEnded and AttackStarted on one tick is a new chain started on the tick the last attack ran out: still attacking.
        if (events.HasFlag(MotorEvents.AttackStarted) && chain.Step is { } step) Starts.Add(new Started(ctx.Frame, step, _step, _tick));
        _step = chain.Step;
        _tick = chain.Tick;
    }

    /// <summary>Presses <paramref name="action"/> for one frame: gameplay sees it on the tick <see cref="InputLatency"/> after the observed one.</summary>
    public void Tap(ScenarioContext ctx, string action)
    {
        ctx.SendNextFrame(action, true);
        _releases.Add((ctx.Frame + 1, action));
    }

    /// <summary>Calls <paramref name="each"/> on every frame from <paramref name="from"/> to <paramref name="to"/>, after <see cref="Observe"/>.</summary>
    public static void EveryFrame(ScenarioScript s, AttackWatch watch, int from, int to, Action<ScenarioContext> each)
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                watch.Observe(ctx);
                each(ctx);
            }, "watch the attacks");
    }

    public static string Names(IEnumerable<ChainStep> steps) => string.Join(" ", steps.Select(PlayerController.StepName));
}
