using System.Collections.Generic;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Debug view of the dodge for tuning: a bar at the bottom of the screen with
/// the frame data (startup grey, invulnerable cyan, recovery orange) and a
/// marker on the current dodge tick, a cyan tint on the player while it is
/// invulnerable, and the latest hit outcome with running counts. Above it, a
/// bar for the current (or latest) basic attack: startup grey, active red,
/// recovery orange, the chain window as a green line above and the cancel
/// window as a cyan line below, a marker on the attack tick, and the chain
/// step and phase, and the guard with its counts. Reads the player found in <see cref="PlayerController.Group"/>;
/// changes nothing.
/// </summary>
public partial class DodgeOverlay : CanvasLayer
{
    private const float BarWidth = 360f;
    private const float BarHeight = 14f;
    // High enough that the label under the bar clears the skillbar (bottom 24 to 78 px).
    private const float BarBottomMargin = 160f;
    private const int FlashFrames = 45;

    private static readonly Color StartupColor = new(0.55f, 0.55f, 0.55f);
    private static readonly Color InvulnerableColor = new(0.3f, 0.9f, 1f);
    private static readonly Color RecoveryColor = new(1f, 0.6f, 0.2f);
    private static readonly Color HitColor = new(1f, 0.3f, 0.25f);
    private static readonly Color ActiveColor = new(0.95f, 0.2f, 0.15f);
    private static readonly Color ChainColor = new(0.35f, 0.95f, 0.35f);
    private static readonly Color GuardColor = new(0.75f, 0.8f, 0.9f);
    private static readonly Color PerfectGuardColor = new(1f, 0.9f, 0.3f);
    private const float AttackBarGap = 46f;

    private readonly List<GeometryInstance3D> _tinted = [];
    private PlayerController? _player;
    private Control? _bar;
    private Label? _label;
    private Label? _flash;
    private Label? _attackLabel;
    private (string Name, AttackData Data)? _lastAttack;
    private StandardMaterial3D? _tint;
    private int _flashLeft;

    /// <summary>What the overlay showed on the latest rendered frame: the player invulnerable.</summary>
    public bool ShowingInvulnerable { get; private set; }

    /// <summary>The phase the bar showed on the latest rendered frame.</summary>
    public DodgePhase ShownPhase { get; private set; }

