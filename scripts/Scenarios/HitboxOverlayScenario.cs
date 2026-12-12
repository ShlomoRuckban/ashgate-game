#if DEBUG
using System.Linq;
using Ashgate.Dev;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The dev <c>hitboxes</c> overlay tells disabled shapes from enabled ones (an
/// area's Monitoring flag doesn't count), follows resized and replaced shapes,
/// tracks overlays of duplicated nodes, and draws each live tick of a real
/// Hitbox active. Debug builds only, like the overlay.
/// </summary>
public sealed class HitboxOverlayScenario : Scenario
{
    public override string Name => "hitbox_overlay";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private Color _onColor;
    private Color _offColor;
    private int _countBeforeCopy;

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx =>
        {
            if (!Console(ctx).Submit("hitboxes on").Ok) ScenarioContext.Fail("'hitboxes on' failed");
            // In a row in front of the camera, so the screenshot shows them side by side.
            ctx.Scene.AddChild(Area("AreaOn", -3, monitoring: true, disabled: false));
            ctx.Scene.AddChild(Area("AreaOff", -1.5f, monitoring: true, disabled: true));
            ctx.Scene.AddChild(Area("AreaQuiet", 0, monitoring: false, disabled: false));
            ctx.Scene.AddChild(Body("BodyOn", 1.5f, disabled: false));
            ctx.Scene.AddChild(Body("BodyOff", 3, disabled: true));
        }, "turn hitboxes on and add enabled and disabled areas and bodies")
        .Check(2, "every shape in the room is drawn", ctx =>
            Shapes(ctx).All(sh => Overlays(sh) == 1) && Console(ctx).Hitboxes.Count == Shapes(ctx).Count)
        .At(2, ctx =>
        {
            _onColor = ColorOf(ctx, "AreaOn");
            _offColor = ColorOf(ctx, "AreaOff");
            ctx.Log($"area colours: enabled {_onColor}, disabled {_offColor}");
        }, "record the area colours")
        .Screenshot(2, "enabled_and_disabled")
        .Check(2, "an enabled and a disabled area shape are drawn in different colours", _ => _onColor != _offColor)
        .Check(2, "an enabled shape on an area with Monitoring off is drawn as active", ctx => ColorOf(ctx, "AreaQuiet") == _onColor)
        .Check(2, "an enabled and a disabled body shape are drawn in different colours", ctx =>
            ColorOf(ctx, "BodyOn") != ColorOf(ctx, "BodyOff") && ColorOf(ctx, "BodyOn") != _onColor)

        // Toggling the shape switches its colour, both ways.
        .At(3, ctx => Shape(ctx, "AreaOn").Disabled = true, "disable the enabled area's shape")
        .Check(4, "a shape switched off is drawn as disabled", ctx => ColorOf(ctx, "AreaOn") == _offColor)
        .At(5, ctx => Shape(ctx, "AreaOn").Disabled = false, "enable it again")
        .Check(6, "a shape switched back on is drawn as enabled", ctx => ColorOf(ctx, "AreaOn") == _onColor)

        // Resized and replaced shapes redraw.
        .Check(7, "the 1 m box is drawn 1 m wide", ctx => Mathf.IsEqualApprox(Width(ctx, "AreaOn"), 1f))
        .At(7, ctx => ((BoxShape3D)Shape(ctx, "AreaOn").Shape).Size = new Vector3(3, 3, 3), "resize the box to 3 m")
        .Check(8, "the resized box is drawn 3 m wide", ctx => Mathf.IsEqualApprox(Width(ctx, "AreaOn"), 3f))
        .At(9, ctx => Shape(ctx, "AreaOn").Shape = new SphereShape3D { Radius = 2 }, "replace the box with a 2 m radius sphere")
        .Check(10, "the replacement sphere is drawn 4 m wide", ctx => Mathf.IsEqualApprox(Width(ctx, "AreaOn"), 4f))

        // A duplicated area gets a tracked overlay of its own.
        .At(11, ctx =>
        {
            _countBeforeCopy = Console(ctx).Hitboxes.Count;
            var copy = ctx.Get<Node>("AreaQuiet").Duplicate();
            copy.Name = "AreaCopy";
            ctx.Scene.AddChild(copy);
        }, "duplicate an area")
        .Check(12, "the copy's shape has exactly one overlay", ctx => Overlays(Shape(ctx, "AreaCopy")) == 1)
        .Check(12, "the copy's overlay is counted", ctx => Console(ctx).Hitboxes.Count == _countBeforeCopy + 1)
        .Check(12, "the copy is drawn like its original", ctx => ColorOf(ctx, "AreaCopy") == _onColor)
        .At(13, ctx => ctx.Get<Node>("AreaCopy").QueueFree(), "free the copy")
        .Check(14, "the overlay count drops back when the copy is freed", ctx => Console(ctx).Hitboxes.Count == _countBeforeCopy)

        // Turning the overlay off also removes overlays of live copies.
        .At(15, ctx =>
        {
            var copy = ctx.Get<Node>("AreaOn").Duplicate();
            copy.Name = "AreaCopy2";
            ctx.Scene.AddChild(copy);
        }, "duplicate another area")
        .Check(16, "the second copy is drawn", ctx => Overlays(Shape(ctx, "AreaCopy2")) == 1)
        .Check(17, "hitboxes off", ctx => Console(ctx).Submit("hitboxes off").Ok && Console(ctx).Hitboxes.Count == 0)
        .Check(18, "no overlay nodes are left, also on the copy", ctx => Shapes(ctx).All(sh => Overlays(sh) == 0))

        // A hitbox live for less than one draw still shows as active (called directly: --fixed-fps 60 draws every tick).
        .Check(19, "hitboxes on again", ctx => Console(ctx).Submit("hitboxes on").Ok)
        .At(20, ctx =>
        {
            var shape = Shape(ctx, "AreaOff");
            var overlay = Console(ctx).Hitboxes;
            overlay.Refresh();
            if (ColorOf(ctx, "AreaOff") != _offColor) ScenarioContext.Fail("setup: the disabled shape isn't drawn as disabled");
            shape.Disabled = false;
            overlay.SampleShapes();
            shape.Disabled = true;
            overlay.Refresh();
            if (ColorOf(ctx, "AreaOff") != _onColor) ScenarioContext.Fail("a shape enabled for one tick between draws was not drawn as active");
            overlay.Refresh();
            if (ColorOf(ctx, "AreaOff") != _offColor) ScenarioContext.Fail("the next draw without an enabled tick still shows it active");
        }, "enable a shape for one sampled tick between two draws")

        // A shape outside the tree isn't counted.
        .Check(21, "a detached shape isn't counted", ctx =>
        {
            var count = Console(ctx).Hitboxes.Count;
            var body = ctx.Get<Node>("BodyOn");
            ctx.Scene.RemoveChild(body);
            var detached = Console(ctx).Hitboxes.Count;
            ctx.Scene.AddChild(body);
            ctx.Log($"count {count}, with one body detached {detached}");
            return detached == count - 1;
        })

        // A copy made while on that enters the tree after the overlay is off loses its copied overlay.
        .At(22, ctx =>
        {
            _detachedCopy = ctx.Get<Node>("AreaQuiet").Duplicate();
            _detachedCopy.Name = "AreaCopy3";
            if (Overlays(_detachedCopy.GetChildren().OfType<CollisionShape3D>().Single()) != 1)
                ScenarioContext.Fail("setup: the copy didn't bring the original's overlay");
            if (!Console(ctx).Submit("hitboxes off").Ok) ScenarioContext.Fail("'hitboxes off' failed");
        }, "duplicate an area without adding it, then turn hitboxes off")
        .At(23, ctx => ctx.Scene.AddChild(_detachedCopy), "add the copy")
        .Check(24, "the late copy has no overlay left", ctx => Overlays(Shape(ctx, "AreaCopy3")) == 0)

        // The real Hitbox: off, its shape is disabled and drawn dim; live, drawn active.
        .At(25, ctx =>
        {
            if (!Console(ctx).Submit("hitboxes on").Ok) ScenarioContext.Fail("'hitboxes on' failed");
            ctx.Scene.AddChild(new Hitbox
            {
                Name = "RealHitbox", AttackId = "overlay_probe", Damage = 1,
                Position = new Vector3(0, 10, -3), StepsItself = true,
            });
        }, "turn hitboxes on and add an idle Hitbox out of everyone's reach")
        .Check(26, "an idle Hitbox has its shape disabled", ctx => Shape(ctx, "RealHitbox").Disabled)
        .Check(26, "and is drawn dim", ctx => ColorOf(ctx, "RealHitbox") == _offColor);

        // Each live tick is drawn active, also the last one, whose shape is off again by the end of the tick.
        DrawnActiveFrames(s, 27, ticks: 1);
        DrawnActiveFrames(s, 37, ticks: 3);

        // A copy added while on, then hitboxes off in the same frame, keeps no overlay.
        s.At(49, ctx =>
        {
            var copy = ctx.Get<Node>("AreaQuiet").Duplicate();
            copy.Name = "AreaCopy4";
            ctx.Scene.AddChild(copy);
            if (!Console(ctx).Submit("hitboxes off").Ok) ScenarioContext.Fail("'hitboxes off' failed");
        }, "add a copy and turn hitboxes off in the same frame")
        .Check(50, "the copy has no overlay left", ctx => Overlays(Shape(ctx, "AreaCopy4")) == 0)
        .End(50);
    }

    private Node? _detachedCopy;
    private int _activeFrames;

    /// <summary>
    /// Activates the real Hitbox for <paramref name="ticks"/> ticks and counts the frames its overlay
    /// is drawn active: one per live tick (--fixed-fps 60 draws once per tick), the last one included.
    /// </summary>
    private void DrawnActiveFrames(ScenarioScript s, int frame, int ticks)
    {
        var last = frame + ticks + 4;
        s.At(frame, ctx =>
        {
            if (Console(ctx).Hitboxes.Count == 0) ScenarioContext.Fail("setup: hitboxes are off");
            if (ColorOf(ctx, "RealHitbox") != _offColor) ScenarioContext.Fail("setup: the idle Hitbox isn't drawn dim");
            _activeFrames = 0;
            ctx.Get<Hitbox>("RealHitbox").Activate(ticks);
        }, $"activate it for {ticks} ticks");
        for (var f = frame + 1; f <= last; f++)
            s.At(f, ctx =>
            {
                if (ColorOf(ctx, "RealHitbox") == _onColor) _activeFrames++;
            }, "count the frames drawn active");
        s.Check(last, $"a {ticks}-tick activation is drawn active for {ticks} frames", ctx =>
            {
                ctx.Log($"{ticks}-tick activation drawn active for {_activeFrames} frames");
                return _activeFrames == ticks;
            })
            .Check(last, "after its last live tick it is disabled and dim again", ctx =>
                Shape(ctx, "RealHitbox").Disabled && ColorOf(ctx, "RealHitbox") == _offColor);
    }

    private static Area3D Area(string name, float x, bool monitoring, bool disabled)
    {
        var area = new Area3D { Name = name, Position = new Vector3(x, 1.5f, -3), Monitoring = monitoring, Monitorable = monitoring };
        area.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One }, Disabled = disabled });
        return area;
    }

    private static StaticBody3D Body(string name, float x, bool disabled)
    {
        var body = new StaticBody3D { Name = name, Position = new Vector3(x, 1.5f, -3) };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One }, Disabled = disabled });
        return body;
    }

    private static DevConsole Console(ScenarioContext ctx) =>
        ctx.Tree.Root.GetNodeOrNull<DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");

    private static CollisionShape3D Shape(ScenarioContext ctx, string owner) =>
        ctx.Get<Node>(owner).GetChildren().OfType<CollisionShape3D>().Single();

    private static MeshInstance3D Overlay(ScenarioContext ctx, string owner) =>
        Shape(ctx, owner).GetNodeOrNull<MeshInstance3D>(HitboxOverlay.OverlayName)
        ?? throw new ScenarioFailure($"{owner}'s shape has no overlay");

    private static Color ColorOf(ScenarioContext ctx, string owner) =>
        Overlay(ctx, owner).MaterialOverride is StandardMaterial3D material
            ? material.AlbedoColor
            : throw new ScenarioFailure($"{owner}'s overlay has no StandardMaterial3D");

    private static float Width(ScenarioContext ctx, string owner)
    {
        var width = Overlay(ctx, owner).Mesh?.GetAabb().Size.X ?? 0f;
        ctx.Log($"{owner} outline is {width} m wide");
        return width;
    }

    private static int Overlays(CollisionShape3D shape) =>
        shape.GetChildren(true).OfType<MeshInstance3D>().Count(); // any name: a clash renames a second overlay

    private static System.Collections.Generic.List<CollisionShape3D> Shapes(ScenarioContext ctx) =>
        ctx.Scene.FindChildren("*", nameof(CollisionShape3D), true, false).OfType<CollisionShape3D>().ToList();
}
#endif
