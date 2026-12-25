using System.Numerics;
using System.Linq;
using Content.Shared.Bay14;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.Utility;
using Robust.Shared.Enums;
using Robust.Shared.Utility;

namespace Content.Client.Bay14;

internal sealed class FidelityOverlay : Overlay
{
    private const float BlendSeconds = 0.13f;
    private static readonly Color LowerTint = new(175, 184, 199);
    private static readonly Color Skin = new(216, 169, 132);
    private static readonly Color Uniform = new(151, 164, 181);
    private readonly Texture _floor;
    private readonly RSI.State[] _body;
    private readonly RSI.State _uniform;
    private readonly RSI.State _crateBase;
    private readonly RSI.State _crateClosed;
    private ApertureFrame _frame;
    private Vector2 _personFrom;
    private Vector2 _crateFrom;
    private float _elapsed = BlendSeconds;
    private float _animationTime;

    public FidelityOverlay(IResourceCache resources, ApertureFrame initial)
    {
        _frame = initial;
        _floor = resources.GetResource<TextureResource>(new ResPath("/Textures/Tiles/plating.png")).Texture;
        const string parts = "/Textures/Mobs/Species/Human/parts.rsi";
        _body = new[] { "l_leg", "r_leg", "l_foot", "r_foot", "torso_m", "l_arm", "r_arm", "l_hand", "r_hand", "head_m" }
            .Select(state => Load(resources, parts, state)).ToArray();
        _uniform = Load(resources, "/Textures/Clothing/Uniforms/Jumpsuits/Color/color.rsi", "equipped-INNERCLOTHING");
        const string crate = "/Textures/Structures/Storage/Crates/generic.rsi";
        _crateBase = Load(resources, crate, "base");
        _crateClosed = Load(resources, crate, "closed");
        _personFrom = Decode(initial.Person);
        _crateFrom = Decode(initial.Crate);
    }

    private static RSI.State Load(IResourceCache resources, string path, string state)
    {
        var rsi = resources.GetResource<RSIResource>(new ResPath(path)).RSI;
        return rsi.TryGetState(state, out var result)
            ? result
            : throw new InvalidOperationException($"Missing Bay14 visual resource {path} {state}");
    }

    private float Progress => Math.Clamp(_elapsed / BlendSeconds, 0f, 1f);

    public void Advance(float dt)
    {
        _elapsed += dt;
        _animationTime += dt;
    }

    public void Accept(ApertureFrame frame)
    {
        var adjacent = frame.Revision == _frame.Revision + 1 &&
                       frame.Upper == _frame.Upper && frame.Center == _frame.Center;
        _personFrom = Start(_frame.Person, frame.Person, _personFrom, adjacent && frame.ContinuousPerson);
        _crateFrom = Start(_frame.Crate, frame.Crate, _crateFrom, adjacent);
        _frame = frame;
        _elapsed = 0;
    }

    private Vector2 Start(ushort previous, ushort next, Vector2 oldStart, bool continuous)
    {
        var target = Decode(next);
        if (!continuous || previous == 0 || next == 0 ||
            Vector2.DistanceSquared(Decode(previous), target) > 0.25f)
            return target;
        return Vector2.Lerp(oldStart, Decode(previous), Progress);
    }

    private static Vector2 Decode(ushort slot)
    {
        var i = Math.Max(0, slot - 1);
        return new Vector2(i % 32 + 0.5f, i / 32 + 0.5f) / 32f - new Vector2(0.5f);
    }

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.MapId != _frame.Upper)
            return;
        var handle = args.WorldHandle;
        var mask = Box2.CenteredAround(_frame.Center, Vector2.One);
        handle.DrawTextureRect(_floor, mask, LowerTint);
        if (_frame.Crate != 0)
        {
            var position = _frame.Center + Vector2.Lerp(_crateFrom, Decode(_frame.Crate), Progress);
            DrawClipped(handle, _crateBase.Frame0, position, mask, LowerTint);
            DrawClipped(handle, _crateClosed.Frame0, position, mask, LowerTint);
        }
        if (_frame.Person == 0)
            return;

        var target = Decode(_frame.Person);
        var positionInCell = Vector2.Lerp(_personFrom, target, Progress);
        // SS14's body layers are directional stills. Add a small walk bob while blending.
        if (Vector2.DistanceSquared(_personFrom, target) > 0.0005f && Progress < 1f)
            positionInCell.Y += MathF.Abs(MathF.Sin(_animationTime * 22f)) / 32f;
        var facing = _frame.Facing is Direction.North or Direction.East or Direction.West
            ? _frame.Facing
            : Direction.South;
        var center = _frame.Center + positionInCell;
        foreach (var layer in _body)
            DrawClipped(handle, SelectFrame(layer, facing), center, mask, Skin * LowerTint);
        DrawClipped(handle, SelectFrame(_uniform, facing), center, mask, Uniform * LowerTint);
    }

    private Texture SelectFrame(RSI.State state, Direction direction)
    {
        var index = 0;
        if (state.IsAnimated && state.AnimationLength > 0)
        {
            var phase = _animationTime % state.AnimationLength;
            while (index + 1 < state.DelayCount && phase >= state.GetDelay(index))
                phase -= state.GetDelay(index++);
        }
        return state.GetFrame(direction.Convert(state.RsiDirections), index);
    }

    private static void DrawClipped(DrawingHandleWorld handle, Texture texture, Vector2 center, Box2 mask, Color tint)
    {
        var half = new Vector2(texture.Width, texture.Height) / 64f;
        var spriteMin = center - half;
        var spriteMax = center + half;
        var min = Vector2.Max(spriteMin, mask.BottomLeft);
        var max = Vector2.Min(spriteMax, mask.TopRight);
        if (min.X >= max.X || min.Y >= max.Y)
            return;
        var source = new UIBox2(
            (min.X - spriteMin.X) * 32f, (spriteMax.Y - max.Y) * 32f,
            (max.X - spriteMin.X) * 32f, (spriteMax.Y - min.Y) * 32f);
        handle.DrawTextureRectRegion(texture, new Box2(min, max), tint, source);
    }
}
