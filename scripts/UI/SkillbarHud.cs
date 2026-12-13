using Ashgate.Characters;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Skills;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The local player's skillbar, bottom centre: nine slots, each with its key and the short name of the skill in
/// it, read from <see cref="PlayerController.Local"/>'s <see cref="Skillbar"/> every frame. A slot dims only while its
/// skill cools down or MP is short, with a dark fill for the cooldown left; cancel windows aren't shown. Hidden while
/// there is no local player. Changes nothing. Placeholder look (PROVENANCE.md).
/// </summary>
public partial class SkillbarHud : CanvasLayer
{
    public const string Group = "skillbar_hud";

    public const float SlotSize = 54f;
    private const float Gap = 6f;
    private const float BottomMargin = 24f;

    /// <summary>The modulate of a dimmed slot, and of a lit one.</summary>
    public static readonly Color DimColour = new(0.45f, 0.45f, 0.5f, 0.7f);
    public static readonly Color LitColour = Colors.White;

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Slot[] _slots = new Slot[Skillbar.SlotCount];
    private bool _hasBar;

    /// <summary>Whether the bar showed on the latest rendered frame.</summary>
    public bool IsShown => _root.Visible && _hasBar;

    public override void _Ready()
    {
        Layer = 40;
        AddToGroup(Group);
        var width = Skillbar.SlotCount * SlotSize + (Skillbar.SlotCount - 1) * Gap;
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        _root.Position += new Vector2(-width / 2f, -BottomMargin - SlotSize);
        AddChild(_root);
        for (var i = 0; i < _slots.Length; i++)
        {
            _slots[i] = new Slot(i + 1, KeyText(i + 1));
            _slots[i].Box.Position = new Vector2(i * (SlotSize + Gap), 0);
            _root.AddChild(_slots[i].Box);
        }
        _root.Visible = false;
    }

    public override void _Process(double delta)
    {
        var progress = PlayerController.Local?.SkillProgress;
        _hasBar = progress is not null;
        _root.Visible = _hasBar;
        if (progress is null) return;
        foreach (var slot in _slots) slot.Show(progress.Bar.View(slot.Number, progress.User));
    }

    /// <summary>What <paramref name="slot"/> (1 to 9) showed on the latest rendered frame, or null while hidden or for a bad slot.</summary>
    public SkillSlotView? Shown(int slot) => IsShown && slot is >= 1 and <= Skillbar.SlotCount ? _slots[slot - 1].View : null;

    /// <summary>Whether <paramref name="slot"/> was drawn dimmed on the latest rendered frame.</summary>
    public bool IsDrawnDimmed(int slot) => _slots[slot - 1].Box.Modulate == DimColour;

    /// <summary>The part of <paramref name="slot"/> the cooldown fill covered on the latest rendered frame, 0 to 1.</summary>
    public float CooldownFillRatio(int slot) => _slots[slot - 1].Fill.Size.Y / SlotSize;

    public string ShownName(int slot) => _slots[slot - 1].Name.Text;

    public string ShownKey(int slot) => _slots[slot - 1].Key.Text;

    /// <summary>The first key bound to the slot's action, else the slot number.</summary>
    private static string KeyText(int slot)
    {
        foreach (var e in InputMap.ActionGetEvents(InputActions.Skill(slot)))
            if (e is InputEventKey key)
            {
                var code = key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode;
                if (code != Key.None) return OS.GetKeycodeString(code);
            }
        return slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>One slot's nodes and what it shows; the label text changes only when its skill does.</summary>
    private sealed class Slot
    {
        private string? _skillId;

        public Slot(int number, string key)
        {
            Number = number;
            Box = new Control { Name = $"Slot{number}", Size = new Vector2(SlotSize, SlotSize), MouseFilter = Control.MouseFilterEnum.Ignore };
            Box.AddChild(new ColorRect
            {
                Name = "Back", Color = new Color(0.08f, 0.08f, 0.1f, 0.85f), Size = Box.Size, MouseFilter = Control.MouseFilterEnum.Ignore,
            });
            Fill = new ColorRect { Name = "CooldownFill", Color = new Color(0f, 0f, 0f, 0.6f), Size = new Vector2(SlotSize, 0f), MouseFilter = Control.MouseFilterEnum.Ignore };
            Box.AddChild(Fill);
            Name = new Label
            {
                Name = "SkillName", Size = new Vector2(SlotSize - 4f, SlotSize - 16f), Position = new Vector2(2f, 14f), ClipText = true,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            Name.AddThemeFontSizeOverride("font_size", 12);
            Name.AddThemeColorOverride("font_outline_color", Colors.Black);
            Name.AddThemeConstantOverride("outline_size", 3);
            Box.AddChild(Name);
            Key = new Label { Name = "Key", Text = key, Position = new Vector2(4f, 0f), MouseFilter = Control.MouseFilterEnum.Ignore };
            Key.AddThemeFontSizeOverride("font_size", 12);
            Key.AddThemeColorOverride("font_color", new Color(0.85f, 0.8f, 0.6f));
            Key.AddThemeColorOverride("font_outline_color", Colors.Black);
            Key.AddThemeConstantOverride("outline_size", 3);
            Box.AddChild(Key);
        }

        public int Number { get; }

        public Control Box { get; }

        public ColorRect Fill { get; }

        public Label Name { get; }

        public Label Key { get; }

        public SkillSlotView View { get; private set; }

        public void Show(SkillSlotView view)
        {
            View = view;
            if (view.SkillId != _skillId)
            {
                _skillId = view.SkillId;
                Name.Text = view.SkillId is null ? "" : SkillCatalog.Current.ShortNameOf(view.SkillId);
            }
            Box.Modulate = view.Dimmed ? DimColour : LitColour;
            var covered = view.Status == SkillSlotStatus.CoolingDown ? Mathf.Clamp(view.CooldownFraction, 0f, 1f) : 0f;
            var size = new Vector2(SlotSize, SlotSize * covered);
            if (Fill.Size != size) Fill.Size = size;
        }
    }
}
