using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Placeholder stowed pose (no animation assets): while holstered the sword and
/// shield sockets sit on the character's back. It writes the sockets only when
/// the holstered state changes, so <see cref="AttackSwing"/> keeps them during
/// an attack; call it before the swing each tick, and <see cref="Reapply"/> on
/// the tick the swing hands the sockets back.
/// </summary>
public sealed class HolsterPose
{
    // The character faces -Z, so its back is +Z. The blade lies along the sword's +Y: rolled 150° it points down and to the left.
    public static readonly Transform3D SwordStowed = new(Basis.FromEuler(new Vector3(0, 0, Mathf.DegToRad(150))), new Vector3(0.35f, 1.55f, 0.47f));

    // The shield's boss points along its -Z; turned around it faces away from the back.
    public static readonly Transform3D ShieldStowed = new(Basis.FromEuler(new Vector3(0, Mathf.Pi, 0)), new Vector3(0f, 1.15f, 0.4f));

    private readonly Node3D? _sword;
    private readonly Node3D? _shield;
    private readonly Transform3D _swordRest;
    private Transform3D _shieldRest;
    private bool _stowed;

    /// <summary>Where the shield sits while drawn; call <see cref="Reapply"/> after it to move it there.</summary>
    public void SetShieldRest(Transform3D rest) => _shieldRest = rest;

    public HolsterPose(Node3D? sword, Node3D? shield)
    {
        _sword = sword;
        _shield = shield;
        _swordRest = sword?.Transform ?? Transform3D.Identity;
        _shieldRest = shield?.Transform ?? Transform3D.Identity;
    }

    public void Apply(bool holstered)
    {
        if (holstered == _stowed) return;
        _stowed = holstered;
        Reapply();
    }

    /// <summary>Writes the current pose again, after another pose (the swing ending) moved the sockets.</summary>
    public void Reapply()
    {
        if (_sword is not null) _sword.Transform = _stowed ? SwordStowed : _swordRest;
        if (_shield is not null) _shield.Transform = _stowed ? ShieldStowed : _shieldRest;
    }
}
