using System.Numerics;
using Content.Shared.Bay14;
using Robust.Client.Graphics;
using Robust.Client.GameStates;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Containers;

namespace Content.Client.Bay14;

public sealed partial class DeckViewSystem : EntitySystem
{
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private IClientGameStateManager _states = default!;
    private readonly HashSet<NetEntity> _received = new();
    private readonly HashSet<NetEntity> _detached = new();
    [Dependency] private INetManager _net = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private DeckViewEvent? _view;
    private IClydeViewport? _viewport;
    private float _sample;
    private int _remaining;
    private long _bytes;
    private float _waitForMap;
    private ProjectionOverlay? _projection;
    private FidelityOverlay? _fidelity;
    private float _lease;
    private uint _revision;
    private int _frames;
    private int _statesInSample;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<DeckViewEvent>(OnView);
        SubscribeNetworkEvent<ApertureFrame>(OnFrame);
        _states.GameStateApplied += OnApplied;
    }

    private void OnApplied(GameStateAppliedArgs args)
    {
        if (_view == null)
            return;
        _statesInSample++;
        foreach (var state in args.AppliedState.EntityStates.Value)
            _received.Add(state.NetEntity);
        _detached.UnionWith(args.Detached);
    }

    private void OnFrame(ApertureFrame frame)
    {
        if (frame.Revision <= _revision)
            return;
        _revision = frame.Revision;
        if (_view == null || _view.Visible || _view.Lower != MapId.Nullspace)
            OnView(new DeckViewEvent(frame.Upper, MapId.Nullspace, frame.Center, false));
        _frames++;
        _remaining = 5;
        _lease = 0.45f;
        Log.Info($"Bay14 wire upper={frame.Upper} center={frame.Center} rev={frame.Revision} floor={frame.Floor} person={frame.Person} crate={frame.Crate} textured={frame.Textured} facing={frame.Facing} continuous={frame.ContinuousPerson}");
        if (!frame.Floor || frame.Person > 1024 || frame.Crate > 1024)
        {
            DropProjection();
            return;
        }
        if (frame.Textured)
        {
            if (_projection != null)
                DropProjection();
            if (_fidelity == null)
                _overlays.AddOverlay(_fidelity = new FidelityOverlay(_resources, frame));
            else
                _fidelity.Accept(frame);
            return;
        }
        if (_fidelity != null)
            DropProjection();
        if (_projection == null)
            _overlays.AddOverlay(_projection = new ProjectionOverlay(frame));
        _projection.Frame = frame;
    }

    private void DropProjection()
    {
        if (_fidelity != null)
        {
            _overlays.RemoveOverlay<FidelityOverlay>();
            _fidelity = null;
        }
        if (_projection == null)
            return;
        _overlays.RemoveOverlay<ProjectionOverlay>();
        _projection = null;
    }

    private void OnView(DeckViewEvent view)
    {
        Clear();
        _view = view;
        _remaining = 5;
        // The permission event can precede the game state containing the new parent.
        _waitForMap = 2;
        _bytes = _net.Statistics.ReceivedBytes;
        _sample = 1;
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (!_net.IsConnected)
            _revision = 0;
        _lease -= frameTime;
        if (_lease <= 0)
            DropProjection();
        if (_view is not { } view)
            return;

        if (_players.LocalEntity is not { } body ||
            !TryComp(body, out TransformComponent? transform) || transform.MapID != view.Upper)
        {
            _waitForMap -= frameTime;
            if (_viewport == null && _waitForMap > 0 && _net.IsConnected)
            {
                DropProjection();
                return;
            }
            Clear();
            return;
        }
        _fidelity?.Advance(frameTime);

        if (view.Visible && _maps.MapExists(view.Lower) && _viewport == null)
        {
            // Fixed orthographic crop. The upper camera transforms the world quad, not the lower eye.
            _viewport = _clyde.CreateViewport(new Vector2i(128, 128), "Bay14 aperture");
            _viewport.Eye = new Robust.Shared.Graphics.Eye
            {
                Position = new MapCoordinates(view.Center, view.Lower),
                Zoom = Vector2.One,
                DrawLight = true,
                DrawFov = true,
            };
            _viewport.RenderScale = new Vector2(4);
            _viewport.ClearColor = Robust.Shared.Maths.Color.Black;
            _viewport.AutomaticRender = true;
            _overlays.AddOverlay(new DeckOverlay(_viewport, view));
        }

        _sample -= frameTime;
        if (_sample > 0)
            return;
        _sample = 1;
        var count = 0;
        var query = EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var xform, out var meta))
        {
            if (view.Lower == MapId.Nullspace
                ? xform.MapID == view.Upper || xform.MapID == MapId.Nullspace
                : xform.MapID != view.Lower)
                continue;
            count++;
            if (meta.EntityPrototype?.ID is "CrateGenericSteel" or "CrateEmergencyExplosive" ||
                meta.EntityPrototype?.ID.StartsWith("Mob") == true || (meta.Flags & MetaDataFlags.InContainer) != 0)
                Log.Info($"Bay14 received {ToPrettyString(uid)} at {_transform.GetWorldPosition(uid)}");
            if (meta.EntityPrototype?.ID == "CrateEmergencyExplosive" &&
                TryComp<ContainerManagerComponent>(uid, out var manager))
            {
                foreach (var (id, container) in manager.Containers)
                    Log.Info($"Bay14 {id} attached={container.Count} detached IDs={string.Join(",", container.PvsDetachedEntities)}");
            }
        }
        var bytes = _net.Statistics.ReceivedBytes;
        Log.Info($"Bay14 applied={string.Join(",", _received)} detached={string.Join(",", _detached)}");
        _received.Clear();
        _detached.Clear();
        Log.Info($"Bay14 frames={_frames} states={_statesInSample} {(view.Lower == MapId.Nullspace ? "foreign" : "lower")}={count} RX={bytes - _bytes}");
        _frames = _statesInSample = 0;
        _bytes = bytes;
        if (!view.Visible && --_remaining == 0)
            Clear();
    }

    private void Clear()
    {
        DropProjection();
        _frames = _statesInSample = 0;
        _view = null;
        _received.Clear();
        _detached.Clear();
        if (_viewport == null)
            return;
        _overlays.RemoveOverlay<DeckOverlay>();
        _viewport.Dispose();
        _viewport = null;
    }

    public override void Shutdown()
    {
        _states.GameStateApplied -= OnApplied;
        Clear();
        base.Shutdown();
    }

    private sealed class DeckOverlay(IClydeViewport viewport, DeckViewEvent view) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;

        protected override void Draw(in OverlayDrawArgs args)
        {
            if (args.MapId != view.Upper)
                return;
            args.WorldHandle.DrawTextureRect(viewport.RenderTarget.Texture,
                Box2.CenteredAround(view.Center, Vector2.One));
        }
    }
}
