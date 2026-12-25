using System.Numerics;
using Content.Shared.Bay14;
using Robust.Client.Graphics;
using Robust.Shared.Enums;

namespace Content.Client.Bay14;

internal sealed class ProjectionOverlay(ApertureFrame initial) : Overlay
{
    public ApertureFrame Frame = initial;
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.MapId != Frame.Upper)
            return;
        var handle = args.WorldHandle;
        var origin = Frame.Center - new Vector2(0.5f);
        var ink = new Color(13, 20, 29);
        void Rect(float x, float y, float w, float h, Color color)
        {
            var min = Vector2.Max(Vector2.Zero, new Vector2(x, y));
            var max = Vector2.Min(new Vector2(32), new Vector2(x + w, y + h));
            if (max.X > min.X && max.Y > min.Y)
                handle.DrawRect(new Box2(origin + min / 32, origin + max / 32), color);
        }

        Rect(0, 0, 32, 32, ink);
        Rect(1, 1, 30, 29, new Color(36, 49, 61));
        Rect(2, 2, 28, 26, new Color(52, 69, 80));
        for (var i = 3; i < 30; i += 8)
            Rect(2, i, 28, 1, new Color(43, 58, 68));

        if (Frame.Crate > 0)
        {
            var x = (Frame.Crate - 1) % 32;
            var y = (Frame.Crate - 1) / 32;
            Rect(x-12, y-10, 24, 19, ink);
            Rect(x-11, y-8, 22, 16, new Color(137, 82, 44));
            Rect(x-11, y+5, 22, 3, new Color(225, 160, 83));
            Rect(x-11, y+1, 22, 1, ink);
            Rect(x-8, y-8, 2, 16, ink);
            Rect(x+6, y-8, 2, 16, ink);
            Rect(x-2, y-1, 4, 4, new Color(232, 199, 123));
        }
        if (Frame.Person > 0)
        {
            var x = (Frame.Person - 1) % 32;
            var y = (Frame.Person - 1) / 32;
            var suit = new Color(55, 166, 175);
            Rect(x-6, y-12, 5, 9, ink);
            Rect(x+1, y-12, 5, 9, ink);
            Rect(x-8, y-5, 16, 10, ink);
            Rect(x-7, y-3, 14, 7, suit);
            Rect(x-4, y-7, 8, 11, suit);
            Rect(x-5, y+2, 10, 11, ink);
            Rect(x-4, y+3, 8, 9, new Color(219, 152, 109));
            Rect(x-4, y+9, 8, 3, new Color(88, 52, 48));
            Rect(x-3, y+6, 2, 2, ink);
            Rect(x+1, y+6, 2, 2, ink);
            Rect(x-2, y, 4, 2, Color.White);
        }
    }
}
