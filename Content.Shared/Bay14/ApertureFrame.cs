using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Serialization;

namespace Content.Shared.Bay14;

// Fixed visual slots, never an entity reference. Zero means absent.
[Serializable, NetSerializable]
public sealed class ApertureFrame(MapId upper, Vector2 center, uint revision, bool floor,
    ushort person, ushort crate, bool textured, Direction facing, bool continuousPerson) : EntityEventArgs
{
    public readonly MapId Upper = upper;
    public readonly Vector2 Center = center;
    public readonly uint Revision = revision;
    public readonly bool Floor = floor;
    public readonly ushort Person = person;
    public readonly ushort Crate = crate;
    public readonly bool Textured = textured;
    public readonly Direction Facing = facing;
    public readonly bool ContinuousPerson = continuousPerson;
}
