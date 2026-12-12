using Ashgate.Enemies;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// The boss bar, a child of a boss <see cref="Enemy"/> (it adds one in its <c>_Ready</c>): the boss's name, its HP bar
/// and its break gauge under it, at the top middle of the screen, while the boss is alive. While broken the gauge turns
/// blue and shows the broken time left. Read every frame; changes nothing. Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class BossBar : CanvasLayer
{
    private const float BarWidth = 560f;
    private const float HpHeight = 16f;
    private const float GaugeHeight = 7f;

    private static readonly Color GaugeColour = new(0.95f, 0.72f, 0.2f);
    private static readonly Color BrokenColour = new(0.35f, 0.6f, 1f);

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _name = new() { Name = "Name", MouseFilter = Control.MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ColorRect _hpFill = new() { Name = "HpFill", Color = new Color(0.75f, 0.12f, 0.1f), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ColorRect _gaugeFill = new() { Name = "GaugeFill", Color = GaugeColour, MouseFilter = Control.MouseFilterEnum.Ignore };
    private Enemy? _enemy;

    /// <summary>Whether the bar showed on the latest rendered frame.</summary>
    public bool IsShown => _root.Visible;

    /// <summary>The name, HP and gauge on the latest rendered frame (meaningful while <see cref="IsShown"/>).</summary>
    public string ShownName => _name.Text;

    public (int Hp, int Max) ShownHp { get; private set; }

    public (int Current, int Max, bool Broken) ShownGauge { get; private set; }

    /// <summary>The HP bar's and the gauge's filled parts, 0 to 1, on the latest rendered frame.</summary>
    public float HpFillRatio => _hpFill.Size.X / BarWidth;

    public float GaugeFillRatio => _gaugeFill.Size.X / BarWidth;

    public override void _Ready()
    {
        Layer = 40;
        _enemy = GetParent() as Enemy;
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _root.Position += new Vector2(-BarWidth / 2f, 18f);
        AddChild(_root);

        _name.Size = new Vector2(BarWidth, 26f);
        _name.AddThemeFontSizeOverride("font_size", 20);
        _name.AddThemeColorOverride("font_outline_color", Colors.Black);
        _name.AddThemeConstantOverride("outline_size", 5);
        _root.AddChild(_name);

        var hpTop = 30f;
        _root.AddChild(Back("HpBack", new Vector2(0, hpTop), HpHeight));
        _hpFill.Position = new Vector2(0, hpTop);
        _hpFill.Size = new Vector2(BarWidth, HpHeight);
        _root.AddChild(_hpFill);

        var gaugeTop = hpTop + HpHeight + 4f;
        _root.AddChild(Back("GaugeBack", new Vector2(0, gaugeTop), GaugeHeight));
        _gaugeFill.Position = new Vector2(0, gaugeTop);
        _gaugeFill.Size = new Vector2(BarWidth, GaugeHeight);
        _root.AddChild(_gaugeFill);
        _root.Visible = false;
    }

    public override void _Process(double delta)
    {
        var boss = _enemy?.Boss;
        var shown = boss is not null && !_enemy!.IsDead && _enemy.IsInsideTree();
        if (_root.Visible != shown) _root.Visible = shown;
        if (!shown) return;
        _name.Text = (_enemy!.Kind as BossKindData)?.DisplayName ?? "";
        var health = boss!.Life.Health;
        ShownHp = (health.Hp, health.MaxHp);
        ShownGauge = (boss.Gauge.Current, boss.Gauge.Max, boss.Gauge.IsBroken);
        _hpFill.Size = new Vector2(BarWidth * Ratio(health.Hp, health.MaxHp), HpHeight);
        // While broken the gauge is empty; the bar shows the broken time draining instead.
        var gauge = boss.Gauge.IsBroken ? Ratio(boss.Gauge.BrokenTicksLeft, boss.Gauge.BrokenTicks) : Ratio(boss.Gauge.Current, boss.Gauge.Max);
        _gaugeFill.Size = new Vector2(BarWidth * gauge, GaugeHeight);
        _gaugeFill.Color = boss.Gauge.IsBroken ? BrokenColour : GaugeColour;
    }

    private static float Ratio(int value, int max) => max > 0 ? Mathf.Clamp((float)value / max, 0f, 1f) : 0f;

    private static ColorRect Back(string name, Vector2 position, float height) => new()
    {
        Name = name,
        Color = new Color(0.05f, 0.05f, 0.06f, 0.8f),
        Position = position,
        Size = new Vector2(BarWidth, height),
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };
}
