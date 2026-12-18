using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Skills;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The local player's skillbar, bottom centre: nine slots, each with its key and no skill name (SR: slots show no
/// names), read from <see cref="PlayerController.Local"/>'s <see cref="Skillbar"/> every frame. A slot dims only while its
/// skill cools down or MP is short, or (an ultimate) while the Wrath gauge isn't full; while it cools down, a light fill with a bright edge covers the part of the cooldown
/// left. Cancel windows aren't shown. A "not ready" line shows over the bar for <see cref="NotReadySeconds"/> after a skill
/// press is used up without firing; for the movement skill (which usually has no slot) and an ultimate pressed before the
/// gauge is full it names the skill and flashes its slot if it has one. Hidden while there is no local player. Changes nothing. Placeholder look (PROVENANCE.md).
/// </summary>
public partial class SkillbarHud : CanvasLayer
{
    public const string Group = "skillbar_hud";

    public const float SlotSize = 54f;
    private const float Gap = 6f;
    private const float BottomMargin = 24f;
    private const float EdgeHeight = 2f;

    /// <summary>Shown for a slot whose action has no binding.</summary>
    public const string UnboundKey = "–";

    /// <summary>The modulate of a dimmed slot's back and key, and of a lit one.</summary>
    public static readonly Color DimColour = new(0.45f, 0.45f, 0.5f, 0.7f);
    public static readonly Color LitColour = Colors.White;

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Slot[] _slots = new Slot[Skillbar.SlotCount];
    private bool _hasBar;
    private int _nextKeyRefresh;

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
            _slots[i] = new Slot(i + 1);
            _slots[i].Box.Position = new Vector2(i * (SlotSize + Gap), 0);
            _slots[i].Key.Text = KeyText(i + 1);
            _root.AddChild(_slots[i].Box);
        }
        _notReady.Position = new Vector2(0, -28f);
        _notReady.Size = new Vector2(width, 24f);
        _root.AddChild(_notReady);
        _root.Visible = false;
    }

    public override void _Process(double delta)
    {
        // Bindings can change at runtime; one slot's key a frame keeps the cost to one small array a frame.
        var refresh = _slots[_nextKeyRefresh];
        var key = KeyText(refresh.Number);
        if (refresh.Key.Text != key) refresh.Key.Text = key;
        _nextKeyRefresh = (_nextKeyRefresh + 1) % _slots.Length;

        var player = PlayerController.Local;
        var progress = player?.SkillProgress;
        _hasBar = progress is not null;
        _root.Visible = _hasBar;
        if (progress is null) return;
        var wrathFull = progress.Wrath.Gauge.IsFull;
        foreach (var slot in _slots) slot.Show(progress.Bar.View(slot.Number, progress.User, wrathFull));
        ShowNotReady(player!, delta);
    }

    /// <summary>Seconds the "not ready" cue stays up after a skill press is used up without firing (cooldown or MP short).</summary>
    public const double NotReadySeconds = 0.5;

    /// <summary>Placeholder text of the "not ready" cue (PROVENANCE.md).</summary>
    public const string NotReadyText = "Not ready";

    private readonly Label _notReady = new()
    {
        Name = "NotReady", Text = NotReadyText, HorizontalAlignment = HorizontalAlignment.Center, Visible = false,
        MouseFilter = Control.MouseFilterEnum.Ignore, Modulate = new Color(1f, 0.55f, 0.45f),
    };

    private PlayerController? _spentOf;
    private int _spentSeen;
    private double _notReadyLeft;
    private int _flashSlot;

    /// <summary>Whether the "not ready" cue showed on the latest rendered frame.</summary>
    public bool NotReadyShown => IsShown && _notReady.Visible;

    /// <summary>The "not ready" line's text on the latest rendered frame (shown or not).</summary>
    public string NotReadyLine => _notReady.Text;

    /// <summary>Whether <paramref name="slot"/> (1 to 9) flashed for a refused press on the latest rendered frame.</summary>
    public bool IsFlashing(int slot) => IsShown && IsSlot(slot) && _slots[slot - 1].Flash.Visible;

    // A new player (a scene switch) starts its own count, so its first spent press is the one that shows.
    private void ShowNotReady(PlayerController player, double delta)
    {
        var spent = player.SpentSkillPresses;
        if (!ReferenceEquals(player, _spentOf))
        {
            _spentOf = player;
            _spentSeen = spent;
            _notReadyLeft = 0;
        }
        // A count that fell is a rebuilt skill set (a reload), not a press.
        if (spent > _spentSeen)
        {
            _notReadyLeft = NotReadySeconds;
            // The charge's long press and an ultimate's key (gauge not full) name their skill and flash its slot.
            var named = player.LastSpentSkillId is { } id && (id == player.MovementSkillId || IsUltimate(player, id)) ? id : null;
            _notReady.Text = named is null ? NotReadyText : $"{NotReadyText}: {SkillCatalog.Current.NameOf(named)}";
            _flashSlot = named is null ? 0 : player.SkillProgress?.Bar.SlotOf(named) ?? 0;
        }
        _spentSeen = spent;
        // The small margin keeps float steps from adding a frame (0.5 s is exactly 30 frames at 60 per second).
        _notReady.Visible = _notReadyLeft > 1e-6;
        foreach (var slot in _slots) slot.Flash.Visible = _notReady.Visible && slot.Number == _flashSlot;
        _notReadyLeft = Mathf.Max(0.0, _notReadyLeft - delta);
    }

    private static bool IsUltimate(PlayerController player, string id) =>
        player.SkillProgress?.Tree.TryResolve(id, out var skill) == true && skill.Data.Role == SkillRole.Ultimate;

    /// <summary>What <paramref name="slot"/> (1 to 9) showed on the latest rendered frame, or null while hidden or for a bad slot.</summary>
    public SkillSlotView? Shown(int slot) => IsShown && IsSlot(slot) ? _slots[slot - 1].View : null;

    /// <summary>Whether <paramref name="slot"/> (1 to 9) was drawn dimmed on the latest rendered frame; false for a bad slot.</summary>
    public bool IsDrawnDimmed(int slot) => IsSlot(slot) && _slots[slot - 1].Body.Modulate == DimColour;

    /// <summary>The part of <paramref name="slot"/> the cooldown fill covered on the latest rendered frame, 0 to 1; 0 for a bad slot.</summary>
    public float CooldownFillRatio(int slot) => IsSlot(slot) ? _slots[slot - 1].Fill.Size.Y / SlotSize : 0f;

    /// <summary>The key label <paramref name="slot"/> shows; empty for a bad slot.</summary>
    public string ShownKey(int slot) => IsSlot(slot) ? _slots[slot - 1].Key.Text : "";

    /// <summary>Every text <paramref name="slot"/> draws, the key label included; empty for a bad slot.</summary>
    public IReadOnlyList<string> ShownTexts(int slot) =>
        IsSlot(slot) ? _slots[slot - 1].Box.FindChildren("*", nameof(Label), true, false).OfType<Label>().Select(l => l.Text).ToList() : [];

    /// <summary>Where <paramref name="slot"/> is on the screen; an empty rect for a bad slot.</summary>
    public Rect2 SlotRect(int slot) => IsSlot(slot) ? _slots[slot - 1].Box.GetGlobalRect() : new Rect2();

    private static bool IsSlot(int slot) => slot is >= 1 and <= Skillbar.SlotCount;

    /// <summary>A short label for the first input bound to the slot's action: the key, a mouse button, or <see cref="UnboundKey"/>.</summary>
    public static string KeyText(int slot)
    {
        var action = InputActions.Skill(slot);
        if (!InputMap.HasAction(action)) return UnboundKey;
        foreach (var e in InputMap.ActionGetEvents(action))
            switch (e)
            {
                case InputEventKey key when (key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode) is var code and not Key.None:
                    return OS.GetKeycodeString(code);
                case InputEventMouseButton mouse:
                    return MouseText(mouse.ButtonIndex);
            }
        return UnboundKey;
    }

    /// <summary>The skillbar label of a mouse button (placeholder, PROVENANCE.md).</summary>
    public static string MouseText(MouseButton button) => button switch
    {
        MouseButton.Left => "LMB",
        MouseButton.Right => "RMB",
        MouseButton.Middle => "MMB",
        MouseButton.Xbutton1 => "M4",
        MouseButton.Xbutton2 => "M5",
        MouseButton.WheelUp => "WhUp",
        MouseButton.WheelDown => "WhDn",
        _ => $"M{(int)button}",
    };

    /// <summary>One slot's nodes and what it shows.</summary>
    private sealed class Slot
    {
        public Slot(int number)
        {
            Number = number;
            Box = new Control { Name = $"Slot{number}", Size = new Vector2(SlotSize, SlotSize), MouseFilter = Control.MouseFilterEnum.Ignore };
            Body = new Control { Name = "Body", Size = Box.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
            Box.AddChild(Body);
            Body.AddChild(new ColorRect
            {
                Name = "Back", Color = new Color(0.12f, 0.12f, 0.15f, 0.9f), Size = Box.Size, MouseFilter = Control.MouseFilterEnum.Ignore,
            });
            Key = new Label { Name = "Key", Position = new Vector2(4f, 0f), MouseFilter = Control.MouseFilterEnum.Ignore };
            Key.AddThemeFontSizeOverride("font_size", 12);
            Key.AddThemeColorOverride("font_color", new Color(0.85f, 0.8f, 0.6f));
            Key.AddThemeColorOverride("font_outline_color", Colors.Black);
            Key.AddThemeConstantOverride("outline_size", 3);
            Body.AddChild(Key);
            // Over the dimmed body, undimmed, so the cooldown left reads clearly against it.
            Fill = new ColorRect { Name = "CooldownFill", Color = new Color(0.55f, 0.7f, 1f, 0.35f), Size = new Vector2(SlotSize, 0f), MouseFilter = Control.MouseFilterEnum.Ignore };
            Box.AddChild(Fill);
            Edge = new ColorRect
            {
                Name = "CooldownEdge", Color = new Color(0.8f, 0.9f, 1f, 0.95f), Size = new Vector2(SlotSize, EdgeHeight), Visible = false,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            Box.AddChild(Edge);
            Flash = new ColorRect
            {
                Name = "NotReadyFlash", Color = new Color(1f, 0.35f, 0.3f, 0.35f), Size = Box.Size, Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            Box.AddChild(Flash);
        }

        public int Number { get; }

        public Control Box { get; }

        public Control Body { get; }

        public ColorRect Fill { get; }

        public ColorRect Edge { get; }

        public ColorRect Flash { get; }

        public Label Key { get; }

        public SkillSlotView View { get; private set; }

        public void Show(SkillSlotView view)
        {
            View = view;
            Body.Modulate = view.Dimmed ? DimColour : LitColour;
            var covered = view.Status == SkillSlotStatus.CoolingDown ? Mathf.Clamp(view.CooldownFraction, 0f, 1f) : 0f;
            var size = new Vector2(SlotSize, SlotSize * covered);
            if (Fill.Size == size) return;
            Fill.Size = size;
            Edge.Visible = covered > 0f;
            Edge.Position = new Vector2(0f, Mathf.Max(0f, size.Y - EdgeHeight));
        }
    }
}
