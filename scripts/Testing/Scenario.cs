using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Ashgate.Testing;

/// <summary>
/// A scripted gameplay test. Subclasses are found by reflection, so adding a
/// class is enough to register a scenario. See "Scenarios" in CLAUDE.md.
/// </summary>
public abstract class Scenario
{
    /// <summary>Name used on the command line: <c>-- --scenario &lt;name&gt;</c>.</summary>
    public abstract string Name { get; }

    /// <summary>Scene loaded before frame 0.</summary>
    public virtual string ScenePath => "res://scenes/Main.tscn";

    /// <summary>
    /// Harness self-tests that prove a failure is reported set this to true.
    /// The runner still exits 1 for them; <c>tools/run-scenarios.sh</c> counts
    /// that as the expected result.
    /// </summary>
    public virtual bool ExpectFailure => false;

    /// <summary>
    /// Frames run at real time (60 a second), as a bot's do, instead of as fast as the machine allows: for a scenario whose game
    /// reports to a server that counts its own ticks against real time (a networked dungeon).
    /// </summary>
    public virtual bool RealTime => false;

    /// <summary>
    /// Harness self-tests that prove a setup error is reported set this to true: the runner exits 2 for them and
    /// <c>tools/run-scenarios.sh</c> counts that, with the runner's ERROR line, as the expected result.
    /// </summary>
    public virtual bool ExpectSetupError => false;

    /// <summary>
    /// With <see cref="ExpectSetupError"/>: text the runner's ERROR detail must contain, so a self-test can't pass on
    /// another setup error. The runner turns an ERROR without it into a FAIL. Required with
    /// <see cref="ExpectSetupError"/>: <see cref="All"/> refuses a self-test that expects a setup error without it.
    /// </summary>
    public virtual string? ExpectedErrorDetail => null;

    /// <summary>
    /// With <see cref="ExpectFailure"/>: text the runner's FAIL detail must contain, so a self-test can't pass on
    /// another failure. The runner rewrites a FAIL without it so it no longer reads as a failed check. Required with
    /// <see cref="ExpectFailure"/>: <see cref="All"/> refuses a self-test that expects a failure without it.
    /// </summary>
    public virtual string? ExpectedFailDetail => null;

    /// <summary>Describes the scenario's timeline. Called once before the scene loads.</summary>
    public abstract void Build(ScenarioScript script);

    /// <summary>
    /// Every scenario in the game assembly, sorted by name (bot routines are
    /// not scenarios). Throws if a name is used twice or isn't
    /// lower_snake_case, so a copied class can't silently shadow another.
    /// </summary>
    public static IReadOnlyList<Scenario> All()
    {
        var all = typeof(Scenario).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(Scenario).IsAssignableFrom(t) && !typeof(BotRoutine).IsAssignableFrom(t))
            .Select(t => (Scenario)Activator.CreateInstance(t)!)
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
        foreach (var s in all.Where(s => !ValidName.IsMatch(s.Name)))
            throw new InvalidOperationException($"scenario name '{s.Name}' ({s.GetType().Name}) must be lower_snake_case");
        foreach (var dup in all.GroupBy(s => s.Name).Where(g => g.Count() > 1))
            throw new InvalidOperationException($"scenario name '{dup.Key}' is used by {string.Join(" and ", dup.Select(s => s.GetType().Name))}");
        // tools/run-scenarios.sh accepts any failed check, timed-out wait or ERROR line for a self-test; only these texts pin the cause.
        foreach (var s in all.Where(s => s.ExpectFailure && string.IsNullOrEmpty(s.ExpectedFailDetail)))
            throw new InvalidOperationException($"scenario '{s.Name}' ({s.GetType().Name}) expects a failure but names no ExpectedFailDetail");
        foreach (var s in all.Where(s => s.ExpectSetupError && string.IsNullOrEmpty(s.ExpectedErrorDetail)))
            throw new InvalidOperationException($"scenario '{s.Name}' ({s.GetType().Name}) expects a setup error but names no ExpectedErrorDetail");
        return all;
    }

    private static readonly Regex ValidName = new("^[a-z0-9_]+$");
}

/// <summary>Thrown by <see cref="ScenarioContext.Fail"/> to fail the running scenario.</summary>
public sealed class ScenarioFailure(string message) : Exception(message);

/// <summary>Thrown by <see cref="ScenarioContext.SetupError"/>: the scenario couldn't set up what it tests (an ERROR, not a pass or fail).</summary>
public sealed class ScenarioSetupError(string message) : Exception(message);

/// <summary>
/// A frame-indexed timeline. Frame 0 runs right after the scene is ready and
/// before any gameplay physics tick; steps at frame N see the game after N
/// physics ticks. Steps on the same frame run in the order they were added.
/// </summary>
public sealed class ScenarioScript
{
    public enum StepKind { Action, Press, Release, MouseMotion, Check, Screenshot, Wait }

    public sealed record Step(int Frame, StepKind Kind, string Label, Action<ScenarioContext>? Run, Func<ScenarioContext, bool>? Predicate,
        double TimeoutSeconds = 0, bool Setup = false, Func<bool>? SetupWhile = null);

    private readonly List<Step> _steps = [];
    private int? _endFrame;

    public IReadOnlyList<Step> Steps => _steps;

    /// <summary>The last frame. Defaults to the frame of the last step.</summary>
    public int EndFrame => _endFrame ?? (_steps.Count == 0 ? 0 : _steps.Max(s => s.Frame));

    /// <summary>Runs arbitrary code. Call <see cref="ScenarioContext.Fail"/> to fail with a message.</summary>
    public ScenarioScript At(int frame, Action<ScenarioContext> action, string label = "action") =>
        Add(new Step(frame, StepKind.Action, label, action, null));

