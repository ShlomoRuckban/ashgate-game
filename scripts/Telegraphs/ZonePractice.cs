using System;
using System.Collections.Generic;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Telegraphs;

/// <summary>
/// A test-room spot that fires every zone shape in turn, red then orange (circle, ring, rectangle, cone),
/// from itself as the caster, so telegraph readability can be playtested. It runs only while a player
/// stands within <see cref="TriggerRadius"/> of it, so it works in a release build (no dev console) and
/// leaves the rest of the room alone. A player who walks away stops the next zone from starting; the one
/// already up finishes. Circles and rings are centred on the spot, rectangles and cones start at it and
/// point along its front (-Z).
/// </summary>
public partial class ZonePractice : Node3D
{
    [Export(PropertyHint.Range, "0.5,30,0.1,suffix:m")] public float TriggerRadius { get; set; } = 6f;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RestTicks { get; set; } = 60;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RedLeadTicks { get; set; } = 36;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int OrangeLeadTicks { get; set; } = 48;

    [Export(PropertyHint.Range, "1,120,1,suffix:ticks")] public int ActiveTicks { get; set; } = 6;

    [Export(PropertyHint.Range, "0,1000,1")] public int RedDamage { get; set; } = 10;

    [Export(PropertyHint.Range, "0,1000,1")] public int OrangeDamage { get; set; } = 20;

    [Export(PropertyHint.Range, "0.1,10,0.05,suffix:m")] public float CircleRadius { get; set; } = 2.5f;

    [Export(PropertyHint.Range, "0,10,0.05,suffix:m")] public float RingInnerRadius { get; set; } = 1.5f;

    [Export(PropertyHint.Range, "0.1,10,0.05,suffix:m")] public float RingOuterRadius { get; set; } = 3.5f;

    [Export(PropertyHint.Range, "0.1,10,0.05,suffix:m")] public float RectangleWidth { get; set; } = 2f;

    [Export(PropertyHint.Range, "0.1,20,0.05,suffix:m")] public float RectangleLength { get; set; } = 6f;

    [Export(PropertyHint.Range, "0.1,10,0.05,suffix:m")] public float ConeRadius { get; set; } = 4f;

    [Export(PropertyHint.Range, "1,360,1,suffix:°")] public float ConeAngleDegrees { get; set; } = 90f;

    private readonly List<TelegraphZone> _sequence = [];
    private TelegraphZoneNode? _zone;
    private int _restLeft;

    /// <summary>The zones it fires, in order.</summary>
    public IReadOnlyList<TelegraphZone> Sequence => _sequence;

    /// <summary>The index in <see cref="Sequence"/> of the zone up now, or of the next one.</summary>
    public int Index { get; private set; }

    /// <summary>Zones started since the last <see cref="Restart"/>.</summary>
    public int ZonesStarted { get; private set; }

    public TelegraphZoneNode? Zone => _zone;

    /// <summary>A player stood within the trigger radius on the latest tick.</summary>
    public bool PlayerNear { get; private set; }

    /// <summary>Raised when a zone starts (its lead's first tick), with its index in <see cref="Sequence"/>.</summary>
    public event Action<int>? ZoneStarted;

    /// <summary>Includes the damage, so two spots tuned differently never register the same id with different specs.</summary>
    public static string AttackIdFor(WarningColour colour, int damage) =>
        $"zone_practice_{(colour == WarningColour.Orange ? "orange" : "red")}_{damage}";

    public override void _Ready()
    {
        var shapes = new[]
        {
            ZoneShape.Circle(CircleRadius),
            ZoneShape.Ring(RingInnerRadius, RingOuterRadius),
            ZoneShape.Rectangle(RectangleWidth, RectangleLength),
            ZoneShape.Cone(ConeRadius, ConeAngleDegrees),
        };
        foreach (var shape in shapes)
        {
            _sequence.Add(new TelegraphZone(shape, WarningColour.Red, RedLeadTicks, ActiveTicks).Sanitized(out var red));
            _sequence.Add(new TelegraphZone(shape, WarningColour.Orange, OrangeLeadTicks, ActiveTicks).Sanitized(out var orange));
            foreach (var p in red) GD.PushWarning($"[zones] {Name}: {p}");
            foreach (var p in orange) GD.PushWarning($"[zones] {Name}: {p}");
        }
        _zone = new TelegraphZoneNode { Name = "Zone" };
        AddChild(_zone);
        _restLeft = RestTicks;
    }

    /// <summary>Scenario hook: cancels the zone up now and starts over from the first zone, after a full rest.</summary>
    public void Restart()
    {
        _zone?.Cancel();
        Index = 0;
        ZonesStarted = 0;
        _restLeft = RestTicks;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_zone is null) return;
        PlayerNear = AnyPlayerWithin(TriggerRadius);
        if (_zone.IsShown)
        {
            _zone.Step();
            if (!_zone.IsShown) Index = (Index + 1) % _sequence.Count;
            return;
        }
        if (!PlayerNear)
        {
            _restLeft = RestTicks;
            return;
        }
        if (_restLeft > 0)
        {
            _restLeft--;
            return;
        }
        var data = _sequence[Index];
        var damage = data.Colour == WarningColour.Orange ? OrangeDamage : RedDamage;
        var started = _zone.Start(data, new AttackSpec(AttackIdFor(data.Colour, damage), damage, data.GuardBreak), this, Team.Enemies);
        // A failed start (already logged) waits a full rest before trying again rather than logging every tick.
        _restLeft = RestTicks;
        if (!started) return;
        ZonesStarted++;
        ZoneStarted?.Invoke(Index);
    }

    private bool AnyPlayerWithin(float radius)
    {
        var centre = new Vector2(GlobalPosition.X, GlobalPosition.Z);
        foreach (var hurtbox in Hurtbox.All)
        {
            if (hurtbox.Target is not { Team: Team.Players } || !hurtbox.TryFootprint(out var feet, out _, out _)) continue;
            if (centre.DistanceTo(new Vector2(feet.X, feet.Y)) <= radius) return true;
        }
        return false;
    }
}
