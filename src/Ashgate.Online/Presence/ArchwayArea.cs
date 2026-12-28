using Ashgate.Online.Protocol;

namespace Ashgate.Online.Presence;

/// <summary>The dungeon archway's trigger in the town as an axis-aligned box in world space (metres); a pose on its faces is inside.</summary>
public readonly record struct ArchwayArea(float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ)
{
    /// <summary>Each minimum below its maximum and every value finite.</summary>
    public bool Valid =>
        float.IsFinite(MinX) && float.IsFinite(MinY) && float.IsFinite(MinZ) && float.IsFinite(MaxX) && float.IsFinite(MaxY) && float.IsFinite(MaxZ)
        && MinX < MaxX && MinY < MaxY && MinZ < MaxZ;

    public bool Contains(PresencePose pose) =>
        pose.X >= MinX && pose.X <= MaxX && pose.Y >= MinY && pose.Y <= MaxY && pose.Z >= MinZ && pose.Z <= MaxZ;
}
