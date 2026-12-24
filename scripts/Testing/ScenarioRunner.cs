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
/// and quits with exit code 0 (pass) or 1 (fail). Any engine or script error
/// logged during the run fails it. With <c>--screenshot &lt;dir&gt;</c> it also saves
/// PNGs at the scenario's marked frames (needs a window, so don't pass
/// <c>--headless</c>). <c>--list-scenarios</c> prints every scenario and its
/// expected result.
/// </summary>
public partial class ScenarioRunner : Node
{
    private const string Tag = "[scenario]";

    /// <summary>Frames to wait for the scenario's scene before giving up.</summary>
    private const int LoadTimeoutFrames = 600;

    /// <summary>Global RNG seed, so scenarios that touch randomness repeat exactly.</summary>
    public const ulong RandomSeed = 1;

    /// <summary>Device id on scripted mouse events, to tell them from the real mouse.</summary>
    public const int ScriptedDevice = 0x5CE7;

    private enum Phase { Idle, Loading, Running, Finishing }

    private Phase _phase = Phase.Idle;
    private Scenario? _scenario;
    private ScenarioScript? _script;
    private ScenarioContext? _context;
    private ScenarioErrorLogger? _errors;
    private string? _screenshotDir;
    private bool _loadRequested;
    private ulong _bootSceneId;
    private int _loadFrames;
    private int _pendingScreenshots;
    private ulong _lastProcessFrame;
    private readonly HashSet<string> _held = [];

    /// <summary>
    /// True in a scenario run or a scenario listing (a test or tool run): game code then skips the player's own files
    /// and real services. Game code uses this instead of reading the flags itself.
    /// </summary>
    public static bool IsTestRun => OS.GetCmdlineUserArgs() is var args && (args.Contains("--scenario") || args.Contains("--list-scenarios"));

    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();

        if (args.Contains("--list-scenarios"))
        {
            try
            {
                foreach (var s in Scenario.All())
                    GD.Print($"SCENARIO {s.Name} {(s.ExpectFailure ? "fail" : "pass")}");
                GetTree().Quit(0);
            }
            catch (Exception e)
            {
                Abort(e.Message);
            }
            return;
        }

        if (!args.Contains("--scenario"))
        {
            SetProcessInput(false); // Normal game run.
            return;
        }

        // Run before every gameplay node in each physics tick, and ignore pause.
        ProcessPhysicsPriority = int.MinValue;
        ProcessMode = ProcessModeEnum.Always;

        // Any error the engine logs from here on fails the scenario, so the
        // exit code alone can be trusted (Godot logs exceptions thrown in node
        // callbacks instead of crashing).
        _errors = new ScenarioErrorLogger();
        OS.AddLogger(_errors);

        var name = ValueAfter(args, "--scenario");
        if (name is null)
        {
            Abort("--scenario needs a name (see --list-scenarios)");
            return;
        }

        IReadOnlyList<Scenario> all;
        try
        {
            all = Scenario.All();
        }
        catch (Exception e)
        {
            Abort(e.Message);
            return;
        }

        _scenario = all.FirstOrDefault(s => s.Name == name);
        if (_scenario is null)
        {
            Abort($"unknown scenario '{name}'. Known: {string.Join(", ", all.Select(s => s.Name))}");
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

        GD.Seed(RandomSeed);
        GD.Print($"{Tag} {name}: loading {_scenario.ScenePath} (seed {RandomSeed})");
        _phase = Phase.Loading;
        CallDeferred(MethodName.LoadScene);
    }

    private void LoadScene()
    {
        // The main scene booted before this ran. Remember it, so a scenario on
        // Main.tscn waits for its own fresh instance instead of the boot one.
        _bootSceneId = GetTree().CurrentScene?.GetInstanceId() ?? 0;
        _loadRequested = true;
        // Every scenario starts from the default skill progress and an empty inventory, whatever the boot scene's player did with them.
        Ashgate.Skills.SkillSession.Reset();
        Ashgate.Items.LootSession.Reset();
        var err = SceneCache.ChangeTo(GetTree(), _scenario!.ScenePath);
        if (err != Error.Ok) Finish(false, $"could not load {_scenario.ScenePath}: {err}");
    }

