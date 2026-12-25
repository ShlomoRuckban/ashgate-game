using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Harness self-test: a check that is always false. The runner must exit 1;
/// tools/run-scenarios.sh treats that as expected and fails if it exits 0.
/// </summary>
public sealed class SelfTestFailScenario : Scenario
{
    public override string Name => "selftest_fail";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "check failed: deliberately false";

    public override void Build(ScenarioScript s) => s
        .Check(5, "deliberately false", _ => false)
        .End(10);
}

/// <summary>Harness self-test: scripted presses reach Godot's Input like real ones.</summary>
public sealed class SelfTestInputScenario : Scenario
{
    // Registered only for this scenario; real actions come from project.godot.
    private const string Action = "selftest_action";

    public override string Name => "selftest_input";

    public override void Build(ScenarioScript s) => s
        .At(0, _ => InputMap.AddAction(Action), "register test action")
        .Check(0, "not pressed before the tap", _ => !Input.IsActionPressed(Action))
        .Tap(1, Action, holdFrames: 3)
        .Check(1, "pressed and just pressed on the tap frame", _ => Input.IsActionPressed(Action) && Input.IsActionJustPressed(Action))
        .Check(2, "held, no longer just pressed", _ => Input.IsActionPressed(Action) && !Input.IsActionJustPressed(Action))
        .Check(3, "still held", _ => Input.IsActionPressed(Action))
        .Check(4, "released and just released after 3 frames", _ => !Input.IsActionPressed(Action) && Input.IsActionJustReleased(Action))
        .Check(5, "no longer just released", _ => !Input.IsActionJustReleased(Action))
        .At(5, _ => InputMap.EraseAction(Action), "remove test action")
        .End(5);
}
