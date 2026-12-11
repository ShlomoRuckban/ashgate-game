using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;

namespace Ashgate.Testing;

/// <summary>
/// Autoload. Does nothing in a normal run. With <c>-- --scenario &lt;name&gt;</c> it
/// loads the scenario's scene, plays its timeline one physics frame at a time,
/// and quits with exit code 0 (pass) or 1 (fail). With
/// <c>--screenshot &lt;dir&gt;</c> it also saves PNGs at the scenario's marked frames
/// (needs a window, so don't pass <c>--headless</c>). <c>--list-scenarios</c>
/// prints every scenario and its expected result.
/// </summary>
public partial class ScenarioRunner : Node
{
    private const string Tag = "[scenario]";

    /// <summary>Frames to wait for the scenario's scene before giving up.</summary>
    private const int LoadTimeoutFrames = 600;

    private enum Phase { Idle, Loading, Running, Finishing }

    private Phase _phase = Phase.Idle;
    private Scenario? _scenario;
    private ScenarioScript? _script;
    private ScenarioContext? _context;
    private string? _screenshotDir;
    private int _loadFrames;
    private int _pendingScreenshots;
    private ulong _lastProcessFrame;
    private readonly HashSet<string> _held = [];

    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();

        if (args.Contains("--list-scenarios"))
        {
            foreach (var s in Scenario.All())
                GD.Print($"SCENARIO {s.Name} {(s.ExpectFailure ? "fail" : "pass")}");
            GetTree().Quit(0);
            return;
        }

        if (!args.Contains("--scenario")) return; // Normal game run.
        var name = ValueAfter(args, "--scenario");

        // Run before every gameplay node in each physics tick, and ignore pause.
        ProcessPhysicsPriority = int.MinValue;
        ProcessMode = ProcessModeEnum.Always;

        if (name is null)
        {
            Abort("--scenario needs a name (see --list-scenarios)");
            return;
        }

        _scenario = Scenario.All().FirstOrDefault(s => s.Name == name);
        if (_scenario is null)
        {
            Abort($"unknown scenario '{name}'. Known: {string.Join(", ", Scenario.All().Select(s => s.Name))}");
            return;
        }

        var shots = ValueAfter(args, "--screenshot");
        if (args.Contains("--screenshot") && string.IsNullOrWhiteSpace(shots))
        {
            Abort("--screenshot needs a directory");
            return;
        }
        if (shots is not null)
        {
            if (DisplayServer.GetName() == "headless")
            {
                Abort("--screenshot needs rendering; run without --headless");
                return;
            }
            _screenshotDir = Path.GetFullPath(shots);
            Directory.CreateDirectory(_screenshotDir);
        }

        _script = new ScenarioScript();
        try
        {
            _scenario.Build(_script);
        }
        catch (Exception e)
        {
            Abort($"{name}: Build threw {e.GetType().Name}: {e.Message}");
            return;
        }
        if (_script.Validate() is { } problem)
        {
            Abort($"{name}: {problem}");
            return;
        }