    public override void _Ready()
    {
        Layer = 50;
        _bar = new Control { Name = "Bar", MouseFilter = Control.MouseFilterEnum.Ignore };
        _bar.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _bar.Draw += DrawBar;
        AddChild(_bar);
        _label = NewLabel("Label", 12);
        _flash = NewLabel("Flash", 20);
        _attackLabel = NewLabel("AttackLabel", 12);
        _tint = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(InvulnerableColor, 0.6f),
            // Drawn over other transparent geometry (a hitbox box), or its red washes the cyan out.
            NoDepthTest = true,
            RenderPriority = (int)Material.RenderPriorityMax,
        };
    }

    public override void _Process(double delta)
    {
        if (_player is null || !IsInstanceValid(_player)) FindPlayer();
        var motor = _player?.Motor;
        ShownPhase = motor?.DodgePhase ?? DodgePhase.None;
        var invulnerable = _player?.IsInvulnerable ?? false;
        if (invulnerable != ShowingInvulnerable)
            foreach (var g in _tinted) g.MaterialOverlay = invulnerable ? _tint : null;
        ShowingInvulnerable = invulnerable;

        ShownPhaseLabel = motor is null ? "" : PhaseLabel(motor.Dodge, ShownPhase, motor.DodgeTick);
        if (_label is not null && motor is not null)
        {
            var d = motor.Dodge;
            var phase = ShownPhase == DodgePhase.None ? "" : $"   {ShownPhaseLabel}";
            _label.Text = $"Dodge: startup {d.StartupTicks}, i-frames {d.InvulnerableTicks}, recovery {d.RecoveryTicks}, {d.Distance:0.#} m{phase}\n"
                + $"Hits taken {_player!.HitsTaken} (damage {_player.DamageTaken}), avoided {_player.HitsAvoided}"
                + $"   Hits dealt {_player.HitsDealt} (damage {_player.DamageDealt})"
                + $"   Guard {(motor.IsGuarding ? "UP" : "down")}, guarded {_player.HitsGuarded} (perfect {_player.PerfectGuards})";
        }
        UpdateAttack(motor?.Chain);
        if (_flash is not null)
        {
            if (_flashLeft > 0) _flashLeft--;
            _flash.Modulate = _flash.Modulate with { A = _flashLeft / (float)FlashFrames };
        }
        Layout();
        _bar?.QueueRedraw();
    }

    public override void _ExitTree()
    {
        foreach (var g in _tinted)
            if (IsInstanceValid(g)) g.MaterialOverlay = null;
        if (_player is not null && IsInstanceValid(_player)) _player.HitReceived -= OnHit;
    }

    /// <summary>The phase and the tick within it, 1-based: <c>INVULNERABLE 4/12</c>.</summary>
    public static string PhaseLabel(DodgeTuning d, DodgePhase phase, int dodgeTick) => phase switch
    {
        DodgePhase.Startup => $"STARTUP {dodgeTick + 1}/{d.StartupTicks}",
        DodgePhase.Invulnerable => $"INVULNERABLE {dodgeTick - d.StartupTicks + 1}/{d.InvulnerableTicks}",
        DodgePhase.Recovery => $"RECOVERY {dodgeTick - d.StartupTicks - d.InvulnerableTicks + 1}/{d.RecoveryTicks}",
        _ => "",
    };

    /// <summary>The bar's phase text on the latest rendered frame (empty when not dodging).</summary>
    public string ShownPhaseLabel { get; private set; } = "";

    /// <summary>The attack bar's text on the latest rendered frame: <c>L2  ACTIVE 2/3</c>, plus <c>CHAIN</c> and <c>CANCEL</c> inside those windows; empty when not attacking.</summary>
    public string ShownAttackLabel { get; private set; } = "";

    /// <summary>The step, the phase with the tick within it (1-based), and the open windows on tick <paramref name="tick"/> of <paramref name="a"/>.</summary>
    public static string AttackLabel(string name, AttackData a, int tick)
    {
        var recoveryStart = a.StartupTicks + a.ActiveTicks;
        var phase = a.PhaseAt(tick) switch
        {
            AttackPhase.Startup => $"STARTUP {tick + 1}/{a.StartupTicks}",
            AttackPhase.Active => $"ACTIVE {tick - a.StartupTicks + 1}/{a.ActiveTicks}",
            AttackPhase.Recovery => $"RECOVERY {tick - recoveryStart + 1}/{a.RecoveryTicks}",
            _ => "",
        };
        if (phase == "") return "";
        var label = $"{name}  {phase}";
        if (a.ChainWindow.Contains(tick)) label += "  CHAIN";
        if (a.CancelWindow.Contains(tick)) label += "  CANCEL";
        return label;
    }

    private void UpdateAttack(AttackChain? chain)
    {
        if (chain is { Attack: { } attack })
        {
            var name = chain.Step is { } step ? PlayerController.StepName(step)
                : chain.AirStep is { } air ? $"A{air}"
                : chain.IsSlam ? "Slam"
                : chain.IsDownAttack ? "DownAttack"
                : chain.Skill?.Name ?? "?";
            _lastAttack = (name, attack);
            ShownAttackLabel = AttackLabel(name, attack, chain.Tick);
        }
        else
        {
            ShownAttackLabel = "";
        }
        if (_attackLabel is null) return;
        if (_lastAttack is not { } last)
        {
            _attackLabel.Text = "";
            return;
        }
        var a = last.Data;
        var windows = $"chain {Window(a.ChainWindow)}, cancel {Window(a.CancelWindow)}";
        _attackLabel.Text = $"Attack {last.Name}: startup {a.StartupTicks}, active {a.ActiveTicks}, recovery {a.RecoveryTicks}, {windows}, damage {a.Damage}"
            + (ShownAttackLabel == "" ? "" : $"   {ShownAttackLabel}");
    }

    private static string Window(TickWindow w) => w.IsEmpty ? "none" : $"{w.Start}-{w.End}";

    private void FindPlayer()
    {
        _tinted.Clear();
        _player = GetTree().GetFirstNodeInGroup(PlayerController.Group) as PlayerController;
        if (_player is null) return;
        _player.HitReceived += OnHit;
        CollectMeshes(_player);
    }

    private void CollectMeshes(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is MeshInstance3D mesh) _tinted.Add(mesh);
            CollectMeshes(child);
        }
    }

    private void OnHit(HitOutcome outcome, int damage)
    {
        if (_flash is null) return;
        (_flash.Text, _flash.Modulate) = outcome switch
        {
            HitOutcome.Hit => ($"HIT  -{damage}", HitColor),
            HitOutcome.Invulnerable => ("DODGED", InvulnerableColor),
            HitOutcome.Blocked => ("BLOCKED", GuardColor),
            HitOutcome.PerfectGuard => ("PERFECT GUARD", PerfectGuardColor),
            HitOutcome.GuardBroken => ($"GUARD BROKEN  -{damage}", RecoveryColor),
            _ => ("GOD MODE", Colors.White),
        };
        _flashLeft = FlashFrames;
    }

    private Label NewLabel(string name, int fontSize)
    {
        var label = new Label { Name = name, HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 4);
        AddChild(label);
        return label;
    }

    /// <summary>Where the dodge and attack bars and the three labels are on the screen, as last laid out.</summary>
    public Rect2[] ScreenRects() =>
        [BarRect(), AttackBarRect(), _label!.GetGlobalRect(), _flash!.GetGlobalRect(), _attackLabel!.GetGlobalRect()];

    private Rect2 BarRect()
    {
        var size = _bar!.Size;
        return new Rect2((size.X - BarWidth) / 2f, size.Y - BarBottomMargin, BarWidth, BarHeight);
    }

    private void Layout()
    {
        if (_bar is null) return;
        var rect = BarRect();
        if (_label is not null)
        {
            _label.Size = new Vector2(BarWidth * 2, 40);
            _label.Position = new Vector2(rect.Position.X - BarWidth / 2, rect.End.Y + 4);
        }
        if (_flash is not null)
        {
            _flash.Size = new Vector2(BarWidth, 30);
            _flash.Position = new Vector2(rect.Position.X, rect.Position.Y - AttackBarGap - 36);
        }
        if (_attackLabel is not null)
        {
            var attack = AttackBarRect();
            _attackLabel.Size = new Vector2(BarWidth * 2, 20);
            _attackLabel.Position = new Vector2(attack.Position.X - BarWidth / 2, attack.End.Y + 6);
        }
    }

    private Rect2 AttackBarRect()
    {
        var rect = BarRect();
        return rect with { Position = rect.Position - new Vector2(0, AttackBarGap) };
    }

    private void DrawAttackBar(CharacterMotor motor)
    {
        if (_bar is null || _lastAttack is not { } last) return;
        var a = last.Data;
        var rect = AttackBarRect();
        var attacking = ShownAttackLabel != "";
        var alpha = attacking ? 1f : 0.4f;
        var perTick = rect.Size.X / a.TotalTicks;
        var x = rect.Position.X;
        foreach (var (ticks, color) in new[] { (a.StartupTicks, StartupColor), (a.ActiveTicks, ActiveColor), (a.RecoveryTicks, RecoveryColor) })
        {
            _bar.DrawRect(new Rect2(x, rect.Position.Y, ticks * perTick, rect.Size.Y), new Color(color, alpha));
            x += ticks * perTick;
        }
        _bar.DrawRect(rect, new Color(0, 0, 0, alpha), filled: false, width: 1f);
        DrawWindow(rect, perTick, a.ChainWindow, rect.Position.Y - 4, new Color(ChainColor, alpha));
        DrawWindow(rect, perTick, a.CancelWindow, rect.End.Y + 3, new Color(InvulnerableColor, alpha));
        if (!attacking) return;
        var markerX = rect.Position.X + (motor.Chain.Tick + 0.5f) * perTick;
        _bar.DrawLine(new Vector2(markerX, rect.Position.Y - 7), new Vector2(markerX, rect.End.Y + 7), Colors.White, 3f);
    }

    private void DrawWindow(Rect2 rect, float perTick, TickWindow w, float y, Color color)
    {
        if (w.IsEmpty) return;
        _bar!.DrawLine(new Vector2(rect.Position.X + w.Start * perTick, y), new Vector2(rect.Position.X + (w.End + 1) * perTick, y), color, 3f);
    }

    private void DrawBar()
    {
        var motor = _player?.Motor;
        if (_bar is null || motor is null) return;
        DrawAttackBar(motor);
        var d = motor.Dodge;
        var rect = BarRect();
        var dodging = ShownPhase != DodgePhase.None;
        var alpha = dodging ? 1f : 0.4f;
        var perTick = rect.Size.X / d.TotalTicks;
        var x = rect.Position.X;
        foreach (var (ticks, color) in new[] { (d.StartupTicks, StartupColor), (d.InvulnerableTicks, InvulnerableColor), (d.RecoveryTicks, RecoveryColor) })
        {
            _bar.DrawRect(new Rect2(x, rect.Position.Y, ticks * perTick, rect.Size.Y), new Color(color, alpha));
            x += ticks * perTick;
        }
        _bar.DrawRect(rect, new Color(0, 0, 0, alpha), filled: false, width: 1f);
        if (!dodging) return;
        var markerX = rect.Position.X + (motor.DodgeTick + 0.5f) * perTick;
        _bar.DrawLine(new Vector2(markerX, rect.Position.Y - 5), new Vector2(markerX, rect.End.Y + 5), Colors.White, 3f);
    }
}
