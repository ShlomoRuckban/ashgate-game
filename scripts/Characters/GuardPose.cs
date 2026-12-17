using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Placeholder guard pose (no animation assets): while guarding, the shield
/// socket is raised square in front of the chest. On the tick the guard comes
/// down it goes back to rest, unless a swing poses the sockets on that tick
/// (<see cref="AttackSwing.Posing"/>; a skill with no swing leaves them to this pose). Call after
/// <see cref="AttackSwing.Apply"/>, so a guard raised out of an attack's cancel
/// window wins over the swing's rest pose on that tick.
/// </summary>
public sealed class GuardPose
{
    /// <summary>Shield raised, centred in front of the chest, face forward.</summary>
    public static readonly Transform3D RaisedShield = new(Basis.FromEuler(new Vector3(Mathf.DegToRad(-8f), 0, 0)), new Vector3(-0.08f, 1.2f, -0.5f));

    private readonly Node3D? _shield;
    private Transform3D _shieldRest;
    private bool _raised;

    /// <summary>Where the shield goes back to when the guard comes down.</summary>
    public void SetShieldRest(Transform3D rest) => _shieldRest = rest;

    public GuardPose(Node3D? shield)
    {
        _shield = shield;
        _shieldRest = shield?.Transform ?? Transform3D.Identity;
    }

    public void Apply(bool guarding, bool swingPosing)
    {
        if (_shield is null) return;
        if (guarding)
        {
            _raised = true;
            _shield.Transform = RaisedShield;
            return;
        }
        if (!_raised) return;
        _raised = false;
        if (!swingPosing) _shield.Transform = _shieldRest;
    }
}