    public override void _PhysicsProcess(double delta)
    {
        switch (_phase)
        {
            case Phase.Loading:
                var scene = GetTree().CurrentScene;
                if (_loadRequested && scene is not null && scene.GetInstanceId() != _bootSceneId
                    && scene.SceneFilePath == _scenario!.ScenePath && scene.IsNodeReady())
                {
                    _context = new ScenarioContext(GetTree(), scene)
                    {
                        SendNextFrame = (action, pressed) =>
                        {
                            if (!InputMap.HasAction(action)) ScenarioContext.Fail($"no input action '{action}' in the InputMap");
                            SendAction(action, pressed);
                            if (pressed) _held.Add(action);
                            else _held.Remove(action);
                        },
                        LoggedContaining = _errors!.LoggedContaining,
                    };
                    var ctx = _context;
                    ctx.ScreenshotHandler = label => { if (_screenshotDir is not null) Capture(label, ctx.Frame + 1); };
                    _phase = Phase.Running;
                    RunFrame();
                }
                else if (_errors!.FirstError is { } loadError)
                {
                    Finish(false, $"error while loading: {loadError}");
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

        // An error logged during the previous tick (gameplay ran after us).
        if (_errors!.FirstError is { } error)
        {
            Finish(false, $"frame {ctx.Frame}: error logged: {error}");
            return;
        }

        foreach (var step in _script!.StepsAt(ctx.Frame).Where(s => !IsSentEarly(s)))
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

        // Input and screenshots for the next frame are sent now.
        // Input: Godot buffers the event and flushes it before the next physics
        // tick, so on frame N gameplay sees IsActionPressed and
        // IsActionJustPressed together, like a real key, and _Input gets it.
        // Screenshot: this frame is drawn after gameplay's tick, so the image
        // shows the state that Check on the next frame sees.
        foreach (var step in _script.StepsAt(ctx.Frame + 1).Where(IsSentEarly))
        {
            if (RunStep(step, ctx) is { } failure)
            {
                Finish(false, $"frame {step.Frame}: {failure}");
                return;
            }
        }
    }

    private static bool IsSentEarly(ScenarioScript.Step step) => ScenarioScript.IsSentEarly(step.Kind);

    /// <summary>Runs one step; returns a failure message or null.</summary>
    private string? RunStep(ScenarioScript.Step step, ScenarioContext ctx)
    {
        try
        {
            switch (step.Kind)
            {
                case ScenarioScript.StepKind.Action:
                case ScenarioScript.StepKind.MouseMotion:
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
                    if (_screenshotDir is not null) Capture(step.Label, step.Frame);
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
            // Wait until the current frame has been drawn, then read the window back.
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

        // At shutdown Godot disposes only the C# wrappers the GC hasn't collected yet; one collected but not yet
        // finalized keeps its shape alive, reported as a leaked RID. So free the scene and finish its finalizers here.
        if (GetTree().CurrentScene is { } scene)
        {
            scene.QueueFree();
            while (IsInstanceValid(scene))
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        // Errors logged during the last tick, while saving screenshots or while freeing the scene.
        if (passed && _errors!.FirstError is { } error)
        {
            passed = false;
            detail = $"error logged: {error}";
        }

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

    public override void _Input(InputEvent @event)
    {
        // In a windowed (screenshot) run, the real mouse would turn the camera.
        if (_phase != Phase.Idle && @event is InputEventMouseMotion && @event.Device != ScriptedDevice)
            GetViewport().SetInputAsHandled();
    }

    /// <summary>Sends a scripted mouse move of <paramref name="relative"/> pixels.</summary>
    public static void SendMouseMotion(Vector2 relative) =>
        Input.ParseInputEvent(new InputEventMouseMotion { Relative = relative, ScreenRelative = relative, Device = ScriptedDevice });

    private static void SendAction(string action, bool pressed) =>
        Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = pressed, Strength = pressed ? 1f : 0f });

    private static string? ValueAfter(string[] args, string flag)
    {
        var i = Array.IndexOf(args, flag);
        if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return null;
        return args[i + 1];
    }
}
