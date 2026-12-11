namespace Ashgate.Combat;

/// <summary>
/// Engine-free combat rules live in this library so the client and the
/// authoritative servers run the same code. It must never reference Godot.
/// </summary>
public static class CombatInfo
{
    public const string LibraryName = "Ashgate.Combat";
}
