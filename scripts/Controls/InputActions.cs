using System.Collections.Generic;
using System.Linq;

namespace Ashgate.Controls;

/// <summary>
/// InputMap action names for the design's control table (design.md, Controls).
/// Default keys live in <c>res://config/input_bindings.json</c>, not here.
/// </summary>
public static class InputActions
{
    public const string MoveForward = "move_forward";
    public const string MoveBack = "move_back";
    public const string MoveLeft = "move_left";
    public const string MoveRight = "move_right";
    public const string CameraZoomIn = "camera_zoom_in";
    public const string CameraZoomOut = "camera_zoom_out";
    public const string CameraSwapShoulder = "camera_swap_shoulder";
    public const string AttackLeft = "attack_left";
    public const string AttackRight = "attack_right";
    public const string Jump = "jump";
    public const string Dodge = "dodge";
    public const string Guard = "guard";
    public const string DownAttack = "down_attack";
    public const string PickUp = "pick_up";

    /// <summary>Not in design.md's control table yet: added for holstering, pending SR's approval of the key.</summary>
    public const string Holster = "holster";
    public const string Inventory = "inventory";
    public const string Character = "character";
    public const string Skills = "skills";
    public const string Quests = "quests";
    public const string WorldMap = "world_map";
    public const string Guild = "guild";
    public const string Chat = "chat";
    public const string ChatChannel = "chat_channel";
    public const string ShowCursor = "show_cursor";
    public const string SystemMenu = "system_menu";
    public const string Help = "help";
    public const string AutoRun = "auto_run";

    public const int SkillSlots = Combat.Input.CommandTranslator.SkillSlots;
    public const int QuickSlots = 7;

    /// <summary>Skillbar slot 1 to 9.</summary>
    public static string Skill(int slot) => $"skill_{slot}";

    /// <summary>Consumable quick slot 1 to 7.</summary>
    public static string QuickSlot(int slot) => $"quick_slot_{slot}";

    /// <summary>Every action the bindings file must define.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        MoveForward, MoveBack, MoveLeft, MoveRight, CameraZoomIn, CameraZoomOut, CameraSwapShoulder,
        AttackLeft, AttackRight, Jump, Dodge, Guard, DownAttack, PickUp, Holster,
        .. Enumerable.Range(1, SkillSlots).Select(Skill),
        .. Enumerable.Range(1, QuickSlots).Select(QuickSlot),
        Inventory, Character, Skills, Quests, WorldMap, Guild,
        Chat, ChatChannel, ShowCursor, SystemMenu, Help, AutoRun,
    ];
}