        GD.Print($"{Tag} {name}: loading {_scenario.ScenePath}");
        _phase = Phase.Loading;
        CallDeferred(MethodName.LoadScene);
    }

    private void LoadScene()
    {
        var err = GetTree().ChangeSceneToFile(_scenario!.ScenePath);
        if (err != Error.Ok) Finish(false, $"could not load {_scenario.ScenePath}: {err}");
    }

    public override void _PhysicsProcess(double delta)
    {
        switch (_phase)
        {
            case Phase.Loading:
                var scene = GetTree().CurrentScene;
                if (scene is not null && scene.SceneFilePath == _scenario!.ScenePath && scene.IsNodeReady())
                {
                    _context = new ScenarioContext(GetTree(), scene);
                    _phase = Phase.Running;
                    RunFrame();
                }
                else if (++_loadFrames > LoadTimeoutFrames)
                {
                    Finish(false, $"scene {_scenario!.ScenePath} did not load within {LoadTimeoutFrames} frames");
                }
                break;
            case Phase.Running:
                // Scripted input is flushed once per rendered frame, so exactly
                // one physics tick must run per rendered frame. --fixed-fps 60
                // guarantees that (and makes delta constant).
                if (Engine.GetProcessFrames() != _lastProcessFrame + 1)
                {
                    Finish(false, $"frame {_context!.Frame + 1}: physics ticks are not in step with rendered frames; run with --fixed-fps 60 (tools/run-scenarios.sh does this)");
                    return;
                }
                _context!.Frame++;
                RunFrame();
                break;
        }
    }

    private void RunFrame()
    {
        _lastProcessFrame = Engine.GetProcessFrames();
        var ctx = _context!;
        foreach (var step in _script!.StepsAt(ctx.Frame).Where(s => !IsInput(s)))
        {
            if (RunStep(step, ctx) is { } failure)
            {
                Finish(false, $"frame {ctx.Frame}: {failure}");
                return;
            }
        }
        if (ctx.Frame >= _script.EndFrame)
        {
            Finish(true, $"{ctx.Frame + 1} frames");
            return;
        }

        // Input for the next frame is sent now. Godot buffers the event and
        // flushes it before the next physics tick, so on frame N gameplay sees
        // IsActionPressed and IsActionJustPressed together, the same as with
        // a real key press, and _Input handlers receive it too.
        foreach (var step in _script.StepsAt(ctx.Frame + 1).Where(IsInput))
        {
            if (RunStep(step, ctx) is { } failure)
            {
                Finish(false, $"frame {step.Frame}: {failure}");
                return;
            }
        }
    }

    private static bool IsInput(ScenarioScript.Step step) =>
        step.Kind is ScenarioScript.StepKind.Press or ScenarioScript.StepKind.Release;

    /// <summary>Runs one step; returns a failure message or null.</summary>
    private string? RunStep(ScenarioScript.Step step, ScenarioContext ctx)
    {
        try
        {
            switch (step.Kind)
            {
                case ScenarioScript.StepKind.Action:
                    step.Run!(ctx);
                    break;
                case ScenarioScript.StepKind.Check:
                    if (!step.Predicate!(ctx)) return $"check failed: {step.Label}";
                    break;
                case ScenarioScript.StepKind.Press:
                case ScenarioScript.StepKind.Release:
                    if (!InputMap.HasAction(step.Label)) return $"no input action '{step.Label}' in the InputMap";
                    var pressed = step.Kind == ScenarioScript.StepKind.Press;
                    SendAction(step.Label, pressed);
                    if (pressed) _held.Add(step.Label);
                    else _held.Remove(step.Label);
                    break;
                case ScenarioScript.StepKind.Screenshot:
                    if (_screenshotDir is not null) Capture(step.Label, ctx.Frame);
                    break;
            }
            return null;
        }
        catch (ScenarioFailure f)
        {
            return $"{step.Label}: {f.Message}";
        }
        catch (Exception e)
        {
            return $"{step.Label} threw {e.GetType().Name}: {e.Message}";
        }
    }

    private async void Capture(string label, int frame)
    {
        _pendingScreenshots++;
        try
        {
            // Wait until this frame has been drawn, then read the window back.
            await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
            var safe = Regex.Replace(label, "[^A-Za-z0-9_-]", "_");
            var file = Path.Combine(_screenshotDir!, $"{_scenario!.Name}_{frame:D4}_{safe}.png");
            var err = GetViewport().GetTexture().GetImage().SavePng(file);
            if (err == Error.Ok) GD.Print($"{Tag} screenshot {file}");
            else GD.PushError($"{Tag} could not save screenshot {file}: {err}");
        }
        finally
        {
            _pendingScreenshots--;
        }
    }

    private async void Finish(bool passed, string detail)
    {
        if (_phase == Phase.Finishing) return;
        _phase = Phase.Finishing;

        foreach (var action in _held) SendAction(action, false);
        _held.Clear();

        while (_pendingScreenshots > 0)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        var line = $"{Tag} {_scenario!.Name}: {(passed ? "PASS" : "FAIL")} ({detail})";
        if (passed) GD.Print(line);
        else GD.PrintErr(line);
        GetTree().Quit(passed ? 0 : 1);
    }

    /// <summary>Fails before any scenario runs (bad arguments or a broken timeline).</summary>
    private void Abort(string message)
    {
        _phase = Phase.Finishing;
        GD.PrintErr($"{Tag} FAIL ({message})");
        GetTree().Quit(1);
    }

    private static void SendAction(string action, bool pressed) =>
        Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = pressed, Strength = pressed ? 1f : 0f });

    private static string? ValueAfter(string[] args, string flag)
    {
        var i = Array.IndexOf(args, flag);
        if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return null;
        return args[i + 1];
    }
}