    /// <summary>
    /// Presses an input action (from the project's InputMap) and holds it. On
    /// <paramref name="frame"/> gameplay sees it pressed and just pressed, like
    /// a real key. Input steps start at frame 1. A Press and Release on the
    /// same frame is a tap shorter than a frame: just pressed and just released
    /// are both true, and IsActionPressed is false.
    /// </summary>
    public ScenarioScript Press(int frame, string action) =>
        Add(new Step(frame, StepKind.Press, action, null, null));

    public ScenarioScript Release(int frame, string action) =>
        Add(new Step(frame, StepKind.Release, action, null, null));

    /// <summary>Presses at <paramref name="frame"/> and releases <paramref name="holdFrames"/> frames later.</summary>
    public ScenarioScript Tap(int frame, string action, int holdFrames = 1)
    {
        if (holdFrames < 1) throw new ArgumentOutOfRangeException(nameof(holdFrames), "Hold at least one frame.");
        return Press(frame, action).Release(frame + holdFrames, action);
    }

    /// <summary>
    /// Moves the mouse by <paramref name="relative"/> pixels (an
    /// <c>InputEventMouseMotion</c>). Like a press, it is delivered just before
    /// <paramref name="frame"/>'s physics tick, so input handlers have seen it
    /// on that frame. Starts at frame 1. During a scenario, real mouse motion
    /// is swallowed so it can't disturb the script.
    /// </summary>
    public ScenarioScript MouseMotion(int frame, Godot.Vector2 relative) =>
        Add(new Step(frame, StepKind.MouseMotion, $"mouse {relative}", _ => ScenarioRunner.SendMouseMotion(relative), null));

    /// <summary>
    /// Holds the timeline on <paramref name="frame"/> until the predicate is true, checked once per physics tick (the
    /// game keeps running meanwhile), for something outside the game's clock such as another process. After
    /// <paramref name="timeoutSeconds"/> of real time it fails, or, with <paramref name="setup"/>, ends the scenario as
    /// an ERROR (the setup didn't work, so nothing was tested). Later frame numbers then count scenario steps, not
    /// physics ticks since the scene loaded.
    /// </summary>
    public ScenarioScript WaitUntil(int frame, string description, Func<ScenarioContext, bool> predicate, double timeoutSeconds, bool setup = false)
    {
        if (timeoutSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds), "Wait for a positive time.");
        return Add(new Step(frame, StepKind.Wait, description, null, predicate, timeoutSeconds, setup));
    }

    /// <summary>
    /// As <see cref="WaitUntil(int, string, Func{ScenarioContext, bool}, double, bool)"/>, but a timeout is a setup
    /// ERROR only while <paramref name="setupWhile"/> is true when it happens, and a failure after that.
    /// </summary>
    public ScenarioScript WaitUntil(int frame, string description, Func<ScenarioContext, bool> predicate, double timeoutSeconds, Func<bool> setupWhile)
    {
        if (timeoutSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds), "Wait for a positive time.");
        return Add(new Step(frame, StepKind.Wait, description, null, predicate, timeoutSeconds, SetupWhile: setupWhile));
    }

    /// <summary>Fails the scenario with <paramref name="description"/> if the predicate is false.</summary>
    public ScenarioScript Check(int frame, string description, Func<ScenarioContext, bool> predicate) =>
        Add(new Step(frame, StepKind.Check, description, null, predicate));

    /// <summary>
    /// In screenshot mode, saves a PNG showing the state that a Check on the
    /// same frame sees. Ignored otherwise. Starts at frame 1.
    /// It is captured when frame N - 1 is drawn, before frame N's At and WaitUntil steps run, so it never shows what
    /// they do: for a state such a step reaches, put it on a later frame or call ctx.Screenshot from the step.
    /// </summary>
    public ScenarioScript Screenshot(int frame, string label) =>
        Add(new Step(frame, StepKind.Screenshot, label, null, null));

    /// <summary>Sets the last frame. The scenario passes if it gets there without a failed step.</summary>
    public ScenarioScript End(int frame)
    {
        if (frame < 0) throw new ArgumentOutOfRangeException(nameof(frame));
        _endFrame = frame;
        return this;
    }

    /// <summary>Steps of one frame, in the order they were added.</summary>
    public IEnumerable<Step> StepsAt(int frame) => _steps.Where(s => s.Frame == frame);

    /// <summary>Returns a problem with the timeline, or null when it is valid.</summary>
    public string? Validate()
    {
        if (_steps.Count == 0) return "the scenario has no steps";
        var late = _steps.FirstOrDefault(s => s.Frame > EndFrame);
        if (late is not null) return $"step '{late.Label}' at frame {late.Frame} is after End({EndFrame})";
        var early = _steps.FirstOrDefault(s => s.Frame == 0 && IsSentEarly(s.Kind));
        return early is null ? null : $"{early.Kind} step '{early.Label}' is at frame 0; input and screenshots start at frame 1";
    }

    /// <summary>
    /// Steps the runner issues one tick ahead so they land on their frame:
    /// input (buffered until the next tick) and screenshots (drawn after
    /// gameplay's tick).
    /// </summary>
    public static bool IsSentEarly(StepKind kind) => kind is StepKind.Press or StepKind.Release or StepKind.MouseMotion or StepKind.Screenshot;

    private ScenarioScript Add(Step step)
    {
        if (step.Frame < 0) throw new ArgumentOutOfRangeException(nameof(step), "Frames start at 0.");
        _steps.Add(step);
        return this;
    }
}
