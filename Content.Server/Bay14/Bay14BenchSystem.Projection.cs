using System.Diagnostics;
using System.Numerics;
using Content.Shared.Bay14;
using Content.Shared.Storage.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server.Bay14;

public sealed partial class Bay14BenchSystem
{
    [Dependency] private SharedContainerSystem _containers = default!;
    private float _delay;
    private EntityUid _lowerGrid;
    private Robust.Shared.Utility.ResPath _benchLowerPath;
    private readonly Dictionary<ICommonSession, uint> _revisions = new();
    private int _samples;
    private long _cost;
    private bool _textured;
    private readonly Dictionary<ICommonSession, EntityUid> _previousPeople = new();

    private void SendFrame(ICommonSession viewer, bool floor, ushort person, ushort crate,
        Direction facing = Direction.South, EntityUid? subject = null)
    {
        _revisions.TryGetValue(viewer, out var previous);
        var revision = _revisions[viewer] = previous + 1;
        var continuousPerson = false;
        if (_textured && floor && subject is {} current)
        {
            continuousPerson = _previousPeople.TryGetValue(viewer, out var previousPerson) && previousPerson == current;
            _previousPeople[viewer] = current;
        }
        else
            _previousPeople.Remove(viewer);

        RaiseNetworkEvent(new ApertureFrame(_upper, _bench!.Anchor, revision, floor, person, crate,
            _textured, facing, continuousPerson), viewer);
    }

    private void Project(float dt)
    {
        _delay -= dt;
        if (_delay > 0 || _watching.Count == 0)
            return;
        _delay = 0.1f;
        var start = Stopwatch.GetTimestamp();
        var center = _bench!.Anchor;
        var floor = TryComp<MapGridComponent>(_lowerGrid, out var mapGrid) &&
                    !_maps.GetTileRef(_lowerGrid, mapGrid, new MapCoordinates(center, _lower)).Tile.IsEmpty &&
                    !Blocked(_lower, center, center);
        ushort person = 0, crate = 0;
        EntityUid? visiblePerson = null;
        var facing = Direction.South;
        var people = 0;
        if (floor)
        {
            foreach (var player in _players.Sessions)
            {
                if (player.AttachedEntity is not {} uid || !HasComp<Content.Shared.Mobs.Components.MobStateComponent>(uid))
                    continue;
                var slot = Position(uid);
                if (slot != 0 && ++people == 1)
                {
                    person = slot;
                    visiblePerson = uid;
                }
            }
            if (people > 1)
            {
                person = 0;
                visiblePerson = null;
            }
            if (Fixture() is {} box && !Comp<EntityStorageComponent>(box).Open)
                crate = Position(box);
        }
        if (_textured && visiblePerson is {} subject)
            facing = _transform.GetWorldRotation(subject).GetCardinalDir();

        foreach (var (session, body) in _watching)
        {
            var visible = floor && !Blocked(_upper, _transform.GetWorldPosition(body), center);
            SendFrame(session, visible, visible ? person : (ushort)0, visible ? crate : (ushort)0,
                visible ? facing : Direction.South, visible ? visiblePerson : null);
        }
        _cost += Stopwatch.GetTimestamp() - start;
        if (++_samples == 50)
        {
            Log.Info($"Bay14 projection 50 updates meanUs={_cost * 20000.0 / Stopwatch.Frequency:F2}");
            _cost = _samples = 0;
        }
    }

    private ushort Position(EntityUid uid)
    {
        var x = Transform(uid);
        if (x.MapID != _lower || x.GridUid == null || x.ParentUid != x.GridUid ||
            MetaData(uid).VisibilityMask != 1 || (MetaData(uid).Flags & MetaDataFlags.InContainer) != 0)
            return 0;
        var pos = _transform.GetMapCoordinates(uid);
        var d = pos.Position - _bench!.Anchor;
        if (!(Math.Abs(d.X) < 0.5f && Math.Abs(d.Y) < 0.5f) ||
            !_interaction.InRangeUnobstructed(new MapCoordinates(_bench.Anchor, _lower), pos, predicate: e => e == uid))
            return 0;
        return (ushort)(1 + (int)((d.X + 0.5f) * 32) + 32 * (int)((d.Y + 0.5f) * 32));
    }

    // Reject the whole aperture if an occluder's world AABB overlaps the viewing corridor.
    private bool Blocked(MapId map, Vector2 from, Vector2 to)
    {
        var min = Vector2.Min(from, to - new Vector2(0.499f));
        var max = Vector2.Max(from, to + new Vector2(0.499f));
        var query = EntityQueryEnumerator<OccluderComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var occluder, out var transform))
        {
            if (transform.MapID != map || !occluder.Enabled)
                continue;
            var bounds = occluder.LocalBounds;
            var matrix = _transform.GetWorldMatrix(uid);
            var a = Vector2.Transform(bounds.BottomLeft, matrix);
            var b = Vector2.Transform(bounds.TopRight, matrix);
            var c = Vector2.Transform(bounds.TopLeft, matrix);
            var d = Vector2.Transform(bounds.BottomRight, matrix);
            var lo = Vector2.Min(Vector2.Min(a,b), Vector2.Min(c,d));
            var hi = Vector2.Max(Vector2.Max(a,b), Vector2.Max(c,d));
            if (!(hi.X < min.X || hi.Y < min.Y || lo.X > max.X || lo.Y > max.Y))
                return true;
        }
        return false;
    }

    private EntityUid? Fixture()
    {
        var query = EntityQueryEnumerator<EntityStorageComponent, TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out _, out var x, out var meta))
            if (x.MapID == _lower && meta.EntityPrototype?.ID == "CrateEmergencyExplosive")
                return uid;
        return null;
    }

    private bool ConfigureFixture(string action)
    {
        if (action is not ("empty" or "fill" or "swap" or "park" or "center" or "offset") ||
            Fixture() is not {} uid)
            return false;
        if (action is "park" or "center" or "offset")
        {
            var delta = action == "park" ? new Vector2(3, -1) :
                action == "offset" ? new Vector2(0.32f, 0) : Vector2.Zero;
            _transform.SetMapCoordinates(uid, new MapCoordinates(_bench!.Anchor + delta, _lower));
            return true;
        }
        var container = Comp<EntityStorageComponent>(uid).Contents;
        // Only the known disposable lab items may be replaced by this command.
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (container.Contains(child) && MetaData(child).EntityPrototype?.ID is not
                ("ClothingHeadHelmetBombSuit" or "ClothingMaskGas" or "Screwdriver" or
                 "Wirecutter" or "Multitool" or "ClothingOuterSuitBomb"))
                return false;
        }
        _containers.CleanContainer(container);
        if (action != "empty")
        {
            for (var i = 0; i < 6; i++)
            {
                var item = SpawnAtPosition(action == "fill" ? "Screwdriver" : "Wirecutter", Transform(uid).Coordinates);
                if (!_containers.Insert(item, container))
                    QueueDel(item);
            }
        }
        Log.Info($"Bay14 fixture {action} count={container.Count}");
        return true;
    }
}
