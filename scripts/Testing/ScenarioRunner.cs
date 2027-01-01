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
/// expected result. With <c>-- --bot &lt;name&gt;</c> it plays a <see cref="BotRoutine"/>
/// the same way, as a bot child of another scenario (its lines tagged <c>[bot]</c>).
/// </summary>
public partial class ScenarioRunner : Node
{
    private static readonly string Tag = IsBotRun ? BotArgs.Tag : "[scenario]";

    /// <summary>
    /// A bot's frame time (60 Hz, like the server). <c>--fixed-fps</c> skips the engine's frame delay, so a bot paces
    /// itself to real time; otherwise it would spin a core and tick about ten times faster than the server.
    /// </summary>
    private const ulong BotFrameUsec = 1_000_000 / 60;

    /// <summary>The slice a bot sleeps between services of its connections while it waits for its next frame.</summary>
    private const ulong BotSliceUsec = 1000;

    /// <summary>
    /// Called in a bot run while it waits for its next frame, about once a millisecond, so its connections can send and
    /// hand on packets as they come due instead of once a frame (debug glue, see <c>ClientConnection.Service</c>).
    /// </summary>
    public static event Action? BetweenFrames;

    /// <summary>True while <see cref="BetweenFrames"/> runs, for the check that gameplay sees nothing then.</summary>
    public static bool IsBetweenFrames { get; private set; }

    private bool _botRun;
    private ulong _nextFrameUsec;
    private ShortSleep? _sleep;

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

    /// <summary>The step of the current frame to go on from: a WaitUntil holds the frame there.</summary>
    private int _resumeIndex;
    private ulong? _waitStartedMs;
    private System.Diagnostics.Process? _parent;
    private volatile bool _stopAsked;

    /// <summary>Stopped: a bot its scenario asked to stop before its routine ended (exit code 0, never read as a pass).</summary>
    private enum Outcome { Pass, Fail, Error, Stopped }

    /// <summary>The implicit check on child processes: an engine error a server or bot logs fails the scenario like a failed check.</summary>
    private const string ChildErrorCheck = "check failed: no child process logged an engine error";

    /// <summary>The implicit check on bots: one that failed or went away fails the scenario, unless it may (<see cref="BotProcess.MayEndEarly"/>).</summary>
    private const string BotEndedCheck = "check failed: no bot failed or went away";

    /// <summary>Exit code of a scenario that couldn't set up what it tests, or left a child process running.</summary>
    public const int ErrorExitCode = 2;

    /// <summary>
    /// True in a scenario run or a scenario listing (a test or tool run): game code then skips the player's own files
    /// and real services. Game code uses this instead of reading the flags itself.
    /// </summary>
    public static bool IsTestRun => OS.GetCmdlineUserArgs() is var args && (args.Contains("--scenario") || args.Contains("--list-scenarios") || BotArgs.IsBotRun(args));

    /// <summary>True in a bot run (<c>-- --bot</c>), a test run too.</summary>
    public static bool IsBotRun => BotArgs.IsBotRun(OS.GetCmdlineUserArgs());

    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();

        if (args.Contains("--list-scenarios"))
        {
            try
            {
                foreach (var s in Scenario.All())
                    GD.Print($"SCENARIO {s.Name} {(s.ExpectSetupError ? "error" : s.ExpectFailure ? "fail" : "pass")}");
                GetTree().Quit(0);
            }
            catch (Exception e)
            {
                Abort(e.Message);
            }
            return;
        }

        var botRun = BotArgs.IsBotRun(args);
        if (!args.Contains("--scenario") && !botRun)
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

        var name = ValueAfter(args, botRun ? BotArgs.Bot : "--scenario");
        if (name is null)
        {
            Abort(botRun ? "--bot needs a routine name" : "--scenario needs a name (see --list-scenarios)");
            return;
        }

        IReadOnlyList<Scenario> all;
        try
        {
            all = botRun ? BotRoutine.All() : Scenario.All();
        }
        catch (Exception e)
        {
            Abort(e.Message);
            return;
        }

