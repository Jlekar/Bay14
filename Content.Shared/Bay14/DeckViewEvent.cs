using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared.Bay14;

[Serializable, NetSerializable]
public sealed class DeckViewEvent(MapId upper, MapId lower, Vector2 center, bool visible) : EntityEventArgs
{
    public readonly MapId Upper = upper;
    public readonly MapId Lower = lower;
    public readonly Vector2 Center = center;
    public readonly bool Visible = visible;
}