        _scenario = all.FirstOrDefault(s => s.Name == name);
        if (_scenario is null)
        {
            Abort($"unknown {(botRun ? "bot routine" : "scenario")} '{name}'. Known: {string.Join(", ", all.Select(s => s.Name))}");
            return;
        }

        if (botRun)
        {
            _botRun = true;
            _sleep = new ShortSleep();
            if (!_sleep.Fine) GD.Print($"{Tag} no high-resolution timer: a bot serves its connections once a frame");
            // Its scenario asks it to stop with a line on standard input, so a verdict it is printing isn't cut off by a kill.
            new System.Threading.Thread(ReadStopRequests) { IsBackground = true, Name = "bot stop requests" }.Start();
            // A bot outlives no scenario: it ends when the run that started it does (checked once a frame).
            if (Ashgate.Online.OnlineArgs.ParentPid(args) is { } parentPid)
            {
                try
                {
                    _parent = parentPid > 0 ? System.Diagnostics.Process.GetProcessById(parentPid) : throw new ArgumentException("not a number");
                }
                catch (ArgumentException)
                {
                    Abort($"parent process {parentPid} is not running");
                    return;
                }
            }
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

        if (!botRun && _scenario.RealTime) _sleep = new ShortSleep();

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
        // Before the pacing, so a bot whose parent was killed or that was asked to stop ends even if a handler between frames throws.
        if (_parent is { HasExited: true } && _phase is Phase.Loading or Phase.Running)
        {
            Finish(false, $"the parent process {_parent.Id} exited");
            return;
        }
        if (_stopAsked && _phase is Phase.Loading or Phase.Running)
        {
            Finish(Outcome.Stopped, $"frame {_context?.Frame ?? 0}: stopped by its scenario");
            return;
        }
        if ((_botRun || _scenario?.RealTime == true) && _phase is Phase.Loading or Phase.Running && PaceBotFrame() is { } thrown)
        {
            Finish(false, $"frame {_context?.Frame ?? 0}: a handler between frames threw {thrown.GetType().Name}: {thrown.Message}");
            return;
        }
        ScenarioChildren.PumpAll();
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
                // A WaitUntil holds the frame: the game ticks on, the timeline doesn't.
                if (_waitStartedMs is null) _context!.Frame++;
                RunFrame();
                break;
        }
    }

    /// <summary>
    /// Waits until this bot frame's real-time start, serving its connections meanwhile; returns what a handler threw (the
    /// bot then fails instead of spinning without its sleep), or null.
    /// </summary>
    private Exception? PaceBotFrame()
    {
        var now = Time.GetTicksUsec();
        // Too far behind (a slow load) starts the clock again instead of racing to catch up.
        if (_nextFrameUsec == 0 || now > _nextFrameUsec + 10 * BotFrameUsec) _nextFrameUsec = now;
        while ((now = Time.GetTicksUsec()) < _nextFrameUsec)
        {
            IsBetweenFrames = true;
            try
            {
                BetweenFrames?.Invoke();
            }
            catch (Exception e)
            {
                return e;
            }
            finally
            {
                IsBetweenFrames = false;
            }
            _sleep!.Sleep(Math.Min(BotSliceUsec, _nextFrameUsec - now));
        }
        _nextFrameUsec += BotFrameUsec;
        return null;
    }

    private static readonly HashSet<string> Signals = new(StringComparer.Ordinal);

    /// <summary>
    /// In a bot run: whether its scenario sent <c>signal &lt;name&gt;</c> on standard input, so a routine can hold at a point
    /// until the scenario checked the server (the <c>login_join</c> bot waits for <c>leave</c>).
    /// </summary>
    public static bool HasSignal(string name)
    {
        lock (Signals) return Signals.Contains(name);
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
        if (ScenarioChildren.FirstUnexpectedEngineError() is { } childError)
        {
            Finish(false, $"frame {ctx.Frame}: {ChildErrorCheck} ({childError})");
            return;
        }
        if (ScenarioChildren.FirstEndedBot() is { } endedBot)
        {
            // A bot that couldn't set up tested nothing, so neither did this scenario.
            if (endedBot.Setup) Finish(Outcome.Error, $"frame {ctx.Frame}: a bot couldn't set up its routine ({endedBot.Description})");
            else Finish(false, $"frame {ctx.Frame}: {BotEndedCheck} ({endedBot.Description})");
            return;
        }

        var steps = _script!.StepsAt(ctx.Frame).Where(s => !IsSentEarly(s)).ToList();
        for (var i = _resumeIndex; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Kind == ScenarioScript.StepKind.Wait)
            {
                if (Wait(step, ctx) is not { } waitDone)
                {
                    _resumeIndex = i;
                    return;
                }
                if (waitDone.Message is { } timedOut)
                {
                    Finish(waitDone.Outcome, $"frame {ctx.Frame}: {timedOut}");
                    return;
                }
                continue;
            }
            if (RunStep(step, ctx) is { } failure)
            {
                Finish(failure.Outcome, $"frame {ctx.Frame}: {failure.Message}");
                return;
            }
        }
        _resumeIndex = 0;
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
                Finish(failure.Outcome, $"frame {step.Frame}: {failure.Message}");
                return;
            }
        }
    }

    private static bool IsSentEarly(ScenarioScript.Step step) => ScenarioScript.IsSentEarly(step.Kind);

    /// <summary>
    /// One check of a WaitUntil: null while still waiting; a result with no message once the predicate holds; a
    /// failure (or, for a setup wait, an error) once the real-time limit passed.
    /// </summary>
    private (string? Message, Outcome Outcome)? Wait(ScenarioScript.Step step, ScenarioContext ctx)
    {
        _waitStartedMs ??= Time.GetTicksMsec();
        bool done;
        try
        {
            done = step.Predicate!(ctx);
        }
        catch (ScenarioSetupError e)
        {
            _waitStartedMs = null;
            return ($"{step.Label}: {e.Message}", Outcome.Error);
        }
        catch (ScenarioFailure e)
        {
            _waitStartedMs = null;
            return ($"{step.Label}: {e.Message}", Outcome.Fail);
        }
        catch (Exception e)
        {
            _waitStartedMs = null;
            return ($"{step.Label} threw {e.GetType().Name}: {e.Message}", Outcome.Fail);
        }
        // Real time on purpose: the wait is for another process, which runs at its own pace, not the scenario's.
        var waited = (Time.GetTicksMsec() - _waitStartedMs.Value) / 1000.0;
        if (done)
        {
            _waitStartedMs = null;
            return (null, Outcome.Pass);
        }
        if (waited < step.TimeoutSeconds) return null;
        _waitStartedMs = null;
        var setup = step.SetupWhile?.Invoke() ?? step.Setup;
        return ($"timed out after {step.TimeoutSeconds:0.#} s waiting for: {step.Label}", setup ? Outcome.Error : Outcome.Fail);
    }

    /// <summary>Runs one step; returns a failure (or a setup error) or null.</summary>
    private (string Message, Outcome Outcome)? RunStep(ScenarioScript.Step step, ScenarioContext ctx)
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
                    if (!step.Predicate!(ctx)) return ($"check failed: {step.Label}", Outcome.Fail);
                    break;
                case ScenarioScript.StepKind.Press:
                case ScenarioScript.StepKind.Release:
                    if (!InputMap.HasAction(step.Label)) return ($"no input action '{step.Label}' in the InputMap", Outcome.Fail);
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
        catch (ScenarioSetupError s)
        {
            return ($"{step.Label}: {s.Message}", Outcome.Error);
        }
        catch (ScenarioFailure f)
        {
            return ($"{step.Label}: {f.Message}", Outcome.Fail);
        }
        catch (Exception e)
        {
            return ($"{step.Label} threw {e.GetType().Name}: {e.Message}", Outcome.Fail);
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

    private void Finish(bool passed, string detail) => Finish(passed ? Outcome.Pass : Outcome.Fail, detail);

    private async void Finish(Outcome outcome, string detail)
    {
        if (_phase == Phase.Finishing) return;
        _phase = Phase.Finishing;
        // Before anything that awaits, so a child is stopped even if this run is cut short now.
        var (leftRunning, childError, failedBot) = ScenarioChildren.StopAll();
        // A FAIL or ERROR is final (only a pass can still turn), and a bot's parent may kill it during the shutdown
        // below, so a bot prints it now.
        var printed = _botRun && outcome != Outcome.Pass;
        if (printed) GD.PrintErr($"{Tag} {_scenario!.Name}: {outcome.ToString().ToUpperInvariant()} ({detail})");
        _parent?.Dispose();
        _sleep?.Dispose();
        _sleep = null;
        _parent = null;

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
        if (outcome == Outcome.Pass && _errors!.FirstError is { } error)
        {
            outcome = Outcome.Fail;
            detail = $"error logged: {error}";
        }
        else if (outcome == Outcome.Pass && childError is not null)
        {
            outcome = Outcome.Fail;
            detail = $"frame {_context?.Frame ?? 0}: {ChildErrorCheck} ({childError})";
        }
        // A bot's FAIL or ERROR read only by the last pump, or while it was still shutting down.
        else if (outcome == Outcome.Pass && failedBot is { } bot)
        {
            outcome = bot.Setup ? Outcome.Error : Outcome.Fail;
            detail = bot.Setup
                ? $"frame {_context?.Frame ?? 0}: a bot couldn't set up its routine ({bot.Description})"
                : $"frame {_context?.Frame ?? 0}: {BotEndedCheck} ({bot.Description})";
        }

        if (outcome == Outcome.Error && _scenario!.ExpectSetupError && _scenario.ExpectedErrorDetail is { } want
            && !detail.Contains(want, StringComparison.Ordinal))
        {
            outcome = Outcome.Fail;
            detail = $"ended as an ERROR without the expected \"{want}\": {detail}";
        }
        else if (outcome == Outcome.Fail && _scenario!.ExpectFailure && _scenario.ExpectedFailDetail is { } wantFail
            && !detail.Contains(wantFail, StringComparison.Ordinal))
        {
            detail = $"failed without the expected \"{wantFail}\": {detail}";
        }

        var line = $"{Tag} {_scenario!.Name}: {outcome.ToString().ToUpperInvariant()} ({detail})";
        if (outcome == Outcome.Pass) GD.Print(line);
        else if (!printed) GD.PrintErr(line);
        // A child left running is a harness error, whatever the scenario's result.
        foreach (var pid in leftRunning) GD.PrintErr($"{Tag} LEFT RUNNING: child pid {pid}");
        var code = leftRunning.Count > 0 || outcome == Outcome.Error ? ErrorExitCode : outcome is Outcome.Pass or Outcome.Stopped ? 0 : 1;
        GetTree().Quit(code);
    }

    private void ReadStopRequests()
    {
        try
        {
            while (Console.In.ReadLine() is { } line)
            {
                var text = line.Trim();
                if (text == BotArgs.StopLine) _stopAsked = true;
                else if (text.StartsWith(BotArgs.SignalPrefix, StringComparison.Ordinal) && text.Length > BotArgs.SignalPrefix.Length)
                    lock (Signals) Signals.Add(text[BotArgs.SignalPrefix.Length..]);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // No usable standard input: the scenario's kill and the parent watch remain.
        }
    }

    /// <summary>Fails before any scenario runs (bad arguments or a broken timeline).</summary>
    private void Abort(string message)
    {
        _phase = Phase.Finishing;
        GD.PrintErr($"{Tag} FAIL ({message})");
        foreach (var pid in ScenarioChildren.StopAll().Left) GD.PrintErr($"{Tag} LEFT RUNNING: child pid {pid}");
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
